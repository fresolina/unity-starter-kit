using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Natural rock, broken along planes: granite boulders and outcrops, or the walls of a cave or tunnel. It has no joints
    /// or courses, so it starts anywhere, and it is drawn per pixel or baked into textures. A curved mesh needs UVs in
    /// metres and <see cref="OwnUvs"/>.
    /// </summary>
    [Serializable]
    public class RockGenerator : SurfaceGenerator {
        const int Texels = 2048;

        [Tooltip("The metres the texture covers each way before it repeats.")]
        public float Covered = 2f;
        public Color Colour = new Color(0.50f, 0.49f, 0.47f);
        [Tooltip("The colour of the second mineral, in patches and veins.")]
        public Color Second = new Color(0.57f, 0.48f, 0.43f);
        public Color Lichen = new Color(0.62f, 0.65f, 0.50f);
        [Range(0f, 1f), Tooltip("How far the surface is broken into planes and ledges.")]
        public float Relief = 0.6f;
        [Range(0f, 1f)]
        public float Cracks = 0.4f;
        [Range(0f, 1f), Tooltip("Flecks of dark and pale mineral, as in granite.")]
        public float Speckle = 0.7f;
        [Range(0f, 1f), Tooltip("Level beds, as in sandstone and limestone.")]
        public float Strata;
        [Range(0f, 1f), Tooltip("Patches of lichen, for rock in the open.")]
        public float Lichens = 0.35f;
        [Range(0f, 1f), Tooltip("Dark, glossy wet patches and streaks, for rock underground.")]
        public float Damp;
        [Tooltip("Laid by the mesh's own UVs, which must be in metres, instead of by its flat faces.")]
        public bool OwnUvs;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Rock";

        public override string PixelShaderResource => "ProceduralMaterials/Rock Lit";

        public override bool PixelShaderReadsDetail => false;

        public override Color MeanColour => Color.Lerp(Color.Lerp(Colour, Second, 0.35f), Lichen, 0.2f * Lichens)
            * (1f - 0.2f * Damp);

        public override Vector2 HeightRange => new Vector2(-0.05f, 0.05f);

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = Vector2.one * Mathf.Max(Covered, 0.5f),
            TileTexels = new Vector2Int(Texels, Texels),
            MaxStretch = Vector2.zero,
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = OwnUvs ? PatternUp.Mesh : PatternUp.Level,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_Colour", Colour);
            material.SetColor("_Second", Second);
            material.SetColor("_Lichen", Lichen);
            material.SetVector("_Look", new Vector4(Relief, Cracks, Speckle, Strata));
            material.SetVector("_Weather", new Vector4(Lichens, Damp, 0f, 0f));
        }
    }
}
