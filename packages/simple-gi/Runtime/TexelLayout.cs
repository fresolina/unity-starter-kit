using System.Collections.Generic;
using UnityEngine;

namespace Acurati.SimpleGi {
    /// <summary>
    /// Where every texel of the face cache lies and what it is, and the tables the shaders find texels with. Mirrors
    /// ShaderLibrary/SimpleGiSurfaces.hlsl: keep them identical.
    /// <para>
    /// A box's texels are its faces' outside texels, then for an open box their inside texels. Outside: faces 0..5,
    /// each face's patches (its texel grid, <see cref="FaceTexels"/>) row by row with u fastest, and within a patch a
    /// texel per connected surface among its cells (<see cref="FaceSurfaces"/>), by surface number. A face whose cells
    /// make one surface has exactly one texel per patch, as before surfaces. A patch whose cells see nothing has one
    /// texel of no surface, gathered on the face itself, for slivers of the mesh its coverage missed.
    /// Inside: one texel per patch, laid out as <see cref="FaceTexels"/> says, and gathered from the face itself.
    /// </para>
    /// <para>
    /// Each box's part (<see cref="Box"/>) depends only on that box, and labelling its surfaces is most of the cost, so
    /// it is built once per box and kept: the layout of a scene with boxes added or removed joins the parts again.
    /// </para>
    /// </summary>
    sealed class TexelLayout {
        // TexelInfo, x: the face (bits 0-2), inside (bit 3), the surface (bits 4-11), the patch's u (12-19) and v (20-27).
        const int InsideBit = 1 << 3;
        const int SurfaceShift = 4;
        const int PatchUShift = 12;
        const int PatchVShift = 20;
        // TexelInfo, y: the seed cell's u (bits 0-7) and v (8-15), and the texel's box (16-31).
        const int BoxShift = 16;
        /// <summary>The most boxes a layout holds: a texel's box is 16 bits of its info.</summary>
        public const int MaxBoxes = 1 << 16;

        /// <summary>
        /// One box's part of the layout, with its texels counted from the box's own first texel: what its coverage, texel
        /// counts and size give, wherever the box ends up in the cache.
        /// </summary>
        public sealed class Box {
            public Vector3Int Counts { get; }
            public bool Open { get; }
            /// <summary>Its outside texels, all faces.</summary>
            public int OutsideTexels { get; }
            /// <summary>All its texels: the outside of its faces, and their inside too if it is open.</summary>
            public int Texels => OutsideTexels + (Open ? FaceTexels.CountInBox(Counts) : 0);
            /// <summary>Per face: its first outside texel, from the box's first texel.</summary>
            internal readonly int[] FaceFirst = new int[GpuBox.FacesPerBox];
            /// <summary>Per patch: its first texel from the box's first texel, and its texel count and surfaces (as <see cref="PatchTexels"/>).</summary>
            internal readonly uint[] Patches;
            /// <summary>Per texel, as <see cref="TexelInfo"/>.</summary>
            internal readonly uint[] Info;
            /// <summary>Its cells' surfaces, <see cref="BoxCoverage.WordsPerBox"/> words.</summary>
            internal readonly uint[] CellSurfaces = new uint[BoxCoverage.WordsPerBox];
            /// <summary>Its coverage, <see cref="BoxCoverage.WordsPerBox"/> words.</summary>
            internal readonly uint[] Coverage = new uint[BoxCoverage.WordsPerBox];

