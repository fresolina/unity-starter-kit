using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// Tells Texel Linked GI/Lit where the camera's samples lie in a pixel, so that it can shade a pixel that a triangle only partly covers at the
    /// samples it does cover (TexelLinkedGiLitForwardPass.hlsl). From URP's own count, which follows the target, the headset and the camera's
    /// anti-aliasing. The same as BakedGiEdgePixels: change them together.
    /// </summary>
    sealed class TexelLinkedGiEdgePixels : ScriptableRenderPass {
        // The places of one, two, four and eight samples from a pixel's centre, in sixteenths of a pixel: Direct3D's and Vulkan's
        // standard ones, in the order of the coverage's bits.
        static Vector2Int[] Sixteenths(int samples) => samples switch {
            2 => new[] { new Vector2Int(4, 4), new Vector2Int(-4, -4) },
            4 => new[] { new Vector2Int(-2, -6), new Vector2Int(6, -2), new Vector2Int(-6, 2), new Vector2Int(2, 6) },
            8 => new[] {
                new Vector2Int(1, -3), new Vector2Int(-1, 3), new Vector2Int(5, 1), new Vector2Int(-3, -5),
                new Vector2Int(-5, 5), new Vector2Int(-7, -1), new Vector2Int(3, 7), new Vector2Int(7, -7),
            },
            // Without multisampling a pixel is shaded at its centre, which is covered. Any other count is left there too.
            _ => Array.Empty<Vector2Int>(),
        };

        /// <summary>The places, in pixels: of the first four samples across and down, then of the last four. Zero where there is no sample.</summary>
        internal static void Places(int samples, Vector4[] places) {
            Array.Clear(places, 0, places.Length);
            Vector2Int[] at = Sixteenths(samples);
            for (int i = 0; i < at.Length; i++) {
                places[i / 4 * 2][i % 4] = at[i].x / 16f;
                places[i / 4 * 2 + 1][i % 4] = at[i].y / 16f;
            }
        }

        class Data {
            public readonly Vector4[] Places = new Vector4[4];
        }

        public TexelLinkedGiEdgePixels() => renderPassEvent = RenderPassEvent.BeforeRendering;

        public void Enqueue(Camera camera) => camera.GetUniversalAdditionalCameraData().scriptableRenderer?.EnqueuePass(this);

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData) {
            using IUnsafeRenderGraphBuilder builder = renderGraph.AddUnsafePass<Data>("Texel Linked GI edge pixels", out Data data);
            Places(frameData.Get<UniversalCameraData>().cameraTargetDescriptor.msaaSamples, data.Places);
            builder.AllowGlobalStateModification(true);
            builder.AllowPassCulling(false);
            builder.SetRenderFunc(static (Data pass, UnsafeGraphContext context) => context.cmd.SetGlobalVectorArray(Ids.Places, pass.Places));
        }

        static class Ids {
            public static readonly int Places = Shader.PropertyToID("_TexelLinkedGiSamplePlaces");
        }
    }
}
