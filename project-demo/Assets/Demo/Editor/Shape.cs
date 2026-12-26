using System.Collections.Generic;
using System.Linq;
using Acurati.ProceduralMaterials;
using UnityEditor;
using UnityEngine;

namespace Acurati.Demo.Editor {
    /// <summary>A mesh being made from flat faces, boxes, logs and uneven sheets, for the builders of Playground's houses.</summary>
    sealed class Shape {
        public readonly List<Vector3> V = new List<Vector3>(), N = new List<Vector3>();
        public readonly List<Vector2> Uv = new List<Vector2>();
        public readonly List<int> I = new List<int>();

        // A flat polygon with vertices of its own, wound to face its normals.
        public void Face(IList<Vector3> p, IList<Vector3> n, IList<Vector2> uv = null) {
            int start = V.Count;
            Vector3 flat = Vector3.zero, mean = Vector3.zero;
            for (int i = 0; i < p.Count; i++) {
                flat += Vector3.Cross(p[i], p[(i + 1) % p.Count]);
                mean += n[i];
                V.Add(p[i]);
                N.Add(n[i]);
                Uv.Add(uv != null ? uv[i] : new Vector2(p[i].x + p[i].z, p[i].y));
            }
            bool turned = Vector3.Dot(flat, mean) < 0f;
            for (int i = 1; i + 1 < p.Count; i++) {
                I.Add(start);
                I.Add(start + (turned ? i + 1 : i));
                I.Add(start + (turned ? i : i + 1));
            }
        }

        public void Flat(params Vector3[] p) {
            Vector3 n = Vector3.Cross(p[1] - p[0], p[2] - p[0]).normalized;
            Face(p, p.Select(_ => n).ToArray());
        }

        public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n) =>
            Face(new[] { a, b, c, d }, new[] { n, n, n, n });

        public void Box(Vector3 centre, Vector3 size, Quaternion turn = default) {
            if (turn == default) turn = Quaternion.identity;
            Vector3 h = size * 0.5f;
            for (int axis = 0; axis < 3; axis++) {
                for (int side = -1; side <= 1; side += 2) {
                    Vector3 n = Vector3.zero, u = Vector3.zero, v = Vector3.zero;
                    n[axis] = side;
                    u[(axis + 1) % 3] = 1;
                    v[(axis + 2) % 3] = 1;
                    Vector3 c = Vector3.Scale(n, h), du = Vector3.Scale(u, h), dv = Vector3.Scale(v, h);
                    Quad(centre + turn * (c - du - dv), centre + turn * (c + du - dv),
                        centre + turn * (c + du + dv), centre + turn * (c - du + dv), turn * n);
                }
            }
        }

        // A round bar from a to b, faceted but shaded smooth; only the arc of it that faces out, when out is given.
        // With ends, it is a log: unwrapped in metres along and round it for a LogGenerator, and its cut ends go into
        // that shape, unwrapped from their middle.
        public void Log(Vector3 a, Vector3 b, float radius, int sides = 10, Vector3 outward = default,
            float arc = 360f, Shape ends = null) {
            Vector3 along = (b - a).normalized;
            Vector3 right = outward != default ? outward.normalized
                : Vector3.Cross(along, Mathf.Abs(along.y) > 0.9f ? Vector3.forward : Vector3.up).normalized;
            Vector3 up = Vector3.Cross(right, along).normalized;
            var angles = new float[sides + 1];
            var ring = new Vector3[sides + 1];
            bool whole = arc >= 359f;
            for (int i = 0; i <= sides; i++) {
                angles[i] = (whole ? (float)i / sides * 360f : -arc / 2 + (float)i / sides * arc) * Mathf.Deg2Rad;
                ring[i] = right * Mathf.Cos(angles[i]) + up * Mathf.Sin(angles[i]);
            }
            // Each log reads its own place of the texture.
            var shift = new Vector2(a.x * 0.71f + a.y * 7.3f + a.z * 0.37f, a.y * 3.9f + a.z * 0.53f + a.x * 0.29f);
            float length = (b - a).magnitude;
            for (int i = 0; i < sides; i++) {
                Vector3 p = ring[i], q = ring[i + 1];
                float from = angles[i] * radius, to = angles[i + 1] * radius;
                Face(new[] { a + p * radius, a + q * radius, b + q * radius, b + p * radius }, new[] { p, q, q, p },
                    ends == null ? null : new[] { shift + new Vector2(0f, from), shift + new Vector2(0f, to),
                        shift + new Vector2(length, to), shift + new Vector2(length, from) });
            }
            int count = whole ? sides : sides + 1;
            Vector2[] disc = ends == null ? null : Enumerable.Range(0, count).Select(i =>
                new Vector2(Mathf.Cos(angles[i]), Mathf.Sin(angles[i])) * LogGenerator.EndRadius
                + Vector2.one * (1.2f * LogGenerator.EndRadius)).ToArray();
            foreach ((Vector3 end, Vector3 facing) in new[] { (a, -along), (b, along) }) {
                (ends ?? this).Face(Enumerable.Range(0, count).Select(i => end + ring[i] * radius).ToArray(),
                    Enumerable.Repeat(facing, count).ToArray(), disc);
            }
        }

