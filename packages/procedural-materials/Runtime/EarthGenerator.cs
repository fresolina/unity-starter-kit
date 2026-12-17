using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Earth: the packed floor of a cellar, a path or mud outdoors, gravel, or the dug wall of a tunnel. Trodden soil
    /// with grit, pebbles pressed into it, loose straws, damp patches and puddles, gravel and roots. It has no joints or
    /// courses, so it starts anywhere, and is drawn per pixel or baked into textures.
    /// </summary>
    [Serializable]
    public class EarthGenerator : SurfaceGenerator {
        const int Texels = 2048;

        [Tooltip("The metres the texture covers each way before it repeats.")]
        public float Covered = 2.4f;
        public Color Soil = new Color(0.30f, 0.23f, 0.17f);
        [Tooltip("The dry, pale earth of the trodden patches.")]
        public Color Dust = new Color(0.47f, 0.39f, 0.29f);
        public Color Pebble = new Color(0.45f, 0.40f, 0.33f);
        public Color Straw = new Color(0.62f, 0.50f, 0.27f);
        [Range(0f, 1f), Tooltip("How many pebbles lie in it.")]
        public float Pebbles = 0.35f;
        [Range(0f, 1f), Tooltip("How many loose straws lie on it.")]
        public float Straws = 0.3f;
        [Range(0f, 1f), Tooltip("Dark, damp patches.")]
        public float Damp = 0.35f;
        [Range(0f, 1f), Tooltip("How much of it is loose stones side by side, in the pebbles' colour.")]
        public float Gravel;
        [Range(0f, 1f), Tooltip("Water standing in the hollows.")]
        public float Puddles;
        [Range(0f, 1f), Tooltip("Roots through the earth, as in a dug wall. On a wall they hang down.")]
        public float Roots;
        public Color Root = new Color(0.50f, 0.37f, 0.24f);

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Earth";

        public override string PixelShaderResource => "ProceduralMaterials/Earth Lit";

        public override bool PixelShaderReadsDetail => false;

        public override Color MeanColour => Color.Lerp(Color.Lerp(Soil, Dust, 0.4f), Pebble, 0.15f * Pebbles + 0.6f * Gravel)
            * Mathf.Lerp(1f, 0.85f, Damp);

        public override Vector2 HeightRange => new Vector2(-0.02f, Roots > 0f || Gravel > 0f ? 0.03f : 0.02f);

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
            material.SetColor("_Dust", Dust);
            material.SetColor("_Pebble", Pebble);
            material.SetColor("_Straw", Straw);
            material.SetColor("_Root", Root);
            material.SetVector("_Look", new Vector4(Pebbles, Straws, Damp, 0f));
            material.SetVector("_More", new Vector4(Gravel, Puddles, Roots, 0f));
        }
    }
}
