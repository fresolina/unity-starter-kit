using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// Hemi-octahedral directions: the hemisphere around a normal mapped onto the unit square, for a texel's visibility
    /// map. Mirrors TexelLinkedGiHemiOct in ShaderLibrary/TexelLinkedGiCommon.hlsl: keep them identical.
    /// </summary>
    static class HemiOct {
        /// <summary>
        /// A tangent and bitangent for a normal, the same on the CPU and the GPU: orthonormal, or the map would not be
        /// its own inverse. Near the vertical the tangent is +x made perpendicular to the normal.
        /// </summary>
        public static void Basis(Vector3 normal, out Vector3 tangent, out Vector3 bitangent) {
            tangent = Mathf.Abs(normal.y) < 0.99f
                ? Vector3.Normalize(Vector3.Cross(Vector3.up, normal))
                : Vector3.Normalize(new Vector3(1f, 0f, 0f) - normal * normal.x);
            bitangent = Vector3.Cross(normal, tangent);
        }

        /// <summary>A direction's place on the map, 0-1 on each axis. Directions below the hemisphere land on its edge.</summary>
        public static Vector2 Encode(Vector3 direction, Vector3 normal) {
            Basis(normal, out Vector3 tangent, out Vector3 bitangent);
            var l = new Vector3(Vector3.Dot(direction, tangent), Vector3.Dot(direction, bitangent), Mathf.Max(Vector3.Dot(direction, normal), 0f));
            l /= Mathf.Abs(l.x) + Mathf.Abs(l.y) + l.z + 1e-12f;
            return new Vector2(l.x + l.y, l.x - l.y) * 0.5f + new Vector2(0.5f, 0.5f);
        }

        /// <summary>The direction at a place on the map: the inverse of <see cref="Encode"/>.</summary>
        public static Vector3 Decode(Vector2 uv, Vector3 normal) {
            Basis(normal, out Vector3 tangent, out Vector3 bitangent);
            Vector2 o = uv * 2f - Vector2.one;
            float x = (o.x + o.y) * 0.5f;
            float y = (o.x - o.y) * 0.5f;
            float z = Mathf.Max(1f - Mathf.Abs(x) - Mathf.Abs(y), 0f);
            return Vector3.Normalize(tangent * x + bitangent * y + normal * z);
        }

        /// <summary>The cell of a map with <paramref name="cells"/> per side that a direction falls in.</summary>
        public static int Cell(Vector3 direction, Vector3 normal, int cells) {
            Vector2 uv = Encode(direction, normal);
            int x = Mathf.Clamp((int)(uv.x * cells), 0, cells - 1);
            int y = Mathf.Clamp((int)(uv.y * cells), 0, cells - 1);
            return y * cells + x;
        }

        /// <summary>The direction through the centre of a cell.</summary>
        public static Vector3 CellCentre(int cell, Vector3 normal, int cells) =>
            Decode(new Vector2((cell % cells + 0.5f) / cells, (cell / cells + 0.5f) / cells), normal);
    }
}
