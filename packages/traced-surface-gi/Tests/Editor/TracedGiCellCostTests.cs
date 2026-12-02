using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Acurati.TracedGi.Editor;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace Acurati.TracedGi.Tests {
    /// <summary>
    /// What cells save (Docs/traced-surface-gi/design.md, Cells): a house of 4 x 3 rooms with doorways, each holding 25 high-poly spheres as
    /// occluders, about 230,000 triangles, lit by three lamps; built without cells and with, and the two converged frame
    /// by frame in turn (this machine's GPU timings drift, so the two must share the session), then the frame a lamp moves
    /// timed in turn. Explicit: run with --include-explicit true.
    /// </summary>
    sealed class TracedGiCellCostTests : TracedGiTestScene {
        const int RoomsX = 4, RoomsZ = 3;
        const float Room = 4f, Height = 2.5f, Wall = 0.1f;

        // One frame, timed on the CPU from submitting it to a 4-byte readback after it: the GPU's time plus a little.
        static double Frame(TracedGiRuntime runtime, TracedGiLights lights, GraphicsBuffer fence) {
            uint moved = lights.Update(out bool changed, out uint fresh);
            var commands = new CommandBuffer();
            bool recorded = runtime.Record(commands, TracedGiView.Light, 0, lights.Occupied, moved, fresh, lights.Data, lights.Multipliers, default, changed);
            var watch = Stopwatch.StartNew();
            Graphics.ExecuteCommandBuffer(commands);
            AsyncGPUReadback.Request(fence, 4, 0).WaitForCompletion();
            double ms = watch.Elapsed.TotalMilliseconds;
            AsyncGPUReadback.WaitAllRequests();
            commands.Release();
            return recorded ? ms : 0.0;
        }

        // A wall segment from a to b (along x or z) with a doorway 1 m wide and 2 m high in its middle.
        void WallWithDoor(string name, Vector3 a, Vector3 b) {
            bool alongX = Mathf.Abs(b.x - a.x) > Mathf.Abs(b.z - a.z);
            float length = alongX ? b.x - a.x : b.z - a.z;
            Vector3 dir = alongX ? Vector3.right : Vector3.forward;
            Vector3 Size(float l, float h) => alongX ? new Vector3(l, h, Wall) : new Vector3(Wall, h, l);
            float side = (length - 1f) * 0.5f;
            Box(name + " a", a + dir * (side * 0.5f) + Vector3.up * (Height * 0.5f), Size(side, Height));
            Box(name + " b", b - dir * (side * 0.5f) + Vector3.up * (Height * 0.5f), Size(side, Height));
            Box(name + " lintel", a + dir * (length * 0.5f) + Vector3.up * (2f + (Height - 2f) * 0.5f), Size(1f, Height - 2f));
        }

        void House() {
            float w = RoomsX * Room, d = RoomsZ * Room;
            Box("Floor", new Vector3(w * 0.5f, -0.05f, d * 0.5f), new Vector3(w + 0.2f, 0.1f, d + 0.2f));
            Box("Ceiling", new Vector3(w * 0.5f, Height + 0.05f, d * 0.5f), new Vector3(w + 0.2f, 0.1f, d + 0.2f));
            Box("South", new Vector3(w * 0.5f, Height * 0.5f, -0.05f), new Vector3(w + 0.2f, Height, Wall));
            Box("North", new Vector3(w * 0.5f, Height * 0.5f, d + 0.05f), new Vector3(w + 0.2f, Height, Wall));
            Box("West", new Vector3(-0.05f, Height * 0.5f, d * 0.5f), new Vector3(Wall, Height, d));
            Box("East", new Vector3(w + 0.05f, Height * 0.5f, d * 0.5f), new Vector3(Wall, Height, d));
            for (int i = 1; i < RoomsX; i++) {
                for (int j = 0; j < RoomsZ; j++) {
                    WallWithDoor($"Wall x{i} z{j}", new Vector3(i * Room, 0f, j * Room), new Vector3(i * Room, 0f, (j + 1) * Room));
                }
            }
            for (int j = 1; j < RoomsZ; j++) {
                for (int i = 0; i < RoomsX; i++) {
                    WallWithDoor($"Wall z{j} x{i}", new Vector3(i * Room, 0f, j * Room), new Vector3((i + 1) * Room, 0f, j * Room));
                }
            }
            // The furniture: 25 spheres a room, occluders (no lightmap UVs), 768 triangles each.
            for (int i = 0; i < RoomsX; i++) {
                for (int j = 0; j < RoomsZ; j++) {
                    for (int k = 0; k < 25; k++) {
                        var at = new Vector3(i * Room + 0.8f + (k % 5) * 0.6f, 0.4f + (k % 2) * 0.5f, j * Room + 0.8f + (k / 5) * 0.6f);
                        GameObject sphere = Box($"Sphere {i} {j} {k}", at, Vector3.one * 0.35f, null, PrimitiveType.Sphere);
                        var filter = sphere.GetComponent<MeshFilter>();
                        Mesh mesh = Track(Object.Instantiate(filter.sharedMesh));
                        mesh.uv2 = null;
                        filter.sharedMesh = mesh;
                    }
                }
            }
        }

        static Light Lamp(GameObject go, Vector3 at) {
            go.transform.position = at;
            var light = go.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 7f;
            light.bounceIntensity = 1f;
            return light;
        }

        [Test, Explicit]
        public void CellsCost() {
            House();
            var lamps = new[] { new Vector3(2f, 2f, 2f), new Vector3(10f, 2f, 6f), new Vector3(14f, 2f, 10f) }
                .Select((p, i) => Lamp(Track(new GameObject($"Lamp {i}")), p)).ToArray();

            var report = new List<string>();
            TracedGiData Build(bool split) {
                TracedGiVolume volume = Volume(new Vector3(RoomsX * Room + 1f, Height + 1f, RoomsZ * Room + 1f));
                volume.transform.position = new Vector3(RoomsX * Room * 0.5f, Height * 0.5f, RoomsZ * Room * 0.5f);
                volume.SplitIntoRooms = split;
                var watch = Stopwatch.StartNew();
                TracedGiData built = TracedGiBuilder.Compute(volume).Data;
                report.Add($"built {(split ? "with" : "without")} cells in {watch.Elapsed.TotalSeconds:F1} s");
                return built;
            }
            TracedGiData plain = Build(false), cells = Build(true);
            Assert.That(cells.CellNames.Length, Is.GreaterThanOrEqualTo(RoomsX * RoomsZ), "a cell per room: " + string.Join(", ", cells.CellNames));
            int lampCells = lamps.Count(l => cells.CellAt(l.transform.position) >= 0);
            var cellNodes = Enumerable.Range(0, cells.CellNames.Length).Select(c => (int)(cells.CellNodes[c * 2 + 1] - cells.CellNodes[c * 2])).ToArray();

            var compute = Resources.Load<ComputeShader>(TracedGiRuntime.ComputeResourcePath);
            using var fence = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4);
            using var a = new TracedGiRuntime(compute, plain);
            using var b = new TracedGiRuntime(compute, cells);
            var lightsA = new TracedGiLights();
            var lightsB = new TracedGiLights();
            var timesA = new List<double>();
            var timesB = new List<double>();
            int frames = 0;
            for (; frames < 20000 && (frames < 2 || a.Converging != 0u || b.Converging != 0u); frames++) {
                // Alternate which goes first, so neither always follows the other's work.
                if (frames % 2 == 0) {
                    timesA.Add(Frame(a, lightsA, fence));
                    timesB.Add(Frame(b, lightsB, fence));
                } else {
                    timesB.Add(Frame(b, lightsB, fence));
                    timesA.Add(Frame(a, lightsA, fence));
                }
            }
            double Median(List<double> x) => x.OrderBy(t => t).ElementAt(x.Count / 2);
            double totalA = timesA.Sum(), totalB = timesB.Sum();

            // The frame a lamp moves: every texel's direct light again, a shadow ray per sample point and light.
            var movedA = new List<double>();
            var movedB = new List<double>();
            for (int k = 0; k < 10; k++) {
                foreach (bool first in new[] { k % 2 == 0, k % 2 != 0 }) {
                    lamps[1].transform.position += new Vector3(0.3f, 0f, 0.2f) * (k % 2 == 0 ? 1f : -1f);
                    if (first) {
                        movedA.Add(Frame(a, lightsA, fence));
                        movedB.Add(Frame(b, lightsB, fence));
                    } else {
                        movedB.Add(Frame(b, lightsB, fence));
                        movedA.Add(Frame(a, lightsA, fence));
                    }
                    lamps[1].transform.position -= new Vector3(0.3f, 0f, 0.2f) * (k % 2 == 0 ? 1f : -1f);
                }
            }

            Debug.Log($"Traced GI cells, house of {RoomsX} x {RoomsZ} rooms: {plain.SceneTriangles:N0} triangles, {plain.TexelCount:N0} texels, " +
                $"{cells.CellNames.Length} cells (the scene's hierarchy {cells.SceneNodes:N0} nodes; the cells' {cellNodes.Min():N0} to {cellNodes.Max():N0}), " +
                $"{lampCells} of {lamps.Length} lamps in a cell. {string.Join("; ", report)}. Converging, {frames} frames each: without cells " +
                $"{Median(timesA):F2} ms median, {totalA:F0} ms in all; with {Median(timesB):F2} ms median, {totalB:F0} ms in all " +
                $"({100.0 * (1.0 - totalB / totalA):F0} % less). The frame a lamp moves: without {Median(movedA):F2} ms median, with " +
                $"{Median(movedB):F2} ms ({SystemInfo.graphicsDeviceName}, {SystemInfo.graphicsDeviceType}).");
        }
    }
}