            /// <summary>
            /// The part of box <paramref name="index"/> in <paramref name="coverage"/>, with these texel counts, open flag and
            /// half size (lets surfaces be told apart in metres).
            /// </summary>
            public Box(Vector3Int counts, bool open, uint[] coverage, int index, Vector3 halfSize) {
                Counts = counts;
                Open = open;
                System.Array.Copy(coverage, index * BoxCoverage.WordsPerBox, Coverage, 0, BoxCoverage.WordsPerBox);
                var patches = new List<uint>();
                var info = new List<uint>();
                var surfaces = new byte[BoxCoverage.Cells * BoxCoverage.Cells];
                var inPatch = new List<PatchSurface>(8);
                int outside = 0;
                for (int face = 0; face < GpuBox.FacesPerBox; face++) {
                    FaceFirst[face] = outside;
                    FaceSurfaces.Label(coverage, index, face, halfSize, surfaces);
                    Vector2Int grid = FaceTexels.Grid(counts, face);
                    for (int pv = 0; pv < grid.y; pv++) {
                        for (int pu = 0; pu < grid.x; pu++) {
                            CollectSurfaces(coverage, index, face, surfaces, grid, pu, pv, inPatch);
                            AddFaceTexelIfEmpty(grid, pu, pv, inPatch);
                            uint patchSurfaces = (uint)inPatch.Count;
                            for (int k = 0; k < inPatch.Count; k++) {
                                if (k < 3) {
                                    patchSurfaces |= (uint)inPatch[k].Surface << (8 * (k + 1));
                                }
                                info.Add((uint)face | ((uint)inPatch[k].Surface << SurfaceShift)
                                    | ((uint)pu << PatchUShift) | ((uint)pv << PatchVShift));
                                info.Add((uint)(inPatch[k].SeedCell % BoxCoverage.Cells) | ((uint)(inPatch[k].SeedCell / BoxCoverage.Cells) << 8));
                            }
                            patches.Add((uint)outside);
                            patches.Add(patchSurfaces);
                            outside += inPatch.Count;
                        }
                    }
                    StoreSurfaces(face, surfaces);
                }
                OutsideTexels = outside;
                if (open) {
                    for (int face = 0; face < GpuBox.FacesPerBox; face++) {
                        Vector2Int grid = FaceTexels.Grid(counts, face);
                        for (int pv = 0; pv < grid.y; pv++) {
                            for (int pu = 0; pu < grid.x; pu++) {
                                info.Add((uint)face | InsideBit | ((uint)FaceSurfaces.None << SurfaceShift)
                                    | ((uint)pu << PatchUShift) | ((uint)pv << PatchVShift));
                                info.Add(0u);
                            }
                        }
                    }
                }
                Patches = patches.ToArray();
                Info = info.ToArray();
            }

            void StoreSurfaces(int face, byte[] surfaces) {
                int first = face * BoxCoverage.WordsPerFace;
                for (int word = 0; word < BoxCoverage.WordsPerFace; word++) {
                    CellSurfaces[first + word] = surfaces[word * 4] | ((uint)surfaces[word * 4 + 1] << 8)
                        | ((uint)surfaces[word * 4 + 2] << 16) | ((uint)surfaces[word * 4 + 3] << 24);
                }
            }
        }

        readonly Box[] _boxes;
        readonly int[] _firstTexels;

        /// <summary>Every box's texels, outside and inside.</summary>
        public int TexelCount { get; }
        /// <summary>Per box: its first texel, and its packed texel counts and whether it is open (FaceTexels.Pack). Two words each.</summary>
        public uint[] BoxTexels { get; }
        /// <summary>Per box: its first patch entry, and how many outside texels it has. Two words each.</summary>
        public uint[] BoxPatches { get; }
        /// <summary>
        /// Per patch of every box's faces, in texel order: its first texel; its texel count (bits 0-7) and the surfaces of
        /// its first three texels (8 bits each from bit 8). Two words each.
        /// </summary>
        public uint[] PatchTexels { get; }
        /// <summary>
        /// Per texel: its face, side, surface and patch; and a cell of its surface in its patch (u | v &lt;&lt; 8) with its box
        /// in the top 16 bits. Two words each.
        /// </summary>
        public uint[] TexelInfo { get; }
        /// <summary>Each cell's surface, a byte, laid out as the coverage (<see cref="BoxCoverage.WordsPerBox"/> words per box).</summary>
        public uint[] CellSurfaces { get; }
        /// <summary>Every box's coverage (<see cref="BoxCoverage"/>), as its part was built with.</summary>
        public uint[] Coverage { get; }

        /// <summary>
        /// The layout for boxes with these texel counts, open flags and coverage; <paramref name="halfSizes"/> (null for
        /// unit cubes) lets surfaces be told apart in metres.
        /// </summary>
        public TexelLayout(Vector3Int[] counts, bool[] open, uint[] coverage, Vector3[] halfSizes)
            : this(CreateBoxes(counts, open, coverage, halfSizes)) { }

