using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// Barringer's light map (Docs/texel-linked-realtime-gi/design.md, The update): a switched light's bounce builds up over
    /// the updates without the light being drawn again; once settled nothing is dispatched; the sky's light follows the sky; a
    /// light that moves is drawn again; and from dark the light converges within a few updates of loading.
    /// </summary>
    public class TexelLinkedGiLightMapTests {
        static readonly Vector3 s_centre = new Vector3(800f, 2f, -300f);

        TestScene _scene;

        [SetUp]
        public void SetUp() {
            _scene = new TestScene();
        }

        [TearDown]
        public void TearDown() {
            _scene.Dispose();
        }

        [Test]
        public void ASwitchedLightsBounceBuildsUpOverTheUpdates() {
            _scene.TwoRooms(s_centre, _scene.Material(0.6f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            using var reference = Runtime(data);
            reference.AddLight(Lamp());
            Settle(reference);
            Vector3[] settled = reference.ReadIncoming();

            using var runtime = Runtime(data);
            TexelLinkedGiRuntime.DrawnLight lamp = runtime.AddLight(Lamp());
            Update(runtime, 1);
            runtime.SetColour(lamp, Vector3.zero);
            Settle(runtime);
            Assert.That(Brightest(runtime.ReadIncoming()), Is.Zero, "off, it gives no light");
            int draws = runtime.Draws;

            runtime.SetColour(lamp, Vector3.one);
            Update(runtime, 1);
            float first = Brightest(runtime.ReadIncoming()), brightest = Brightest(settled);
            Assert.That(first, Is.GreaterThan(0.2f * brightest), "the first bounce is there at once");
            Assert.That(first, Is.LessThan(0.98f * brightest), "the later bounces follow");
            Settle(runtime);
            Vector3[] light = runtime.ReadIncoming();
            for (int t = 0; t < light.Length; t++) {
                Assert.That(light[t].x, Is.EqualTo(settled[t].x).Within(settled[t].x * 0.01f + brightest * 1e-3f), $"texel {t}");
            }
            Assert.That(runtime.Draws, Is.EqualTo(draws), "a switch draws nothing");
        }

        [Test]
        public void NothingIsDispatchedOnceSettled() {
            _scene.TwoRooms(s_centre, _scene.Material(0.6f, 0.2f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            using var runtime = Runtime(data);
            TexelLinkedGiRuntime.DrawnLight lamp = runtime.AddLight(Lamp());
            Settle(runtime);
            int gathers = runtime.Gathers, draws = runtime.Draws;
            for (int i = 0; i < 100; i++) {
                // A flicker inside the tolerance, and the same sky, as the volume sets them every frame.
                runtime.SetColour(lamp, Vector3.one * (1f + 0.004f * (i % 2)));
                runtime.SetSky(new SHCoefficients(new SphericalHarmonicsL2()));
                Update(runtime, 1);
            }
            Assert.That(runtime.Gathers, Is.EqualTo(gathers));
            Assert.That(runtime.Draws, Is.EqualTo(draws));
        }

        [Test]
        public void TheSkysLightFollowsTheSky() {
            // Settled under one sky, then another: as a runtime settled under the second from the start.
            TexelLinkedGiData data = OutdoorScene();
            SphericalHarmonicsL2 first = Sky(Color.white, Vector3.up), second = Sky(new Color(0.2f, 0.4f, 1f), new Vector3(0.6f, 0.3f, -0.2f));
            using var runtime = Runtime(data);
            runtime.SetSky(new SHCoefficients(first));
            Settle(runtime);
            runtime.SetSky(new SHCoefficients(second));
            Settle(runtime);
            using var reference = Runtime(data);
            reference.SetSky(new SHCoefficients(second));
            Settle(reference);
            Vector3[] light = runtime.ReadIncoming(), expected = reference.ReadIncoming();
            float brightest = Brightest(expected);
            Assert.That(brightest, Is.GreaterThan(0.1f));
            for (int t = 0; t < light.Length; t++) {
                Assert.That(light[t].x, Is.EqualTo(expected[t].x).Within(expected[t].x * 0.01f + brightest * 1e-3f), $"texel {t} red");
                Assert.That(light[t].z, Is.EqualTo(expected[t].z).Within(expected[t].z * 0.01f + brightest * 1e-3f), $"texel {t} blue");
            }
        }

        [Test]
        public void AMovedLightIsDrawnAgain() {
            _scene.TwoRooms(s_centre, _scene.Material(0.6f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            using var runtime = Runtime(data);
            TexelLinkedGiRuntime.DrawnLight lamp = runtime.AddLight(Lamp());
            Update(runtime, 1);
            Vector3[] before = runtime.ReadDirect();
            runtime.MoveLight(lamp, TexelLinkedGiLights.Source.Point(s_centre + new Vector3(1.2f, 1.5f, 0.3f), Color.white, 5f));
            Update(runtime, 1);
            Vector3[] after = runtime.ReadDirect();
            Assert.That(runtime.Draws, Is.EqualTo(2));
            // The light each room's texels receive (irradiance times area): most of it moves to the east room with the lamp,
            // some still coming back through the doorway.
            double west = 0.0, east = 0.0, westAfter = 0.0, eastAfter = 0.0;
            for (int t = 0; t < data.TexelCount; t++) {
                float area = data.TexelPositions[t].w;
                if (data.TexelPositions[t].x < s_centre.x) {
                    west += before[t].x * area;
                    westAfter += after[t].x * area;
                } else {
                    east += before[t].x * area;
                    eastAfter += after[t].x * area;
                }
            }
            Assert.That(west, Is.GreaterThan(2.0 * east), "lit in the west room");
            Assert.That(eastAfter, Is.GreaterThan(2.0 * westAfter), "moved to the east room");
        }

        [Test]
        public void ALightThatIsOffIsDrawnOnceItIsOn() {
            // Added off, moved, and reached by a door's leaf: drawn only when it is switched on, from where it then is.
            _scene.TwoRooms(s_centre, _scene.Material(0.6f));
            MeshRenderer leaf = _scene.Leaf(s_centre + new Vector3(0f, 0.9f, 0f), new Vector3(0.04f, 1.8f, 0.8f), _scene.Material(0.6f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            var moved = TexelLinkedGiLights.Source.Point(s_centre + new Vector3(1.2f, 1.5f, 0.3f), Color.white, 5f);
            using var reference = Runtime(data);
            reference.AddLight(moved);
            reference.AddBlocker(leaf.GetComponent<MeshFilter>().sharedMesh, leaf.localToWorldMatrix);
            Update(reference, 1);

            using var runtime = Runtime(data);
            TexelLinkedGiRuntime.DrawnLight lamp = runtime.AddLight(Lamp());
            runtime.SetColour(lamp, Vector3.zero);
            Update(runtime, 2);
            runtime.MoveLight(lamp, moved);
            Update(runtime, 2);
            runtime.AddBlocker(leaf.GetComponent<MeshFilter>().sharedMesh, leaf.localToWorldMatrix);
            Update(runtime, 2);
            Assert.That(runtime.Draws, Is.Zero, "off");
            runtime.SetColour(lamp, Vector3.one);
            Update(runtime, 2);
            Assert.That(runtime.Draws, Is.EqualTo(1), "drawn once, when switched on");
            Vector3[] direct = runtime.ReadDirect(), expected = reference.ReadDirect();
            float brightest = Brightest(expected);
            Assert.That(brightest, Is.GreaterThan(0f));
            for (int t = 0; t < direct.Length; t++) {
                Assert.That(direct[t].x, Is.EqualTo(expected[t].x).Within(brightest * 1e-3f), $"texel {t}");
            }
        }

        [Test]
        public void TheLightConvergesWithinTwelveUpdatesOfLoading() {
            // Nothing is baked of the light: a runtime starts dark, with a lamp, the sky and the walls' glow, and within twelve
            // updates (0.6^12, a fifth of a percent of the bounce still to come) every texel is within 1 % of its settled light.
            _scene.TwoRooms(s_centre, _scene.Material(0.6f, 0.2f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            SphericalHarmonicsL2 sky = Sky(new Color(0.3f, 0.4f, 0.6f), new Vector3(0.3f, 1f, 0.2f));
            using var reference = Runtime(data);
            reference.AddLight(Lamp());
            reference.SetSky(new SHCoefficients(sky));
            Settle(reference);
            Vector3[] settled = reference.ReadIncoming();

            using var runtime = Runtime(data);
            runtime.AddLight(Lamp());
            runtime.SetSky(new SHCoefficients(sky));
            Update(runtime, 12);
            Vector3[] light = runtime.ReadIncoming();
            float brightest = Brightest(settled);
            Assert.That(brightest, Is.GreaterThan(0.05f), "lit");
            for (int t = 0; t < settled.Length; t++) {
                Assert.That(light[t].x, Is.EqualTo(settled[t].x).Within(settled[t].x * 0.01f + brightest * 1e-3f), $"texel {t}");
            }
        }

        [Test]
        public void TheLightShownIsBlendedWithItsNeighboursOnTheSameSide() {
            // Each texel shows its incoming light blended with the neighbours the bake found on its own chart and side, 4 for
            // itself, 2 a side and 1 a corner; with the filter off, its own. The bounce itself is never filtered.
            _scene.TwoRooms(s_centre, _scene.Material(0.6f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            using var runtime = Runtime(data);
            runtime.AddLight(Lamp());
            Settle(runtime);
            Vector3[] incoming = runtime.ReadIncoming();
            Color[] shown = runtime.ReadLight();
            int width = runtime.LightTexture.width;
            var atPixel = new System.Collections.Generic.Dictionary<uint, int>();
            for (int t = 0; t < data.TexelCount; t++) {
                atPixel[data.TexelPixels[t]] = t;
            }
            float brightest = Brightest(incoming);
            int blended = 0;
            for (int t = 0; t < data.TexelCount; t++) {
                uint pixel = data.TexelPixels[t];
                int x = (int)(pixel & 0xFFFF), y = (int)(pixel >> 16);
                Vector3 sum = 4f * incoming[t];
                float total = 4f;
                for (int k = 0; k < 9; k++) {
                    if (k == 4 || ((data.TexelSides[t] >> k) & 1u) == 0u) continue;
                    uint other = (uint)(x + k % 3 - 1) | ((uint)(y + k / 3 - 1) << 16);
                    float weight = k % 2 == 1 ? 2f : 1f;
                    sum += weight * incoming[atPixel[other]];
                    total += weight;
                }
                Vector3 expected = sum / total;
                Assert.That(shown[y * width + x].r, Is.EqualTo(expected.x).Within(expected.x * 0.005f + brightest * 1e-3f), $"texel {t}");
                if (Mathf.Abs(expected.x - incoming[t].x) > 0.02f * incoming[t].x) blended++;
            }
            Assert.That(blended, Is.GreaterThan(data.TexelCount / 10), "the filter evens something out");

            runtime.Filter = false;
            Settle(runtime);
            shown = runtime.ReadLight();
            for (int t = 0; t < data.TexelCount; t++) {
                uint pixel = data.TexelPixels[t];
                Assert.That(shown[(int)(pixel >> 16) * width + (int)(pixel & 0xFFFF)].r, Is.EqualTo(incoming[t].x).Within(incoming[t].x * 0.005f + brightest * 1e-3f), $"off, texel {t}");
            }
        }

        // A lamp in the west room of TwoRooms.
        static TexelLinkedGiLights.Source Lamp() =>
            TexelLinkedGiLights.Source.Point(s_centre + new Vector3(-1.2f, 1.5f, 0.3f), Color.white, 5f);

        // A ground slab with a small shed on it, under the sky.
        TexelLinkedGiData OutdoorScene() {
            Material grey = _scene.Material(0.5f);
            _scene.Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(8f, 0.1f, 8f), grey);
            _scene.Slab(s_centre + new Vector3(0f, 1f, 0f), new Vector3(0.2f, 2f, 3f), grey);
            _scene.Slab(s_centre + new Vector3(1f, 2.05f, 0f), new Vector3(2.2f, 0.1f, 3f), grey);
            _scene.MakeVolume(s_centre + new Vector3(0f, 1.5f, 0f), new Vector3(9f, 4f, 9f), texelSize: 0.5f, exteriorTexelSize: 0.5f);
            return TexelLinkedGiBaker.Compute(_scene.Volume).Data;
        }

        static SphericalHarmonicsL2 Sky(Color colour, Vector3 towards) {
            var sky = new SphericalHarmonicsL2();
            sky.AddAmbientLight(colour * 0.5f);
            sky.AddDirectionalLight(towards.normalized, colour, 1f);
            return sky;
        }

        static float Brightest(Vector3[] light) {
            float brightest = 0f;
            foreach (Vector3 c in light) {
                brightest = Mathf.Max(brightest, c.x);
            }
            return brightest;
        }

        // A runtime starting dark, that bounces 64 times after a change.
        static TexelLinkedGiRuntime Runtime(TexelLinkedGiData data) =>
            new TexelLinkedGiRuntime(Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath), data);

        // Updates until the runtime has no bounces left.
        static void Settle(TexelLinkedGiRuntime runtime) {
            Update(runtime, 1);
            for (int i = 0; i < 1000 && runtime.WorkLeft > 0; i++) {
                Update(runtime, 1);
            }
            Assert.That(runtime.WorkLeft, Is.Zero, "settled");
        }

        static void Update(TexelLinkedGiRuntime runtime, int updates) {
            using var commands = new CommandBuffer();
            for (int i = 0; i < updates; i++) {
                commands.Clear();
                runtime.Record(commands);
                Graphics.ExecuteCommandBuffer(commands);
            }
        }
    }
}
