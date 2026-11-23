using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;

namespace Acurati.SimpleGi {
    /// <summary>
    /// The GPU side of Simple GI: the box buffers, the face cache, and the dispatches that update the cache.
    /// Each update traces rays from a batch of faces and blends the result into their cached indirect light.
    /// Knows nothing about scenes or components, so tests can drive it with boxes placed by hand.
    /// </summary>
    sealed class FaceCache : IDisposable {
        /// <summary>Threads per group in SimpleGiFaces.compute (SG_GROUP_SIZE): one group traces one face.</summary>
        public const int GroupSize = 64;
        public const string ComputeResourcePath = "SimpleGi/SimpleGiFaces";
        public const string ShortenSampleName = "SimpleGi.ShortenHistory";
        public const string TraceSampleName = "SimpleGi.TraceFaces";
        public const string ApplySampleName = "SimpleGi.ApplyFaces";
        const int MaxGroupsPerDispatch = 65535;

        // Samplers that collect GPU time, so each pass shows up in the Profiler's GPU module
        // (a command buffer sample named by a plain string is not timed on the GPU).
        static CustomSampler s_shortenSampler;
        static CustomSampler s_traceSampler;
        static CustomSampler s_applySampler;

        public struct Settings {
            public int RayGroupsPerUpdate;
            public int FacesPerUpdate;
            public int HistoryLength;
            /// <summary>The most updates of history a face keeps when its box moves or is switched on.</summary>
            public int HistoryAfterChange;
            public float RayOffset;
            public float MaxRayDistance;
        }

        public struct Lighting {
            /// <summary>Unit vector towards the sun.</summary>
            public Vector3 SunDirection;
            /// <summary>The sun's light as URP lights a surface with it; black for no sun.</summary>
            public Color SunColor;
            /// <summary>The sky, as Unity's ambient probe in shader layout.</summary>
            public SHCoefficients Sky;
        }

        readonly ComputeShader _compute;
        readonly int _traceKernel;
        readonly int _applyKernel;
        readonly int _shortenKernel;
        readonly GraphicsBuffer _batchBuffer;
        readonly GraphicsBuffer _changedBuffer;
        readonly Vector4[] _sky = new Vector4[7];
        readonly uint[] _changedBoxes;
        int _changedCount;
        int _cursor;
        uint _frame;

