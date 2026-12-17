using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// The GPU side of a volume: the baked data in buffers, the light rebuilt in them every update, the light texture
    /// pixels read, and the dispatches of an update (TexelLinkedGiUpdate.compute). Knows nothing about scenes, so tests
    /// can drive it with data built by hand.
    /// </summary>
    [AutoStaticsCleanup]
    sealed partial class TexelLinkedGiRuntime : IDisposable {
        /// <summary>The most storage buffers one of the compute passes uses (inject). WebGPU guarantees only 8.</summary>
        public const int StorageBuffers = 8;

        public const string ComputeResourcePath = "TexelLinkedGi/TexelLinkedGiUpdate";
        public const string InjectSampleName = "TexelLinkedGi.Inject";
        public const string GatherSampleName = "TexelLinkedGi.Gather";
        public const string PaddingSampleName = "TexelLinkedGi.Padding";
        const int GroupSize = 64;

        static CustomSampler s_injectSampler;
        static CustomSampler s_gatherSampler;
        static CustomSampler s_paddingSampler;

        readonly ComputeShader _compute;
        readonly int _outgoingKernel;
        readonly int _levelKernel;
        readonly int[] _levelFirst;
        readonly int _gatherKernel;
        readonly int _paddingKernel;
        readonly List<GraphicsBuffer> _buffers = new List<GraphicsBuffer>();
        readonly GraphicsBuffer _positions;
        readonly GraphicsBuffer _albedo;
        readonly GraphicsBuffer _emission;
        readonly GraphicsBuffer _sky;
        readonly GraphicsBuffer _pixels;
        readonly GraphicsBuffer _links;
        readonly GraphicsBuffer _linkBlocks;
        readonly GraphicsBuffer _nodeChildren;
        readonly GraphicsBuffer _padding;
        readonly GraphicsBuffer _incoming;
        readonly GraphicsBuffer _outgoing;
        readonly Vector4[] _skyVectors = new Vector4[3];

        public TexelLinkedGiRuntime(ComputeShader compute, TexelLinkedGiData data) {
            CreateSamplers();
            _compute = compute;
            _outgoingKernel = compute.FindKernel("CSOutgoing");
            _levelKernel = compute.FindKernel("CSLevel");
            _gatherKernel = compute.FindKernel("CSGather");
            _paddingKernel = compute.FindKernel("CSPadding");
            TexelCount = data.TexelCount;
            NodeCount = data.NodeCount;
            LinkSlots = data.Links.Length / 2;
            PaddingCount = data.PaddingCount;
            _levelFirst = Array.ConvertAll(data.LevelFirst, first => (int)first);

            _positions = Buffer(data.TexelPositions, 16);
            _albedo = Buffer(data.TexelAlbedo, 8);
            _emission = Buffer(data.TexelEmission, 8);
            _sky = Buffer(data.TexelSky, 8);
            _pixels = Buffer(data.TexelPixels, 4);
            _links = Buffer(data.Links, 8);
            _linkBlocks = Buffer(data.LinkBlocks, 8);
            _nodeChildren = Buffer(data.NodeChildren, 8);
            _padding = Buffer(data.Padding, 8);
            // The light starts dark; a new buffer holds whatever was in that memory before, not zeros.
            _incoming = Buffer(new uint[Mathf.Max(TexelCount, 1) * 2], 8);
            _outgoing = Buffer(new uint[Mathf.Max(NodeCount, 1) * 2], 8);

            LightTexture = new RenderTexture(Mathf.Max(data.AtlasWidth, 1), Mathf.Max(data.AtlasHeight, 1), 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) {
                name = "TexelLinkedGi Light",
                enableRandomWrite = true,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
            };
            CreateLightTexture(null);
            CreateInjection(data);
        }

        public int TexelCount { get; }
        public int NodeCount { get; }
        /// <summary>Link slots in all, empty ones included.</summary>
        public int LinkSlots { get; }
        public int PaddingCount { get; }
        /// <summary>The indirect light per texel, read by Texel Linked GI/Lit through UV1.</summary>
        public RenderTexture LightTexture { get; }

        /// <summary>
        /// Records one update into <paramref name="commands"/>: the lights' direct light drawn and scattered to the texels
        /// (<paramref name="lightCount"/> of <paramref name="lights"/>), the texels' outgoing light from it and the light they
        /// received, the pyramid's levels, the gather with the sky (URP's ambient probe, as shader constants), and the padding.
        /// </summary>
        public void Record(CommandBuffer commands, TexelLinkedGiLights.Source[] lights, int lightCount, SHCoefficients sky) {
            if (TexelCount == 0) {
                return;
            }
            // A render texture is lost with the device (a reset, a driver update, Android pausing): made again and
            // cleared, this update's gather and padding fill it, as every update does.
            if (!LightTexture.IsCreated()) {
                CreateLightTexture(commands);
            }
            _skyVectors[0] = sky.SHAr;
            _skyVectors[1] = sky.SHAg;
            _skyVectors[2] = sky.SHAb;
            commands.SetComputeIntParam(_compute, Ids.TexelCount, TexelCount);
            commands.SetComputeIntParam(_compute, Ids.PaddingCount, PaddingCount);
            commands.SetComputeVectorArrayParam(_compute, Ids.Sky, _skyVectors);

            commands.BeginSample(s_injectSampler);
            RecordInjection(commands, lights, lightCount);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.Direct, _direct);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.TexelAlbedo, _albedo);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.TexelEmission, _emission);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.Incoming, _incoming);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.WritableOutgoing, _outgoing);
            commands.DispatchCompute(_compute, _outgoingKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
            commands.SetComputeBufferParam(_compute, _levelKernel, Ids.NodeChildren, _nodeChildren);
            commands.SetComputeBufferParam(_compute, _levelKernel, Ids.WritableOutgoing, _outgoing);
            for (int level = 1; level + 1 < _levelFirst.Length; level++) {
                int count = _levelFirst[level + 1] - _levelFirst[level];
                if (count <= 0) {
                    continue;
                }
                commands.SetComputeIntParam(_compute, Ids.LevelFirst, _levelFirst[level]);
                commands.SetComputeIntParam(_compute, Ids.LevelEnd, _levelFirst[level + 1]);
                commands.DispatchCompute(_compute, _levelKernel, CeilDiv(count, GroupSize), 1, 1);
            }
            commands.EndSample(s_injectSampler);

            commands.BeginSample(s_gatherSampler);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.TexelSky, _sky);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.TexelPixels, _pixels);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.Links, _links);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.LinkBlocks, _linkBlocks);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.Outgoing, _outgoing);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.WritableIncoming, _incoming);
            commands.SetComputeTextureParam(_compute, _gatherKernel, Ids.WritableLight, LightTexture);
            commands.DispatchCompute(_compute, _gatherKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
            commands.EndSample(s_gatherSampler);

            if (PaddingCount > 0) {
                commands.BeginSample(s_paddingSampler);
                commands.SetComputeBufferParam(_compute, _paddingKernel, Ids.Padding, _padding);
                commands.SetComputeBufferParam(_compute, _paddingKernel, Ids.Incoming, _incoming);
                commands.SetComputeTextureParam(_compute, _paddingKernel, Ids.WritableLight, LightTexture);
                commands.DispatchCompute(_compute, _paddingKernel, CeilDiv(PaddingCount, GroupSize), 1, 1);
                commands.EndSample(s_paddingSampler);
            }
        }

        // Creates the light texture and clears it, so that pixels no texel writes (gaps between charts) stay black, not
        // whatever the memory held: at once, or in the given commands.
        void CreateLightTexture(CommandBuffer commands) {
            LightTexture.Create();
            CommandBuffer clear = commands ?? new CommandBuffer { name = "TexelLinkedGi Clear" };
            clear.SetRenderTarget(LightTexture);
            clear.ClearRenderTarget(false, true, Color.clear);
            if (commands == null) {
                Graphics.ExecuteCommandBuffer(clear);
                clear.Release();
            }
        }

        /// <summary>Reads the light texture back, waiting for the GPU. For tests and debugging only.</summary>
        public Color[] ReadLight() {
            var texture = new Texture2D(LightTexture.width, LightTexture.height, TextureFormat.RGBAHalf, false, true);
            RenderTexture active = RenderTexture.active;
            RenderTexture.active = LightTexture;
            texture.ReadPixels(new Rect(0, 0, LightTexture.width, LightTexture.height), 0, 0);
            RenderTexture.active = active;
            Color[] pixels = texture.GetPixels();
            UnityEngine.Object.DestroyImmediate(texture);
            return pixels;
        }

        /// <summary>Reads every texel's incoming light back, waiting for the GPU. For tests and debugging only.</summary>
        public Vector3[] ReadIncoming() {
            var words = new uint[Mathf.Max(TexelCount, 1) * 2];
            _incoming.GetData(words);
            var light = new Vector3[TexelCount];
            for (int i = 0; i < TexelCount; i++) {
                light[i] = new Vector3(Mathf.HalfToFloat((ushort)(words[i * 2] & 0xFFFF)), Mathf.HalfToFloat((ushort)(words[i * 2] >> 16)),
                    Mathf.HalfToFloat((ushort)(words[i * 2 + 1] & 0xFFFF)));
            }
            return light;
        }

        public void Dispose() {
            foreach (GraphicsBuffer buffer in _buffers) {
                buffer.Release();
            }
            _buffers.Clear();
            DisposeInjection();
            if (LightTexture != null) {
                LightTexture.Release();
                if (Application.isPlaying) {
                    UnityEngine.Object.Destroy(LightTexture);
                } else {
                    UnityEngine.Object.DestroyImmediate(LightTexture);
                }
            }
        }

        GraphicsBuffer Buffer<T>(T[] data, int stride) where T : struct {
            int elementSize = System.Runtime.InteropServices.Marshal.SizeOf<T>();
            int count = data.Length * elementSize / stride;
            // A buffer cannot be empty: an empty array gets one unused element.
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(count, 1), stride);
            if (count > 0) {
                buffer.SetData(data);
            }
            _buffers.Add(buffer);
            return buffer;
        }

        static int CeilDiv(int value, int divisor) => Mathf.Max(1, (value + divisor - 1) / divisor);

        static void CreateSamplers() {
            if (s_injectSampler != null) {
                return;
            }
            s_injectSampler = CustomSampler.Create(InjectSampleName, true);
            s_gatherSampler = CustomSampler.Create(GatherSampleName, true);
            s_paddingSampler = CustomSampler.Create(PaddingSampleName, true);
        }

        static class Ids {
            public static readonly int TexelPositions = Shader.PropertyToID("_TexelPositions");
            public static readonly int TexelAlbedo = Shader.PropertyToID("_TexelAlbedo");
            public static readonly int TexelEmission = Shader.PropertyToID("_TexelEmission");
            public static readonly int TexelSky = Shader.PropertyToID("_TexelSky");
            public static readonly int TexelPixels = Shader.PropertyToID("_TexelPixels");
            public static readonly int NodeCount = Shader.PropertyToID("_NodeCount");
            public static readonly int AtlasWidth = Shader.PropertyToID("_AtlasWidth");
            public static readonly int AtlasHeight = Shader.PropertyToID("_AtlasHeight");
            public static readonly int Direct = Shader.PropertyToID("_Direct");
            public static readonly int WritableDirect = Shader.PropertyToID("_WritableDirect");
            public static readonly int Flux = Shader.PropertyToID("_Flux");
            public static readonly int InjectIds = Shader.PropertyToID("_Ids");
            public static readonly int PixelTexels = Shader.PropertyToID("_PixelTexels");
            public static readonly int NodeInfo = Shader.PropertyToID("_NodeInfo");
            public static readonly int TexelSides = Shader.PropertyToID("_TexelSides");
            public static readonly int IdsSize = Shader.PropertyToID("_IdsSize");
            public static readonly int IdsSlices = Shader.PropertyToID("_IdsSlices");
            public static readonly int FluxScale = Shader.PropertyToID("_FluxScale");
            public static readonly int LightColour = Shader.PropertyToID("_LightColour");
            public static readonly int InjectLight = Shader.PropertyToID("_TexelLinkedGiInjectLight");
            public static readonly int InjectFade = Shader.PropertyToID("_TexelLinkedGiInjectFade");
            public static readonly int InjectSpot = Shader.PropertyToID("_TexelLinkedGiInjectSpot");
            public static readonly int InjectView = Shader.PropertyToID("_TexelLinkedGiInjectView");
            public static readonly int Links = Shader.PropertyToID("_Links");
            public static readonly int NodeChildren = Shader.PropertyToID("_NodeChildren");
            public static readonly int LevelFirst = Shader.PropertyToID("_LevelFirst");
            public static readonly int LevelEnd = Shader.PropertyToID("_LevelEnd");
            public static readonly int Padding = Shader.PropertyToID("_Padding");
            public static readonly int Incoming = Shader.PropertyToID("_Incoming");
            public static readonly int WritableIncoming = Shader.PropertyToID("_WritableIncoming");
            public static readonly int Outgoing = Shader.PropertyToID("_Outgoing");
            public static readonly int WritableOutgoing = Shader.PropertyToID("_WritableOutgoing");
            public static readonly int WritableLight = Shader.PropertyToID("_WritableLight");
            public static readonly int TexelCount = Shader.PropertyToID("_TexelCount");
            public static readonly int LinkBlocks = Shader.PropertyToID("_LinkBlocks");
            public static readonly int PaddingCount = Shader.PropertyToID("_PaddingCount");
            public static readonly int Sky = Shader.PropertyToID("_Sky");
        }
    }
}
