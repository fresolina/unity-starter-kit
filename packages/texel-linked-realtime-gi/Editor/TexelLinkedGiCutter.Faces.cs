using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    // Joins what the cuts left again. Every room and opening cuts a triangle right across, also where it ends elsewhere, so the polygons
    // are many more than the pieces need: those of one room that lie in one plane are joined to faces, and each face gets new triangles.
    public static partial class TexelLinkedGiCutter {
        // Polygons of one room and submesh joined over their edges, in one plane and with one mapping of UVs and the like.
        sealed class Face {
            public int Room;
            public int Submesh;
            public Vector3 Normal;
            public readonly List<Polygon> Polygons = new List<Polygon>();
            /// <summary>Its outlines, numbers of points, the face on their left: one round it, the others round its holes.</summary>
            public List<List<int>> Outlines = new List<List<int>>();
            /// <summary>Its triangles, numbers of points in threes.</summary>
            public readonly List<int> Triangles = new List<int>();
            /// <summary>For each point on it, a polygon with a corner there, to tell what a vertex there holds.</summary>
            public readonly Dictionary<int, (Polygon polygon, Corner corner)> At = new Dictionary<int, (Polygon, Corner)>();
        }

        static List<Face> Join(List<Polygon> polygons, Points points, Mesh mesh, Matrix4x4 toVolume) {
            int[] parent = Enumerable.Range(0, polygons.Count).ToArray();
            int Root(int i) {
                while (parent[i] != i) {
                    i = parent[i] = parent[parent[i]];
                }
                return i;
            }
            var from = new Streams(mesh);
            Vector3[] vertices = mesh.vertices.Select(toVolume.MultiplyPoint3x4).ToArray();
            // Neighbours share an edge, each the other way round.
            var edges = new Dictionary<(int, int), int>();
            for (int i = 0; i < polygons.Count; i++) {
                foreach ((int a, int b) in Edges(polygons[i])) {
                    edges[(a, b)] = i;
                }
            }
            for (int i = 0; i < polygons.Count; i++) {
                foreach ((int a, int b) in Edges(polygons[i])) {
                    if (edges.TryGetValue((b, a), out int other) && Root(i) != Root(other) && Continues(polygons[i], polygons[other], vertices, from)) {
                        parent[Root(i)] = Root(other);
                    }
                }
            }

            var faces = new List<Face>();
            foreach (IGrouping<int, int> own in Enumerable.Range(0, polygons.Count).GroupBy(Root)) {
                Polygon first = polygons[own.First()];
                var face = new Face { Room = first.Room, Submesh = first.Submesh, Normal = Normal(first, vertices) };
                foreach (int i in own) {
                    face.Polygons.Add(polygons[i]);
                    foreach (Corner corner in polygons[i].Corners) {
                        face.At[corner.Point] = (polygons[i], corner);
                    }
                }
                face.Outlines = Outlines(face, points);
                faces.Add(face);
            }

            // A point in the middle of a straight edge is left out, unless an outline of any other face turns there: both sides of an edge
            // must have the same corners, or a crack shows.
            var turns = new HashSet<int>();
            foreach (List<int> outline in faces.SelectMany(f => f.Outlines)) {
                for (int i = 0; i < outline.Count; i++) {
                    Vector3 before = points[outline[(i + outline.Count - 1) % outline.Count]], after = points[outline[(i + 1) % outline.Count]];
                    Vector3 at = points[outline[i]], line = after - before;
                    if (line.magnitude < Weld || Vector3.Dot(at - before, line) < 0f || Vector3.Dot(after - at, line) < 0f
                        || Vector3.Cross(at - before, line.normalized).magnitude > Weld * 0.5f) {
                        turns.Add(outline[i]);
                    }
                }
            }
            foreach (Face face in faces) {
                face.Outlines = face.Outlines.Select(o => o.Where(turns.Contains).ToList()).Where(o => o.Count > 2).ToList();
                if (!Triangulate(face, points)) {
                    // An outline that crosses itself, as of triangles lying on top of each other: the polygons as they were cut.
                    face.Triangles.Clear();
                    foreach (Polygon polygon in face.Polygons) {
                        for (int i = 2; i < polygon.Corners.Count; i++) {
                            face.Triangles.AddRange(new[] { polygon.Corners[0].Point, polygon.Corners[i - 1].Point, polygon.Corners[i].Point });
                        }
                    }
                }
            }
            return faces;
        }

        static IEnumerable<(int, int)> Edges(Polygon polygon) =>
            Enumerable.Range(0, polygon.Corners.Count).Select(i => (polygon.Corners[i].Point, polygon.Corners[(i + 1) % polygon.Corners.Count].Point));

        static Vector3 Normal(Polygon polygon, Vector3[] vertices) {
            Vector3 cross = Vector3.Cross(vertices[polygon.B] - vertices[polygon.A], vertices[polygon.C] - vertices[polygon.A]);
            return cross / cross.magnitude;
        }

        // Whether a polygon goes on in its neighbour as if they were one: the same room, material and plane, and what the vertices hold
        // carried on in a straight line, so that a corner between them can go without a trace.
        static bool Continues(Polygon a, Polygon b, Vector3[] vertices, Streams streams) {
            if (a.Room != b.Room || a.Submesh != b.Submesh) {
                return false;
            }
            if (a.A == b.A && a.B == b.B && a.C == b.C) {
                return true;
            }
            Vector3 normal = Normal(a, vertices), origin = vertices[a.A];
            if (Vector3.Dot(normal, Normal(b, vertices)) < 0.99999f) {
                return false;
            }
            Vector3 e = vertices[a.B] - origin, f = vertices[a.C] - origin;
            float ee = Vector3.Dot(e, e), ef = Vector3.Dot(e, f), ff = Vector3.Dot(f, f), determinant = ee * ff - ef * ef;
            foreach ((int vertex, Vector3 weights) in new[] { (b.A, new Vector3(1f, 0f, 0f)), (b.B, new Vector3(0f, 1f, 0f)), (b.C, new Vector3(0f, 0f, 1f)) }) {
                Vector3 to = vertices[vertex] - origin;
                if (Mathf.Abs(Vector3.Dot(to, normal)) > Weld) {
                    return false;
                }
                float te = Vector3.Dot(to, e), tf = Vector3.Dot(to, f);
                float u = (ff * te - ef * tf) / determinant, v = (ee * tf - ef * te) / determinant;
                if (!Same(streams.Blend(a.A, a.B, a.C, new Vector3(1f - u - v, u, v)), streams.Blend(b.A, b.B, b.C, weights))) {
                    return false;
                }
            }
            return true;
        }

        static bool Same(Vertex a, Vertex b) {
            const float Near = 0.001f;
            return (a.Normal - b.Normal).sqrMagnitude < Near * Near && (a.Tangent - b.Tangent).sqrMagnitude < 0.01f * 0.01f
                && ((Vector4)(a.Colour - b.Colour)).sqrMagnitude < 0.004f * 0.004f && (a.Uv0 - b.Uv0).sqrMagnitude < Near * Near
                && (a.Uv2 - b.Uv2).sqrMagnitude < Near * Near && (a.Uv3 - b.Uv3).sqrMagnitude < Near * Near;
        }

        // The edges of a face's polygons that no other of them shares, followed round.
        static List<List<int>> Outlines(Face face, Points points) {
            var border = new HashSet<(int from, int to)>(face.Polygons.SelectMany(Edges));
            border.RemoveWhere(e => face.Polygons.Count > 1 && border.Contains((e.to, e.from)) && e.from < e.to && border.Remove((e.to, e.from)));
            var next = border.GroupBy(e => e.from).ToDictionary(g => g.Key, g => g.Select(e => e.to).ToList());
            var outlines = new List<List<int>>();
            while (next.Count > 0) {
                int start = next.Keys.First(), at = start, before = -1;
                var outline = new List<int>();
                do {
                    outline.Add(at);
                    if (!next.TryGetValue(at, out List<int> ways)) {
                        return new List<List<int>>(); // not closed: overlapping triangles
                    }
                    int way = ways[0];
                    if (ways.Count > 1 && before >= 0) {
                        // Where the face touches itself in a point, round the same part of it: the first way clockwise from back.
                        Vector3 back = points[before] - points[at];
                        way = ways.OrderBy(w => Clockwise(back, points[w] - points[at], face.Normal)).First();
                    }
                    ways.Remove(way);
                    if (ways.Count == 0) {
                        next.Remove(at);
                    }
                    (before, at) = (at, way);
                } while (at != start);
                outlines.Add(outline);
            }
            return outlines;
        }

        static float Clockwise(Vector3 from, Vector3 to, Vector3 normal) {
            float angle = -Vector3.SignedAngle(from, to, normal);
            return angle <= 0f ? angle + 360f : angle;
        }

        // --- Triangles

        // Triangles over a face from its outlines alone: its holes joined to the outline round it, ears cut off one by one, then edges
        // turned until no pair of triangles has a better shape the other way. False if the outlines are not those of one face.
        static bool Triangulate(Face face, Points points) {
            Vector3 up = Mathf.Abs(face.Normal.y) < 0.9f ? Vector3.up : Vector3.right;
            // Right-handed seen from the front, where Unity's triangles turn clockwise: so that a face's outline turns to the left.
            Vector3 x = Vector3.Cross(up, face.Normal).normalized, y = Vector3.Cross(face.Normal, x);
            var flat = new Dictionary<int, Vector2>();
            Vector3 origin = points[face.At.Keys.First()];
            foreach (int point in face.Outlines.SelectMany(o => o)) {
                Vector3 to = points[point] - origin;
                flat[point] = new Vector2(Vector3.Dot(to, x), Vector3.Dot(to, y));
            }
            List<List<int>> round = face.Outlines.Where(o => Area(o, flat) > 0f).ToList();
            List<List<int>> holes = face.Outlines.Where(o => Area(o, flat) <= 0f).ToList();
            if (round.Count != 1) {
                return false;
            }
            float area = face.Outlines.Sum(o => Area(o, flat));
            List<int> outline = round[0];
            while (holes.Count > 0) {
                if (!Bridge(ref outline, holes, flat)) {
                    return false;
                }
            }
            return Ears(outline, flat, face.Triangles) && Turn(face, flat)
                && Mathf.Abs(Enumerable.Range(0, face.Triangles.Count / 3).Sum(t => Area(face.Triangles.GetRange(t * 3, 3), flat)) - area)
                    <= area * 0.0001f + Weld * Weld;
        }

        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        static float Area(List<int> outline, Dictionary<int, Vector2> flat) {
            // From a corner of its own, which keeps a small outline exact.
            Vector2 origin = flat[outline[0]];
            float twice = 0f;
            for (int i = 0; i < outline.Count; i++) {
                twice += Cross(flat[outline[i]] - origin, flat[outline[(i + 1) % outline.Count]] - origin);
            }
            return twice / 2f;
        }

        // Joins one hole to the outline by the shortest line that crosses nothing, walked both ways.
        static bool Bridge(ref List<int> outline, List<List<int>> holes, Dictionary<int, Vector2> flat) {
            List<int> round = outline;
            var ways = from h in Enumerable.Range(0, holes.Count)
                from i in Enumerable.Range(0, holes[h].Count)
                from o in Enumerable.Range(0, round.Count)
                orderby (flat[holes[h][i]] - flat[round[o]]).sqrMagnitude
                select (h, i, o);
            foreach ((int h, int i, int o) in ways) {
                int from = round[o], to = holes[h][i];
                if (from != to && (!Opens(round, o, flat[to], flat) || Crosses(from, to, round, flat) || holes.Any(hole => Crosses(from, to, hole, flat)))) {
                    continue;
                }
                var joined = round.Take(o + 1).ToList();
                joined.AddRange(holes[h].Skip(i));
                joined.AddRange(holes[h].Take(i));
                if (from != to) {
                    joined.Add(to);
                    joined.Add(from);
                }
                joined.AddRange(round.Skip(o + 1));
                outline = joined;
                holes.RemoveAt(h);
                return true;
            }
            return false;
        }

        // Whether a line from a corner of an outline to a place starts out inside it.
        static bool Opens(List<int> outline, int corner, Vector2 place, Dictionary<int, Vector2> flat) {
            Vector2 at = flat[outline[corner]], to = place - at;
            Vector2 back = flat[outline[(corner + outline.Count - 1) % outline.Count]] - at, on = flat[outline[(corner + 1) % outline.Count]] - at;
            float Turned(Vector2 v) {
                float angle = Vector2.SignedAngle(on, v);
                return angle < 0f ? angle + 360f : angle;
            }
            float whole = Turned(back);
            return Turned(to) > 0f && Turned(to) < (whole <= 0f ? 360f : whole);
        }

        // Whether the line between two points crosses an outline or passes through another of its corners.
        static bool Crosses(int from, int to, List<int> outline, Dictionary<int, Vector2> flat) {
            Vector2 a = flat[from], line = flat[to] - a;
            float length = line.magnitude;
            for (int i = 0; i < outline.Count; i++) {
                int p = outline[i], q = outline[(i + 1) % outline.Count];
                Vector2 c = flat[p] - a, d = flat[q] - a;
                float along = Vector2.Dot(c, line) / length;
                if (p != from && p != to && along > 0f && along < length && Mathf.Abs(Cross(line, c)) / length < Weld) {
                    return true;
                }
                if (p == from || p == to || q == from || q == to) {
                    continue;
                }
                if (Cross(line, c) * Cross(line, d) < 0f && Cross(d - c, -c) * Cross(d - c, line - c) < 0f) {
                    return true;
                }
            }
            return false;
        }

        // Cuts corners off an outline until nothing is left. Three corners on a line may make a triangle without area, which Turn mends.
        static bool Ears(List<int> outline, Dictionary<int, Vector2> flat, List<int> triangles) {
            List<int> left = outline.ToList();
            while (left.Count > 3) {
                int best = -1;
                float bestShape = float.MinValue;
                for (int i = 0; i < left.Count; i++) {
                    int a = left[(i + left.Count - 1) % left.Count], b = left[i], c = left[(i + 1) % left.Count];
                    float shape = Shape(flat[a], flat[b], flat[c]);
                    if (shape > bestShape && shape >= 0f && !left.Any(p => p != a && p != b && p != c && Holds(flat[a], flat[b], flat[c], flat[p]))) {
                        best = i;
                        bestShape = shape;
                    }
                }
                if (best < 0) {
                    return false;
                }
                triangles.AddRange(new[] { left[(best + left.Count - 1) % left.Count], left[best], left[(best + 1) % left.Count] });
                left.RemoveAt(best);
            }
            triangles.AddRange(left);
            return true;
        }

        // How good a triangle's shape is: its height over its longest side to that side, 0 for one on a line, less than 0 turned over.
        static float Shape(Vector2 a, Vector2 b, Vector2 c) {
            float longest = Mathf.Max((b - a).sqrMagnitude, Mathf.Max((c - b).sqrMagnitude, (a - c).sqrMagnitude));
            if (longest <= 0f) {
                return 0f;
            }
            float twice = Cross(b - a, c - a);
            return Mathf.Abs(twice) < Mathf.Sqrt(longest) * Weld * 0.5f ? 0f : twice / longest;
        }

        static bool Holds(Vector2 a, Vector2 b, Vector2 c, Vector2 p) => Shape(a, b, p) > 0f && Shape(b, c, p) > 0f && Shape(c, a, p) > 0f;

        // Turns the edge between two triangles while that makes the worse of them better. False if one without area is left.
        static bool Turn(Face face, Dictionary<int, Vector2> flat) {
            List<int> t = face.Triangles;
            float Of(int a, int b, int c) => Shape(flat[a], flat[b], flat[c]);
            bool turned = true;
            for (int round = 0; turned && round < t.Count + 16; round++) {
                turned = false;
                var across = new Dictionary<(int, int), int>();
                for (int i = 0; i < t.Count; i++) {
                    across[(t[i], t[i - i % 3 + (i + 1) % 3])] = i;
                }
                var moved = new HashSet<int>();
                for (int i = 0; i < t.Count; i++) {
                    int next = i - i % 3 + (i + 1) % 3, last = i - i % 3 + (i + 2) % 3;
                    if (!across.TryGetValue((t[next], t[i]), out int j) || i / 3 == j / 3 || moved.Contains(i / 3) || moved.Contains(j / 3)) {
                        continue;
                    }
                    // Triangles a b c and b a d, to c a d and d b c.
                    int a = t[i], b = t[next], c = t[last], d = t[j - j % 3 + (j + 2) % 3];
                    if (c == d || Mathf.Min(Of(c, a, d), Of(d, b, c)) <= Mathf.Min(Of(a, b, c), Of(b, a, d)) + 1e-5f) {
                        continue;
                    }
                    (t[i / 3 * 3], t[i / 3 * 3 + 1], t[i / 3 * 3 + 2]) = (c, a, d);
                    (t[j / 3 * 3], t[j / 3 * 3 + 1], t[j / 3 * 3 + 2]) = (d, b, c);
                    moved.Add(i / 3);
                    moved.Add(j / 3);
                    turned = true;
                }
            }
            return Enumerable.Range(0, t.Count / 3).All(i => Of(t[i * 3], t[i * 3 + 1], t[i * 3 + 2]) > 0f);
        }
    }
}
