using System.Linq;
using Acurati.TracedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TracedGi.Tests {
    /// <summary>
    /// Cells (Docs/traced-surface-gi/design.md, Cells): two rooms joined by a doorway, split into rooms. Each room is a cell with a hierarchy
    /// of its own, its texels in it, and a ray from a texel tracing its cell first and the whole scene beyond the doorway:
    /// the light comes out as without cells, the room beyond the doorway lit through it. Needs a graphics device.
    /// </summary>
    sealed class TracedGiCellTests : TracedGiTestScene {
        static Color[] Converge(TracedGiRuntime runtime, TracedGiData data, TracedGiLights lights) {
            for (int frame = 0; frame < 3000; frame++) {
                uint moved = lights.Update(out bool changed, out uint fresh);
                var commands = new CommandBuffer();
                runtime.Record(commands, TracedGiView.Light, 0, lights.Occupied, moved, fresh, lights.Data, lights.Multipliers, default, changed);
                Graphics.ExecuteCommandBuffer(commands);
                AsyncGPUReadback.WaitAllRequests();
                commands.Release();
                if (frame > 0 && runtime.Converging == 0u) {
                    break;
                }
            }
            Assert.That(runtime.Converging, Is.Zero, "every layer converged");
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(runtime.ShownBuffer);
            request.WaitForCompletion();
            Vector4[] shown = request.GetData<Vector4>().ToArray();
            return Enumerable.Range(0, data.TexelCount).Select(t => new Color(shown[t].x, shown[t].y, shown[t].z, 1f)).ToArray();
        }

        static Vector3 Centre(TracedGiData data, int texel) {
            Vector3 sum = Vector3.zero;
            for (int s = 0; s < data.TexelSampleCount[texel]; s++) {
                sum += data.SamplePositions[texel * TracedGiData.MaxSamplePoints + s];
            }
            return sum / Mathf.Max(1, data.TexelSampleCount[texel]);
        }

        // The texels on the floor's top inside a room: west of the middle wall, or east of it.
        static int[] FloorTexels(TracedGiData data, bool west) => Enumerable.Range(0, data.TexelCount).Where(t => {
            Vector3 c = Centre(data, t);
            return Mathf.Abs(c.y) < 0.02f && Mathf.Abs(c.z) < 1.9f && (west ? c.x < 0.2f && c.x > -3.9f : c.x > 0.55f && c.x < 3.9f);
        }).ToArray();

        TracedGiVolume SplitVolume(bool split) {
            TracedGiVolume volume = Volume(new Vector3(9f, 6f, 5f));
            volume.SplitIntoRooms = split;
            return volume;
        }

        [Test]
        public void EachRoomIsACellHoldingItsTexels() {
            TwoRoomsWithADoor();
            TracedGiData data = TracedGiBuilder.Compute(SplitVolume(true)).Data;
            Assert.That(data.CellNames.Length, Is.EqualTo(2), "the two rooms, and not the exterior: " + string.Join(", ", data.CellNames));
            int[] west = FloorTexels(data, true), east = FloorTexels(data, false);
            Assert.That(west.Length, Is.GreaterThan(100));
            Assert.That(east.Length, Is.GreaterThan(100));
            int westCell = data.TexelCell[west[0]], eastCell = data.TexelCell[east[0]];
            Assert.That(westCell, Is.Not.EqualTo(eastCell), "the rooms are different cells");
            Assert.That(west.Count(t => data.TexelCell[t] == westCell), Is.EqualTo(west.Length), "every west floor texel in the west cell");
            Assert.That(east.Count(t => data.TexelCell[t] == eastCell), Is.EqualTo(east.Length), "every east floor texel in the east cell");
            for (int c = 0; c < data.CellNames.Length; c++) {
                Assert.That(data.CellNodes[c * 2 + 1], Is.GreaterThan(data.CellNodes[c * 2]), $"{data.CellNames[c]} has a hierarchy");
                Assert.That(data.CellNodes[c * 2], Is.GreaterThanOrEqualTo((uint)data.SceneNodes), "after the scene's");
            }
            Assert.That(data.SceneTriangles, Is.LessThan(data.BvhTriangles.Length / 3), "the cells' triangles are copies after the scene's");
            // The coarse grid, for a light's cell at runtime: certain in the middle of a room, none in the wall between.
            Assert.That(data.CellAt(new Vector3(-2f, 1.5f, 0.3f)), Is.EqualTo(westCell), "a point in the west room");
            Assert.That(data.CellAt(new Vector3(2.2f, 1.2f, -1f)), Is.EqualTo(eastCell), "a point in the east room");
            Assert.That(data.CellAt(new Vector3(0.37f, 1.2f, 1.2f)), Is.EqualTo(-1), "none in the middle wall");
            Assert.That(data.ProbeCell.Length, Is.EqualTo(data.ProbePositions.Length));
            int[] westProbes = Enumerable.Range(0, data.ProbePositions.Length).Where(p => {
                Vector3 q = data.ProbePositions[p];
                return q.x > -3.7f && q.x < -0.3f && Mathf.Abs(q.z) < 1.7f && q.y > 0.3f && q.y < 2.2f;
            }).ToArray();
            Assert.That(westProbes, Is.Not.Empty, "probes in the west room");
            string wrong = string.Join(", ", westProbes.Where(p => data.ProbeCell[p] != westCell).Select(p => $"{data.ProbePositions[p]} in {data.ProbeCell[p]}"));
            Assert.That(wrong, Is.Empty, "probes in the west room are in its cell");
        }

        // A 3 m x 2.5 m x 3 m room around x; its ceiling in two halves, a slit between them.
        void ClosedRoom(float x, float slit) {
            Box("Floor", new Vector3(x, -0.1f, 0f), new Vector3(3.4f, 0.2f, 3.4f));
            float half = (3.4f - slit) * 0.5f;
            Box("Ceiling west", new Vector3(x - (slit + half) * 0.5f, 2.6f, 0f), new Vector3(half, 0.2f, 3.4f));
            Box("Ceiling east", new Vector3(x + (slit + half) * 0.5f, 2.6f, 0f), new Vector3(half, 0.2f, 3.4f));
            foreach (float side in new[] { -1.6f, 1.6f }) {
                Box("Wall x", new Vector3(x + side, 1.25f, 0f), new Vector3(0.2f, 2.5f, 3.4f));
                Box("Wall z", new Vector3(x, 1.25f, side), new Vector3(3f, 2.5f, 0.2f));
            }
        }

        [Test]
        public void ARoomNoRayLeavesIsSealed() {
            ClosedRoom(-2.5f, 0f);
            ClosedRoom(2.5f, 0.1f);
            TracedGiVolume volume = Volume(new Vector3(11f, 6f, 5f));
            var settings = new SerializedObject(volume);
            settings.FindProperty("_splitIntoRooms").boolValue = true;
            settings.FindProperty("_buildRoomShading").boolValue = true;
            settings.ApplyModifiedPropertiesWithoutUndo();
            TracedGiData data = TracedGiBuilder.Compute(volume).Data;
            Assert.That(data.CellNames.Length, Is.EqualTo(2), "the two rooms: " + string.Join(", ", data.CellNames));
            int closed = data.CellAt(new Vector3(-2.5f, 1.2f, 0f)), slit = data.CellAt(new Vector3(2.5f, 1.2f, 0f));
            Assert.That(data.SealedCells, Is.EqualTo(1u << closed), $"the closed room only, not cell {slit} under the slit");
            Assert.That(TracedGiData.FromBytes(data.ToBytes()).SealedCells, Is.EqualTo(data.SealedCells));
        }

        // A cavity: a 2 m x 1.5 m x 2 m box whose floor and ceiling are slabs facing into it and whose walls are single-sided
        // quads facing out, so from inside most of what surrounds it is the back of a face.
        void Cavity() {
            Box("Cavity floor", new Vector3(0f, -0.05f, 0f), new Vector3(2.2f, 0.1f, 2.2f));
            Box("Cavity ceiling", new Vector3(0f, 1.55f, 0f), new Vector3(2.2f, 0.1f, 2.2f));
            // A quad faces -z; each turned to face away from the box.
            foreach ((Vector3 at, float turn) in new[] { (new Vector3(0f, 0.75f, -1f), 0f), (new Vector3(0f, 0.75f, 1f), 180f),
                         (new Vector3(1f, 0.75f, 0f), -90f), (new Vector3(-1f, 0.75f, 0f), 90f) }) {
                GameObject quad = Box($"Cavity wall {turn}", at, new Vector3(2f, 1.5f, 1f), null, PrimitiveType.Quad);
                quad.transform.rotation = Quaternion.Euler(0f, turn, 0f);
            }
        }

        [Test]
        public void TexelsFacingACavityAreDropped() {
            Cavity();
            int Inside(TracedGiData data) => Enumerable.Range(0, data.TexelCount).Count(t => {
                Vector3 c = Centre(data, t);
                return Mathf.Abs(c.x) < 0.95f && Mathf.Abs(c.z) < 0.95f && c.y > -0.01f && c.y < 1.51f;
            });
            TracedGiVolume plain = Volume(new Vector3(5f, 5f, 5f));
            int without = Inside(TracedGiBuilder.Compute(plain).Data);
            TracedGiVolume split = Volume(new Vector3(5f, 5f, 5f));
            split.SplitIntoRooms = true;
            TracedGiRoomFinder.Result rooms = TracedGiRoomFinder.FindNow(split);
            Assert.That(rooms.Rooms.Count(r => r.Hidden), Is.EqualTo(1), TracedGiRoomFinder.Summary(null, rooms));
            TracedGiData data = TracedGiBuilder.Compute(split).Data;
            // The buried test already drops most of them: their rays mostly hit the walls' backs. Rooms drop the rest.
            Debug.Log($"Texels facing the cavity: {without} without rooms, {Inside(data)} with");
            Assert.That(Inside(data), Is.Zero, "with rooms, none: they face only the cavity");
            Assert.That(data.TexelCount, Is.GreaterThan(100), "the slabs' outer faces keep theirs");
            Assert.That(data.CellNames, Is.Empty, "a cavity is no cell, nor the exterior");
        }

        [Test]
        public void CellsGiveTheSameLightThroughTheDoorway() {
            TwoRoomsWithADoor();
            GameObject lamp = Track(new GameObject("Lamp"));
            lamp.transform.position = new Vector3(-2f, 1.5f, 0.3f);
            var light = lamp.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 12f;
            light.bounceIntensity = 1f;

            float[] Means(bool split) {
                TracedGiData data = TracedGiBuilder.Compute(SplitVolume(split)).Data;
                Assert.That(data.CellNames.Length, Is.EqualTo(split ? 2 : 0));
                using var runtime = new TracedGiRuntime(Resources.Load<ComputeShader>(TracedGiRuntime.ComputeResourcePath), data);
                Color[] shown = Converge(runtime, data, new TracedGiLights());
                return new[] { true, false }.Select(west => FloorTexels(data, west).Average(t => shown[t].r)).ToArray();
            }

            float[] without = Means(false), with = Means(true);
            Debug.Log($"Floor light, west and east room: without cells {without[0]:F4}, {without[1]:F4}; with {with[0]:F4}, {with[1]:F4}");
            Assert.That(with[1], Is.GreaterThan(0.02f * with[0]), "the east room is lit through the doorway");
            Assert.That(with[0], Is.EqualTo(without[0]).Within(without[0] * 0.03f), "the lamp's room as without cells");
            Assert.That(with[1], Is.EqualTo(without[1]).Within(without[1] * 0.05f), "the room beyond the doorway as without cells");
        }
    }
}
