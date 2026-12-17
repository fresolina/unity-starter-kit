using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    public enum BrickBond {
        /// <summary>Every course shifted half a brick.</summary>
        Running,
        /// <summary>Joints straight above each other.</summary>
        Stack,
    }

    /// <summary>A brick wall: courses of bricks in mortar.</summary>
    [Serializable]
    public class BrickGenerator : SurfaceGenerator {
        const int BricksAcross = 8;
        const int Courses = 24;
        const int Texels = 2048;

        public BrickBond Bond = BrickBond.Running;
        [Tooltip("A brick's length, depth and height in metres. Length + joint should be twice depth + joint, or corners do not interlock.")]
        public Vector3 Brick = new Vector3(0.215f, 0.1025f, 0.065f);
        [Tooltip("Width of the mortar joint in metres.")]
        public float Joint = 0.01f;
        [Tooltip("How far the mortar lies behind the faces of the bricks, in metres.")]
        public float JointDepth = 0.006f;
        public Color LightBrick = new Color(0.69f, 0.36f, 0.26f);
        public Color DarkBrick = new Color(0.54f, 0.25f, 0.18f);
        public Color BurntBrick = new Color(0.33f, 0.21f, 0.20f);
        [Range(0f, 1f), Tooltip("Share of the bricks that are burnt.")]
        public float BurntShare = 0.1f;
        public Color Mortar = new Color(0.68f, 0.66f, 0.62f);
        [Range(0f, 1f), Tooltip("Chipped edges, pits, and how unevenly the bricks sit.")]
        public float Wear = 0.4f;

        public override int Version => 4;

        public override string ShaderResource => "ProceduralMaterials/Bricks";

        public override string PixelShaderResource => "ProceduralMaterials/Bricks Lit";

        public override Color MeanColour {
            get {
                Color brick = Color.Lerp(Color.Lerp(DarkBrick, LightBrick, 0.5f), BurntBrick, BurntShare * 0.67f);
                float share = Brick.x / (Brick.x + Joint) * (Brick.z / (Brick.z + Joint));
                return Color.Lerp(Mortar, brick, share);
            }
        }

        // The bricks' faces in the middle, so that they stay on the mesh and the mortar sinks behind them. As far each way
        // as reaches both the mortar's lowest sand and the highest corner of a tilted brick that stands out: the heights
        // are those of Bricks.shader's height pass.
        public override Vector2 HeightRange {
            get {
                float face = 0.004f + JointDepth;
                float reach = Mathf.Max(face - 0.0028f, 0.0008f + 0.004f * Wear);
                return new Vector2(face - reach, face + reach);
            }
        }

        Vector2 Size => new Vector2(BricksAcross * (Brick.x + Joint), Courses * (Brick.z + Joint));

        public override SurfacePattern Pattern {
            get {
                float course = Brick.z + Joint;
                float brick = Brick.x + Joint;
                return new SurfacePattern {
                    TileSize = Size,
                    TileTexels = new Vector2Int(Texels, Texels),
                    // In running bond every half brick is a joint of every other course, so a wall may end there.
                    Step = new Vector2(Bond == BrickBond.Running ? brick / 2f : brick, course),
                    Gap = Joint,
                    Period = new Vector2(brick, course * 2f),
                    Alternates = Bond == BrickBond.Running,
                    MaxStretch = new Vector2(0.04f, 0.04f),
                    CutAcross = CutRule.Centre,
                    CutUp = CutRule.AtEnd,
                    Up = PatternUp.Level,
                };
            }
        }

        public override void SetProperties(Material material) {
            material.SetVector("_Cells", new Vector4(BricksAcross, Courses, Bond == BrickBond.Running ? 0.5f : 0f, 0f));
            material.SetVector("_Brick", new Vector4(Brick.x, Brick.z, Joint, JointDepth));
            material.SetColor("_LightBrick", LightBrick);
            material.SetColor("_DarkBrick", DarkBrick);
            material.SetColor("_BurntBrick", BurntBrick);
            material.SetColor("_Mortar", Mortar);
            material.SetVector("_Wear", new Vector4(Wear, BurntShare, 0f, 0f));
        }
    }
}
