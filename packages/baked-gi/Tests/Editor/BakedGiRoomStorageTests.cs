using System.Collections.Generic;
using System.Linq;
using Acurati.BakedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Acurati.BakedGi.Tests.Editor {
    /// <summary>
    /// The light a volume composes from what it stores per source and room must be the light the engine itself makes with
    /// the same doors: with more lights than the engine holds at once, and with more doors and rooms than a bit mask of one
    /// would hold. Needs a graphics device.
    /// </summary>
    sealed class BakedGiRoomStorageTests {
        const int Rays = 1024;
        const int ComposeFrames = 24;
        const float Room = 2f, Wall = 0.2f, Pitch = Room + Wall, Height = 2.4f;

        readonly List<Object> _created = new List<Object>();
        readonly List<Light> _switchedOff = new List<Light>();

        [SetUp]
        public void SwitchOffOtherLights() {
            foreach (Light light in Object.FindObjectsByType<Light>(FindObjectsInactive.Include)) {
                if (light.enabled) {
                    light.enabled = false;
                    _switchedOff.Add(light);
                }
            }
        }

        [TearDown]
        public void DestroyCreated() {
            foreach (Object created in _created) {
                if (created != null) {
                    Object.DestroyImmediate(created);
                }
            }
            _created.Clear();
            foreach (Light light in _switchedOff) {
                if (light != null) {
                    light.enabled = true;
                }
            }
            _switchedOff.Clear();
        }

        // A row of rooms, a doorway with a switch between each pair of the first six, and a lamp in each of the first ten.
        [Test]
        public void ComposedLightIsTheEnginesWithTheSameDoors() {
            const int rooms = 10, doors = 5;
            BakedGiSwitch[] switches = Corridor(rooms, doors);
            List<Light> lamps = Enumerable.Range(0, rooms).Select(Lamp).ToList();
            BakedGiVolume volume = Volume(rooms, switches);
            BakedGiBuilder.Result built = BakedGiBuilder.Compute(volume);

            BakedGiBake bake = BakedGiBaker.BakeNow(volume, built.Data);
            bake = BakedGiBake.FromBytes(bake.ToBytes());
            Light[] baked = BakedGiBaker.StaticLights();
            volume.gameObject.SetActive(true);
            volume.ShowUnsaved(bake, built.Receivers, baked);

            Assert.That(baked.Length, Is.EqualTo(rooms), "more lights than the engine holds at once are baked");
            Assert.That(bake.RoomCount, Is.EqualTo(rooms + 1), "a room each, and the exterior");
            Assert.That(bake.Parts.Max(p => p.Switches.Length), Is.GreaterThan(0), "light follows the doors");
            // Light through four shut doorways is not stored: the first lamp reaches a few rooms, not all.
            int first = System.Array.FindIndex(bake.Layers, l => l.Source == BakedGiBake.Source.Light && baked[l.Index] == lamps[0]);
            Assert.That(bake.Parts.Count(p => p.Layer == first), Is.InRange(1, rooms - 1), "a lamp is stored only where it reaches");

            // All doors open; one shut; two neighbouring ones shut, which no pass with one door shut has seen.
            foreach (int[] shut in new[] { new int[0], new[] { 1 }, new[] { 0, 1 } }) {
                for (int s = 0; s < switches.Length; s++) {
                    switches[s].Open = shut.Contains(s) ? 0f : 1f;
                }
                volume.Compose();
                Color[] composed = Read(volume.LightTexture);
                Color[] reference = Reference(built.Data, baked, shut.Select(s => switches[s].ClosedSlab()).ToArray(),
                    composed.Length, out float[] probes, out int[] pixelRooms);
                float peak = reference.Max(Brightness);
                Assert.That(peak, Is.GreaterThan(0f));
                // Per room, so that an error in a dim room is not lost in the bright ones.
                for (int room = 0; room < rooms; room++) {
                    double difference = 0, total = 0;
                    for (int i = 0; i < composed.Length; i++) {
                        if (pixelRooms[i] != room) {
                            continue;
                        }
                        difference += Mathf.Abs(composed[i].r - reference[i].r) + Mathf.Abs(composed[i].g - reference[i].g)
                            + Mathf.Abs(composed[i].b - reference[i].b);
                        total += reference[i].r + reference[i].g + reference[i].b;
                    }
                    Assert.That(difference, Is.LessThan(0.08 * total + 0.001 * peak),
                        $"room {room} with doors [{string.Join(",", shut)}] shut: differs by {difference / total:P1}");
                }
            }
        }

        [Test]
        public void EveryRoomOfManyHasAProbeOfItsOwn() {
            const int rooms = 36;
            Corridor(rooms, 0);
            BakedGiData data = BakedGiBuilder.Compute(Volume(rooms, new BakedGiSwitch[0])).Data;
            Assert.That(data.CellNames, Has.Length.EqualTo(rooms));

            var compute = Resources.Load<ComputeShader>(BakedGiRuntime.ComputeResourcePath);
            using var runtime = new BakedGiRuntime(compute, data, roomProbes: true);

            Assert.That(runtime.RoomProbeCount, Is.EqualTo(rooms + 1), "the rooms and the exterior");
            // The room at each end and in the middle of the row is found where it stands.
            int[] found = { 0, rooms / 2, rooms - 1 };
            Assert.That(found.Select(r => runtime.CoarseRoomAt(new Vector3(r * Pitch, 1f, 0f))), Is.Unique.And.All.GreaterThanOrEqualTo(0));
        }

        // Lamps are named so that their order by name is the rooms'.
        Light Lamp(int room) {
            var go = new GameObject($"Storage test lamp {room:D2}");
            _created.Add(go);
            go.transform.position = new Vector3(room * Pitch, Height - 0.3f, 0f);
            var light = go.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 12f;
            light.intensity = 2f;
            light.bounceIntensity = 1f;
            light.lightmapBakeType = LightmapBakeType.Mixed;
            return light;
        }

        BakedGiSwitch[] Corridor(int rooms, int doors) {
            float length = rooms * Pitch + Wall, centre = (rooms - 1) * Pitch / 2f;
            Box("Floor", new Vector3(centre, -0.1f, 0f), new Vector3(length, 0.2f, Pitch + Wall));
            Box("Ceiling", new Vector3(centre, Height + 0.1f, 0f), new Vector3(length, 0.2f, Pitch + Wall));
            Box("North", new Vector3(centre, Height / 2f, Pitch / 2f), new Vector3(length, Height, Wall));
            Box("South", new Vector3(centre, Height / 2f, -Pitch / 2f), new Vector3(length, Height, Wall));
            var switches = new List<BakedGiSwitch>();
            for (int i = 0; i <= rooms; i++) {
                float x = (i - 0.5f) * Pitch;
                if (i == 0 || i == rooms || i > doors) {
                    Box("Wall", new Vector3(x, Height / 2f, 0f), new Vector3(Wall, Height, Room));
                    continue;
                }
                // A 0.8 x 2 m doorway in the middle.
                Box("Left", new Vector3(x, Height / 2f, 0.7f), new Vector3(Wall, Height, 0.6f));
                Box("Right", new Vector3(x, Height / 2f, -0.7f), new Vector3(Wall, Height, 0.6f));
                Box("Lintel", new Vector3(x, (2f + Height) / 2f, 0f), new Vector3(Wall, Height - 2f, 0.8f));
                var go = new GameObject($"Storage test door {i}");
                _created.Add(go);
                go.transform.position = new Vector3(x, 0f, 0f);
                var door = go.AddComponent<BakedGiSwitch>();
                var serialized = new SerializedObject(door);
                serialized.FindProperty("_outward").vector3Value = Vector3.right;
                serialized.FindProperty("_inside").vector3Value = new Vector3(-1f, 1f, 0f);
                serialized.FindProperty("_size").vector2Value = new Vector2(0.8f, 2f);
                serialized.FindProperty("_thickness").floatValue = Wall;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                switches.Add(door);
            }
            return switches.ToArray();
        }

        void Box(string name, Vector3 centre, Vector3 size) {
            GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _created.Add(box);
            box.name = name;
            box.transform.position = centre;
            box.transform.localScale = size;
            Object.DestroyImmediate(box.GetComponent<Collider>());
            GameObjectUtility.SetStaticEditorFlags(box, StaticEditorFlags.ContributeGI);
        }

        BakedGiVolume Volume(int rooms, BakedGiSwitch[] switches) {
            var go = new GameObject("Baked GI Volume");
            _created.Add(go);
            go.SetActive(false);
            go.transform.position = new Vector3((rooms - 1) * Pitch / 2f, Height / 2f, 0f);
            var volume = go.AddComponent<BakedGiVolume>();
            var serialized = new SerializedObject(volume);
            serialized.FindProperty("_size").vector3Value = new Vector3(rooms * Pitch + 2f, 5f, Pitch + 2f);
            serialized.FindProperty("_bakeRaysPerTexel").intValue = Rays;
            SerializedProperty list = serialized.FindProperty("_switches");
            list.arraySize = switches.Length;
            for (int s = 0; s < switches.Length; s++) {
                list.GetArrayElementAtIndex(s).objectReferenceValue = switches[s];
            }
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return volume;
        }

        // The engine's own light with these doors shut, every light at its colour and the sky: a run per group of lights,
        // summed, as the bake groups them.
        static Color[] Reference(BakedGiData data, Light[] baked, Bounds[] shut, int pixels, out float[] probes, out int[] pixelRooms) {
            var sum = new Color[pixels];
            probes = null;
            pixelRooms = null;
            var compute = Resources.Load<ComputeShader>(BakedGiRuntime.ComputeResourcePath);
            var sky = new Vector3[4];
            BakedGiVolume.SkyMultipliers(new SHCoefficients(RenderSettings.ambientProbe), sky);
            for (int first = 0; first < baked.Length; first += BakedGiLights.MaxLights) {
                using var runtime = new BakedGiRuntime(compute, data, roomProbes: true) {
                    RaysPerTexel = Rays, Budget = 65535, ProbeBudget = int.MaxValue,
                };
                runtime.SetSlabs(shut);
                var lights = new BakedGiLights(new HashSet<Light>(baked.Skip(first).Take(BakedGiLights.MaxLights)).Contains,
                    includeInactive: true);
                for (int frame = 0; frame < 6000; frame++) {
                    uint moved = lights.Update(out bool changed, out uint fresh);
                    Record(runtime, lights, lights.Occupied, moved, fresh, lights.Multipliers, changed);
                    AsyncGPUReadback.WaitAllRequests();
                    if (frame > 0 && runtime.Settled) {
                        break;
                    }
                }
                var multipliers = (Vector4[])lights.Multipliers.Clone();
                if (first == 0) {
                    for (int p = 0; p < 4; p++) {
                        multipliers[BakedGiLights.SkyFirst + p] = sky[p];
                    }
                } else {
                    multipliers[0] = Vector4.zero;
                }
                runtime.ComposeMultipliers = multipliers;
                for (int i = 0; i < ComposeFrames; i++) {
                    Record(runtime, lights, lights.Occupied | BakedGiLights.SkyMask, 0u, 0u, multipliers, true);
                }
                Color[] texture = Read(runtime.LightTexture);
                for (int i = 0; i < pixels; i++) {
                    sum[i] += texture[i];
                }
                pixelRooms = runtime.PixelRooms();
            }
            return sum;
        }

        static void Record(BakedGiRuntime runtime, BakedGiLights lights, uint occupied, uint moved, uint fresh,
            Vector4[] multipliers, bool changed) {
            var commands = new CommandBuffer();
            runtime.Record(commands, BakedGiView.Off, 0, occupied, moved, fresh, lights.Data, multipliers, default, changed);
            Graphics.ExecuteCommandBuffer(commands);
            commands.Release();
        }

        static float Brightness(Color c) => Mathf.Max(c.r, Mathf.Max(c.g, c.b));

        static Color[] Read(RenderTexture texture) {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(texture, 0, GraphicsFormat.R32G32B32A32_SFloat);
            request.WaitForCompletion();
            return request.GetData<Color>().ToArray();
        }
    }
}
