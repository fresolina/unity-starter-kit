using System.Collections.Generic;
using UnityEngine;

namespace Acurati.SimpleGi {
    /// <summary>
    /// The connected surfaces each face of a box sees, from its coverage (<see cref="BoxCoverage"/>). Neighbouring cells
    /// belong to one surface when their depths differ by no more than a slope of <see cref="SlopeCells"/> cells' width
    /// per cell allows (about 63 degrees), plus a little for rounding; a step in depth separates them: the top of a wall
    /// against the floor beside it, a ledge against the ground far below, a surface against empty cells. Surfaces of a
    /// cell or two join their nearest neighbour, as a speck is noise rather than a place.
    /// <para>
    /// The face cache keeps a texel per surface in each texel patch (<see cref="TexelLayout"/>), so a texel gathers
    /// light from one surface only and a point reads light only from its own surface: light is not shared across a step,
    /// however coarse the texels. Mirrors ShaderLibrary/SimpleGiSurfaces.hlsl.
    /// </para>
    /// </summary>
    static class FaceSurfaces {
        /// <summary>The surface of a cell that sees none (an empty coverage cell).</summary>
        public const byte None = 255;
        /// <summary>The most surfaces a face tells apart: 0..254. Any more join the last.</summary>
        public const int MaxPerFace = 255;
        /// <summary>The most texels one patch gets. Smaller surfaces beyond them join the nearest kept one in that patch.</summary>
        public const int MaxTexelsPerPatch = 4;
        /// <summary>Surfaces of at most this many cells join their nearest neighbouring surface.</summary>
        public const int SpeckCells = 2;
        /// <summary>How steeply one surface may slope: its depth may change by this many cells' width from one cell to the next.</summary>
        public const float SlopeCells = 2f;

        /// <summary>
        /// Groups one face's cells into connected surfaces, writing each cell's surface (or <see cref="None"/>) to
        /// <paramref name="surfaces"/> (<see cref="BoxCoverage.Cells"/> squared, v rows, u fastest), and returns how many
        /// there are. <paramref name="halfSize"/> is the box's, so depths and cell widths compare in metres.
        /// </summary>
        public static int Label(uint[] coverage, int box, int face, Vector3 halfSize, byte[] surfaces) {
            const int cells = BoxCoverage.Cells;
            int axis = face / 2;
            float depthStep = 2f * Mathf.Max(halfSize[axis], 1e-6f) / BoxCoverage.Deepest;
            // The largest depth difference, in coverage steps, between neighbours along u and along v that one surface
            // allows: the slope over a cell's width, and two steps for the rounding of each depth.
            float cellU = 2f * halfSize[(axis + 1) % 3] / cells;
            float cellV = 2f * halfSize[(axis + 2) % 3] / cells;
            float toleranceU = SlopeCells * cellU / depthStep + 2f;
            float toleranceV = SlopeCells * cellV / depthStep + 2f;

            var depths = new int[cells * cells];
            var labels = new int[cells * cells];
            for (int v = 0; v < cells; v++) {
                for (int u = 0; u < cells; u++) {
                    depths[v * cells + u] = BoxCoverage.Depth(coverage, box, face, u, v);
                    labels[v * cells + u] = -1;
                }
            }

            // Flood fill, in scan order, so the numbering is the same every time.
            int count = 0;
            var stack = new Stack<int>();
            for (int start = 0; start < labels.Length; start++) {
                if (labels[start] >= 0 || depths[start] == BoxCoverage.Empty) {
                    continue;
                }
                labels[start] = count;
                stack.Push(start);
                while (stack.Count > 0) {
                    int cell = stack.Pop();
                    int u = cell % cells, v = cell / cells;
                    Join(cell, u > 0 ? cell - 1 : -1, toleranceU);
                    Join(cell, u < cells - 1 ? cell + 1 : -1, toleranceU);
                    Join(cell, v > 0 ? cell - cells : -1, toleranceV);
                    Join(cell, v < cells - 1 ? cell + cells : -1, toleranceV);
                }
                count++;
            }

            void Join(int cell, int neighbour, float tolerance) {
                if (neighbour < 0 || labels[neighbour] >= 0 || depths[neighbour] == BoxCoverage.Empty
                    || Mathf.Abs(depths[neighbour] - depths[cell]) > tolerance) {
                    return;
                }
                labels[neighbour] = labels[cell];
                stack.Push(neighbour);
            }

            count = JoinSpecks(depths, labels, count);
            for (int i = 0; i < labels.Length; i++) {
                surfaces[i] = labels[i] < 0 ? None : (byte)Mathf.Min(labels[i], MaxPerFace - 1);
            }
            return Mathf.Min(count, MaxPerFace);
        }

        /// <summary>
        /// Moves the cells of every surface of at most <see cref="SpeckCells"/> cells into the neighbouring surface whose
        /// depth is closest, where it has one, then numbers the surfaces left from 0 in order. Returns how many are left.
        /// </summary>
        static int JoinSpecks(int[] depths, int[] labels, int count) {
            const int cells = BoxCoverage.Cells;
            var size = new int[count];
            foreach (int label in labels) {
                if (label >= 0) {
                    size[label]++;
                }
            }
            // The cells of each speck, found once: a speck has at most SpeckCells of them.
            var speckCells = new List<int>[count];
            for (int cell = 0; cell < labels.Length; cell++) {
                int label = labels[cell];
                if (label >= 0 && size[label] <= SpeckCells) {
                    (speckCells[label] ??= new List<int>(SpeckCells)).Add(cell);
                }
            }
            for (int label = 0; label < count; label++) {
                List<int> own = speckCells[label];
                if (own == null) {
                    continue;
                }
                // The closest-depth neighbouring cell of a surface larger than a speck, around any cell of this one.
                int best = -1, bestDifference = int.MaxValue;
                foreach (int cell in own) {
                    int u = cell % cells, v = cell / cells;
                    Consider(u > 0 ? cell - 1 : -1, cell);
                    Consider(u < cells - 1 ? cell + 1 : -1, cell);
                    Consider(v > 0 ? cell - cells : -1, cell);
                    Consider(v < cells - 1 ? cell + cells : -1, cell);
                }
                if (best < 0) {
                    continue;
                }
                int into = labels[best];
                foreach (int cell in own) {
                    labels[cell] = into;
                }
                size[into] += size[label];
                size[label] = 0;

                void Consider(int neighbour, int from) {
                    if (neighbour < 0 || labels[neighbour] < 0 || labels[neighbour] == label || size[labels[neighbour]] <= SpeckCells) {
                        return;
                    }
                    int difference = Mathf.Abs(depths[neighbour] - depths[from]);
                    if (difference < bestDifference) {
                        bestDifference = difference;
                        best = neighbour;
                    }
                }
            }
            var renumbered = new int[count];
            int left = 0;
            for (int label = 0; label < count; label++) {
                renumbered[label] = size[label] > 0 ? left++ : -1;
            }
            for (int cell = 0; cell < labels.Length; cell++) {
                if (labels[cell] >= 0) {
                    labels[cell] = renumbered[labels[cell]];
                }
            }
            return left;
        }

        /// <summary>The patch a cell belongs to along one side of a face divided into <paramref name="patches"/>: the one its centre lies in.</summary>
        public static int PatchOfCell(int cell, int patches) => (2 * cell + 1) * patches / (2 * BoxCoverage.Cells);

        /// <summary>The first cell of a patch along one side: the first whose centre lies in it. Patch count gives the end.</summary>
        public static int FirstCellOfPatch(int patch, int patches) => (2 * BoxCoverage.Cells * patch + patches - 1) / (2 * patches);
    }
}
