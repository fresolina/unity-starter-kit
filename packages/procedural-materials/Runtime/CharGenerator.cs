using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Charred wood, cracked into blocks as fire leaves it, with ash on it and embers glowing in the cracks: logs in a
    /// hearth, a burnt beam or a camp fire. Its grain runs up the texture. It has an emission map. It can be worked out in every
    /// pixel, which keeps the cracks sharp close up, or baked into textures. A curved mesh needs UVs in metres, v along the grain,
    /// and <see cref="OwnUvs"/>.
    /// </summary>
    [Serializable]
    public class CharGenerator : SurfaceGenerator {
        const int Texels = 1024;

        [Tooltip("The metres the texture covers each way before it repeats.")]
        public float Covered = 0.5f;
        public Color Colour = new Color(0.12f, 0.11f, 0.10f);
        [Tooltip("The graphite shine of some of the blocks.")]
        public Color Sheen = new Color(0.27f, 0.27f, 0.29f);
        public Color Ash = new Color(0.62f, 0.60f, 0.57f);
        [Tooltip("The colour of an ember, hottest at the bottom of a crack.")]
        public Color Ember = new Color(1f, 0.45f, 0.08f);
        [Range(0f, 1f), Tooltip("How deep and wide the cracks are.")]
        public float Cracks = 0.7f;
        [Range(0f, 1f), Tooltip("Pale ash on the blocks.")]
        public float Ashen = 0.35f;
        [Range(0f, 1f), Tooltip("How much of it still glows. 0 has burnt out.")]
        public float Embers = 0.5f;
        [Range(0f, 8f), Tooltip("How bright the embers are.")]
        public float Brightness = 3f;
        [Tooltip("Laid by the mesh's own UVs, which must be in metres, instead of by its flat faces.")]
        public bool OwnUvs;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Char";

        public override string PixelShaderResource => "ProceduralMaterials/Char Lit";

        public override bool PixelShaderReadsDetail => false;

        public override ExtraMap ExtraMap => ExtraMap.Emission;

        public override float Glow => Brightness;

        public override Color MeanColour => Color.Lerp(Colour, Ash, 0.3f * Ashen);

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = Vector2.one * Mathf.Max(Covered, 0.1f),
            TileTexels = new Vector2Int(Texels, Texels),
            MaxStretch = Vector2.zero,
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = OwnUvs ? PatternUp.Mesh : PatternUp.AlongLongest,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_Colour", Colour);
            material.SetColor("_Sheen", Sheen);
            material.SetColor("_Ash", Ash);
            material.SetColor("_Ember", Ember);
            material.SetVector("_Look", new Vector4(Cracks, Ashen, Embers, 0f));
            // For the per pixel shader, which lights it itself; a baked surface has it in its Emission Color.
            material.SetFloat("_Glow", Brightness);
        }
    }
}
