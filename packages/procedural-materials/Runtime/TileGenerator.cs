using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    public enum TileLayout {
        /// <summary>Joints straight both ways.</summary>
        Grid,
        /// <summary>Every other row shifted half a tile, as bricks are.</summary>
        Offset,
    }

    /// <summary>Ceramic tiles set in grout: glazed on walls, or unglazed on floors.</summary>
    [Serializable]
    public class TileGenerator : SurfaceGenerator {
        // The texture holds about this many metres each way, in whole tiles.
        const float Covered = 1.2f;
        const int Texels = 2048;

        public TileLayout Layout = TileLayout.Grid;
        [Tooltip("A tile's width and height in metres.")]
        public Vector2 Tile = new Vector2(0.15f, 0.15f);
        [Tooltip("Width of the grout between tiles in metres.")]
        public float Grout = 0.003f;
        public Color Colour = new Color(0.88f, 0.89f, 0.87f);
        [Tooltip("Tiles take shades between Colour and this one.")]
        public Color OtherColour = new Color(0.84f, 0.86f, 0.84f);
        public Color GroutColour = new Color(0.62f, 0.61f, 0.58f);
        [Range(0f, 1f), Tooltip("How shiny the tiles are: glazed near 0.9, unglazed clay near 0.2.")]
        public float Gloss = 0.88f;
        [Range(0f, 1f), Tooltip("Tilted tiles, wavy glaze and chipped edges.")]
        public float Unevenness = 0.3f;
        [Range(0f, 1f), Tooltip("Dark and light specks in the tiles, as in clay or stone.")]
        public float Speckle = 0f;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Tiles";

        public override string PixelShaderResource => "ProceduralMaterials/Tiles Lit";

        public override Color MeanColour {
            get {
                float share = Tile.x / (Tile.x + Grout) * (Tile.y / (Tile.y + Grout));
                return Color.Lerp(GroutColour, Color.Lerp(Colour, OtherColour, 0.5f), share);
            }
        }

        Vector2 Cell => Tile + new Vector2(Grout, Grout);

        // Whole tiles, and an even count of rows, so that shifted rows repeat.
        Vector2Int Count => new Vector2Int(Mathf.Max(1, Mathf.RoundToInt(Covered / Cell.x)),
            2 * Mathf.Max(1, Mathf.RoundToInt(Covered / Cell.y / 2f)));

        public override SurfacePattern Pattern {
            get {
                Vector2 cell = Cell;
                bool offset = Layout == TileLayout.Offset;
                return new SurfacePattern {
                    TileSize = Vector2.Scale(cell, Count),
                    TileTexels = new Vector2Int(Texels, Texels),
                    Step = new Vector2(offset ? cell.x / 2f : cell.x, cell.y),
                    Gap = Grout,
                    Period = new Vector2(cell.x, cell.y * 2f),
                    Alternates = offset,
                    MaxStretch = new Vector2(0.04f, 0.04f),
                    CutAcross = CutRule.Centre,
                    CutUp = CutRule.Centre,
                    Up = PatternUp.Level,
                };
            }
        }

        public override void SetProperties(Material material) {
            Vector2Int count = Count;
            material.SetVector("_Cells", new Vector4(count.x, count.y, Layout == TileLayout.Offset ? 0.5f : 0f, 0f));
            material.SetVector("_Size", new Vector4(Tile.x, Tile.y, Grout, 0f));
            material.SetVector("_Look", new Vector4(Gloss, Unevenness, Speckle, 0f));
            material.SetColor("_Colour", Colour);
            material.SetColor("_OtherColour", OtherColour);
            material.SetColor("_GroutColour", GroutColour);
        }
    }
}
