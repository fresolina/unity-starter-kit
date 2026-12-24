using System.Collections.Generic;
using System.Linq;
using Acurati.ProceduralMaterials;
using Acurati.TexelLinkedGi;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Acurati.Demo.Editor {
    /// <summary>
    /// Makes Playground's log cabin, <c>Assets/Playground/Cabin</c>: its prefab, meshes and materials, from the numbers
    /// here. The room itself is a <see cref="RoomShell"/>; the bed, fireplace and lamp are copies of those in Playground's
    /// House, given new models. **Demo > Build Cabin Prefab** writes over hand edits to the prefab and its materials. After
    /// it, press **Build Geometry** and **Bake** on Playground's Baked GI Volume and save the scene.
    /// </summary>
    sealed class CabinBuilder {
        const string Dir = "Assets/Playground/Cabin";
        const string Types = "Packages/com.acurati.procedural-materials/Runtime/Types/";
        // The room: inside size, wall thickness, floor height above the ground.
        const float W = 4.4f, H = 2.5f, D = 5.0f, T = 0.12f, Floor = 0.16f;
        const float HalfW = W / 2, HalfD = D / 2;
        const float Row = 0.19f;
        const float Pitch = 28f;

        readonly Dictionary<string, Material> _materials = new Dictionary<string, Material>();
        readonly List<(string type, string material)> _surfaced = new List<(string, string)>();
        System.Random _random = new System.Random(7);
        float Rand(float a, float b) => Mathf.Lerp(a, b, (float)_random.NextDouble());

        // ---------------------------------------------------------------- meshes

        class Shape {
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
        }

        // ---------------------------------------------------------------- objects

        readonly Shape _lowMoss = new Shape();
        readonly List<Mesh> _meshes = new List<Mesh>();
        readonly HashSet<Renderer> _indoors = new HashSet<Renderer>();

        static GameObject Group(Transform parent, string name) {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go;
        }

        // A mesh on a Model object of its own. gi: 0 not static, 1 blocks light only, 2 has texels of its own.
        // The building's own parts are gathered by material, so that the scene lists few renderers.
        readonly Dictionary<(string material, int gi, bool indoors), Shape> _merged = new Dictionary<(string, int, bool), Shape>();

        GameObject Part(Transform parent, string name, string material, Shape b, int gi = 2) {
            if (parent.name == "Outside" || parent.name == "Inside" || parent.name == "Openings") {
                var key = (material, gi, parent.name == "Inside");
                if (!_merged.TryGetValue(key, out Shape into)) _merged.Add(key, into = new Shape());
                int start = into.V.Count;
                into.V.AddRange(b.V);
                into.N.AddRange(b.N);
                into.Uv.AddRange(b.Uv);
                into.I.AddRange(b.I.Select(i => i + start));
                return null;
            }
            var mesh = new Mesh { name = name };
            mesh.SetVertices(b.V);
            mesh.SetNormals(b.N);
            mesh.SetUVs(0, b.Uv);
            mesh.SetTriangles(b.I, 0);
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            if (gi == 2) {
                UnwrapParam.SetDefaults(out UnwrapParam unwrap);
                unwrap.hardAngle = 89f;
                unwrap.packMargin = 4f / 1024f;
                Unwrapping.GenerateSecondaryUVSet(mesh, unwrap);
            }
            mesh.name = $"{parent.name} {name}";
            _meshes.Add(mesh);
            var go = Group(parent, name);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = _materials[material];
            if (gi > 0) {
                GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.ContributeGI);
            }
            return go;
        }

        static void Collider(Transform parent, Vector3 centre, Vector3 size, string name = "Collider") {
            var go = Group(parent, name);
            go.transform.localPosition = centre;
            go.AddComponent<BoxCollider>().size = size;
        }

        // ---------------------------------------------------------------- materials

        void AddMaterial(string name, Color colour, string type = null, float smoothness = 0.15f, float metallic = 0f) {
            string path = $"{Dir}/Materials/Cabin {name}.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!material) {
                material = new Material(Shader.Find("Baked GI/Lit"));
                AssetDatabase.CreateAsset(material, path);
            }
            material.SetColor("_BaseColor", colour);
            material.SetFloat("_Smoothness", smoothness);
            material.SetFloat("_Metallic", metallic);
            EditorUtility.SetDirty(material);
            _materials[name] = material;
            if (type != null) _surfaced.Add((type, name));
        }

        void Materials() {
            _materials.Clear();
            _surfaced.Clear();
            Color C(float r, float g, float b) => new Color(r, g, b);
            AddMaterial("Logs", C(0.40f, 0.34f, 0.27f), "Weathered Log");
            AddMaterial("Log Ends", C(0.38f, 0.30f, 0.22f), "Log End");
            AddMaterial("Chinking", C(0.33f, 0.28f, 0.13f), "Moss");
            AddMaterial("Moss", C(0.33f, 0.28f, 0.13f), "Chinking Moss");
            AddMaterial("Floor", C(0.34f, 0.21f, 0.13f), "Dark Varnished Wood");
            AddMaterial("Planks", C(0.30f, 0.23f, 0.17f), "Rough Dark Boards");
            AddMaterial("Ceiling", C(0.30f, 0.23f, 0.16f), "Rough Dark Boards");
            AddMaterial("Stone", C(0.42f, 0.39f, 0.35f), "Field Stone");
            AddMaterial("Timber", C(0.42f, 0.26f, 0.17f), "Dark Varnished Wood");
            AddMaterial("Plaid", C(0.40f, 0.12f, 0.10f), "Plaid Wool");
            AddMaterial("Linen", C(0.76f, 0.72f, 0.62f), "Linen");
            AddMaterial("Rug", C(0.40f, 0.26f, 0.16f), "Woven Rug");
            AddMaterial("Soot", C(0.05f, 0.04f, 0.035f));
            AddMaterial("Iron", C(0.12f, 0.12f, 0.13f), null, 0.45f, 0.8f);
            AddMaterial("Pottery", C(0.55f, 0.33f, 0.20f), null, 0.5f);
            AddMaterial("Paper", C(0.82f, 0.77f, 0.64f));
            AddMaterial("Book Red", C(0.42f, 0.09f, 0.08f), null, 0.3f);
            AddMaterial("Book Green", C(0.10f, 0.25f, 0.15f), null, 0.3f);
            AddMaterial("Book Blue", C(0.10f, 0.15f, 0.32f), null, 0.3f);
            AddMaterial("Book Brown", C(0.33f, 0.20f, 0.10f), null, 0.3f);
            AddMaterial("Book Ochre", C(0.60f, 0.44f, 0.16f), null, 0.3f);

            string glassPath = $"{Dir}/Materials/Cabin Glass.mat";
            var glass = AssetDatabase.LoadAssetAtPath<Material>(glassPath);
            if (!glass) {
                glass = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                AssetDatabase.CreateAsset(glass, glassPath);
            }
            glass.SetColor("_BaseColor", new Color(0.7f, 0.8f, 0.85f, 0.12f));
            glass.SetFloat("_Smoothness", 0.92f);
            glass.SetFloat("_Surface", 1f);
            glass.SetFloat("_Blend", 0f);
            glass.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.One);
            glass.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            glass.SetFloat("_SrcBlendAlpha", 1f);
            glass.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            glass.SetFloat("_ZWrite", 0f);
            glass.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            glass.SetOverrideTag("RenderType", "Transparent");
            glass.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            EditorUtility.SetDirty(glass);
            _materials["Glass"] = glass;
        }

        // ---------------------------------------------------------------- walls

        struct Span {
            public float From, To;
        }

        // The parts of [from, to] that none of the holes covers.
        static IEnumerable<Span> Without(float from, float to, IEnumerable<Span> holes) {
            foreach (Span hole in holes.OrderBy(h => h.From)) {
                if (hole.To <= from || hole.From >= to) {
                    continue;
                }
                if (hole.From > from) {
                    yield return new Span { From = from, To = hole.From };
                }
                from = Mathf.Max(from, hole.To);
            }
            if (to - from > 0.05f) {
                yield return new Span { From = from, To = to };
            }
        }

        // Openings, as the room has them: centre along the wall, width, bottom and top over the floor.
        static readonly (RoomShell.Side side, float at, float width, float sill, float height, bool door)[] Openings = {
            (RoomShell.Side.South, 0.85f, 1.0f, 0f, 2.09f, true),
            (RoomShell.Side.South, -1.0f, 0.8f, 0.95f, 0.76f, false),
            (RoomShell.Side.East, -0.1f, 1.1f, 0.95f, 0.76f, false),
        };

        static IEnumerable<Span> Holes(RoomShell.Side side, float y, float radius, float margin) => Openings
            .Where(o => o.side == side && y + radius * 0.5f > o.sill && y - radius * 0.5f < o.sill + o.height)
            .Select(o => new Span { From = o.at - o.width / 2 - margin, To = o.at + o.width / 2 + margin });

        // The moss packed into the groove between two logs, whose middles are at two heights in the plane of the logs'
        // axes. It is tufted, and ends deep inside both logs, so that nothing shows past it from any side.
        static void Packing(Shape shape, Vector3 axes, Vector3 along, Vector3 outward, Span s, float below, float above) {
            var random = new System.Random(Mathf.RoundToInt((s.From * 71f + below * 997f + axes.x * 13f + axes.z * 29f) * 100f));
            float Jitter(float from, float to) => Mathf.Lerp(from, to, (float)random.NextDouble());
            float[] tilts = { -0.7f, -0.2f, 0.2f, 0.7f };
            // The profile up the groove at one place along it: how far out, and how high.
            Vector2[] Across() => new[] {
                new Vector2(0.03f, below + 0.065f),
                new Vector2(Jitter(0.046f, 0.082f), Mathf.Lerp(below, above, 0.4f) + Jitter(-0.01f, 0.01f)),
                new Vector2(Jitter(0.046f, 0.082f), Mathf.Lerp(below, above, 0.6f) + Jitter(-0.01f, 0.01f)),
                new Vector2(0.03f, above - 0.065f),
            };
            int segments = Mathf.Max(1, Mathf.RoundToInt((s.To - s.From) / 0.06f));
            Vector2[] last = Across();
            float x = s.From;
            for (int k = 1; k <= segments; k++) {
                Vector2[] next = Across();
                float to = Mathf.Lerp(s.From, s.To, (float)k / segments);
                for (int i = 0; i + 1 < tilts.Length; i++) {
                    Vector3 At(Vector2 p, float place) => axes + outward * p.x + Vector3.up * p.y + along * place;
                    Vector3 lower = (outward + Vector3.up * tilts[i]).normalized;
                    Vector3 upper = (outward + Vector3.up * tilts[i + 1]).normalized;
                    // In metres along the groove and up it, for the moss type that reads the mesh's own UVs.
                    shape.Face(new[] { At(last[i], x), At(next[i], to), At(next[i + 1], to), At(last[i + 1], x) },
                        new[] { lower, lower, upper, upper },
                        new[] { new Vector2(x, last[i].y), new Vector2(to, next[i].y), new Vector2(to, next[i + 1].y),
                            new Vector2(x, last[i + 1].y) });
                }
                last = next;
                x = to;
            }
        }

        // The same groove for low detail: a plain ridge of two faces, in one piece from end to end.
        void PlainPacking(Vector3 axes, Vector3 along, Vector3 outward, Span s, float below, float above) {
            (float depth, float y, float tilt)[] profile = {
                (0.03f, below + 0.065f, -0.6f),
                (0.068f, Mathf.Lerp(below, above, 0.5f), 0f),
                (0.03f, above - 0.065f, 0.6f),
            };
            for (int i = 0; i + 1 < profile.Length; i++) {
                var (depth, y, tilt) = profile[i];
                var (nextDepth, nextY, nextTilt) = profile[i + 1];
                Vector3 low = axes + outward * depth + Vector3.up * y, high = axes + outward * nextDepth + Vector3.up * nextY;
                Vector3 lower = (outward + Vector3.up * tilt).normalized, upper = (outward + Vector3.up * nextTilt).normalized;
                _lowMoss.Face(new[] { low + along * s.From, low + along * s.To, high + along * s.To, high + along * s.From },
                    new[] { lower, lower, upper, upper },
                    new[] { new Vector2(s.From, y), new Vector2(s.To, y), new Vector2(s.To, nextY), new Vector2(s.From, nextY) });
            }
        }

        void Walls(Transform outside, Transform inside) {
            var outer = new Shape();
            var outerEnds = new Shape();
            var innerEnds = new Shape();
            var inner = new Shape();
            var moss = new Shape();
            foreach (RoomShell.Side side in System.Enum.GetValues(typeof(RoomShell.Side))) {
                (Vector3 outward, Vector3 along) = RoomShell.Axes(side);
                bool gableEnd = side == RoomShell.Side.North || side == RoomShell.Side.South;
                float distance = gableEnd ? HalfD : HalfW, half = gableEnd ? HalfW : HalfD;
                // Outside: logs that pass each other at the corners, half a log apart on neighbouring walls.
                float first = gableEnd ? 0.09f : 0.09f - Row / 2;
                for (float y = first; y < H + 0.1f; y += Row) {
                    float radius = Rand(0.098f, 0.108f);
                    float reach = half + T + Rand(0.18f, 0.28f);
                    var holes = Holes(side, y, radius, 0.07f).ToList();
                    // The chimney stands against the west wall.
                    if (side == RoomShell.Side.West) {
                        holes.Add(new Span { From = y < 1.7f ? -0.78f : -0.46f, To = y < 1.7f ? 0.78f : 0.46f });
                    }
                    // Moss fills the groove between this log and the next one up: on a gable end, the top one's is the
                    // first log of the gable, which is shorter than the wall.
                    bool top = y + Row >= H + 0.1f;
                    if (gableEnd || !top) {
                        float above = top ? PlateY + 0.12f : Floor + y + Row;
                        float corner = top ? (RidgeY - above) / Slope - 0.07f : half + T + 0.07f;
                        float middle = y + Row / 2;
                        var covered = Holes(side, middle, 0.04f, 0.07f).ToList();
                        if (side == RoomShell.Side.West) {
                            covered.Add(new Span { From = middle < 1.7f ? -0.76f : -0.45f, To = middle < 1.7f ? 0.76f : 0.45f });
                        }
                        foreach (Span s in Without(-corner, corner, covered)) {
                            Packing(moss, outward * (distance + T + 0.015f), along, outward, s, Floor + y, above);
                            PlainPacking(outward * (distance + T + 0.015f), along, outward, s, Floor + y, above);
                        }
                    }
                    foreach (Span s in Without(-reach, reach, holes)) {
                        Vector3 at = outward * (distance + T + 0.015f) + Vector3.up * (Floor + y);
                        // All round, as their ends stick out past the corners; the texture's seam is turned to the wall.
                        outer.Log(at + along * s.From, at + along * s.To, radius, 11, -outward, 360f, outerEnds);
                    }
                }
                // Inside: half logs that meet in the corners.
                for (float y = 0.095f; y < H - 0.02f; y += Row) {
                    float radius = Mathf.Min(Rand(0.094f, 0.1f), H - y);
                    var holes = Holes(side, y, radius, 0.09f).ToList();
                    if (side == RoomShell.Side.West) {
                        holes.Add(new Span { From = -0.6f, To = 0.6f });
                    }
                    foreach (Span s in Without(-half, half, holes)) {
                        Vector3 at = outward * (distance + 0.028f) + Vector3.up * (Floor + y);
                        inner.Log(at + along * s.From, at + along * s.To, radius, 7, -outward, 150f, innerEnds);
                    }
                }
            }
            // Lit by the probe, as the moss: a log's narrow facets in the grooves bake black in a lightmap.
            Part(outside, "Logs", "Logs", outer, 1);
            Part(outside, "Log Ends", "Log Ends", outerEnds, 1);
            Part(outside, "Moss", "Moss", moss, 0);
            Part(inside, "Logs", "Logs", inner);
            Part(inside, "Log Ends", "Log Ends", innerEnds);
        }

        // ---------------------------------------------------------------- roof

        static float Slope => Mathf.Tan(Pitch * Mathf.Deg2Rad);
        static float PlateY => Floor + H + T;
        static float RidgeY => PlateY + (HalfW + T) * Slope;

        void Roof(Transform outside) {
            var gables = new Shape();
            var gableLogs = new Shape();
            var gableEnds = new Shape();
            var gableMoss = new Shape();
            foreach (int end in new[] { -1, 1 }) {
                float z = end * (HalfD + T * 0.5f);
                float x = HalfW + T;
                // From the walls' top: lower, it would share the end walls' inner face and show through.
                var a = new Vector3(-x, PlateY, z);
                var b = new Vector3(x, PlateY, z);
                var d = new Vector3(0f, RidgeY, z);
                Vector3 half = Vector3.forward * T * 0.5f;
                Vector3[] loop = { a, b, d };
                gables.Face(loop.Select(p => p + half).ToArray(), loop.Select(_ => Vector3.forward).ToArray());
                gables.Face(loop.Select(p => p - half).ToArray(), loop.Select(_ => Vector3.back).ToArray());
                for (float y = PlateY + 0.12f; y < RidgeY - 0.15f; y += Row) {
                    float reach = (RidgeY - y) / Slope - 0.05f;
                    if (y + Row < RidgeY - 0.15f) {
                        float width = (RidgeY - y - Row) / Slope - 0.07f;
                        Packing(gableMoss, Vector3.forward * (end * (HalfD + T + 0.015f)), Vector3.right, Vector3.forward * end,
                            new Span { From = -width, To = width }, y, y + Row);
                            PlainPacking(Vector3.forward * (end * (HalfD + T + 0.015f)), Vector3.right, Vector3.forward * end,
                                new Span { From = -width, To = width }, y, y + Row);
                    }
                    var at = new Vector3(0f, y, end * (HalfD + T + 0.015f));
                    gableLogs.Log(at + Vector3.left * reach, at + Vector3.right * reach, Rand(0.096f, 0.105f), 8,
                        Vector3.forward * end, 210f, gableEnds);
                }
            }
            Part(outside, "Gables", "Chinking", gables, 1);
            Part(outside, "Gable Logs", "Logs", gableLogs, 1);
            Part(outside, "Gable Log Ends", "Log Ends", gableEnds, 1);
            Part(outside, "Gable Moss", "Moss", gableMoss, 0);

            // Courses of split boards, each lapping the one below.
            var deck = new Shape();
            var shingles = new Shape();
            var beams = new Shape();
            var beamEnds = new Shape();
            float overhang = 0.42f, gableOverhang = 0.38f;
            float run = HalfW + T + overhang;
            float length = run / Mathf.Cos(Pitch * Mathf.Deg2Rad);
            float zEnd = HalfD + T + gableOverhang;
            foreach (int side in new[] { -1, 1 }) {
                Vector3 down = new Vector3(side * Mathf.Cos(Pitch * Mathf.Deg2Rad), -Mathf.Sin(Pitch * Mathf.Deg2Rad), 0f);
                Vector3 up = new Vector3(side * Mathf.Sin(Pitch * Mathf.Deg2Rad), Mathf.Cos(Pitch * Mathf.Deg2Rad), 0f);
                var ridge = new Vector3(0f, RidgeY + 0.03f, 0f);
                Quaternion turn = Quaternion.LookRotation(Vector3.forward, up);
                deck.Box(ridge + down * (length / 2) + up * 0.02f, new Vector3(length, 0.04f, zEnd * 2), turn);
                const float Course = 0.34f;
                int courses = Mathf.CeilToInt(length / Course);
                float step = length / courses;
                for (int k = 0; k < courses; k++) {
                    float top = k * step;
                    Vector3 lapped = Quaternion.AngleAxis(-side * 3.5f, Vector3.forward) * down;
                    Quaternion tilt = Quaternion.LookRotation(Vector3.forward, Quaternion.AngleAxis(-side * 3.5f, Vector3.forward) * up);
                    for (float z = -zEnd; z < zEnd - 0.01f;) {
                        float width = Mathf.Min(Rand(0.16f, 0.3f), zEnd - z);
                        float more = Rand(-0.025f, 0.035f);
                        Vector3 centre = ridge + down * top + up * 0.066f + lapped * ((step + 0.07f + more) / 2);
                        shingles.Box(centre + Vector3.forward * (z + width / 2), new Vector3(step + 0.07f + more, 0.024f, width - 0.012f), tilt);
                        z += width;
                    }
                }
                // Barge boards along the gable ends, and the eave's beam.
                foreach (int end in new[] { -1, 1 }) {
                    // Sawn, so planks like the deck, not the logs' texture. One slope's board stands a little proud: in one plane the two
                    // would be fitted as one surface, with the grain of one of them running across it.
                    deck.Box(ridge + down * (length / 2) + up * 0.03f + Vector3.forward * (end * (zEnd + 0.02f + (side > 0 ? 0.006f : 0f))),
                        new Vector3(length + 0.05f, 0.16f, 0.04f), turn);
                }
                float plateX = side * (HalfW + T);
                beams.Log(new Vector3(plateX, PlateY - 0.05f, -zEnd + 0.05f), new Vector3(plateX, PlateY - 0.05f, zEnd - 0.05f), 0.085f, ends: beamEnds);
            }
            beams.Log(new Vector3(0f, RidgeY + 0.13f, -zEnd - 0.03f), new Vector3(0f, RidgeY + 0.13f, zEnd + 0.03f), 0.075f, ends: beamEnds);
            Part(outside, "Roof Deck", "Planks", deck, 1);
            Part(outside, "Shingles", "Planks", shingles, 1);
            Part(outside, "Roof Timbers", "Logs", beams, 1);
            Part(outside, "Roof Timber Ends", "Log Ends", beamEnds, 1);
        }

        // ---------------------------------------------------------------- chimney, footing, fireplace

        void Masonry(Transform outside, Transform inside) {
            var stack = new Shape();
            float wall = -(HalfW + T);
            // The chimney outside: a broad base, a shoulder, and the flue past the ridge.
            stack.Box(new Vector3(wall - 0.31f, 0.85f, 0f), new Vector3(0.62f, 1.7f, 1.5f));
            stack.Box(new Vector3(wall - 0.29f, 1.86f, 0f), new Vector3(0.58f, 0.32f, 1.16f));
            float top = RidgeY + 0.55f;
            stack.Box(new Vector3(wall - 0.27f, (2.02f + top) / 2, 0f), new Vector3(0.54f, top - 2.02f, 0.86f));
            stack.Box(new Vector3(wall - 0.27f, top + 0.05f, 0f), new Vector3(0.66f, 0.1f, 0.98f));
            foreach (float z in new[] { -0.2f, 0.2f }) {
                stack.Box(new Vector3(wall - 0.27f, top + 0.18f, z), new Vector3(0.26f, 0.16f, 0.22f));
            }
            Part(outside, "Chimney", "Stone", stack);
            Collider(outside, new Vector3(wall - 0.31f, 1f, 0f), new Vector3(0.62f, 2f, 1.5f), "Chimney Collider");

            // Footing stones under the walls, and the step before the door.
            var footing = new Shape();
            float x = HalfW + T + 0.1f, zed = HalfD + T + 0.1f;
            footing.Box(new Vector3(0f, 0.075f, zed - 0.11f), new Vector3(x * 2, 0.15f, 0.22f));
            footing.Box(new Vector3(0f, 0.075f, -zed + 0.11f), new Vector3(x * 2, 0.15f, 0.22f));
            footing.Box(new Vector3(x - 0.11f, 0.075f, 0f), new Vector3(0.22f, 0.15f, zed * 2 - 0.44f));
            footing.Box(new Vector3(-x + 0.11f, 0.075f, 0f), new Vector3(0.22f, 0.15f, zed * 2 - 0.44f));
            footing.Box(new Vector3(0.85f, 0.04f, -zed - 0.28f), new Vector3(1.35f, 0.08f, 0.55f));
            Part(outside, "Footing", "Stone", footing);
            Collider(outside, new Vector3(0.85f, 0.04f, -zed - 0.28f), new Vector3(1.35f, 0.08f, 0.55f), "Step Collider");

            // The fireplace inside, against the west wall.
            var stone = new Shape();
            var soot = new Shape();
            var timber = new Shape();
            var iron = new Shape();
            float face = -HalfW;
            stone.Box(new Vector3(face + 0.56f, Floor + 0.035f, 0f), new Vector3(1.12f, 0.07f, 1.75f));
            foreach (int side in new[] { -1, 1 }) {
                stone.Box(new Vector3(face + 0.28f, Floor + 0.53f, side * 0.59f), new Vector3(0.56f, 0.92f, 0.32f));
            }
            stone.Box(new Vector3(face + 0.29f, Floor + 1.11f, 0f), new Vector3(0.58f, 0.24f, 1.52f));
            stone.Box(new Vector3(face + 0.2f, Floor + (1.32f + H) / 2, 0f), new Vector3(0.4f, H - 1.32f, 1.16f));
            timber.Box(new Vector3(face + 0.33f, Floor + 1.28f, 0f), new Vector3(0.7f, 0.1f, 1.7f));
            soot.Box(new Vector3(face + 0.03f, Floor + 0.53f, 0f), new Vector3(0.06f, 0.92f, 0.86f));
            foreach (float z in new[] { -0.428f, 0.428f }) {
                soot.Box(new Vector3(face + 0.25f, Floor + 0.53f, z), new Vector3(0.44f, 0.92f, 0.008f));
            }
            soot.Box(new Vector3(face + 0.27f, Floor + 0.074f, 0f), new Vector3(0.48f, 0.008f, 0.86f));
            foreach (float z in new[] { -0.2f, 0.2f }) {
                iron.Box(new Vector3(face + 0.3f, Floor + 0.1f, z), new Vector3(0.4f, 0.025f, 0.025f));
                iron.Box(new Vector3(face + 0.5f, Floor + 0.17f, z), new Vector3(0.025f, 0.17f, 0.025f));
            }
            // A pot hanging from a crane.
            iron.Box(new Vector3(face + 0.27f, Floor + 0.82f, -0.15f), new Vector3(0.025f, 0.025f, 0.56f));
            iron.Box(new Vector3(face + 0.27f, Floor + 0.68f, 0.09f), new Vector3(0.012f, 0.28f, 0.012f));
            iron.Log(new Vector3(face + 0.27f, Floor + 0.4f, 0.09f), new Vector3(face + 0.27f, Floor + 0.56f, 0.09f), 0.12f, 12);
            var burning = new Shape();
            var burningEnds = new Shape();
            burning.Log(new Vector3(face + 0.18f, Floor + 0.15f, -0.3f), new Vector3(face + 0.4f, Floor + 0.15f, 0.2f), 0.045f, 8, ends: burningEnds);
            burning.Log(new Vector3(face + 0.42f, Floor + 0.15f, -0.24f), new Vector3(face + 0.2f, Floor + 0.16f, 0.28f), 0.05f, 8, ends: burningEnds);
            burning.Log(new Vector3(face + 0.24f, Floor + 0.23f, -0.24f), new Vector3(face + 0.34f, Floor + 0.22f, 0.25f), 0.04f, 8, ends: burningEnds);
            Part(inside, "Fireplace Stones", "Stone", stone);
            Part(inside, "Firebox", "Soot", soot, 1);
            Part(inside, "Mantel", "Timber", timber);
            Part(inside, "Fire Irons", "Iron", iron, 0);
            Part(inside, "Firewood In Fire", "Logs", burning, 0);
            Part(inside, "Firewood Ends In Fire", "Log Ends", burningEnds, 0);
            foreach (int side in new[] { -1, 1 }) {
                Collider(inside, new Vector3(face + 0.29f, Floor + 0.65f, side * 0.59f), new Vector3(0.58f, 1.3f, 0.34f), "Jamb Collider");
            }

            // Things on the mantel.
            var pottery = new Shape();
            pottery.Log(new Vector3(face + 0.45f, Floor + 1.33f, -0.62f), new Vector3(face + 0.45f, Floor + 1.53f, -0.62f), 0.075f, 12);
            pottery.Log(new Vector3(face + 0.45f, Floor + 1.53f, -0.62f), new Vector3(face + 0.45f, Floor + 1.58f, -0.62f), 0.045f, 12);
            pottery.Log(new Vector3(face + 0.5f, Floor + 1.33f, 0.45f), new Vector3(face + 0.5f, Floor + 1.43f, 0.45f), 0.05f, 12);
            pottery.Log(new Vector3(face + 0.45f, Floor + 1.33f, 0.66f), new Vector3(face + 0.45f, Floor + 1.45f, 0.66f), 0.055f, 12);
            Part(inside, "Mantel Pots", "Pottery", pottery, 0);
        }

        // ---------------------------------------------------------------- ceiling, windows

        void Beams(Transform inside) {
            var beams = new Shape();
            foreach (float z in new[] { -1.35f, 0.15f, 1.55f }) {
                beams.Box(new Vector3(0f, Floor + H - 0.075f, z), new Vector3(W, 0.15f, 0.14f));
            }
            Part(inside, "Tie Beams", "Timber", beams);
        }

        void Windows(Transform parent) {
            var frames = new Shape();
            var glass = new Shape();
            var shutters = new Shape();
            var iron = new Shape();
            foreach (var o in Openings) {
                if (o.door) {
                    continue;
                }
                (Vector3 outward, Vector3 along) = RoomShell.Axes(o.side);
                float distance = o.side == RoomShell.Side.North || o.side == RoomShell.Side.South ? HalfD : HalfW;
                float bottom = Floor + o.sill, top = bottom + o.height, middle = (bottom + top) / 2;
                Quaternion turn = Quaternion.LookRotation(outward);
                // A box in the wall's own directions: across, up, and depth out from the inner face.
                void Bar(Shape b, float across, float y, float depth, float width, float height, float deep) =>
                    b.Box(outward * (distance + depth) + along * (o.at + across) + Vector3.up * y, new Vector3(width, height, deep), turn);
                // Casings on both faces, the lining between them, and the sills.
                foreach (float depth in new[] { -0.075f, T + 0.115f }) {
                    foreach (int s in new[] { -1, 1 }) {
                        Bar(frames, s * (o.width / 2 + 0.045f), middle, depth, 0.09f, o.height + 0.18f, 0.035f);
                    }
                    Bar(frames, 0f, top + 0.05f, depth, o.width + 0.2f, 0.1f, 0.04f);
                    Bar(frames, 0f, bottom - 0.035f, depth, o.width + 0.2f, 0.07f, 0.04f);
                }
                float lining = T + 0.19f, centre = (T + 0.115f - 0.075f) / 2;
                foreach (int s in new[] { -1, 1 }) {
                    Bar(frames, s * (o.width / 2 - 0.012f), middle, centre, 0.024f, o.height, lining);
                }
                Bar(frames, 0f, top - 0.012f, centre, o.width, 0.024f, lining);
                Bar(frames, 0f, bottom + 0.016f, centre, o.width, 0.032f, lining + 0.04f);
                // Sashes: a frame round the glass, and a cross.
                foreach (int s in new[] { -1, 1 }) {
                    Bar(frames, s * (o.width / 2 - 0.045f), middle, T * 0.55f, 0.045f, o.height - 0.04f, 0.045f);
                }
                Bar(frames, 0f, top - 0.045f, T * 0.55f, o.width - 0.05f, 0.045f, 0.045f);
                Bar(frames, 0f, bottom + 0.055f, T * 0.55f, o.width - 0.05f, 0.045f, 0.045f);
                Bar(frames, 0f, middle, T * 0.55f, 0.035f, o.height - 0.06f, 0.035f);
                Bar(frames, 0f, middle + 0.08f, T * 0.55f, o.width - 0.08f, 0.028f, 0.03f);
                Bar(glass, 0f, middle, T * 0.55f, o.width - 0.06f, o.height - 0.06f, 0.006f);
                // Shutters, standing open against the logs.
                float leaf = o.width / 2;
                foreach (int s in new[] { -1, 1 }) {
                    float at = s * (o.width / 2 + 0.1f + leaf / 2);
                    Bar(shutters, at, middle, T + 0.15f, leaf - 0.02f, o.height + 0.04f, 0.03f);
                    foreach (float y in new[] { bottom + 0.14f, top - 0.14f }) {
                        Bar(shutters, at, y, T + 0.175f, leaf - 0.06f, 0.07f, 0.025f);
                        Bar(iron, s * (o.width / 2 + 0.17f), y, T + 0.192f, 0.15f, 0.025f, 0.008f);
                    }
                }
            }
            Part(parent, "Window Frames", "Timber", frames);
            Part(parent, "Window Glass", "Glass", glass, 0);
            Part(parent, "Shutters", "Planks", shutters, 1);
            Part(parent, "Shutter Irons", "Iron", iron, 0);

            // The door's frame, both sides.
            var door = new Shape();
            var d = Openings.First(o => o.door);
            float zed = -HalfD;
            foreach (int s in new[] { -1, 1 }) {
                door.Box(new Vector3(d.at + s * (d.width / 2 + 0.05f), Floor + d.height / 2, zed + 0.03f), new Vector3(0.1f, d.height, 0.05f));
                door.Box(new Vector3(d.at + s * (d.width / 2 + 0.05f), Floor + d.height / 2, zed - T - 0.065f), new Vector3(0.1f, d.height, 0.13f));
            }
            door.Box(new Vector3(d.at, Floor + d.height + 0.06f, zed + 0.03f), new Vector3(d.width + 0.2f, 0.12f, 0.05f));
            door.Box(new Vector3(d.at, Floor + d.height + 0.06f, zed - T - 0.065f), new Vector3(d.width + 0.24f, 0.13f, 0.14f));
            Part(parent, "Door Frame", "Timber", door);
        }

        // ---------------------------------------------------------------- furniture

        void Bed(Transform bed) {
            // Along +Z of the bed's root, which is at half the mattress's height: the head is at +Z.
            var frame = new Shape();
            foreach (int x in new[] { -1, 1 }) {
                foreach (int z in new[] { -1, 1 }) {
                    float height = z > 0 ? 1.0f : 0.68f;
                    frame.Log(new Vector3(x * 0.46f, -0.3f, z * 1.02f), new Vector3(x * 0.46f, height - 0.3f, z * 1.02f), 0.055f, 10);
                }
                frame.Box(new Vector3(x * 0.46f, -0.02f, 0f), new Vector3(0.05f, 0.18f, 2.0f));
            }
            frame.Box(new Vector3(0f, 0.4f, 1.02f), new Vector3(0.88f, 0.3f, 0.04f));
            frame.Log(new Vector3(-0.46f, 0.62f, 1.02f), new Vector3(0.46f, 0.62f, 1.02f), 0.035f, 8);
            frame.Box(new Vector3(0f, 0.1f, -1.02f), new Vector3(0.88f, 0.3f, 0.04f));
            frame.Box(new Vector3(0f, -0.06f, 0f), new Vector3(0.9f, 0.04f, 1.98f));
            Part(bed, "Frame", "Timber", frame);

            var mattress = new Shape();
            mattress.Box(new Vector3(0f, 0.08f, 0f), new Vector3(0.87f, 0.24f, 1.98f));
            Part(bed, "Mattress", "Linen", mattress);
            var pillow = new Shape();
            pillow.Log(new Vector3(-0.3f, 0f, 0f), new Vector3(0.3f, 0f, 0f), 0.17f, 14);
            for (int i = 0; i < pillow.V.Count; i++) {
                // Flattened to a cushion.
                Vector3 v = pillow.V[i], n = pillow.N[i];
                pillow.V[i] = new Vector3(v.x, v.y * 0.42f + 0.255f, v.z + 0.73f);
                pillow.N[i] = new Vector3(n.x, n.y / 0.42f, n.z).normalized;
            }
            Part(bed, "Pillow", "Linen", pillow, 0);
            var blanket = new Shape();
            blanket.Box(new Vector3(0f, 0.22f, -0.27f), new Vector3(0.9f, 0.035f, 1.45f));
            foreach (int x in new[] { -1, 1 }) {
                blanket.Box(new Vector3(x * 0.49f, 0.1f, -0.27f), new Vector3(0.02f, 0.27f, 1.45f), Quaternion.Euler(0f, 0f, x * 6f));
            }
            blanket.Box(new Vector3(0f, 0.25f, 0.46f), new Vector3(0.92f, 0.05f, 0.14f));
            blanket.Box(new Vector3(0f, 0.245f, -0.8f), new Vector3(0.92f, 0.07f, 0.36f));
            Part(bed, "Blanket", "Plaid", blanket);
            Collider(bed, new Vector3(0f, 0f, 0f), new Vector3(1.0f, 0.6f, 2.1f));
        }

        void Bookshelf(Transform shelf) {
            // Standing on the floor at the root, its back at +Z.
            const float Width = 1.25f, Height = 1.85f, Deep = 0.3f;
            var wood = new Shape();
            foreach (int s in new[] { -1, 1 }) {
                wood.Box(new Vector3(s * (Width / 2 - 0.02f), Height / 2, 0f), new Vector3(0.04f, Height, Deep));
            }
            wood.Box(new Vector3(0f, Height / 2, Deep / 2 - 0.008f), new Vector3(Width, Height, 0.016f));
            float[] boards = { 0.06f, 0.48f, 0.9f, 1.32f, 1.72f };
            foreach (float y in boards) {
                wood.Box(new Vector3(0f, y, 0f), new Vector3(Width - 0.08f, 0.035f, Deep - 0.02f));
            }
            wood.Box(new Vector3(0f, Height + 0.02f, -0.01f), new Vector3(Width + 0.08f, 0.04f, Deep + 0.04f));
            Part(shelf, "Case", "Timber", wood);

            string[] colours = { "Book Red", "Book Green", "Book Blue", "Book Brown", "Book Ochre" };
            var books = colours.ToDictionary(c => c, c => new Shape());
            var pages = new Shape();
            var pots = new Shape();
            for (int level = 0; level < 4; level++) {
                float floor = boards[level] + 0.0175f;
                float x = -Width / 2 + 0.045f;
                float end = Width / 2 - 0.045f;
                // Gaps here and there, with something else in them.
                float gap = level % 2 == 0 ? Rand(0.1f, 0.5f) : Rand(-0.4f, -0.1f);
                while (x < end - 0.07f) {
                    float thick = Rand(0.025f, 0.06f), tall = Rand(0.21f, 0.33f), deep = Rand(0.16f, 0.22f);
                    if (Mathf.Abs(x + 0.1f - gap) < 0.11f) {
                        if (level == 1) {
                            pots.Log(new Vector3(x + 0.11f, floor, 0f), new Vector3(x + 0.11f, floor + 0.18f, 0f), 0.07f, 12);
                        } else {
                            // A stack lying flat.
                            float y = floor;
                            for (int k = 0; k < 3; k++) {
                                float t = Rand(0.03f, 0.05f);
                                books[colours[_random.Next(colours.Length)]].Box(new Vector3(x + 0.11f, y + t / 2, -0.02f),
                                    new Vector3(Rand(0.17f, 0.21f), t - 0.003f, 0.2f), Quaternion.Euler(0f, Rand(-12f, 12f), 0f));
                                y += t;
                            }
                        }
                        x += 0.23f;
                        continue;
                    }
                    string colour = colours[_random.Next(colours.Length)];
                    bool last = x + thick > end - 0.12f && level % 2 == 1;
                    Quaternion lean = last ? Quaternion.Euler(0f, 0f, 14f) : Quaternion.identity;
                    Vector3 centre = new Vector3(x + thick / 2 + (last ? 0.01f : 0f), floor + tall / 2 + (last ? 0.004f : 0f), -0.01f);
                    books[colour].Box(centre, new Vector3(thick - 0.003f, tall, deep), lean);
                    pages.Box(centre + lean * new Vector3(0f, tall / 2 + 0.001f, 0f), new Vector3(thick - 0.012f, 0.004f, deep - 0.02f), lean);
                    x += thick;
                    if (last) {
                        break;
                    }
                }
            }
            pots.Log(new Vector3(-0.3f, 1.74f, 0f), new Vector3(-0.3f, 1.84f, 0f), 0.08f, 12);
            foreach (string colour in colours) Part(shelf, colour + "s", colour, books[colour], 0);
            Part(shelf, "Pages", "Paper", pages, 0);
            Part(shelf, "Pots", "Pottery", pots, 0);
            Collider(shelf, new Vector3(0f, Height / 2, 0f), new Vector3(Width, Height, Deep));
        }

        void Table(Transform table) {
            var wood = new Shape();
            for (int k = 0; k < 4; k++) {
                wood.Box(new Vector3(0f, 0.74f, -0.2625f + k * 0.175f), new Vector3(1.05f, 0.045f, 0.17f));
            }
            foreach (int x in new[] { -1, 1 }) {
                foreach (int z in new[] { -1, 1 }) {
                    wood.Log(new Vector3(x * 0.44f, 0f, z * 0.26f), new Vector3(x * 0.43f, 0.72f, z * 0.25f), 0.04f, 8);
                }
                wood.Box(new Vector3(x * 0.435f, 0.66f, 0f), new Vector3(0.04f, 0.1f, 0.48f));
            }
            wood.Box(new Vector3(0f, 0.2f, 0f), new Vector3(0.86f, 0.05f, 0.05f));
            Part(table, "Top", "Timber", wood);
            var pots = new Shape();
            pots.Log(new Vector3(-0.28f, 0.7625f, -0.08f), new Vector3(-0.28f, 0.866f, -0.08f), 0.042f, 12);
            pots.Box(new Vector3(-0.22f, 0.815f, -0.08f), new Vector3(0.035f, 0.055f, 0.014f));
            pots.Log(new Vector3(0.02f, 0.7625f, 0.06f), new Vector3(0.02f, 0.778f, 0.06f), 0.12f, 14);
            Part(table, "Crockery", "Pottery", pots, 0);
            var book = new Shape();
            var cover = new Shape();
            foreach (int s in new[] { -1, 1 }) {
                book.Box(new Vector3(0.33f + s * 0.075f, 0.781f, -0.04f), new Vector3(0.145f, 0.018f, 0.21f), Quaternion.Euler(0f, 0f, s * 4f));
            }
            cover.Box(new Vector3(0.33f, 0.767f, -0.04f), new Vector3(0.32f, 0.008f, 0.23f));
            Part(table, "Open Book", "Paper", book, 0);
            Part(table, "Book Cover", "Book Brown", cover, 0);
            Collider(table, new Vector3(0f, 0.38f, 0f), new Vector3(1.05f, 0.76f, 0.7f));
        }

        void Chair(Transform chair) {
            var wood = new Shape();
            wood.Box(new Vector3(0f, 0.45f, 0f), new Vector3(0.44f, 0.045f, 0.42f));
            foreach (int x in new[] { -1, 1 }) {
                wood.Log(new Vector3(x * 0.19f, 0f, -0.17f), new Vector3(x * 0.18f, 0.44f, -0.17f), 0.026f, 8);
                wood.Log(new Vector3(x * 0.19f, 0f, 0.19f), new Vector3(x * 0.19f, 0.96f, 0.23f), 0.028f, 8);
                wood.Box(new Vector3(x * 0.185f, 0.18f, 0.01f), new Vector3(0.025f, 0.025f, 0.36f));
            }
            wood.Box(new Vector3(0f, 0.72f, 0.215f), new Vector3(0.36f, 0.09f, 0.022f));
            wood.Box(new Vector3(0f, 0.89f, 0.228f), new Vector3(0.36f, 0.09f, 0.022f));
            Part(chair, "Seat", "Timber", wood);
            Collider(chair, new Vector3(0f, 0.24f, 0f), new Vector3(0.46f, 0.48f, 0.46f));
        }

        void Chest(Transform chest) {
            var wood = new Shape();
            wood.Box(new Vector3(0f, 0.2f, 0f), new Vector3(0.45f, 0.4f, 0.85f));
            wood.Log(new Vector3(0f, 0.34f, -0.425f), new Vector3(0f, 0.34f, 0.425f), 0.225f, 8, Vector3.up, 140f);
            Part(chest, "Box", "Timber", wood);
            var iron = new Shape();
            foreach (float z in new[] { -0.3f, 0.3f }) {
                iron.Box(new Vector3(0f, 0.21f, z), new Vector3(0.462f, 0.42f, 0.05f));
                iron.Log(new Vector3(0f, 0.34f, z - 0.025f), new Vector3(0f, 0.34f, z + 0.025f), 0.233f, 8, Vector3.up, 140f);
            }
            iron.Box(new Vector3(-0.235f, 0.33f, 0f), new Vector3(0.02f, 0.11f, 0.09f));
            Part(chest, "Bands", "Iron", iron, 0);
            Collider(chest, new Vector3(0f, 0.28f, 0f), new Vector3(0.46f, 0.56f, 0.86f));
        }

        void Rug(Transform parent) {
            var rug = new Shape();
            rug.Box(new Vector3(-0.1f, Floor + 0.006f, -0.15f), new Vector3(1.5f, 0.012f, 2.0f));
            Part(parent, "Rug", "Rug", rug);
        }

        void Extras(Transform inside, Transform outside) {
            // Firewood stacked beside the hearth.
            var wood = new Shape();
            var woodEnds = new Shape();
            for (int row = 0; row < 4; row++) {
                for (int k = 0; k < 6 - row; k++) {
                    var at = new Vector3(-HalfW + 0.08f, Floor + 0.07f + row * 0.11f, 0.99f + row * 0.0625f + k * 0.125f - 0.05f);
                    wood.Log(at + Vector3.right * Rand(0f, 0.03f), at + Vector3.right * Rand(0.36f, 0.42f), Rand(0.05f, 0.065f), 7, ends: woodEnds);
                }
            }
            Part(inside, "Firewood", "Logs", wood, 0);
            Part(inside, "Firewood Ends", "Log Ends", woodEnds, 0);
            Collider(inside, new Vector3(-HalfW + 0.29f, Floor + 0.22f, 1.27f), new Vector3(0.45f, 0.44f, 0.75f), "Firewood Collider");

            // A shelf with jars over the chest, and pegs by the door.
            var shelf = new Shape();
            shelf.Box(new Vector3(HalfW - 0.19f, Floor + 1.45f, -1.55f), new Vector3(0.22f, 0.035f, 0.95f));
            foreach (float z in new[] { -1.9f, -1.2f }) {
                shelf.Box(new Vector3(HalfW - 0.14f, Floor + 1.37f, z), new Vector3(0.14f, 0.14f, 0.025f));
            }
            shelf.Box(new Vector3(-0.0f, Floor + 1.65f, -HalfD + 0.085f), new Vector3(0.42f, 0.09f, 0.03f));
            Part(inside, "Wall Shelf", "Timber", shelf);
            var jars = new Shape();
            float jar = -1.9f;
            foreach (float tall in new[] { 0.19f, 0.13f, 0.22f, 0.1f }) {
                jars.Log(new Vector3(HalfW - 0.18f, Floor + 1.47f, jar), new Vector3(HalfW - 0.18f, Floor + 1.47f + tall, jar), 0.065f, 12);
                jar += 0.23f;
            }
            Part(inside, "Jars", "Pottery", jars, 0);
            var coat = new Shape();
            coat.Box(new Vector3(-0.1f, Floor + 1.27f, -HalfD + 0.115f), new Vector3(0.34f, 0.72f, 0.07f), Quaternion.Euler(0f, 0f, 3f));
            coat.Box(new Vector3(-0.1f, Floor + 1.6f, -HalfD + 0.115f), new Vector3(0.22f, 0.12f, 0.09f));
            Part(inside, "Coat", "Plaid", coat, 0);

            // Outside: a woodpile under the east eave, and a chopping block with an axe.
            var pile = new Shape();
            var pileEnds = new Shape();
            float east = HalfW + T + 0.14f;
            for (int row = 0; row < 5; row++) {
                for (int k = 0; k < 9 - row % 2; k++) {
                    var at = new Vector3(east, 0.09f + row * 0.135f, 0.95f + (row % 2) * 0.075f + k * 0.15f);
                    pile.Log(at + Vector3.right * Rand(0f, 0.04f), at + Vector3.right * Rand(0.4f, 0.48f), Rand(0.065f, 0.08f), 7, ends: pileEnds);
                }
            }
            pile.Log(new Vector3(3.25f, 0f, -1.6f), new Vector3(3.25f, 0.42f, -1.6f), 0.24f, 12, ends: pileEnds);
            pile.Log(new Vector3(3.22f, 0.41f, -1.62f), new Vector3(3.55f, 0.86f, -1.52f), 0.022f, 7, ends: pileEnds);
            Part(outside, "Woodpile", "Logs", pile, 1);
            Part(outside, "Woodpile Ends", "Log Ends", pileEnds, 1);
            var axe = new Shape();
            axe.Box(new Vector3(3.24f, 0.45f, -1.62f), new Vector3(0.05f, 0.11f, 0.17f), Quaternion.Euler(0f, 16f, -36f));
            Part(outside, "Axe", "Iron", axe, 0);
            Collider(outside, new Vector3(east + 0.23f, 0.36f, 1.6f), new Vector3(0.48f, 0.72f, 1.4f), "Woodpile Collider");
            Collider(outside, new Vector3(3.25f, 0.21f, -1.6f), new Vector3(0.46f, 0.42f, 0.46f), "Block Collider");
        }

        // The door leaf's own battens and handles, which swing with it. Its origin is at the hinge, +X across the leaf.
        void DoorIrons(Transform leaf, float width, float height) {
            var wood = new Shape();
            foreach (float y in new[] { 0.3f, height - 0.3f }) {
                wood.Box(new Vector3(width / 2, y, -0.055f), new Vector3(width - 0.12f, 0.13f, 0.028f));
            }
            float rise = height - 0.73f, across = width - 0.3f;
            wood.Box(new Vector3(width / 2, height / 2, -0.054f), new Vector3(Mathf.Sqrt(rise * rise + across * across), 0.11f, 0.024f),
                Quaternion.Euler(0f, 0f, Mathf.Atan2(rise, across) * Mathf.Rad2Deg));
            var iron = new Shape();
            foreach (float y in new[] { 0.3f, height - 0.3f }) {
                iron.Box(new Vector3(width * 0.3f, y, 0.046f), new Vector3(width * 0.55f, 0.05f, 0.012f));
            }
            foreach (int s in new[] { -1, 1 }) {
                float z = s < 0 ? -0.075f : 0.075f;
                iron.Box(new Vector3(width - 0.11f, 1.02f, z), new Vector3(0.025f, 0.15f, 0.022f));
                foreach (float y in new[] { 0.96f, 1.08f }) {
                    iron.Box(new Vector3(width - 0.11f, y, z - s * 0.02f), new Vector3(0.022f, 0.022f, 0.045f));
                }
            }
            Part(leaf, "Battens", "Planks", wood, 0);
            Part(leaf, "Door Irons", "Iron", iron, 0);
        }

        // ---------------------------------------------------------------- build

        static GameObject Copy(Scene from, string name, Transform parent, Scene to) {
            GameObject source = from.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Transform>(true))
                .First(t => t.name == name && t.parent != null && t.parent.name == "House").gameObject;
            var copy = Object.Instantiate(source);
            copy.name = name;
            SceneManager.MoveGameObjectToScene(copy, to);
            copy.transform.SetParent(parent, false);
            copy.transform.localRotation = Quaternion.identity;
            return copy;
        }

        [MenuItem("Demo/Build Cabin Prefab", true)]
        static bool CanBuild() => !EditorApplication.isPlayingOrWillChangePlaymode;

        [MenuItem("Demo/Build Cabin Prefab")]
        static void BuildFromMenu() {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) {
                return;
            }
            SceneSetup[] open = EditorSceneManager.GetSceneManagerSetup();
            try {
                Debug.Log(new CabinBuilder().Build());
            } finally {
                if (open.Length > 0) {
                    EditorSceneManager.RestoreSceneManagerSetup(open);
                }
            }
        }

        /// <summary>Builds the cabin in a new, empty scene and saves it as the prefab.</summary>
        string Build() {
            if (!AssetDatabase.IsValidFolder(Dir)) {
                AssetDatabase.CreateFolder("Assets/Playground", "Cabin");
            }
            if (!AssetDatabase.IsValidFolder(Dir + "/Materials")) {
                AssetDatabase.CreateFolder(Dir, "Materials");
            }
            Scene temp = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Materials();

            var cabin = new GameObject("Cabin");
            Transform root = cabin.transform;
            var room = Group(root, "Room");
            room.transform.localPosition = Vector3.up * Floor;
            var shell = room.AddComponent<RoomShell>();
            var data = new SerializedObject(shell);
            data.FindProperty("_size").vector3Value = new Vector3(W, H, D);
            data.FindProperty("_wall").floatValue = T;
            data.FindProperty("_floorMaterial").objectReferenceValue = _materials["Floor"];
            data.FindProperty("_wallMaterial").objectReferenceValue = _materials["Chinking"];
            data.FindProperty("_ceilingMaterial").objectReferenceValue = _materials["Ceiling"];
            data.ApplyModifiedPropertiesWithoutUndo();
            foreach (var o in Openings) {
                shell.Openings.Add(new RoomShell.Opening { Wall = o.side, Offset = o.at, Width = o.width, Height = o.height, Sill = o.sill, Door = o.door });
            }
            RoomShellEditor.RebuildAll();
            // The room's faces are saved with the cabin's other meshes, or the prefab would not have them.
            _meshes.AddRange(room.GetComponentsInChildren<MeshFilter>().Select(f => f.sharedMesh)
                .Where(m => m.name.StartsWith("Shell ")));

            var outside = Group(root, "Outside");
            var inside = Group(root, "Inside");
            Walls(outside.transform, inside.transform);
            Roof(outside.transform);
            Masonry(outside.transform, inside.transform);
            Beams(inside.transform);
            Windows(Group(root, "Openings").transform);
            Rug(inside.transform);
            Extras(inside.transform, outside.transform);

            var building = Group(root, "Building").transform;
            foreach (var part in _merged) {
                string kind = part.Key.gi == 2 ? "" : part.Key.gi == 1 ? " Unlit By Texels" : " Small";
                GameObject made = Part(building, (part.Key.indoors ? "Inside " : "Outside ") + part.Key.material + kind, part.Key.material, part.Value, part.Key.gi);
                if (part.Key.indoors) {
                    _indoors.Add(made.GetComponent<MeshRenderer>());
                }
            }
            // The moss has a low detail version, which the switch on the cabin shows instead. Neither is in the bake.
            var full = building.Find("Outside Moss Small").GetComponent<MeshRenderer>();
            var low = Part(building, "Outside Moss Low", "Moss", _lowMoss, 0).GetComponent<MeshRenderer>();
            low.enabled = false;
            // The logs on both sides hide whatever a shadow of the moss would fall on.
            full.shadowCastingMode = low.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            var detail = new SerializedObject(cabin.AddComponent<DetailSwitch>());
            foreach ((string set, Renderer renderer) in new[] { ("_full", (Renderer)full), ("_low", low) }) {
                SerializedProperty list = detail.FindProperty(set);
                list.arraySize = 1;
                list.GetArrayElementAtIndex(0).objectReferenceValue = renderer;
            }
            detail.ApplyModifiedPropertiesWithoutUndo();
            var furniture = Group(root, "Furniture").transform;
            var shelf = Group(furniture, "Bookshelf");
            shelf.transform.localPosition = new Vector3(-1.3f, Floor, HalfD - 0.25f);
            Bookshelf(shelf.transform);
            var table = Group(furniture, "Table");
            table.transform.localPosition = new Vector3(-1.35f, Floor, -1.85f);
            Table(table.transform);
            var chair = Group(furniture, "Chair");
            chair.transform.localPosition = new Vector3(-1.3f, Floor, -1.25f);
            chair.transform.localRotation = Quaternion.Euler(0f, -8f, 0f);
            Chair(chair.transform);
            var chest = Group(furniture, "Chest");
            chest.transform.localPosition = new Vector3(HalfW - 0.34f, Floor, -1.55f);
            Chest(chest.transform);

            // The parts that do something are Playground's own, copied and given new models.
            Scene playground = EditorSceneManager.OpenScene("Assets/Playground/Playground.unity", OpenSceneMode.Additive);
            GameObject bed = Copy(playground, "Bed", furniture, temp);
            GameObject fire = Copy(playground, "Fireplace", inside.transform, temp);
            GameObject lamp = Copy(playground, "Lamp", inside.transform, temp);
            EditorSceneManager.CloseScene(playground, true);

            bed.transform.localPosition = new Vector3(1.05f, Floor + 0.3f, HalfD - 0.6f);
            bed.transform.localRotation = Quaternion.Euler(0f, 90f, 0f);
            Object.DestroyImmediate(bed.transform.Find("Model").gameObject);
            Bed(bed.transform);

            Object.DestroyImmediate(fire.GetComponent<ProceduralSurface>());
            fire.transform.localPosition = new Vector3(-HalfW + 0.29f, Floor + 0.6f, 0f);
            Transform model = fire.transform.Find("Model");
            Object.DestroyImmediate(model.GetComponent<MeshRenderer>());
            Object.DestroyImmediate(model.GetComponent<MeshFilter>());
            GameObjectUtility.SetStaticEditorFlags(model.gameObject, 0);
            model.localScale = new Vector3(0.54f, 0.9f, 0.86f);
            model.localPosition = new Vector3(0f, -0.08f, 0f);
            Transform flame = fire.transform.Find("Fire");
            flame.localPosition = new Vector3(0.02f, -0.2f, 0f);
            flame.localScale = new Vector3(0.36f, 0.6f, 0.62f);
            Light light = flame.GetComponentInChildren<Light>(true);
            light.transform.position = fire.transform.position + new Vector3(0.22f, -0.1f, 0f);
            light.transform.localScale = Vector3.one;
            light.intensity = 32f;
            light.range = 8f;
            light.shadows = LightShadows.Soft;
            var flicker = new SerializedObject(light.GetComponent("FlameFlicker"));
            flicker.FindProperty("_baseIntensity").floatValue = light.intensity;
            flicker.ApplyModifiedPropertiesWithoutUndo();
            light.GetComponent<TexelLinkedGiSteadyLight>().Intensity = light.intensity;
            Transform touch = fire.transform.Find("Touch Area");
            touch.localPosition = new Vector3(0.3f, -0.1f, 0f);
            touch.GetComponent<BoxCollider>().size = new Vector3(0.6f, 0.8f, 0.9f);
            touch.GetComponent<BoxCollider>().center = Vector3.zero;

            // A lantern hanging from the middle beam.
            lamp.name = "Lantern";
            lamp.transform.localPosition = new Vector3(0.2f, Floor + H - 0.42f, 0.15f);
            Transform body = lamp.transform.Find("Model");
            body.localScale = new Vector3(0.13f, 0.09f, 0.13f);
            body.GetComponent<MeshRenderer>().sharedMaterial = _materials["Iron"];
            Transform bulb = lamp.transform.Find("Light");
            bulb.localPosition = new Vector3(0f, -0.16f, 0f);
            bulb.localScale = Vector3.one;
            Light lantern = bulb.GetComponent<Light>();
            lantern.intensity = 1.4f;
            lantern.range = 5f;
            lantern.color = new Color(1f, 0.74f, 0.46f);
            var hook = new Shape();
            hook.Box(new Vector3(0f, 0.17f, 0f), new Vector3(0.012f, 0.16f, 0.012f));
            hook.Log(new Vector3(0f, 0.09f, 0f), new Vector3(0f, 0.12f, 0f), 0.05f, 10);
            Part(lamp.transform, "Hook", "Iron", hook, 0);

            // Playground's own: the starter kit's flame and light are made for a scene that is not in nits.
            var candle = (GameObject)PrefabUtility.InstantiatePrefab(
                AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Playground/Prefabs/Candle Baked GI.prefab"), furniture);
            candle.name = "Candle";
            candle.transform.localPosition = new Vector3(-1.22f, Floor + 0.83f, -1.95f);
            Light candleLight = candle.GetComponentInChildren<Light>(true);
            candleLight.gameObject.AddComponent<TexelLinkedGiSteadyLight>().Intensity = candleLight.intensity;

            // The Room tool's door: the battens and irons that swing with it.
            Transform doorway = room.transform.Find("Door South 1");
            Transform leaf = doorway.Find("Door");
            var d = Openings.First(o => o.door);
            DoorIrons(leaf, d.width, d.height);
            var leafSurface = leaf.TryGetComponent(out ProceduralSurface had) ? had : leaf.gameObject.AddComponent<ProceduralSurface>();
            var leafData = new SerializedObject(leafSurface);
            SerializedProperty exceptions = leafData.FindProperty("_exceptions");
            var doorMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/Playground/Materials/Wood.mat");
            exceptions.arraySize = 2;
            leafData.FindProperty("_bakedGi").boolValue = true;
            void Exception(SerializedProperty list, int i, Material material, string type) {
                SerializedProperty entry = list.GetArrayElementAtIndex(i);
                entry.FindPropertyRelative("Material").objectReferenceValue = material;
                entry.FindPropertyRelative("Type").objectReferenceValue = AssetDatabase.LoadAssetAtPath<SurfaceType>(Types + type + ".asset");
            }
            Exception(exceptions, 0, doorMaterial, "Rough Dark Boards");
            Exception(exceptions, 1, _materials["Planks"], "Rough Dark Boards");
            leafData.ApplyModifiedPropertiesWithoutUndo();

            // What has no texels of its own takes the light at its anchor. Without one, a mesh that spans a wall, or is thin and close to one, reads the far side of it in Baked
            // GI. Indoors each has its own, in its middle: one for all in the middle of the room lit the pillow by the window as if it hung there. (Of what is gathered by its
            // material from two places, such as the jars and the pots on the mantel, that is still between them.) What is outside goes round the whole cabin and has the open sky's
            // light: its anchor is high above the roof, out of reach of Texel Linked GI's probes before the door.
            var outdoorAnchor = Group(root, "Outdoor Probe Anchor").transform;
            outdoorAnchor.localPosition = new Vector3(0f, 8f, 0f);
            foreach (MeshRenderer renderer in cabin.GetComponentsInChildren<MeshRenderer>(true)) {
                Transform t = renderer.transform;
                if (t.IsChildOf(doorway) || t.IsChildOf(candle.transform)) continue;
                Mesh mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                if (mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord1) && GameObjectUtility.AnyStaticEditorFlagsSet(t.gameObject, StaticEditorFlags.ContributeGI)) continue;
                bool indoors = _indoors.Contains(renderer) || t.IsChildOf(furniture) || t.IsChildOf(inside.transform) || t.IsChildOf(room.transform);
                renderer.probeAnchor = indoors ? Group(t, "Probe Anchor").transform : outdoorAnchor;
                if (indoors) {
                    renderer.probeAnchor.position = renderer.bounds.center;
                }
            }

            SaveMeshes(cabin);

            var surface = cabin.AddComponent<ProceduralSurface>();
            var so = new SerializedObject(surface);
            so.FindProperty("_bakedGi").boolValue = true;
            SerializedProperty types = so.FindProperty("_exceptions");
            types.arraySize = _surfaced.Count;
            for (int i = 0; i < _surfaced.Count; i++) {
                Exception(types, i, _materials[_surfaced[i].material], _surfaced[i].type);
            }
            so.ApplyModifiedPropertiesWithoutUndo();

            AssetDatabase.SaveAssets();
            PrefabUtility.SaveAsPrefabAsset(cabin, Dir + "/Cabin.prefab", out bool saved);
            int triangles = _meshes.Sum(m => m.triangles.Length / 3);
            return $"saved {saved}, {_meshes.Count} meshes, {triangles} triangles";
        }

        // Keeps the asset and each mesh in it that is still made, found by its name, so that a rebuild changes only what changed.
        void SaveMeshes(GameObject cabin) {
            const string path = Dir + "/Cabin Meshes.asset";
            var holder = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (!holder) {
                holder = new Mesh { name = "Cabin Meshes" };
                AssetDatabase.CreateAsset(holder, path);
            }
            var old = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Where(m => m != holder).ToDictionary(m => m.name);
            MeshFilter[] filters = cabin.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < _meshes.Count; i++) {
                Mesh made = _meshes[i];
                if (!old.Remove(made.name, out Mesh kept)) {
                    AssetDatabase.AddObjectToAsset(made, holder);
                    continue;
                }
                EditorUtility.CopySerialized(made, kept);
                foreach (MeshFilter filter in filters.Where(f => f.sharedMesh == made)) {
                    filter.sharedMesh = kept;
                }
                Object.DestroyImmediate(made);
                _meshes[i] = kept;
            }
            foreach (Mesh left in old.Values) {
                Object.DestroyImmediate(left, true);
            }
        }
    }
}
