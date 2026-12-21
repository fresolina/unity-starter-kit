using System.Buffers;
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
            int count = candidates.Count, k = 0;
            long[] keys = ArrayPool<long>.Shared.Rent(count), weights = ArrayPool<long>.Shared.Rent(count);
            Vector3[] carried = moments != null ? new Vector3[count] : null;
            foreach (KeyValuePair<long, long> candidate in candidates) {
                keys[k] = candidate.Key;
                weights[k] = candidate.Value;
                if (carried != null && moments.TryGetValue(candidate.Key, out Vector3 moment)) {
                    carried[k] = moment;
                }
                k++;
            }
            List<Link> links = Finish(pyramid, keys, weights, count, budget, merge, carried);
            ArrayPool<long>.Shared.Return(keys);
            ArrayPool<long>.Shared.Return(weights);
            return links;
        }

        /// <summary>
        /// The same of <paramref name="count"/> candidates in arrays, each key once, in any order. Overwrites the arrays.
        /// </summary>
        public static unsafe List<Link> Finish(TexelLinkedGiPyramid pyramid, long[] keys, long[] weights, int count, int budget, bool merge,
            Vector3[] moments = null) {
            if (count == 0) {
                return new List<Link>();
            }
            int entries = TexelLinkedGiLinkMerge.EntriesFor(count), table = Mathf.NextPowerOfTwo(entries * 2);
            int[] slots = ArrayPool<int>.Shared.Rent(table), order = ArrayPool<int>.Shared.Rent(entries * 2);
            long[] entryKeys = ArrayPool<long>.Shared.Rent(entries), entryWeights = ArrayPool<long>.Shared.Rent(entries);
            Vector3[] entryMoments = moments != null ? new Vector3[entries] : null;
            int left;
            fixed (int* level = pyramid.NodeLevel, parent = pyramid.NodeParent, children = pyramid.NodeChildren, slot = slots, place = order)
            fixed (float* area = pyramid.NodeArea)
            fixed (bool* valid = pyramid.NodeValid)
            fixed (long* key = keys, weight = weights, entryKey = entryKeys, entryWeight = entryWeights)
            fixed (Vector3* moment = moments, entryMoment = entryMoments) {
                var work = new TexelLinkedGiLinkMerge.Work {
                    TexelCount = pyramid.TexelCount, NodeLevel = level, NodeParent = parent, NodeChildren = children, NodeArea = area, NodeValid = valid,
                    Keys = key, Weights = weight, Moments = moment, Count = count, Budget = budget, Merge = merge ? 1 : 0, MergeTolerance = MergeTolerance,
                    Table = slot, TableSize = table, EntryKeys = entryKey, EntryWeights = entryWeight, EntryMoments = entryMoment, Order = place,
                };
                left = TexelLinkedGiLinkMerge.Run(&work);
            }
            ArrayPool<int>.Shared.Return(slots);
            ArrayPool<int>.Shared.Return(order);
            ArrayPool<long>.Shared.Return(entryKeys);
            ArrayPool<long>.Shared.Return(entryWeights);
            var links = new List<Link>(left);
            for (int i = 0; i < left; i++) {
                links.Add(new Link {
                    Node = (int)(uint)keys[i], Path = (int)(keys[i] >> 32), Weight = weights[i], Moment = moments != null ? moments[i] : Vector3.zero,
                });
            }
            return links;
        }
    }
}
