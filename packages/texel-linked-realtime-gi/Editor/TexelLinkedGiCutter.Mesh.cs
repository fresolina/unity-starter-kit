using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi.Editor {
    // The geometry of Cut At Rooms. Faces are cut, not solids: together the pieces are the same surface, with no crack between them.
    public static partial class TexelLinkedGiCutter {
        /// <summary>How far before a face a room is looked for, in metres: a ceiling may hang a little above its room's box.</summary>
        const float Reach = 0.05f;
        /// <summary>Places closer than this are one, in metres.</summary>
        const float Weld = 1e-4f;
        /// <summary>Texels left free between a piece's UV charts: a gutter for each.</summary>
        const float ChartGap = 2.5f;

        // A convex part of space that belongs to a room: inside, every plane's distance is positive.
        struct Region {
            public Plane[] Planes;
            public int Room;
        }

        // A corner of a polygon: its place, its weights in the triangle it was cut from, and its number among the surface's points.
        struct Corner {
            public Vector3 Position;
            public Vector3 Weights;
            public int Point;
        }

        sealed class Polygon {
            public int Submesh;
            public int A, B, C;
            public List<Corner> Corners;
            public int Room;
        }

        // The rooms' parts of space: first each opening's two halves, to its plane, as they decide inside it
        // (TexelLinkedGiLayout.RoomAt), then the rooms' boxes.
        static List<Region> Regions(TexelLinkedGiLayout layout, Vector3 origin) {
            var regions = new List<Region>();
            foreach (TexelLinkedGiLayout.Portal portal in layout.Portals) {
                foreach (bool behind in new[] { false, true }) {
                    var half = new Plane(behind ? portal.Outward : -portal.Outward, portal.Centre - origin);
                    regions.Add(new Region {
                        Planes = Sides(portal.Bounds, origin).Append(half).ToArray(), Room = behind ? portal.Back : portal.Front,
                    });
                }
            }
            regions.AddRange(layout.Boxes.Select(b => new Region { Planes = Sides(b.Bounds, origin).ToArray(), Room = b.Room }));
            return regions;
        }

        static IEnumerable<Plane> Sides(Bounds box, Vector3 origin) {
            for (int axis = 0; axis < 3; axis++) {
                Vector3 inwards = Vector3.zero;
                inwards[axis] = 1f;
                yield return new Plane(inwards, box.min - origin);
                yield return new Plane(-inwards, box.max - origin);
            }
        }

        // The mesh's triangles, each cut into what looks into each room and what is left, with a corner of every polygon wherever
        // another one's touches its edge: one in the middle of a neighbour's edge would leave a crack that shimmers.
        static List<Polygon> Split(Mesh mesh, Matrix4x4 toVolume, List<Region> regions, int exterior) {
            Vector3[] vertices = mesh.vertices.Select(toVolume.MultiplyPoint3x4).ToArray();
            float facing = toVolume.determinant < 0f ? -1f : 1f;
            var points = new Points();
            foreach (Vector3 vertex in vertices) {
                points.At(vertex);
            }
            int given = points.Count;
            var done = new List<Polygon>();
            for (int s = 0; s < mesh.subMeshCount; s++) {
                if (mesh.GetTopology(s) != MeshTopology.Triangles) {
                    continue;
                }
                int[] triangles = mesh.GetTriangles(s);
                for (int t = 0; t < triangles.Length; t += 3) {
                    int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                    Vector3 cross = Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]);
                    float length = cross.magnitude;
                    if (length < Weld * Weld) {
                        continue; // no area
                    }
                    // Not Vector3.normalized: it gives zero for a small triangle's.
                    Vector3 normal = cross * (facing / length);
                    var left = new List<List<Corner>> {
                        new List<Corner> {
                            new Corner { Position = vertices[a], Weights = new Vector3(1f, 0f, 0f) },
                            new Corner { Position = vertices[b], Weights = new Vector3(0f, 1f, 0f) },
                            new Corner { Position = vertices[c], Weights = new Vector3(0f, 0f, 1f) },
                        },
                    };
                    foreach (Region region in regions) {
                        var next = new List<List<Corner>>();
                        foreach (List<Corner> polygon in left) {
                            List<Corner> inside = Inside(polygon, region, normal, out List<List<Corner>> outside);
                            if (inside != null) {
                                done.Add(new Polygon { Submesh = s, A = a, B = b, C = c, Corners = inside, Room = region.Room });
                            }
                            next.AddRange(outside);
                        }
                        left = next;
                    }
                    done.AddRange(left.Select(polygon => new Polygon { Submesh = s, A = a, B = b, C = c, Corners = polygon, Room = exterior }));
                }
            }

            foreach (Polygon polygon in done) {
                var corners = new List<Corner>();
                foreach (Corner at in polygon.Corners) {
                    Corner corner = at;
                    corner.Point = points.At(corner.Position);
                    corner.Position = points[corner.Point];
                    if (corners.All(c => c.Point != corner.Point)) {
                        corners.Add(corner);
                    }
                }
                polygon.Corners = corners;
            }
            done.RemoveAll(p => p.Corners.Count < 3);
            foreach (Polygon polygon in done) {
                AddTouching(polygon, points, given);
            }
            return done;
        }

        // The part of a polygon that looks into a region, which is looked for a little before the face, and the parts that do not; the
        // whole of it, uncut, when none of it does.
        static List<Corner> Inside(List<Corner> polygon, Region region, Vector3 normal, out List<List<Corner>> outside) {
            outside = new List<List<Corner>>();
            List<Corner> inside = polygon;
            foreach (Plane plane in region.Planes) {
                Divide(inside, plane.normal, plane.distance + Vector3.Dot(plane.normal, normal) * Reach, out inside, out List<Corner> off);
                if (inside == null) {
                    outside = new List<List<Corner>> { polygon };
                    return null;
                }
                if (off != null) {
                    outside.Add(off);
                }
            }
            return inside;
        }

        // Divides a convex polygon at a plane; null for a side with nothing of it. What lies on the plane makes no sliver.
        static void Divide(List<Corner> polygon, Vector3 normal, float distance, out List<Corner> inside, out List<Corner> outside) {
            float[] from = polygon.Select(c => Vector3.Dot(normal, c.Position) + distance).Select(d => Mathf.Abs(d) < Weld ? 0f : d).ToArray();
            if (from.All(d => d <= 0f)) {
                inside = null;
                outside = polygon;
                return;
            }
            if (from.All(d => d >= 0f)) {
                inside = polygon;
                outside = null;
                return;
            }
            inside = new List<Corner>();
            outside = new List<Corner>();
            for (int i = 0; i < polygon.Count; i++) {
                int j = (i + 1) % polygon.Count;
                if (from[i] >= 0f) {
                    inside.Add(polygon[i]);
                }
                if (from[i] <= 0f) {
                    outside.Add(polygon[i]);
                }
                if (from[i] * from[j] < 0f) {
                    Corner between = Between(polygon[i], polygon[j], from[i] / (from[i] - from[j]));
                    inside.Add(between);
                    outside.Add(between);
                }
            }
        }

        static Corner Between(Corner a, Corner b, float share) => new Corner {
            Position = Vector3.Lerp(a.Position, b.Position, share), Weights = Vector3.Lerp(a.Weights, b.Weights, share),
        };

        // Adds the points the cuts made that lie on a polygon's edges; first is the first of them. The mesh's own were on no edge before.
        static void AddTouching(Polygon polygon, Points points, int first) {
            var corners = new List<Corner>();
            for (int i = 0; i < polygon.Corners.Count; i++) {
                Corner a = polygon.Corners[i], b = polygon.Corners[(i + 1) % polygon.Corners.Count];
                corners.Add(a);
                Vector3 edge = b.Position - a.Position;
                float length = edge.magnitude;
                var on = new List<(float share, int point)>();
                for (int p = first; p < points.Count; p++) {
                    if (p == a.Point || p == b.Point) {
                        continue;
                    }
                    Vector3 to = points[p] - a.Position;
                    float along = Vector3.Dot(to, edge) / length;
                    if (along > 0f && along < length && (to - edge * (along / length)).sqrMagnitude < Weld * Weld) {
                        on.Add((along / length, p));
                    }
                }
                foreach ((float share, int point) in on.OrderBy(o => o.share)) {
                    Corner between = Between(a, b, share);
                    between.Point = point;
                    between.Position = points[point];
                    corners.Add(between);
                }
            }
            polygon.Corners = corners;
        }

        // The places of a surface's corners, each once.
        sealed class Points {
            const float Cell = 4f * Weld;
            readonly List<Vector3> _all = new List<Vector3>();
            readonly Dictionary<Vector3Int, List<int>> _cells = new Dictionary<Vector3Int, List<int>>();

            public int Count => _all.Count;
            public Vector3 this[int point] => _all[point];

            /// <summary>The number of the point at a position: the one there already, or a new one.</summary>
            public int At(Vector3 position) {
                Vector3Int cell = Vector3Int.FloorToInt(position / Cell);
                for (int i = 0; i < 27; i++) {
                    if (_cells.TryGetValue(cell + new Vector3Int(i % 3 - 1, i / 3 % 3 - 1, i / 9 - 1), out List<int> there)) {
                        foreach (int point in there) {
                            if ((_all[point] - position).sqrMagnitude < Weld * Weld) {
                                return point;
                            }
                        }
                    }
                }
                if (!_cells.TryGetValue(cell, out List<int> own)) {
                    _cells.Add(cell, own = new List<int>());
                }
                own.Add(_all.Count);
                _all.Add(position);
                return _all.Count - 1;
            }
        }

        // A piece's mesh in the original's space: what its vertices held is carried over to the new corners, and UV1 is laid out anew.
        // submeshes: which of the original's each of the piece's is.
        static Mesh Build(Mesh source, List<Polygon> polygons, Matrix4x4 toLocal, float texelSize, out int[] submeshes) {
            var from = new Streams(source);
            var to = new Streams();
            var positions = new List<Vector3>();
            var vertices = new Dictionary<(int, Vector3Int, Vector2Int, bool), int>();
            submeshes = polygons.Select(p => p.Submesh).Distinct().OrderBy(s => s).ToArray();
            List<int>[] triangles = submeshes.Select(_ => new List<int>()).ToArray();
            foreach (Polygon polygon in polygons) {
                var own = new int[polygon.Corners.Count];
                for (int i = 0; i < own.Length; i++) {
                    Corner corner = polygon.Corners[i];
                    Vertex vertex = from.Blend(polygon.A, polygon.B, polygon.C, corner.Weights);
                    // Polygons share a vertex where the original's triangles did: the same place, normal and UV.
                    var key = (corner.Point, Vector3Int.RoundToInt(vertex.Normal * 1000f), Vector2Int.RoundToInt((Vector2)vertex.Uv0 * 10000f),
                        vertex.Tangent.w < 0f);
                    if (!vertices.TryGetValue(key, out own[i])) {
                        vertices.Add(key, own[i] = positions.Count);
                        positions.Add(corner.Position);
                        to.Add(vertex);
                    }
                }
                Triangulate(polygon.Corners, own, triangles[Array.IndexOf(submeshes, polygon.Submesh)]);
            }

            // Laid out at its true size, so that a stretched object's charts are not. Laying out splits vertices.
            var mesh = new Mesh { indexFormat = positions.Count > 65535 / 3 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(positions);
            to.Write(mesh, from);
            mesh.subMeshCount = submeshes.Length;
            for (int s = 0; s < submeshes.Length; s++) {
                mesh.SetTriangles(triangles[s], s);
            }
            LayOut(mesh, texelSize);
            mesh.SetVertices(mesh.vertices.Select(toLocal.MultiplyPoint3x4).ToArray());
            if (source.normals.Length == 0) {
                mesh.RecalculateNormals();
            }
            mesh.RecalculateBounds();
            return mesh;
        }

        static float Area(IEnumerable<Polygon> polygons) => polygons.Sum(p => Enumerable.Range(1, p.Corners.Count - 2)
            .Sum(i => Vector3.Cross(p.Corners[i].Position - p.Corners[0].Position, p.Corners[i + 1].Position - p.Corners[0].Position).magnitude / 2f));

        // UV1 with room between its charts for each one's gutter in the light texture. The margin is a share of the UV space, whose
        // size in texels depends on how well the charts fill it, so it is found in a few rounds.
        static void LayOut(Mesh mesh, float texelSize) {
            UnwrapParam.SetDefaults(out UnwrapParam settings);
            for (int round = 0; round < 4; round++) {
                if (!Unwrapping.GenerateSecondaryUVSet(mesh, settings)) {
                    throw new InvalidOperationException("Unity could not lay out the lightmap UVs of a piece.");
                }
                Vector3[] vertices = mesh.vertices;
                Vector2[] uvs = mesh.uv2;
                int[] triangles = mesh.triangles;
                float area = 0f, uvArea = 0f;
                for (int t = 0; t < triangles.Length; t += 3) {
                    int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                    area += Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]).magnitude;
                    Vector2 e = uvs[b] - uvs[a], f = uvs[c] - uvs[a];
                    uvArea += Mathf.Abs(e.x * f.y - e.y * f.x);
                }
                float texels = Mathf.Max(Mathf.Sqrt(area / Mathf.Max(uvArea, 1e-9f)) / texelSize, 1f);
                float margin = Mathf.Min(ChartGap / texels, 0.1f);
                if (margin <= settings.packMargin) {
                    return;
                }
                settings.packMargin = margin * 1.1f;
            }
        }

        // A convex polygon's triangles, some of whose corners may lie on a straight edge: ears cut off one by one, the best shaped
        // first, and none that leaves only a line.
        static void Triangulate(List<Corner> corners, int[] vertices, List<int> triangles) {
            // A triangle's height over its longest side, in metres, and its longest side.
            (float height, float side) Measure(int a, int b, int c) {
                Vector3 ab = corners[b].Position - corners[a].Position, ac = corners[c].Position - corners[a].Position;
                float side = Mathf.Sqrt(Mathf.Max(ab.sqrMagnitude, Mathf.Max(ac.sqrMagnitude, (ac - ab).sqrMagnitude)));
                return (Vector3.Cross(ab, ac).magnitude / side, side);
            }
            List<int> left = Enumerable.Range(0, corners.Count).ToList();
            while (left.Count > 2) {
                int best = -1;
                float bestShape = 0f;
                for (int i = 0; i < left.Count; i++) {
                    int a = left[(i + left.Count - 1) % left.Count], b = left[i], c = left[(i + 1) % left.Count];
                    (float height, float side) = Measure(a, b, c);
                    if (height < Weld || height / side <= bestShape) {
                        continue;
                    }
                    List<int> rest = left.Where(v => v != b).ToList();
                    if (rest.Count == 2 || Enumerable.Range(1, rest.Count - 2).Any(k => Measure(rest[0], rest[k], rest[k + 1]).height >= Weld)) {
                        best = i;
                        bestShape = height / side;
                    }
                }
                if (best < 0) {
                    return; // too thin to be told from a line
                }
                triangles.Add(vertices[left[(best + left.Count - 1) % left.Count]]);
                triangles.Add(vertices[left[best]]);
                triangles.Add(vertices[left[(best + 1) % left.Count]]);
                left.RemoveAt(best);
            }
        }

        struct Vertex {
            public Vector3 Normal;
            public Vector4 Tangent;
            public Color Colour;
            public Vector4 Uv0, Uv2, Uv3;
        }

        // What a mesh's vertices hold besides their place and UV1.
        sealed class Streams {
            static readonly int[] s_channels = { 0, 2, 3 };
            readonly List<Vector3> _normals = new List<Vector3>();
            readonly List<Vector4> _tangents = new List<Vector4>();
            readonly List<Color> _colours = new List<Color>();
            readonly List<Vector4>[] _uvs = { new List<Vector4>(), new List<Vector4>(), new List<Vector4>() };

            public Streams() {
            }

            public Streams(Mesh mesh) {
                mesh.GetNormals(_normals);
                mesh.GetTangents(_tangents);
                mesh.GetColors(_colours);
                for (int u = 0; u < s_channels.Length; u++) {
                    mesh.GetUVs(s_channels[u], _uvs[u]);
                }
            }

            public Vertex Blend(int a, int b, int c, Vector3 weights) {
                Vector4 Of(List<Vector4> all) => all.Count == 0 ? Vector4.zero : all[a] * weights.x + all[b] * weights.y + all[c] * weights.z;
                Vector4 tangent = Of(_tangents);
                Vector3 along = ((Vector3)tangent).normalized;
                return new Vertex {
                    Normal = _normals.Count == 0 ? Vector3.zero
                        : (_normals[a] * weights.x + _normals[b] * weights.y + _normals[c] * weights.z).normalized,
                    Tangent = new Vector4(along.x, along.y, along.z, tangent.w < 0f ? -1f : 1f),
                    Colour = _colours.Count == 0 ? Color.white : _colours[a] * weights.x + _colours[b] * weights.y + _colours[c] * weights.z,
                    Uv0 = Of(_uvs[0]), Uv2 = Of(_uvs[1]), Uv3 = Of(_uvs[2]),
                };
            }

            public void Add(Vertex vertex) {
                _normals.Add(vertex.Normal);
                _tangents.Add(vertex.Tangent);
                _colours.Add(vertex.Colour);
                _uvs[0].Add(vertex.Uv0);
                _uvs[1].Add(vertex.Uv2);
                _uvs[2].Add(vertex.Uv3);
            }

            // Writes the streams the source had, a UV of two numbers as two.
            public void Write(Mesh mesh, Streams source) {
                if (source._normals.Count > 0) {
                    mesh.SetNormals(_normals);
                }
                if (source._tangents.Count > 0) {
                    mesh.SetTangents(_tangents);
                }
                if (source._colours.Count > 0) {
                    mesh.SetColors(_colours);
                }
                for (int u = 0; u < s_channels.Length; u++) {
                    if (source._uvs[u].Count == 0) {
                        continue;
                    }
                    if (source._uvs[u].Any(uv => uv.z != 0f || uv.w != 0f)) {
                        mesh.SetUVs(s_channels[u], _uvs[u]);
                    } else {
                        mesh.SetUVs(s_channels[u], _uvs[u].Select(uv => (Vector2)uv).ToList());
                    }
                }
            }
        }
    }
}
