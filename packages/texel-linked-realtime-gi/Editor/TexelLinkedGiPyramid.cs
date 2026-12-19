using System;
using System.Collections.Generic;
using System.Linq;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// The senders (Docs/texel-linked-realtime-gi/design.md, Senders: a pyramid per chart). Level 0 is the texel; each level
    /// above merges the 2 x 2 blocks of the one below, per receiver, chart and room, up to <see cref="MaxLevel"/>, and a
    /// block's node sends its texels' area-weighted mean. A block is a sender only if its texels join up through their
    /// neighbours (texels that see each other just above the surface, the baker's FindNeighbours): a floor running under a
    /// wall splits at the wall's foot, and a hit filtered to a block that does not join up goes to its children. A block with
    /// one block below it is that block's node, so no two nodes send the same light. Nodes are numbered level by level, the
    /// texels' first, and blocks the same way; within a level both follow their blocks' places, so the same texels give the
    /// same numbers. Mirrors the node and block buffers of Editor/Resources/TexelLinkedGi/TexelLinkedGiTrace.compute.
    /// </summary>
    sealed class TexelLinkedGiPyramid {
        /// <summary>The top level: blocks of 32 x 32 texels, 8 m at 25 cm texels.</summary>
        public const int MaxLevel = 5;
        public const int Levels = MaxLevel + 1;
        public const int NoBlock = -1;
        public const int NoNode = -1;
        /// <summary>Slots per block for the blocks beside it, by (dy + 1) * 3 + dx + 1; the middle one is unused.</summary>
        public const int NeighbourSlots = 9;

        /// <summary>What the pyramid needs of a texel. X and Y count from the corner of its receiver's rect, without its border.</summary>
        public struct Texel {
            public int Receiver;
            public int X;
            public int Y;
            public int Chart;
            public int Room;
            public float Area;
            /// <summary>Its neighbours, as the baker's Texel.Neighbours: bit (dy + 1) * 3 + dx + 1 for the texel at (X + dx, Y + dy).</summary>
            public int Neighbours;
        }

        public int TexelCount { get; private set; }
        public int NodeCount { get; private set; }
        public int BlockCount { get; private set; }
        /// <summary>Per level, its first node, and the node count at the end: nodes of level k are LevelFirst[k] up to LevelFirst[k + 1].</summary>
        public int[] LevelFirst { get; private set; }
        public int[] NodeLevel { get; private set; }
        public float[] NodeArea { get; private set; }
        /// <summary>Per node, the node above it, or <see cref="NoNode"/> for the top of its pyramid.</summary>
        public int[] NodeParent { get; private set; }
        /// <summary>Per node, whether its texels join up: a link may point at it.</summary>
        public bool[] NodeValid { get; private set; }
        /// <summary>Per node from <see cref="TexelCount"/> on, four slots: its children, <see cref="NoNode"/> for an empty slot.</summary>
        public int[] NodeChildren { get; private set; }
        /// <summary>Per texel, per level: its block, at texel * <see cref="Levels"/> + level.</summary>
        public int[] TexelBlock { get; private set; }
        public int[] BlockNode { get; private set; }
        public int[] BlockLevel { get; private set; }
        public int[] BlockX { get; private set; }
        public int[] BlockY { get; private set; }
        public bool[] BlockValid { get; private set; }
        /// <summary>
        /// Per block, <see cref="NeighbourSlots"/> slots: the block of its level beside it, in its receiver, chart and room,
        /// that it joins up with through neighbouring texels, or <see cref="NoBlock"/>.
        /// </summary>
        public int[] BlockNeighbours { get; private set; }

        public TexelLinkedGiPyramid(IReadOnlyList<Texel> texels) {
            int count = texels.Count;
            TexelCount = count;
            var byPixel = new Dictionary<(int, int, int), int>(count);
            for (int i = 0; i < count; i++) {
                byPixel[(texels[i].Receiver, texels[i].X, texels[i].Y)] = i;
            }
            // The texels that join up: neighbours both ways, in one room. A doorway's texels see each other across the
            // opening's plane, but their rooms keep their own senders.
            var edges = new List<(int a, int b)>();
            for (int i = 0; i < count; i++) {
                Texel texel = texels[i];
                for (int bit = 0; bit < NeighbourSlots; bit++) {
                    int dx = bit % 3 - 1, dy = bit / 3 - 1;
                    if ((texel.Neighbours & (1 << bit)) == 0 || (dx == 0 && dy == 0)
                        || !byPixel.TryGetValue((texel.Receiver, texel.X + dx, texel.Y + dy), out int j) || j <= i) {
                        continue;
                    }
                    Texel other = texels[j];
                    if (other.Room == texel.Room && other.Chart == texel.Chart && (other.Neighbours & (1 << (8 - bit))) != 0) {
                        edges.Add((i, j));
                    }
                }
            }

            var blockNode = new List<int>(count * 2);
            var blockLevel = new List<int>(count * 2);
            var blockX = new List<int>(count * 2);
            var blockY = new List<int>(count * 2);
            var blockValid = new List<bool>(count * 2);
            var nodeLevel = new List<int>(count * 2);
            var nodeArea = new List<float>(count * 2);
            var nodeValid = new List<bool>(count * 2);
            var nodeChildren = new List<int>();
            var levelFirst = new int[Levels + 1];
            TexelBlock = new int[count * Levels];
            for (int i = 0; i < count; i++) {
                blockNode.Add(i);
                blockLevel.Add(0);
                blockX.Add(texels[i].X);
                blockY.Add(texels[i].Y);
                blockValid.Add(true);
                nodeLevel.Add(0);
                nodeArea.Add(texels[i].Area);
                nodeValid.Add(true);
                TexelBlock[i * Levels] = i;
            }

            var root = new int[count];
            for (int i = 0; i < count; i++) {
                root[i] = i;
            }
            int Find(int x) {
                while (root[x] != x) {
                    root[x] = root[root[x]];
                    x = root[x];
                }
                return x;
            }
            for (int level = 1; level <= MaxLevel; level++) {
                levelFirst[level] = nodeLevel.Count;
                int shift = level;
                (int, int, int, int, int) Key(int i) =>
                    (texels[i].Receiver, texels[i].Chart, texels[i].Room, texels[i].Y >> shift, texels[i].X >> shift);
                foreach ((int a, int b) in edges) {
                    if (Key(a) == Key(b)) {
                        int ra = Find(a), rb = Find(b);
                        if (ra != rb) {
                            root[Math.Max(ra, rb)] = Math.Min(ra, rb);
                        }
                    }
                }
                // The level's blocks, in the order of where they are.
                var blocks = new SortedDictionary<(int, int, int, int, int), List<int>>();
                for (int i = 0; i < count; i++) {
                    (int, int, int, int, int) key = Key(i);
                    if (!blocks.TryGetValue(key, out List<int> members)) {
                        blocks.Add(key, members = new List<int>());
                    }
                    members.Add(i);
                }
                foreach (KeyValuePair<(int, int, int, int, int), List<int>> entry in blocks) {
                    List<int> members = entry.Value;
                    int block = blockNode.Count;
                    var below = new SortedSet<int>();
                    int first = Find(members[0]);
                    bool joined = true;
                    float area = 0f;
                    foreach (int i in members) {
                        TexelBlock[i * Levels + level] = block;
                        below.Add(TexelBlock[i * Levels + level - 1]);
                        joined &= Find(i) == first;
                        area += texels[i].Area;
                    }
                    int node;
                    if (below.Count == 1) {
                        node = blockNode[below.Min];
                    } else {
                        node = nodeLevel.Count;
                        nodeLevel.Add(level);
                        nodeArea.Add(area);
                        nodeValid.Add(joined);
                        int slot = 0;
                        foreach (int child in below) {
                            nodeChildren.Add(blockNode[child]);
                            slot++;
                        }
                        for (; slot < 4; slot++) {
                            nodeChildren.Add(NoNode);
                        }
                    }
                    blockNode.Add(node);
                    blockLevel.Add(level);
                    blockX.Add(entry.Key.Item5);
                    blockY.Add(entry.Key.Item4);
                    blockValid.Add(joined);
                }
            }
            levelFirst[Levels] = nodeLevel.Count;

            NodeCount = nodeLevel.Count;
            BlockCount = blockNode.Count;
            LevelFirst = levelFirst;
            NodeLevel = nodeLevel.ToArray();
            NodeArea = nodeArea.ToArray();
            NodeValid = nodeValid.ToArray();
            NodeChildren = nodeChildren.ToArray();
            BlockNode = blockNode.ToArray();
            BlockLevel = blockLevel.ToArray();
            BlockX = blockX.ToArray();
            BlockY = blockY.ToArray();
            BlockValid = blockValid.ToArray();
            NodeParent = Enumerable.Repeat(NoNode, NodeCount).ToArray();
            for (int node = count; node < NodeCount; node++) {
                for (int slot = 0; slot < 4; slot++) {
                    int child = NodeChildren[(node - count) * 4 + slot];
                    if (child != NoNode) {
                        NodeParent[child] = node;
                    }
                }
            }

            // Blocks beside each other that join up: through any pair of neighbouring texels, one in each.
            BlockNeighbours = Enumerable.Repeat(NoBlock, BlockCount * NeighbourSlots).ToArray();
            foreach ((int a, int b) in edges) {
                for (int level = 0; level <= MaxLevel; level++) {
                    int blockA = TexelBlock[a * Levels + level], blockB = TexelBlock[b * Levels + level];
                    if (blockA == blockB) {
                        break;
                    }
                    int dx = BlockX[blockB] - BlockX[blockA], dy = BlockY[blockB] - BlockY[blockA];
                    BlockNeighbours[blockA * NeighbourSlots + (dy + 1) * 3 + dx + 1] = blockB;
                    BlockNeighbours[blockB * NeighbourSlots + (1 - dy) * 3 + 1 - dx] = blockA;
                }
            }
        }

        /// <summary>Whether a node lies under another, or is it.</summary>
        public bool IsUnder(int node, int ancestor) {
            for (int n = node; n != NoNode; n = NodeParent[n]) {
                if (n == ancestor) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>The nearest node above a node that may be linked to, or <see cref="NoNode"/>.</summary>
        public int ValidParent(int node) {
            for (int n = NodeParent[node]; n != NoNode; n = NodeParent[n]) {
                if (NodeValid[n]) {
                    return n;
                }
            }
            return NoNode;
        }
    }
}
