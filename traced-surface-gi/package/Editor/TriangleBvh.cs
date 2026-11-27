using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.TracedGi.Editor {
    /// <summary>
    /// A bounding volume hierarchy over world-space triangles, for the build's rays (on the CPU until step 2 of the plan
    /// brings tracing to the GPU): the closest hit along a ray, and whether it struck the triangle's back. Plain C# and
    /// read-only once built, so many threads can trace at once.
    /// </summary>
    sealed class TriangleBvh {
        public struct Hit {
            public int Triangle;
            public float T;
            /// <summary>Barycentric weights of the triangle's second and third vertices at the hit.</summary>
            public float U;
            public float V;
            /// <summary>The ray struck the side the triangle's normal points away from (Unity winds front faces clockwise).</summary>
            public bool BackFace;
        }

        struct Node {
            public Vector3 Min;
            public Vector3 Max;
            // A leaf has Count > 0 and its triangles at _order[Start .. Start + Count); an inner node has Count 0, its
            // first child right after it and its second at Start.
            public int Start;
            public int Count;
        }

        const int LeafSize = 4;
        const int StackSize = 64;

        readonly Vector3[] _v0;
        readonly Vector3[] _e1;
        readonly Vector3[] _e2;
        readonly int[] _order;
        readonly List<Node> _nodes = new List<Node>();

        /// <summary>A hierarchy over the triangles of <paramref name="indices"/> (three per triangle) into <paramref name="vertices"/>.</summary>
        public TriangleBvh(IReadOnlyList<Vector3> vertices, IReadOnlyList<int> indices) {
            int count = indices.Count / 3;
            TriangleCount = count;
            _v0 = new Vector3[count];
            _e1 = new Vector3[count];
            _e2 = new Vector3[count];
            var centroids = new Vector3[count];
            var min = new Vector3[count];
            var max = new Vector3[count];
            _order = new int[count];
            for (int t = 0; t < count; t++) {
                Vector3 a = vertices[indices[t * 3]];
                Vector3 b = vertices[indices[t * 3 + 1]];
                Vector3 c = vertices[indices[t * 3 + 2]];
                _v0[t] = a;
                _e1[t] = b - a;
                _e2[t] = c - a;
                centroids[t] = (a + b + c) / 3f;
                min[t] = Vector3.Min(a, Vector3.Min(b, c));
                max[t] = Vector3.Max(a, Vector3.Max(b, c));
                _order[t] = t;
            }
            if (count > 0) {
                Build(0, count, centroids, min, max);
            }
            _nodeArray = _nodes.ToArray();
        }

        readonly Node[] _nodeArray;

        public int TriangleCount { get; }

        int Build(int start, int end, Vector3[] centroids, Vector3[] min, Vector3[] max) {
            var node = new Node { Min = Vector3.positiveInfinity, Max = Vector3.negativeInfinity };
            Vector3 centroidMin = Vector3.positiveInfinity;
            Vector3 centroidMax = Vector3.negativeInfinity;
            for (int i = start; i < end; i++) {
                int t = _order[i];
                node.Min = Vector3.Min(node.Min, min[t]);
                node.Max = Vector3.Max(node.Max, max[t]);
                centroidMin = Vector3.Min(centroidMin, centroids[t]);
                centroidMax = Vector3.Max(centroidMax, centroids[t]);
            }
            int index = _nodes.Count;
            _nodes.Add(node);
            if (end - start <= LeafSize) {
                node.Start = start;
                node.Count = end - start;
                _nodes[index] = node;
                return index;
            }
            // Split at the median along the widest axis of the centroids.
            Vector3 extent = centroidMax - centroidMin;
            int axis = extent.x >= extent.y && extent.x >= extent.z ? 0 : extent.y >= extent.z ? 1 : 2;
            Array.Sort(_order, start, end - start, Comparer<int>.Create((a, b) => centroids[a][axis].CompareTo(centroids[b][axis])));
            int middle = (start + end) / 2;
            Build(start, middle, centroids, min, max);
            node.Start = Build(middle, end, centroids, min, max);
            node.Count = 0;
            _nodes[index] = node;
            return index;
        }

        /// <summary>The closest triangle the ray hits between <paramref name="tMin"/> and <paramref name="tMax"/>.</summary>
        public bool Trace(Vector3 origin, Vector3 direction, float tMin, float tMax, out Hit hit) {
            hit = default;
            hit.Triangle = -1;
            if (_nodes.Count == 0) {
                return false;
            }
            var inverse = new Vector3(1f / NonZero(direction.x), 1f / NonZero(direction.y), 1f / NonZero(direction.z));
            float best = tMax;
            Span<int> stack = stackalloc int[StackSize];
            int depth = 0;
            stack[depth++] = 0;
            while (depth > 0) {
                int nodeIndex = stack[--depth];
                Node node = _nodeArray[nodeIndex];
                if (!Slab(node.Min, node.Max, origin, inverse, tMin, best)) {
                    continue;
                }
                if (node.Count > 0) {
                    for (int i = node.Start; i < node.Start + node.Count; i++) {
                        int t = _order[i];
                        if (Intersect(t, origin, direction, tMin, best, out float distance, out float u, out float v, out bool back)) {
                            best = distance;
                            hit.Triangle = t;
                            hit.T = distance;
                            hit.U = u;
                            hit.V = v;
                            hit.BackFace = back;
                        }
                    }
                    continue;
                }
                if (depth + 2 > StackSize) {
                    throw new InvalidOperationException("The build's hierarchy is deeper than its traversal stack.");
                }
                // The first child sits right after its parent, the second at Start.
                stack[depth++] = node.Start;
                stack[depth++] = nodeIndex + 1;
            }
            return hit.Triangle >= 0;
        }

        bool Intersect(int t, Vector3 origin, Vector3 direction, float tMin, float tMax, out float distance, out float u, out float v, out bool back) {
            distance = 0f;
            u = 0f;
            v = 0f;
            back = false;
            Vector3 e1 = _e1[t];
            Vector3 e2 = _e2[t];
            Vector3 p = Vector3.Cross(direction, e2);
            float det = Vector3.Dot(e1, p);
            if (Mathf.Abs(det) < 1e-12f) {
                return false;
            }
            float inverseDet = 1f / det;
            Vector3 s = origin - _v0[t];
            u = Vector3.Dot(s, p) * inverseDet;
            if (u < 0f || u > 1f) {
                return false;
            }
            Vector3 q = Vector3.Cross(s, e1);
            v = Vector3.Dot(direction, q) * inverseDet;
            if (v < 0f || u + v > 1f) {
                return false;
            }
            distance = Vector3.Dot(e2, q) * inverseDet;
            if (distance <= tMin || distance >= tMax) {
                return false;
            }
            // cross(e1, e2) is the front's normal for Unity's clockwise winding; det = -dot(direction, normal).
            back = det < 0f;
            return true;
        }

        static bool Slab(Vector3 min, Vector3 max, Vector3 origin, Vector3 inverse, float tMin, float tMax) {
            float tx1 = (min.x - origin.x) * inverse.x, tx2 = (max.x - origin.x) * inverse.x;
            float ty1 = (min.y - origin.y) * inverse.y, ty2 = (max.y - origin.y) * inverse.y;
            float tz1 = (min.z - origin.z) * inverse.z, tz2 = (max.z - origin.z) * inverse.z;
            float near = Mathf.Max(Mathf.Max(Mathf.Min(tx1, tx2), Mathf.Min(ty1, ty2)), Mathf.Max(Mathf.Min(tz1, tz2), tMin));
            float far = Mathf.Min(Mathf.Min(Mathf.Max(tx1, tx2), Mathf.Max(ty1, ty2)), Mathf.Min(Mathf.Max(tz1, tz2), tMax));
            return near <= far;
        }

        static float NonZero(float value) => Mathf.Abs(value) < 1e-12f ? (value < 0f ? -1e-12f : 1e-12f) : value;
    }
}