        /// <summary>
        /// A rectangle with holes as a grid cut at every hole's edges, so that neighbours share whole edges. Where the end of one
        /// face's edge meets the middle of another's, single pixels of what is behind show through, bright dots in a dark room.
        /// <paramref name="alsoX"/> and <paramref name="alsoY"/> are more cuts, where something else has a corner on its edge.
        /// </summary>
        public static void Cells(float x0, float x1, float y0, float y1, IReadOnlyList<Rect> holes, System.Action<float, float, float, float> cell,
            IEnumerable<float> alsoX = null, IEnumerable<float> alsoY = null) {
            float[] Cuts(float from, float to, IEnumerable<float> edges) =>
                edges.Where(e => e > from + 0.001f && e < to - 0.001f).Append(from).Append(to).OrderBy(e => e)
                    // Closer cuts would leave a cell too narrow to be drawn, and so a slit.
                    .Aggregate(new List<float>(), (kept, e) => { if (kept.Count == 0 || e - kept[kept.Count - 1] > 0.001f) kept.Add(e); return kept; }).ToArray();
            float[] xs = Cuts(x0, x1, holes.SelectMany(h => new[] { h.xMin, h.xMax }).Concat(alsoX ?? Enumerable.Empty<float>()));
            float[] ys = Cuts(y0, y1, holes.SelectMany(h => new[] { h.yMin, h.yMax }).Concat(alsoY ?? Enumerable.Empty<float>()));
            for (int i = 0; i + 1 < xs.Length; i++) {
                for (int j = 0; j + 1 < ys.Length; j++) {
                    var middle = new Vector2((xs[i] + xs[i + 1]) / 2, (ys[j] + ys[j + 1]) / 2);
                    if (!holes.Any(h => h.Contains(middle))) cell(xs[i], xs[i + 1], ys[j], ys[j + 1]);
                }
            }
        }

        /// <summary>A length cut at those of the places that lie within it, for the side of something laid out by <see cref="Cells"/>.</summary>
        public static void Split(float from, float to, IEnumerable<float> cuts, System.Action<float, float> piece) =>
            Cells(from, to, 0f, 1f, System.Array.Empty<Rect>(), (a, b, _, _) => piece(a, b), cuts);

        /// <summary>
        /// An uneven sheet: points on a grid, shared by the faces round them and shaded smooth, with UVs in metres, and with
        /// holes where <paramref name="cells"/> says no. Wound to face <paramref name="towards"/> of each point.
        /// </summary>
        public void Sheet(Vector3[,] p, Vector2[,] uv, System.Func<Vector3, Vector3> towards, bool[,] cells = null) {
            int columns = p.GetLength(0), rows = p.GetLength(1), first = V.Count;
            var index = new int[columns, rows];
            // Only the points that a face uses, as the others would count in the mesh's bounds.
            int At(int i, int j) {
                if (index[i, j] == 0) {
                    V.Add(p[i, j]);
                    N.Add(Vector3.zero);
                    Uv.Add(uv[i, j]);
                    index[i, j] = V.Count;
                }
                return index[i, j] - 1;
            }
            void Triangle(int a, int b, int c) {
                Vector3 n = Vector3.Cross(V[b] - V[a], V[c] - V[a]);
                if (Vector3.Dot(n, towards(V[a])) < 0f) {
                    (b, c) = (c, b);
                    n = -n;
                }
                foreach (int k in new[] { a, b, c }) {
                    I.Add(k);
                    N[k] += n;
                }
            }
            for (int i = 0; i + 1 < columns; i++) {
                for (int j = 0; j + 1 < rows; j++) {
                    if (cells != null && !cells[i, j]) continue;
                    int a = At(i, j), b = At(i + 1, j), c = At(i + 1, j + 1), d = At(i, j + 1);
                    Triangle(a, b, c);
                    Triangle(a, c, d);
                }
            }
            for (int k = first; k < V.Count; k++) N[k] = N[k].sqrMagnitude > 0f ? N[k].normalized : Vector3.up;
        }

