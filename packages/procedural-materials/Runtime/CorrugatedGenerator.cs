using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Corrugated metal sheets on a shed's roof or wall: zinc gone dull, waves that run down the roof, sheets that lap over
    /// one another, nails on the crests, and rust that spreads from the laps and runs down from the nails. It has a metal map,
    /// rust being no metal, and starts anywhere, and is drawn per pixel or baked into textures. The waves are only shading: a
    /// roof's edge stays straight unless its mesh has the waves too. They run up and down walls and pitched roofs, and across the
    /// longest side of a flat one; a curved or corrugated mesh needs UVs in metres, V up, and <see cref="OwnUvs"/>.
    /// </summary>
    [Serializable]
    public class CorrugatedGenerator : SurfaceGenerator {
        const float Length = 2.4f;

        [Tooltip("Metres from one crest to the next.")]
        public float Pitch = 0.076f;
        [Tooltip("Metres from the bottom of a wave to its crest.")]
        public float Depth = 0.018f;
        [Tooltip("How many waves of a sheet show beside the next sheet. The texture holds two sheets.")]
        public int WavesPerSheet = 8;
        [Tooltip("The zinc where it still has its shine.")]
        public Color Zinc = new Color(0.60f, 0.62f, 0.63f);
        [Tooltip("The chalky grey that weather leaves on it.")]
        public Color Dull = new Color(0.49f, 0.50f, 0.49f);
        public Color Rust = new Color(0.43f, 0.27f, 0.17f);
        [Range(0f, 1f), Tooltip("How much of it has rusted, from the laps and the lower edges on.")]
        public float Rusting = 0.4f;
        [Range(0f, 1f), Tooltip("Rust that has run down from the nails and laps, and dirt in the waves.")]
        public float Streaks = 0.6f;
        [Range(0f, 1f), Tooltip("Shallow dents.")]
        public float Dents = 0.4f;
        [Range(0f, 1f), Tooltip("How many of the nails are there.")]
        public float Nails = 0.9f;
        [Tooltip("Laid by the mesh's own UVs, which must be in metres with V up, instead of by its flat faces.")]
        public bool OwnUvs;

        int SheetWaves => Mathf.Max(WavesPerSheet, 2);

        // The share of the surface that rust covers, as measured in the baked textures: it starts at the laps and is slow to spread.
        float Rusted => 0.92f * Mathf.Pow(Rusting, 1.4f);

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Corrugated";

        public override string PixelShaderResource => "ProceduralMaterials/Corrugated Lit";

        public override bool PixelShaderReadsDetail => false;

        public override ExtraMap ExtraMap => ExtraMap.Metallic;

        // Mixed as light, as the eye does from afar.
        public override Color MeanColour => Color.Lerp(Color.Lerp(Zinc.linear, Dull.linear, 0.6f), Rust.linear, Rusted).gamma;

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = new Vector2(2 * SheetWaves * Mathf.Max(Pitch, 0.01f), Length),
            TileTexels = new Vector2Int(1024, 2048),
            MaxStretch = Vector2.zero,
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = OwnUvs ? PatternUp.Mesh : PatternUp.Level,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_Zinc", Zinc);
            material.SetColor("_Dull", Dull);
            material.SetColor("_Rust", Rust);
            material.SetVector("_Look", new Vector4(Rusting, Streaks, Dents, Nails));
            material.SetVector("_Waves", new Vector4(2 * SheetWaves, Mathf.Max(Depth, 0f), SheetWaves, Rusted));
        }
    }
}
