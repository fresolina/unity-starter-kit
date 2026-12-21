using System;
using Unity.Burst;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// The merges and the budget of <see cref="TexelLinkedGiLinks.Finish(TexelLinkedGiPyramid, long[], long[], int, int, bool, Vector3[])"/>,
    /// compiled by Burst: a bake merges millions of candidates, and in the Editor's Debug code mode, with a dictionary per path, that took
    /// longer than all else. Works on one table of all the texel's links, by key. No step's result depends on the order it takes the
    /// links in, but for the budget's, which sorts them.
    /// </summary>
    [BurstCompile]
    static unsafe class TexelLinkedGiLinkMerge {
        /// <summary>A key's weight in the table when it has no link; a link may weigh nothing.</summary>
        const long NoLink = long.MinValue;
        const long NoKey = -1L;

        /// <summary>One texel's links to merge, and the pyramid they point into.</summary>
        public struct Work {
            public int TexelCount;
            public int* NodeLevel;
            public int* NodeParent;
            public int* NodeChildren;
            public float* NodeArea;
            public bool* NodeValid;
            /// <summary>The candidates; the links are written back in their place, sorted by key.</summary>
            public long* Keys;
            public long* Weights;
            /// <summary>Per candidate its moment (TexelLinkedGiLinks.Link.Moment), or null.</summary>
            public Vector3* Moments;
            public int Count;
            public int Budget;
            public int Merge;
            public double MergeTolerance;
            /// <summary>Scratch: a table of <see cref="TableSize"/> slots, and as many entries and sorting places as half of it.</summary>
            public int* Table;
            public int TableSize;
            public long* EntryKeys;
            public long* EntryWeights;
            public Vector3* EntryMoments;
            public int* Order;
            public int Entries;
        }

        /// <summary>
        /// Entries that <paramref name="candidates"/> links can come to need: each itself and the nodes above it, which links move to.
        /// </summary>
        public static int EntriesFor(int candidates) => candidates * TexelLinkedGiPyramid.Levels;

        /// <summary>Merges a texel's links; returns how many are left.</summary>
        [BurstCompile(CompileSynchronously = true)]
        public static int Run(Work* work) {
            ref Work w = ref *work;
            for (int i = 0; i < w.TableSize; i++) {
                w.Table[i] = -1;
            }
            w.Entries = 0;
            for (int i = 0; i < w.Count; i++) {
                if (w.Weights[i] <= 0) {
                    continue;
                }
                int entry = Entry(ref w, w.Keys[i]);
                w.EntryWeights[entry] = w.Weights[i];
                if (w.Moments != null) {
                    w.EntryMoments[entry] = w.Moments[i];
                }
            }
            if (w.Merge != 0) {
                Merge(ref w);
            }
            int count = 0;
            for (int e = 0; e < w.Entries; e++) {
                count += w.EntryWeights[e] != NoLink ? 1 : 0;
            }
            if (count > w.Budget) {
                count = Coarsen(ref w, count);
            }
            if (count > w.Budget) {
                Drop(ref w, count - w.Budget);
            }
            int left = 0;
            for (int e = 0; e < w.Entries; e++) {
                if (w.EntryWeights[e] != NoLink) {
                    w.Order[left++] = e;
                }
            }
            SortByKey(ref w, w.Order, left);
            for (int i = 0; i < left; i++) {
                w.Keys[i] = w.EntryKeys[w.Order[i]];
                w.Weights[i] = w.EntryWeights[w.Order[i]];
                if (w.Moments != null) {
                    w.Moments[i] = w.EntryMoments[w.Order[i]];
                }
            }
            return left;
        }

        static uint Slot(long key) {
            uint h = (uint)key * 2654435761u ^ (uint)(key >> 32) * 0x85EBCA6Bu;
            return h ^ (h >> 15);
        }

        // A key's entry, or -1.
        static int Find(ref Work w, long key) {
            uint mask = (uint)w.TableSize - 1u;
            for (uint slot = Slot(key) & mask;; slot = (slot + 1u) & mask) {
                int entry = w.Table[slot];
                if (entry < 0 || w.EntryKeys[entry] == key) {
                    return entry;
                }
            }
        }

        // A key's entry, made without a link if there is none.
        static int Entry(ref Work w, long key) {
            uint mask = (uint)w.TableSize - 1u;
            uint slot = Slot(key) & mask;
            for (; w.Table[slot] >= 0; slot = (slot + 1u) & mask) {
                if (w.EntryKeys[w.Table[slot]] == key) {
                    return w.Table[slot];
                }
            }
            int entry = w.Entries++;
            w.Table[slot] = entry;
            w.EntryKeys[entry] = key;
            w.EntryWeights[entry] = NoLink;
            if (w.Moments != null) {
                w.EntryMoments[entry] = default;
            }
            return entry;
        }

        static long Beside(long key, int node) => (key >> 32 << 32) | (uint)node;

        // The entries of a node's children, all linked under the key's path; how many, 0 if one is not.
        static int LinkedChildren(ref Work w, long key, int node, int* entries) {
            if (node < w.TexelCount) {
                return 0;
            }
            int n = 0;
            for (int slot = 0; slot < 4; slot++) {
                int child = w.NodeChildren[(node - w.TexelCount) * 4 + slot];
                if (child == TexelLinkedGiPyramid.NoNode) {
                    continue;
                }
                int entry = Find(ref w, Beside(key, child));
                if (entry < 0 || w.EntryWeights[entry] == NoLink) {
                    return 0;
                }
                entries[n++] = entry;
            }
            return n;
        }

        static float Area(ref Work w, int entry) => w.NodeArea[(int)(uint)w.EntryKeys[entry]];

        // The merges, both exact whatever the light, as a node sends its children's area-weighted mean: from the top down,
        // a link to a node whose children are all linked is pushed down into them by their areas; then from the bottom up,
        // links to all of a node's children in proportion to the children's areas, within MergeTolerance, become one link
        // to the node.
        static void Merge(ref Work w) {
            int* children = stackalloc int[4];
            for (int level = TexelLinkedGiPyramid.MaxLevel; level >= 1; level--) {
                for (int e = 0; e < w.Entries; e++) {
                    long key = w.EntryKeys[e];
                    int node = (int)(uint)key;
                    if (w.EntryWeights[e] == NoLink || w.NodeLevel[node] != level) {
                        continue;
                    }
                    int n = LinkedChildren(ref w, key, node, children);
                    if (n == 0) {
                        continue;
                    }
                    long weight = w.EntryWeights[e], left = weight;
                    for (int c = 0; c < n; c++) {
                        long part = c == n - 1 ? left : (long)(weight * (double)(Area(ref w, children[c]) / w.NodeArea[node]));
                        left -= part;
                        w.EntryWeights[children[c]] += part;
                        Move(ref w, e, children[c], weight > 0 ? part / (double)weight : 0.0);
                    }
                    Forget(ref w, e);
                }
            }
            for (int level = 1; level <= TexelLinkedGiPyramid.MaxLevel; level++) {
                // Those added here are of this level, and so are no children of its nodes.
                int entries = w.Entries;
                for (int e = 0; e < entries; e++) {
                    long key = w.EntryKeys[e];
                    int parent = w.NodeParent[(int)(uint)key];
                    if (w.EntryWeights[e] == NoLink || parent == TexelLinkedGiPyramid.NoNode || w.NodeLevel[parent] != level || !w.NodeValid[parent]) {
                        continue;
                    }
                    // Once a parent: by its first child.
                    int n = LinkedChildren(ref w, key, parent, children);
                    if (n < 2 || children[0] != e) {
                        continue;
                    }
                    long total = 0;
                    for (int c = 0; c < n; c++) {
                        total += w.EntryWeights[children[c]];
                    }
                    bool proportional = true;
                    for (int c = 0; c < n && proportional; c++) {
                        double expected = Area(ref w, children[c]) / w.NodeArea[parent];
                        proportional = Math.Abs(w.EntryWeights[children[c]] / (double)total - expected) <= w.MergeTolerance * expected;
                    }
                    if (!proportional) {
                        continue;
                    }
                    int to = Entry(ref w, Beside(key, parent));
                    for (int c = 0; c < n; c++) {
                        Move(ref w, children[c], to, 1.0);
                        Forget(ref w, children[c]);
                    }
                    w.EntryWeights[to] = (w.EntryWeights[to] == NoLink ? 0L : w.EntryWeights[to]) + total;
                }
            }
        }

        static int ValidParent(ref Work w, int node) {
            int n = w.NodeParent[node];
            while (n != TexelLinkedGiPyramid.NoNode && !w.NodeValid[n]) {
                n = w.NodeParent[n];
            }
            return n;
        }

        // Over the budget: the weakest links move to the nearest node above them that may be linked to, joining that node's
        // link if it has one, until the budget holds; so far links coarsen and the strongest keep their level. A pass moves
        // the weakest as many as the texel is over its budget, all at once: one at a time, a texel with a thousand candidates
        // took milliseconds. A link with no such node above it stays; if only such links are left over the budget, Drop drops them.
        static int Coarsen(ref Work w, int count) {
            while (count > w.Budget) {
                int movable = 0;
                for (int e = 0; e < w.Entries; e++) {
                    if (w.EntryWeights[e] != NoLink && ValidParent(ref w, (int)(uint)w.EntryKeys[e]) != TexelLinkedGiPyramid.NoNode) {
                        w.Order[movable++] = e;
                    }
                }
                if (movable == 0) {
                    break;
                }
                SortByWeight(ref w, w.Order, movable);
                int moves = Math.Min(movable, count - w.Budget);
                for (int m = 0; m < moves; m++) {
                    int from = w.Order[m];
                    long key = w.EntryKeys[from];
                    int to = Entry(ref w, Beside(key, ValidParent(ref w, (int)(uint)key)));
                    long weight = w.EntryWeights[from];
                    Move(ref w, from, to, 1.0);
                    Forget(ref w, from);
                    if (w.EntryWeights[to] != NoLink) {
                        w.EntryWeights[to] += weight;
                        count--;
                    } else {
                        w.EntryWeights[to] = weight;
                    }
                }
            }
            return count;
        }

        // The weakest links dropped, and their weight shared among the rest of their path by weight, so that the texel still gathers
        // its whole view.
        static void Drop(ref Work w, int excess) {
            int all = 0;
            for (int e = 0; e < w.Entries; e++) {
                if (w.EntryWeights[e] != NoLink) {
                    w.Order[all++] = e;
                }
            }
            SortByWeight(ref w, w.Order, all);
            // The rest of a path takes its shares in order of node, the last what rounding leaves.
            int* byKey = w.Order + all;
            for (int i = 0; i < excess; i++) {
                int dropped = w.Order[i];
                // Its weight now, with what earlier drops shared to it.
                long weight = w.EntryWeights[dropped];
                w.EntryWeights[dropped] = NoLink;
                long rest = 0;
                int nodes = 0;
                for (int k = i + 1; k < all; k++) {
                    if (w.EntryKeys[w.Order[k]] >> 32 == w.EntryKeys[dropped] >> 32) {
                        rest += w.EntryWeights[w.Order[k]];
                        byKey[nodes++] = w.Order[k];
                    }
                }
                if (rest > 0) {
                    SortByKey(ref w, byKey, nodes);
                    long left = weight;
                    for (int k = 0; k < nodes; k++) {
                        long part = k == nodes - 1 ? left : (long)(weight * (double)w.EntryWeights[byKey[k]] / rest);
                        left -= part;
                        w.EntryWeights[byKey[k]] += part;
                        Move(ref w, dropped, byKey[k], weight > 0 ? part / (double)weight : 0.0);
                    }
                }
                if (w.Moments != null) {
                    w.EntryMoments[dropped] = default;
                }
            }
        }

        // A share of one link's moment added to another's, as its weight moves.
        static void Move(ref Work w, int from, int to, double share) {
            if (w.Moments == null) {
                return;
            }
            float s = (float)share;
            Vector3 moment = w.EntryMoments[from], sum = w.EntryMoments[to];
            sum.x += moment.x * s;
            sum.y += moment.y * s;
            sum.z += moment.z * s;
            w.EntryMoments[to] = sum;
        }

        static void Forget(ref Work w, int entry) {
            w.EntryWeights[entry] = NoLink;
            if (w.Moments != null) {
                w.EntryMoments[entry] = default;
            }
        }

        static bool KeyBefore(ref Work w, int a, int b) => w.EntryKeys[a] < w.EntryKeys[b];

        static bool WeightBefore(ref Work w, int a, int b) =>
            w.EntryWeights[a] < w.EntryWeights[b] || w.EntryWeights[a] == w.EntryWeights[b] && w.EntryKeys[a] < w.EntryKeys[b];

        // Heap sorts: in place, and no two entries are equal, so every sort gives the same order.
        static void SortByKey(ref Work w, int* order, int count) {
            for (int start = count / 2 - 1; start >= 0; start--) {
                SiftByKey(ref w, order, start, count);
            }
            for (int end = count - 1; end > 0; end--) {
                (order[0], order[end]) = (order[end], order[0]);
                SiftByKey(ref w, order, 0, end);
            }
        }

        static void SiftByKey(ref Work w, int* order, int root, int count) {
            for (int child = root * 2 + 1; child < count; child = root * 2 + 1) {
                if (child + 1 < count && KeyBefore(ref w, order[child], order[child + 1])) {
                    child++;
                }
                if (!KeyBefore(ref w, order[root], order[child])) {
                    return;
                }
                (order[root], order[child]) = (order[child], order[root]);
                root = child;
            }
        }

        static void SortByWeight(ref Work w, int* order, int count) {
            for (int start = count / 2 - 1; start >= 0; start--) {
                SiftByWeight(ref w, order, start, count);
            }
            for (int end = count - 1; end > 0; end--) {
                (order[0], order[end]) = (order[end], order[0]);
                SiftByWeight(ref w, order, 0, end);
            }
        }

        static void SiftByWeight(ref Work w, int* order, int root, int count) {
            for (int child = root * 2 + 1; child < count; child = root * 2 + 1) {
                if (child + 1 < count && WeightBefore(ref w, order[child], order[child + 1])) {
                    child++;
                }
                if (!WeightBefore(ref w, order[root], order[child])) {
                    return;
                }
                (order[root], order[child]) = (order[child], order[root]);
                root = child;
            }
        }
    }
}
