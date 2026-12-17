using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// The floor of a wood: dark soil under fallen needles and leaves, twigs, cones and clumps of moss. It has no joints or
    /// courses, so it starts anywhere, and is drawn per pixel or baked into textures.
    /// </summary>
    [Serializable]
    public class ForestFloorGenerator : SurfaceGenerator {
        const int Texels = 2048;

        [Tooltip("The metres the texture covers each way before it repeats.")]
        public float Covered = 2f;
        public Color Soil = new Color(0.19f, 0.14f, 0.10f);
        [Tooltip("Needles fallen this year.")]
        public Color Needle = new Color(0.55f, 0.37f, 0.18f);
        [Tooltip("Needles that have lain and greyed.")]
        public Color OldNeedle = new Color(0.36f, 0.29f, 0.21f);
        public Color Leaf = new Color(0.62f, 0.45f, 0.15f);
        [Tooltip("The browner of the fallen leaves.")]
        public Color OldLeaf = new Color(0.42f, 0.25f, 0.12f);
        public Color Twig = new Color(0.34f, 0.29f, 0.23f);
        public Color Cone = new Color(0.36f, 0.23f, 0.13f);
        public Color Moss = new Color(0.24f, 0.29f, 0.11f);
        [Range(0f, 1f), Tooltip("How thickly needles cover the soil.")]
        public float Needles = 0.85f;
        [Range(0f, 1f), Tooltip("How many leaves lie on it.")]
        public float Leaves = 0.3f;
        [Range(0f, 1f), Tooltip("How many twigs lie on it.")]
        public float Twigs = 0.45f;
        [Range(0f, 1f), Tooltip("How many cones lie on it.")]
        public float Cones = 0.3f;
        [Range(0f, 1f), Tooltip("How much of it is grown over with moss.")]
        public float Mosses = 0.3f;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/ForestFloor";

        public override string PixelShaderResource => "ProceduralMaterials/ForestFloor Lit";

        public override bool PixelShaderReadsDetail => false;

        public override Color MeanColour => Color.Lerp(Color.Lerp(Soil, Color.Lerp(Needle, OldNeedle, 0.5f), 0.6f * Needles),
            Color.Lerp(Leaf, OldLeaf, 0.5f), 0.2f * Leaves);

        public override Vector2 HeightRange => new Vector2(-0.02f, 0.04f);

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
            material.SetColor("_Needle", Needle);
            material.SetColor("_OldNeedle", OldNeedle);
            material.SetColor("_Leaf", Leaf);
            material.SetColor("_OldLeaf", OldLeaf);
            material.SetColor("_Twig", Twig);
            material.SetColor("_Cone", Cone);
            material.SetColor("_Moss", Moss);
            material.SetVector("_Look", new Vector4(Needles, Leaves, Twigs, Cones));
            material.SetFloat("_Mosses", Mosses);
        }
    }
}
