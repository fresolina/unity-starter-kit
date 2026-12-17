using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    public enum WoodLayout {
        /// <summary>Boards side by side: floors, panelling, doors, crates.</summary>
        Boards,
        /// <summary>One piece of wood: beams, legs, frames.</summary>
        Solid,
    }

    public enum WoodEndJoints {
        Staggered,
        None,
    }

    public enum WoodFinish {
        Raw,
        Oiled,
        Varnished,
        Painted,
    }

    /// <summary>
    /// Sawn wood. The grain is not drawn as lines: each board is a flat cut through a trunk of growth rings and knots.
    /// </summary>
    [Serializable]
    public class WoodGenerator : SurfaceGenerator {
        const int BoardsAcross = 8;
        const int BoardsAlong = 2;

        public WoodLayout Layout = WoodLayout.Boards;
        [Tooltip("A board's width in metres.")]
        public float BoardWidth = 0.14f;
        [Tooltip("A board's length in metres.")]
        public float BoardLength = 2.24f;
        public WoodEndJoints EndJoints = WoodEndJoints.Staggered;

        [Tooltip("Width of the gap between boards in metres.")]
        public float Gap = 0.002f;
        [Tooltip("Metres between two growth rings.")]
        public float RingWidth = 0.0045f;
        public Color EarlyWood = new Color(0.76f, 0.61f, 0.44f);
        public Color LateWood = new Color(0.56f, 0.40f, 0.26f);
        public Color Knot = new Color(0.35f, 0.23f, 0.15f);
        [Range(0f, 1f)] public float Knots = 0.5f;
        public WoodFinish Finish = WoodFinish.Oiled;
        [Tooltip("The paint, when Finish is Painted.")]
        public Color Paint = new Color(0.85f, 0.85f, 0.82f);

        [Range(0f, 1f), Tooltip("Decay: soft dark wood broken into small blocks, with beetle holes. Wood with rot or mould is "
            + "only baked into textures.")]
        public float Rot;
        [Range(0f, 1f), Tooltip("Pale mould growing on it.")]
        public float Mould;
        [Tooltip("The colour that rot turns it.")]
        public Color Rotten = new Color(0.24f, 0.17f, 0.11f);

        public override int Version => 5;

        public override string ShaderResource => "ProceduralMaterials/Wood";

// The shader that works wood out in every pixel knows nothing of decay.
        public override string PixelShaderResource => Rot > 0f || Mould > 0f ? null : "ProceduralMaterials/Wood Lit";

        public override Color MeanColour => Color.Lerp(SoundColour, Rotten, 0.7f * Rot);

        Color SoundColour => Finish == WoodFinish.Painted ? Paint
            : Color.Lerp(EarlyWood, LateWood, 0.19f) * (Finish == WoodFinish.Oiled ? 0.93f : 1f);

        Vector2 Size => new Vector2(BoardsAcross * BoardWidth, BoardsAlong * BoardLength);

        public override SurfacePattern Pattern {
            get {
                bool boards = Layout == WoodLayout.Boards;
                return new SurfacePattern {
                    TileSize = Size,
                    TileTexels = new Vector2Int(1024, 2048),
                    Step = new Vector2(boards ? BoardWidth : 0f, 0f),
                    Gap = boards ? Gap : 0f,
                    // A solid piece starts at a board's edge too, so that a beam shows one trunk.
                    Period = new Vector2(BoardWidth, 0f),
                    MaxStretch = new Vector2(0.05f, 0f),
                    CutAcross = boards ? CutRule.Centre : CutRule.Free,
                    CutUp = CutRule.Free,
                    Up = PatternUp.AlongLongest,
                    Solid = true,
                };
            }
        }

        public override void SetProperties(Material material) {
            bool boards = Layout == WoodLayout.Boards;
            material.SetVector("_Cells", new Vector4(BoardsAcross, BoardsAlong, boards ? 1f : 0f,
                boards && EndJoints == WoodEndJoints.Staggered ? 1f : 0f));
            material.SetVector("_Board", new Vector4(BoardWidth, BoardLength, Gap, RingWidth));
            material.SetColor("_EarlyWood", EarlyWood);
            material.SetColor("_LateWood", LateWood);
            material.SetColor("_Knot", Knot);
            material.SetColor("_Paint", Paint);
            float smoothness = Finish == WoodFinish.Raw ? 0.15f : Finish == WoodFinish.Oiled ? 0.38f
                : Finish == WoodFinish.Varnished ? 0.68f : 0.45f;
            float darken = Finish == WoodFinish.Oiled ? 0.85f : Finish == WoodFinish.Varnished ? 0.9f : 1f;
            material.SetVector("_Finish", new Vector4(smoothness, darken, Finish == WoodFinish.Painted ? 1f : 0f, Knots));
            material.SetColor("_Rotten", Rotten);
            material.SetVector("_Rot", new Vector4(Rot, Mould, 0f, 0f));
        }
    }
}