        /// <summary>
        /// A round thing turned on a lathe, such as a pot: its profile is radius and height, from the bottom's middle round to
        /// wherever it ends. Smooth but for profile points given twice. UVs in metres, round it and along the profile.
        /// </summary>
        public void Lathe(Vector3 foot, Quaternion turn, IList<Vector2> profile, int sides = 14) {
            float along = 0f, widest = profile.Max(q => q.x);
            for (int k = 0; k + 1 < profile.Count; k++) {
                Vector2 a = profile[k], b = profile[k + 1];
                float step = (b - a).magnitude;
                if (step < 1e-5f) continue;
                // Out of the solid, to the right of the way along the profile.
                Vector2 Slope(int from, int to) {
                    if (from < 0 || to >= profile.Count) return Vector2.zero;
                    Vector2 d = profile[to] - profile[from];
                    return d.sqrMagnitude < 1e-10f ? Vector2.zero : new Vector2(d.y, -d.x).normalized;
                }
                Vector2 own = Slope(k, k + 1), na = (own + Slope(k - 1, k)).normalized, nb = (own + Slope(k + 1, k + 2)).normalized;
                for (int s = 0; s < sides; s++) {
                    float t0 = s * 2f * Mathf.PI / sides, t1 = (s + 1) * 2f * Mathf.PI / sides;
                    Vector3 Round(Vector2 q, float t) => new Vector3(q.x * Mathf.Cos(t), q.y, q.x * Mathf.Sin(t));
                    var p = new List<Vector3> { Round(a, t0), Round(a, t1), Round(b, t1), Round(b, t0) };
                    var n = new List<Vector3> { Round(na, t0), Round(na, t1), Round(nb, t1), Round(nb, t0) };
                    var uv = new List<Vector2> { new Vector2(t0 * widest, along), new Vector2(t1 * widest, along),
                        new Vector2(t1 * widest, along + step), new Vector2(t0 * widest, along + step) };
                    // A triangle at the axis, or its flat side would have no direction to face.
                    if (a.x < 1e-5f) { p.RemoveAt(1); n.RemoveAt(1); uv.RemoveAt(1); }
                    else if (b.x < 1e-5f) { p.RemoveAt(3); n.RemoveAt(3); uv.RemoveAt(3); }
                    Face(p.Select(q => foot + turn * q).ToArray(), n.Select(q => turn * q).ToArray(), uv);
                }
                along += step;
            }
        }

        /// <summary>
        /// A rounded, lumpy stone about its middle, smooth, with UVs in metres.
        /// </summary>
        public void Stone(Vector3 centre, Vector3 size, Quaternion turn, float seed) {
            const int Round = 14, Up = 9;
            var p = new Vector3[Round + 1, Up + 1];
            var uv = new Vector2[Round + 1, Up + 1];
            float girth = (size.x + size.z) * 0.25f * 2f * Mathf.PI;
            for (int i = 0; i <= Round; i++) {
                for (int j = 0; j <= Up; j++) {
                    float t = i % Round * 2f * Mathf.PI / Round, e = (j / (float)Up - 0.5f) * Mathf.PI;
                    var d = new Vector3(Mathf.Cos(e) * Mathf.Cos(t), Mathf.Sin(e), Mathf.Cos(e) * Mathf.Sin(t));
                    float lump = 0.82f + 0.4f * (Mathf.PerlinNoise(seed + d.x * 1.1f + d.y * 0.7f, seed * 1.7f + d.z * 1.1f - d.y * 0.5f));
                    // Flatter than a ball on all six sides.
                    float box = 1f / Mathf.Pow(Mathf.Pow(Mathf.Abs(d.x), 3f) + Mathf.Pow(Mathf.Abs(d.y), 3f) + Mathf.Pow(Mathf.Abs(d.z), 3f), 1f / 3f);
                    p[i, j] = centre + turn * Vector3.Scale(d * (lump * box * 0.46f), size);
                    uv[i, j] = new Vector2(i / (float)Round * girth + seed, j / (float)Up * size.y * 1.6f + seed * 0.7f);
                }
            }
            Sheet(p, uv, at => at - centre);
        }

        /// <summary>The mesh, with tangents and, when it is to have texels of its own in a light bake, a second UV set.</summary>
        public Mesh ToMesh(string name, bool lightmapped) {
            var mesh = new Mesh { name = name };
            if (V.Count > 65535) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(V);
            mesh.SetNormals(N);
            mesh.SetUVs(0, Uv);
            mesh.SetTriangles(I, 0);
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            if (lightmapped) {
                UnwrapParam.SetDefaults(out UnwrapParam unwrap);
                unwrap.hardAngle = 89f;
                unwrap.packMargin = 4f / 1024f;
                Unwrapping.GenerateSecondaryUVSet(mesh, unwrap);
            }
            return mesh;
        }
    }
}
