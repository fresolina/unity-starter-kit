using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// The bark of a standing birch: white paper with dark lenticels across it, strips peeling off it and the black scars
    /// of old branches. It is laid as <see cref="BarkGenerator"/>'s, by the mesh's own UVs in metres: u round the trunk
    /// and v up it, the texture covering 1.2 m round and 2.4 m up.
    /// </summary>
    [Serializable]
    public class BirchBarkGenerator : SurfaceGenerator {
        public Color Paper = new Color(0.82f, 0.81f, 0.78f);
        [Tooltip("The bark under the paper, where it has peeled.")]
        public Color Under = new Color(0.72f, 0.57f, 0.43f);
        [Tooltip("Lenticels and scars.")]
        public Color Dark = new Color(0.15f, 0.13f, 0.12f);
        [Range(0f, 1f), Tooltip("The short dark lines that run round the trunk.")]
        public float Lenticels = 0.7f;
        [Range(0f, 1f), Tooltip("Strips where the paper has peeled away.")]
        public float Peeling = 0.35f;
        [Range(0f, 1f), Tooltip("Black scars where branches were.")]
        public float Scars = 0.5f;
        [Range(0f, 1f), Tooltip("Grey, weathered patches and rough black ones, as on an old trunk.")]
        public float Age = 0.3f;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/BirchBark";

        public override string PixelShaderResource => "ProceduralMaterials/BirchBark Lit";

        public override bool PixelShaderReadsDetail => false;

        public override Color MeanColour => Color.Lerp(Paper, Dark, 0.1f + 0.1f * Age);

        public override Vector2 HeightRange => new Vector2(-0.01f, 0.01f);

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = new Vector2(1.2f, 2.4f),
            TileTexels = new Vector2Int(1024, 2048),
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = PatternUp.Mesh,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_Paper", Paper);
            material.SetColor("_Under", Under);
            material.SetColor("_Dark", Dark);
            material.SetVector("_Look", new Vector4(Lenticels, Peeling, Scars, Age));
        }
    }
}
