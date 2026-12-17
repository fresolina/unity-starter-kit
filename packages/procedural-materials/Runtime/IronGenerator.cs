using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Iron, from black forged iron with hammer marks to iron that rust has all but taken: hinges, stoves, tools and old
    /// drums. It has a metal map, rust being no metal, and starts anywhere, and is drawn per pixel or baked into textures. A curved mesh
    /// needs UVs in metres and <see cref="OwnUvs"/>.
    /// </summary>
    [Serializable]
    public class IronGenerator : SurfaceGenerator {
        const int Texels = 1024;

        [Tooltip("The metres the texture covers each way before it repeats.")]
        public float Covered = 1f;
        [Tooltip("The iron where it is rubbed bright.")]
        public Color Bare = new Color(0.62f, 0.60f, 0.57f);
        [Tooltip("The dark skin that forging and time leave on it.")]
        public Color Black = new Color(0.31f, 0.30f, 0.30f);
        public Color Rust = new Color(0.46f, 0.25f, 0.13f);
        [Range(0f, 1f), Tooltip("How much of it has rusted.")]
        public float Rusting = 0.3f;
        [Range(0f, 1f), Tooltip("Dents from the hammer.")]
        public float Hammered = 0.6f;
        [Range(0f, 1f), Tooltip("Bright patches and scratches where it is handled and rubbed.")]
        public float Wear = 0.4f;
        [Range(0f, 1f), Tooltip("Small pits, more of them where it has rusted.")]
        public float Pitting = 0.4f;
        [Tooltip("Laid by the mesh's own UVs, which must be in metres, instead of by its flat faces.")]
        public bool OwnUvs;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Iron";

        public override string PixelShaderResource => "ProceduralMaterials/Iron Lit";

        public override bool PixelShaderReadsDetail => false;

        public override ExtraMap ExtraMap => ExtraMap.Metallic;

        public override Color MeanColour => Color.Lerp(Black, Rust, Rusting);

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = Vector2.one * Mathf.Max(Covered, 0.2f),
            TileTexels = new Vector2Int(Texels, Texels),
            MaxStretch = Vector2.zero,
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = OwnUvs ? PatternUp.Mesh : PatternUp.Level,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_Bare", Bare);
            material.SetColor("_Black", Black);
            material.SetColor("_Rust", Rust);
            material.SetVector("_Look", new Vector4(Rusting, Hammered, Wear, Pitting));
        }
    }
}
