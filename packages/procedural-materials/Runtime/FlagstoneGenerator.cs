using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// A floor of flagstones, as in a cellar or on a garden path: irregular slabs of split stone, worn flat, with grit in
    /// their joints, cracks, damp and moss. It has no courses, so a floor starts anywhere in it, and it is drawn per pixel or baked into
    /// textures. A wall of coursed rubble is <see cref="StoneGenerator"/>.
    /// </summary>
    [Serializable]
    public class FlagstoneGenerator : SurfaceGenerator {
        const int Texels = 2048;

        [Tooltip("The metres the texture covers each way before it repeats.")]
        public float Covered = 2.4f;
        [Tooltip("About how wide a flag is, in metres. Some are split in two.")]
        public float Flag = 0.48f;
        [Tooltip("Width of the joints in metres.")]
        public float Joint = 0.016f;
        [Tooltip("How far the flags stand out from the grit in the joints, in metres.")]
        public float Depth = 0.012f;
        public Color LightStone = new Color(0.52f, 0.50f, 0.46f);
        public Color DarkStone = new Color(0.31f, 0.30f, 0.29f);
        [Tooltip("The colour of the flags that are of another rock.")]
        public Color WarmStone = new Color(0.47f, 0.39f, 0.31f);
        [Range(0f, 1f), Tooltip("Share of the flags of the warm colour.")]
        public float WarmShare = 0.25f;
        [Tooltip("Grit and earth in the joints.")]
        public Color Grit = new Color(0.27f, 0.22f, 0.17f);
        [Range(0f, 1f), Tooltip("How uneven the outlines and faces of the flags are.")]
        public float Roughness = 0.55f;
        [Range(0f, 1f), Tooltip("Flags cracked across.")]
        public float Cracks = 0.3f;
        [Range(0f, 1f), Tooltip("Dark, damp patches, which shine a little.")]
        public float Damp = 0.3f;
        [Range(0f, 1f), Tooltip("Moss in the joints and creeping over the edges.")]
        public float Moss = 0.15f;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Flagstones";

        public override string PixelShaderResource => "ProceduralMaterials/Flagstones Lit";

        public override bool PixelShaderReadsDetail => false;

        public override Color MeanColour =>
            Color.Lerp(Color.Lerp(DarkStone, LightStone, 0.5f), WarmStone, WarmShare) * Mathf.Lerp(1f, 0.85f, Damp);

        public override Vector2 HeightRange {
            get {
                float reach = Depth + 0.012f * Roughness + 0.006f;
                return new Vector2(-reach, reach);
            }
        }

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = Vector2.one * Mathf.Max(Covered, 0.5f),
            TileTexels = new Vector2Int(Texels, Texels),
            MaxStretch = Vector2.zero,
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = PatternUp.Level,
        };

        public override void SetProperties(Material material) {
            material.SetColor("_LightStone", LightStone);
            material.SetColor("_DarkStone", DarkStone);
            material.SetColor("_WarmStone", WarmStone);
            material.SetColor("_Grit", Grit);
            material.SetVector("_Stone", new Vector4(Mathf.Max(Flag, 0.1f), Joint, Depth, WarmShare));
            material.SetVector("_Look", new Vector4(Roughness, Cracks, Damp, Moss));
        }
    }
}
