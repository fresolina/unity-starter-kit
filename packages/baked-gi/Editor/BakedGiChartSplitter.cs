using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using static Acurati.BakedGi.Editor.BakedGiBuilder;

namespace Acurati.BakedGi.Editor {
    // Split before rasterisation so tracing, UVs and both kinds of padding see the same triangles.
    static class BakedGiChartSplitter {
        // Barycentric coordinates in the original triangle, also used to interpolate fitted vertex data.
        internal struct Vertex {
            public int A, B, C;
            public Vector3 Weights;
            public Vector3 Sample(Vector3[] v) => v[A] * Weights.x + v[B] * Weights.y + v[C] * Weights.z;
        }

        internal sealed class Cut {
            public List<Vertex> Vertices = new();
            public List<int> Submeshes = new();
        }

        // Main thread, once after clipping. Store local-space attributes so a player needs no readable source mesh.
        internal static BakedGiRenderMesh RenderMesh(Receiver receiver, int index, BakedGiData data) {
            Mesh source = receiver.Source;
            if (source == null || receiver.Renderer == null || receiver.Renderer.GetComponent<MeshFilter>().sharedMesh != source)
                throw new InvalidOperationException("A receiver mesh changed during chart splitting. Build geometry again.");
            using var meshes = Mesh.AcquireReadOnlyMeshData(source);
            var mesh = meshes[0];
            var cut = receiver.Cut;
            var vertices = cut.Vertices;
            var output = new BakedGiRenderMesh { Receiver = index, SourceCount = mesh.vertexCount, Submeshes = new int[mesh.subMeshCount][] };
            var groups = cut.Submeshes.Select((sub, t) => (sub, t)).ToLookup(x => x.sub, x => x.t);
            for (int s = 0; s < mesh.subMeshCount; s++) {
                if (mesh.GetSubMesh(s).topology != MeshTopology.Triangles)
                    throw new InvalidOperationException($"{source.name} requires triangle submeshes for room splitting.");
                if (groups.Contains(s)) {
                    var indices = new List<int>();
                    foreach (int t in groups[s])
                        for (int k = 0; k < 3; k++) indices.Add(receiver.Triangles[t * 3 + k]);
                    output.Submeshes[s] = indices.ToArray();
                } else {
                    // Transparent submeshes were excluded from tracing. Keep their geometry too.
                    using var original = new NativeArray<int>(mesh.GetSubMesh(s).indexCount, Allocator.Temp);
                    mesh.GetIndices(original, s);
                    var indices = output.Submeshes[s] = new int[original.Length];
                    for (int i = 0; i < original.Length; i++) {
                        indices[i] = vertices.Count;
                        vertices.Add(new Vertex { A = original[i], Weights = Vector3.right });
                    }
                }
            }
            Array.Resize(ref data.ReceiverUv[index], vertices.Count);
            var attributes = source.GetVertexAttributes().Where(a => a.attribute != VertexAttribute.TexCoord1)
                .OrderBy(a => a.attribute).Select(a => new VertexAttributeDescriptor(a.attribute, VertexAttributeFormat.Float32, a.dimension)).ToArray();
            output.Attributes = attributes;
            int stride = attributes.Sum(a => a.dimension);
            output.Vertices = new float[stride * vertices.Count];
            int offset = 0;
            using var storage = new NativeArray<Vector4>(mesh.vertexCount, Allocator.Temp);
            var values = storage;
            foreach (var attribute in attributes) {
                switch (attribute.attribute) {
                    case VertexAttribute.Position:
                    case VertexAttribute.Normal:
                        using (var vectors = new NativeArray<Vector3>(mesh.vertexCount, Allocator.Temp)) {
                            if (attribute.attribute == VertexAttribute.Position) mesh.GetVertices(vectors);
                            else mesh.GetNormals(vectors);
                            for (int i = 0; i < vectors.Length; i++) values[i] = vectors[i];
                        }
                        break;
                    case VertexAttribute.Tangent: mesh.GetTangents(values); break;
                    case VertexAttribute.Color: mesh.GetColors(values.Reinterpret<Color>()); break;
                    default:
                        int channel = (int)attribute.attribute - (int)VertexAttribute.TexCoord0;
                        if (channel < 0 || channel > 7) throw new InvalidOperationException($"Unsupported static attribute {attribute.attribute} on {source.name}.");
                        mesh.GetUVs(channel, values);
                        break;
                }
                for (int i = 0; i < vertices.Count; i++) {
                    Vertex v = vertices[i];
                    Vector4 value = values[v.A] * v.Weights.x + values[v.B] * v.Weights.y + values[v.C] * v.Weights.z;
                    for (int k = 0; k < attribute.dimension; k++) output.Vertices[i * stride + offset + k] = value[k];
                }
                offset += attribute.dimension;
            }
            return output;
        }

