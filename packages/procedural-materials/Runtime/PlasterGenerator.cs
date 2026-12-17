using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Hand laid clay, plaster or mortar: trowelled lumps, grit, pits, hairline cracks and straw. For the chinking between
    /// a cabin's logs, and for plastered walls. It has no pieces, so it is laid without fitting.
    /// </summary>
    [Serializable]
    public class PlasterGenerator : SurfaceGenerator {
        const float Covered = 1.2f;

        public Color Colour = new Color(0.62f, 0.55f, 0.44f);
        [Tooltip("The colour of the uneven, darker patches.")]
        public Color Stain = new Color(0.46f, 0.39f, 0.30f);
        [Tooltip("The colour of the straw.")]
        public Color Straw = new Color(0.72f, 0.62f, 0.38f);
        [Range(0f, 1f), Tooltip("How uneven the face is.")]
        public float Lumps = 0.6f;
        [Range(0f, 1f), Tooltip("Hairline cracks.")]
        public float Cracks = 0.4f;
        [Range(0f, 1f), Tooltip("Pieces of straw in the clay.")]
        public float StrawAmount = 0.5f;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Plaster";

        public override string PixelShaderResource => "ProceduralMaterials/Plaster Lit";

        public override bool PixelShaderReadsDetail => false;

        public override Color MeanColour => Color.Lerp(Colour, Stain, 0.3f);

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = new Vector2(Covered, Covered),
            TileTexels = new Vector2Int(1024, 1024),
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = PatternUp.Level,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_Colour", Colour);
            material.SetColor("_Stain", Stain);
            material.SetColor("_Straw", Straw);
            material.SetVector("_Look", new Vector4(Lumps, Cracks, StrawAmount, 0f));
        }
    }
}
