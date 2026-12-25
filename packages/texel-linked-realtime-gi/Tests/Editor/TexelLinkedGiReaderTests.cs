using System;
using System.Collections.Generic;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// Objects without texels (Docs/texel-linked-realtime-gi/design.md, Moving objects): each takes the light of the room it
    /// stands in from the probes, on the sides that face an opening the light from beyond it, and none through a shut door. Two rooms side by
    /// side with a doorway and a door (TestScene.TwoRooms), and a hut with a front door.
    /// </summary>
    public class TexelLinkedGiReaderTests {
        static readonly Vector3 s_centre = new Vector3(300f, 2f, -500f);
        static readonly Vector3[] s_sides = {
            Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back, new Vector3(0.6f, 0.8f, 0f), new Vector3(0.6f, 0f, -0.8f), new Vector3(-0.6f, -0.8f, 0f),
        };

        readonly List<Object> _created = new List<Object>();
        readonly List<GraphicsBuffer> _buffers = new List<GraphicsBuffer>();
        TestScene _scene;
        TexelLinkedGiOpening _door;
        TexelLinkedGiBaker.Result _bake;
        float _sky;

        [SetUp]
        public void SetUp() {
            _sky = 0f;
            if (!SystemInfo.supportsComputeShaders) {
                Assert.Ignore("This machine cannot run compute shaders.");
            }
            _scene = new TestScene();
        }

        [TearDown]
        public void TearDown() {
            foreach (Object created in _created) {
                if (created != null) {
                    Object.DestroyImmediate(created);
                }
            }
            _created.Clear();
            _buffers.ForEach(buffer => buffer.Release());
            _buffers.Clear();
            _scene?.Dispose();
        }

        [Test]
        public void AReaderInAGlowingRoomGetsTheRoomsLight() {
            // Every surface sends 0.1 / (1 - 0.5), from every side, in both rooms: on its way through the doorway nothing may change either.
            Bake(_scene.Material(0.5f, 0.1f));
            using TexelLinkedGiRuntime runtime = Runtime();
            foreach (Vector3 at in new[] { new Vector3(-1f, 1f, 0f), new Vector3(-1.8f, 0.1f, 0.8f), new Vector3(1.3f, 1.9f, -0.5f), new Vector3(-0.3f, 1f, 0.1f), new Vector3(-0.02f, 0.5f, 0.2f), new Vector3(0.1f, 1f, 0f) }) {
                Vector4[] light = Settled(runtime, at);
                foreach (Vector3 side in s_sides) {
                    Assert.That(OnASide(light, side), Is.EqualTo(0.2f).Within(0.01f), $"at {at}, facing {side}");
                }
            }
        }

        [Test]
        public void ALampedRoomsLightComesFromItsLitSide() {
            // A spot on the west room's west wall: a reader in the middle receives more on its west side.
            Bake(_scene.Material(0.6f));
            using TexelLinkedGiRuntime runtime = Runtime();
            runtime.AddLight(TexelLinkedGiLights.Source.Spot(s_centre + new Vector3(-0.8f, 1f, 0f), Vector3.left, Color.white, 4f, 60f, 50f));
            Vector4[] light = Settled(runtime, new Vector3(-1f, 1f, 0f));
            float west = OnASide(light, Vector3.left);
            Assert.That(west, Is.GreaterThan(0f));
            Assert.That(OnASide(light, Vector3.right), Is.LessThan(0.5f * west), "away from the lit wall");
        }

        [Test]
        public void EachSideOfAReaderTakesTheLightOfTheRoomItFaces() {
            // The west room glows evenly, the east one is black, and nothing reflects: a surface is as light as the glowing room is large in its view, whichever room it stands
            // in, and that rays tell. A reader that took both rooms' light on all of its sides glowed in the dark one.
            const float glow = 0.2f;
            Bake(_scene.TwoRooms(s_centre, _scene.Material(0f, glow), _scene.Material(0f)));
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            var doorway = new TexelLinkedGiDoorway(_door);
            float worst = 0f;
            foreach (float z in new[] { 0f, 0.25f }) {
                foreach (float x in new[] { -0.8f, -0.4f, -0.15f, -0.03f, 0f, 0.03f, 0.15f, 0.4f, 0.8f }) {
                    var at = new Vector3(x, 1f, z);
                    Vector4[] light = Light(runtime, readers, at);
                    foreach (Vector3 side in s_sides) {
                        float through = TexelLinkedGiOpeningViewTests.Rays(s_centre + at, side, doorway).fills, expected = x <= 0f ? 1f - through : through;
                        worst = Mathf.Max(worst, Mathf.Abs(OnASide(light, side) / glow - expected));
                        Assert.That(OnASide(light, side) / glow, Is.EqualTo(expected).Within(0.13f), $"at {at}, facing {side}");
                    }
                    // Turned away from the glow, in the dark room or at its door.
                    if (x >= 0f) {
                        Assert.That(OnASide(light, Vector3.right) / glow, Is.LessThan(0.01f), $"its dark side at {at}");
                    }
                }
            }
            TestContext.WriteLine($"off by {worst:P1} of the glowing room's light at most");
        }

        [Test]
        public void AReaderCarriedThroughADoorChangesSmoothly() {
            Bake(_scene.Material(0.6f));
            using TexelLinkedGiRuntime runtime = Runtime();
            runtime.AddLight(TexelLinkedGiLights.Source.Point(s_centre + new Vector3(-1.4f, 1.6f, 0.5f), Color.white, 6f));
            (float first, float last, _, float largest) = Carried(runtime, new Vector3(-1f, 1f, 0f), new Vector3(1f, 1f, 0f));
            Assert.That(last, Is.LessThan(0.6f * first), "the far room is darker");
            // 2 cm a frame: a brisk walk at 72 frames a second.
            Assert.That(largest, Is.LessThan(0.05f * first));
        }

        [Test]
        public void BetweenTheHalvesOfADoorwayAReaderChangesSmoothly() {
            // The same doorway as two openings side by side, one of them the other way round: through the middle, half of it to the left and half to the right.
            _scene.TwoRooms(s_centre, _scene.Material(0.6f)).gameObject.SetActive(false);
            _scene.Opening(s_centre + new Vector3(0f, 0f, -0.2f), Vector3.right, new Vector2(0.4f, 1.8f), 0.1f);
            _scene.Opening(s_centre + new Vector3(0f, 0f, 0.2f), Vector3.left, new Vector2(0.4f, 1.8f), 0.1f);
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            using TexelLinkedGiRuntime runtime = Runtime();
            runtime.AddLight(TexelLinkedGiLights.Source.Point(s_centre + new Vector3(-1.4f, 1.6f, 0.5f), Color.white, 6f));
            foreach (float z in new[] { 0f, 0.15f }) {
                (float first, _, _, float largest) = Carried(runtime, new Vector3(-1f, 1f, z), new Vector3(1f, 1f, z));
                Assert.That(largest, Is.LessThan(0.05f * first), $"{z:F2} m from the middle");
            }
        }

        [Test]
        public void AReaderCarriedOutdoorsChangesSmoothly() {
            // From a dim hut under a white sky to where it has the open sky's light, the same on every side, as any object there.
            BakeHut(_scene.Material(0.3f));
            using TexelLinkedGiRuntime runtime = Runtime();
            WhiteSky(runtime);
            Assert.That(Carried(runtime, new Vector3(0f, 1f, 0f), new Vector3(6.5f, 1f, 0f)).largest, Is.LessThan(0.06f), "of the sky's light");
            TexelLinkedGiReaders readers = Readers(runtime);
            Vector4[] far = Light(runtime, readers, new Vector3(11f, 1f, 0f));
            Assert.That(far[8].x, Is.EqualTo(1f), "too far from the door for a light of its own");
            Assert.That(far[0].magnitude, Is.LessThan(1e-4f), "but for the open sky's");
            Assert.That(far[6], Is.EqualTo(Vector4.zero));
            Assert.That(far[7], Is.EqualTo(Vector4.zero));
            // Before the open door it is as dark on the side that looks into the hut as the door is large in its view, and lit by the sky on the others.
            var before = new Vector3(1.4f, 1f, 0f);
            Vector4[] light = Light(runtime, readers, before);
            float into = OnASide(light, Vector3.left), door = TexelLinkedGiOpeningViewTests.Rays(s_centre + before, Vector3.left, new TexelLinkedGiDoorway(_door)).fills;
            TestContext.WriteLine($"30 cm before the door, which fills {door:P0} of its view, the side facing it gets {into:F2}, the one turned away {OnASide(light, Vector3.right):F2}");
            Assert.That(into, Is.LessThan(1.15f - door));
            Assert.That(OnASide(light, Vector3.right), Is.GreaterThan(0.8f));
            // Farther out the hut's walls still hide much of the sky from that side.
            Assert.That(OnASide(Light(runtime, readers, new Vector3(2f, 1f, 0f)), Vector3.left), Is.LessThan(0.6f), "90 cm before the wall");
            // Round the corner, 20 cm from the walls, where one site after the other loses sight of it.
            Assert.That(Carried(runtime, new Vector3(1.3f, 1f, 0f), new Vector3(1.3f, 1f, 1.3f)).largest, Is.LessThan(0.06f));
            Assert.That(Carried(runtime, new Vector3(1.3f, 1f, 1.3f), new Vector3(-0.8f, 1f, 1.3f)).largest, Is.LessThan(0.09f));
        }

        [Test]
        public void AReaderCarriedFromOneWallsOpeningToAnothersChangesSmoothly() {
            // By day, from the open door to the window round the corner: half way neither is told apart from the room, so that it does not show which of the two is.
            _scene.Hut(s_centre, _scene.Material(0.1f), window: true);
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            using TexelLinkedGiRuntime runtime = Runtime();
            WhiteSky(runtime);
            (_, _, float brightest, float largest) = Carried(runtime, new Vector3(0.8f, 1.2f, -0.2f), new Vector3(-0.2f, 1.2f, 0.8f));
            Assert.That(largest, Is.LessThan(0.05f * brightest));
        }

        [Test]
        public void AReaderCarriedAlongAWallWithThreeOpeningsChangesSmoothly() {
            // By day past a window, a doorway and another window: in the dim room behind them, and outdoors close to the wall, from the open sky and back to it.
            _scene.Front(s_centre, _scene.Material(0.3f));
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            using TexelLinkedGiRuntime runtime = Runtime();
            WhiteSky(runtime);
            foreach ((float x, float end) in new[] { (0f, 2.9f), (0.5f, 2.9f), (0.8f, 2.9f), (1.25f, 5.5f), (1.6f, 5.5f) }) {
                (_, _, float brightest, float largest) = Carried(runtime, new Vector3(x, 1.2f, -end), new Vector3(x, 1.2f, end));
                // A surface 20 cm from the wall sees 5 % more of the doorway with each 2 cm past its edge.
                Assert.That(largest, Is.LessThan(0.055f * brightest), $"{Mathf.Abs(x - 1.05f) - 0.05f:F2} m from the wall");
            }
        }

        [Test]
        public void AClosetWithoutProbesIsNotLitByTheSky() {
            // A board fills the middle of it, where its probe sites would stand. By day too an object sees in it what its own room's see, and what stands in its doorway still follows the door.
            const float room = 0.05f, closet = 0.02f;
            _scene.Slab(s_centre + new Vector3(0.275f, 1f, 0f), new Vector3(0.1f, 2f, 2f), _scene.Material(0f, closet));
            Bake(_scene.TwoRooms(s_centre, _scene.Material(0f, room), _scene.Material(0f, closet), 0.45f));
            Assert.That(Array.FindAll(_bake.Data.ProbePositions, site => site.w == 1f), Is.Empty);
            using TexelLinkedGiRuntime runtime = Runtime();
            WhiteSky(runtime);
            TexelLinkedGiReaders readers = Readers(runtime);
            foreach (float x in new[] { -0.6f, -0.3f, -0.1f, -0.02f }) {
                Assert.That(OnASide(Light(runtime, readers, new Vector3(x, 1f, 0f)), Vector3.right), Is.InRange(closet - 0.003f, room + 0.003f), $"at {x}");
            }
            runtime.SetOpenness(0, 0f);
            Assert.That(OnASide(Light(runtime, readers, new Vector3(-0.02f, 1f, 0f)), Vector3.right), Is.LessThan(room + 0.003f), "at the shut door");
        }

        [Test]
        public void WhatStandsInAShallowClosetHasItsLight([Values(0.2f, 0.45f, 0.8f)] float depth) {
            // By day behind its shut door: the closet's own walls light it, not the sky.
            const float closet = 0.02f;
            Bake(_scene.TwoRooms(s_centre, _scene.Material(0f, 0.05f), _scene.Material(0f, closet), depth));
            Vector4[] sites = Array.FindAll(_bake.Data.ProbePositions, site => site.w == 1f);
            Assert.That(sites, Is.Not.Empty);
            Assert.That(sites, Is.All.Matches<Vector4>(site => Mathf.Abs(site.x - s_centre.x - 0.05f - 0.5f * depth) < 0.001f), "in the middle of its depth");
            using TexelLinkedGiRuntime runtime = Runtime();
            WhiteSky(runtime);
            runtime.SetOpenness(0, 0f);
            Vector4[] light = Settled(runtime, new Vector3(0.05f + 0.5f * depth, 1f, 0f));
            foreach (Vector3 side in new[] { Vector3.right, Vector3.forward, Vector3.back }) {
                Assert.That(OnASide(light, side), Is.EqualTo(closet).Within(0.004f), $"facing {side}");
            }
            Assert.That(OnASide(light, Vector3.left), Is.LessThan(closet + 0.004f), "facing the door");
        }

        [Test]
        public void ManyReadersGetWhatEachGetsAlone() {
            // More than their buffers hold at first, all over two rooms and the doorway between them.
            Bake(_scene.TwoRooms(s_centre, _scene.Material(0.3f, 0.2f), _scene.Material(0.6f)));
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            var points = new List<Vector3>();
            for (int i = 0; i < 160; i++) {
                points.Add(s_centre + new Vector3((i / 8 - 9.5f) * 0.2f, 0.4f + i % 4 * 0.4f, i % 8 < 4 ? -0.3f : 0.7f));
            }
            for (int i = 0; i < 3; i++) {
                Light(runtime, readers, Vector3.up);
            }
            readers.SetPoints(points, 0.1f);
            Read(runtime);
            Assert.That(runtime.ReaderCount, Is.EqualTo(points.Count));
            var all = new Vector4[points.Count * TexelLinkedGiRuntime.ReaderVectors];
            runtime.ReaderLight.GetData(all, 0, 0, all.Length);
            for (int i = 0; i < points.Count; i++) {
                Vector4[] alone = Light(runtime, readers, points[i] - s_centre);
                for (int vector = 0; vector < alone.Length; vector++) {
                    Assert.That((all[i * alone.Length + vector] - alone[vector]).magnitude, Is.LessThan(1e-4f), $"reader {i} at {points[i] - s_centre}, vector {vector}");
                }
            }
        }

        [Test]
        public void ALitRoomsLightFallsOutThroughItsDoor() {
            // A glowing hut in the dark: outdoors only the side of an object that faces the door is lit, and by as much as it sees of it.
            const float glow = 0.2f;
            BakeHut(_scene.Material(0f, glow));
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            foreach (float x in new[] { 1.15f, 1.4f, 2f }) {
                var at = new Vector3(x, 1f, 0f);
                float door = TexelLinkedGiOpeningViewTests.Rays(s_centre + at, Vector3.left, new TexelLinkedGiDoorway(_door)).fills;
                Vector4[] light = Light(runtime, readers, at);
                // The hut glows outside too, and its walls fill what the door leaves.
                Assert.That(OnASide(light, Vector3.left) / glow, Is.InRange(door - 0.1f, 1.05f), $"facing the door at {at}");
                Assert.That(OnASide(light, Vector3.right) / glow, Is.LessThan(0.08f), $"facing the night at {at}");
            }
        }

        [Test]
        public void TheOpeningsOfAWallAreSeenAsOne() {
            // The two halves of a wide doorway and a window beside it, all in one wall: carried along before them, a reader goes over from one to the next without a step,
            // whichever is the larger in its view.
            _scene.TwoRooms(s_centre, _scene.Material(0.6f)).gameObject.SetActive(false);
            TexelLinkedGiOpening left = _scene.Opening(s_centre + new Vector3(0f, 0f, -1f), Vector3.right, new Vector2(0.8f, 1.8f), 0.1f);
            // The other one the other way round: its front is this one's back.
            TexelLinkedGiOpening right = _scene.Opening(s_centre + new Vector3(0f, 0f, -0.2f), Vector3.left, new Vector2(0.8f, 1.8f), 0.1f);
            TexelLinkedGiOpening window = _scene.Opening(s_centre + new Vector3(0f, 0.6f, 0.8f), Vector3.right, new Vector2(0.6f, 0.8f), 0.1f);
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            var openings = new TexelLinkedGiSites.Through[3];
            int last = Array.IndexOf(_bake.Layout.Openings, window);
            for (float z = -0.95f; z <= 0.95f; z += 0.02f) {
                Vector3 at = s_centre + new Vector3(-0.3f, 1f, z);
                TexelLinkedGiReaders.Outlook outlook = readers.OutlookOf(at, openings);
                Assert.That(outlook.Beyond, Is.EqualTo(1));
                Assert.That(outlook.Apart, Is.EqualTo(1f), "none is another's rival");
                Assert.That(openings[0].Left + openings[1].Left + openings[2].Left, Is.EqualTo(1f).Within(1e-4f));
                Assert.That(openings[0].Right + openings[1].Right + openings[2].Right, Is.EqualTo(1f).Within(1e-4f));
                foreach (Vector3 side in new[] { Vector3.right, Vector3.forward, Vector3.back }) {
                    float all = TexelLinkedGiOpeningViewTests.Rays(at, side, new TexelLinkedGiDoorway(left), new TexelLinkedGiDoorway(right), new TexelLinkedGiDoorway(window)).fills;
                    Assert.That(Filled(outlook.Left, outlook.Right, side), Is.EqualTo(all).Within(0.09f), $"at {z}, facing {side}");
                }
            }
            Assert.That(Mathf.Max(openings[last].Left, openings[last].Right), Is.GreaterThan(0.95f), "at last the window has a side to itself");
        }

        [Test]
        public void AShutDoorBesideAnOpenWindowIsDark() {
            // By day, in a dim room whose doorway is shut and whose windows, either side of it, are open: what faces the door is not lit as if the light came through that, but
            // what faces a window is by as much as it sees of it.
            _scene.Front(s_centre, _scene.Material(0.1f));
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            using TexelLinkedGiRuntime runtime = Runtime();
            WhiteSky(runtime);
            TexelLinkedGiOpening[] openings = _bake.Layout.Openings;
            int door = Array.FindIndex(openings, opening => opening.Size.y > 1.5f);
            runtime.SetOpenness(door, 0f);
            TexelLinkedGiReaders readers = Readers(runtime);
            foreach (Vector3 at in new[] { new Vector3(0.7f, 1.2f, 0f), new Vector3(0.7f, 1.2f, 0.4f), new Vector3(0.3f, 1.2f, 0.8f) }) {
                Vector4[] light = Light(runtime, readers, at);
                foreach (Vector3 side in new[] { Vector3.right, Vector3.forward, Vector3.back }) {
                    float seen = 0f;
                    foreach (TexelLinkedGiOpening opening in openings) {
                        seen += opening == openings[door] ? 0f : TexelLinkedGiOpeningViewTests.Rays(s_centre + at, side, new TexelLinkedGiDoorway(opening)).fills;
                    }
                    TestContext.WriteLine($"at {at}, facing {side}: {OnASide(light, side):F3}, of the sky it sees {seen:F3}");
                    Assert.That(OnASide(light, side), Is.InRange(0.7f * seen - 0.005f, 0.015f + 1.3f * seen), $"at {at}, facing {side}");
                }
            }
        }

        [Test]
        public void AShutDoorKeepsNothingFromAWindowInAnotherWall() {
            // Right before the shut door, which fills far more of its view, an object still sees the window as it is: bright on the sides that face it, and dark on the others.
            _scene.Hut(s_centre, _scene.Material(0.1f), window: true);
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            using TexelLinkedGiRuntime runtime = Runtime();
            WhiteSky(runtime);
            TexelLinkedGiOpening[] openings = _bake.Layout.Openings;
            int door = Array.FindIndex(openings, opening => opening.Size.y > 1f);
            runtime.SetOpenness(door, 0f);
            TexelLinkedGiReaders readers = Readers(runtime);
            foreach (Vector3 at in new[] { new Vector3(0.7f, 1.2f, -0.2f), new Vector3(0.7f, 1f, 0.2f) }) {
                Vector4[] light = Light(runtime, readers, at);
                foreach (Vector3 side in new[] { Vector3.forward, Vector3.left, Vector3.right, Vector3.back }) {
                    float seen = TexelLinkedGiOpeningViewTests.Rays(s_centre + at, side, new TexelLinkedGiDoorway(openings[1 - door])).fills;
                    TestContext.WriteLine($"at {at}, facing {side}: {OnASide(light, side):F3}, of the sky it sees {seen:F3}");
                    Assert.That(OnASide(light, side), Is.InRange(0.85f * seen, 0.01f + 1.15f * seen), $"at {at}, facing {side}");
                }
            }
        }

        [Test]
        public void WhatFacesAlongAWallSeesTheOpeningsOnItsSide() {
            // Between a doorway and a window of a dim room by day: each lights the side turned to it, however much more the other one fills of the view.
            _scene.Front(s_centre, _scene.Material(0.1f));
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            using TexelLinkedGiRuntime runtime = Runtime();
            WhiteSky(runtime);
            TexelLinkedGiReaders readers = Readers(runtime);
            foreach (Vector3 at in new[] { new Vector3(-0.5f, 1.2f, -0.6f), new Vector3(0f, 1.2f, 0.9f), new Vector3(-0.5f, 1.2f, 1.4f) }) {
                Vector4[] light = Light(runtime, readers, at);
                foreach (Vector3 side in new[] { Vector3.right, Vector3.forward, Vector3.back }) {
                    float seen = TexelLinkedGiOpeningViewTests.Rays(s_centre + at, side, Array.ConvertAll(_bake.Layout.Openings, opening => new TexelLinkedGiDoorway(opening))).fills;
                    TestContext.WriteLine($"at {at}, facing {side}: {OnASide(light, side):F3}, of the sky it sees {seen:F3}");
                    Assert.That(OnASide(light, side), Is.InRange(0.7f * seen, 0.03f + 1.3f * seen), $"at {at}, facing {side}");
                }
            }
        }

        [Test]
        public void ADoorAjarBesideAnOpenWindowIsAsDarkAsItIsShut() {
            // Each side gets the light of the openings that lie there: the window's stays as it is while the door beside it swings, and the door's follows how far that is open.
            _scene.Front(s_centre, _scene.Material(0.05f));
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            using TexelLinkedGiRuntime runtime = Runtime();
            WhiteSky(runtime);
            TexelLinkedGiReaders readers = Readers(runtime);
            TexelLinkedGiOpening[] openings = _bake.Layout.Openings;
            int door = Array.FindIndex(openings, opening => opening.Size.y > 1.5f);
            float Fills(Vector3 at, Vector3 side, bool ofTheDoor) => TexelLinkedGiOpeningViewTests.Rays(s_centre + at, side,
                Array.ConvertAll(Array.FindAll(openings, opening => opening == openings[door] == ofTheDoor), opening => new TexelLinkedGiDoorway(opening))).fills;
            foreach (Vector3 at in new[] { new Vector3(0.6f, 1.2f, 0.9f), new Vector3(0.3f, 1.2f, -0.8f), new Vector3(0.75f, 1.2f, 0.85f) }) {
                Vector3 toWindow = at.z > 0f ? Vector3.forward : Vector3.back;
                foreach (float open in new[] { 0f, 0.02f, 0.05f, 0.1f, 0.25f, 0.6f, 1f }) {
                    runtime.SetOpenness(door, open);
                    Vector4[] light = Light(runtime, readers, at);
                    foreach (Vector3 side in new[] { toWindow, -toWindow }) {
                        float seen = Fills(at, side, false) + open * Fills(at, side, true);
                        TestContext.WriteLine($"at {at}, the door {open:P0} open, facing the {(side == toWindow ? "window" : "door")}: {OnASide(light, side):F3}, of the sky it sees {seen:F3}");
                        Assert.That(OnASide(light, side), Is.InRange(0.7f * seen - 0.003f, 0.02f + 1.35f * seen), $"at {at}, {open:P0} open, facing {side}");
                    }
                }
            }
        }

        [Test]
        public void TheSkyLightsTheTopOfAReaderInsideADoor() {
            // Through a door that looks out on dark ground under a bright sky, what faces up sees the sky and what faces down the ground.
            BakeHut(_scene.Material(0f), () => {
                _scene.Slab(s_centre + new Vector3(0f, -0.15f, 0f), new Vector3(30f, 0.1f, 30f), _scene.Material(0f));
                _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(31f, 4f, 31f));
            });
            using TexelLinkedGiRuntime runtime = Runtime();
            WhiteSky(runtime);
            TexelLinkedGiReaders readers = Readers(runtime);
            foreach (float x in new[] { 0.6f, 0.2f, -0.3f }) {
                Vector4[] light = Light(runtime, readers, new Vector3(x, 0.9f, 0f));
                float up = OnASide(light, Vector3.up), down = OnASide(light, Vector3.down);
                // Above the horizon it sees nothing but sky through the door, and below it nothing but ground.
                float sky = TexelLinkedGiOpeningViewTests.Rays(s_centre + new Vector3(x, 0.9f, 0f), Vector3.up, new TexelLinkedGiDoorway(_door)).fills;
                TestContext.WriteLine($"{1.05f - x:F2} m inside the door: up {up:F3}, of the sky it sees {sky:F3}, down {down:F3}, to it {OnASide(light, Vector3.right):F3}");
                Assert.That(up, Is.GreaterThan(1.5f * down), $"at {x}");
            }
        }

        [Test]
        public void OutThroughAThinWallAReaderDoesNotBlink() {
            // Of planks 2 cm thick: right outside, the room's box is still within reach of its wall's thickness, but what stands before the opening is outdoors.
            Bake(_scene.Material(0.6f));
            TexelLinkedGiOpening thin = _scene.Opening(s_centre, Vector3.right, new Vector2(0.8f, 1.8f), 0.02f);
            using TexelLinkedGiRuntime runtime = Runtime();
            var box = new Bounds(s_centre + new Vector3(-1.01f, 1f, 0f), new Vector3(2f, 2f, 2f));
            var readers = new TexelLinkedGiReaders(runtime, new[] { new TexelLinkedGiView.RoomBox { Bounds = box, Room = 0 } }, new[] { thin }, new[] { new Vector2Int(0, 2) }, 2, _scene.Volume.Bounds,
                _bake.Receivers, 100u);
            var openings = new TexelLinkedGiSites.Through[1];
            for (float x = -0.1f; x <= 0.1f; x += 0.005f) {
                Assert.That(readers.OutlookOf(s_centre + new Vector3(x, 1f, 0f), openings).Room, Is.EqualTo(x <= 1e-4f ? 0 : 2), $"at {x}");
            }
            Assert.That(readers.OutlookOf(s_centre + new Vector3(0.03f, 1f, 0.7f), openings).Room, Is.Zero, "beside it, within 5 cm of the room, as what hangs on its wall is");
        }

        [Test]
        public void WhatStandsInADoorwayFollowsItsDoor() {
            // An object found in the scene, which does not move while the door swings, has the light that one put there now would have.
            Bake(_scene.TwoRooms(s_centre, _scene.Material(0f, 0.2f), _scene.Material(0f)));
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime), fresh = Readers(runtime);
            MeshRenderer ball = Ball(_scene.Material(0.5f));
            var at = new Vector3(0.03f, 1f, 0f);
            ball.transform.position = s_centre + at;
            float before = 0.21f;
            foreach (float open in new[] { 1f, 0.75f, 0.5f, 0.25f, 0.05f, 0f }) {
                runtime.SetOpenness(0, open);
                readers.Update();
                float found = OnASide(Read(runtime), Vector3.left);
                Assert.That(readers.Count, Is.EqualTo(1));
                Assert.That(found, Is.EqualTo(OnASide(Light(runtime, fresh, at, ball.bounds.extents.magnitude), Vector3.left)).Within(1e-4f), $"{open:P0} open");
                // So much of what there is as one gets through the door: half open, it is past its leaf.
                Assert.That(found, Is.InRange(0.17f * open, Mathf.Min(before + 0.003f, 0.42f * open + 0.001f)), $"{open:P0} open");
                before = found;
            }
            Assert.That(before, Is.LessThan(0.002f), "none once it is shut");
            readers.Release();
        }

        [Test]
        public void WhatStandsStillFollowsADoorAsWhatIsPutThereNow() {
            // An object found in the scene, through a whole swing and back: before the door, off to its side, and across from it with a window in another wall that hardly shows. Which
            // of the two counts changes on the way.
            Bake(_scene.TwoRooms(s_centre, _scene.Material(0f, 0.2f), _scene.Material(0.3f)));
            TexelLinkedGiOpening window = _scene.Opening(s_centre + new Vector3(1.05f, 0.88f, 1f), Vector3.forward, new Vector2(0.24f, 0.24f), 0.1f);
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders Both() => new TexelLinkedGiReaders(runtime, Array.ConvertAll(_bake.Layout.Boxes, b => new TexelLinkedGiView.RoomBox { Bounds = b.Bounds, Room = b.Room }),
                new[] { _door, window }, new[] { new Vector2Int(0, 1), new Vector2Int(1, 2) }, _bake.Data.RoomCount, _scene.Volume.Bounds, _bake.Receivers, 100u);
            foreach (Vector3 at in new[] { new Vector3(1.05f, 1f, 0f), new Vector3(0.3f, 1f, 0.2f), new Vector3(1.4f, 0.6f, -0.7f), new Vector3(1.05f, 1f, 0.75f) }) {
                TexelLinkedGiReaders readers = Both(), fresh = Both();
                MeshRenderer ball = Ball(_scene.Material(0.5f));
                ball.transform.position = s_centre + at;
                runtime.SetOpenness(0, 0f);
                foreach (float open in new[] { 0f, 0.02f, 0.04f, 0.06f, 0.12f, 0.3f, 0.7f, 1f, 0.4f, 0.05f, 0.03f, 0f }) {
                    runtime.SetOpenness(0, open);
                    readers.Update();
                    Assert.That(readers.Count, Is.EqualTo(1));
                    Read(runtime);
                    Vector4[] found = Read(runtime), now = Light(runtime, fresh, at, ball.bounds.extents.magnitude);
                    for (int vector = 0; vector < found.Length; vector++) {
                        Assert.That((found[vector] - now[vector]).magnitude, Is.LessThan(1e-3f), $"at {at}, {open:P0} open, vector {vector}: {found[vector]} for {now[vector]}");
                    }
                }
                readers.Release();
                Object.DestroyImmediate(ball.gameObject);
            }
        }

        [Test]
        public void WhatStandsStillFollowsADoorThatOnlyItsProbesSee() {
            // Round the corner of a glowing hut, where the sites before the door see that and the object does not; and in the doorway between two rooms, with a door out of the room beyond.
            void Compare(TexelLinkedGiRuntime runtime, Vector3 at, int moving) {
                TexelLinkedGiReaders readers = Readers(runtime), fresh = Readers(runtime);
                MeshRenderer ball = Ball(_scene.Material(0.5f));
                ball.transform.position = s_centre + at;
                foreach (float open in new[] { 0f, 0.1f, 0.6f, 1f, 0.3f, 0f }) {
                    runtime.SetOpenness(moving, open);
                    readers.Update();
                    Assert.That(readers.Count, Is.EqualTo(1));
                    Read(runtime);
                    Vector4[] found = Read(runtime), now = Light(runtime, fresh, at, ball.bounds.extents.magnitude);
                    for (int vector = 0; vector < found.Length; vector++) {
                        Assert.That((found[vector] - now[vector]).magnitude, Is.LessThan(1e-3f), $"at {at}, {open:P0} open, vector {vector}: {found[vector]} for {now[vector]}");
                    }
                }
                readers.Release();
                Object.DestroyImmediate(ball.gameObject);
            }
            BakeHut(_scene.Material(0.3f, 0.2f));
            using (TexelLinkedGiRuntime runtime = Runtime()) {
                Compare(runtime, new Vector3(0.95f, 1f, 1.3f), 0);
            }
            _scene.Dispose();
            _scene = new TestScene();
            _door = _scene.TwoRooms(s_centre, _scene.Material(0.3f, 0.2f));
            _scene.Opening(s_centre + new Vector3(1.05f, 0f, 1.05f), Vector3.forward, new Vector2(0.8f, 1.8f), 0.1f, door: true);
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            int north = Array.FindIndex(_bake.Layout.Openings, opening => opening != _door);
            using (TexelLinkedGiRuntime runtime = Runtime()) {
                Compare(runtime, new Vector3(-0.02f, 1f, 0f), north);
            }
        }

        [Test]
        public void AsFarAsADoorIsOpenSoMuchOfTheLightComesThrough() {
            // From the glowing room into the black one, on the side that faces the door, however little it is open. In the doorway itself up to twice as much, all from half open on.
            Bake(_scene.TwoRooms(s_centre, _scene.Material(0f, 0.2f), _scene.Material(0f)));
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            foreach (float x in new[] { 0.01f, 0.2f, 0.5f, 0.8f, 1.4f }) {
                runtime.SetOpenness(0, 1f);
                float whole = OnASide(Light(runtime, readers, new Vector3(x, 1f, 0f)), Vector3.left);
                foreach (float open in new[] { 0.02f, 0.05f, 0.08f, 0.15f, 0.5f, 0.75f }) {
                    runtime.SetOpenness(0, open);
                    float part = OnASide(Light(runtime, readers, new Vector3(x, 1f, 0f)), Vector3.left) / whole;
                    TestContext.WriteLine($"{x:F2} m from the door, {open:P0} open: {part:P1} of its light");
                    Assert.That(part, Is.InRange(0.95f * open, (x < 0.5f ? 2.05f : 1.05f) * open), $"{x} m from the door, {open:P0} open");
                    if (x < 0.05f && open >= 0.5f) {
                        Assert.That(part, Is.GreaterThan(0.95f), $"in the doorway, {open:P0} open");
                    }
                }
            }
        }

        [Test]
        public void ThroughADoorHalfOpenAReaderChangesSmoothly() {
            // Out of the glowing room into the black one: what is beyond the wall's middle is the same from either side of that.
            Bake(_scene.TwoRooms(s_centre, _scene.Material(0f, 0.2f), _scene.Material(0f)));
            using TexelLinkedGiRuntime runtime = Runtime();
            foreach (float open in new[] { 0.5f, 0.7f, 0.85f, 1f }) {
                runtime.SetOpenness(0, open);
                (float first, _, _, float largest) = Carried(runtime, new Vector3(-0.8f, 1f, 0.1f), new Vector3(0.8f, 1f, 0.1f));
                Assert.That(largest, Is.LessThan(0.08f * first), $"{open:P0} open");
            }
        }

        [Test]
        public void ThroughADoorHalfOpenIntoANarrowCorridorAReaderChangesSmoothly() {
            // Across from the door the corridor has a doorway outdoors, which fills nearly as much of the view there as the door does.
            _door = _scene.TwoRooms(s_centre, _scene.Material(0f, 0.2f), _scene.Material(0f), 0.7f);
            _scene.Opening(s_centre + new Vector3(0.8f, 0f, 0f), Vector3.right, new Vector2(0.8f, 1.8f), 0.1f);
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            using TexelLinkedGiRuntime runtime = Runtime();
            int door = Array.IndexOf(_bake.Layout.Openings, _door);
            foreach (float open in new[] { 0.5f, 0.7f }) {
                runtime.SetOpenness(door, open);
                (float first, _, _, float largest) = Carried(runtime, new Vector3(-0.6f, 1f, 0f), new Vector3(0.6f, 1f, 0f));
                Assert.That(largest, Is.LessThan(0.08f * first), $"{open:P0} open");
            }
        }

        [Test]
        public void ADoorHalfThatStartsToOpenTakesNothingFromTheOther() {
            // A doorway of two halves, one of them with a door, from the glowing room into the black one: each side of a thing before it has the light of as much of the open half as it
            // sees, and of the other as far as that is open. Taken together, the light of the one came from the shut other too as soon as that moved.
            const float glow = 0.2f;
            _scene.TwoRooms(s_centre, _scene.Material(0f, glow), _scene.Material(0f)).gameObject.SetActive(false);
            _scene.Opening(s_centre + new Vector3(0f, 0f, -0.2f), Vector3.right, new Vector2(0.4f, 1.8f), 0.1f, door: true);
            _scene.Opening(s_centre + new Vector3(0f, 0f, 0.2f), Vector3.right, new Vector2(0.4f, 1.8f), 0.1f);
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            TexelLinkedGiOpening[] openings = _bake.Layout.Openings;
            int door = Array.FindIndex(openings, opening => opening.IsDoor);
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            foreach (Vector3 at in new[] { new Vector3(0.3f, 1f, -0.2f), new Vector3(0.3f, 1f, 0.2f), new Vector3(0.35f, 0.6f, -0.7f) }) {
                foreach (float open in new[] { 0f, 0.014f, 0.028f, 0.05f, 0.1f, 0.3f, 1f }) {
                    runtime.SetOpenness(door, open);
                    Vector4[] light = Light(runtime, readers, at);
                    foreach (Vector3 side in s_sides) {
                        float seen = TexelLinkedGiOpeningViewTests.Rays(s_centre + at, side, new TexelLinkedGiDoorway(openings[1 - door])).fills
                            + open * TexelLinkedGiOpeningViewTests.Rays(s_centre + at, side, new TexelLinkedGiDoorway(openings[door])).fills;
                        Assert.That(OnASide(light, side) / glow, Is.EqualTo(seen).Within(0.075f), $"at {at}, {open:P1} open, facing {side}");
                    }
                }
            }
            // Midway between the two, the side turned to the door sees nothing of the other half. It has the door's light as soon as that moves, and not only once a good part of all that
            // comes through both comes through the door.
            var midway = new Vector3(0.3f, 1f, 0f);
            Vector3 towards = Vector3.back;
            float fills = TexelLinkedGiOpeningViewTests.Rays(s_centre + midway, towards, new TexelLinkedGiDoorway(openings[door])).fills;
            foreach (float open in new[] { 0.01f, 0.03f, 0.1f }) {
                runtime.SetOpenness(door, open);
                float light = OnASide(Light(runtime, readers, midway), towards) / glow;
                TestContext.WriteLine($"midway, the door {open:P0} open: {light:P2} of the glow, and it fills {open * fills:P2} of the view");
                Assert.That(light, Is.InRange(0.7f * open * fills, 1.35f * open * fills), $"{open:P0} open");
            }
        }

        [Test]
        public void ADarkDoorStartsToOpenWithoutAStep() {
            // In a lit room, with darkness beyond: the leaf is as much a part of the wall when the door is ajar as when it is shut.
            Bake(_scene.TwoRooms(s_centre, _scene.Material(0.5f, 0.2f), _scene.Material(0f)));
            using var runtime = new TexelLinkedGiRuntime(Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath), _bake.Data,
                new[] { new TexelLinkedGiRuntime.Leaf { Rooms = new Vector2Int(0, 1), Albedo = 0.1f * Vector3.one } });
            TexelLinkedGiReaders readers = Readers(runtime);
            foreach (Vector3 at in new[] { new Vector3(-0.25f, 1f, 0f), new Vector3(-0.5f, 1.2f, 0.2f) }) {
                float before = 0f;
                for (float open = 0f; open <= 0.1f; open += 0.01f) {
                    runtime.SetOpenness(0, open);
                    float now = OnASide(Light(runtime, readers, at), Vector3.right);
                    if (open > 0f) {
                        Assert.That(now, Is.InRange(before * 0.98f, before + 1e-4f), $"at {at}, {open:P0} open");
                    }
                    before = now;
                }
            }
        }

        [Test]
        public void ALitDoorwaysLightFadesAlongTheWallOutside() {
            // A black hut that glows inside, at night. Carried along the wall past the doorway, a thing sees less and less of it, and no site nearer to that may tell it otherwise.
            const float glow = 0.2f;
            BakeLitHut(glow, false);
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            var doorway = new TexelLinkedGiDoorway(_door);
            foreach (float x in new[] { 1.35f, 1.7f }) {
                for (float z = 0.5f; z <= 2.5f; z += 0.25f) {
                    var at = new Vector3(x, 1f, z);
                    Vector4[] light = Light(runtime, readers, at);
                    foreach (Vector3 side in new[] { Vector3.back, new Vector3(-0.7071f, 0f, -0.7071f), Vector3.left }) {
                        float seen = TexelLinkedGiOpeningViewTests.Rays(s_centre + at, side, doorway).fills, gets = OnASide(light, side) / glow;
                        TestContext.WriteLine($"{z - 0.4f:F2} m past the doorway's edge, {x - 1.1f:F2} m from the wall, facing {side}: {gets:P2}, of the doorway it sees {seen:P2}");
                        Assert.That(gets, Is.InRange(0.75f * seen - 0.01f, 1.25f * seen + 0.01f), $"at {at}, facing {side}");
                    }
                }
            }
        }

        [Test]
        public void RoundTheCornerBetweenTwoLitOpeningsAReaderChangesSmoothly() {
            // The black hut again, with a window round the corner from its door. The sites before the one opening cannot see the other, and it does not show where they take over from each other.
            const float glow = 0.2f;
            BakeLitHut(glow, true);
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            TexelLinkedGiDoorway[] openings = Array.ConvertAll(_bake.Layout.Openings, opening => new TexelLinkedGiDoorway(opening));
            foreach (float away in new[] { 0.4f, 0.7f, 1.1f }) {
                float past = 1.1f + away;
                foreach ((Vector3 from, Vector3 to) in new[] { (new Vector3(past, 1f, -0.5f), new Vector3(past, 1f, past)), (new Vector3(past, 1f, past), new Vector3(-0.5f, 1f, past)) }) {
                    Assert.That(Carried(runtime, from, to).largest, Is.LessThan(0.035f * glow), $"{away} m from the walls");
                    for (float part = 0f; part <= 1f; part += 0.1f) {
                        Vector3 at = Vector3.Lerp(from, to, part);
                        Vector4[] light = Light(runtime, readers, at);
                        foreach (Vector3 side in new[] { Vector3.back, new Vector3(-0.7071f, 0f, -0.7071f), Vector3.left }) {
                            float seen = TexelLinkedGiOpeningViewTests.Rays(s_centre + at, side, openings).fills;
                            Assert.That(OnASide(light, side) / glow, Is.InRange(0.55f * seen - 0.02f, 1.2f * seen + 0.02f), $"at {at}, facing {side}");
                        }
                    }
                }
            }
        }

        [Test]
        public void ASecondOpeningTakesNothingFromAThingFarFromBoth() {
            // Out in the night, where no site reaches: the lit window goes on lighting a thing as the door round the corner opens, whichever of the two is the larger to it.
            const float glow = 0.2f;
            BakeLitHut(glow, true);
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            TexelLinkedGiOpening[] openings = _bake.Layout.Openings;
            int door = Array.FindIndex(openings, opening => opening.IsDoor);
            foreach (Vector3 at in new[] { new Vector3(2.7f, 1f, 2.8f), new Vector3(2.4f, 1f, 2.9f), new Vector3(2.9f, 1f, 2.9f) }) {
                foreach (float open in new[] { 0f, 0.2f, 0.4f, 0.6f, 1f }) {
                    runtime.SetOpenness(door, open);
                    Vector4[] light = Light(runtime, readers, at);
                    Assert.That(light[8].x, Is.GreaterThan(0.35f), "in good part under the open sky");
                    foreach (Vector3 side in new[] { Vector3.back, new Vector3(-0.7071f, 0f, -0.7071f), Vector3.left }) {
                        float seen = open * TexelLinkedGiOpeningViewTests.Rays(s_centre + at, side, new TexelLinkedGiDoorway(openings[door])).fills
                            + TexelLinkedGiOpeningViewTests.Rays(s_centre + at, side, new TexelLinkedGiDoorway(openings[1 - door])).fills, gets = OnASide(light, side) / glow;
                        TestContext.WriteLine($"at {at}, the door {open:P0} open, facing {side}: {gets:P2}, of both it sees {seen:P2}");
                        Assert.That(gets, Is.InRange(0.6f * seen - 0.002f, 1.2f * seen + 0.002f), $"at {at}, {open:P0} open, facing {side}");
                    }
                }
            }
        }

        [Test]
        public void WhereAnObjectGivesUpItsOwnLightNothingOfItIsLeft([Values(0f, 45f)] float degrees) {
            // Out into the night from a lit hut's door and window, until neither fills enough of its view to count.
            const float glow = 0.2f;
            BakeLitHut(glow, true);
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            MeshRenderer ball = Ball(_scene.Material(0.5f));
            Vector3 way = Quaternion.Euler(0f, -degrees, 0f) * Vector3.right;
            float brightest = 0f, far = 3.4f;
            for (; far < 14f; far += 0.05f) {
                ball.transform.position = s_centre + Vector3.up + far * way;
                readers.Update();
                if (readers.Count == 0) {
                    break;
                }
                Vector4[] light = Read(runtime);
                float now = 0f;
                foreach (Vector3 side in s_sides) {
                    now = Mathf.Max(now, OnASide(light, side));
                }
                if (brightest > 0f) {
                    Assert.That(now, Is.InRange(0.8f * brightest - 0.0002f * glow, 1.02f * brightest), $"{far:F2} m away");
                }
                brightest = now;
            }
            TestContext.WriteLine($"{far:F2} m away it gives up its own light, of which {brightest / glow:P3} of the hut's was left");
            Assert.That(readers.Count, Is.Zero);
            Assert.That(brightest, Is.LessThan(0.0005f * glow));
            readers.Release();
        }

        [Test]
        public void TheHalvesOfALitDoorwayAreSeenAsOneFromAfar() {
            // Out in the night, where each half by itself fills too little of the view to count, but both together do.
            const float glow = 0.2f;
            BakeLitHut(glow, false, halves: true);
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            TexelLinkedGiDoorway[] halves = Array.ConvertAll(_bake.Layout.Openings, opening => new TexelLinkedGiDoorway(opening));
            Assert.That(halves, Has.Length.EqualTo(2));
            foreach (float away in new[] { 4f, 5f, 5.8f, 6.4f }) {
                var at = new Vector3(1.05f + away, 1f, 0f);
                float seen = TexelLinkedGiOpeningViewTests.Rays(s_centre + at, Vector3.left, halves).fills, gets = OnASide(Light(runtime, readers, at), Vector3.left) / glow;
                TestContext.WriteLine($"{away:F1} m from the doorway, which fills {seen:P2} of its view: {gets:P2} of the hut's light");
                Assert.That(gets, Is.InRange(0.7f * seen, 1.15f * seen), $"{away:F1} m away");
            }
        }

        [Test]
        public void AnOpeningDoorTakesOverFromAWindowWithoutAStep() {
            // By day, right before a door that swings open in a room with a window in another wall: no side changes by more than the light that the door lets in.
            _scene.Hut(s_centre, _scene.Material(0.1f), window: true);
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            using TexelLinkedGiRuntime runtime = Runtime();
            WhiteSky(runtime);
            TexelLinkedGiOpening[] openings = _bake.Layout.Openings;
            int door = Array.FindIndex(openings, opening => opening.Size.y > 1f);
            TexelLinkedGiReaders readers = Readers(runtime);
            foreach (Vector3 at in new[] { new Vector3(0.7f, 1.2f, 0.2f), new Vector3(0.3f, 1f, -0.3f) }) {
                float[] doors = Array.ConvertAll(s_sides, side => TexelLinkedGiOpeningViewTests.Rays(s_centre + at, side, new TexelLinkedGiDoorway(openings[door])).fills);
                float[] before = null;
                float worst = 0f;
                for (float open = 0f; open <= 0.4f; open += 0.014f) {
                    runtime.SetOpenness(door, open);
                    Vector4[] light = Light(runtime, readers, at);
                    float[] now = Array.ConvertAll(s_sides, side => OnASide(light, side));
                    for (int i = 0; before != null && i < s_sides.Length; i++) {
                        float step = Mathf.Abs(now[i] - before[i]) - 0.014f * doors[i];
                        worst = Mathf.Max(worst, step);
                        Assert.That(step, Is.LessThan(0.012f), $"at {at}, {open:P1} open, facing {s_sides[i]}: from {before[i]:F4} to {now[i]:F4}");
                    }
                    before = now;
                }
                TestContext.WriteLine($"at {at}: within a step of the door a side changes by {worst:F4} at most besides the light it lets in");
            }
        }

        [Test]
        public void ThroughAnOpeningThatNoSiteOfItsRoomSeesItTakesTheOtherRoomsLight() {
            // As where the bake knew the opening by another number: what its sites know of it is not to be had.
            Bake(_scene.TwoRooms(s_centre, _scene.Material(0f, 0.2f), _scene.Material(0f)));
            using TexelLinkedGiRuntime runtime = Runtime();
            var readers = new TexelLinkedGiReaders(runtime, Array.ConvertAll(_bake.Layout.Boxes, b => new TexelLinkedGiView.RoomBox { Bounds = b.Bounds, Room = b.Room }),
                new[] { null, _door }, new[] { new Vector2Int(0, 1), new Vector2Int(0, 1) }, _bake.Data.RoomCount, _scene.Volume.Bounds, _bake.Receivers, 100u);
            Vector4[] light = Light(runtime, readers, new Vector3(0.15f, 1f, 0f));
            Assert.That(OnASide(light, Vector3.left), Is.GreaterThan(0.15f), "the glowing room's, through the opening");
        }

        [Test]
        public void RightBeforeASmallHoleAnObjectSeesTheLightOutside() {
            // In a wall as thick as the hole is wide: no site of the hall sees enough of it to list it, nor finds a ray through it.
            BakeHall(0.1f);
            using TexelLinkedGiRuntime runtime = Runtime();
            WhiteSky(runtime);
            TexelLinkedGiReaders readers = Readers(runtime);
            foreach (float x in new[] { -1.97f, -1.9f, -1.8f }) {
                var at = new Vector3(x, 1f, 0f);
                float through = TexelLinkedGiOpeningViewTests.Rays(s_centre + at, Vector3.left, new TexelLinkedGiDoorway(_door)).fills, light = OnASide(Light(runtime, readers, at), Vector3.left);
                TestContext.WriteLine($"{x + 2f:F2} m from the wall, where the hole fills {through:P1} of its view: {light:P1} of the sky's light");
                // As close to a square hole as it is wide, what the lobes make of it is a tenth of the view off at most.
                Assert.That(light, Is.InRange(0.85f * through, 1.05f * through + 0.06f), $"at {at}");
            }
        }

        // The light on every side of a reader carried from one place to another, a step of 2 cm at a time: the brightest at the start, at the end and anywhere, and the largest
        // change of any.
        (float first, float last, float brightest, float largest) Carried(TexelLinkedGiRuntime runtime, Vector3 from, Vector3 to) {
            TexelLinkedGiReaders readers = Readers(runtime);
            Light(runtime, readers, from);
            var points = new List<Vector3>();
            for (int step = 0; step <= Mathf.RoundToInt((to - from).magnitude / 0.02f); step++) {
                points.Add(s_centre + from + (to - from).normalized * (0.02f * step));
            }
            readers.SetPoints(points, 0.1f);
            Read(runtime);
            var all = new Vector4[points.Count * TexelLinkedGiRuntime.ReaderVectors];
            runtime.ReaderLight.GetData(all, 0, 0, all.Length);
            float first = 0f, last = 0f, brightest = 0f, largest = 0f;
            string where = "";
            Vector4[] before = null;
            for (int i = 0; i < points.Count; i++) {
                Vector4[] light = all.AsSpan(i * TexelLinkedGiRuntime.ReaderVectors, TexelLinkedGiRuntime.ReaderVectors).ToArray();
                last = 0f;
                foreach (Vector3 side in s_sides) {
                    float now = OnASide(light, side), step = before == null ? 0f : Mathf.Abs(now - OnASide(before, side));
                    last = Mathf.Max(last, now);
                    if (step > largest) {
                        largest = step;
                        where = $"at {points[i] - s_centre}, facing {side}";
                    }
                }
                first = before == null ? last : first;
                brightest = Mathf.Max(brightest, last);
                before = light;
            }
            TestContext.WriteLine($"from {from} to {to}: at first {first:F4}, at last {last:F4}, brightest {brightest:F4}, largest step {largest:F4} ({largest / brightest:P1}) {where}");
            return (first, last, brightest, largest);
        }

        [Test]
        public void APartitionHidesAWindowFromWhatStandsBehindIt([Values(1, 5)] int parts) {
            // A black hall with a white sky before the window in its west end, and a partition across its middle: before it an object sees the window, behind it nothing. Nor of narrow
            // ones, which the sites there are too far from to list, and so cannot tell of.
            _scene.Slab(s_centre + new Vector3(0f, 1f, 0f), new Vector3(0.1f, 2f, 2f), _scene.Material(0f));
            BakeHall(parts == 1 ? 1.6f : 0.6f, parts);
            using TexelLinkedGiRuntime runtime = Runtime();
            WhiteSky(runtime);
            TexelLinkedGiReaders readers = Readers(runtime);
            TexelLinkedGiDoorway[] window = Array.ConvertAll(_bake.Layout.Openings, opening => new TexelLinkedGiDoorway(opening));
            foreach (float x in new[] { -1.2f, -0.6f, 0.2f, 0.6f, 1.2f }) {
                var at = new Vector3(x, 1f, 0f);
                float through = TexelLinkedGiOpeningViewTests.Rays(s_centre + at, Vector3.left, window).fills, light = OnASide(Light(runtime, readers, at), Vector3.left);
                TestContext.WriteLine($"{x + 2f:F1} m from the window, which fills {through:P2} of its view: {light:P3} of the sky's light");
                // The narrow ones are hardly wider than their wall is thick.
                Assert.That(light, x > 0f ? (NUnit.Framework.Constraints.IResolveConstraint)Is.LessThan(parts == 1 ? 0.005f : 0.0002f)
                    : Is.InRange((parts == 1 ? 0.9f : 0.7f) * through - 0.01f, 1.1f * through + 0.01f), $"at {at}");
            }
        }

        [Test]
        public void AwayFromASmallWindowTheLightFadesSteadily([Values(1, 3)] int parts) {
            // The same hall without the partition: until the window is too small to count by where it is seen, and on past where the sites see enough of it to list it. In parts it is
            // seen as one all the same. The sites stop listing those much nearer to them, and what light of theirs is then in the sites' own probes is not shown a second time.
            BakeHall(0.45f, parts);
            using TexelLinkedGiRuntime runtime = Runtime();
            WhiteSky(runtime);
            TexelLinkedGiReaders readers = Readers(runtime);
            TexelLinkedGiDoorway[] window = Array.ConvertAll(_bake.Layout.Openings, opening => new TexelLinkedGiDoorway(opening));
            float before = 1f;
            for (float x = -1.2f; x <= 1.81f; x += 0.1f) {
                var at = new Vector3(x, 1f, 0f);
                float through = TexelLinkedGiOpeningViewTests.Rays(s_centre + at, Vector3.left, window).fills, light = OnASide(Light(runtime, readers, at), Vector3.left);
                TestContext.WriteLine($"{x + 2f:F1} m from the window, which fills {through:P2} of its view: {light:P2} of the sky's light");
                // Its wall is a fifth as thick as it is wide, and the rays of the farthest sites hardly ever meet it.
                Assert.That(light, Is.InRange(0.65f * through - 0.0015f, 1.05f * through + 0.001f), $"at {at}");
                if (through is > 0.0075f and < 0.02f) {
                    Assert.That(light, Is.GreaterThan(0.75f * through), $"at {at}, none of it is lost as it fades");
                }
                Assert.That(light, Is.LessThan(1.02f * before), $"at {at}");
                before = light;
            }
        }

        [Test]
        public void AShutDoorKeepsTheOtherRoomsLightAndTheSkyFromAReader() {
            Bake(_scene.Material(0.6f));
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            runtime.AddLight(TexelLinkedGiLights.Source.Point(s_centre + new Vector3(-1.4f, 1.6f, 0.5f), Color.white, 6f));
            var beside = new Vector3(0.2f, 1f, 0f);
            float open = OnASide(Light(runtime, readers, beside), Vector3.left);
            runtime.SetOpenness(0, 0f);
            runtime.AddBlocker(Leaf().GetComponent<MeshFilter>().sharedMesh, Leaf().transform.localToWorldMatrix);
            Assert.That(open, Is.GreaterThan(0f));
            foreach (Vector3 at in new[] { beside, new Vector3(0.04f, 1f, 0f) }) {
                Vector4[] light = Light(runtime, readers, at);
                foreach (Vector3 side in s_sides) {
                    Assert.That(OnASide(light, side), Is.LessThan(0.03f * open), $"behind the shut door at {at}, facing {side}; through the open one {open}");
                }
            }
        }

        [Test]
        public void AShutDoorInTheShadeIsAsDarkAsTheWallRoundIt() {
            // A low sun behind the hut lights the open ground, and neither the front door nor anything close before it. The leaf sends back what its wall gets, a grey one half of
            // it, and not half of what that ground gets.
            BakeHut(_scene.Material(0.5f), () => {
                _scene.Slab(s_centre + new Vector3(0f, -0.15f, 0f), new Vector3(16f, 0.1f, 16f), _scene.Material(0.5f));
                _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(17f, 4f, 17f));
            });
            using var runtime = new TexelLinkedGiRuntime(Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath), _bake.Data,
                new[] { new TexelLinkedGiRuntime.Leaf { Rooms = new Vector2Int(0, 1), Albedo = Vector3.one * 0.5f, Doorway = new TexelLinkedGiDoorway(_door) } });
            runtime.AddLight(TexelLinkedGiLights.Source.Directional(new Vector3(1f, -0.6f, 0f), Color.white));
            runtime.SetOpenness(0, 0f);
            TexelLinkedGiReaders readers = Readers(runtime);
            foreach (float x in new[] { 1.4f, 1.7f }) {
                Vector4[] light = Light(runtime, readers, new Vector3(x, 1f, 0f));
                float door = OnASide(light, Vector3.left), away = OnASide(light, Vector3.right);
                TestContext.WriteLine($"{x - 1.1f:F1} m before the door: {door:F4} from it, {away:F4} from the other side");
                Assert.That(door, Is.InRange(0.3f * away, 0.7f * away), $"at {x}");
            }
        }

        [Test]
        public void AShutFrontDoorShutsTheSkyOutOfTheProbes() {
            // The hut's door is its only way out: the sky's light reaches the probes through it alone.
            BakeHut(_scene.Material(0.5f));
            using TexelLinkedGiRuntime runtime = Runtime();
            WhiteSky(runtime);
            float open = OnASide(Settled(runtime, new Vector3(0f, 1f, 0f)), Vector3.right);
            runtime.SetOpenness(0, 0f);
            float shut = OnASide(Settled(runtime, new Vector3(0f, 1f, 0f)), Vector3.right);
            Assert.That(open, Is.GreaterThan(0.1f));
            Assert.That(shut, Is.LessThan(0.02f * open), $"shut {shut}, open {open}");
        }

        [Test]
        public void TheShaderGivesEachSideOfAReaderItsLight() {
            // A reader near an opening, as the kernel writes it: a dim light of its own, a bright one from beyond, and how the opening is seen, a different one each colour.
            var light = new[] {
                new Vector4(0.02f, -0.03f, 0.05f, 0.06f), new Vector4(-0.02f, 0.02f, 0.01f, 0.04f), new Vector4(0f, 0f, 0f, 0.03f),
                new Vector4(0.2f, 0.1f, -0.1f, 0.4f), new Vector4(0f, 0f, 0f, 0.5f), new Vector4(-0.3f, 0.2f, 0f, 0.35f), new Vector4(0.6f, 0.1f, -0.05f, 0.25f),
                new Vector4(0.05f, 0f, 0.3f, 0.02f), new Vector4(0f, 0.3f, -0.5f, 0.1f),
            };
            // Against a reader without any light, as the scene that tests run in has a sun.
            Color[] shown = Shown(light, s_sides), without = Shown(new Vector4[TexelLinkedGiRuntime.ReaderVectors], s_sides);
            for (int i = 0; i < s_sides.Length; i++) {
                for (int c = 0; c < 3; c++) {
                    // Of a grey surface URP keeps 4 % for its shine.
                    Assert.That(shown[i][c] - without[i][c], Is.EqualTo(0.5f * 0.96f * OnASide(light, s_sides[i], c)).Within(0.002f), $"colour {c}, facing {s_sides[i]}");
                }
            }
        }

        [Test]
        public void TheShaderTakesAReaderOverToTheAmbientLight() {
            // In the end as an object without a light of its own has it, so that nothing shows as it loses that.
            var light = new Vector4[TexelLinkedGiRuntime.ReaderVectors];
            light[0] = light[1] = light[2] = new Vector4(0f, 0f, 0f, 5f);
            Color[] own = Shown(light, s_sides), ambient = Shown(light, s_sides, 0u);
            // The kernel leaves as much out of its room's light.
            light[0] = light[1] = light[2] = new Vector4(0f, 0f, 0f, 0.75f * 5f);
            light[8].x = 0.25f;
            Color[] quarter = Shown(light, s_sides);
            light[0] = light[1] = light[2] = Vector4.zero;
            light[8].x = 1f;
            Color[] over = Shown(light, s_sides);
            // An opening that it still sees from there goes on lighting the side that faces it.
            light[3] = light[4] = light[5] = new Vector4(0f, 0f, 0f, 3f);
            light[6] = new Vector4(0.3f, 0f, 0f, 0.1f);
            Color[] seeing = Shown(light, s_sides);
            for (int i = 0; i < s_sides.Length; i++) {
                Assert.That(own[i].g - ambient[i].g, Is.GreaterThan(1f), "brighter than the scene that tests run in");
                Assert.That(over[i].g, Is.EqualTo(ambient[i].g).Within(0.002f), $"facing {s_sides[i]}");
                Assert.That(quarter[i].g, Is.EqualTo(Mathf.Lerp(own[i].g, ambient[i].g, 0.25f)).Within(0.005f), $"facing {s_sides[i]}");
                // Of the ambient light's part of the picture only: the sun of that scene shines on it too.
                float opening = Filled(light[6], light[7], s_sides[i]);
                Assert.That(seeing[i].g - over[i].g, Is.InRange(opening * (0.5f * 0.96f * 3f - ambient[i].g) - 0.005f, opening * 0.5f * 0.96f * 3f + 0.005f), $"facing {s_sides[i]}");
            }
        }

        [Test]
        public void AnObjectIsFoundFollowedAndLetGo() {
            Bake(_scene.Material(0.5f, 0.1f));
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            MeshRenderer ball = Ball(_scene.Material(0.5f)), other = Ball(new Material(Shader.Find("Universal Render Pipeline/Lit")));
            _created.Add(other.sharedMaterial);
            ball.transform.position = s_centre + new Vector3(-1f, 1f, 0f);
            other.transform.position = ball.transform.position;
            void Search() {
                for (int i = 0; i < 30; i++) {
                    readers.Update();
                }
            }
            Search();
            Assert.That(readers.Count, Is.EqualTo(1), "only the one with this package's shader");
            Assert.That(ball.GetShaderUserValue(), Is.EqualTo(100u));
            Assert.That(other.GetShaderUserValue(), Is.Zero);

            ball.transform.position = s_centre + new Vector3(0f, 1f, 20f);
            readers.Update();
            Assert.That(readers.Count, Is.Zero, "outdoors at once, where it keeps URP's ambient light");
            Assert.That(ball.GetShaderUserValue(), Is.Zero);
            ball.transform.position = s_centre + new Vector3(1f, 1f, 0f);
            readers.Update();
            Assert.That(ball.GetShaderUserValue(), Is.EqualTo(100u));

            Object.DestroyImmediate(ball.gameObject);
            readers.Update();
            Search();
            Assert.That(readers.Count, Is.Zero, "a destroyed object is let go");
            readers.Release();
        }

        [Test]
        public void NothingIsWorkedOutWhileNothingMoves() {
            Bake(_scene.Material(0.5f, 0.1f));
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            MeshRenderer ball = Ball(_scene.Material(0.5f));
            ball.transform.position = s_centre + new Vector3(-1f, 1f, 0f);
            void Frames(int count) {
                using var commands = new CommandBuffer();
                for (int i = 0; i < count; i++) {
                    readers.Update();
                    commands.Clear();
                    runtime.Record(commands);
                    Graphics.ExecuteCommandBuffer(commands);
                }
            }
            runtime.SettleBounces = 10;
            runtime.Work();
            Frames(40);
            int updates = runtime.ReaderUpdates, gathers = runtime.Gathers;
            Assert.That(updates, Is.GreaterThan(0));
            Frames(40);
            Assert.That(runtime.ReaderUpdates, Is.EqualTo(updates));
            ball.transform.position += Vector3.right * 0.1f;
            Frames(1);
            Assert.That(runtime.ReaderUpdates, Is.EqualTo(updates + 1), "one that moved, at once");
            Assert.That(runtime.Gathers, Is.EqualTo(gathers), "without a bounce");
            readers.Release();
        }

        void Bake(Material material) => Bake(_scene.TwoRooms(s_centre, material));

        void Bake(TexelLinkedGiOpening door) {
            _door = door;
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            Assert.That(_bake.Layout.RoomNames, Is.EqualTo(new[] { "West", "East", "Exterior" }));
        }

        void WhiteSky(TexelLinkedGiRuntime runtime) {
            _sky = 1f;
            var sky = new SphericalHarmonicsL2();
            sky.AddAmbientLight(Color.white);
            runtime.SetSky(new SHCoefficients(sky));
        }

        void BakeHut(Material material, Action more = null) {
            _door = _scene.Hut(s_centre, material);
            more?.Invoke();
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
        }

        // The hut, black but for what lines it inside, which glows; at night it is lit as a house is.
        void BakeLitHut(float glow, bool window, bool halves = false) {
            Material light = _scene.Material(0f, glow);
            _door = _scene.Hut(s_centre, _scene.Material(0f), window);
            if (halves) {
                _door.gameObject.SetActive(false);
                _scene.Opening(s_centre + new Vector3(1.05f, 0f, -0.2f), Vector3.right, new Vector2(0.4f, 1.8f), 0.1f);
                _scene.Opening(s_centre + new Vector3(1.05f, 0f, 0.2f), Vector3.right, new Vector2(0.4f, 1.8f), 0.1f);
            }
            _scene.Slab(s_centre + new Vector3(-0.99f, 1f, 0f), new Vector3(0.02f, 2f, 2f), light);
            _scene.Slab(s_centre + new Vector3(0f, 0.01f, 0f), new Vector3(2f, 0.02f, 2f), light);
            _scene.Slab(s_centre + new Vector3(0f, 1.99f, 0f), new Vector3(2f, 0.02f, 2f), light);
            _scene.Slab(s_centre + new Vector3(0f, 1f, -0.99f), new Vector3(2f, 2f, 0.02f), light);
            if (window) {
                // What is left of the wall round it.
                _scene.Slab(s_centre + new Vector3(-0.7f, 1f, 0.99f), new Vector3(0.6f, 2f, 0.02f), light);
                _scene.Slab(s_centre + new Vector3(0.7f, 1f, 0.99f), new Vector3(0.6f, 2f, 0.02f), light);
                _scene.Slab(s_centre + new Vector3(0f, 0.4f, 0.99f), new Vector3(0.8f, 0.8f, 0.02f), light);
                _scene.Slab(s_centre + new Vector3(0.99f, 1f, 0.7f), new Vector3(0.02f, 2f, 0.6f), light);
                _scene.Slab(s_centre + new Vector3(0.99f, 1f, -0.7f), new Vector3(0.02f, 2f, 0.6f), light);
            } else {
                _scene.Slab(s_centre + new Vector3(0f, 1f, 0.99f), new Vector3(2f, 2f, 0.02f), light);
            }
            _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(8f, 4f, 8f));
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
        }

        // A black hall 4 m long with a square window so wide in the middle of its west end, as so many openings side by side.
        void BakeHall(float window, int parts = 1) {
            Material black = _scene.Material(0f);
            void Slab(float x, float y, float z, float w, float h, float d) => _scene.Slab(s_centre + new Vector3(x, y, z), new Vector3(w, h, d), black);
            Slab(0f, -0.05f, 0f, 4.2f, 0.1f, 2.2f);
            Slab(0f, 2.05f, 0f, 4.2f, 0.1f, 2.2f);
            Slab(2.05f, 1f, 0f, 0.1f, 2f, 2.2f);
            Slab(0f, 1f, -1.05f, 4.2f, 2f, 0.1f);
            Slab(0f, 1f, 1.05f, 4.2f, 2f, 0.1f);
            float beside = 1f - 0.5f * window, middle = 0.5f * (1f + 0.5f * window);
            Slab(-2.05f, 1f - middle, 0f, 0.1f, beside, 2.2f);
            Slab(-2.05f, 1f + middle, 0f, 0.1f, beside, 2.2f);
            Slab(-2.05f, 1f, -middle, 0.1f, window, beside);
            Slab(-2.05f, 1f, middle, 0.1f, window, beside);
            _scene.Room("Hall", s_centre + new Vector3(0f, 1f, 0f), new Vector3(4f, 2f, 2f));
            for (int part = 0; part < parts; part++) {
                _door = _scene.Opening(s_centre + new Vector3(-2.05f, 1f - 0.5f * window, ((part + 0.5f) / parts - 0.5f) * window), Vector3.left, new Vector2(window / parts, window), 0.1f);
            }
            _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(8f, 4f, 6f));
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
        }

        TexelLinkedGiRuntime Runtime() => new TexelLinkedGiRuntime(Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath), _bake.Data);

        TexelLinkedGiReaders Readers(TexelLinkedGiRuntime runtime) => new TexelLinkedGiReaders(runtime,
            Array.ConvertAll(_bake.Layout.Boxes, b => new TexelLinkedGiView.RoomBox { Bounds = b.Bounds, Room = b.Room }), _bake.Layout.Openings,
            Array.ConvertAll(_bake.Layout.Portals, p => new Vector2Int(p.Front, p.Back)), _bake.Data.RoomCount, _scene.Volume.Bounds, _bake.Receivers, 100u);

        MeshRenderer Leaf() => _leaf != null ? _leaf : _leaf = _scene.Leaf(s_centre + new Vector3(0f, 0.9f, 0f), new Vector3(0.04f, 1.8f, 0.8f), _scene.Material(0.5f));
        MeshRenderer _leaf;

        MeshRenderer Ball(Material material) {
            GameObject ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _created.Add(ball);
            ball.transform.localScale = Vector3.one * 0.2f;
            var renderer = ball.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            return renderer;
        }

        // A reader's light at a place, as the shader gets it, once the light has bounced 40 times.
        Vector4[] Settled(TexelLinkedGiRuntime runtime, Vector3 offset) => Light(runtime, Readers(runtime), offset);

        Vector4[] Light(TexelLinkedGiRuntime runtime, TexelLinkedGiReaders readers, Vector3 offset, float reach = 0.1f) {
            readers.SetPoints(new[] { s_centre + offset }, reach);
            return Read(runtime);
        }

        // The first reader's light, as the runtime now has them.
        static Vector4[] Read(TexelLinkedGiRuntime runtime) {
            using var commands = new CommandBuffer();
            if (runtime.Gathers == 0 || runtime.WorkLeft == TexelLinkedGiRuntime.DefaultSettleBounces) {
                for (int i = 0; i < 40; i++) {
                    commands.Clear();
                    runtime.Record(commands);
                    Graphics.ExecuteCommandBuffer(commands);
                }
            } else {
                runtime.Record(commands);
                Graphics.ExecuteCommandBuffer(commands);
            }
            var light = new Vector4[TexelLinkedGiRuntime.ReaderVectors];
            runtime.ReaderLight.GetData(light, 0, 0, light.Length);
            return light;
        }

        // What TexelLinkedGiReaderLight makes of it (TexelLinkedGiLit.hlsl): the light on a side, one colour. The tests' sky is even, so URP's ambient light is.
        float OnASide(Vector4[] light, Vector3 normal, int colour = 0) {
            float toLeft = Mathf.Max(Vector3.Dot(light[6], normal) + light[6].w, 0f), toRight = Mathf.Max(Vector3.Dot(light[7], normal) + light[7].w, 0f), beyond = toLeft + toRight;
            float own = Channel(light[colour], normal) + light[8].x * _sky;
            return own * Mathf.Max(1f - beyond, 0f) + Channel(light[3 + colour], normal) * (beyond + (toRight - toLeft) * light[8][1 + colour]) / Mathf.Max(beyond, 1f);
        }

        // How much of the view of a surface the openings to a reader's left and to its right fill.
        static float Filled(Vector4 left, Vector4 right, Vector3 normal) =>
            Mathf.Min(Mathf.Max(Vector3.Dot(left, normal) + left.w, 0f) + Mathf.Max(Vector3.Dot(right, normal) + right.w, 0f), 1f);

        // TexelLinkedGiProbeChannel.
        static float Channel(Vector4 probe, Vector3 direction) {
            float average = Mathf.Max(probe.w, 0f);
            Vector3 towards = 0.5f * (Vector3)probe;
            float reach = towards.magnitude, focus = Mathf.Clamp01(reach / Mathf.Max(average, 1e-6f));
            float facing = Mathf.Clamp01(0.5f + 0.5f * Vector3.Dot(towards / Mathf.Max(reach, 1e-6f), direction));
            float power = 1f + 2f * focus, lowest = (1f - focus) / (1f + focus);
            return average * (lowest + (1f - lowest) * (power + 1f) * Mathf.Pow(Mathf.Max(facing, 1e-5f), power));
        }

        // The colours that Texel Linked GI/Lit draws of a grey surface facing each way whose light is a reader's: the second of two, past the one rect there is, which nothing
        // has. A user value of 0 is no reader's.
        Color[] Shown(Vector4[] reader, Vector3[] normals, uint value = 2u) {
            Material material = _scene.Material(0.5f);
            material.SetFloat("_Smoothness", 0f);
            material.SetFloat("_EnvironmentReflections", 0f);
            material.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
            GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            _created.Add(quad);
            quad.transform.position = s_centre;
            var renderer = quad.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.SetShaderUserValue(value);
            GraphicsBuffer Buffer(Vector4[] data) {
                var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, data.Length, 16);
                buffer.SetData(data);
                _buffers.Add(buffer);
                return buffer;
            }
            var readers = new Vector4[reader.Length * 2];
            reader.CopyTo(readers, reader.Length);
            var black = new Texture2D(4, 4, TextureFormat.RGBAHalf, false, true);
            _created.Add(black);
            var table = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4);
            _buffers.Add(table);
            Shader.SetGlobalBuffer("_TexelLinkedGiRects", Buffer(new Vector4[1]));
            Shader.SetGlobalInteger("_TexelLinkedGiRectCount", 1);
            Shader.SetGlobalBuffer("_TexelLinkedGiReaders", Buffer(readers));
            Shader.SetGlobalInteger("_TexelLinkedGiReaderCount", 2);
            Shader.SetGlobalInteger("_TexelLinkedGiReflectionsFollowLight", 0);
            Shader.SetGlobalInteger("_TexelLinkedGiAoOn", 0);
            Shader.SetGlobalTexture("_TexelLinkedGiLight", black);
            Shader.SetGlobalTexture("_TexelLinkedGiAo", black);
            Shader.SetGlobalBuffer("_TexelLinkedGiAoTable", table);
            var cameraObject = new GameObject("Camera");
            _created.Add(cameraObject);
            var target = new RenderTexture(16, 16, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            _created.Add(target);
            Camera camera = cameraObject.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.fieldOfView = 10f;
            camera.farClipPlane = 3f;
            camera.allowMSAA = false;
            camera.targetTexture = target;
            var pixel = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            _created.Add(pixel);
            Shader.EnableKeyword(TexelLinkedGiVolume.Keyword);
            var shown = new Color[normals.Length];
            for (int i = 0; i < normals.Length; i++) {
                // A quad's front looks against its forward.
                quad.transform.rotation = Quaternion.LookRotation(-normals[i], Mathf.Abs(normals[i].y) < 0.9f ? Vector3.up : Vector3.forward);
                camera.transform.SetPositionAndRotation(s_centre + normals[i] * 2f, quad.transform.rotation);
                camera.Render();
                RenderTexture active = RenderTexture.active;
                RenderTexture.active = target;
                pixel.ReadPixels(new Rect(8, 8, 1, 1), 0, 0);
                RenderTexture.active = active;
                shown[i] = pixel.GetPixel(0, 0);
            }
            TexelLinkedGiVolume.BindGlobals();
            Object.DestroyImmediate(quad);
            return shown;
        }
    }
}