        /// <summary>The layout of these boxes' parts, in this order.</summary>
        public TexelLayout(IReadOnlyList<Box> boxes) {
            int count = boxes.Count;
            if (count > MaxBoxes) {
                throw new System.ArgumentException($"A texel layout holds at most {MaxBoxes} boxes, not {count}: a texel's box is 16 bits.", nameof(boxes));
            }
            _boxes = new Box[count];
            _firstTexels = new int[count];
            BoxTexels = new uint[Mathf.Max(count, 1) * 2];
            BoxPatches = new uint[Mathf.Max(count, 1) * 2];
            CellSurfaces = new uint[Mathf.Max(count, 1) * BoxCoverage.WordsPerBox];
            Coverage = new uint[Mathf.Max(count, 1) * BoxCoverage.WordsPerBox];
            int patchWords = 0;
            int infoWords = 0;
            for (int i = 0; i < count; i++) {
                patchWords += boxes[i].Patches.Length;
                infoWords += boxes[i].Info.Length;
            }
            // A buffer cannot be empty: an empty scene still gets one (unused) entry.
            PatchTexels = new uint[Mathf.Max(patchWords, 2)];
            TexelInfo = new uint[Mathf.Max(infoWords, 2)];

            int texel = 0;
            int patchWord = 0;
            int infoWord = 0;
            for (int i = 0; i < count; i++) {
                Box box = boxes[i];
                _boxes[i] = box;
                _firstTexels[i] = texel;
                BoxTexels[i * 2] = (uint)texel;
                BoxTexels[i * 2 + 1] = FaceTexels.Pack(box.Counts, box.Open);
                BoxPatches[i * 2] = (uint)(patchWord / 2);
                BoxPatches[i * 2 + 1] = (uint)box.OutsideTexels;
                for (int p = 0; p < box.Patches.Length; p += 2) {
                    PatchTexels[patchWord + p] = box.Patches[p] + (uint)texel;
                    PatchTexels[patchWord + p + 1] = box.Patches[p + 1];
                }
                patchWord += box.Patches.Length;
                // Each texel's second word gets its box in its top 16 bits, so the tracing finds a texel's box in the word
                // it reads anyway. A part can land at another index after a refresh, so the index is added here.
                for (int w = 0; w < box.Info.Length; w += 2) {
                    TexelInfo[infoWord + w] = box.Info[w];
                    TexelInfo[infoWord + w + 1] = box.Info[w + 1] | ((uint)i << BoxShift);
                }
                infoWord += box.Info.Length;
                System.Array.Copy(box.CellSurfaces, 0, CellSurfaces, i * BoxCoverage.WordsPerBox, BoxCoverage.WordsPerBox);
                System.Array.Copy(box.Coverage, 0, Coverage, i * BoxCoverage.WordsPerBox, BoxCoverage.WordsPerBox);
                texel += box.Texels;
            }
            TexelCount = texel;
        }

        /// <summary>Each box's part, for boxes with these texel counts, open flags, coverage and half sizes (null for unit cubes).</summary>
        public static Box[] CreateBoxes(Vector3Int[] counts, bool[] open, uint[] coverage, Vector3[] halfSizes) {
            var boxes = new Box[counts.Length];
            for (int i = 0; i < boxes.Length; i++) {
                boxes[i] = new Box(counts[i], open != null && open[i], coverage, i, halfSizes != null ? halfSizes[i] : Vector3.one);
            }
            return boxes;
        }

        public int BoxCount => _boxes.Length;

        /// <summary>A box's part of the layout.</summary>
        public Box PartOf(int box) => _boxes[box];

        /// <summary>A box's first texel.</summary>
        public int FirstTexel(int box) => _firstTexels[box];

        /// <summary>A box's outside texels, all faces.</summary>
        public int OutsideTexels(int box) => _boxes[box].OutsideTexels;

        /// <summary>The first outside texel of a face, counted from the box's first texel.</summary>
        public int FirstOutsideInFace(int box, int face) => _boxes[box].FaceFirst[face];

        /// <summary>The surface a face's cell belongs to, or <see cref="FaceSurfaces.None"/>.</summary>
        public byte SurfaceOf(int box, int face, int u, int v) {
            int cell = v * BoxCoverage.Cells + u;
            return (byte)(CellSurfaces[box * BoxCoverage.WordsPerBox + face * BoxCoverage.WordsPerFace + cell / 4] >> (8 * (cell % 4)));
        }

        struct PatchSurface {
            public byte Surface;
            public int Cells;
            public long DepthSum;
            public int SeedCell;
        }

