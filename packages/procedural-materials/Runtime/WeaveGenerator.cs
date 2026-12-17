using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Woven cloth: warp and weft threads over and under each other, plain or in a plaid. For blankets, rugs, curtains and
    /// linen. It has no pieces to fit, so it is laid without fitting.
    /// </summary>
    [Serializable]
    public class WeaveGenerator : SurfaceGenerator {
        const int Texels = 1024;

        public Color Colour = new Color(0.55f, 0.10f, 0.09f);
        [Tooltip("The colour of the broad stripes, both ways.")]
        public Color Stripe = new Color(0.10f, 0.11f, 0.12f);
        [Tooltip("The colour of the thin line between the broad stripes.")]
        public Color Line = new Color(0.82f, 0.72f, 0.45f);
        [Tooltip("Metres after which the plaid repeats.")]
        public float Repeat = 0.16f;
        [Range(0f, 1f), Tooltip("The broad stripe's share of a repeat. 0 is plain cloth.")]
        public float StripeShare = 0.4f;
        [Range(0f, 0.2f), Tooltip("The thin line's share of a repeat. 0 for none.")]
        public float LineShare = 0.05f;
        [Tooltip("Metres from one thread to the next.")]
        public float Thread = 0.005f;
        [Range(0f, 1f), Tooltip("Uneven threads and worn patches.")]
        public float Coarseness = 0.5f;
        [Range(0f, 1f), Tooltip("Open gaps between threads of uneven thickness, as in sacking.")]
        public float Gaps;
        [Range(0f, 1f), Tooltip("Loose fibres standing out of the threads.")]
        public float Hairs;
        [Tooltip("Lay it by the mesh's own UVs in metres, as a sack needs, instead of from above and along its sides.")]
        public bool OwnUvs;

        public override int Version => 1;

        public override string ShaderResource => "ProceduralMaterials/Weave";

        public override string PixelShaderResource => "ProceduralMaterials/Weave Lit";

        public override bool PixelShaderReadsDetail => false;

        public override Color MeanColour {
            get {
                Color mean = Color.Lerp(Colour, Stripe, StripeShare);
                return Color.Lerp(mean, Line, LineShare) * 0.92f;
            }
        }

        // Two repeats, so that the thread's unevenness does not come round with every one.
        float Tile => 2f * Mathf.Max(Repeat, 0.02f);

        public override SurfacePattern Pattern => new SurfacePattern {
            TileSize = new Vector2(Tile, Tile),
            TileTexels = new Vector2Int(Texels, Texels),
            CutAcross = CutRule.Free,
            CutUp = CutRule.Free,
            Up = OwnUvs ? PatternUp.Mesh : PatternUp.Level,
        };

        public override void SetProperties(Material material) {
            // An even count of threads, at least 4 texels each, so that over and under meet at the tile's edge.
            int threads = 2 * Mathf.Clamp(Mathf.RoundToInt(Tile / Mathf.Max(Thread, 0.001f) / 2f), 2, Texels / 8);
            material.SetColor("_Colour", Colour);
            material.SetColor("_Stripe", Stripe);
            material.SetColor("_Line", Line);
            material.SetVector("_Weave", new Vector4(threads, StripeShare, LineShare, Coarseness));
            material.SetVector("_Open", new Vector4(Gaps, Hairs, 0f, 0f));
        }
    }
}
