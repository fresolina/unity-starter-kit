using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// An aged sheet of paper: yellowed and spotted, folded in thirds and halves, stained with rings of tea or water, and
    /// written on in lines of ink. The texture is one sheet, so a mesh that wants one sheet needs <see cref="OwnUvs"/>
    /// with UVs from 0 to 1 over it, and anything bigger shows the sheet again and again. It is drawn per pixel or baked into textures.
    /// </summary>
    [Serializable]
    public class PaperGenerator : SurfaceGenerator {
        const int Texels = 1024;

        [Tooltip("The metres the sheet is wide and high before it repeats.")]
        public float Covered = 0.3f;
        public Color Paper = new Color(0.80f, 0.74f, 0.60f);
        [Tooltip("The brown of foxing and of stains.")]
        public Color Stain = new Color(0.50f, 0.34f, 0.17f);
        public Color Ink = new Color(0.12f, 0.10f, 0.09f);
        [Range(0f, 1f), Tooltip("Yellowing, mottling and foxing spots.")]
        public float Age = 0.5f;
        [Range(0f, 1f), Tooltip("How worn the folds in thirds and halves are.")]
        public float Folds = 0.5f;
        [Range(0f, 1f), Tooltip("Rings and blots of tea or water.")]
        public float Stains = 0.4f;
        [Range(0f, 1f), Tooltip("Lines of handwriting. 0 is a blank sheet.")]
        public float Writing = 0.6f;
        [Tooltip("Laid by the mesh's own UVs instead of by its flat faces.")]
        public bool OwnUvs;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Paper";

        public override string PixelShaderResource => "ProceduralMaterials/Paper Lit";

        public override bool PixelShaderReadsDetail => false;

        public override Color MeanColour => Color.Lerp(Color.Lerp(Paper, Stain, 0.25f * Age), Ink, 0.08f * Writing);

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = Vector2.one * Mathf.Max(Covered, 0.1f),
            TileTexels = new Vector2Int(Texels, Texels),
            MaxStretch = Vector2.zero,
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = OwnUvs ? PatternUp.Mesh : PatternUp.Level,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_Paper", Paper);
            material.SetColor("_Stain", Stain);
            material.SetColor("_Ink", Ink);
            material.SetVector("_Look", new Vector4(Age, Folds, Stains, Writing));
        }
    }
}
