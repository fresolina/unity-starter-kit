using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Lays patterns on meshes: finds their flat faces, joins those that make one wall or floor across objects, and
    /// writes UVs and tangents so that each pattern is at true size, courses run level all round and bricks interlock at
    /// the corners (Docs/procedural-materials/design.md, Fitting). No GPU and no scene.
    /// </summary>
    static partial class SurfaceFitter {
        // Positions closer than this, in metres, are one place, and a triangle this far off a face's plane is not in it.
        const float Weld = 0.001f;
        const float Near = 0.003f;
        const float SamePlane = 0.999f;
        // An object is one solid through its thickness, a plank, a wall of planks or a beam, only when no thicker than
        // this: a broader box is no single piece of wood, and each of its faces is planked by itself.
        const float ThickestSolid = 0.3f;
        // A face is a floor or a ceiling when its normal is this close to straight up or down.
        const float Flat = 0.99f;
        // A wall's end this far or less behind another wall that stands out from it is hidden in that wall.
        const float HiddenEnd = 0.6f;
        // An opening's edge this far from a joint is worth telling about.
        const float Missed = 0.008f;


        /// <summary>One submesh's triangles and the pattern to lay on them; no pattern leaves them as they are.</summary>
        public struct Part {
            public int[] Triangles;
            public SurfacePattern? Pattern;
            /// <summary>Faces join into runs only with faces of the same group: one surface type.</summary>
            public int Group;
        }

        /// <summary>One mesh where it stands, and where its fitted UVs and tangents go.</summary>
        public class Piece {
            public Vector3[] Positions;
            public IReadOnlyList<Part> Parts;
            /// <summary>Object space to metres, up being +Y.</summary>
            public Matrix4x4 ToMetres;
            /// <summary>
            /// For patterns that are <see cref="SurfacePattern.Solid"/>, each vertex's place in the material, in metres: across
            /// the boards, deeper into them, and along them. Null when no pattern of the piece is solid.
            /// </summary>
            public Vector3[] Solid;
            public Vector2[] Uvs;
            public Vector4[] Tangents;
        }

        /// <summary>An edge inside a wall, such as a window's side, that cuts through a piece of the pattern.</summary>
        public struct Miss {
            public int Piece;
            public Vector3 Position;
            public float Metres;
        }

        /// <summary>A wall as it was fitted, for drawing: where its courses and steps lie, in the pieces' metres.</summary>
        public struct Wall {
            public Vector3 Normal, Across, Up;
            /// <summary>The plane's distance along the normal, and the visible extent across and up.</summary>
            public float Depth, From, To, Bottom, Top;
            /// <summary>Whole steps across; 0 where the ends are cut.</summary>
            public int Steps;
            /// <summary>Metres between steps and between courses as drawn, and where the first step is.</summary>
            public float Step, Course, FirstStep;
        }

        public class Report {
            /// <summary>Faces that kept their old UVs because they share vertices with other faces.</summary>
            public int Unfitted;
            public readonly List<Wall> Walls = new List<Wall>();
            public readonly List<Miss> Misses = new List<Miss>();
        }

        class Face {
            public int Piece;
            public SurfacePattern Pattern;
            public int Group;
            public Vector3 Normal;
            public readonly List<int> Corners = new List<int>();
            public bool SharesVertices;
            public Run Run;
        }

        // Faces of one plane and group that touch: one wall or floor.
        class Run {
            public SurfacePattern Pattern;
            public int Group;
            public Vector3 Normal, Across, Up;
            public float Depth;
            public readonly List<Face> Faces = new List<Face>();
            // The corners of all its triangles, in metres, in threes.
            public readonly List<Vector3> Points = new List<Vector3>();
            public Vector2 Min, Max;

            // Walls: level courses on an upright face.
            public bool IsWall;
            public float From, To;
            public int EndFrom = -1, EndTo = -1;     // -1 a free end or outer corner, +1 an inner corner
            public Run Left, Right;
            public int Steps;
            public bool Whole;
            public int Phase;
            public bool Done;
            // How the pattern was laid: where it is at the origin across and up, and its stretch.
            public Axis U, V;
            public Vector2 Origin;

            public float Alternation => Pattern.Alternates ? Pattern.Step.x : 0f;
        }

        public static Report Fit(IReadOnlyList<Piece> pieces, Vector3 runAxis) {
            var report = new Report();
            var points = new Vector3[pieces.Count][];
            var faces = new List<Face>();
            for (int p = 0; p < pieces.Count; p++) {
                Piece piece = pieces[p];
                points[p] = new Vector3[piece.Positions.Length];
                for (int i = 0; i < points[p].Length; i++) {
                    points[p][i] = piece.ToMetres.MultiplyPoint3x4(piece.Positions[i]);
                }
                var own = new List<Face>();
                foreach (Part part in piece.Parts) {
                    if (!part.Pattern.HasValue) {
                        continue;
                    }
                    if (part.Pattern.Value.Up == PatternUp.Mesh) {
                        KeepUvs(piece, part);
                    } else {
                        FindFaces(p, points[p], part, Handedness(piece), own);
                    }
                }

                report.Unfitted += LeaveShared(own);
                faces.AddRange(own);
            }

            List<Run> runs = JoinRuns(faces, points);
            foreach (Run run in runs) {
                Measure(run, runAxis);
            }
            var walls = runs.FindAll(r => r.IsWall);
            TrimHiddenEnds(walls);
            ConnectCorners(walls);
            CountSteps(walls);
            Interlock(walls);
            Dictionary<int, (float bottom, float stretch)> courses = Courses(walls);

            for (int r = 0; r < runs.Count; r++) {
                Run run = runs[r];
                Axis u, v;
                Vector2 origin;
                if (run.IsWall) {
                    (float bottom, float stretch) = courses[run.Group];
                    u = Along(run, Random((uint)r * 2u));
                    v = new Axis { Start = run.Pattern.Gap / 2f, Stretch = stretch };
                    origin = new Vector2(run.From, bottom);
                    Describe(run, u, v, bottom, pieces, points, report);
                } else {
                    Vector2 size = run.Max - run.Min;
                    SurfacePattern pattern = run.Pattern;
                    u = Across(pattern, size.x, Random((uint)r * 2u));
                    v = FitAxis(size.y, pattern.Step.y, pattern.Gap, pattern.Period.y, pattern.MaxStretch.y, pattern.CutUp,
                        pattern.TileSize.y, Random((uint)r * 2u + 1u));
                    origin = run.Min;
                }
                (run.U, run.V, run.Origin) = (u, v, origin);                Write(run, u, v, origin, pieces, points);
            }
            MakeSolid(faces, pieces, points);
            return report;
        }

        static float Handedness(Piece piece) => piece.ToMetres.determinant < 0f ? -1f : 1f;

        // The mesh's own UVs are metres: from them to tiles of the texture. Its tangents already follow them.
        static void KeepUvs(Piece piece, Part part) {
            Vector2 tile = part.Pattern.Value.TileSize;
            foreach (int vertex in new HashSet<int>(part.Triangles)) {
                piece.Uvs[vertex] = new Vector2(piece.Uvs[vertex].x / tile.x, piece.Uvs[vertex].y / tile.y);
            }
        }

        // A thin object of a solid material is one piece of it: the boards are laid on its broadest face, and every other
        // face of the object cuts through those same boards, so that what reaches an edge goes on round it.
        static void MakeSolid(List<Face> faces, IReadOnlyList<Piece> pieces, Vector3[][] points) {
            var broadest = new Dictionary<(int piece, int group), (Face face, float area)>();
            foreach (Face face in faces) {
                if (!face.Pattern.Solid || pieces[face.Piece].Solid == null) {
                    continue;
                }
                Vector3[] at = points[face.Piece];
                float area = 0f;
                for (int c = 0; c < face.Corners.Count; c += 3) {
                    Vector3 a = at[face.Corners[c]];
                    area += Vector3.Cross(at[face.Corners[c + 1]] - a, at[face.Corners[c + 2]] - a).magnitude;
                }
                var key = (face.Piece, face.Group);
                if (!broadest.TryGetValue(key, out (Face face, float area) best) || area > best.area * 1.001f) {
                    broadest[key] = (face, area);
                }
            }
            foreach (Face face in faces) {
                if (!broadest.TryGetValue((face.Piece, face.Group), out (Face face, float area) best)) {
                    continue;
                }
                Vector3[] at = points[face.Piece];
                Vector3 normal = best.face.Normal;
                float front = Vector3.Dot(at[best.face.Corners[0]], normal), back = front;
                // Further out than the broadest face counts too: in a mesh of several boards that face may look inwards.
                float furthest = front;
                foreach (Vector3 point in at) {
                    float along = Vector3.Dot(point, normal);
                    back = Mathf.Min(back, along);
                    furthest = Mathf.Max(furthest, along);
                }
                if (furthest - back > ThickestSolid) {
                    continue;
                }
                Run run = best.face.Run;
                foreach (int vertex in face.Corners) {
                    float x = Vector3.Dot(at[vertex], run.Across) - run.Origin.x;
                    float y = Vector3.Dot(at[vertex], run.Up) - run.Origin.y;
                    pieces[face.Piece].Solid[vertex] = new Vector3(run.U.Start + x / run.U.Stretch,
                        front - Vector3.Dot(at[vertex], normal), run.V.Start + y / run.V.Stretch);
                }
            }
        }

        static void Write(Run run, Axis u, Axis v, Vector2 origin, IReadOnlyList<Piece> pieces, Vector3[][] points) {
            foreach (Face face in run.Faces) {
                Piece piece = pieces[face.Piece];
                Vector3 tangent = piece.ToMetres.inverse.MultiplyVector(run.Across).normalized;
                float handedness = Handedness(piece);
                foreach (int vertex in face.Corners) {
                    float x = Vector3.Dot(points[face.Piece][vertex], run.Across) - origin.x;
                    float y = Vector3.Dot(points[face.Piece][vertex], run.Up) - origin.y;
                    var at = new Vector2(u.Start + x / u.Stretch, v.Start + y / v.Stretch);
                    piece.Uvs[vertex] = new Vector2(at.x / run.Pattern.TileSize.x, at.y / run.Pattern.TileSize.y);
                    // Until MakeSolid says otherwise, each face lies at the surface of boards of its own.
                    if (run.Pattern.Solid && piece.Solid != null) {
                        piece.Solid[vertex] = new Vector3(at.x, 0f, at.y);
                    }
                    // The shader makes the bitangent as cross(normal, tangent) * w, turned over for a mirrored object.
                    piece.Tangents[vertex] = new Vector4(tangent.x, tangent.y, tangent.z, -handedness);
                }
            }
        }

        // Triangles of one mesh that touch and lie in one plane make a face.
        static void FindFaces(int piece, Vector3[] points, Part part, float handedness, List<Face> faces) {
            int[] triangles = part.Triangles;
            int count = triangles.Length / 3;
            var normals = new Vector3[count];
            var parent = new int[count];
            var at = new Dictionary<Vector3Int, List<int>>();
            for (int t = 0; t < count; t++) {
                parent[t] = t;
                Vector3 a = points[triangles[t * 3]];
                Vector3 cross = Vector3.Cross(points[triangles[t * 3 + 1]] - a, points[triangles[t * 3 + 2]] - a);
                // Not Vector3.normalized: it gives zero for the cross product of a small triangle.
                float length = cross.magnitude;
                if (length < 1e-10f) {
                    continue;
                }
                normals[t] = cross * (handedness / length);
                for (int c = 0; c < 3; c++) {
                    Vector3Int key = Vector3Int.RoundToInt(points[triangles[t * 3 + c]] / Weld);
                    if (!at.TryGetValue(key, out List<int> there)) {
                        at.Add(key, there = new List<int>());
                    }
                    foreach (int u in there) {
                        if (Vector3.Dot(normals[t], normals[u]) > SamePlane
                            && Mathf.Abs(Vector3.Dot(normals[u], a - points[triangles[u * 3]])) < Weld) {
                            parent[Root(parent, t)] = Root(parent, u);
                        }
                    }
                    there.Add(t);
                }
            }
            var byRoot = new Dictionary<int, Face>();
            for (int t = 0; t < count; t++) {
                if (normals[t] == Vector3.zero) {
                    continue;
                }
                int root = Root(parent, t);
                if (!byRoot.TryGetValue(root, out Face face)) {
                    byRoot.Add(root, face = new Face {
                        Piece = piece, Pattern = part.Pattern.Value, Group = part.Group, Normal = normals[root],
                    });
                    faces.Add(face);
                }
                for (int c = 0; c < 3; c++) {
                    face.Corners.Add(triangles[t * 3 + c]);
                }
            }
        }

        // Takes out the faces that share vertices with another face of the same mesh, and returns how many.
        static int LeaveShared(List<Face> faces) {
            var owner = new Dictionary<int, Face>();
            foreach (Face face in faces) {
                foreach (int vertex in face.Corners) {
                    if (owner.TryGetValue(vertex, out Face other) && other != face) {
                        other.SharesVertices = face.SharesVertices = true;
                    } else {
                        owner[vertex] = face;
                    }
                }
            }
            return faces.RemoveAll(f => f.SharesVertices);
        }

        static int Root(int[] parent, int i) {
            while (parent[i] != i) {
                i = parent[i] = parent[parent[i]];
            }
            return i;
        }

        static List<Run> JoinRuns(List<Face> faces, Vector3[][] points) {
            var parent = new int[faces.Count];
            var bounds = new (Vector2 min, Vector2 max)[faces.Count];
            for (int f = 0; f < faces.Count; f++) {
                parent[f] = f;
                Face face = faces[f];
                // Axes of the plane that depend on its normal alone, level and upright on a wall.
                Vector3 n = face.Normal;
                Vector3 up = Mathf.Abs(n.y) < Flat ? (Vector3.up - n * n.y).normalized : Vector3.forward;
                Vector3 across = Vector3.Cross(n, up).normalized;
                var min = new Vector2(float.MaxValue, float.MaxValue);
                var max = -min;
                foreach (int vertex in face.Corners) {
                    var p = new Vector2(Vector3.Dot(points[face.Piece][vertex], across), Vector3.Dot(points[face.Piece][vertex], up));
                    min = Vector2.Min(min, p);
                    max = Vector2.Max(max, p);
                }
                bounds[f] = (min, max);
                for (int o = 0; o < f; o++) {
                    Face other = faces[o];
                    if (other.Group != face.Group || Vector3.Dot(n, other.Normal) < SamePlane
                        || Mathf.Abs(Vector3.Dot(other.Normal, points[face.Piece][face.Corners[0]]
                            - points[other.Piece][other.Corners[0]])) > Near) {
                        continue;
                    }
                    // Touching along some length, not only at a corner.
                    float x = Mathf.Min(max.x, bounds[o].max.x) - Mathf.Max(min.x, bounds[o].min.x);
                    float y = Mathf.Min(max.y, bounds[o].max.y) - Mathf.Max(min.y, bounds[o].min.y);
                    if (x > -Near && y > -Near && Mathf.Max(x, y) > Near) {
                        parent[Root(parent, f)] = Root(parent, o);
                    }
                }
            }
            var runs = new List<Run>();
            var byRoot = new Dictionary<int, Run>();
            for (int f = 0; f < faces.Count; f++) {
                Face face = faces[f];
                int root = Root(parent, f);
                if (!byRoot.TryGetValue(root, out Run run)) {
                    byRoot.Add(root, run = new Run { Pattern = face.Pattern, Group = face.Group, Normal = face.Normal });
                    runs.Add(run);
                }
                run.Faces.Add(face);
                face.Run = run;
                foreach (int vertex in face.Corners) {
                    run.Points.Add(points[face.Piece][vertex]);
                }
            }
            return runs;
        }

        // The run's directions, plane and extent.
        static void Measure(Run run, Vector3 runAxis) {
            Directions(run, runAxis);
            run.Depth = Vector3.Dot(run.Points[0], run.Normal);
            run.Min = new Vector2(float.MaxValue, float.MaxValue);
            run.Max = -run.Min;
            foreach (Vector3 point in run.Points) {
                var p = new Vector2(Vector3.Dot(point, run.Across), Vector3.Dot(point, run.Up));
                run.Min = Vector2.Min(run.Min, p);
                run.Max = Vector2.Max(run.Max, p);
            }
            run.IsWall = run.Pattern.Up == PatternUp.Level && run.Pattern.Step.x > 0f && run.Pattern.Step.y > 0f
                && Mathf.Abs(run.Normal.y) < 0.1f && run.Up.y > 0.99f;
            run.From = run.Min.x;
            run.To = run.Max.x;
        }

        /// <summary>The run's directions of the texture's U and V, unit vectors in its plane.</summary>
        static void Directions(Run run, Vector3 runAxis) {
            Vector3 n = run.Normal;
            bool level = run.Pattern.Up == PatternUp.Level;
            Vector3 along = runAxis - n * Vector3.Dot(runAxis, n);
            if (runAxis != Vector3.zero && along.magnitude > 0.2f * runAxis.magnitude) {
                along.Normalize();
            } else if (level && Mathf.Abs(n.y) < Flat) {
                run.Up = (Vector3.up - n * n.y).normalized;
                run.Across = Vector3.Cross(n, run.Up).normalized;
                return;
            } else {
                along = LongestSide(run);
            }
            if (level) {
                // Courses run along it, the right way up.
                run.Across = along;
                run.Up = Vector3.Cross(along, n).normalized;
                if (run.Up.y < -0.01f) {
                    run.Across = -run.Across;
                    run.Up = -run.Up;
                }
            } else {
                run.Up = along;
                run.Across = Vector3.Cross(n, along).normalized;
            }
        }

        // The longer side of the smallest rectangle round the run that has a side along one of its edges.
        static Vector3 LongestSide(Run run) {
            Vector3 best = Vector3.right;
            float bestArea = float.MaxValue, bestScore = 0f;
            for (int c = 0; c < run.Points.Count; c++) {
                int next = c % 3 == 2 ? c - 2 : c + 1;
                Vector3 edge = run.Points[next] - run.Points[c];
                edge -= run.Normal * Vector3.Dot(edge, run.Normal);
                if (edge.magnitude < Weld) {
                    continue;
                }
                Vector3 a = edge.normalized;
                Vector3 b = Vector3.Cross(run.Normal, a).normalized;
                float lengthA = Extent(run.Points, a), lengthB = Extent(run.Points, b);
                Vector3 longest = lengthA >= lengthB - Weld ? a : b;
                float area = lengthA * lengthB;
                // A square has two: prefer the one nearest X, then Z.
                float score = Mathf.Abs(longest.x) + Mathf.Abs(longest.z) * 0.5f + Mathf.Abs(longest.y) * 0.25f;
                if (area < bestArea * 0.999f || (area <= bestArea * 1.001f && score > bestScore + 0.001f)) {
                    bestArea = Mathf.Min(area, bestArea);
                    bestScore = score;
                    best = longest;
                }
            }
            // One of the two ways along it, always the same: upwards, else towards +X, else towards +Z.
            float sign = Mathf.Abs(best.y) > 0.01f ? best.y : Mathf.Abs(best.x) > 0.01f ? best.x : best.z;
            return sign < 0f ? -best : best;
        }

        static float Extent(List<Vector3> points, Vector3 direction) {
            float min = float.MaxValue, max = float.MinValue;
            foreach (Vector3 point in points) {
                float d = Vector3.Dot(point, direction);
                min = Mathf.Min(min, d);
                max = Mathf.Max(max, d);
            }
            return max - min;
        }

        // A run's pattern across. Where boards run, a face a little wider than one shows one, widened: a post or a beam is
        // one piece of wood, not two slivers with a joint between them.
        static Axis Across(SurfacePattern pattern, float length, float random) {
            Axis axis = FitAxis(length, pattern.Step.x, pattern.Gap, pattern.Period.x, pattern.MaxStretch.x, pattern.CutAcross,
                pattern.TileSize.x, random);
            float piece = pattern.Step.x - pattern.Gap;
            if (pattern.Up == PatternUp.AlongLongest && pattern.Step.x > 0f && length > piece
                && length < 1.5f * pattern.Step.x) {
                float shift = Mathf.Floor(random * Mathf.Round(pattern.TileSize.x / pattern.Period.x)) * pattern.Period.x;
                axis = new Axis { Start = shift + pattern.Gap / 2f, Stretch = length / piece };
            }
            return axis;
        }

        /// <summary>Where along the pattern a face starts, in metres, and how much the pattern is stretched on it.</summary>
        public struct Axis {
            public float Start;
            public float Stretch;
        }

        /// <summary>Fits one axis of a face of a length: a distance x from its start shows the pattern at Start + x / Stretch.</summary>
        public static Axis FitAxis(float length, float step, float gap, float period, float maxStretch, CutRule cut,
            float tile, float random) {
            // A random place that does not change what is at a face's start.
            float shift = period > 0f ? Mathf.Floor(random * Mathf.Round(tile / period)) * period : 0f;
            if (cut == CutRule.Free || step <= 0f) {
                return new Axis { Start = period > 0f ? shift + gap / 2f : random * tile, Stretch = 1f };
            }
            // n steps are n pieces and n - 1 joints: from half a joint into a step to half a joint before one.
            int steps = Mathf.RoundToInt((length + gap) / step);
            if (steps >= 1) {
                float stretch = length / (steps * step - gap);
                if (Mathf.Abs(stretch - 1f) <= maxStretch) {
                    return new Axis { Start = shift + gap / 2f, Stretch = stretch };
                }
            }
            if (cut == CutRule.AtEnd) {
                return new Axis { Start = shift + gap / 2f, Stretch = 1f };
            }
            return new Axis { Start = shift + CutStart(length, step, gap), Stretch = 1f };
        }

        // Where the pattern is at the start of a length laid out as a cut piece, a joint, whole steps, a joint and a cut
        // piece of the same size.
        static float CutStart(float length, float step, float gap) {
            // Narrower than a piece: the middle of one, with no joint across it.
            if (length <= step - gap) {
                return (step - length) / 2f;
            }
            int whole = Mathf.Max(0, Mathf.FloorToInt((length - gap) / step));
            float end = (length - whole * step - gap) / 2f;
            if (end < step / 4f && whole > 0) {
                whole--;
                end += step / 2f;
            }
            return -gap / 2f - end;
        }

        // 0 to 1, the same on every machine.
        static float Random(uint x) {
            x = x * 747796405u + 2891336453u;
            x = ((x >> (int)((x >> 28) + 4)) ^ x) * 277803737u;
            return ((x >> 22) ^ x) / 4294967296f;
        }
    }
}
