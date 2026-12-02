using UnityEngine;

namespace Acurati.SimpleGi {
    /// <summary>
    /// How a box's faces are divided into texel patches. Mirrors the patch functions in ShaderLibrary/SimpleGiBoxes.hlsl:
    /// keep them identical.
    /// <para>
    /// A box has a texel count along each of its axes. Face f lies across the box's axes u = (a + 1) % 3 and
    /// v = (a + 2) % 3, where a = f / 2, as a grid of count[u] x count[v] patches, row by row (u fastest), faces in
    /// order 0..5. The inside of an open box's faces has one texel per patch in that order; the outside has one per
    /// connected surface in each patch (<see cref="TexelLayout"/>), which is one per patch when a face sees one surface.
    /// </para>
    /// </summary>
    static class FaceTexels {
        /// <summary>The most texels along one side of a face: each count is stored in 8 bits.</summary>
        public const int MaxPerSide = 255;

        /// <summary>Texels along each box axis: the box's size in texels of <paramref name="texelSize"/>, at least 1.</summary>
        public static Vector3Int Counts(Vector3 halfSize, float texelSize, int maxPerSide) {
            int max = Mathf.Clamp(maxPerSide, 1, MaxPerSide);
            return new Vector3Int(Along(halfSize.x), Along(halfSize.y), Along(halfSize.z));

            int Along(float half) => Mathf.Clamp(Mathf.CeilToInt(2f * half / Mathf.Max(texelSize, 1e-4f) - 1e-4f), 1, max);
        }

        /// <summary>The face's grid: texels along u (x) and along v (y).</summary>
        public static Vector2Int Grid(Vector3Int counts, int face) {
            int axis = face / 2;
            return new Vector2Int(counts[(axis + 1) % 3], counts[(axis + 2) % 3]);
        }

        public static int CountInFace(Vector3Int counts, int face) {
            Vector2Int grid = Grid(counts, face);
            return grid.x * grid.y;
        }

        /// <summary>Texels on one side (outside, or inside) of all six faces.</summary>
        public static int CountInBox(Vector3Int counts) =>
            2 * (counts.y * counts.z + counts.z * counts.x + counts.x * counts.y);

        /// <summary>All of a box's texels: the outside of its faces, and for an open box their inside after it.</summary>
        public static int CountInBox(Vector3Int counts, bool open) => CountInBox(counts) * (open ? 2 : 1);

        /// <summary>The first texel of a face, counted from the box's first texel.</summary>
        public static int FirstInFace(Vector3Int counts, int face) {
            int first = 0;
            for (int f = 0; f < face; f++) {
                first += CountInFace(counts, f);
            }
            return first;
        }

        /// <summary>The counts as the shader reads them: 8 bits each, x lowest, and whether the box is open in bit 24.</summary>
        public static uint Pack(Vector3Int counts, bool open = false) =>
            (uint)counts.x | ((uint)counts.y << 8) | ((uint)counts.z << 16) | (open ? 1u << 24 : 0u);
    }
}
