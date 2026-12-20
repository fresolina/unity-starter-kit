using System;
using System.Collections;
using System.Collections.Generic;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// Which rooms gather, and when the bounce stops (Docs/texel-linked-realtime-gi/design.md, The update): the rooms in view
    /// every update, the others every fourth, to the same light in the end; and once no room's light changes, nothing more.
    /// </summary>
    public class TexelLinkedGiSchedulerTests {
        static readonly Vector3 s_centre = new Vector3(400f, 3f, 700f);
        // TwoRooms' rooms as the layout orders them, by x, and then the exterior.
        const int West = 0;
        const int East = 1;

        TestScene _scene;
        TexelLinkedGiOpening _door;

        [SetUp]
        public void SetUp() {
            _scene = new TestScene();
        }

        [TearDown]
        public void TearDown() {
            _scene.Dispose();
        }

        [UnityTest]
        public IEnumerator NothingIsDispatchedWhenNothingChanges() {
            using TexelLinkedGiRuntime runtime = Runtime(Bake());
            TexelLinkedGiRuntime.DrawnLight lamp = runtime.AddLight(Lamp());
            for (int i = 0; i < TexelLinkedGiRuntime.DefaultSettleBounces && (i == 0 || runtime.WorkLeft > 0); i++) {
                Update(runtime);
                AsyncGPUReadback.WaitAllRequests();
                yield return null;
            }
            Assert.That(runtime.WorkLeft, Is.Zero, "settled");
            int gathers = runtime.Gathers, draws = runtime.Draws;
            Assert.That(gathers, Is.LessThan(TexelLinkedGiRuntime.DefaultSettleBounces / 2), "it stopped as it settled, not at the most bounces");
            for (int i = 0; i < 300; i++) {
                runtime.SetColour(lamp, Vector3.one * (1f + 0.004f * (i % 2)));
                runtime.SetSky(new SHCoefficients(new SphericalHarmonicsL2()));
                Update(runtime);
            }
            Assert.That(runtime.Gathers, Is.EqualTo(gathers));
            Assert.That(runtime.Draws, Is.EqualTo(draws));
        }

        [Test]
        public void AFlickeringLightHeldSteadyBouncesOnlyWhenSwitchedOrMoved() {
            using TexelLinkedGiRuntime runtime = Runtime(Bake());
            var lights = new TexelLinkedGiLights(runtime, null);
            var go = new GameObject("Candle");
            try {
                go.transform.position = s_centre + new Vector3(-1.5f, 1.5f, 0f);
                var light = go.AddComponent<Light>();
                light.type = LightType.Point;
                light.intensity = 2f;
                var steady = go.AddComponent<TexelLinkedGiSteadyLight>();
                steady.Intensity = 1f;
                lights.Update();
                TexelLinkedGiRuntime.DrawnLight drawn = null;
                foreach (TexelLinkedGiRuntime.DrawnLight one in runtime.Lights) {
                    if (one.Source.Kind == TexelLinkedGiLights.Kind.Point && (one.Source.Position - go.transform.position).sqrMagnitude < 1e-6f) {
                        drawn = one;
                    }
                }
                Assert.That(drawn, Is.Not.Null);
                Vector3 held = drawn.Colour;
                Assert.That(held.x, Is.GreaterThan(0f));
                for (int i = 0; i < 10; i++) {
                    light.intensity = 2f + (i % 2);
                    lights.Update();
                    Assert.That(drawn.Colour, Is.EqualTo(held), "a flicker changes nothing");
                }
                light.enabled = false;
                lights.Update();
                Assert.That(drawn.Colour, Is.EqualTo(Vector3.zero), "switched off");
                light.enabled = true;
                lights.Update();
                Assert.That(drawn.Colour, Is.EqualTo(held), "and on");
                go.transform.position += Vector3.up * 0.1f;
                lights.Update();
                Assert.That(drawn.Source.Position, Is.EqualTo(go.transform.position), "moved");
                light.intensity = 3f;
                steady.enabled = false;
                lights.Update();
                Assert.That(drawn.Colour.x, Is.GreaterThan(held.x * 2f), "without it, the light's own intensity");
            } finally {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void TheLastBitOfATexelsLightIsNoChange([Values(1, 16)] int steps) {
            // Two bright texels that light each other can flip by the last bit of the halves they are stored in for ever, which in a dim
            // room is more than the share of its mean that has settled.
            using TexelLinkedGiRuntime runtime = Runtime(Bake());
            runtime.AddLight(Lamp());
            for (int i = 0; i < 60; i++) {
                runtime.Work();
                Update(runtime);
            }
            var incoming = (GraphicsBuffer)typeof(TexelLinkedGiRuntime)
                .GetField("_incoming", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(runtime);
            var words = new uint[incoming.count * 2];
            incoming.GetData(words);
            int brightest = 0;
            for (int t = 0; t < runtime.TexelCount; t++) {
                if ((words[t * 2] & 0xFFFFu) > (words[brightest * 2] & 0xFFFFu)) {
                    brightest = t;
                }
            }
            words[brightest * 2] += (uint)steps;
            incoming.SetData(words);
            runtime.Work();
            Update(runtime);
            incoming.GetData(words);
            float change = Mathf.HalfToFloat((ushort)(words[brightest * 2 + 1] >> 16));
            Assert.That(change, steps == 1 ? Is.Zero : Is.GreaterThan(0f));
        }

        [UnityTest]
        public IEnumerator TheBounceStopsWithinFiveUpdatesOfSettling([Values(true, false)] bool on) {
            // A lamp switched on, and one switched off, whose light fades by the same share of what is left for ever.
            TexelLinkedGiData data = Bake();
            using TexelLinkedGiRuntime runtime = Runtime(data);
            TexelLinkedGiRuntime.DrawnLight lamp = runtime.AddLight(Lamp());
            runtime.SetColour(lamp, on ? Vector3.zero : Vector3.one);
            for (int i = 0; i < TexelLinkedGiRuntime.DefaultSettleBounces; i++) {
                Update(runtime);
                AsyncGPUReadback.WaitAllRequests();
                yield return null;
            }
            Assert.That(runtime.WorkLeft, Is.Zero, "settled before the switch");

            runtime.SetColour(lamp, on ? Vector3.one : Vector3.zero);
            Vector3[] last = runtime.ReadIncoming();
            float[] brightest = Means(data, last);
            int updates = 0, changed = 0;
            while (runtime.WorkLeft > 0) {
                Update(runtime);
                updates++;
                Vector3[] light = runtime.ReadIncoming();
                float[] means = Means(data, light);
                for (int t = 0; t < light.Length; t++) {
                    int room = (int)data.TexelRooms[t];
                    brightest[room] = Mathf.Max(brightest[room], means[room]);
                    float change = Mathf.Abs(light[t].x - last[t].x);
                    if (change > TexelLinkedGiRuntime.SettledChange * Mathf.Max(means[room], 0.01f * brightest[room])) {
                        changed = updates;
                    }
                }
                last = light;
                AsyncGPUReadback.WaitAllRequests();
                yield return null;
            }
            Assert.That(changed, Is.GreaterThan(3), "the light took some updates to settle");
            Assert.That(updates, Is.LessThan(TexelLinkedGiRuntime.DefaultSettleBounces), "stopped by itself");
            Assert.That(updates, Is.InRange(changed + TexelLinkedGiRuntime.SettledReads, changed + 5), $"last change over the bar in update {changed}");
        }

        [Test]
        public void ARoomOutOfViewUpdatesEveryFourthFrame() {
            TexelLinkedGiData data = Bake();
            KeepRoomsApart(data);
            using TexelLinkedGiRuntime runtime = Runtime(data);
            TexelLinkedGiRuntime.DrawnLight lamp = runtime.AddLight(Lamp());
            runtime.SetRoomsInView(new[] { false, true, false });
            Vector3[] last = runtime.ReadIncoming();
            var west = new List<int>();
            for (int i = 1; i <= 16; i++) {
                // Brighter every update, so that a room that gathers changes.
                runtime.SetColour(lamp, Vector3.one * (1f + 0.2f * i));
                Update(runtime);
                Vector3[] light = runtime.ReadIncoming();
                if (Changed(data, West, last, light)) {
                    west.Add(i);
                    Assert.That(runtime.LastGather(West), Is.EqualTo(runtime.Gathers));
                }
                Assert.That(Changed(data, East, last, light), Is.True, $"the room in view, update {i}");
                last = light;
            }
            Assert.That(west, Has.Count.EqualTo(4));
            for (int i = 1; i < west.Count; i++) {
                Assert.That(west[i] - west[i - 1], Is.EqualTo(TexelLinkedGiRuntime.HiddenInterval));
            }
        }

        [Test]
        public void TheRoomsARoomInViewGetsItsLightFromUpdateWithIt() {
            // The east room's texels link to the west room's through the doorway.
            using TexelLinkedGiRuntime runtime = Runtime(Bake());
            runtime.AddLight(Lamp());
            runtime.SetRoomsInView(new[] { false, true, false });
            for (int i = 0; i < 8; i++) {
                Update(runtime);
                Assert.That(runtime.LastGather(West), Is.EqualTo(runtime.Gathers));
            }
        }

        [UnityTest]
        public IEnumerator ARoomInViewMatchesEveryRoomEveryFrame() {
            TexelLinkedGiData data = Bake();
            using TexelLinkedGiRuntime every = Runtime(data);
            every.AddLight(Lamp());
            for (int i = 0; i < TexelLinkedGiRuntime.DefaultSettleBounces; i++) {
                Update(every);
            }
            Vector3[] expected = every.ReadIncoming();

            // Only the east room every update, though its light comes from the lamp's room.
            KeepRoomsApart(data);
            using TexelLinkedGiRuntime runtime = Runtime(data);
            runtime.AddLight(Lamp());
            runtime.SetRoomsInView(new[] { false, true, false });
            for (int i = 0; i == 0 || runtime.WorkLeft > 0; i++) {
                Update(runtime);
                AsyncGPUReadback.WaitAllRequests();
                yield return null;
            }
            Assert.That(runtime.Gathers, Is.LessThan(TexelLinkedGiRuntime.DefaultSettleBounces), "settled by itself");
            Vector3[] light = runtime.ReadIncoming();
            float[] means = Means(data, expected);
            Assert.That(means[East], Is.GreaterThan(0f));
            for (int t = 0; t < light.Length; t++) {
                int room = (int)data.TexelRooms[t];
                Assert.That(light[t].x, Is.EqualTo(expected[t].x).Within(0.01f * Mathf.Max(expected[t].x, means[room])), $"texel {t}, room {room}");
            }
        }

        [UnityTest]
        public IEnumerator AHiddenRoomHardlyProlongsTheBounce() {
            // Once the rooms in view have settled the others gather every update too: at a quarter of the rate to the end, they
            // would take four times the updates, with the rooms in view gathered in each.
            TexelLinkedGiData data = Bake();
            KeepRoomsApart(data);
            var gathers = new int[2];
            for (int hidden = 0; hidden < 2; hidden++) {
                using TexelLinkedGiRuntime runtime = Runtime(data);
                runtime.AddLight(Lamp());
                runtime.SetRoomsInView(hidden == 0 ? null : new[] { true, false, false });
                for (int i = 0; i == 0 || runtime.WorkLeft > 0; i++) {
                    Update(runtime);
                    AsyncGPUReadback.WaitAllRequests();
                    yield return null;
                }
                gathers[hidden] = runtime.Gathers;
            }
            TestContext.WriteLine($"{gathers[0]} updates with every room, {gathers[1]} with one hidden");
            Assert.That(gathers[1], Is.LessThanOrEqualTo(gathers[0] * 3 / 2), $"against {gathers[0]} with every room every update");
        }

        [Test]
        public void ACameraSeesTheRoomsThroughOpenDoorsInItsView() {
            TexelLinkedGiData data = Bake();
            using TexelLinkedGiRuntime runtime = Runtime(data);
            TexelLinkedGiLayout layout = TexelLinkedGiLayout.Of(_scene.Volume);
            Assert.That(layout.RoomNames, Is.EqualTo(new[] { "West", "East", "Exterior" }));
            var view = new TexelLinkedGiView(
                Array.ConvertAll(layout.Boxes, b => new TexelLinkedGiView.RoomBox { Bounds = b.Bounds, Room = b.Room }),
                layout.Openings, Array.ConvertAll(layout.Portals, p => new Vector2Int(p.Front, p.Back)), data.RoomCount);
            var go = new GameObject("Camera");
            try {
                var camera = go.AddComponent<Camera>();
                bool[] From(Vector3 offset, Vector3 forward) {
                    go.transform.SetPositionAndRotation(s_centre + offset, Quaternion.LookRotation(forward));
                    // Two frames on, nothing of the view before is left.
                    view.NextFrame();
                    view.NextFrame();
                    Assert.That(view.Any, Is.False);
                    view.Add(camera, runtime);
                    return (bool[])view.InView.Clone();
                }
                var west = new Vector3(-1.5f, 1.2f, 0f);
                Assert.That(From(west, Vector3.right), Is.EqualTo(new[] { true, true, false }), "towards the doorway");
                Assert.That(From(west, Vector3.left), Is.EqualTo(new[] { true, false, false }), "away from it");
                Assert.That(From(new Vector3(0f, 1.2f, 0f), Vector3.forward), Is.EqualTo(new[] { true, true, false }), "in the doorway");
                Assert.That(From(new Vector3(-8f, 1.2f, 0f), Vector3.right), Is.EqualTo(new[] { false, false, true }), "outside");
                runtime.SetOpenness(Array.IndexOf(layout.Openings, _door), 0f);
                Assert.That(From(west, Vector3.right), Is.EqualTo(new[] { true, false, false }), "a shut door");
                bool[] both = From(west, Vector3.right);
                go.transform.position = s_centre + new Vector3(1.5f, 1.2f, 0f);
                view.Add(camera, runtime);
                Assert.That(both[East], Is.False);
                Assert.That(view.InView, Is.EqualTo(new[] { true, true, false }), "two cameras, the rooms of both");
                view.NextFrame();
                Assert.That(view.InView, Is.EqualTo(new[] { true, true, false }), "a frame on, before its cameras are known: those of the frame before");
                go.transform.position = s_centre + new Vector3(-8f, 1.2f, 0f);
                view.Add(camera, runtime);
                Assert.That(view.InView, Is.EqualTo(new[] { true, true, true }), "with the first camera's");
                view.NextFrame();
                Assert.That(view.InView, Is.EqualTo(new[] { false, false, true }), "a frame further on, those before are out of view");
            } finally {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        TexelLinkedGiData Bake() {
            _door = _scene.TwoRooms(s_centre, _scene.Material(0.6f));
            return TexelLinkedGiBaker.Compute(_scene.Volume).Data;
        }

        // The data as if no room's texels linked to another's, so that a room out of view lights none in view.
        static void KeepRoomsApart(TexelLinkedGiData data) {
            int rooms = data.RoomCount + 1, words = TexelLinkedGiData.ReachWords(data.RoomCount);
            data.RoomReach = new uint[rooms * words];
            for (int r = 0; r < rooms; r++) {
                data.RoomReach[r * words + r / 32] = 1u << (r % 32);
            }
        }

        static bool Changed(TexelLinkedGiData data, int room, Vector3[] before, Vector3[] after) {
            for (int t = 0; t < after.Length; t++) {
                if (data.TexelRooms[t] == room && after[t] != before[t]) {
                    return true;
                }
            }
            return false;
        }

        // Each room's mean light by area, red.
        static float[] Means(TexelLinkedGiData data, Vector3[] light) {
            var sums = new double[data.RoomCount + 1];
            var areas = new double[data.RoomCount + 1];
            for (int t = 0; t < light.Length; t++) {
                sums[data.TexelRooms[t]] += light[t].x * data.TexelPositions[t].w;
                areas[data.TexelRooms[t]] += data.TexelPositions[t].w;
            }
            var means = new float[sums.Length];
            for (int r = 0; r < means.Length; r++) {
                means[r] = areas[r] > 0.0 ? (float)(sums[r] / areas[r]) : 0f;
            }
            return means;
        }

        // A lamp in the west room.
        static TexelLinkedGiLights.Source Lamp() =>
            TexelLinkedGiLights.Source.Point(s_centre + new Vector3(-1.2f, 1.5f, 0.3f), Color.white, 5f);

        static TexelLinkedGiRuntime Runtime(TexelLinkedGiData data) =>
            new TexelLinkedGiRuntime(Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath), data);

        static void Update(TexelLinkedGiRuntime runtime) {
            using var commands = new CommandBuffer();
            runtime.Record(commands);
            Graphics.ExecuteCommandBuffer(commands);
        }
    }
}