        internal static void Split(Work work, List<Chart> charts, System.Threading.CancellationToken token) {
            var original = charts.ToArray();
            charts.Clear();
            for (int r = 0; r < work.Receivers.Count; r++) {
                token.ThrowIfCancellationRequested();
                SplitReceiver(work.Receivers[r], r, original, charts, work.Layout);
            }
            if (work.Receivers.All(r => r.Cut == null)) return;

            // Replace each cut receiver in both tracing hierarchies. Retain the occluders verbatim.
            int kept = 0;
            for (int i = 0; i < work.Owners.Count; i++) {
                int r = work.Owners[i].receiver;
                if (r >= 0 && work.Receivers[r].Cut != null) continue;
                work.Owners[kept] = work.Owners[i];
                for (int k = 0; k < 3; k++) work.Indices[kept * 3 + k] = work.Indices[i * 3 + k];
                kept++;
            }
            work.Owners.RemoveRange(kept, work.Owners.Count - kept);
            work.Indices.RemoveRange(3 * kept, work.Indices.Count - 3 * kept);
            for (int r = 0; r < work.Receivers.Count; r++) {
                var receiver = work.Receivers[r];
                if (receiver.Cut == null) continue;
                int start = work.Vertices.Count;
                work.Vertices.AddRange(receiver.Positions);
                var indices = receiver.Triangles;
                foreach (int i in indices) work.Indices.Add(start + i);
                for (int i = 0; i < indices.Count; i += 3)
                    work.Owners.Add((r, indices[i], indices[i + 1], indices[i + 2]));
            }
        }

        static void SplitReceiver(Receiver receiver, int index, Chart[] original, List<Chart> charts, BakedGiLayout layout) {
            var triangles = receiver.Triangles;
            var positions = receiver.Positions;
            var cut = new Cut();
            var output = new List<int>();
            var materials = new List<int>();
            var vertexChart = new List<int>();
            var copies = new Dictionary<(int chart, int vertex), int>();
            var groups = new Dictionary<(int source, int room), int>();
            bool split = false;
            for (int t = 0; t < triangles.Count; t += 3) {
                int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                int source = receiver.VertexChart[a];
                var pieces = Partition(positions[a], positions[b], positions[c],
                    receiver.Normals[a] + receiver.Normals[b] + receiver.Normals[c], layout);
                foreach (var (room, polygon) in pieces) {
                    if (!groups.TryGetValue((source, room), out int chart)) {
                        chart = charts.Count;
                        groups.Add((source, room), chart);
                        charts.Add(new Chart { Receiver = index, Room = room });
                        if (original[source].Room >= 0) split = true;
                        original[source].Room = room;
                    }
                    int first = Add(polygon[0]), last = Add(polygon[1]);
                    for (int i = 2; i < polygon.Count; i++) {
                        int next = Add(polygon[i]);
                        charts[chart].Triangles.Add(output.Count / 3);
                        output.Add(first);
                        output.Add(last);
                        output.Add(next);
                        materials.Add(receiver.TriangleMaterial[t / 3]);
                        cut.Submeshes.Add(receiver.TriangleSubmesh[t / 3]);
                        last = next;
                    }

                    int Add(Vector3 weights) {
                        int v = weights.x == 1 ? a : weights.y == 1 ? b : weights.z == 1 ? c : -1;
                        if (v >= 0 && copies.TryGetValue((chart, v), out int existing)) return existing;
                        int id = cut.Vertices.Count;
                        if (v >= 0) copies.Add((chart, v), id);
                        cut.Vertices.Add(new Vertex { A = a, B = b, C = c, Weights = weights });
                        vertexChart.Add(chart);
                        return id;
                    }
                }
            }
            if (!split) {
                for (int v = 0; v < receiver.VertexChart.Length; v++) {
                    int source = receiver.VertexChart[v];
                    if (source >= 0) receiver.VertexChart[v] = groups[(source, original[source].Room)];
                }
                return;
            }
            receiver.Cut = cut;
            receiver.Triangles = output;
            receiver.TriangleMaterial = materials;
            receiver.VertexChart = vertexChart.ToArray();
            receiver.Positions = cut.Vertices.Select(v => v.Sample(positions)).ToArray();
            receiver.Normals = cut.Vertices.Select(v => v.Sample(receiver.Normals).normalized).ToArray();
            var uv = receiver.Uv1;
            receiver.Uv1 = cut.Vertices.Select(v => uv[v.A] * v.Weights.x + uv[v.B] * v.Weights.y + uv[v.C] * v.Weights.z).ToArray();
        }

