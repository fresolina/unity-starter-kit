using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Grass seen from above: tufts of curved blades, some dry, with clover among them and soil where it grows thin. It is
    /// flat ground, not blades that stand up. It has no joints or courses, so it starts anywhere, and is drawn per pixel or baked into
    /// textures.
    /// </summary>
    [Serializable]
    public class GrassGenerator : SurfaceGenerator {
        const int Texels = 2048;

        [Tooltip("The metres the texture covers each way before it repeats.")]
        public float Covered = 2f;
        public Color Soil = new Color(0.22f, 0.17f, 0.11f);
        public Color Green = new Color(0.24f, 0.36f, 0.10f);
        [Tooltip("The yellower green of young and sunlit blades.")]
        public Color Young = new Color(0.45f, 0.52f, 0.17f);
        [Tooltip("Last year's dead blades.")]
        public Color Dry = new Color(0.58f, 0.51f, 0.27f);
        [Range(0f, 1f), Tooltip("How thickly it grows.")]
        public float Density = 0.85f;
        [Range(0f, 1f), Tooltip("How many of its blades are dry.")]
        public float DryAmount = 0.2f;
        [Range(0f, 1f), Tooltip("Patches of clover.")]
        public float Clover = 0.3f;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Grass";

        public override string PixelShaderResource => "ProceduralMaterials/Grass Lit";

        public override bool PixelShaderReadsDetail => false;

        public override Color MeanColour => Color.Lerp(Soil, Color.Lerp(Color.Lerp(Green, Young, 0.3f), Dry, DryAmount),
            0.4f + 0.5f * Density);

        public override Vector2 HeightRange => new Vector2(-0.02f, 0.03f);

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = Vector2.one * Mathf.Max(Covered, 0.5f),
            TileTexels = new Vector2Int(Texels, Texels),
            MaxStretch = Vector2.zero,
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = PatternUp.Level,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_Soil", Soil);
            material.SetColor("_Green", Green);
            material.SetColor("_Young", Young);
            material.SetColor("_Dry", Dry);
            material.SetVector("_Look", new Vector4(Density, DryAmount, Clover, 0f));
        }
    }
}
