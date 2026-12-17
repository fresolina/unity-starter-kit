using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Lying snow: soft drifts, ripples left by the wind, a grainy crust that glints, and what has fallen on it from the
    /// trees. It has no joints or courses, so it starts anywhere, and is drawn per pixel or baked into textures.
    /// </summary>
    [Serializable]
    public class SnowGenerator : SurfaceGenerator {
        const int Texels = 2048;

        [Tooltip("The metres the texture covers each way before it repeats.")]
        public float Covered = 3f;
        public Color Snow = new Color(0.82f, 0.85f, 0.90f);
        [Tooltip("The bluer snow of the hollows.")]
        public Color Shade = new Color(0.64f, 0.71f, 0.84f);
        [Tooltip("Needles and bits of twig on the snow.")]
        public Color Debris = new Color(0.30f, 0.22f, 0.13f);
        [Range(0f, 1f), Tooltip("How deep its drifts and hollows are.")]
        public float Drifts = 0.6f;
        [Range(0f, 1f), Tooltip("Ripples across it from the wind.")]
        public float Wind = 0.4f;
        [Range(0f, 1f), Tooltip("How much has fallen on it from the trees.")]
        public float Litter = 0.16f;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Snow";

        public override string PixelShaderResource => "ProceduralMaterials/Snow Lit";

        public override bool PixelShaderReadsDetail => false;

        public override Color MeanColour => Color.Lerp(Snow, Shade, 0.3f);

        public override Vector2 HeightRange => new Vector2(-0.04f, 0.04f);

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = Vector2.one * Mathf.Max(Covered, 0.5f),
            TileTexels = new Vector2Int(Texels, Texels),
            MaxStretch = Vector2.zero,
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = PatternUp.Level,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_Snow", Snow);
            material.SetColor("_Shade", Shade);
            material.SetColor("_Debris", Debris);
            material.SetVector("_Look", new Vector4(Drifts, Wind, Litter, 0f));
        }
    }
}