        // Clip convex polygons at the faces of intersecting boxes and at the middle of openings.
        // On a coincident boundary choose the exposed side. Crossing edges stay exactly on the cut.
        static List<(int, List<Vector3>)> Partition(Vector3 a, Vector3 b, Vector3 c, Vector3 normal, BakedGiLayout layout) {
            const float epsilon = 0.00001f;
            var bounds = new Bounds(a, Vector3.zero);
            bounds.Encapsulate(b);
            bounds.Encapsulate(c);
            var bias = Vector3.zero;
            for (int axis = 0; axis < 3; axis++)
                if (bounds.size[axis] < epsilon) bias[axis] = normal.normalized[axis] * 0.001f;
            bounds.center += bias;
            var triangle = new List<Vector3> { Vector3.right, Vector3.up, Vector3.forward };
            var polygons = new List<List<Vector3>> { triangle };
            foreach (var portal in layout.Portals) {
                if (!bounds.Intersects(portal.Bounds)) continue;
                Faces(portal.Bounds);
                int axis = Mathf.Abs(portal.Outward.x) > 0.5f ? 0 : 2;
                Plane(axis, portal.Bounds.center[axis], portal.Bounds);
            }
            foreach (var box in layout.Boxes) if (bounds.Intersects(box.Bounds)) Faces(box.Bounds);
            var result = new List<(int room, List<Vector3> polygon)>();
            foreach (var polygon in polygons) {
                // Far from the origin float precision can leave a clipped side with no area.
                if (polygon.Count < 3) continue;
                Vector3 centre = Vector3.zero;
                foreach (Vector3 v in polygon) centre += Point(v);
                result.Add((layout.RoomAt(centre / polygon.Count), polygon));
            }
            // Avoid tessellating a surface where a box face extended past the actual opening.
            if (result.Count > 1 && result.All(p => p.room == result[0].room))
                return new() { (result[0].room, triangle) };
            return result;

            Vector3 Point(Vector3 v) => a * v.x + b * v.y + c * v.z + bias;

            void Faces(Bounds box) {
                for (int axis = 0; axis < 3; axis++) {
                    Plane(axis, box.min[axis], box);
                    Plane(axis, box.max[axis], box);
                }
            }

            void Plane(int axis, float plane, Bounds box) {
                if (bounds.min[axis] >= plane - epsilon || bounds.max[axis] <= plane + epsilon) return;
                for (int i = polygons.Count - 1; i >= 0; i--) {
                    var polygon = polygons[i];
                    var extent = new Bounds(Point(polygon[0]), Vector3.zero);
                    foreach (var v in polygon) extent.Encapsulate(Point(v));
                    if (!extent.Intersects(box) || extent.min[axis] >= plane - epsilon || extent.max[axis] <= plane + epsilon) continue;
                    var low = new List<Vector3>();
                    var high = new List<Vector3>();
                    Vector3 prev = polygon[polygon.Count - 1];
                    float d = Point(prev)[axis] - plane;
                    foreach (Vector3 v in polygon) {
                        float e = Point(v)[axis] - plane;
                        if (d < -epsilon && e > epsilon || d > epsilon && e < -epsilon) {
                            Vector3 cut = Vector3.LerpUnclamped(prev, v, d / (d - e));
                            low.Add(cut);
                            high.Add(cut);
                        }
                        if (e <= epsilon) low.Add(v);
                        if (e >= -epsilon) high.Add(v);
                        prev = v;
                        d = e;
                    }
                    polygons[i] = low;
                    polygons.Add(high);
                }
            }
        }
    }
}
