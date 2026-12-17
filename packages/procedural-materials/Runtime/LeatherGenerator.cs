using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Leather as use leaves it, for boots, straps, bags, saddles and chairs: a pebbled grain, folds where the hide bends,
    /// and tops rubbed pale. It starts anywhere, and is drawn per pixel or baked into textures. A curved mesh needs UVs in metres and
    /// <see cref="OwnUvs"/>.
    /// </summary>
    [Serializable]
    public class LeatherGenerator : SurfaceGenerator {
        const int Texels = 1024;

        [Tooltip("The metres the texture covers each way before it repeats.")]
        public float Covered = 0.5f;
        public Color Colour = new Color(0.36f, 0.21f, 0.12f);
        [Tooltip("The colour where the finish is rubbed off.")]
        public Color Rubbed = new Color(0.54f, 0.36f, 0.21f);
        [Tooltip("The metres from one pebble of the grain to the next.")]
        public float Grain = 0.0036f;
        [Range(0f, 1f), Tooltip("How deep the grain is.")]
        public float Pebbling = 0.7f;
        [Range(0f, 1f), Tooltip("Folds where the hide has bent.")]
        public float Creases = 0.55f;
        [Range(0f, 1f), Tooltip("Patches rubbed pale by use.")]
        public float Wear = 0.45f;
        [Range(0f, 1f), Tooltip("How shiny the finish is.")]
        public float Gloss = 0.55f;
        [Tooltip("Laid by the mesh's own UVs, which must be in metres, instead of by its flat faces.")]
        public bool OwnUvs;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Leather";

        public override string PixelShaderResource => "ProceduralMaterials/Leather Lit";

        public override bool PixelShaderReadsDetail => false;

        public override Color MeanColour => Color.Lerp(Colour, Rubbed, 0.4f * Wear);

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = Vector2.one * Mathf.Max(Covered, 0.1f),
            TileTexels = new Vector2Int(Texels, Texels),
            MaxStretch = Vector2.zero,
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = OwnUvs ? PatternUp.Mesh : PatternUp.Level,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_Colour", Colour);
            material.SetColor("_Rubbed", Rubbed);
            material.SetVector("_Look", new Vector4(Mathf.Max(Grain, 0.001f), Pebbling, Creases, Wear));
            material.SetFloat("_Gloss", Gloss);
        }
    }
}
