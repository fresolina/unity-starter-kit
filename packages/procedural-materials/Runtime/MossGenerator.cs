using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Moss: clumps of fine, tangled shoots, green where it is alive and brown or grey where it has dried. For the moss
    /// packed between a log house's logs, and for damp stones and ground. It has no pieces, so it is laid without fitting.
    /// </summary>
    [Serializable]
    public class MossGenerator : SurfaceGenerator {
        const float Covered = 0.6f;

        [Tooltip("Living moss.")]
        public Color Green = new Color(0.27f, 0.31f, 0.10f);
        [Tooltip("Dried moss.")]
        public Color Brown = new Color(0.37f, 0.28f, 0.14f);
        [Tooltip("The pale tips of old shoots.")]
        public Color Grey = new Color(0.56f, 0.55f, 0.42f);
        [Range(0f, 1f), Tooltip("How much of it has dried.")]
        public float Dry = 0.55f;
        [Tooltip("Laid by the mesh's own UVs in metres, for shaped meshes such as a packed groove.")]
        public bool OwnUvs;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Moss";

        public override string PixelShaderResource => "ProceduralMaterials/Moss Lit";

        public override bool PixelShaderReadsDetail => false;

        public override Color MeanColour => Color.Lerp(Green, Brown, Dry);

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = new Vector2(Covered, Covered),
            TileTexels = new Vector2Int(1024, 1024),
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = OwnUvs ? PatternUp.Mesh : PatternUp.Level,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_Green", Green);
            material.SetColor("_Brown", Brown);
            material.SetColor("_Grey", Grey);
            material.SetFloat("_Dry", Dry);
        }
    }
}
