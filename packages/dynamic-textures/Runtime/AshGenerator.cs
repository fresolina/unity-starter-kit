using System;
using UnityEngine;

namespace Acurati.DynamicTextures {
    /// <summary>
    /// A bed of ash with pieces of charcoal in it and embers glowing under them: the floor of a hearth, a fire pit or a
    /// camp fire's ring. It has an emission map and starts anywhere. It can be worked out in every pixel, which keeps the
    /// charcoal and its cracks sharp close up, or baked into textures.
    /// </summary>
    [Serializable]
    public class AshGenerator : SurfaceGenerator {
        const int Texels = 1024;

        [Tooltip("The metres the texture covers each way before it repeats.")]
        public float Covered = 0.8f;
        public Color Ash = new Color(0.52f, 0.51f, 0.49f);
        [Tooltip("Ash in hollows and under the top of the bed.")]
        public Color Deep = new Color(0.30f, 0.29f, 0.28f);
        public Color Charcoal = new Color(0.10f, 0.09f, 0.085f);
        [Tooltip("The colour of an ember.")]
        public Color Ember = new Color(1f, 0.38f, 0.06f);
        [Range(0f, 1f), Tooltip("How much of the bed is pieces of charcoal.")]
        public float Pieces = 0.5f;
        [Range(0f, 1f), Tooltip("Mounds and drifts in the ash.")]
        public float Mounds = 0.6f;
        [Range(0f, 1f), Tooltip("How much still glows. 0 has burnt out.")]
        public float Embers = 0.35f;
        [Range(0f, 8f), Tooltip("How bright the embers are.")]
        public float Brightness = 3f;

        public override int Version => 1;

        public override string ShaderResource => "DynamicTextures/Ash";

        public override string PixelShaderResource => "DynamicTextures/Ash Lit";

        public override string FieldShaderResource => "DynamicTextures/Ash Field";

        public override ExtraMap ExtraMap => ExtraMap.Emission;

        public override float Glow => Brightness;

        public override Color MeanColour => Color.Lerp(Ash, Charcoal, 0.35f * Pieces);

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = Vector2.one * Mathf.Max(Covered, 0.2f),
            TileTexels = new Vector2Int(Texels, Texels),
            MaxStretch = Vector2.zero,
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = PatternUp.Level,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_Ash", Ash);
            material.SetColor("_Deep", Deep);
            material.SetColor("_Charcoal", Charcoal);
            material.SetColor("_Ember", Ember);
            material.SetVector("_Look", new Vector4(Pieces, Mounds, Embers, 0f));
            // For the per pixel shader, which lights it itself; a baked surface has it in its Emission Color.
            material.SetFloat("_Glow", Brightness);
        }
    }
}
