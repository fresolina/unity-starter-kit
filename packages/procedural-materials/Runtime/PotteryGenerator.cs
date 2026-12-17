using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Wheel-thrown pottery: jugs, bowls, crocks and tiles of fired clay, glazed or bare. Rings run round the pot where the
    /// potter's fingers drew it up, the glaze is thin on their crests and pools in their grooves, and runs down in drips.
    /// A pot is turned, so a mesh needs UVs in metres with the rings along U (<see cref="OwnUvs"/>). It is drawn per pixel or baked into
    /// textures.
    /// </summary>
    [Serializable]
    public class PotteryGenerator : SurfaceGenerator {
        const int Texels = 1024;

        [Tooltip("The metres the texture covers each way before it repeats.")]
        public float Covered = 0.8f;
        [Tooltip("The fired clay, bare or showing through thin glaze.")]
        public Color Clay = new Color(0.62f, 0.38f, 0.24f);
        public Color Glaze = new Color(0.17f, 0.26f, 0.13f);
        [Range(0f, 1f), Tooltip("How much of the clay the glaze covers. 0 is bare clay.")]
        public float Glazed = 0.7f;
        [Range(0f, 1f), Tooltip("The rings left by the potter's fingers.")]
        public float Rings = 0.6f;
        [Range(0f, 1f), Tooltip("Streaks of thicker glaze that ran down the pot.")]
        public float Drips = 0.5f;
        [Range(0f, 1f), Tooltip("A net of hairline cracks in the glaze.")]
        public float Crazing = 0.3f;
        [Range(0f, 1f), Tooltip("Dark specks of iron in the clay and glaze.")]
        public float Speckle = 0.5f;
        [Tooltip("Laid by the mesh's own UVs, which must be in metres with the rings along U, instead of by its flat faces.")]
        public bool OwnUvs;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Pottery";

        public override string PixelShaderResource => "ProceduralMaterials/Pottery Lit";

        public override bool PixelShaderReadsDetail => false;

        public override Color MeanColour => Color.Lerp(Clay, Glaze, 0.85f * Glazed);

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = Vector2.one * Mathf.Max(Covered, 0.2f),
            TileTexels = new Vector2Int(Texels, Texels),
            MaxStretch = Vector2.zero,
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = OwnUvs ? PatternUp.Mesh : PatternUp.Level,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_Clay", Clay);
            material.SetColor("_Glaze", Glaze);
            material.SetVector("_Look", new Vector4(Glazed, Rings, Drips, Crazing));
            material.SetVector("_Weather", new Vector4(Speckle, 0f, 0f, 0f));
        }
    }
}
