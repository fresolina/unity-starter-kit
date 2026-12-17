using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// A weathered round log: grain running round knots, long drying cracks, silvered wood and patches of bark left on; or,
    /// with <see cref="CutEnd"/>, the sawn end of one, with its rings and splits. It is laid by the mesh's own UVs in
    /// metres: along the log and round it, and on an end from a centre at half the tile, the log's radius being
    /// <see cref="EndRadius"/>.
    /// </summary>
    [Serializable]
    public class LogGenerator : SurfaceGenerator {
        /// <summary>The radius that a sawn end is drawn with, in metres.</summary>
        public const float EndRadius = 0.1f;

        [Tooltip("The sawn end of a log instead of its side.")]
        public bool CutEnd;
        [Tooltip("The weathered wood.")]
        public Color Wood = new Color(0.36f, 0.29f, 0.21f);
        [Tooltip("Wood that sun and rain have silvered.")]
        public Color Silver = new Color(0.55f, 0.52f, 0.46f);
        [Tooltip("The bark that is left.")]
        public Color Bark = new Color(0.20f, 0.13f, 0.09f);
        [Tooltip("The inner bark, at the edges of the patches.")]
        public Color InnerBark = new Color(0.45f, 0.27f, 0.14f);
        [Range(0f, 1f), Tooltip("How much of the log still has its bark.")]
        public float BarkAmount = 0.3f;
        [Range(0f, 1f), Tooltip("Cracks from drying: long ones along the log, or splits from the pith on an end.")]
        public float Cracks = 0.6f;
        [Range(0f, 1f), Tooltip("Knots.")]
        public float Knots = 0.5f;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Log";

        public override string PixelShaderResource => "ProceduralMaterials/Log Lit";

        public override bool PixelShaderReadsDetail => false;

        public override Color MeanColour => CutEnd ? Wood * 0.9f : Color.Lerp(Color.Lerp(Wood, Silver, 0.3f), Bark, BarkAmount);

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = CutEnd ? new Vector2(2.4f, 2.4f) * EndRadius : new Vector2(2.4f, 1.2f),
            TileTexels = CutEnd ? new Vector2Int(512, 512) : new Vector2Int(2048, 1024),
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = PatternUp.Mesh,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_Wood", Wood);
            material.SetColor("_Silver", Silver);
            material.SetColor("_Bark", Bark);
            material.SetColor("_InnerBark", InnerBark);
            material.SetVector("_Look", new Vector4(BarkAmount, Cracks, Knots, CutEnd ? 1f : 0f));
        }
    }
}
