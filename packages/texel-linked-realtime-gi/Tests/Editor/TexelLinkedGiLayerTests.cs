using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// Layers and compose (Docs/texel-linked-realtime-gi/design.md, Layers): a light's switch, flicker or dimming changes only
    /// its multiplier and costs no bounce; any sky is exact at once; a lamp's layer is kept only in the rooms it reaches; the
    /// bake's layers load settled; and a sun dimmed a little every frame composes only now and then.
    /// </summary>
    public class TexelLinkedGiLayerTests {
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
        public void SwitchingALightOnlyComposes() {
            _scene.TwoRooms(s_centre, _scene.Material(0.6f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            using var runtime = Runtime(data);
            TexelLinkedGiLayer lamp = runtime.AddLight(Lamp());
            runtime.SetMultiplier(lamp, Vector3.one, true);
            Settle(runtime);
            Vector3[] on = runtime.ReadIncoming();
            int gathers = runtime.Gathers, composes = runtime.Composes;

            runtime.SetMultiplier(lamp, Vector3.zero, true);
            Update(runtime, 1);
            Vector3[] off = runtime.ReadIncoming();
            runtime.SetMultiplier(lamp, Vector3.one, true);
            Update(runtime, 1);
            Vector3[] onAgain = runtime.ReadIncoming();

            Assert.That(runtime.Gathers, Is.EqualTo(gathers), "a switch bounces nothing");
            Assert.That(runtime.Composes, Is.EqualTo(composes + 2), "each switch composes once");
            float brightest = Brightest(on);
            Assert.That(brightest, Is.GreaterThan(0.01f));
            Assert.That(Brightest(off), Is.LessThan(brightest * 1e-3f), "switched off, its light is gone at once");
            for (int t = 0; t < on.Length; t++) {
                Assert.That(onAgain[t].x, Is.EqualTo(on[t].x).Within(brightest * 1e-3f), $"texel {t}: back as it was");
            }
        }

        [Test]
        public void AFlickeringLightDispatchesNoGather() {
            _scene.TwoRooms(s_centre, _scene.Material(0.6f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            using var runtime = Runtime(data);
            TexelLinkedGiLayer lamp = runtime.AddLight(Lamp());
            runtime.SetMultiplier(lamp, Vector3.one, true);
            Settle(runtime);
            Vector3[] settled = runtime.ReadIncoming();
            int gathers = runtime.Gathers;
            var random = new System.Random(7);
            float flicker = 1f;
            for (int frame = 0; frame < 60; frame++) {
                flicker = 0.6f + 0.8f * (float)random.NextDouble();
                runtime.SetMultiplier(lamp, new Vector3(flicker, 0.8f * flicker, 0.5f * flicker));
                Update(runtime, 1);
            }
            Assert.That(runtime.Gathers, Is.EqualTo(gathers), "a flicker bounces nothing");
            // The light follows the flicker to within the layer's tolerance, colour and all.
            Vector3[] light = runtime.ReadIncoming();
            float brightest = Brightest(settled);
            for (int t = 0; t < light.Length; t++) {
                Vector3 expected = Vector3.Scale(settled[t], new Vector3(flicker, 0.8f * flicker, 0.5f * flicker));
                Assert.That(light[t].x, Is.EqualTo(expected.x).Within(expected.x * 0.012f + brightest * 1e-3f), $"texel {t} red");
                Assert.That(light[t].z, Is.EqualTo(expected.z).Within(expected.z * 0.012f + brightest * 1e-3f), $"texel {t} blue");
            }
        }

        [Test]
        public void AnySkyIsExactWithoutABounce() {
            // The bake settles the sky's four patterns; any probe of L0 and L1 is their sum, at once. A runtime that worked
            // each pattern itself is the reference.
            TexelLinkedGiData data = OutdoorScene();
            using var baked = Runtime(data, true);
            using var reference = Runtime(data);
            reference.SettleBounces = TexelLinkedGiBaker.BakeBounces;
            foreach (SphericalHarmonicsL2 sky in new[] { Sky(Color.white, Vector3.up), Sky(new Color(0.2f, 0.4f, 1f), new Vector3(0.6f, 0.3f, -0.2f)) }) {
                var coefficients = new SHCoefficients(sky);
                baked.SetSky(coefficients);
                Update(baked, 1);
                reference.SetSky(coefficients);
                Update(reference, 3 * TexelLinkedGiBaker.BakeBounces);
                Vector3[] light = baked.ReadIncoming(), expected = reference.ReadIncoming();
                float brightest = Brightest(expected);
                Assert.That(brightest, Is.GreaterThan(0.1f));
                for (int t = 0; t < light.Length; t++) {
                    Assert.That(light[t].x, Is.EqualTo(expected[t].x).Within(expected[t].x * 0.01f + brightest * 2e-3f), $"texel {t} red");
                    Assert.That(light[t].z, Is.EqualTo(expected[t].z).Within(expected[t].z * 0.01f + brightest * 2e-3f), $"texel {t} blue");
                }
            }
            Assert.That(baked.Gathers, Is.Zero, "the baked sky bounces nothing");
        }

        [Test]
        public void ALampsLayerStaysInItsRooms() {
            // Two closed rooms 3 m apart: a lamp in the west one is kept there, and nothing of it is in the east one's light.
            Material grey = _scene.Material(0.6f);
            ClosedRoom("West", s_centre + new Vector3(-2.5f, 0f, 0f), grey);
            ClosedRoom("East", s_centre + new Vector3(2.5f, 0f, 0f), grey);
            _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(9f, 4f, 4f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            using var runtime = Runtime(data);
            TexelLinkedGiLayer lamp = runtime.AddLight(TexelLinkedGiLights.Source.Point(s_centre + new Vector3(-2.5f, 1.5f, 0f), Color.white, 3f));
            runtime.SetMultiplier(lamp, Vector3.one, true);
            Settle(runtime);
            int west = RoomOf(data, s_centre + new Vector3(-2.5f, 1f, 0f)), east = RoomOf(data, s_centre + new Vector3(2.5f, 1f, 0f));
            Assert.That(lamp.Rooms[west], Is.True, "kept where it shines");
            Assert.That(lamp.Rooms[east], Is.False, "not kept in the other room");
            Assert.That(lamp.Blocks[east], Is.LessThan(0), "no store in the other room");
            Vector3[] light = runtime.ReadIncoming();
            float westMost = 0f, eastMost = 0f;
            for (int t = 0; t < data.TexelCount; t++) {
                if (data.TexelRooms[t] == west) {
                    westMost = Mathf.Max(westMost, light[t].x);
                } else if (data.TexelRooms[t] == east) {
                    eastMost = Mathf.Max(eastMost, light[t].x);
                }
            }
            Assert.That(westMost, Is.GreaterThan(0.01f));
            Assert.That(eastMost, Is.Zero);
        }

        [Test]
        public void BakedLayersLoadSettled() {
            // Glowing walls, in the constant layer: loaded from the bake, the first update composes their settled light, as
            // the CPU solver bounces it.
            _scene.TwoRooms(s_centre, _scene.Material(0.6f, 0.2f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            Assert.That(data.BakedLayerCount, Is.GreaterThanOrEqualTo(5), "the sky's four patterns and the constant layer");
            using var runtime = Runtime(data, true);
            runtime.SetSky(new SHCoefficients(new SphericalHarmonicsL2()));
            Update(runtime, 1);
            Assert.That(runtime.Gathers, Is.Zero, "loaded settled, nothing bounces");
            Assert.That(runtime.EmissionLayers[0].Settled, Is.True);
            Vector3[] light = runtime.ReadIncoming();
            Vector3[] expected = TexelLinkedGiCpuSolver.Run(data, null, TexelLinkedGiBaker.BakeBounces);
            float brightest = Brightest(expected);
            Assert.That(brightest, Is.GreaterThan(0.05f));
            for (int t = 0; t < light.Length; t++) {
                Assert.That(light[t].x, Is.EqualTo(expected[t].x).Within(expected[t].x * 0.01f + brightest * 1e-3f), $"texel {t}");
            }
        }

        [Test]
        public void ASunDimmedByCloudsDoesNotComposeEveryFrame() {
            // A cloud dims the sun by 0.2 % a frame: the light texture follows it in steps of the sun layer's tolerance.
            TexelLinkedGiData data = OutdoorScene();
            using var runtime = Runtime(data);
            TexelLinkedGiLayer sun = runtime.AddLight(TexelLinkedGiLights.Source.Directional(new Vector3(0.3f, -1f, 0.2f), Color.white));
            runtime.SetMultiplier(sun, Vector3.one, true);
            Settle(runtime);
            int composes = runtime.Composes;
            float brightness = 1f;
            for (int frame = 0; frame < 100; frame++) {
                brightness *= 0.998f;
                runtime.SetMultiplier(sun, Vector3.one * brightness);
                Update(runtime, 1);
            }
            int composed = runtime.Composes - composes;
            Assert.That(composed, Is.InRange(1, 5), "a compose per 10 % of change");
            Assert.That(sun.Composed.x, Is.EqualTo(brightness).Within(sun.Composed.x * sun.Tolerance), "within the tolerance of the sun");
        }

        [Test]
        public void ALayerKeepsItsLightWhenTheStoreGrows() {
            // The store starts with room for eight layers; sixteen more lights make it grow, and a settled layer's light is
            // copied over as it was.
            _scene.TwoRooms(s_centre, _scene.Material(0.6f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            using var runtime = Runtime(data);
            TexelLinkedGiLayer lamp = runtime.AddLight(Lamp());
            runtime.SetMultiplier(lamp, Vector3.one, true);
            Settle(runtime);
            Vector3[] before = runtime.ReadLayer(lamp);
            for (int i = 0; i < 16; i++) {
                runtime.AddLight(TexelLinkedGiLights.Source.Point(s_centre + new Vector3(-1.5f + 0.2f * i, 1f, 0f), Color.white, 10f));
            }
            Update(runtime, 1);
            Vector3[] after = runtime.ReadLayer(lamp);
            Assert.That(Brightest(before), Is.GreaterThan(0.01f));
            for (int t = 0; t < before.Length; t++) {
                Assert.That(after[t], Is.EqualTo(before[t]), $"texel {t}");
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

        // A closed 2 m room whose floor's top is at the centre's height.
        void ClosedRoom(string name, Vector3 centre, Material material) {
            _scene.Slab(centre + new Vector3(0f, -0.05f, 0f), new Vector3(2.2f, 0.1f, 2.2f), material);
            _scene.Slab(centre + new Vector3(0f, 2.05f, 0f), new Vector3(2.2f, 0.1f, 2.2f), material);
            _scene.Slab(centre + new Vector3(-1.05f, 1f, 0f), new Vector3(0.1f, 2f, 2.2f), material);
            _scene.Slab(centre + new Vector3(1.05f, 1f, 0f), new Vector3(0.1f, 2f, 2.2f), material);
            _scene.Slab(centre + new Vector3(0f, 1f, -1.05f), new Vector3(2f, 2f, 0.1f), material);
            _scene.Slab(centre + new Vector3(0f, 1f, 1.05f), new Vector3(2f, 2f, 0.1f), material);
            _scene.Room(name, centre + new Vector3(0f, 1f, 0f), new Vector3(2f, 2f, 2f));
        }

        // The room of the texel nearest a point.
        static int RoomOf(TexelLinkedGiData data, Vector3 point) {
            int nearest = 0;
            float best = float.MaxValue;
            for (int t = 0; t < data.TexelCount; t++) {
                float distance = ((Vector3)data.TexelPositions[t] - point).sqrMagnitude;
                if (distance < best) {
                    best = distance;
                    nearest = t;
                }
            }
            return (int)data.TexelRooms[nearest];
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

        static TexelLinkedGiRuntime Runtime(TexelLinkedGiData data, bool loadBaked = false) {
            var runtime = new TexelLinkedGiRuntime(Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath), data, loadBaked);
            if (!loadBaked) {
                runtime.SettleBounces = 24;
            }
            return runtime;
        }

        // Updates until every layer settled, and its rooms are pruned and composed.
        static void Settle(TexelLinkedGiRuntime runtime) {
            for (int i = 0; i < 20; i++) {
                bool settled = true;
                foreach (TexelLinkedGiLayer layer in runtime.Layers) {
                    settled &= layer.Settled;
                }
                if (settled) {
                    runtime.FinishPruning();
                    Update(runtime, 1);
                    return;
                }
                Update(runtime, runtime.SettleBounces);
            }
            Assert.Fail("the layers did not settle");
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
