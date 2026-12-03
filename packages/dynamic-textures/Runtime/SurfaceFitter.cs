using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.DynamicTextures {
    /// <summary>
    /// Lays patterns on a mesh: finds its flat faces and writes their UVs and tangents so that each pattern is at true
    /// size and starts at the face's edges (Docs/dynamic-textures/design.md, Fitting). Each face is fitted by itself.
    /// No GPU and no scene.
    /// </summary>
    static class SurfaceFitter {
        // Positions closer than this, in metres, are one place, and a triangle this far off a face's plane is not in it.
        const float Weld = 0.001f;
        const float SamePlane = 0.999f;
        // A face is a floor or a ceiling when its normal is this close to straight up or down.
        const float Flat = 0.99f;

        /// <summary>One submesh's triangles and the pattern to lay on them; no pattern leaves them as they are.</summary>
        public struct Part {
            public int[] Triangles;
            public SurfacePattern? Pattern;
        }

        class Face {
            public SurfacePattern Pattern;
            public Vector3 Normal;
            public readonly List<int> Corners = new List<int>();
            public bool SharesVertices;
        }

        /// <summary>
        /// Writes <paramref name="uvs"/> and <paramref name="tangents"/> for the vertices of the faces that have a
        /// pattern, and returns how many faces could not be fitted because they share vertices with another face.
        /// </summary>
        /// <param name="toMetres">The renderer's rotation and scale: object space to metres, up being +Y.</param>
        /// <param name="runAxis">The direction, in the same metres, that courses or boards run; zero for automatic.</param>
        public static int Fit(Vector3[] positions, IReadOnlyList<Part> parts, Matrix4x4 toMetres, Vector3 runAxis,
            Vector2[] uvs, Vector4[] tangents) {
            var points = new Vector3[positions.Length];
            for (int i = 0; i < points.Length; i++) {
                points[i] = toMetres.MultiplyVector(positions[i]);
            }
            float handedness = toMetres.determinant < 0f ? -1f : 1f;
            Matrix4x4 toObject = toMetres.inverse;

            var faces = new List<Face>();
            foreach (Part part in parts) {
                if (part.Pattern.HasValue) {
                    FindFaces(points, part.Triangles, part.Pattern.Value, handedness, faces);
                }
            }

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

            int unfitted = 0;
            for (int f = 0; f < faces.Count; f++) {
                if (faces[f].SharesVertices) {
                    unfitted++;
                    continue;
                }
                FitFace(faces[f], (uint)f, points, toObject, handedness, runAxis, uvs, tangents);
            }
            return unfitted;
        }

        // Triangles that touch and lie in one plane make a face.
        static void FindFaces(Vector3[] points, int[] triangles, SurfacePattern pattern, float handedness, List<Face> faces) {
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
                    byRoot.Add(root, face = new Face { Pattern = pattern, Normal = normals[root] });
                    faces.Add(face);
                }
                for (int c = 0; c < 3; c++) {
                    face.Corners.Add(triangles[t * 3 + c]);
                }
            }
        }

        static int Root(int[] parent, int i) {
            while (parent[i] != i) {
                i = parent[i] = parent[parent[i]];
            }
            return i;
        }

        static void FitFace(Face face, uint index, Vector3[] points, Matrix4x4 toObject, float handedness, Vector3 runAxis,
            Vector2[] uvs, Vector4[] tangents) {
            SurfacePattern pattern = face.Pattern;
            Directions(face, points, runAxis, out Vector3 across, out Vector3 up);
            var min = new Vector2(float.MaxValue, float.MaxValue);
            var max = -min;
            foreach (int vertex in face.Corners) {
                var p = new Vector2(Vector3.Dot(points[vertex], across), Vector3.Dot(points[vertex], up));
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            Vector2 size = max - min;
            Axis u = FitAxis(size.x, pattern.Step.x, pattern.Gap, pattern.Period.x, pattern.MaxStretch.x, pattern.CutAcross,
                pattern.TileSize.x, Random(index * 2u));
            Axis v = FitAxis(size.y, pattern.Step.y, pattern.Gap, pattern.Period.y, pattern.MaxStretch.y, pattern.CutUp,
                pattern.TileSize.y, Random(index * 2u + 1u));

            Vector3 tangent = toObject.MultiplyVector(across).normalized;
            foreach (int vertex in face.Corners) {
                float x = Vector3.Dot(points[vertex], across) - min.x;
                float y = Vector3.Dot(points[vertex], up) - min.y;
                uvs[vertex] = new Vector2((u.Start + x / u.Stretch) / pattern.TileSize.x,
                    (v.Start + y / v.Stretch) / pattern.TileSize.y);
                // The shader makes the bitangent as cross(normal, tangent) * w, turned over for a mirrored object.
                tangents[vertex] = new Vector4(tangent.x, tangent.y, tangent.z, -handedness);
            }
        }

        /// <summary>The face's directions of the texture's U and V, unit vectors in its plane.</summary>
        static void Directions(Face face, Vector3[] points, Vector3 runAxis, out Vector3 across, out Vector3 up) {
            Vector3 n = face.Normal;
            bool level = face.Pattern.Up == PatternUp.Level;
            Vector3 run = runAxis - n * Vector3.Dot(runAxis, n);
            if (runAxis != Vector3.zero && run.magnitude > 0.2f * runAxis.magnitude) {
                run.Normalize();
            } else if (level && Mathf.Abs(n.y) < Flat) {
                up = (Vector3.up - n * n.y).normalized;
                across = Vector3.Cross(n, up).normalized;
                return;
            } else {
                run = LongestSide(face, points);
            }
            if (level) {
                // Courses run along it, the right way up.
                across = run;
                up = Vector3.Cross(across, n).normalized;
                if (up.y < -0.01f) {
                    across = -across;
                    up = -up;
                }
            } else {
                up = run;
                across = Vector3.Cross(n, up).normalized;
            }
        }

        // The longer side of the smallest rectangle round the face that has a side along one of its edges.
        static Vector3 LongestSide(Face face, Vector3[] points) {
            Vector3 best = Vector3.right;
            float bestArea = float.MaxValue, bestScore = 0f;
            for (int c = 0; c < face.Corners.Count; c++) {
                int next = c % 3 == 2 ? c - 2 : c + 1;
                Vector3 edge = points[face.Corners[next]] - points[face.Corners[c]];
                edge -= face.Normal * Vector3.Dot(edge, face.Normal);
                if (edge.magnitude < Weld) {
                    continue;
                }
                Vector3 a = edge.normalized;
                Vector3 b = Vector3.Cross(face.Normal, a).normalized;
                float lengthA = Extent(face, points, a), lengthB = Extent(face, points, b);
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

        static float Extent(Face face, Vector3[] points, Vector3 direction) {
            float min = float.MaxValue, max = float.MinValue;
            foreach (int vertex in face.Corners) {
                float d = Vector3.Dot(points[vertex], direction);
                min = Mathf.Min(min, d);
                max = Mathf.Max(max, d);
            }
            return max - min;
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
            // A cut piece, a joint, whole steps, a joint and a cut piece of the same size.
            int whole = Mathf.Max(0, Mathf.FloorToInt((length - gap) / step));
            float end = (length - whole * step - gap) / 2f;
            if (end < step / 4f && whole > 0) {
                whole--;
                end += step / 2f;
            }
            return new Axis { Start = shift - gap / 2f - end, Stretch = 1f };
        }

        // 0 to 1, the same on every machine.
        static float Random(uint x) {
            x = x * 747796405u + 2891336453u;
            x = ((x >> (int)((x >> 28) + 4)) ^ x) * 277803737u;
            return ((x >> 22) ^ x) / 4294967296f;
        }
    }
}
