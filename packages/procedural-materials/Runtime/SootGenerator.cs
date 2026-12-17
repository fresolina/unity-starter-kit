using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Rough stonework blackened by smoke, as round a fireplace and up a chimney: soot in velvet layers and in trails that
    /// run up the wall, stone showing through where it was rubbed, and glossy creosote glaze. Smoke runs up, so a wall is
    /// laid level. It has no joints to match, so it starts anywhere. Per pixel or baked into textures.
    /// </summary>
    [Serializable]
    public class SootGenerator : SurfaceGenerator {
        const int Texels = 1024;

        [Tooltip("The metres the texture covers each way before it repeats.")]
        public float Covered = 1.2f;
        public Color Soot = new Color(0.055f, 0.050f, 0.045f);
        [Tooltip("The stone that shows through where the soot is thin.")]
        public Color Stone = new Color(0.25f, 0.23f, 0.20f);
        [Tooltip("The mortar between the stones, under the soot.")]
        public Color Mortar = new Color(0.20f, 0.18f, 0.16f);
        [Range(0f, 1f), Tooltip("How much of the stone the soot covers.")]
        public float Coverage = 0.62f;
        [Range(0f, 1f), Tooltip("Trails of thicker soot, and of thinner, that run up the wall.")]
        public float Trails = 0.6f;
        [Range(0f, 1f), Tooltip("Glossy black creosote, as in a chimney.")]
        public float Glaze = 0.3f;
        [Range(0f, 1f), Tooltip("How far the stones stand out from the mortar.")]
        public float Relief = 0.6f;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Soot";

        public override string PixelShaderResource => "ProceduralMaterials/Soot Lit";

        public override bool PixelShaderReadsDetail => false;

        public override Color MeanColour => Color.Lerp(Stone, Soot, 0.4f + 0.55f * Coverage);

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = Vector2.one * Mathf.Max(Covered, 0.5f),
            TileTexels = new Vector2Int(Texels, Texels),
            MaxStretch = Vector2.zero,
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = PatternUp.Level,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_Soot", Soot);
            material.SetColor("_Stone", Stone);
            material.SetColor("_Mortar", Mortar);
            material.SetVector("_Look", new Vector4(Coverage, Trails, Glaze, Relief));
        }
    }
}
