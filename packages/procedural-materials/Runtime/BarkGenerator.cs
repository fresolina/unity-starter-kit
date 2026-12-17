using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// The bark of a standing tree, as pine and spruce have it: plates or scales parted by furrows and flaking in thin
    /// layers, with lichen on it. It is laid by the mesh's own UVs in metres: u round the trunk and v up it, as a
    /// cylinder is usually unwrapped. The texture covers 1.2 m round and 2.4 m up.
    /// </summary>
    [Serializable]
    public class BarkGenerator : SurfaceGenerator {
        [Tooltip("Thin rounded scales that lap over those below, as a spruce's, instead of plates parted by furrows.")]
        public bool Scales;
        public Color Bark = new Color(0.40f, 0.33f, 0.28f);
        [Tooltip("The bark under the outer layer, where it has flaked.")]
        public Color Inner = new Color(0.55f, 0.36f, 0.22f);
        [Tooltip("The bottom of the furrows between the plates.")]
        public Color Furrow = new Color(0.17f, 0.12f, 0.09f);
        [Range(0.01f, 0.15f), Tooltip("Metres across a plate or scale.")]
        public float PlateWidth = 0.06f;
        [Range(1f, 5f), Tooltip("How many times longer than wide a plate is, up the trunk.")]
        public float Stretch = 2.6f;
        [Range(0f, 1f), Tooltip("How deep the furrows are.")]
        public float Furrows = 0.8f;
        [Range(0f, 1f), Tooltip("Thin layers flaking off the plates.")]
        public float Flaking = 0.7f;
        [Range(0f, 1f), Tooltip("How much plates and scales lift at their lower edges.")]
        public float Curl = 0.1f;
        [Range(0f, 1f), Tooltip("Pale lichen.")]
        public float Lichens = 0.2f;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Bark";

        public override string PixelShaderResource => "ProceduralMaterials/Bark Lit";

        public override bool PixelShaderReadsDetail => false;

        public override Color MeanColour => Color.Lerp(Bark, Inner, 0.3f * Flaking);

        public override Vector2 HeightRange => new Vector2(-0.015f, 0.015f);

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = new Vector2(1.2f, 2.4f),
            TileTexels = new Vector2Int(1024, 2048),
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = PatternUp.Mesh,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_Bark", Bark);
            material.SetColor("_Inner", Inner);
            material.SetColor("_Furrow", Furrow);
            material.SetVector("_Look", new Vector4(Mathf.Max(PlateWidth, 0.01f), Mathf.Max(Stretch, 1f), Furrows, Flaking));
            material.SetVector("_Weather", new Vector4(Curl, Lichens, Scales ? 1f : 0f, 0f));
        }
    }
}
