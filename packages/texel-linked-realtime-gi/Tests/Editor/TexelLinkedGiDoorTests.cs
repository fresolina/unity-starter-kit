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
    /// Doors (Docs/texel-linked-realtime-gi/design.md, Rooms and openings): one bake with every door open serves every door's state. A
    /// shut door's links and its sky pass nothing, and its leaf hides the lights' direct light; between, the light lies
    /// between, and it follows a swinging door smoothly.
    /// </summary>
    public class TexelLinkedGiDoorTests {
        static readonly Vector3 s_centre = new Vector3(-600f, 4f, 900f);
        const float Pitch = 2.1f;
        // What passes a shut door, of what passes it open: about a hundredth comes round it, by the texels of the doorway's
        // reveal, which straddle the door's plane, take light on its one side and bounce it to the other. Cutting texels at
        // doors' planes in the bake would end it.
        const double LeakBar = 0.02;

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
        public void AShutDoorKeepsALampsLightInItsRoom() {
            Rooms rooms = Build(2, frontDoor: false);
            using TexelLinkedGiRuntime runtime = Runtime(rooms.Data);
            runtime.AddLight(Lamp(rooms, 0));
            TexelLinkedGiRuntime.Blocker leaf = runtime.AddBlocker(null, Matrix4x4.identity);
            Settle(runtime);
            double open = Light(runtime, rooms, 1, direct: true);

            Shut(runtime, rooms, 0, leaf, true);
            Settle(runtime);
            double shut = Light(runtime, rooms, 1, direct: true);
            Assert.That(open, Is.GreaterThan(0.0), "lit through the open door");
            Assert.That(shut, Is.LessThan(LeakBar * open), "the shut door keeps the lamp's light, direct and bounced, out");
            Assert.That(Light(runtime, rooms, 0, direct: true), Is.GreaterThan(open), "the lamp's own room stays lit");

            Shut(runtime, rooms, 0, leaf, false);
            Settle(runtime);
            Assert.That(Light(runtime, rooms, 1, direct: true), Is.EqualTo(open).Within(0.01 * open), "and open again, as before");
        }

        [Test]
        public void AnOpenDoorChangesNothing() {
            // The same rooms baked with the door's opening and without it: the links that crossed it are kept apart in the
            // first, which changes how they are merged, and not the light.
            Rooms rooms = Build(2, frontDoor: false);
            using TexelLinkedGiRuntime withDoor = Runtime(rooms.Data);
            withDoor.AddLight(Lamp(rooms, 0));
            Settle(withDoor);
            rooms.Doors[0].gameObject.SetActive(false);
            TexelLinkedGiBaker.Result without = TexelLinkedGiBaker.Compute(_scene.Volume);
            Assert.That(without.Layout.Openings, Is.Empty);
            using TexelLinkedGiRuntime withoutDoor = Runtime(without.Data);
            withoutDoor.AddLight(Lamp(rooms, 0));
            Settle(withoutDoor);
            var bare = new Rooms { Data = without.Data, Names = without.Layout.RoomNames, Walls = rooms.Walls };
            double expected = Light(withoutDoor, bare, 1, direct: false);
            Assert.That(Light(withDoor, rooms, 1, direct: false), Is.EqualTo(expected).Within(0.02 * expected));
        }

        [Test]
        public void AHalfOpenDoorLiesBetweenShutAndOpen() {
            Rooms rooms = Build(2, frontDoor: false);
            using TexelLinkedGiRuntime runtime = Runtime(rooms.Data);
            runtime.AddLight(Lamp(rooms, 0));
            Settle(runtime);
            double open = Light(runtime, rooms, 1, direct: false);
            runtime.SetOpenness(rooms.Index(0), 0.5f);
            Settle(runtime);
            double half = Light(runtime, rooms, 1, direct: false);
            runtime.SetOpenness(rooms.Index(0), 0f);
            Settle(runtime);
            double shut = Light(runtime, rooms, 1, direct: false);
            // The lamp shines through the doorway whatever the door's openness (no leaf here): the shut door keeps out only
            // the bounce off the lamp's room, and half open passes about half of it.
            Assert.That(shut, Is.LessThan(open));
            Assert.That(half, Is.GreaterThan(shut + 0.3 * (open - shut)).And.LessThan(shut + 0.7 * (open - shut)));
        }

        [Test]
        public void LightThroughTwoDoorsNeedsBoth() {
            // Three rooms in a row and a lamp in the first: the third gets its light through both doors, and with either shut
            // under a fiftieth of it.
            Rooms rooms = Build(3, frontDoor: false);
            using TexelLinkedGiRuntime runtime = Runtime(rooms.Data);
            runtime.AddLight(Lamp(rooms, 0));
            TexelLinkedGiRuntime.Blocker first = runtime.AddBlocker(null, Matrix4x4.identity);
            TexelLinkedGiRuntime.Blocker second = runtime.AddBlocker(null, Matrix4x4.identity);
            Settle(runtime);
            double both = Light(runtime, rooms, 2, direct: true), between = Light(runtime, rooms, 1, direct: true);
            Assert.That(both, Is.GreaterThan(0.0));

            Shut(runtime, rooms, 0, first, true);
            Settle(runtime);
            Assert.That(Light(runtime, rooms, 2, direct: true), Is.LessThan(LeakBar * both), "the first door shut");
            Assert.That(Light(runtime, rooms, 1, direct: true), Is.LessThan(LeakBar * between), "and the room between dark");

            Shut(runtime, rooms, 0, first, false);
            Shut(runtime, rooms, 1, second, true);
            Settle(runtime);
            Assert.That(Light(runtime, rooms, 2, direct: true), Is.LessThan(LeakBar * both), "the second door shut");
        }

        [Test]
        public void AShutFrontDoorShutsOutTheSky() {
            // A room whose only opening is a door to the outside, under the sky alone.
            Rooms rooms = Build(1, frontDoor: true);
            using TexelLinkedGiRuntime runtime = Runtime(rooms.Data);
            var sky = new SphericalHarmonicsL2();
            sky.AddAmbientLight(new Color(0.4f, 0.5f, 0.7f));
            runtime.SetSky(new SHCoefficients(sky));
            Settle(runtime);
            double open = Light(runtime, rooms, 0, direct: false);
            Assert.That(open, Is.GreaterThan(0.0), "the sky comes in through the open door");
            runtime.SetOpenness(rooms.Index(0), 0f);
            Settle(runtime);
            Assert.That(Light(runtime, rooms, 0, direct: false), Is.LessThan(LeakBar * open));
        }

        [Test]
        public void AShutHatchKeepsTheLightOfTheRoomAboveIt() {
            // Two rooms 2 m inside on top of each other, the floor between them 0.1 m thick with a hole 0.8 m square in its middle, and a
            // lamp in the upper one. The hatch looks down, and its object is only turned round the vertical.
            const float Storey = 2.1f;
            Material grey = _scene.Material(0.6f);
            void Part(float x, float y, float z, float w, float h, float d) => _scene.Slab(s_centre + new Vector3(x, y, z), new Vector3(w, h, d), grey);
            Part(0f, -0.05f, 0f, 2.2f, 0.1f, 2.2f);
            Part(0f, 2f * Storey - 0.05f, 0f, 2.2f, 0.1f, 2.2f);
            foreach (float side in new[] { -1f, 1f }) {
                Part(side * 0.75f, Storey - 0.05f, 0f, 0.7f, 0.1f, 2.2f);
                Part(0f, Storey - 0.05f, side * 0.75f, 0.8f, 0.1f, 0.7f);
                for (int storey = 0; storey < 2; storey++) {
                    Part(side * 1.05f, storey * Storey + 1f, 0f, 0.1f, 2f, 2.2f);
                    Part(0f, storey * Storey + 1f, side * 1.05f, 2f, 2f, 0.1f);
                }
            }
            _scene.Room("Room 0", s_centre + new Vector3(0f, Storey + 1f, 0f), new Vector3(2f, 2f, 2f));
            _scene.Room("Room 1", s_centre + new Vector3(0f, 1f, 0f), new Vector3(2f, 2f, 2f));
            // A hatch's bottom edge is the one its object looks away from: here the west one, as the object looks east.
            TexelLinkedGiOpening hatch = _scene.Opening(s_centre + new Vector3(-0.4f, Storey - 0.05f, 0f), new Vector3(0f, -1f, 0f), new Vector2(0.8f, 0.8f), 0.1f, door: true);
            hatch.transform.rotation = Quaternion.Euler(0f, 90f, 0f);
            _scene.MakeVolume(s_centre + new Vector3(0f, Storey, 0f), new Vector3(4f, 6.2f, 4f));
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_scene.Volume);
            var rooms = new Rooms { Data = result.Data, Names = result.Layout.RoomNames, Order = result.Layout.Openings };
            rooms.Doors.Add(hatch);
            rooms.Leaves.Add(_scene.Leaf(s_centre + new Vector3(0f, Storey - 0.05f, 0f), new Vector3(0.8f, 0.04f, 0.8f), grey));
            Assert.That(result.Layout.Portals.Length, Is.EqualTo(1));
            Assert.That(result.Layout.Portals[0].Front, Is.EqualTo(rooms.Room(0)), "the upper room in front");
            Assert.That(result.Layout.Portals[0].Back, Is.EqualTo(rooms.Room(1)), "the lower one behind");

            using TexelLinkedGiRuntime runtime = Runtime(rooms.Data);
            runtime.AddLight(TexelLinkedGiLights.Source.Point(s_centre + new Vector3(-0.3f, Storey + 1.5f, 0.4f), Color.white, 6f));
            TexelLinkedGiRuntime.Blocker leaf = runtime.AddBlocker(null, Matrix4x4.identity);

            // The light of a room, direct and bounced, without the hole's own sides, which straddle the hatch.
            double Received(int room) {
                Vector3[] incoming = runtime.ReadIncoming(), direct = runtime.ReadDirect();
                int index = rooms.Room(room);
                double sum = 0.0;
                for (int t = 0; t < rooms.Data.TexelCount; t++) {
                    Vector4 at = rooms.Data.TexelPositions[t];
                    if (rooms.Data.TexelRooms[t] == index && Mathf.Abs(at.y - (s_centre.y + Storey - 0.05f)) > 0.045f) {
                        sum += (incoming[t].x + direct[t].x) * at.w;
                    }
                }
                return sum;
            }

            Shut(runtime, rooms, 0, leaf, true);
            Settle(runtime);
            double shut = Received(1);
            Shut(runtime, rooms, 0, leaf, false);
            Settle(runtime);
            double open = Received(1);
            TestContext.WriteLine($"through the shut hatch {shut / open:P2} of what comes through it open");
            Assert.That(open, Is.GreaterThan(0.0), "lit through the open hatch");
            Assert.That(Received(0), Is.GreaterThan(open), "the lamp's own room is the brighter");
            // More comes round it than round a door: its hole has more sides for its area.
            Assert.That(shut, Is.LessThan(2.0 * LeakBar * open), "dark under the shut hatch");
        }

        [Test]
        public void ADoorFadesTheLightThroughItsSwing() {
            // A door opened over 30 updates, a second's swing: the light behind it grows by under 5 % of where it ends a frame.
            Rooms rooms = Build(2, frontDoor: false);
            using TexelLinkedGiRuntime runtime = Runtime(rooms.Data);
            runtime.AddLight(Lamp(rooms, 0));
            runtime.SetOpenness(rooms.Index(0), 0f);
            Settle(runtime);
            var steps = new List<double> { Light(runtime, rooms, 1, direct: false) };
            for (int frame = 1; frame <= 40; frame++) {
                runtime.SetOpenness(rooms.Index(0), Mathf.Min(frame / 30f, 1f));
                Update(runtime, 1);
                steps.Add(Light(runtime, rooms, 1, direct: false));
            }
            Settle(runtime);
            double end = Light(runtime, rooms, 1, direct: false);
            for (int i = 1; i < steps.Count; i++) {
                Assert.That(Math.Abs(steps[i] - steps[i - 1]), Is.LessThan(0.05 * end), $"frame {i}");
            }
        }

        [Test]
        public void ASwingingLeafDrawnWhereItMovesGivesTheLightOfAllDrawn() {
            // Two doors swinging in turn and then together, past a light of every kind and place: drawn again only where the leaves
            // move, and only the geometry in its views, each light's texels hold to the last bit what they do when all of it is drawn.
            Rooms rooms = Build(2, frontDoor: true);
            var doorway = new Vector3(rooms.Walls[0], s_centre.y + 1f, s_centre.z);
            var inside = new Vector3(doorway.x - 1f, doorway.y, doorway.z);
            var lights = new (string name, TexelLinkedGiLights.Source source)[] {
                ("a lamp beside the doors", Lamp(rooms, 1)),
                ("a lamp where the leaf swings", TexelLinkedGiLights.Source.Point(doorway + new Vector3(0.3f, 0.2f, 0.1f), Color.white, 6f)),
                ("a spot at the door", TexelLinkedGiLights.Source.Spot(inside, new Vector3(1f, -0.2f, 0.1f), Color.white, 6f, 70f, 40f)),
                ("a spot turned from the doors", TexelLinkedGiLights.Source.Spot(inside, Vector3.left, Color.white, 6f, 60f, 40f)),
                ("the sun through the front door", TexelLinkedGiLights.Source.Directional(new Vector3(-1f, -0.5f, 0.15f), Color.white)),
            };
            foreach ((string name, TexelLinkedGiLights.Source source) in lights) {
                using var runtime = new TexelLinkedGiRuntime(Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath), rooms.Data, null, 8);
                using var whole = new TexelLinkedGiRuntime(Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath), rooms.Data, null, 8);
                runtime.AddLight(source);
                whole.WholeMesh = true;
                TexelLinkedGiRuntime.DrawnLight drawnWhole = whole.AddLight(source);
                var blockers = new List<(TexelLinkedGiRuntime.Blocker part, TexelLinkedGiRuntime.Blocker whole)>();
                for (int door = 0; door < 2; door++) {
                    blockers.Add((runtime.AddBlocker(null, Matrix4x4.identity), whole.AddBlocker(null, Matrix4x4.identity)));
                }
                Update(runtime, 1);
                Update(whole, 1);
                Assert.That(runtime.ReadDirect(), Is.EqualTo(whole.ReadDirect()), $"{name}, no leaf yet");
                int draws = runtime.Draws, steps = 0;
                Vector3[] before = null;
                bool changed = false;
                foreach ((float first, float second) in new[] {
                    (0f, 0f), (10f, 0f), (40f, 0f), (90f, 0f), (60f, 0f), (5f, 0f), (5f, 30f), (5f, 80f), (5f, 20f), (25f, 50f), (70f, 10f), (70f, 10.5f),
                }) {
                    for (int door = 0; door < 2; door++) {
                        MeshRenderer leaf = rooms.Leaves[door];
                        Vector3 hinge = leaf.bounds.center + new Vector3(0f, 0f, -0.4f);
                        Matrix4x4 matrix = Matrix4x4.Translate(hinge) * Matrix4x4.Rotate(Quaternion.Euler(0f, door == 0 ? first : second, 0f))
                            * Matrix4x4.Translate(-hinge) * leaf.localToWorldMatrix;
                        Mesh mesh = leaf.GetComponent<MeshFilter>().sharedMesh;
                        if (blockers[door].part.Matrix != matrix) {
                            runtime.SetBlocker(blockers[door].part, mesh, matrix, true);
                            whole.SetBlocker(blockers[door].whole, mesh, matrix, true);
                        }
                    }
                    drawnWhole.Draw = true;
                    Update(runtime, 1);
                    Update(whole, 1);
                    Vector3[] light = runtime.ReadDirect(), expected = whole.ReadDirect();
                    Assert.That(light, Is.EqualTo(expected), $"{name}, the doors at {first} and {second} degrees");
                    changed |= before != null && !System.Linq.Enumerable.SequenceEqual(before, light);
                    before = light;
                    steps++;
                }
                TestContext.WriteLine($"{name}: {runtime.Draws - draws} drawn whole and {runtime.PartDraws} in part, of {steps}; triangles {runtime.TrianglesDrawn} of {whole.TrianglesDrawn}");
                bool away = name == "a spot turned from the doors";
                Assert.That(changed, Is.EqualTo(!away), $"{name}: the leaves change its light");
                // The spot at the door and the sun have all of this small scene in view.
                if (source.Kind == TexelLinkedGiLights.Kind.Point) {
                    Assert.That(runtime.TrianglesDrawn, Is.LessThan(0.9 * whole.TrianglesDrawn), $"{name}: geometry out of view is left out");
                }
                Assert.That(runtime.PartDraws, away ? Is.Zero : Is.GreaterThan(steps / 2), $"{name}: drawn in part");
                Assert.That(runtime.Draws - draws, away ? Is.Zero : Is.LessThan(steps / 2), $"{name}: drawn whole");
            }
        }

        [Test]
        public void AShutDoorBouncesItsRoomsLight([Values(false, true)] bool frontDoor) {
            // A lit room whose door is shut, to a second room or to the outside, against the same room with a wall of the leaf's
            // albedo in the doorway: near the door it is as bright, and further from it without the leaf's bounce.
            Rooms rooms = Build(frontDoor ? 1 : 2, frontDoor);
            double Shown(bool bounces) {
                using TexelLinkedGiRuntime runtime = Runtime(rooms.Data, bounces ? Leaves(rooms) : null);
                runtime.AddLight(Lamp(rooms, 0));
                Shut(runtime, rooms, 0, runtime.AddBlocker(null, Matrix4x4.identity), true);
                Settle(runtime);
                return NearDoor(runtime, rooms);
            }
            double shut = Shown(true), black = Shown(false);

            rooms.Doors[0].gameObject.SetActive(false);
            _scene.Slab(new Vector3(rooms.Walls[0], s_centre.y + 0.9f, s_centre.z), new Vector3(0.1f, 1.8f, 0.8f), _scene.Material(0.6f));
            TexelLinkedGiBaker.Result walled = TexelLinkedGiBaker.Compute(_scene.Volume);
            var wall = new Rooms { Data = walled.Data, Names = walled.Layout.RoomNames, Walls = rooms.Walls };
            using TexelLinkedGiRuntime reference = Runtime(wall.Data);
            reference.AddLight(Lamp(rooms, 0));
            Settle(reference);
            double expected = NearDoor(reference, wall);
            TestContext.WriteLine($"of the walled room's light near the doorway: {shut / expected:P1}, without the leaf's bounce {black / expected:P1}");
            Assert.That(shut, Is.EqualTo(expected).Within(0.05 * expected));
            Assert.That(Math.Abs(shut - expected), Is.LessThan(0.5 * Math.Abs(black - expected)), $"without its bounce {black / expected:P1}");
        }

        [Test]
        public void AnOpenLeafSendsNothing() {
            Rooms rooms = Build(2, frontDoor: false);
            using TexelLinkedGiRuntime with = Runtime(rooms.Data, Leaves(rooms)), without = Runtime(rooms.Data);
            with.AddLight(Lamp(rooms, 0));
            without.AddLight(Lamp(rooms, 0));
            // Shut for a while first: nothing of the leaf's light stays.
            with.SetOpenness(rooms.Index(0), 0f);
            Update(with, 5);
            with.SetOpenness(rooms.Index(0), 1f);
            Settle(with);
            Settle(without);
            Vector3[] light = with.ReadIncoming(), expected = without.ReadIncoming();
            for (int t = 0; t < light.Length; t++) {
                Assert.That(light[t].x, Is.EqualTo(expected[t].x).Within(1e-3f * expected[t].x + 1e-6f), $"texel {t}");
            }
        }

        [UnityTest]
        public IEnumerator EachRoomsLightIsReadBack() {
            // The mean bounce light of each room's texels, by area, read back without waiting: what settles the bounce, and what lights a leaf with
            // no wall beside it.
            Rooms rooms = Build(2, frontDoor: false);
            TexelLinkedGiRuntime.Leaf[] leaves = Leaves(rooms);
            leaves[rooms.Index(0)].Doorway = default;
            using TexelLinkedGiRuntime runtime = Runtime(rooms.Data, leaves);
            runtime.AddLight(Lamp(rooms, 0));
            Settle(runtime);
            // The read back's answer comes in the Editor's update: frames until one was asked for after the light settled.
            int asked = runtime.RoomLightVersion;
            for (int frame = 0; frame < 300 && runtime.RoomLightVersion < asked + 2; frame++) {
                Update(runtime, 1);
                AsyncGPUReadback.WaitAllRequests();
                yield return null;
            }
            Assert.That(runtime.RoomLightVersion, Is.GreaterThanOrEqualTo(asked + 2), "read back");
            Vector3[] incoming = runtime.ReadIncoming();
            for (int room = 0; room < 2; room++) {
                int index = rooms.Room(room);
                double sum = 0.0, area = 0.0;
                for (int t = 0; t < rooms.Data.TexelCount; t++) {
                    if (rooms.Data.TexelRooms[t] == index) {
                        sum += incoming[t].x * rooms.Data.TexelPositions[t].w;
                        area += rooms.Data.TexelPositions[t].w;
                    }
                }
                Assert.That(runtime.RoomLight[index].x, Is.EqualTo(sum / area).Within(0.01 * sum / area), $"room {room}");
                Assert.That(runtime.DoorLight(rooms.Index(0), room), Is.EqualTo(runtime.RoomLight[index]), "beside a door with no wall to look at");
            }
            Assert.That(runtime.RoomLight[rooms.Room(0)].x, Is.GreaterThan(runtime.RoomLight[rooms.Room(1)].x), "the lamp's room the brighter");
        }

        [UnityTest]
        public IEnumerator ALeafTakesTheLightOfTheWallsRoundItsDoorway() {
            // A dark room and one with a lamp, and the door between them, hinged at one side of its doorway: shut, each side has the light of the
            // wall it is in; swung into the dark room, the side turned from the doorway stays as dark, and the other has some of the lit room's.
            Rooms rooms = Build(2, frontDoor: false);
            MeshRenderer leaf = rooms.Leaves[0];
            using TexelLinkedGiRuntime runtime = Runtime(rooms.Data, Leaves(rooms));
            runtime.AddLight(Lamp(rooms, 1));
            var ranks = Array.ConvertAll(rooms.Order, opening => new Vector2Int(rooms.Room(0), rooms.Room(1)));
            var doors = new TexelLinkedGiDoors(runtime, rooms.Order, ranks);
            int door = rooms.Index(0);
            float x = rooms.Walls[0], hinge = s_centre.z - 0.4f;
            foreach (float angle in new[] { 0f, 100f }) {
                rooms.Doors[0].Open = angle > 0f ? 1f : 0f;
                float turn = angle * Mathf.Deg2Rad;
                leaf.transform.SetPositionAndRotation(new Vector3(x - 0.4f * Mathf.Sin(turn), s_centre.y + 0.9f, hinge + 0.4f * Mathf.Cos(turn)), Quaternion.Euler(0f, -angle, 0f));
                doors.Update();
                Settle(runtime);
                int asked = runtime.RoomLightVersion;
                for (int frame = 0; frame < 300 && runtime.RoomLightVersion < asked + 2; frame++) {
                    Update(runtime, 1);
                    AsyncGPUReadback.WaitAllRequests();
                    yield return null;
                }
                doors.Update();
                float dark = runtime.DoorLight(door, 0).x, lit = runtime.DoorLight(door, 1).x;
                (float least, float most) = OnWall(runtime, rooms, 0);
                Assert.That(dark, Is.InRange(least, most + 1e-6f), $"round the door in the dark room, {angle} degrees");
                (least, most) = OnWall(runtime, rooms, 1);
                Assert.That(lit, Is.InRange(least, most), $"and in the lit one, {angle} degrees");
                Assert.That(lit, Is.GreaterThan(4f * dark));
                (float away, float towards, Vector4 edges) = OnLeaf(leaf);
                TestContext.WriteLine($"{angle} degrees: walls {dark:G3} and {lit:G3}, the leaf's sides {away:G3} and {towards:G3}, its edges {edges.x:G3}, {edges.w:P0}");
                Assert.That(away, Is.EqualTo(dark).Within(1e-3f * lit), $"the side facing the dark room, {angle} degrees");
                Assert.That(edges.w, Is.EqualTo(angle > 0f ? 1f : 0f), "shut, what stands out from a side is lit as that; swung out, as the room it is in");
                Assert.That(angle == 0f || Mathf.Abs(edges.x - dark) < 1e-3f * lit, Is.True, "which is dark");
                Assert.That(towards, angle == 0f ? Is.EqualTo(lit).Within(1e-3f * lit) : Is.InRange(dark + 0.1f * (lit - dark), dark + 0.35f * (lit - dark)), $"the other side, {angle} degrees");
            }
            doors.Release();
            Assert.That(leaf.HasPropertyBlock(), Is.False, "given back");
        }

        // The light on a leaf's side that faces the room in front when it is shut, on its other side and on its edges, red, as the shader reads it.
        static (float away, float towards, Vector4 edges) OnLeaf(MeshRenderer leaf) {
            var block = new MaterialPropertyBlock();
            leaf.GetPropertyBlock(block);
            Vector4 probe = block.GetVector("unity_SHAr");
            float At(Vector3 n) => probe.x * n.x + probe.y * n.y + probe.z * n.z + probe.w;
            return (At(-leaf.transform.right), At(leaf.transform.right), block.GetVector("_TexelLinkedGiLeafEdges"));
        }

        // The least and the most bounce light of the wall's texels round the first doorway, on its side in a room.
        static (float least, float most) OnWall(TexelLinkedGiRuntime runtime, Rooms rooms, int room) {
            Vector3[] incoming = runtime.ReadIncoming();
            float facing = room == 0 ? -1f : 1f, least = float.MaxValue, most = 0f;
            for (int t = 0; t < rooms.Data.TexelCount; t++) {
                Vector4 at = rooms.Data.TexelPositions[t];
                if (rooms.Data.TexelRooms[t] == rooms.Room(room) && rooms.Data.TexelNormals[t].x * facing > 0.9f && Mathf.Abs(at.x - rooms.Walls[0]) < 0.1f) {
                    least = Mathf.Min(least, incoming[t].x);
                    most = Mathf.Max(most, incoming[t].x);
                }
            }
            return (least, most);
        }

        [Test]
        public void ALeafsPartsTakeThePlaneOfThePanelTheyAreMountedOn() {
            Material grey = _scene.Material(0.5f);
            // Two shutters beside each other, the right one swung out, with a plate on each.
            MeshRenderer left = _scene.Leaf(s_centre + new Vector3(0f, 1f, -0.5f), new Vector3(0.05f, 2f, 1f), grey);
            MeshRenderer right = _scene.Leaf(s_centre + new Vector3(0.5f, 1f, 1f), new Vector3(0.05f, 2f, 1f), grey);
            right.transform.rotation = Quaternion.Euler(0f, 90f, 0f);
            MeshRenderer leftPlate = _scene.Leaf(s_centre + new Vector3(0.04f, 1f, -0.2f), new Vector3(0.02f, 0.2f, 0.1f), grey);
            MeshRenderer rightPlate = _scene.Leaf(s_centre + new Vector3(0.3f, 1f, 0.96f), new Vector3(0.1f, 0.2f, 0.02f), grey);
            var leaf = new Renderer[] { leftPlate, left, rightPlate, right };
            Assert.That(TexelLinkedGiDoors.PanelOf(leftPlate, leaf), Is.SameAs(left));
            Assert.That(TexelLinkedGiDoors.PanelOf(rightPlate, leaf), Is.SameAs(right));
            Assert.That(TexelLinkedGiDoors.PanelOf(left, leaf), Is.SameAs(left));
            Assert.That(TexelLinkedGiDoors.PanelOf(right, leaf), Is.SameAs(right));
            Vector4 plane = TexelLinkedGiDoors.MiddlePlane(left);
            Assert.That(Mathf.Abs(plane.x), Is.EqualTo(1f).Within(1e-4f), "across its 5 cm");
            float Side(Vector4 of, Vector3 point) => Vector3.Dot(of, point) + of.w;
            Assert.That(Side(plane, s_centre + new Vector3(0.02f, 0.3f, -0.9f)) * plane.x, Is.EqualTo(0.02f).Within(1e-3f));
            Assert.That(Side(plane, s_centre + new Vector3(-0.02f, 1.7f, -0.1f)) * plane.x, Is.EqualTo(-0.02f).Within(1e-3f));
            Assert.That(Mathf.Abs(TexelLinkedGiDoors.MiddlePlane(right).z), Is.EqualTo(1f).Within(1e-4f), "turned with it");
        }

        [Test]
        public void ALeafsFacesTakeTheLightOfTheRoomsTheyLookInto() {
            Vector3 front = new Vector3(0.05f, 0.1f, 0.2f), back = new Vector3(0.8f, 0.6f, 0.4f), between = (front + back) * 0.5f;
            foreach (Vector3 outward in new[] { new Vector3(0.6f, 0f, -0.8f), Vector3.up, new Vector3(2f, 3f, -6f) / 7f }) {
                SphericalHarmonicsL2 probe = TexelLinkedGiDoors.Probe(front, back, outward);
                Vector3 across = Vector3.Cross(outward, new Vector3(0.3f, 0.5f, 0.8f)).normalized;
                Vector3[] directions = { outward, -outward, across, Vector3.Cross(outward, across) };
                var light = new Color[4];
                probe.Evaluate(directions, light);
                for (int c = 0; c < 3; c++) {
                    Assert.That(light[0][c], Is.EqualTo(back[c]).Within(1e-4f), "the face looking into the room behind");
                    Assert.That(light[1][c], Is.EqualTo(front[c]).Within(1e-4f), "the face looking into the room in front");
                    Assert.That(light[2][c], Is.EqualTo(between[c]).Within(1e-4f), "one looking into neither");
                    Assert.That(light[3][c], Is.EqualTo(between[c]).Within(1e-4f), "and the other");
                }
            }
        }

        sealed class Rooms {
            public TexelLinkedGiData Data;
            public string[] Names;
            public TexelLinkedGiOpening[] Order = Array.Empty<TexelLinkedGiOpening>();
            public List<TexelLinkedGiOpening> Doors = new List<TexelLinkedGiOpening>();
            public List<MeshRenderer> Leaves = new List<MeshRenderer>();
            /// <summary>Where each wall with a doorway stands, along x.</summary>
            public List<float> Walls = new List<float>();

            /// <summary>A door's number, as the links' paths name it.</summary>
            public int Index(int door) => Array.IndexOf(Order, Doors[door]);

            public int Room(int room) => Array.IndexOf(Names, $"Room {room}");
        }

        // Rooms 2 m inside in a row from west to east, 0.1 m walls, a doorway 0.8 m wide and 1.8 m high with a door in each
        // wall between them, and with a front door, one in the east end wall to the outside; baked with every door open.
        Rooms Build(int count, bool frontDoor) {
            Material grey = _scene.Material(0.6f);
            var rooms = new Rooms();
            float length = count * Pitch, west = s_centre.x - length * 0.5f;
            _scene.Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(length + 0.1f, 0.1f, 2.2f), grey);
            _scene.Slab(s_centre + new Vector3(0f, 2.05f, 0f), new Vector3(length + 0.1f, 0.1f, 2.2f), grey);
            _scene.Slab(s_centre + new Vector3(0f, 1f, -1.05f), new Vector3(length + 0.1f, 2f, 0.1f), grey);
            _scene.Slab(s_centre + new Vector3(0f, 1f, 1.05f), new Vector3(length + 0.1f, 2f, 0.1f), grey);
            _scene.Slab(new Vector3(west, s_centre.y + 1f, s_centre.z), new Vector3(0.1f, 2f, 2.2f), grey);
            for (int wall = 1; wall <= count; wall++) {
                float x = west + wall * Pitch;
                if (wall == count && !frontDoor) {
                    _scene.Slab(new Vector3(x, s_centre.y + 1f, s_centre.z), new Vector3(0.1f, 2f, 2.2f), grey);
                    continue;
                }
                _scene.Slab(new Vector3(x, s_centre.y + 1f, s_centre.z - 0.7f), new Vector3(0.1f, 2f, 0.6f), grey);
                _scene.Slab(new Vector3(x, s_centre.y + 1f, s_centre.z + 0.7f), new Vector3(0.1f, 2f, 0.6f), grey);
                _scene.Slab(new Vector3(x, s_centre.y + 1.9f, s_centre.z), new Vector3(0.1f, 0.2f, 0.8f), grey);
                rooms.Walls.Add(x);
                rooms.Doors.Add(_scene.Opening(new Vector3(x, s_centre.y, s_centre.z), Vector3.right, new Vector2(0.8f, 1.8f), 0.1f, door: true));
                rooms.Leaves.Add(_scene.Leaf(new Vector3(x, s_centre.y + 0.9f, s_centre.z), new Vector3(0.04f, 1.8f, 0.8f), grey));
            }
            for (int room = 0; room < count; room++) {
                _scene.Room($"Room {room}", new Vector3(west + (room + 0.5f) * Pitch, s_centre.y + 1f, s_centre.z), new Vector3(2f, 2f, 2f));
            }
            _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(length + 2f, 4f, 4f));
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_scene.Volume);
            rooms.Data = result.Data;
            rooms.Names = result.Layout.RoomNames;
            rooms.Order = result.Layout.Openings;
            return rooms;
        }

        // A door shut, its leaf in its doorway, or open, its leaf gone.
        static void Shut(TexelLinkedGiRuntime runtime, Rooms rooms, int door, TexelLinkedGiRuntime.Blocker blocker, bool shut) {
            runtime.SetOpenness(rooms.Index(door), shut ? 0f : 1f);
            MeshRenderer leaf = rooms.Leaves[door];
            runtime.SetBlocker(blocker, leaf.GetComponent<MeshFilter>().sharedMesh, leaf.localToWorldMatrix, shut);
        }

        // The doors' leaves as a bake gives them to the runtime.
        static TexelLinkedGiRuntime.Leaf[] Leaves(Rooms rooms) {
            var leaves = new TexelLinkedGiRuntime.Leaf[rooms.Order.Length];
            for (int door = 0; door < rooms.Doors.Count; door++) {
                TexelLinkedGiOpening opening = rooms.Doors[door];
                opening.SetLeaf(new Renderer[] { rooms.Leaves[door] });
                int behind = rooms.Room(door + 1);
                leaves[rooms.Index(door)] = new TexelLinkedGiRuntime.Leaf {
                    Rooms = new Vector2Int(rooms.Room(door), behind >= 0 ? behind : rooms.Data.RoomCount), Albedo = TexelLinkedGiBaker.LeafAlbedo(opening),
                    Doorway = new TexelLinkedGiDoorway(opening),
                };
            }
            return leaves;
        }

        // The mean bounce light of the first room's texels within 1.25 m of its doorway, the doorway's own left out.
        static double NearDoor(TexelLinkedGiRuntime runtime, Rooms rooms) {
            Vector3[] incoming = runtime.ReadIncoming();
            var middle = new Vector3(rooms.Walls[0], s_centre.y + 0.9f, s_centre.z);
            double sum = 0.0, area = 0.0;
            for (int t = 0; t < rooms.Data.TexelCount; t++) {
                Vector4 position = rooms.Data.TexelPositions[t];
                if (rooms.Data.TexelRooms[t] == rooms.Room(0) && !InDoorway(rooms, position) && ((Vector3)position - middle).magnitude < 1.25f) {
                    sum += incoming[t].x * position.w;
                    area += position.w;
                }
            }
            Assert.That(area, Is.GreaterThan(0.0));
            return sum / area;
        }

        // A lamp off the middle of a room, away from its doorways.
        static TexelLinkedGiLights.Source Lamp(Rooms rooms, int room) {
            int count = rooms.Names.Length - 1;
            float x = s_centre.x - count * Pitch * 0.5f + (room + 0.5f) * Pitch - 0.3f;
            return TexelLinkedGiLights.Source.Point(new Vector3(x, s_centre.y + 1.5f, s_centre.z + 0.4f), Color.white, 6f);
        }

        // The light a room's texels receive, red, times their areas: the bounce and the sky, and with direct, the lamps' too.
        static double Light(TexelLinkedGiRuntime runtime, Rooms rooms, int room, bool direct) {
            Vector3[] incoming = runtime.ReadIncoming();
            Vector3[] lit = direct ? runtime.ReadDirect() : null;
            int index = rooms.Room(room);
            Assert.That(index, Is.GreaterThanOrEqualTo(0), $"room {room}");
            double sum = 0.0;
            for (int t = 0; t < rooms.Data.TexelCount; t++) {
                if (rooms.Data.TexelRooms[t] == index && !InDoorway(rooms, rooms.Data.TexelPositions[t])) {
                    sum += (incoming[t].x + (direct ? lit[t].x : 0f)) * rooms.Data.TexelPositions[t].w;
                }
            }
            return sum;
        }

        // A texel of a doorway's reveal, or the floor under it: it straddles the door, and lies on both sides of it.
        static bool InDoorway(Rooms rooms, Vector4 position) {
            foreach (float wall in rooms.Walls) {
                if (Mathf.Abs(position.x - wall) < 0.05f + 0.125f && Mathf.Abs(position.z - s_centre.z) < 0.55f) {
                    return true;
                }
            }
            return false;
        }

        static TexelLinkedGiRuntime Runtime(TexelLinkedGiData data, TexelLinkedGiRuntime.Leaf[] leaves = null) =>
            new TexelLinkedGiRuntime(Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath), data, leaves);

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
