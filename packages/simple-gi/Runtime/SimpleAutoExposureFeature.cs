using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace Acurati.SimpleGi {
    /// <summary>
    /// Auto exposure for URP, which has none: measures the average brightness of each camera's HDR image before
    /// post-processing and scales the image towards middle grey, adapting over time, all on the GPU (no readback).
    /// GI makes light levels vary much more than URP's flat ambient light does (a sunlit courtyard against a shaded
    /// arcade), so a fixed exposure is either too dark or too bright. Pair it with a Tonemapping volume override.
    /// Add it to the URP renderer (Add Renderer Feature > Simple Auto Exposure).
    /// </summary>
    [AutoStaticsCleanup]
    [DisallowMultipleRendererFeature("Simple Auto Exposure")]
    public sealed partial class SimpleAutoExposureFeature : ScriptableRendererFeature {
        public const string ComputeResourcePath = "SimpleGi/SimpleGiExposure";
        public const string ShaderResourcePath = "SimpleGi/SimpleGiExposureApply";

        [Tooltip("The average brightness the image is exposed to: 0.18 is photographic middle grey.")]
        [SerializeField, Min(0.001f)] float _middleGrey = 0.18f;

        [Tooltip("Brightens (positive) or darkens (negative) the image on top of the measured exposure, in EV (stops).")]
        [SerializeField] float _compensation;

        [Tooltip("The darkest exposure allowed, in EV: how far a very bright scene may be darkened.")]
        [SerializeField] float _minExposure = -8f;

        [Tooltip("The brightest exposure allowed, in EV: how far a very dark scene may be brightened.")]
        [SerializeField] float _maxExposure = 8f;

        [Tooltip("How fast the exposure brightens when the view gets darker, in EV per second.")]
        [SerializeField, Min(0f)] float _brightenSpeed = 1.5f;

        [Tooltip("How fast the exposure darkens when the view gets brighter, in EV per second.")]
        [SerializeField, Min(0f)] float _darkenSpeed = 3f;

        [Tooltip("The share of the image's darkest light the metering ignores (gaps, crevices, deep shade), 0..1. The " +
            "metering averages what is left between this and Ignore Brightest, weighting the centre of the image most.")]
        [SerializeField, Range(0f, 0.9f)] float _ignoreDarkest = 0.3f;

        [Tooltip("The share of the image's brightest light the metering ignores (the sky, sunlit walls seen from the " +
            "shade), 0..1. Lower it to protect highlights; the default exposes for the middle of the image's range.")]
        [SerializeField, Range(0f, 0.9f)] float _ignoreBrightest = 0.3f;

        static readonly float[] s_unset = new float[2];
        // Kept: cameras compare against the count, so it only ever goes up.
        [NoAutoStaticsCleanup]
        static int s_snaps;

        ExposurePass _pass;

        /// <summary>
        /// Makes every camera's next frame expose straight to the light it measures instead of adapting towards it, as a
        /// camera's first frame does. Call it after a camera cut or a teleport, or before rendering stills.
        /// </summary>
        public static void Snap() {
            s_snaps++;
        }

        public override void Create() {
            var compute = Resources.Load<ComputeShader>(ComputeResourcePath);
            var shader = Resources.Load<Shader>(ShaderResourcePath);
            _pass = compute != null && shader != null ? new ExposurePass(compute, shader) : null;
            if (_pass != null) {
                _pass.renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
            }
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData) {
            CameraType type = renderingData.cameraData.cameraType;
            if (_pass == null || (type != CameraType.Game && type != CameraType.SceneView)) {
                return;
            }
            // Exposure scales light the image has not clipped yet, so it needs the camera's HDR image. A camera renders
            // in 8 bits when HDR is off, and also when it renders into an LDR render texture (URP then uses the texture's
            // format throughout): its highlights are clipped already and its values may be gamma-encoded, so scaling
            // them would be wrong rather than merely useless.
            if (!GraphicsFormatUtility.IsHDRFormat(renderingData.cameraData.cameraTargetDescriptor.graphicsFormat)) {
                return;
            }
            _pass.Settings = new Vector4(_middleGrey, Mathf.Pow(2f, _minExposure), Mathf.Pow(2f, _maxExposure), Mathf.Pow(2f, _compensation));
            _pass.Speed = new Vector2(_brightenSpeed, _darkenSpeed);
            _pass.Metering = new Vector2(_ignoreDarkest, Mathf.Min(_ignoreBrightest, 0.95f - _ignoreDarkest));
            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing) {
            _pass?.Dispose();
            _pass = null;
        }

        sealed class ExposurePass : ScriptableRenderPass {
            const string MeasureName = "Simple Auto Exposure Measure";
            const string ApplyName = "Simple Auto Exposure Apply";

            readonly ComputeShader _compute;
            readonly Shader _shader;
            readonly int _kernel;
            readonly int _leftEyeKernel;
            // One exposure per camera: the Game and Scene views adapt separately.
            readonly Dictionary<Camera, CameraState> _cameras = new Dictionary<Camera, CameraState>();

            public Vector4 Settings;
            public Vector2 Speed;
            public Vector2 Metering;

            public ExposurePass(ComputeShader compute, Shader shader) {
                _compute = compute;
                _shader = shader;
                _kernel = compute.FindKernel("CSMeasure");
                _leftEyeKernel = compute.FindKernel("CSMeasureLeftEye");
                requiresIntermediateTexture = true;
                profilingSampler = new ProfilingSampler(MeasureName);
            }

            sealed class CameraState {
                public GraphicsBuffer Exposure;
                public Material Material;
                /// <summary>When this camera was last measured, by the real clock: Time's frame time does not advance in Edit Mode.</summary>
                public double LastMeasured = -1.0;
                /// <summary>The count of <see cref="Snap"/> calls this camera has followed.</summary>
                public int Snaps;
            }

            sealed class MeasureData {
                public ComputeShader Compute;
                public int Kernel;
                public int SourceId;
                public TextureHandle Source;
                public BufferHandle Exposure;
                public Vector4 Size;
                public Vector4 Target;
                public Vector4 Speed;
                public Vector4 Metering;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData) {
                var resourceData = frameData.Get<UniversalResourceData>();
                var cameraData = frameData.Get<UniversalCameraData>();
                if (resourceData.isActiveTargetBackBuffer) {
                    return;
                }
                CameraState state = StateOf(cameraData.camera);
                if (state.Snaps != s_snaps) {
                    // Snap: the exposure starts over, so this frame's measurement sets it outright.
                    state.Snaps = s_snaps;
                    state.Exposure.SetData(s_unset);
                    state.LastMeasured = -1.0;
                }
                TextureHandle source = resourceData.activeColorTexture;
                TextureDesc desc = renderGraph.GetTextureDesc(source);

                using (var builder = renderGraph.AddComputePass(MeasureName, out MeasureData data, profilingSampler)) {
                    data.Compute = _compute;
                    // In single-pass VR the image is an array, a layer per eye.
                    bool eyes = desc.dimension == TextureDimension.Tex2DArray;
                    data.Kernel = eyes ? _leftEyeKernel : _kernel;
                    data.SourceId = eyes ? Ids.SourceEyes : Ids.Source;
                    data.Source = source;
                    data.Exposure = renderGraph.ImportBuffer(state.Exposure);
                    data.Size = new Vector4(desc.width, desc.height, 0f, 0f);
                    data.Target = Settings;
                    double now = Time.realtimeSinceStartupAsDouble;
                    float seconds = state.LastMeasured < 0.0 ? 0f : Mathf.Clamp((float)(now - state.LastMeasured), 0f, 0.1f);
                    state.LastMeasured = now;
                    data.Speed = new Vector4(Speed.x, Speed.y, seconds, 0f);
                    data.Metering = new Vector4(Metering.x, Metering.y, 0f, 0f);
                    builder.UseTexture(source);
                    builder.UseBuffer(data.Exposure, AccessFlags.ReadWrite);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc(static (MeasureData pass, ComputeGraphContext context) => {
                        ComputeCommandBuffer cmd = context.cmd;
                        cmd.SetComputeTextureParam(pass.Compute, pass.Kernel, pass.SourceId, pass.Source);
                        cmd.SetComputeBufferParam(pass.Compute, pass.Kernel, Ids.Exposure, pass.Exposure);
                        cmd.SetComputeVectorParam(pass.Compute, Ids.Size, pass.Size);
                        cmd.SetComputeVectorParam(pass.Compute, Ids.Target, pass.Target);
                        cmd.SetComputeVectorParam(pass.Compute, Ids.Speed, pass.Speed);
                        cmd.SetComputeVectorParam(pass.Compute, Ids.Metering, pass.Metering);
                        cmd.DispatchCompute(pass.Compute, pass.Kernel, 1, 1, 1);
                    });
                }

                desc.name = "_SgExposedColor";
                desc.clearBuffer = false;
                // Single-sampled: post-processing reads a resolved image anyway (its own outputs are single-sampled
                // too), and a copy of the camera colour's MSAA would write every sample and be resolved a second time.
                desc.msaaSamples = MSAASamples.None;
                desc.bindTextureMS = false;
                TextureHandle exposed = renderGraph.CreateTexture(desc);
                renderGraph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(source, exposed, state.Material, 0), ApplyName);
                resourceData.cameraColor = exposed;
            }

            CameraState StateOf(Camera camera) {
                if (!_cameras.TryGetValue(camera, out CameraState state)) {
                    state = new CameraState {
                        // [0]: exposure, [1]: set flag; zeros until the first measurement sets them.
                        Exposure = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, sizeof(float)),
                        Material = new Material(_shader) { hideFlags = HideFlags.HideAndDontSave },
                        Snaps = s_snaps,
                    };
                    state.Exposure.SetData(s_unset);
                    state.Material.SetBuffer(Ids.Exposure, state.Exposure);
                    _cameras.Add(camera, state);
                }
                return state;
            }

            public void Dispose() {
                foreach (CameraState state in _cameras.Values) {
                    state.Exposure.Release();
                    CoreUtils.Destroy(state.Material);
                }
                _cameras.Clear();
            }
        }

        static class Ids {
            public static readonly int Source = Shader.PropertyToID("_SgExposureSource");
            public static readonly int SourceEyes = Shader.PropertyToID("_SgExposureSourceEyes");
            public static readonly int Exposure = Shader.PropertyToID("_SgExposure");
            public static readonly int Size = Shader.PropertyToID("_SgExposureSize");
            public static readonly int Target = Shader.PropertyToID("_SgExposureTarget");
            public static readonly int Speed = Shader.PropertyToID("_SgExposureSpeed");
            public static readonly int Metering = Shader.PropertyToID("_SgExposureMetering");
        }
    }
}
