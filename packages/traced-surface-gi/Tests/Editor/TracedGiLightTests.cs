using System.Linq;
using Acurati.TracedGi.Editor;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TracedGi.Tests {
    /// <summary>
    /// The light (step 3 of the plan): direct light with shadow rays, indirect rays with feedback through the light the
    /// surfaces send out, the sky, and a layer per light. Checked where the answer can be worked out on paper, in a closed
    /// room of 10 cm slabs. Needs a graphics device.
    /// </summary>
    sealed class TracedGiLightTests : TracedGiTestScene {
        // A closed room, 4 m x 2.5 m x 4 m inside, of 10 cm slabs, its floor at y = 0.
        void ClosedRoom(Color? colour = null) {
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(4.2f, 0.1f, 4.2f), colour);
            Box("Ceiling", new Vector3(0f, 2.55f, 0f), new Vector3(4.2f, 0.1f, 4.2f), colour);
            Box("North", new Vector3(0f, 1.25f, 2.05f), new Vector3(4.2f, 2.5f, 0.1f), colour);
            Box("South", new Vector3(0f, 1.25f, -2.05f), new Vector3(4.2f, 2.5f, 0.1f), colour);
            Box("West", new Vector3(-2.05f, 1.25f, 0f), new Vector3(0.1f, 2.5f, 4f), colour);
            Box("East", new Vector3(2.05f, 1.25f, 0f), new Vector3(0.1f, 2.5f, 4f), colour);
        }

        // Runs frames until every layer has converged, and returns the light texture's value at each texel.
        static Color[] Converge(TracedGiRuntime runtime, TracedGiData data, TracedGiLights lights, SHCoefficients sky) {
            for (int frame = 0; frame < 3000; frame++) {
                uint moved = lights.Update(out bool changed, out uint fresh);
                var commands = new CommandBuffer();
                bool recorded = runtime.Record(commands, TracedGiView.Light, 0, lights.Occupied, moved, fresh, lights.Data, lights.Multipliers, sky, changed);
                Graphics.ExecuteCommandBuffer(commands);
                AsyncGPUReadback.WaitAllRequests(); // the work lists' counts, which tell the runtime it has settled
                commands.Release();
                if (frame > 0 && runtime.Converging == 0u && !recorded) {
                    break;
                }
            }
            Assert.That(runtime.Converging, Is.Zero, "every layer converged");
            return Read(runtime, data);
        }

        // Each texel's composed light: what compose writes into its pixel, or in a refined chart blends into its pixels.
        static Color[] Read(TracedGiRuntime runtime, TracedGiData data) {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(runtime.ShownBuffer);
            request.WaitForCompletion();
            Vector4[] shown = request.GetData<Vector4>().ToArray();
            return Enumerable.Range(0, data.TexelCount).Select(t => new Color(shown[t].x, shown[t].y, shown[t].z, 1f)).ToArray();
        }

        static TracedGiRuntime Runtime(TracedGiData data) =>
            new TracedGiRuntime(Resources.Load<ComputeShader>(TracedGiRuntime.ComputeResourcePath), data);

        // A texel, its top record, and the bounds of every texel under that record: where an island leaks.
        static string Describe(TracedGiData data, int texel) {
            if (texel < 0) {
                return "none";
            }
            int Top(int t) {
                int r = t;
                while (data.RecordParent[r] != TracedGiData.NoRecord) {
                    r = data.RecordParent[r];
                }
                return r;
            }
            int top = Top(texel);
            var bounds = new Bounds(Centre(data, texel), Vector3.zero);
            int members = 0;
            for (int t = 0; t < data.TexelCount; t++) {
                if (Top(t) == top) {
                    bounds.Encapsulate(Centre(data, t));
                    members++;
                }
            }
            uint place = data.RecordPlace[top];
            return $"texel {texel} at {Centre(data, texel)} (chart {data.RecordChart[texel]}, {data.TexelSampleCount[texel]} points); " +
                $"top record {top}, level {TracedGiData.PlaceLevel(place)}, island {TracedGiData.PlaceIsland(place)}, {members} texels in {bounds.min} .. {bounds.max}";
        }

        static Vector3 Centre(TracedGiData data, int texel) {
            Vector3 sum = Vector3.zero;
            for (int s = 0; s < data.TexelSampleCount[texel]; s++) {
                sum += data.SamplePositions[texel * 4 + s];
            }
            return sum / Mathf.Max(1, data.TexelSampleCount[texel]);
        }

        // Every surface glowing with emission E and albedo a, no light, a black sky: inside, the light arriving settles at
        // the light leaving, B = E + a B, so B = E / (1 - a).
        [Test]
        public void GlowingRoomSettlesAtEmissionOverOneMinusAlbedo() {
            const float emission = 0.1f, albedo = 0.5f;
            ClosedRoom(new Color(Mathf.LinearToGammaSpace(albedo), Mathf.LinearToGammaSpace(albedo), Mathf.LinearToGammaSpace(albedo)));
            foreach (MeshRenderer renderer in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude)) {
                Material material = renderer.sharedMaterial;
                material.EnableKeyword("_EMISSION");
                float e = QualitySettings.activeColorSpace == ColorSpace.Linear ? Mathf.LinearToGammaSpace(emission) : emission;
                material.SetColor("_EmissionColor", new Color(e, e, e));
            }
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(6f, 6f, 6f))).Data;
            using TracedGiRuntime runtime = Runtime(data);
            Color[] light = Converge(runtime, data, new TracedGiLights(), default);

            float expected = emission / (1f - albedo);
            int inside = 0;
            for (int t = 0; t < data.TexelCount; t++) {
                Vector3 c = Centre(data, t);
                if (Mathf.Abs(c.x) > 1.999f || Mathf.Abs(c.z) > 1.999f || c.y < -0.001f || c.y > 2.501f) {
                    continue; // an outer face
                }
                inside++;
                Assert.That(light[t].r, Is.EqualTo(expected).Within(expected * 0.06f), $"texel {t} at {c}");
            }
            Assert.That(inside, Is.GreaterThan(500));
        }

        // A lamp that moves 1 m in a converged room: its layer keeps its light while it converges again, never dropping to
        // less than half, and ends where a room lit from the new place from scratch ends.
        [Test]
        public void AMovedLightKeepsItsLightAndConvergesAgain() {
            ClosedRoom(Color.white);
            GameObject lamp = Track(new GameObject("Lamp"));
            lamp.transform.position = new Vector3(-1f, 1.2f, -0.5f);
            var light = lamp.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 10f;
            light.bounceIntensity = 1f;
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(6f, 6f, 6f))).Data;

            float Mean(Color[] values) {
                float sum = 0f;
                int count = 0;
                for (int t = 0; t < data.TexelCount; t++) {
                    Vector3 c = Centre(data, t);
                    if (Mathf.Abs(c.x) < 1.99f && Mathf.Abs(c.z) < 1.99f && c.y > -0.001f && c.y < 2.501f) {
                        sum += values[t].r;
                        count++;
                    }
                }
                return sum / count;
            }

            using TracedGiRuntime runtime = Runtime(data);
            var lights = new TracedGiLights();
            float before = Mean(Converge(runtime, data, lights, default));

            lamp.transform.position = new Vector3(0.5f, 1.4f, 0.8f);
            float lowest = float.MaxValue;
            for (int frame = 0; frame < 3000; frame++) {
                uint moved = lights.Update(out bool changed, out uint fresh);
                if (frame == 0) {
                    Assert.That(moved, Is.Not.Zero, "the lamp moved");
                    Assert.That(fresh, Is.Zero, "a moved light is not a new one");
                }
                var commands = new CommandBuffer();
                bool recorded = runtime.Record(commands, TracedGiView.Light, 0, lights.Occupied, moved, fresh, lights.Data, lights.Multipliers, default, changed);
                Graphics.ExecuteCommandBuffer(commands);
                AsyncGPUReadback.WaitAllRequests();
                commands.Release();
                if (frame < 40) {
                    lowest = Mathf.Min(lowest, Mean(Read(runtime, data)));
                }
                if (frame > 0 && runtime.Converging == 0u && !recorded) {
                    break;
                }
            }
            Assert.That(runtime.Converging, Is.Zero, "converged again");
            float after = Mean(Read(runtime, data));

            using TracedGiRuntime fromScratch = Runtime(data);
            float expected = Mean(Converge(fromScratch, data, new TracedGiLights(), default));
            Assert.That(after, Is.EqualTo(expected).Within(expected * 0.04f), "ends where a fresh start ends");
            Assert.That(lowest, Is.GreaterThan(0.5f * Mathf.Min(before, expected)), "never drops to less than half while it converges");
        }

        // A layer stops counting rays once it has all it may have. The others must still get new directions every frame.
        [Test]
        public void ALayerSolvedBesideFullLayersStillAveragesNewDirections() {
            // Grey: a white closed room absorbs nothing, and its light goes on building up for as long as it traces.
            ClosedRoom(Color.gray);
            GameObject lamp = Track(new GameObject("Lamp"));
            lamp.transform.position = new Vector3(-1f, 1.2f, -0.5f);
            var light = lamp.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 10f;
            light.bounceIntensity = 1f;
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(6f, 6f, 6f))).Data;
            using TracedGiRuntime runtime = Runtime(data);
            // Many rays, so what is left of their noise is far under one frame's.
            runtime.RaysPerTexel = 32768;
            var lights = new TracedGiLights(l => l == light);
            Converge(runtime, data, lights, default);

            // Every layer but the lamp's counted as full, as a long session leaves them; then the lamp moves.
            var full = Enumerable.Repeat((uint)runtime.RaysToConverge, data.RecordCount).ToArray();
            for (int layer = 0; layer < TracedGiLights.Layers; layer++) {
                if (layer != 1) {
                    runtime.SamplesBuffer.SetData(full, 0, layer * data.RecordCount, data.RecordCount);
                }
            }
            // Across the room: the old light a move keeps as history is soon outweighed, and what differs is the noise.
            lamp.transform.position = new Vector3(1f, 1.2f, 0.5f);
            Converge(runtime, data, lights, default);

            using TracedGiRuntime fromScratch = Runtime(data);
            fromScratch.RaysPerTexel = runtime.RaysPerTexel;
            Converge(fromScratch, data, new TracedGiLights(l => l == light), default);
            // The lamp's traced light at each texel: its direct light is not traced, and would hide the noise.
            var moved = new Vector4[data.RecordCount];
            runtime.IncomingBuffer.GetData(moved, 0, data.RecordCount, data.RecordCount);
            var expected = new Vector4[data.RecordCount];
            fromScratch.IncomingBuffer.GetData(expected, 0, data.RecordCount, data.RecordCount);
            double error = 0.0, mean = 0.0;
            for (int t = 0; t < data.TexelCount; t++) {
                error += (moved[t].x - expected[t].x) * (moved[t].x - expected[t].x);
                mean += expected[t].x;
            }
            double relative = System.Math.Sqrt(error / data.TexelCount) / (mean / data.TexelCount);
            TestContext.WriteLine($"relative error {relative:P2}");
            // 0.7 % measured; 4.2 % when the lamp's layer got the same directions every frame.
            Assert.That(relative, Is.LessThan(0.02), "the noise of the rays it counts, not of one frame's");
        }

        // A lamp switched off from the start keeps a layer but takes no rays; switched on, it converges to where a lamp that
        // was on all along ends.
        [Test]
        public void ASwitchedOffLightIsNotTracedUntilItIsSwitchedOn() {
            ClosedRoom(Color.white);
            GameObject lamp = Track(new GameObject("Lamp"));
            lamp.transform.position = new Vector3(-1f, 1.2f, -0.5f);
            var light = lamp.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 10f;
            light.bounceIntensity = 1f;
            light.enabled = false;
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(6f, 6f, 6f))).Data;

            using TracedGiRuntime runtime = Runtime(data);
            var lights = new TracedGiLights(l => l == light);
            Converge(runtime, data, lights, default);
            Assert.That(lights.LightOf(1), Is.EqualTo(light), "it has its layer");
            Assert.That(lights.Occupied, Is.EqualTo(1u), "and nothing of it to trace");
            var samples = new uint[runtime.SamplesBuffer.count];
            runtime.SamplesBuffer.GetData(samples);
            Assert.That(samples.Skip(data.RecordCount).Take(data.RecordCount), Is.All.Zero, "no rays");

            light.enabled = true;
            float woken = Converge(runtime, data, lights, default).Take(data.TexelCount).Average(c => c.r);
            using TracedGiRuntime fromScratch = Runtime(data);
            float expected = Converge(fromScratch, data, new TracedGiLights(l => l == light), default).Take(data.TexelCount).Average(c => c.r);
            Assert.That(expected, Is.GreaterThan(0f));
            Assert.That(woken, Is.EqualTo(expected).Within(expected * 0.04f), "ends where a lamp on all along ends");
        }

        // A lamp baked: its layer and the sky's converged as a bake converges them (more rays), read back, through the bake's
        // bytes and loaded into a fresh runtime, which then traces nothing and shows the same light; moved afterwards, the
        // lamp converges again as any light does, to where a fresh start ends.
        [Test]
        public void ABakedLightStartsSolvedAndStillMoves() {
            ClosedRoom(Color.white);
            GameObject lamp = Track(new GameObject("Lamp"));
            lamp.transform.position = new Vector3(-1f, 1.2f, -0.5f);
            var light = lamp.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 10f;
            light.bounceIntensity = 1f;
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(6f, 6f, 6f))).Data;

            float Mean(Color[] values) {
                float sum = 0f;
                int count = 0;
                for (int t = 0; t < data.TexelCount; t++) {
                    Vector3 c = Centre(data, t);
                    if (Mathf.Abs(c.x) < 1.99f && Mathf.Abs(c.z) < 1.99f && c.y > -0.001f && c.y < 2.501f) {
                        sum += values[t].r;
                        count++;
                    }
                }
                return sum / count;
            }

            // Only this lamp: the tests build in the open scene, whose own lights are no part of this bake.
            using TracedGiRuntime baking = Runtime(data);
            baking.RaysPerTexel = 4 * TracedGiRuntime.DefaultRaysPerTexel;
            var bakeLights = new TracedGiLights(l => l == light);
            float baked = Mean(Converge(baking, data, bakeLights, default));
            var bake = TracedGiBake.FromBytes(new TracedGiBake {
                RecordCount = data.RecordCount, TexelCount = data.TexelCount, ProbeCount = data.ProbePositions.Length,
                Layers = TracedGiBaker.ReadLayers(baking, bakeLights, new[] { light }),
            }.ToBytes());
            Assert.That(bake.Layers.Length, Is.EqualTo(2 + TracedGiLights.SkyLayers), "emission's layer, the sky's and the lamp's");

            using TracedGiRuntime runtime = Runtime(data);
            var lights = new TracedGiLights(l => l == light);
            uint frames = 0;
            for (; frames < 400 && !runtime.Settled; frames++) {
                uint moved = lights.Update(out bool changed, out uint fresh);
                if (frames == 0) {
                    foreach (TracedGiBake.Layer layer in bake.Layers) {
                        int index = !layer.IsLight ? layer.Index : Enumerable.Range(1, TracedGiLights.MaxLights).First(l => lights.LightOf(l) == light);
                        runtime.LoadBaked(index, layer);
                    }
                }
                var commands = new CommandBuffer();
                runtime.Record(commands, TracedGiView.Light, 0, lights.Occupied, moved, fresh, lights.Data, lights.Multipliers, default, changed);
                Graphics.ExecuteCommandBuffer(commands);
                AsyncGPUReadback.WaitAllRequests();
                commands.Release();
            }
            Assert.That(runtime.Settled, Is.True, "settled");
            Assert.That(runtime.RecordRays, Is.Zero, "nothing was traced");
            float loaded = Mean(Read(runtime, data));
            Assert.That(loaded, Is.EqualTo(baked).Within(baked * 0.02f), "the loaded light is the baked light");

            lamp.transform.position = new Vector3(0.5f, 1.4f, 0.8f);
            Converge(runtime, data, lights, default);
            float after = Mean(Read(runtime, data));
            using TracedGiRuntime fromScratch = Runtime(data);
            float expected = Mean(Converge(fromScratch, data, new TracedGiLights(l => l == light), default));
            Assert.That(after, Is.EqualTo(expected).Within(expected * 0.03f), "moved, it ends where a fresh start ends");
        }

        // A lighting scenario's sun, switched off by deactivating its parent: still one of the bake's static lights, and its
        // layer baked inactive holds the light it holds baked active, so the scenario switched on loads it solved.
        [Test]
        public void ALightInAnInactiveScenarioIsBaked() {
            ClosedRoom(Color.white);
            GameObject scenario = Track(new GameObject("Day"));
            GameObject lamp = new GameObject("Lamp");
            lamp.transform.SetParent(scenario.transform);
            lamp.transform.position = new Vector3(-1f, 1.2f, -0.5f);
            var light = lamp.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 10f;
            light.bounceIntensity = 1f;
            light.lightmapBakeType = LightmapBakeType.Mixed;
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(6f, 6f, 6f))).Data;

            float Mean(Color[] values) {
                float sum = 0f;
                int count = 0;
                for (int t = 0; t < data.TexelCount; t++) {
                    Vector3 c = Centre(data, t);
                    if (Mathf.Abs(c.x) < 1.99f && Mathf.Abs(c.z) < 1.99f && c.y > -0.001f && c.y < 2.501f) {
                        sum += values[t].r;
                        count++;
                    }
                }
                return sum / count;
            }

            // The layer's own light, not what is shown: an inactive light's multiplier is 0, so its layer composes to black.
            // Its direct light summed over the texels, and the light its records receive (the bounce) summed over them.
            (float direct, float incoming) LayerSums(TracedGiRuntime runtime, TracedGiLights lights) {
                TracedGiBake.Layer layer = TracedGiBaker.ReadLayers(runtime, lights, new[] { light }).Single(l => l.IsLight);
                return (layer.Direct.Sum(), layer.Incoming.Sum(v => v.x));
            }

            scenario.SetActive(false);
            Assert.That(TracedGiBaker.StaticLights(), Does.Contain(light), "a static light though its scenario is off");
            var runtimeLights = new TracedGiLights(l => l == light);
            runtimeLights.Update(out _, out _);
            Assert.That(runtimeLights.Occupied, Is.EqualTo(1u), "at runtime an inactive light takes no layer");

            using TracedGiRuntime inactive = Runtime(data);
            var inactiveLights = new TracedGiLights(l => l == light, includeInactive: true);
            Color[] shown = Converge(inactive, data, inactiveLights, default);
            Assert.That(inactiveLights.Occupied, Is.EqualTo(0b11u), "baking, the sky's layer and the lamp's");
            Assert.That(Mean(shown), Is.Zero, "switched off, it lights nothing");

            scenario.SetActive(true);
            using TracedGiRuntime active = Runtime(data);
            var activeLights = new TracedGiLights(l => l == light);
            Converge(active, data, activeLights, default);
            (float direct, float incoming) expected = LayerSums(active, activeLights);
            (float direct, float incoming) baked = LayerSums(inactive, inactiveLights);
            Assert.That(expected.direct, Is.GreaterThan(0f));
            Assert.That(expected.incoming, Is.GreaterThan(0f));
            Assert.That(baked.direct, Is.EqualTo(expected.direct).Within(expected.direct * 0.001f), "the same direct light");
            Assert.That(baked.incoming, Is.EqualTo(expected.incoming).Within(expected.incoming * 0.03f), "the same bounce");
        }

        // A slab open to the sky: its top gets the sky's light, L0 + L1 . up per colour (the ambient probe is stored
        // convolved for diffuse light), and when the sky changes to another, the slab shows the new sky's light at once,
        // with no ray traced: the sky's layers hold its patterns, which any sky's SH multiplies.
        [Test]
        public void TheSkyChangesWithoutTracingAgain() {
            Box("Slab", new Vector3(0f, -0.05f, 0f), new Vector3(4f, 0.1f, 4f), Color.white);
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(6f, 6f, 6f))).Data;

            SHCoefficients Sky(Color ambient, Color fromAbove) {
                var sh = new SphericalHarmonicsL2();
                sh.AddAmbientLight(ambient);
                sh.AddDirectionalLight(Vector3.up, fromAbove, 1f);
                return new SHCoefficients(sh);
            }
            Color Expected(SHCoefficients s) => new Color(s.SHAr.w + s.SHAr.y, s.SHAg.w + s.SHAg.y, s.SHAb.w + s.SHAb.y);
            Color Top(Color[] light) {
                var sum = Color.clear;
                int n = 0;
                for (int t = 0; t < data.TexelCount; t++) {
                    Vector3 c = Centre(data, t);
                    if (c.y > -0.001f && Mathf.Abs(c.x) < 1.5f && Mathf.Abs(c.z) < 1.5f) {
                        sum += light[t];
                        n++;
                    }
                }
                Assert.That(n, Is.GreaterThan(50));
                return sum / n;
            }
            void AssertNear(Color actual, Color expected, string what) {
                Assert.That(actual.r, Is.EqualTo(expected.r).Within(expected.r * 0.03f), what + " (red)");
                Assert.That(actual.g, Is.EqualTo(expected.g).Within(expected.g * 0.03f), what + " (green)");
                Assert.That(actual.b, Is.EqualTo(expected.b).Within(expected.b * 0.03f), what + " (blue)");
            }

            SHCoefficients grey = Sky(new Color(0.5f, 0.5f, 0.5f), new Color(0.3f, 0.3f, 0.3f));
            SHCoefficients dusk = Sky(new Color(0.1f, 0.3f, 0.6f), new Color(0.8f, 0.3f, 0.1f));
            using TracedGiRuntime runtime = Runtime(data);
            var lights = new TracedGiLights(l => false);
            AssertNear(Top(Converge(runtime, data, lights, grey)), Expected(grey), "under the grey sky");

            long rays = runtime.RecordRays;
            var commands = new CommandBuffer();
            uint moved = lights.Update(out bool changed, out uint fresh);
            runtime.Record(commands, TracedGiView.Light, 0, lights.Occupied, moved, fresh, lights.Data, lights.Multipliers, dusk, changed);
            Graphics.ExecuteCommandBuffer(commands);
            AsyncGPUReadback.WaitAllRequests();
            commands.Release();
            Assert.That(runtime.RecordRays, Is.EqualTo(rays), "nothing traced");
            AssertNear(Top(Read(runtime, data)), Expected(dusk), "the dusk sky, in the same frame");
        }

        // A dark closed room, 10 m high, whose only opening is a 30 cm pinhole in the ceiling, under a sky of radiance 1. A ray
        // from the floor finds it about once in 3,500, so a record that has used all its rays has some twenty hits and a noise of
        // 20 %, over the noise ceiling for ever; the light is nearly the same over the floor, so no 25 cm texel differs from its
        // 2 m record by more than its noise either. The light is shown all the same, the best estimate there is: it was shown at
        // weight 0, and the floor read black (Rooms Sky: a wall seen along a line of sight through a window and two doorways).
        // The light on the floor's middle is the pinhole's direct light, L A H^2 / (pi d^4) at a distance d from it with the
        // ceiling H above, and a little more for what the walls send on.
        [Test]
        public void ALightSeenOnlyThroughAPinholeIsShownNotBlack() {
            Color dark = new Color(0.1f, 0.1f, 0.1f);
            // Floor top at y = -5, ceiling at y = 5.
            Box("Floor", new Vector3(0f, -5.05f, 0f), new Vector3(4.2f, 0.1f, 4.2f), dark);
            Box("North", new Vector3(0f, 0f, 2.05f), new Vector3(4.2f, 10f, 0.1f), dark);
            Box("South", new Vector3(0f, 0f, -2.05f), new Vector3(4.2f, 10f, 0.1f), dark);
            Box("West", new Vector3(-2.05f, 0f, 0f), new Vector3(0.1f, 10f, 4f), dark);
            Box("East", new Vector3(2.05f, 0f, 0f), new Vector3(0.1f, 10f, 4f), dark);
            // The ceiling, 2 cm thick (a thick slab would make the hole a tunnel), round a hole of 30 cm at x, z in -0.15 .. 0.15.
            Box("Ceiling West", new Vector3(-1.125f, 5.01f, 0f), new Vector3(1.95f, 0.02f, 4.2f), dark);
            Box("Ceiling East", new Vector3(1.125f, 5.01f, 0f), new Vector3(1.95f, 0.02f, 4.2f), dark);
            Box("Ceiling North", new Vector3(0f, 5.01f, 1.125f), new Vector3(0.3f, 0.02f, 1.95f), dark);
            Box("Ceiling South", new Vector3(0f, 5.01f, -1.125f), new Vector3(0.3f, 0.02f, 1.95f), dark);
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(6f, 12f, 6f))).Data;

            var sh = new SphericalHarmonicsL2();
            sh.AddAmbientLight(Color.white);
            using TracedGiRuntime runtime = Runtime(data);
            Color[] light = Converge(runtime, data, new TracedGiLights(l => false), new SHCoefficients(sh));

            // The floor's top, in its middle (not its underside, 10 cm lower, which sees the whole sky).
            double shown = 0, direct = 0;
            int n = 0;
            for (int t = 0; t < data.TexelCount; t++) {
                Vector3 c = Centre(data, t);
                if (Mathf.Abs(c.y + 5f) < 0.01f && Mathf.Abs(c.x) < 1f && Mathf.Abs(c.z) < 1f) {
                    float d2 = c.x * c.x + c.z * c.z + 10f * 10f;
                    direct += 0.09f * 10f * 10f / (Mathf.PI * d2 * d2);
                    shown += light[t].g;
                    n++;
                }
            }
            Assert.That(n, Is.GreaterThan(30), "floor texels in the middle");
            double ratio = shown / direct;
            Assert.That(ratio, Is.GreaterThan(0.4), $"the floor holds the pinhole's light, not black (mean {shown / n:G3} against {direct / n:G3} direct)");
            Assert.That(ratio, Is.LessThan(2.0), $"and not much more than it and its bounces (mean {shown / n:G3} against {direct / n:G3} direct)");

            // The logic, not only the light: a top record that has used all its rays and is still noisy is shown. Its noise
            // (some twenty hits) is over the ceiling, and it has no rays left to bring it under; shown by noise alone it kept a
            // fade of 0 for ever.
            int layer = TracedGiLights.SkyFirst, records = runtime.RecordCount;
            AsyncGPUReadbackRequest samplesRequest = AsyncGPUReadback.Request(runtime.SamplesBuffer);
            samplesRequest.WaitForCompletion();
            uint[] samples = samplesRequest.GetData<uint>().ToArray();
            AsyncGPUReadbackRequest fadeRequest = AsyncGPUReadback.Request(runtime.FadeBuffer);
            fadeRequest.WaitForCompletion();
            float[] fade = fadeRequest.GetData<float>().ToArray();
            int exhausted = 0, shownRecords = 0;
            for (int r = 0; r < records; r++) {
                if (data.RecordParent[r] == TracedGiData.NoRecord && samples[layer * records + r] >= runtime.RaysToConverge) {
                    exhausted++;
                    if (fade[layer * records + r] >= 0.5f) {
                        shownRecords++;
                    }
                }
            }
            Assert.That(exhausted, Is.GreaterThan(0), "some top records of the sky's layer used all their rays and are still noisy");
            Assert.That(shownRecords, Is.EqualTo(exhausted), "and every one of them is shown");
        }

        // A lamp low in a corner of a closed room: every 25 cm texel is refined to its full count of rays, and the light
        // shown is its own estimate, which varies within a 2 m record, not its parent's.
        [Test]
        public void EveryTexelIsRefinedAndShowsItsOwnLight() {
            ClosedRoom(Color.white);
            GameObject lamp = Track(new GameObject("Lamp"));
            lamp.transform.position = new Vector3(-1.6f, 0.4f, -1.6f);
            var light = lamp.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 10f;
            light.bounceIntensity = 1f;
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(6f, 6f, 6f))).Data;
            using TracedGiRuntime runtime = Runtime(data);
            var lights = new TracedGiLights();
            Color[] shown = Converge(runtime, data, lights, default);

            var incoming = new Vector4[runtime.IncomingBuffer.count];
            runtime.IncomingBuffer.GetData(incoming);
            var samples = new uint[incoming.Length];
            runtime.SamplesBuffer.GetData(samples);
            Vector4[] multipliers = lights.Multipliers;
            float least = float.MaxValue, most = 0f;
            for (int t = 0; t < data.TexelCount; t++) {
                float own = 0f;
                for (int layer = 0; layer < TracedGiLights.Layers; layer++) {
                    if (multipliers[layer].x > 0f) {
                        Assert.That(samples[layer * data.RecordCount + t], Is.GreaterThanOrEqualTo((uint)runtime.RaysToConverge), $"texel {t} refined");
                        own += multipliers[layer].x * incoming[layer * data.RecordCount + t].x;
                    }
                }
                Assert.That(shown[t].r, Is.EqualTo(own).Within(own * 0.04f + 1e-5f), $"texel {t} shows its own light");
                Vector3 c = Centre(data, t);
                if (Mathf.Abs(c.y) < 0.01f && c.x < 0f && c.z < 0f && c.x > -1.99f && c.z > -1.99f) {
                    least = Mathf.Min(least, own); // the floor's quarter by the lamp, one 2 m record
                    most = Mathf.Max(most, own);
                }
            }
            Assert.That(most, Is.GreaterThan(least * 1.2f), "the light varies within a 2 m record");
        }

        // A point light inside a closed room: the ground outside stays dark, every layer of it; switching the light off
        // leaves only the sky's light, in the same frame.
        [Test]
        public void LightInsideLeavesTheGroundOutsideDarkAndSwitchesOffAtOnce() {
            ClosedRoom(Color.white);
            Box("Ground", new Vector3(0f, -0.15f, 0f), new Vector3(10f, 0.1f, 10f), Color.white);
            GameObject lamp = Track(new GameObject("Lamp"));
            lamp.transform.position = new Vector3(0.5f, 1.5f, 0.3f);
            var light = lamp.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 10f;
            light.intensity = 2f;
            light.bounceIntensity = 1f;
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(12f, 6f, 12f))).Data;
            using TracedGiRuntime runtime = Runtime(data);
            var lights = new TracedGiLights();
            Color[] lit = Converge(runtime, data, lights, default);

            float insideMean = 0f, outsideMost = 0f;
            int brightest = -1;
            int inside = 0, outside = 0;
            for (int t = 0; t < data.TexelCount; t++) {
                Vector3 c = Centre(data, t);
                if (Mathf.Abs(c.y + 0.1f) < 0.01f && (Mathf.Abs(c.x) > 2.2f || Mathf.Abs(c.z) > 2.2f)) {
                    outside++; // the ground's top, outside the room
                    if (lit[t].maxColorComponent > outsideMost) {
                        outsideMost = lit[t].maxColorComponent;
                        brightest = t;
                    }
                } else if (Mathf.Abs(c.x) < 1.99f && Mathf.Abs(c.z) < 1.99f && c.y > -0.001f && c.y < 2.501f) {
                    inside++;
                    insideMean += lit[t].maxColorComponent;
                }
            }
            insideMean /= inside;
            Assert.That(outside, Is.GreaterThan(100));
            Assert.That(insideMean, Is.GreaterThan(0.01f), "the light bounces inside");
            Assert.That(outsideMost, Is.LessThan(insideMean * 1e-6f), $"the ground outside stays dark: {Describe(data, brightest)}");

            light.enabled = false;
            uint moved = lights.Update(out bool changed, out uint fresh);
            Assert.That(moved, Is.Zero, "switching a light off is not moving it");
            Assert.That(changed, Is.True);
            var commands = new CommandBuffer();
            runtime.Record(commands, TracedGiView.Light, 0, lights.Occupied, moved, fresh, lights.Data, lights.Multipliers, default, changed);
            Graphics.ExecuteCommandBuffer(commands);
            commands.Release();
            Assert.That(runtime.Converging, Is.Zero, "nothing traces again");
            Color[] off = Read(runtime, data);
            Assert.That(off.Max(c => c.maxColorComponent), Is.LessThan(1e-6f), "with a black sky and the light off, nothing is lit");
        }

        // A room open to the sky, and a sun in it that can be turned.
        Light OpenRoomWithSun() {
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(4.2f, 0.1f, 4.2f), Color.white);
            Box("North", new Vector3(0f, 1.25f, 2.05f), new Vector3(4.2f, 2.5f, 0.1f), Color.white);
            Box("South", new Vector3(0f, 1.25f, -2.05f), new Vector3(4.2f, 2.5f, 0.1f), Color.white);
            Box("West", new Vector3(-2.05f, 1.25f, 0f), new Vector3(0.1f, 2.5f, 4f), Color.white);
            Box("East", new Vector3(2.05f, 1.25f, 0f), new Vector3(0.1f, 2.5f, 4f), Color.white);
            GameObject sun = Track(new GameObject("Sun"));
            sun.transform.rotation = Quaternion.Euler(65f, 0f, 0f);
            var light = sun.AddComponent<Light>();
            light.type = LightType.Directional;
            light.bounceIntensity = 1f;
            return light;
        }

        // Records one frame the way a volume does; returns whether it recorded.
        static bool Step(TracedGiRuntime runtime, TracedGiLights lights) {
            uint moved = lights.Update(out bool changed, out uint fresh);
            var commands = new CommandBuffer();
            bool recorded = runtime.Record(commands, TracedGiView.Light, 0, lights.Occupied, moved, fresh, lights.Data, lights.Multipliers, default, changed);
            Graphics.ExecuteCommandBuffer(commands);
            AsyncGPUReadback.WaitAllRequests();
            commands.Release();
            return recorded;
        }

        static void StepUntilSettled(TracedGiRuntime runtime, TracedGiLights lights, string what) {
            for (int frame = 0; frame < 6000; frame++) {
                bool recorded = Step(runtime, lights);
                if (frame > 0 && runtime.Converging == 0u && !recorded && runtime.PendingMoves == 0u) {
                    return;
                }
            }
            Assert.Fail(what + ": did not settle");
        }

        [Test]
        public void AMovingSunWaitsForTheSolveOfItsLastMove() {
            Light sun = OpenRoomWithSun();
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(6f, 6f, 6f))).Data;
            using TracedGiRuntime runtime = Runtime(data);
            runtime.DeferDirectionalMoves = true;
            var lights = new TracedGiLights();
            StepUntilSettled(runtime, lights, "the first sun");

            sun.transform.rotation = Quaternion.Euler(65f, 70f, 0f);
            Step(runtime, lights);
            Assert.That(runtime.PendingMoves, Is.Zero, "a settled layer takes its first move at once");
            Assert.That(runtime.Converging, Is.Not.Zero, "and solves it");

            // The sun keeps moving, in steps, while that solve runs: none of them restarts it.
            for (int step = 1; step <= 3; step++) {
                sun.transform.rotation = Quaternion.Euler(65f, 70f + 40f * step, 0f);
                Step(runtime, lights);
                Assert.That(runtime.PendingMoves, Is.Not.Zero, $"move {step} waits for the solve in progress");
            }
            StepUntilSettled(runtime, lights, "the moves");
            Assert.That(runtime.PendingMoves, Is.Zero, "the move that waited was applied");

            // Applied late, it is the sun as it was by then: the light is a fresh start's at the final direction, within what the
            // history that a move keeps leaves (a record averages over its last few thousand rays, so some of the previous sun's light
            // is still in it; two solves in a row, 5 % here, against 3 % for one).
            Color[] shown = Read(runtime, data);
            using TracedGiRuntime fromScratch = Runtime(data);
            Color[] expected = Converge(fromScratch, data, new TracedGiLights(), default);
            float Mean(Color[] values) => values.Take(data.TexelCount).Average(c => c.r);
            Assert.That(Mean(shown), Is.EqualTo(Mean(expected)).Within(Mean(expected) * 0.08f), "ends where a fresh start at the final direction ends");
        }

        [Test]
        public void ASunsMovesApplyAtOnceWhenTheyAreNotDeferred() {
            Light sun = OpenRoomWithSun();
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(6f, 6f, 6f))).Data;
            using TracedGiRuntime runtime = Runtime(data);
            var lights = new TracedGiLights();
            StepUntilSettled(runtime, lights, "the first sun");
            for (int step = 1; step <= 3; step++) {
                sun.transform.rotation = Quaternion.Euler(65f, 40f * step, 0f);
                Step(runtime, lights);
                Assert.That(runtime.PendingMoves, Is.Zero, $"move {step} is applied at once");
            }
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void AMovedSunSolvingOnlyItsCoarsestLevelsShowsThemAlone(int levels) {
            Light sun = OpenRoomWithSun();
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(6f, 6f, 6f))).Data;
            using TracedGiRuntime runtime = Runtime(data);
            runtime.DeferDirectionalMoves = true;
            runtime.MoveSolveLevels = levels;
            var lights = new TracedGiLights(l => l == sun);
            StepUntilSettled(runtime, lights, "the first sun");
            sun.transform.rotation = Quaternion.Euler(65f, 90f, 0f);
            StepUntilSettled(runtime, lights, "the moved sun");
            Color[] shown = Read(runtime, data);

            using TracedGiRuntime fromScratch = Runtime(data);
            Color[] expected = Converge(fromScratch, data, new TracedGiLights(), default);
            float Mean(Color[] values) => values.Take(data.TexelCount).Average(c => c.r);
            // The coarse levels carry the light: its mean is a fresh start's, at their resolution.
            Assert.That(Mean(shown), Is.EqualTo(Mean(expected)).Within(Mean(expected) * 0.12f), "the mean light");
            Assert.That(runtime.PendingMoves, Is.Zero);

            // The sun's layer (the first light's): the levels it did not solve are hidden, the ones it did are shown.
            var fade = new float[runtime.FadeBuffer.count];
            runtime.FadeBuffer.GetData(fade);
            double hiddenSum = 0, shownSum = 0;
            int hiddenCount = 0, shownCount = 0;
            for (int r = 0; r < data.RecordCount; r++) {
                int level = (int)((data.RecordPlace[r] >> 6) & 3u);
                float f = fade[1 * data.RecordCount + r];
                if (level < TracedGiData.Levels - levels) {
                    hiddenSum += f;
                    hiddenCount++;
                } else {
                    shownSum += f;
                    shownCount++;
                }
            }
            Assert.That(hiddenSum / Mathf.Max(1, hiddenCount), Is.LessThan(0.05), "the finer levels are hidden");
            Assert.That(shownSum / Mathf.Max(1, shownCount), Is.GreaterThan(0.3), "the coarse levels show");
        }
    }
}
