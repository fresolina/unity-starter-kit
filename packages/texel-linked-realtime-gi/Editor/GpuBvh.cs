using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// The bounding volume hierarchy the GPU traces (from Baked GI's bake; Docs/texel-linked-realtime-gi/design.md, Rays): binary, split by a binned
    /// surface area heuristic, its nodes in depth-first order with a skip link each, so a ray walks it without a stack
    /// (a per-thread stack spills to memory on Adreno). A node's skip link is the next node after its subtree: where a
    /// ray goes when it misses the node's box, or after testing a leaf. Mirrors Editor/Resources/TexelLinkedGi/TexelLinkedGiTrace.compute.
    /// </summary>
    static class GpuBvh {
        const int Bins = 12;
        const int MaxLeafSize = 4;
        const float TraversalCost = 1f;
        const float TriangleCost = 1f;

        sealed class Node {
            public Bounds Box;
            public int Start;
            public int Count;
            public Node Left;
            public Node Right;
            public int Size = 1;
        }

        /// <summary>
        /// Builds the hierarchy over <paramref name="indices"/> (three per triangle) into <paramref name="vertices"/>.
        /// Returns per node two uint4 (the trace kernel's _BvhNodes), per triangle in the hierarchy's order its
        /// first vertex and edges (its _BvhTriangles), and the triangles' original indices in that
        /// order.
        /// </summary>
        public static (uint[] nodes, Vector4[] triangles, int[] order) Build(IReadOnlyList<Vector3> vertices, IReadOnlyList<int> indices) {
            int count = indices.Count / 3;
            var order = new int[count];
            var centroids = new Vector3[count];
            var boxes = new Bounds[count];
            for (int t = 0; t < count; t++) {
                Vector3 a = vertices[indices[t * 3]], b = vertices[indices[t * 3 + 1]], c = vertices[indices[t * 3 + 2]];
                var box = new Bounds(a, Vector3.zero);
                box.Encapsulate(b);
                box.Encapsulate(c);
                boxes[t] = box;
                centroids[t] = (a + b + c) / 3f;
                order[t] = t;
            }
            if (count == 0) {
                return (Array.Empty<uint>(), Array.Empty<Vector4>(), order);
            }
            Node root = Split(0, count, order, centroids, boxes);
            var nodes = new List<uint>();
            Flatten(root, nodes);

            var triangles = new Vector4[count * 3];
            for (int i = 0; i < count; i++) {
                int t = order[i];
                Vector3 a = vertices[indices[t * 3]], b = vertices[indices[t * 3 + 1]], c = vertices[indices[t * 3 + 2]];
                triangles[i * 3] = a;
                triangles[i * 3 + 1] = b - a;
                triangles[i * 3 + 2] = c - a;
            }
            return (nodes.ToArray(), triangles, order);
        }

        static Node Split(int start, int end, int[] order, Vector3[] centroids, Bounds[] boxes) {
            var node = new Node { Start = start, Count = end - start, Box = boxes[order[start]] };
            var centroidBox = new Bounds(centroids[order[start]], Vector3.zero);
            for (int i = start; i < end; i++) {
                node.Box.Encapsulate(boxes[order[i]]);
                centroidBox.Encapsulate(centroids[order[i]]);
            }
            int n = end - start;
            if (n <= 1) {
                return node;
            }
            // The best of Bins - 1 planes along each axis, by the surface area heuristic.
            float bestCost = float.MaxValue;
            int bestAxis = -1, bestPlane = -1;
            for (int axis = 0; axis < 3; axis++) {
                float min = centroidBox.min[axis], extent = centroidBox.size[axis];
                if (extent < 1e-9f) {
                    continue;
                }
                var binBoxes = new Bounds[Bins];
                var binCounts = new int[Bins];
                for (int i = start; i < end; i++) {
                    int bin = Mathf.Clamp((int)((centroids[order[i]][axis] - min) / extent * Bins), 0, Bins - 1);
                    if (binCounts[bin]++ == 0) {
                        binBoxes[bin] = boxes[order[i]];
                    } else {
                        binBoxes[bin].Encapsulate(boxes[order[i]]);
                    }
                }
                for (int plane = 1; plane < Bins; plane++) {
                    int leftCount = 0, rightCount = 0;
                    Bounds left = default, right = default;
                    for (int b = 0; b < Bins; b++) {
                        if (binCounts[b] == 0) {
                            continue;
                        }
                        if (b < plane) {
                            left = leftCount == 0 ? binBoxes[b] : Encapsulated(left, binBoxes[b]);
                            leftCount += binCounts[b];
                        } else {
                            right = rightCount == 0 ? binBoxes[b] : Encapsulated(right, binBoxes[b]);
                            rightCount += binCounts[b];
                        }
                    }
                    if (leftCount == 0 || rightCount == 0) {
                        continue;
                    }
                    float cost = TraversalCost + TriangleCost * (Area(left) * leftCount + Area(right) * rightCount) / Mathf.Max(Area(node.Box), 1e-12f);
                    if (cost < bestCost) {
                        bestCost = cost;
                        bestAxis = axis;
                        bestPlane = plane;
                    }
                }
            }
            if (n <= MaxLeafSize && (bestAxis < 0 || bestCost >= TriangleCost * n)) {
                return node;
            }
            int middle;
            if (bestAxis < 0) {
                middle = start + n / 2; // every centroid in one place: split the list
            } else {
                float min = centroidBox.min[bestAxis], extent = centroidBox.size[bestAxis];
                int i = start, j = end - 1;
                while (i <= j) {
                    int bin = Mathf.Clamp((int)((centroids[order[i]][bestAxis] - min) / extent * Bins), 0, Bins - 1);
                    if (bin < bestPlane) {
                        i++;
                    } else {
                        (order[i], order[j]) = (order[j], order[i]);
                        j--;
                    }
                }
                middle = i;
                if (middle == start || middle == end) {
                    middle = start + n / 2;
                }
            }
            node.Left = Split(start, middle, order, centroids, boxes);
            node.Right = Split(middle, end, order, centroids, boxes);
            node.Size = 1 + node.Left.Size + node.Right.Size;
            node.Count = 0;
            return node;
        }

        // Depth-first: a node, then its left subtree, then its right. Each node is two uint4: (min.xyz, skip) and
        // (max.xyz, leaf), skip the index of the node after its subtree (the node count at the end), leaf 0 for an inner
        // node or first triangle << 3 | count.
        static void Flatten(Node node, List<uint> nodes) {
            int index = nodes.Count / 8;
            Vector3 min = node.Box.min, max = node.Box.max;
            nodes.Add(Bits(min.x));
            nodes.Add(Bits(min.y));
            nodes.Add(Bits(min.z));
            nodes.Add((uint)(index + node.Size));
            nodes.Add(Bits(max.x));
            nodes.Add(Bits(max.y));
            nodes.Add(Bits(max.z));
            nodes.Add(node.Left == null ? ((uint)node.Start << 3) | (uint)node.Count : 0u);
            if (node.Left != null) {
                Flatten(node.Left, nodes);
                Flatten(node.Right, nodes);
            }
        }

        static uint Bits(float value) => (uint)BitConverter.SingleToInt32Bits(value);

        static Bounds Encapsulated(Bounds a, Bounds b) {
            a.Encapsulate(b);
            return a;
        }

        static float Area(Bounds box) {
            Vector3 s = box.size;
            return 2f * (s.x * s.y + s.y * s.z + s.z * s.x);
        }
    }
}
