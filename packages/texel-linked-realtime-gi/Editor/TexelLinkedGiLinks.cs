using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// A texel's links (Docs/texel-linked-realtime-gi/design.md, Filtering rays into links). Each hit is a sample of the
    /// texel's view, filtered into the pyramid at the level whose nodes are as wide as the rays land apart there: split
    /// between two levels by the fraction of the level, and over the four nearest blocks that join up with the one hit. Then
    /// the merges, exact for any light, and the budget, which coarsens the weakest links first. Weights are shares of the
    /// texel's rays, in fixed point, so that they add up to the same sum in any order, here and on the GPU. Mirrors the
    /// filter of Editor/Resources/TexelLinkedGi/TexelLinkedGiTrace.compute.
    /// </summary>
    static class TexelLinkedGiLinks {
        /// <summary>A link's path when it crosses no opening: no first opening and no second.</summary>
        public const int NoPath = 0xFFFF;
        /// <summary>A texel's whole view in fixed point: a weight of 1.</summary>
        public const long One = 1L << 30;
        /// <summary>How near in proportion to their areas four children's links must be to merge into their parent's.</summary>
        const double MergeTolerance = 0.1;

        /// <summary>A link: a node, the openings its rays crossed to reach it, and its weight in fixed point (<see cref="One"/>).</summary>
        public struct Link {
            public int Node;
            public int Path;
            public long Weight;
            /// <summary>
            /// With moments given to <see cref="Finish"/>: the sum of the directions of the rays it stands for, each by its
            /// weight, carried through the merges as the weight is, so that a probe's links keep its view's mean direction.
            /// </summary>
            public Vector3 Moment;
        }

        /// <summary>What the filter needs of a hit on a texel.</summary>
        public struct Hit {
            /// <summary>The texel hit, and where: in texels from the corner of its receiver's rect, without the border.</summary>
            public int Texel;
            public Vector2 Place;
            public float Distance;
            /// <summary>The cosine between the ray and the normal of the texel it leaves.</summary>
            public float Cos;
            /// <summary>The cosine between the ray and the hit surface's normal, as a size.</summary>
            public float HitCos;
            /// <summary>The sine between the two surfaces' normals, as a size.</summary>
            public float Sin;
            /// <summary>The hit triangle's texels per metre: its UV's largest rate of change.</summary>
            public float TexelsPerMetre;
            public int Path;
        }

        /// <summary>
        /// The level a hit's footprint fills: a ray's solid angle (rays cosine-weighted, N of them) times its length squared,
        /// over the hit's cosine, is the area each ray stands for there; the smoothing scales its radius, which stays in
        /// front of the plane of the texel the ray left; and the level is the one whose nodes are that wide.
        /// </summary>
        public static float Level(int rays, float smoothing, in Hit hit) {
            float omega = Mathf.PI / (rays * Mathf.Max(hit.Cos, 0.1f));
            float area = omega * hit.Distance * hit.Distance / Mathf.Max(hit.HitCos, 0.05f);
            float radius = smoothing * Mathf.Sqrt(area / Mathf.PI);
            radius = Mathf.Min(radius, hit.Distance * Mathf.Max(hit.Cos, 0f) / Mathf.Max(hit.Sin, 0.05f));
            return Mathf.Log(Mathf.Max(2f * radius * hit.TexelsPerMetre, 1e-6f), 2f);
        }

        /// <summary>
        /// Adds a hit's share (<paramref name="share"/>, in fixed point) to the texel's candidates, keyed by <see cref="Key"/>.
        /// </summary>
        public static void Filter(TexelLinkedGiPyramid pyramid, int rays, float smoothing, in Hit hit, long share, Dictionary<long, long> candidates) {
            float level = Mathf.Clamp(Level(rays, smoothing, hit), 0f, TexelLinkedGiPyramid.MaxLevel);
            int low = Mathf.Min((int)level, TexelLinkedGiPyramid.MaxLevel);
            long high = low < TexelLinkedGiPyramid.MaxLevel ? (long)(share * (double)(level - low)) : 0L;
            Bilinear(pyramid, hit, low, share - high, candidates);
            if (high > 0) {
                Bilinear(pyramid, hit, low + 1, high, candidates);
            }
        }

        // A share split over the four blocks of a level nearest the hit: the hit's own (or, if its texels do not join up,
        // the nearest of its children's that does) and those beside it that join up with it; the share of one that does
        // not stays with the hit's own.
        static void Bilinear(TexelLinkedGiPyramid pyramid, in Hit hit, int level, long share, Dictionary<long, long> candidates) {
            int block = pyramid.TexelBlock[hit.Texel * TexelLinkedGiPyramid.Levels + level];
            while (!pyramid.BlockValid[block]) {
                level--;
                block = pyramid.TexelBlock[hit.Texel * TexelLinkedGiPyramid.Levels + level];
            }
            float size = 1 << level;
            float u = Mathf.Clamp(hit.Place.x / size - pyramid.BlockX[block], 0f, 1f);
            float v = Mathf.Clamp(hit.Place.y / size - pyramid.BlockY[block], 0f, 1f);
            int dx = u < 0.5f ? -1 : 1, dy = v < 0.5f ? -1 : 1;
            float besideX = Mathf.Abs(u - 0.5f), besideY = Mathf.Abs(v - 0.5f);
            int horizontal = Beside(pyramid, block, dx, 0);
            int vertical = Beside(pyramid, block, 0, dy);
            int diagonal = Beside(pyramid, block, dx, dy);
            long toHorizontal = horizontal == TexelLinkedGiPyramid.NoBlock ? 0L : (long)(share * (double)(besideX * (1f - besideY)));
            long toVertical = vertical == TexelLinkedGiPyramid.NoBlock ? 0L : (long)(share * (double)((1f - besideX) * besideY));
            long toDiagonal = diagonal == TexelLinkedGiPyramid.NoBlock ? 0L : (long)(share * (double)(besideX * besideY));
            Add(candidates, pyramid.BlockNode[block], hit.Path, share - toHorizontal - toVertical - toDiagonal);
            if (toHorizontal > 0) {
                Add(candidates, pyramid.BlockNode[horizontal], hit.Path, toHorizontal);
            }
            if (toVertical > 0) {
                Add(candidates, pyramid.BlockNode[vertical], hit.Path, toVertical);
            }
            if (toDiagonal > 0) {
                Add(candidates, pyramid.BlockNode[diagonal], hit.Path, toDiagonal);
            }
        }

        static int Beside(TexelLinkedGiPyramid pyramid, int block, int dx, int dy) {
            int beside = pyramid.BlockNeighbours[block * TexelLinkedGiPyramid.NeighbourSlots + (dy + 1) * 3 + dx + 1];
            return beside != TexelLinkedGiPyramid.NoBlock && pyramid.BlockValid[beside] ? beside : TexelLinkedGiPyramid.NoBlock;
        }

        /// <summary>A candidate's key: its path above its node, so that sorting keys sorts by path, then node.</summary>
        public static long Key(int node, int path) => ((long)path << 32) | (uint)node;

        static void Add(Dictionary<long, long> candidates, int node, int path, long weight) {
            long key = Key(node, path);
            candidates[key] = (candidates.TryGetValue(key, out long w) ? w : 0L) + weight;
        }

        /// <summary>
        /// A texel's links from its candidates: merged where that is exact, then coarsened, the weakest first, until at most
        /// <paramref name="budget"/> are left. Sorted by path, then node.
        /// </summary>
        public static List<Link> Finish(TexelLinkedGiPyramid pyramid, Dictionary<long, long> candidates, int budget, bool merge = true,
            Dictionary<long, Vector3> moments = null) {
            // Per path, its links by node; with moments given, their moments by key.
            var paths = new SortedDictionary<int, Dictionary<int, long>>();
            Dictionary<long, Vector3> carried = moments != null ? new Dictionary<long, Vector3>(moments) : null;
            foreach (KeyValuePair<long, long> candidate in candidates) {
                if (candidate.Value <= 0) {
                    continue;
                }
                int path = (int)(candidate.Key >> 32);
                if (!paths.TryGetValue(path, out Dictionary<int, long> links)) {
                    paths.Add(path, links = new Dictionary<int, long>());
                }
                links[(int)(uint)candidate.Key] = candidate.Value;
            }
            if (merge) {
                foreach (KeyValuePair<int, Dictionary<int, long>> path in paths) {
                    Merge(pyramid, path.Value, path.Key, carried);
                }
            }
            int count = 0;
            foreach (Dictionary<int, long> links in paths.Values) {
                count += links.Count;
            }
            if (count > budget) {
                Coarsen(pyramid, paths, count, budget, carried);
            }
            var result = new List<Link>(Math.Min(count, budget));
            foreach (KeyValuePair<int, Dictionary<int, long>> path in paths) {
                var nodes = new List<int>(path.Value.Keys);
                nodes.Sort();
                foreach (int node in nodes) {
                    result.Add(new Link {
                        Node = node, Path = path.Key, Weight = path.Value[node],
                        Moment = carried != null && carried.TryGetValue(Key(node, path.Key), out Vector3 moment) ? moment : Vector3.zero,
                    });
                }
            }
            return result;
        }

        // The merges, both exact whatever the light, as a node sends its children's area-weighted mean: from the top down,
        // a link to a node whose children are all linked is pushed down into them by their areas; then from the bottom up,
        // links to all of a node's children in proportion to the children's areas, within MergeTolerance, become one link
        // to the node.
        static void Merge(TexelLinkedGiPyramid pyramid, Dictionary<int, long> links, int path, Dictionary<long, Vector3> moments) {
            var children = new int[4];
            for (int level = TexelLinkedGiPyramid.MaxLevel; level >= 1; level--) {
                foreach (int node in Sorted(links.Keys, pyramid, level)) {
                    int n = Children(pyramid, node, children);
                    if (n == 0 || !AllLinked(links, children, n)) {
                        continue;
                    }
                    long weight = links[node];
                    links.Remove(node);
                    long left = weight;
                    for (int c = 0; c < n; c++) {
                        long part = c == n - 1 ? left : (long)(weight * (double)(pyramid.NodeArea[children[c]] / pyramid.NodeArea[node]));
                        left -= part;
                        links[children[c]] += part;
                        Move(moments, path, node, children[c], weight > 0 ? part / (double)weight : 0.0);
                    }
                    Forget(moments, path, node);
                }
            }
            for (int level = 1; level <= TexelLinkedGiPyramid.MaxLevel; level++) {
                var parents = new SortedSet<int>();
                foreach (int node in links.Keys) {
                    int parent = pyramid.NodeParent[node];
                    if (parent != TexelLinkedGiPyramid.NoNode && pyramid.NodeLevel[parent] == level && pyramid.NodeValid[parent]) {
                        parents.Add(parent);
                    }
                }
                foreach (int parent in parents) {
                    int n = Children(pyramid, parent, children);
                    if (n < 2 || !AllLinked(links, children, n)) {
                        continue;
                    }
                    long total = 0;
                    for (int c = 0; c < n; c++) {
                        total += links[children[c]];
                    }
                    bool proportional = true;
                    for (int c = 0; c < n && proportional; c++) {
                        double expected = pyramid.NodeArea[children[c]] / pyramid.NodeArea[parent];
                        proportional = Math.Abs(links[children[c]] / (double)total - expected) <= MergeTolerance * expected;
                    }
                    if (!proportional) {
                        continue;
                    }
                    for (int c = 0; c < n; c++) {
                        links.Remove(children[c]);
                        Move(moments, path, children[c], parent, 1.0);
                        Forget(moments, path, children[c]);
                    }
                    links[parent] = (links.TryGetValue(parent, out long w) ? w : 0L) + total;
                }
            }
        }

        // Over the budget: the weakest links move to the nearest node above them that may be linked to, joining that node's
        // link if it has one, until the budget holds; so far links coarsen and the strongest keep their level. A pass moves
        // the weakest as many as the texel is over its budget, all at once: one at a time, a texel with a thousand candidates
        // took milliseconds. A link with no such node above it stays; if only such links are left over the budget, the
        // weakest are dropped and their weight shared among the rest of their path by weight, so that the texel still gathers
        // its whole view.
        static void Coarsen(TexelLinkedGiPyramid pyramid, SortedDictionary<int, Dictionary<int, long>> paths, int count, int budget,
            Dictionary<long, Vector3> moments) {
            var movable = new List<(long weight, long key)>();
            while (count > budget) {
                movable.Clear();
                foreach (KeyValuePair<int, Dictionary<int, long>> path in paths) {
                    foreach (KeyValuePair<int, long> link in path.Value) {
                        if (pyramid.ValidParent(link.Key) != TexelLinkedGiPyramid.NoNode) {
                            movable.Add((link.Value, Key(link.Key, path.Key)));
                        }
                    }
                }
                if (movable.Count == 0) {
                    break;
                }
                movable.Sort();
                int moves = Math.Min(movable.Count, count - budget);
                for (int m = 0; m < moves; m++) {
                    int node = (int)(uint)movable[m].key, pathKey = (int)(movable[m].key >> 32);
                    Dictionary<int, long> links = paths[pathKey];
                    if (!links.TryGetValue(node, out long weight)) {
                        continue;
                    }
                    int parent = pyramid.ValidParent(node);
                    links.Remove(node);
                    Move(moments, pathKey, node, parent, 1.0);
                    Forget(moments, pathKey, node);
                    if (links.TryGetValue(parent, out long existing)) {
                        links[parent] = existing + weight;
                        count--;
                    } else {
                        links[parent] = weight;
                    }
                }
            }
            if (count > budget) {
                Drop(paths, count - budget, moments);
            }
        }

        static void Drop(SortedDictionary<int, Dictionary<int, long>> paths, int excess, Dictionary<long, Vector3> moments) {
            var all = new List<(long weight, int path, int node)>();
            foreach (KeyValuePair<int, Dictionary<int, long>> path in paths) {
                foreach (KeyValuePair<int, long> link in path.Value) {
                    all.Add((link.Value, path.Key, link.Key));
                }
            }
            all.Sort();
            for (int i = 0; i < excess; i++) {
                (_, int pathKey, int node) = all[i];
                Dictionary<int, long> links = paths[pathKey];
                // Its weight now, with what earlier drops shared to it.
                long weight = links[node];
                links.Remove(node);
                long rest = 0;
                foreach (long w in links.Values) {
                    rest += w;
                }
                if (rest <= 0) {
                    continue;
                }
                var nodes = new List<int>(links.Keys);
                nodes.Sort();
                long left = weight;
                for (int k = 0; k < nodes.Count; k++) {
                    long part = k == nodes.Count - 1 ? left : (long)(weight * (double)links[nodes[k]] / rest);
                    left -= part;
                    links[nodes[k]] += part;
                    Move(moments, pathKey, node, nodes[k], weight > 0 ? part / (double)weight : 0.0);
                }
                Forget(moments, pathKey, node);
            }
        }

        // A share of one link's moment added to another's, as its weight moves.
        static void Move(Dictionary<long, Vector3> moments, int path, int from, int to, double share) {
            if (moments == null || !moments.TryGetValue(Key(from, path), out Vector3 moment)) {
                return;
            }
            long key = Key(to, path);
            moments[key] = (moments.TryGetValue(key, out Vector3 sum) ? sum : Vector3.zero) + moment * (float)share;
        }

        static void Forget(Dictionary<long, Vector3> moments, int path, int node) {
            moments?.Remove(Key(node, path));
        }

        static IEnumerable<int> Sorted(IEnumerable<int> nodes, TexelLinkedGiPyramid pyramid, int level) {
            var list = new List<int>();
            foreach (int node in nodes) {
                if (pyramid.NodeLevel[node] == level) {
                    list.Add(node);
                }
            }
            list.Sort();
            return list;
        }

        static int Children(TexelLinkedGiPyramid pyramid, int node, int[] children) {
            if (node < pyramid.TexelCount) {
                return 0;
            }
            int n = 0;
            for (int slot = 0; slot < 4; slot++) {
                int child = pyramid.NodeChildren[(node - pyramid.TexelCount) * 4 + slot];
                if (child != TexelLinkedGiPyramid.NoNode) {
                    children[n++] = child;
                }
            }
            return n;
        }

        static bool AllLinked(Dictionary<int, long> links, int[] children, int n) {
            for (int c = 0; c < n; c++) {
                if (!links.ContainsKey(children[c])) {
                    return false;
                }
            }
            return true;
        }
    }
}
