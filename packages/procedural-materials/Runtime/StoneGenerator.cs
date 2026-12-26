using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// A rubble stone wall, as in a cellar: rough stones of uneven sizes, roughly coursed, in thick mortar. Every other
    /// course is shifted half a module, so that walls start and end with a stone and corners interlock. An uneven mesh, whose
    /// faces cannot be fitted, needs UVs in metres, v up the wall and 0 at its foot, and <see cref="OwnUvs"/>.
    /// </summary>
    [Serializable]
    public class StoneGenerator : SurfaceGenerator {
        // The texture holds about this many metres each way, in whole modules and an even count of courses.
        const float Covered = 1.9f;
        const int Texels = 2048;

        [Tooltip("The longest stone's length and a course's height in metres, mortar included. A module holds one stone, or two.")]
        public Vector2 Stone = new Vector2(0.48f, 0.24f);
        [Tooltip("Width of the mortar between stones in metres.")]
        public float Joint = 0.022f;
        [Tooltip("How far the stones stand out from the mortar, in metres.")]
        public float Depth = 0.018f;
        public Color LightStone = new Color(0.56f, 0.54f, 0.50f);
        public Color DarkStone = new Color(0.33f, 0.33f, 0.32f);
        [Tooltip("The colour of the stones that are of another rock.")]
        public Color WarmStone = new Color(0.47f, 0.38f, 0.30f);
        [Range(0f, 1f), Tooltip("Share of the stones of the warm colour.")]
        public float WarmShare = 0.25f;
        public Color Mortar = new Color(0.58f, 0.56f, 0.52f);
        [Range(0f, 1f), Tooltip("How uneven the outlines and faces of the stones are.")]
        public float Roughness = 0.6f;
        [Range(0f, 1f), Tooltip("Dark, damp patches, as low on a cellar's wall.")]
        public float Damp = 0.45f;
        [Tooltip("Laid by the mesh's own UVs, which must be in metres, instead of by its flat faces.")]
        public bool OwnUvs;

        public override int Version => 3;

        public override string ShaderResource => "ProceduralMaterials/Stones";

        public override string PixelShaderResource => "ProceduralMaterials/Stones Lit";

        public override string GrainShaderResource => "ProceduralMaterials/Stone Grain";

        public override Color MeanColour {
            get {
                Color stone = Color.Lerp(Color.Lerp(DarkStone, LightStone, 0.5f), WarmStone, WarmShare);
                Vector2 module = Module;
                float share = (module.x - Joint) / module.x * ((module.y - Joint) / module.y);
                return Color.Lerp(Mortar, stone, share) * Mathf.Lerp(1f, 0.85f, Damp);
            }
        }

        // The mortar lies Depth behind the faces; the faces, with their bulges, lie round 0.
        public override Vector2 HeightRange {
            get {
                float reach = Depth + 0.012f * Roughness + 0.004f;
                return new Vector2(-reach, reach);
            }
        }

        Vector2 Module => new Vector2(Mathf.Max(Stone.x, 0.1f), Mathf.Max(Stone.y, 0.05f));

        // Whole modules, and an even count of courses, so that shifted courses repeat.
        Vector2Int Count => new Vector2Int(Mathf.Max(1, Mathf.RoundToInt(Covered / Module.x)),
            2 * Mathf.Max(1, Mathf.RoundToInt(Covered / Module.y / 2f)));

        public override SurfacePattern Pattern {
            get {
                Vector2 module = Module;
                return new SurfacePattern {
                    TileSize = Vector2.Scale(module, Count),
                    TileTexels = new Vector2Int(Texels, Texels),
                    Step = new Vector2(module.x / 2f, module.y),
                    Gap = Joint,
                    Period = new Vector2(module.x, module.y * 2f),
                    Alternates = true,
                    MaxStretch = new Vector2(0.06f, 0.06f),
                    CutAcross = CutRule.Centre,
                    CutUp = CutRule.AtEnd,
                    Up = OwnUvs ? PatternUp.Mesh : PatternUp.Level,
                };
            }
        }

        public override void SetProperties(Material material) {
            Vector2Int count = Count;
            Vector2 module = Module;
            material.SetVector("_Cells", new Vector4(count.x, count.y, 0.5f, 0f));
            material.SetVector("_Stone", new Vector4(module.x, module.y, Joint, Depth));
            material.SetColor("_LightStone", LightStone);
            material.SetColor("_DarkStone", DarkStone);
            material.SetColor("_WarmStone", WarmStone);
            material.SetColor("_Mortar", Mortar);
            material.SetVector("_Look", new Vector4(Roughness, WarmShare, Damp, 0f));
        }
    }
}
