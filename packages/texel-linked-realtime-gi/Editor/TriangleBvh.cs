using System;
using System.Collections.Generic;
using Unity.Burst;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// A bounding volume hierarchy over world-space triangles, for the bake's rays: the closest hit along a ray, and
    /// whether it struck the triangle's back. Plain C# and read-only once built, so many threads can trace at once.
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

        internal struct Node {
            public Vector3 Min;
            public Vector3 Max;
            // A leaf has Count > 0 and its triangles at _order[Start .. Start + Count); an inner node has Count 0, its
            // first child right after it and its second at Start.
            public int Start;
            public int Count;
        }

        const int LeafSize = 4;
        const int Bins = 16;
        // Below this depth the splits are at the median, so that no tree outgrows the traversal stack.
        const int MedianDepth = 32;
        internal const int StackSize = 64;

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
                Build(0, count, 0, centroids, min, max);
            }
            _nodeArray = _nodes.ToArray();
        }

        readonly Node[] _nodeArray;

        public int TriangleCount { get; }

        int Build(int start, int end, int depth, Vector3[] centroids, Vector3[] min, Vector3[] max) {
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
            Vector3 extent = centroidMax - centroidMin;
            int middle = depth < MedianDepth ? SplitByArea(start, end, centroidMin, extent, centroids, min, max) : start;
            if (middle == start || middle == end) {
                // Split at the median along the widest axis of the centroids.
                int axis = extent.x >= extent.y && extent.x >= extent.z ? 0 : extent.y >= extent.z ? 1 : 2;
                Array.Sort(_order, start, end - start, Comparer<int>.Create((a, b) => centroids[a][axis].CompareTo(centroids[b][axis])));
                middle = (start + end) / 2;
            }
            Build(start, middle, depth + 1, centroids, min, max);
            node.Start = Build(middle, end, depth + 1, centroids, min, max);
            node.Count = 0;
            _nodes[index] = node;
            return index;
        }

        // Partitions the triangles where a ray is expected to test the fewest: each side's box area times its triangles,
        // over bins of the centroids along each axis (the surface area heuristic). Returns where the second side starts,
        // or start where the centroids leave nothing to split.
        int SplitByArea(int start, int end, Vector3 centroidMin, Vector3 extent, Vector3[] centroids, Vector3[] min, Vector3[] max) {
            var binMin = new Vector3[Bins];
            var binMax = new Vector3[Bins];
            var binCount = new int[Bins];
            var afterArea = new float[Bins];
            float bestCost = float.PositiveInfinity;
            int bestAxis = -1, bestBin = 0;
            for (int axis = 0; axis < 3; axis++) {
                if (extent[axis] <= 1e-6f) {
                    continue;
                }
                float scale = Bins / extent[axis];
                for (int b = 0; b < Bins; b++) {
                    binMin[b] = Vector3.positiveInfinity;
                    binMax[b] = Vector3.negativeInfinity;
                    binCount[b] = 0;
                }
                for (int i = start; i < end; i++) {
                    int t = _order[i];
                    int b = Math.Min(Bins - 1, (int)((centroids[t][axis] - centroidMin[axis]) * scale));
                    binMin[b] = Vector3.Min(binMin[b], min[t]);
                    binMax[b] = Vector3.Max(binMax[b], max[t]);
                    binCount[b]++;
                }
                Vector3 low = Vector3.positiveInfinity, high = Vector3.negativeInfinity;
                for (int b = Bins - 1; b > 0; b--) {
                    low = Vector3.Min(low, binMin[b]);
                    high = Vector3.Max(high, binMax[b]);
                    afterArea[b] = Area(low, high);
                }
                low = Vector3.positiveInfinity;
                high = Vector3.negativeInfinity;
                int before = 0;
                for (int b = 1; b < Bins; b++) {
                    low = Vector3.Min(low, binMin[b - 1]);
                    high = Vector3.Max(high, binMax[b - 1]);
                    before += binCount[b - 1];
                    int after = end - start - before;
                    if (before == 0 || after == 0) {
                        continue;
                    }
                    float cost = Area(low, high) * before + afterArea[b] * after;
                    if (cost < bestCost) {
                        bestCost = cost;
                        bestAxis = axis;
                        bestBin = b;
                    }
                }
            }
            if (bestAxis < 0) {
                return start;
            }
            float binScale = Bins / extent[bestAxis];
            int middle = start;
            for (int i = start; i < end; i++) {
                int t = _order[i];
                if (Math.Min(Bins - 1, (int)((centroids[t][bestAxis] - centroidMin[bestAxis]) * binScale)) < bestBin) {
                    _order[i] = _order[middle];
                    _order[middle++] = t;
                }
            }
            return middle;
        }

        static float Area(Vector3 min, Vector3 max) {
            Vector3 size = Vector3.Max(max - min, Vector3.zero);
            return size.x * size.y + size.y * size.z + size.z * size.x;
        }

        /// <summary>The closest triangle the ray hits between <paramref name="tMin"/> and <paramref name="tMax"/>.</summary>
        public unsafe bool Trace(Vector3 origin, Vector3 direction, float tMin, float tMax, out Hit hit) {
            hit = default;
            hit.Triangle = -1;
            if (_nodeArray.Length == 0) {
                return false;
            }
            int found;
            fixed (Node* nodes = _nodeArray)
            fixed (int* order = _order)
            fixed (Vector3* v0 = _v0, e1 = _e1, e2 = _e2)
            fixed (Hit* result = &hit) {
                var tree = new Tree { Nodes = nodes, Order = order, V0 = v0, E1 = e1, E2 = e2 };
                found = TriangleBvhTrace.Nearest(&tree, &origin, &direction, tMin, tMax, result);
            }
            if (found < 0) {
                throw new InvalidOperationException("The bake's hierarchy is deeper than its traversal stack.");
            }
            return found > 0;
        }

        /// <summary>The tree's arrays, for the tracing that Burst compiles.</summary>
        internal unsafe struct Tree {
            public Node* Nodes;
            public int* Order;
            public Vector3* V0;
            public Vector3* E1;
            public Vector3* E2;
        }
    }

    /// <summary>
    /// The tracing of <see cref="TriangleBvh.Trace"/>, compiled by Burst: a bake traces tens of millions of rays on the CPU, several times
    /// slower in the Editor's Debug code mode.
    /// </summary>
    [BurstCompile]
    static unsafe class TriangleBvhTrace {
        /// <summary>1 with the nearest hit, 0 for none, -1 when the tree is deeper than the stack.</summary>
        [BurstCompile(CompileSynchronously = true)]
        public static int Nearest(TriangleBvh.Tree* tree, Vector3* from, Vector3* along, float tMin, float tMax, TriangleBvh.Hit* result) {
            Vector3 origin = *from, direction = *along;
            TriangleBvh.Hit hit = *result;
            TriangleBvh.Node* nodes = tree->Nodes;
            var inverse = new Vector3(1f / NonZero(direction.x), 1f / NonZero(direction.y), 1f / NonZero(direction.z));
            float best = tMax;
            // The nodes still to visit, each with where the ray enters its box: the nearer child is taken first, and a
            // node entered beyond the hit found by then is passed over.
            int* stack = stackalloc int[TriangleBvh.StackSize];
            float* entries = stackalloc float[TriangleBvh.StackSize];
            int depth = 0;
            if (!Slab(in nodes[0], origin, inverse, tMin, best, out float rootEntry)) {
                return 0;
            }
            stack[depth] = 0;
            entries[depth++] = rootEntry;
            while (depth > 0) {
                int nodeIndex = stack[--depth];
                if (entries[depth] > best) {
                    continue;
                }
                ref TriangleBvh.Node node = ref nodes[nodeIndex];
                if (node.Count > 0) {
                    for (int i = node.Start; i < node.Start + node.Count; i++) {
                        int t = tree->Order[i];
                        if (Intersect(tree, t, origin, direction, tMin, best, out float distance, out float u, out float v, out bool back)) {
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
                if (depth + 2 > TriangleBvh.StackSize) {
                    return -1;
                }
                // The first child sits right after its parent, the second at Start.
                int first = nodeIndex + 1, second = node.Start;
                bool hitFirst = Slab(in nodes[first], origin, inverse, tMin, best, out float firstEntry);
                bool hitSecond = Slab(in nodes[second], origin, inverse, tMin, best, out float secondEntry);
                if (hitFirst && hitSecond && secondEntry < firstEntry) {
                    (first, second) = (second, first);
                    (firstEntry, secondEntry) = (secondEntry, firstEntry);
                }
                if (hitSecond) {
                    stack[depth] = second;
                    entries[depth++] = secondEntry;
                }
                if (hitFirst) {
                    stack[depth] = first;
                    entries[depth++] = firstEntry;
                }
            }
            *result = hit;
            return hit.Triangle >= 0 ? 1 : 0;
        }

        // Moller-Trumbore.
        static bool Intersect(TriangleBvh.Tree* tree, int t, Vector3 origin, Vector3 direction, float tMin, float tMax, out float distance, out float u, out float v, out bool back) {
            distance = 0f;
            u = 0f;
            v = 0f;
            back = false;
            ref Vector3 e1 = ref tree->E1[t];
            ref Vector3 e2 = ref tree->E2[t];
            float px = direction.y * e2.z - direction.z * e2.y;
            float py = direction.z * e2.x - direction.x * e2.z;
            float pz = direction.x * e2.y - direction.y * e2.x;
            float det = e1.x * px + e1.y * py + e1.z * pz;
            if (det < 1e-12f && det > -1e-12f) {
                return false;
            }
            float inverseDet = 1f / det;
            ref Vector3 v0 = ref tree->V0[t];
            float sx = origin.x - v0.x, sy = origin.y - v0.y, sz = origin.z - v0.z;
            u = (sx * px + sy * py + sz * pz) * inverseDet;
            if (u < 0f || u > 1f) {
                return false;
            }
            float qx = sy * e1.z - sz * e1.y;
            float qy = sz * e1.x - sx * e1.z;
            float qz = sx * e1.y - sy * e1.x;
            v = (direction.x * qx + direction.y * qy + direction.z * qz) * inverseDet;
            if (v < 0f || u + v > 1f) {
                return false;
            }
            distance = (e2.x * qx + e2.y * qy + e2.z * qz) * inverseDet;
            if (distance <= tMin || distance >= tMax) {
                return false;
            }
            // cross(e1, e2) is the front's normal for Unity's clockwise winding; det = -dot(direction, normal).
            back = det < 0f;
            return true;
        }

        static bool Slab(in TriangleBvh.Node node, Vector3 origin, Vector3 inverse, float tMin, float tMax, out float entry) {
            float a = (node.Min.x - origin.x) * inverse.x, b = (node.Max.x - origin.x) * inverse.x;
            float near = a < b ? a : b, far = a < b ? b : a;
            a = (node.Min.y - origin.y) * inverse.y;
            b = (node.Max.y - origin.y) * inverse.y;
            float low = a < b ? a : b, high = a < b ? b : a;
            near = near > low ? near : low;
            far = far < high ? far : high;
            a = (node.Min.z - origin.z) * inverse.z;
            b = (node.Max.z - origin.z) * inverse.z;
            low = a < b ? a : b;
            high = a < b ? b : a;
            near = near > low ? near : low;
            far = far < high ? far : high;
            entry = near > tMin ? near : tMin;
            return entry <= (far < tMax ? far : tMax);
        }

        static float NonZero(float value) => Mathf.Abs(value) < 1e-12f ? (value < 0f ? -1e-12f : 1e-12f) : value;
    }
}