        public FaceCache(ComputeShader compute, int boxCount) {
            CreateSamplers();
            _compute = compute;
            _traceKernel = compute.FindKernel("CSTraceFaces");
            _applyKernel = compute.FindKernel("CSApplyFaces");
            _shortenKernel = compute.FindKernel("CSShortenHistory");
            BoxCount = boxCount;

            // A buffer cannot be empty, so an empty scene still gets one (unused) element.
            int boxes = Mathf.Max(boxCount, 1);
            int faces = boxes * GpuBox.FacesPerBox;
            BoxBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, boxes, GpuBox.Stride);
            SurfaceBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, boxes, PackedHalf4.Stride);
            FaceBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, faces, PackedHalf4.Stride);
            _batchBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Min(faces, MaxGroupsPerDispatch), 16);
            _changedBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, boxes, sizeof(uint));
            _changedBoxes = new uint[boxes];

            // A new buffer holds whatever was in that memory before, not zeros.
            BoxBuffer.SetData(new GpuBox[boxes]);
            SurfaceBuffer.SetData(new PackedHalf4[boxes]);
            FaceBuffer.SetData(new PackedHalf4[faces]);
        }

        public int BoxCount { get; }
        public int FaceCount => BoxCount * GpuBox.FacesPerBox;
        public GraphicsBuffer BoxBuffer { get; }
        public GraphicsBuffer SurfaceBuffer { get; }
        public GraphicsBuffer FaceBuffer { get; }

        public void SetBoxes(GpuBox[] boxes, int first, int count) {
            if (count > 0) {
                BoxBuffer.SetData(boxes, first, first, count);
            }
        }

        public void SetSurfaces(PackedHalf4[] surfaces, int first, int count) {
            if (count > 0) {
                SurfaceBuffer.SetData(surfaces, first, first, count);
            }
        }

        /// <summary>
        /// Marks boxes that moved or were switched on. At the next update their faces' history is shortened to
        /// <see cref="Settings.HistoryAfterChange"/> updates, so their light catches up quickly.
        /// </summary>
        public void MarkChanged(List<int> boxes) {
            foreach (int box in boxes) {
                if (_changedCount < _changedBoxes.Length) {
                    _changedBoxes[_changedCount++] = (uint)box;
                }
            }
        }

        /// <summary>Records one update into <paramref name="commands"/>, and returns how many faces it updates.</summary>
        public int Update(CommandBuffer commands, in Settings settings, in Lighting lighting) {
            if (FaceCount == 0) {
                return 0;
            }
            int batchSize = Mathf.Min(Mathf.Min(Mathf.Max(settings.FacesPerUpdate, 1), FaceCount), MaxGroupsPerDispatch);
            _sky[0] = lighting.Sky.SHAr;
            _sky[1] = lighting.Sky.SHAg;
            _sky[2] = lighting.Sky.SHAb;
            _sky[3] = lighting.Sky.SHBr;
            _sky[4] = lighting.Sky.SHBg;
            _sky[5] = lighting.Sky.SHBb;
            _sky[6] = lighting.Sky.SHC;

            commands.SetComputeIntParam(_compute, Ids.BoxCount, BoxCount);
            commands.SetComputeIntParam(_compute, Ids.FaceCount, FaceCount);
            commands.SetComputeIntParam(_compute, Ids.BatchStart, _cursor);
            commands.SetComputeIntParam(_compute, Ids.BatchSize, batchSize);
            commands.SetComputeIntParam(_compute, Ids.RaysPerThread, Mathf.Max(1, settings.RayGroupsPerUpdate));
            commands.SetComputeIntParam(_compute, Ids.Frame, (int)_frame);
            commands.SetComputeIntParam(_compute, Ids.HistoryLength, Mathf.Max(1, settings.HistoryLength));
            commands.SetComputeIntParam(_compute, Ids.HistoryAfterChange, Mathf.Max(0, settings.HistoryAfterChange));
            commands.SetComputeIntParam(_compute, Ids.ChangedCount, _changedCount);
            commands.SetComputeFloatParam(_compute, Ids.RayOffset, settings.RayOffset);
            commands.SetComputeFloatParam(_compute, Ids.MaxDistance, settings.MaxRayDistance);
            commands.SetComputeVectorParam(_compute, Ids.SunDirection, lighting.SunDirection);
            commands.SetComputeVectorParam(_compute, Ids.SunColor, lighting.SunColor);
            commands.SetComputeVectorArrayParam(_compute, Ids.Sky, _sky);

            if (_changedCount > 0) {
                _changedBuffer.SetData(_changedBoxes, 0, 0, _changedCount);
                commands.BeginSample(s_shortenSampler);
                commands.SetComputeBufferParam(_compute, _shortenKernel, Ids.FaceCache, FaceBuffer);
                commands.SetComputeBufferParam(_compute, _shortenKernel, Ids.ChangedBoxes, _changedBuffer);
                commands.DispatchCompute(_compute, _shortenKernel, CeilDiv(_changedCount * GpuBox.FacesPerBox, GroupSize), 1, 1);
                commands.EndSample(s_shortenSampler);
                _changedCount = 0;
            }

            commands.BeginSample(s_traceSampler);
            commands.SetComputeBufferParam(_compute, _traceKernel, Ids.Boxes, BoxBuffer);
            commands.SetComputeBufferParam(_compute, _traceKernel, Ids.BoxSurfaces, SurfaceBuffer);
            commands.SetComputeBufferParam(_compute, _traceKernel, Ids.FaceCache, FaceBuffer);
            commands.SetComputeBufferParam(_compute, _traceKernel, Ids.FaceBatch, _batchBuffer);
            commands.DispatchCompute(_compute, _traceKernel, batchSize, 1, 1);
            commands.EndSample(s_traceSampler);

            commands.BeginSample(s_applySampler);
            commands.SetComputeBufferParam(_compute, _applyKernel, Ids.FaceCache, FaceBuffer);
            commands.SetComputeBufferParam(_compute, _applyKernel, Ids.FaceBatch, _batchBuffer);
            commands.DispatchCompute(_compute, _applyKernel, CeilDiv(batchSize, GroupSize), 1, 1);
            commands.EndSample(s_applySampler);

            _cursor = (_cursor + batchSize) % FaceCount;
            _frame++;
            return batchSize;
        }

        /// <summary>Reads the cache back to the CPU, waiting for the GPU. For tests and debugging only.</summary>
        public PackedHalf4[] Read() {
            var faces = new PackedHalf4[Mathf.Max(FaceCount, GpuBox.FacesPerBox)];
            FaceBuffer.GetData(faces);
            return faces;
        }

        public void Dispose() {
            BoxBuffer.Release();
            SurfaceBuffer.Release();
            FaceBuffer.Release();
            _batchBuffer.Release();
            _changedBuffer.Release();
        }

        static void CreateSamplers() {
            if (s_traceSampler != null) {
                return;
            }
            s_shortenSampler = CustomSampler.Create(ShortenSampleName, true);
            s_traceSampler = CustomSampler.Create(TraceSampleName, true);
            s_applySampler = CustomSampler.Create(ApplySampleName, true);
        }

        static int CeilDiv(int value, int divisor) => (value + divisor - 1) / divisor;

        static class Ids {
            public static readonly int Boxes = Shader.PropertyToID("_SgBoxes");
            public static readonly int BoxCount = Shader.PropertyToID("_SgBoxCount");
            public static readonly int BoxSurfaces = Shader.PropertyToID("_SgBoxSurfaces");
            public static readonly int FaceCache = Shader.PropertyToID("_SgFaceCache");
            public static readonly int FaceBatch = Shader.PropertyToID("_SgFaceBatch");
            public static readonly int ChangedBoxes = Shader.PropertyToID("_SgChangedBoxes");
            public static readonly int ChangedCount = Shader.PropertyToID("_SgChangedCount");
            public static readonly int HistoryAfterChange = Shader.PropertyToID("_SgHistoryAfterChange");
            public static readonly int FaceCount = Shader.PropertyToID("_SgFaceCount");
            public static readonly int BatchStart = Shader.PropertyToID("_SgBatchStart");
            public static readonly int BatchSize = Shader.PropertyToID("_SgBatchSize");
            public static readonly int RaysPerThread = Shader.PropertyToID("_SgRaysPerThread");
            public static readonly int Frame = Shader.PropertyToID("_SgFrame");
            public static readonly int HistoryLength = Shader.PropertyToID("_SgHistoryLength");
            public static readonly int RayOffset = Shader.PropertyToID("_SgRayOffset");
            public static readonly int MaxDistance = Shader.PropertyToID("_SgMaxDistance");
            public static readonly int SunDirection = Shader.PropertyToID("_SgSunDirection");
            public static readonly int SunColor = Shader.PropertyToID("_SgSunColor");
            public static readonly int Sky = Shader.PropertyToID("_SgSky");
        }
    }
}
