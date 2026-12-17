using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// The GPU side of a volume: the baked data in buffers, the light rebuilt in them every update, the light texture
    /// pixels read, and the three dispatches of an update (TexelLinkedGiUpdate.compute). Knows nothing about scenes, so tests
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
        readonly int _injectKernel;
        readonly int _parentsKernel;
        readonly int _gatherKernel;
        readonly int _paddingKernel;
        readonly List<GraphicsBuffer> _buffers = new List<GraphicsBuffer>();
        readonly GraphicsBuffer _positions;
        readonly GraphicsBuffer _normals;
        readonly GraphicsBuffer _albedo;
        readonly GraphicsBuffer _emission;
        readonly GraphicsBuffer _sky;
        readonly GraphicsBuffer _pixels;
        readonly GraphicsBuffer _visibility;
        readonly GraphicsBuffer _links;
        readonly GraphicsBuffer _clusterTexels;
        readonly GraphicsBuffer _parentClusters;
        readonly GraphicsBuffer _padding;
        readonly GraphicsBuffer _incoming;
        readonly GraphicsBuffer _outgoing;
        readonly Vector4[] _skyVectors = new Vector4[3];

        public TexelLinkedGiRuntime(ComputeShader compute, TexelLinkedGiData data) {
            CreateSamplers();
            _compute = compute;
            _injectKernel = compute.FindKernel("CSInject");
            _parentsKernel = compute.FindKernel("CSParents");
            _gatherKernel = compute.FindKernel("CSGather");
            _paddingKernel = compute.FindKernel("CSPadding");
            TexelCount = data.TexelCount;
            ClusterCount = data.ClusterCount;
            ParentCount = data.ParentCount;
            LinksPerTexel = data.LinksPerTexel;
            PaddingCount = data.PaddingCount;

            _positions = Buffer(data.TexelPositions, 16);
            _normals = Buffer(data.TexelNormals, 16);
            _albedo = Buffer(data.TexelAlbedo, 8);
            _emission = Buffer(data.TexelEmission, 8);
            _sky = Buffer(data.TexelSky, 8);
            _pixels = Buffer(data.TexelPixels, 4);
            _visibility = Buffer(data.Visibility, 4);
            _links = Buffer(data.Links, 4);
            _clusterTexels = Buffer(data.ClusterTexels, 4);
            _parentClusters = Buffer(data.ParentClusters, 4);
            _padding = Buffer(data.Padding, 8);
            // The light starts dark; a new buffer holds whatever was in that memory before, not zeros.
            _incoming = Buffer(new uint[Mathf.Max(TexelCount, 1) * 2], 8);
            _outgoing = Buffer(new uint[Mathf.Max(ClusterCount + ParentCount, 1) * 2], 8);

            LightTexture = new RenderTexture(Mathf.Max(data.AtlasWidth, 1), Mathf.Max(data.AtlasHeight, 1), 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) {
                name = "TexelLinkedGi Light",
                enableRandomWrite = true,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
            };
            LightTexture.Create();
            // Pixels no texel writes (gaps between charts) stay black, not whatever the memory held.
            var clear = new CommandBuffer { name = "TexelLinkedGi Clear" };
            clear.SetRenderTarget(LightTexture);
            clear.ClearRenderTarget(false, true, Color.clear);
            Graphics.ExecuteCommandBuffer(clear);
            clear.Release();
        }

        public int TexelCount { get; }
        public int ClusterCount { get; }
        public int ParentCount { get; }
        public int LinksPerTexel { get; }
        public int PaddingCount { get; }
        /// <summary>The indirect light per texel, read by Texel Linked GI/Lit through UV1.</summary>
        public RenderTexture LightTexture { get; }

        /// <summary>
        /// Records one update into <paramref name="commands"/>: inject the lights (<see cref="TexelLinkedGiLights.Data"/>,
        /// <paramref name="lightCount"/> of them) and the sky (URP's ambient probe, as shader constants), gather, pad.
        /// </summary>
        public void Record(CommandBuffer commands, Vector4[] lights, int lightCount, SHCoefficients sky) {
            if (TexelCount == 0) {
                return;
            }
            _skyVectors[0] = sky.SHAr;
            _skyVectors[1] = sky.SHAg;
            _skyVectors[2] = sky.SHAb;
            commands.SetComputeIntParam(_compute, Ids.TexelCount, TexelCount);
            commands.SetComputeIntParam(_compute, Ids.ClusterCount, ClusterCount);
            commands.SetComputeIntParam(_compute, Ids.LinksPerTexel, LinksPerTexel);
            commands.SetComputeIntParam(_compute, Ids.PaddingCount, PaddingCount);
            commands.SetComputeIntParam(_compute, Ids.LightCount, lightCount);
            commands.SetComputeVectorArrayParam(_compute, Ids.Lights, lights);
            commands.SetComputeVectorArrayParam(_compute, Ids.Sky, _skyVectors);

            commands.BeginSample(s_injectSampler);
            commands.SetComputeBufferParam(_compute, _injectKernel, Ids.ClusterTexels, _clusterTexels);
            commands.SetComputeBufferParam(_compute, _injectKernel, Ids.TexelPositions, _positions);
            commands.SetComputeBufferParam(_compute, _injectKernel, Ids.TexelNormals, _normals);
            commands.SetComputeBufferParam(_compute, _injectKernel, Ids.TexelAlbedo, _albedo);
            commands.SetComputeBufferParam(_compute, _injectKernel, Ids.TexelEmission, _emission);
            commands.SetComputeBufferParam(_compute, _injectKernel, Ids.Visibility, _visibility);
            commands.SetComputeBufferParam(_compute, _injectKernel, Ids.Incoming, _incoming);
            commands.SetComputeBufferParam(_compute, _injectKernel, Ids.WritableOutgoing, _outgoing);
            commands.DispatchCompute(_compute, _injectKernel, CeilDiv(ClusterCount * TexelLinkedGiData.ClusterSlots, GroupSize), 1, 1);
            if (ParentCount > 0) {
                commands.SetComputeIntParam(_compute, Ids.ParentCount, ParentCount);
                commands.SetComputeBufferParam(_compute, _parentsKernel, Ids.ParentClusters, _parentClusters);
                commands.SetComputeBufferParam(_compute, _parentsKernel, Ids.WritableOutgoing, _outgoing);
                commands.DispatchCompute(_compute, _parentsKernel, CeilDiv(ParentCount * TexelLinkedGiData.ParentSlots, GroupSize), 1, 1);
            }
            commands.EndSample(s_injectSampler);

            commands.BeginSample(s_gatherSampler);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.TexelSky, _sky);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.TexelPixels, _pixels);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.Links, _links);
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
            public static readonly int TexelNormals = Shader.PropertyToID("_TexelNormals");
            public static readonly int TexelAlbedo = Shader.PropertyToID("_TexelAlbedo");
            public static readonly int TexelEmission = Shader.PropertyToID("_TexelEmission");
            public static readonly int TexelSky = Shader.PropertyToID("_TexelSky");
            public static readonly int TexelPixels = Shader.PropertyToID("_TexelPixels");
            public static readonly int Visibility = Shader.PropertyToID("_Visibility");
            public static readonly int Links = Shader.PropertyToID("_Links");
            public static readonly int ClusterTexels = Shader.PropertyToID("_ClusterTexels");
            public static readonly int ParentClusters = Shader.PropertyToID("_ParentClusters");
            public static readonly int ParentCount = Shader.PropertyToID("_ParentCount");
            public static readonly int Padding = Shader.PropertyToID("_Padding");
            public static readonly int Incoming = Shader.PropertyToID("_Incoming");
            public static readonly int WritableIncoming = Shader.PropertyToID("_WritableIncoming");
            public static readonly int Outgoing = Shader.PropertyToID("_Outgoing");
            public static readonly int WritableOutgoing = Shader.PropertyToID("_WritableOutgoing");
            public static readonly int WritableLight = Shader.PropertyToID("_WritableLight");
            public static readonly int TexelCount = Shader.PropertyToID("_TexelCount");
            public static readonly int ClusterCount = Shader.PropertyToID("_ClusterCount");
            public static readonly int LinksPerTexel = Shader.PropertyToID("_LinksPerTexel");
            public static readonly int PaddingCount = Shader.PropertyToID("_PaddingCount");
            public static readonly int LightCount = Shader.PropertyToID("_LightCount");
            public static readonly int Lights = Shader.PropertyToID("_Lights");
            public static readonly int Sky = Shader.PropertyToID("_Sky");
        }
    }
}