        /// <summary>
        /// The surfaces among a patch's cells, by surface number, at most <see cref="FaceSurfaces.MaxTexelsPerPatch"/>:
        /// the cells of any smaller surface beyond them join the kept surface nearest in depth, in this patch only.
        /// </summary>
        static void CollectSurfaces(uint[] coverage, int box, int face, byte[] surfaces, Vector2Int grid, int pu, int pv,
            List<PatchSurface> inPatch) {
            inPatch.Clear();
            int u0 = FaceSurfaces.FirstCellOfPatch(pu, grid.x), u1 = FaceSurfaces.FirstCellOfPatch(pu + 1, grid.x);
            int v0 = FaceSurfaces.FirstCellOfPatch(pv, grid.y), v1 = FaceSurfaces.FirstCellOfPatch(pv + 1, grid.y);
            for (int v = v0; v < v1; v++) {
                for (int u = u0; u < u1; u++) {
                    byte surface = surfaces[v * BoxCoverage.Cells + u];
                    if (surface == FaceSurfaces.None) {
                        continue;
                    }
                    int depth = BoxCoverage.Depth(coverage, box, face, u, v);
                    int k = inPatch.Count - 1;
                    while (k >= 0 && inPatch[k].Surface != surface) {
                        k--;
                    }
                    if (k < 0) {
                        inPatch.Add(new PatchSurface { Surface = surface, Cells = 1, DepthSum = depth, SeedCell = v * BoxCoverage.Cells + u });
                    } else {
                        PatchSurface s = inPatch[k];
                        s.Cells++;
                        s.DepthSum += depth;
                        inPatch[k] = s;
                    }
                }
            }
            if (inPatch.Count > FaceSurfaces.MaxTexelsPerPatch) {
                inPatch.Sort((a, b) => b.Cells != a.Cells ? b.Cells.CompareTo(a.Cells) : a.Surface.CompareTo(b.Surface));
                for (int dropped = FaceSurfaces.MaxTexelsPerPatch; dropped < inPatch.Count; dropped++) {
                    float depth = (float)inPatch[dropped].DepthSum / inPatch[dropped].Cells;
                    int into = 0;
                    for (int kept = 1; kept < FaceSurfaces.MaxTexelsPerPatch; kept++) {
                        if (Mathf.Abs(MeanDepth(inPatch[kept]) - depth) < Mathf.Abs(MeanDepth(inPatch[into]) - depth)) {
                            into = kept;
                        }
                    }
                    for (int v = v0; v < v1; v++) {
                        for (int u = u0; u < u1; u++) {
                            if (surfaces[v * BoxCoverage.Cells + u] == inPatch[dropped].Surface) {
                                surfaces[v * BoxCoverage.Cells + u] = inPatch[into].Surface;
                            }
                        }
                    }
                }
                inPatch.RemoveRange(FaceSurfaces.MaxTexelsPerPatch, inPatch.Count - FaceSurfaces.MaxTexelsPerPatch);
            }
            inPatch.Sort((a, b) => a.Surface.CompareTo(b.Surface));

            static float MeanDepth(PatchSurface s) => (float)s.DepthSum / s.Cells;
        }

        /// <summary>
        /// Gives a patch whose cells see no surface one texel of <see cref="FaceSurfaces.None"/>, gathered on the face
        /// itself. Points of the mesh can still lie there: a sliver thinner than a capture pixel (a skirting board along a
        /// building-long trim) leaves its cells empty, and the light just off the face is the best its pixels can read.
        /// A patch with no cells at all (more patches than cells) gets none.
        /// </summary>
        static void AddFaceTexelIfEmpty(Vector2Int grid, int pu, int pv, List<PatchSurface> inPatch) {
            int u0 = FaceSurfaces.FirstCellOfPatch(pu, grid.x), u1 = FaceSurfaces.FirstCellOfPatch(pu + 1, grid.x);
            int v0 = FaceSurfaces.FirstCellOfPatch(pv, grid.y), v1 = FaceSurfaces.FirstCellOfPatch(pv + 1, grid.y);
            if (inPatch.Count == 0 && u1 > u0 && v1 > v0) {
                inPatch.Add(new PatchSurface { Surface = FaceSurfaces.None, Cells = 0, SeedCell = v0 * BoxCoverage.Cells + u0 });
            }
        }
    }
}
