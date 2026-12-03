using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;

namespace Acurati.SimpleGi {
    /// <summary>
    /// The GPU side of Simple GI: the box buffers, the face cache, and the dispatches that update the cache.
    /// Each update traces rays from a batch of faces and blends the result into their cached indirect light.
    /// Knows nothing about scenes or components, so tests can drive it with boxes placed by hand.
    /// </summary>
    [AutoStaticsCleanup]
    sealed partial class FaceCache : IDisposable {
        /// <summary>Threads per group in SimpleGiFaces.compute (SG_GROUP_SIZE): one group traces one face.</summary>
        public const int GroupSize = 64;
        public const string ComputeResourcePath = "SimpleGi/SimpleGiFaces";
        public const string ShortenSampleName = "SimpleGi.ShortenHistory";
        public const string TraceSampleName = "SimpleGi.TraceFaces";
        public const string ApplySampleName = "SimpleGi.ApplyFaces";
        const int MaxGroupsPerDispatch = 65535;
        /// <summary>The most texels one update takes: one thread group each at most, within one dispatch.</summary>
        public const int MaxTexelsPerUpdate = MaxGroupsPerDispatch;
        /// <summary>The most texels one thread group copies in <see cref="CopyLightFrom"/>.</summary>
        const int CopyChunk = 1024;

        // Samplers that collect GPU time, so each pass shows up in the Profiler's GPU module
        // (a command buffer sample named by a plain string is not timed on the GPU).
        static CustomSampler s_shortenSampler;
        static CustomSampler s_traceSampler;
        static CustomSampler s_applySampler;

        public struct Settings {
            /// <summary>
            /// Rays traced for a texel each time it is updated. From <see cref="GroupSize"/> up, a thread group shares a
            /// texel (rounded up to a whole number of rays per thread); below it, each thread traces its own texel.
            /// </summary>
            public int RaysPerUpdate;
            public int TexelsPerUpdate;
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
        readonly int _traceTexelsKernel;
        readonly int _applyKernel;
        readonly int _shortenKernel;
        readonly GraphicsBuffer _batchBuffer;
        readonly GraphicsBuffer _changedBuffer;
        readonly Vector4[] _sky = new Vector4[7];
        readonly uint[] _changedBoxes;
        int _changedCount;
        readonly GraphicsBuffer _rangeBuffer;
        readonly Vector2Int[] _ranges;
        readonly List<Vector2Int> _rotation = new List<Vector2Int>(2);
        int _cursor;
        uint _frame;

        /// <summary>The most storage buffers one of the compute passes uses (the trace). WebGPU guarantees only 8.</summary>
        public const int StorageBuffers = 11;

        /// <summary>A cache with one texel per face.</summary>
        public FaceCache(ComputeShader compute, int boxCount) : this(compute, OneTexelPerFace(boxCount)) { }

        /// <summary>
        /// A cache whose boxes have these texel counts along their axes (see <see cref="FaceTexels"/>). Open boxes
        /// (<paramref name="open"/>, none when null) also get texels for the inside of their faces, and are traced
        /// through where their <paramref name="coverage"/> (<see cref="BoxCoverage"/>; every face covered when null)
        /// leaves a face open. Each texel patch gets a texel per connected surface its cells see (<see cref="TexelLayout"/>),
        /// told apart in metres with the boxes' <paramref name="halfSizes"/> (unit cubes when null).
        /// </summary>
        public FaceCache(ComputeShader compute, Vector3Int[] texelCounts, bool[] open = null, uint[] coverage = null,
            Vector3[] halfSizes = null)
            : this(compute, TexelLayout.CreateBoxes(texelCounts, open, coverage ?? BoxCoverage.AllCovered(texelCounts.Length), halfSizes)) { }

        /// <summary>A cache of boxes laid out as these parts say (<see cref="TexelLayout.Box"/>), in this order.</summary>
        public FaceCache(ComputeShader compute, IReadOnlyList<TexelLayout.Box> boxParts) {
            CreateSamplers();
            _compute = compute;
            _traceKernel = compute.FindKernel("CSTraceFaces");
            _traceTexelsKernel = compute.FindKernel("CSTraceTexels");
            _applyKernel = compute.FindKernel("CSApplyFaces");
            _shortenKernel = compute.FindKernel("CSShortenHistory");
            _copyKernel = compute.FindKernel("CSCopyTexels");
            _layout = new TexelLayout(boxParts);
            BoxCount = _layout.BoxCount;
            TexelCount = _layout.TexelCount;
            uint[] coverage = _layout.Coverage;

            // A buffer cannot be empty, so an empty scene still gets one (unused) element.
            int boxes = Mathf.Max(BoxCount, 1);
            int texels = Mathf.Max(TexelCount, GpuBox.FacesPerBox);
            BoxBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, boxes, GpuBox.Stride);
            BoxTexelBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, boxes, 2 * sizeof(uint));
            CoverageBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, boxes * BoxCoverage.WordsPerBox, sizeof(uint));
            BoxPatchBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, boxes, 2 * sizeof(uint));
            PatchTexelBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _layout.PatchTexels.Length / 2, 2 * sizeof(uint));
            TexelInfoBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _layout.TexelInfo.Length / 2, 2 * sizeof(uint));
            CellSurfaceBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, boxes * BoxCoverage.WordsPerBox, sizeof(uint));
            SurfaceBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, boxes, PackedHalf4.Stride);
            FaceBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, texels, PackedHalf4.Stride);
            // Per batch entry: the new estimate as four halves (PackedHalf4).
            _batchBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Min(texels, MaxGroupsPerDispatch), PackedHalf4.Stride);
            _changedBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, boxes, sizeof(uint));
            _changedBoxes = new uint[boxes];
            // DirtyBoxes.Next gives at most one range per box plus one for a box it resumes part way.
            _ranges = new Vector2Int[boxes + 2];
            _rangeBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _ranges.Length, 2 * sizeof(int));

            // A new buffer holds whatever was in that memory before, not zeros.
            BoxBuffer.SetData(new GpuBox[boxes]);
            BoxTexelBuffer.SetData(_layout.BoxTexels);
            CoverageBuffer.SetData(coverage, 0, 0, Mathf.Min(coverage.Length, CoverageBuffer.count));
            BoxPatchBuffer.SetData(_layout.BoxPatches);
            PatchTexelBuffer.SetData(_layout.PatchTexels);
            TexelInfoBuffer.SetData(_layout.TexelInfo);
            CellSurfaceBuffer.SetData(_layout.CellSurfaces);
            SurfaceBuffer.SetData(new PackedHalf4[boxes]);
            FaceBuffer.SetData(new PackedHalf4[texels]);
        }

        readonly TexelLayout _layout;
        readonly int _copyKernel;

        public int BoxCount { get; }
        public int FaceCount => BoxCount * GpuBox.FacesPerBox;
        /// <summary>Entries in the face cache: every texel of every face.</summary>
        public int TexelCount { get; }
        public GraphicsBuffer BoxBuffer { get; }
        /// <summary>Per box: its first texel and its texel counts, packed (SgTexelCounts).</summary>
        public GraphicsBuffer BoxTexelBuffer { get; }
        /// <summary>Per box: where its mesh covers its faces (<see cref="BoxCoverage"/>).</summary>
        public GraphicsBuffer CoverageBuffer { get; }
        /// <summary>Per box: its first patch entry and its outside texel count (<see cref="TexelLayout.BoxPatches"/>).</summary>
        public GraphicsBuffer BoxPatchBuffer { get; }
        /// <summary>Per texel patch: its first texel, texel count and surfaces (<see cref="TexelLayout.PatchTexels"/>).</summary>
        public GraphicsBuffer PatchTexelBuffer { get; }
        /// <summary>Per texel: its face, side, surface, patch and a cell of its surface (<see cref="TexelLayout.TexelInfo"/>).</summary>
        public GraphicsBuffer TexelInfoBuffer { get; }
        /// <summary>Per box and face: each cell's connected surface (<see cref="FaceSurfaces"/>), laid out as the coverage.</summary>
        public GraphicsBuffer CellSurfaceBuffer { get; }
        public GraphicsBuffer SurfaceBuffer { get; }
        /// <summary>The face cache: per texel, its indirect irradiance and update count (SgPackFace).</summary>
        public GraphicsBuffer FaceBuffer { get; }

        public Vector3Int TexelCounts(int box) => _layout.PartOf(box).Counts;

        public bool IsOpen(int box) => _layout.PartOf(box).Open;

        /// <summary>A box's part of the texel layout, to build another cache with the same box in it.</summary>
        public TexelLayout.Box PartOf(int box) => _layout.PartOf(box);

        /// <summary>All of a box's texels: the outside of its faces, and their inside too if it is open.</summary>
        public int TexelsInBox(int box) => _layout.PartOf(box).Texels;

        /// <summary>Where a face's texels start in the face cache: its outside texels, or its inside ones.</summary>
        public int FirstTexel(int box, int face, bool inside = false) => _layout.FirstTexel(box) + (inside
            ? _layout.OutsideTexels(box) + FaceTexels.FirstInFace(_layout.PartOf(box).Counts, face)
            : _layout.FirstOutsideInFace(box, face));

        /// <summary>How many outside texels a face has: one per connected surface in each of its patches.</summary>
        public int OutsideTexelsInFace(int box, int face) => (face < GpuBox.FacesPerBox - 1
            ? _layout.FirstOutsideInFace(box, face + 1) : _layout.OutsideTexels(box)) - _layout.FirstOutsideInFace(box, face);

        /// <summary>The connected surface a face's coverage cell belongs to (<see cref="FaceSurfaces"/>), or <see cref="FaceSurfaces.None"/>.</summary>
        public byte SurfaceOf(int box, int face, int u, int v) => _layout.SurfaceOf(box, face, u, v);

        /// <summary>
        /// Points a kernel at everything Simple GI/Lit's lookup reads (SimpleGiSample.hlsl): the boxes, their texels,
        /// coverage and surfaces, and the face cache.
        /// </summary>
        public void SetLookupBuffers(ComputeShader compute, int kernel) {
            compute.SetBuffer(kernel, Ids.Boxes, BoxBuffer);
            compute.SetBuffer(kernel, Ids.BoxTexels, BoxTexelBuffer);
            compute.SetBuffer(kernel, Ids.BoxCoverage, CoverageBuffer);
            compute.SetBuffer(kernel, Ids.BoxPatches, BoxPatchBuffer);
            compute.SetBuffer(kernel, Ids.PatchTexels, PatchTexelBuffer);
            compute.SetBuffer(kernel, Ids.TexelInfo, TexelInfoBuffer);
            compute.SetBuffer(kernel, Ids.CellSurfaces, CellSurfaceBuffer);
            compute.SetBuffer(kernel, Ids.FaceCache, FaceBuffer);
            compute.SetInt(Ids.BoxCount, BoxCount);
        }

        /// <summary>The same as <see cref="SetLookupBuffers(ComputeShader, int)"/>, for a material (the debug view), with the boxes' albedo too.</summary>
        public void SetLookupBuffers(Material material) {
            material.SetBuffer(Ids.Boxes, BoxBuffer);
            material.SetBuffer(Ids.BoxTexels, BoxTexelBuffer);
            material.SetBuffer(Ids.BoxCoverage, CoverageBuffer);
            material.SetBuffer(Ids.BoxPatches, BoxPatchBuffer);
            material.SetBuffer(Ids.PatchTexels, PatchTexelBuffer);
            material.SetBuffer(Ids.TexelInfo, TexelInfoBuffer);
            material.SetBuffer(Ids.CellSurfaces, CellSurfaceBuffer);
            material.SetBuffer(Ids.FaceCache, FaceBuffer);
            material.SetBuffer(Ids.BoxSurfaces, SurfaceBuffer);
        }

        /// <summary>The same as <see cref="SetLookupBuffers(ComputeShader, int)"/>, as shader globals, for Simple GI/Lit.</summary>
        public void SetLookupGlobals() {
            Shader.SetGlobalBuffer(Ids.Boxes, BoxBuffer);
            Shader.SetGlobalBuffer(Ids.BoxTexels, BoxTexelBuffer);
            Shader.SetGlobalBuffer(Ids.BoxCoverage, CoverageBuffer);
            Shader.SetGlobalBuffer(Ids.BoxPatches, BoxPatchBuffer);
            Shader.SetGlobalBuffer(Ids.PatchTexels, PatchTexelBuffer);
            Shader.SetGlobalBuffer(Ids.TexelInfo, TexelInfoBuffer);
            Shader.SetGlobalBuffer(Ids.CellSurfaces, CellSurfaceBuffer);
            Shader.SetGlobalBuffer(Ids.FaceCache, FaceBuffer);
            Shader.SetGlobalInteger(Ids.BoxCount, BoxCount);
        }

        static Vector3Int[] OneTexelPerFace(int boxCount) {
            var counts = new Vector3Int[boxCount];
            for (int i = 0; i < boxCount; i++) {
                counts[i] = Vector3Int.one;
            }
            return counts;
        }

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

        /// <summary>
        /// Copies the cached light of the boxes this cache shares with <paramref name="previous"/> into this one, on the
        /// GPU, now: box <c>i</c> here takes the texels of box <c>previousOf[i]</c> there (none when it is -1). Their
        /// light and history carry on as if nothing had changed. A box's part of the layout must be the one it had there
        /// (<see cref="PartOf"/>), so its texels line up; a box whose texel count differs keeps none. Returns how many
        /// texels were copied.
        /// </summary>
        public int CopyLightFrom(FaceCache previous, IReadOnlyList<int> previousOf) {
            // Ranges of texels (from, to, count), consecutive boxes merged, each cut to CopyChunk texels for one group.
            var ranges = new List<Vector3Int>();
            int copied = 0;
            int from = 0, to = 0, count = 0;
            for (int box = 0; box < BoxCount; box++) {
                int old = previousOf[box];
                if (old < 0 || old >= previous.BoxCount || previous.TexelsInBox(old) != TexelsInBox(box)) {
                    continue;
                }
                int oldFirst = previous._layout.FirstTexel(old);
                int newFirst = _layout.FirstTexel(box);
                if (count > 0 && from + count == oldFirst && to + count == newFirst) {
                    count += TexelsInBox(box);
                } else {
                    AddRanges(ranges, from, to, count);
                    from = oldFirst;
                    to = newFirst;
                    count = TexelsInBox(box);
                }
                copied += TexelsInBox(box);
            }
            AddRanges(ranges, from, to, count);
            if (ranges.Count == 0) {
                return 0;
            }

            var rangeBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, ranges.Count, 4 * sizeof(uint));
            var words = new uint[ranges.Count * 4];
            for (int i = 0; i < ranges.Count; i++) {
                words[i * 4] = (uint)ranges[i].x;
                words[i * 4 + 1] = (uint)ranges[i].y;
                words[i * 4 + 2] = (uint)ranges[i].z;
            }
            rangeBuffer.SetData(words);
            var commands = new CommandBuffer { name = "Simple GI Copy Light" };
            commands.SetComputeBufferParam(_compute, _copyKernel, Ids.PreviousFaceCache, previous.FaceBuffer);
            commands.SetComputeBufferParam(_compute, _copyKernel, Ids.WritableFaceCache, FaceBuffer);
            commands.SetComputeBufferParam(_compute, _copyKernel, Ids.CopyRanges, rangeBuffer);
            for (int first = 0; first < ranges.Count; first += MaxGroupsPerDispatch) {
                commands.SetComputeIntParam(_compute, Ids.CopyRangeOffset, first);
                commands.DispatchCompute(_compute, _copyKernel, Mathf.Min(ranges.Count - first, MaxGroupsPerDispatch), 1, 1);
            }
            Graphics.ExecuteCommandBuffer(commands);
            commands.Release();
            // Unity frees a released buffer only once the GPU has finished the commands that read it.
            rangeBuffer.Release();
            return copied;

            static void AddRanges(List<Vector3Int> ranges, int from, int to, int count) {
                for (int done = 0; done < count; done += CopyChunk) {
                    ranges.Add(new Vector3Int(from + done, to + done, Mathf.Min(CopyChunk, count - done)));
                }
            }
        }

        /// <summary>
        /// Records an update of the next <see cref="Settings.TexelsPerUpdate"/> texels in turn, round the whole cache,
        /// and returns how many it updates. No dirty tracking: for tests and benchmarks.
        /// </summary>
        public int Update(CommandBuffer commands, in Settings settings, in Lighting lighting) {
            if (TexelCount == 0) {
                return 0;
            }
            int batch = Mathf.Min(Mathf.Min(Mathf.Max(settings.TexelsPerUpdate, 1), TexelCount), MaxTexelsPerUpdate);
            _rotation.Clear();
            int untilEnd = Mathf.Min(batch, TexelCount - _cursor);
            _rotation.Add(new Vector2Int(_cursor, untilEnd));
            if (batch > untilEnd) {
                _rotation.Add(new Vector2Int(0, batch - untilEnd));
            }
            _cursor = (_cursor + batch) % TexelCount;
            return Update(commands, settings, lighting, _rotation);
        }

        /// <summary>
        /// Records an update of the given ranges of texels (first texel, count), at most
        /// <see cref="MaxTexelsPerUpdate"/> in all and <see cref="BoxCount"/> + 2 ranges, into <paramref name="commands"/>,
        /// and returns how many texels it updates. <see cref="DirtyBoxes.Next"/> chooses them.
        /// </summary>
        public int Update(CommandBuffer commands, in Settings settings, in Lighting lighting, List<Vector2Int> ranges) {
            int batchSize = 0;
            int rangeCount = Mathf.Min(ranges.Count, _ranges.Length);
            for (int i = 0; i < rangeCount; i++) {
                // Per range: its first entry in the batch, and its first texel.
                _ranges[i] = new Vector2Int(batchSize, ranges[i].x);
                batchSize += ranges[i].y;
            }
            batchSize = Mathf.Min(batchSize, MaxTexelsPerUpdate);
            if (batchSize == 0) {
                return 0;
            }
            // Uploaded through the command buffer, so it reaches the GPU in order with the dispatches that read it, however
            // late the commands run.
            commands.SetBufferData(_rangeBuffer, _ranges, 0, 0, rangeCount);
            _sky[0] = lighting.Sky.SHAr;
            _sky[1] = lighting.Sky.SHAg;
            _sky[2] = lighting.Sky.SHAb;
            _sky[3] = lighting.Sky.SHBr;
            _sky[4] = lighting.Sky.SHBg;
            _sky[5] = lighting.Sky.SHBb;
            _sky[6] = lighting.Sky.SHC;

            commands.SetComputeIntParam(_compute, Ids.BoxCount, BoxCount);
            commands.SetComputeIntParam(_compute, Ids.RangeCount, rangeCount);
            commands.SetComputeIntParam(_compute, Ids.BatchSize, batchSize);
            int rays = Mathf.Max(1, settings.RaysPerUpdate);
            bool groupPerTexel = rays >= GroupSize;
            int traceKernel = groupPerTexel ? _traceKernel : _traceTexelsKernel;
            commands.SetComputeIntParam(_compute, Ids.RaysPerThread, groupPerTexel ? CeilDiv(rays, GroupSize) : rays);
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
                commands.SetBufferData(_changedBuffer, _changedBoxes, 0, 0, _changedCount);
                commands.BeginSample(s_shortenSampler);
                commands.SetComputeBufferParam(_compute, _shortenKernel, Ids.WritableFaceCache, FaceBuffer);
                commands.SetComputeBufferParam(_compute, _shortenKernel, Ids.ChangedBoxes, _changedBuffer);
                commands.SetComputeBufferParam(_compute, _shortenKernel, Ids.BoxTexels, BoxTexelBuffer);
                commands.SetComputeBufferParam(_compute, _shortenKernel, Ids.BoxPatches, BoxPatchBuffer);
                // One group per changed box, looping over its texels.
                commands.DispatchCompute(_compute, _shortenKernel, _changedCount, 1, 1);
                commands.EndSample(s_shortenSampler);
                _changedCount = 0;
            }

            commands.BeginSample(s_traceSampler);
            commands.SetComputeBufferParam(_compute, traceKernel, Ids.Boxes, BoxBuffer);
            commands.SetComputeBufferParam(_compute, traceKernel, Ids.BoxTexels, BoxTexelBuffer);
            commands.SetComputeBufferParam(_compute, traceKernel, Ids.BoxCoverage, CoverageBuffer);
            commands.SetComputeBufferParam(_compute, traceKernel, Ids.BoxPatches, BoxPatchBuffer);
            commands.SetComputeBufferParam(_compute, traceKernel, Ids.PatchTexels, PatchTexelBuffer);
            commands.SetComputeBufferParam(_compute, traceKernel, Ids.TexelInfo, TexelInfoBuffer);
            commands.SetComputeBufferParam(_compute, traceKernel, Ids.CellSurfaces, CellSurfaceBuffer);
            commands.SetComputeBufferParam(_compute, traceKernel, Ids.BoxSurfaces, SurfaceBuffer);
            commands.SetComputeBufferParam(_compute, traceKernel, Ids.FaceCache, FaceBuffer);
            commands.SetComputeBufferParam(_compute, traceKernel, Ids.WritableFaceBatch, _batchBuffer);
            commands.SetComputeBufferParam(_compute, traceKernel, Ids.BatchRanges, _rangeBuffer);
            commands.DispatchCompute(_compute, traceKernel, groupPerTexel ? batchSize : CeilDiv(batchSize, GroupSize), 1, 1);
            commands.EndSample(s_traceSampler);

            commands.BeginSample(s_applySampler);
            commands.SetComputeBufferParam(_compute, _applyKernel, Ids.WritableFaceCache, FaceBuffer);
            commands.SetComputeBufferParam(_compute, _applyKernel, Ids.FaceBatch, _batchBuffer);
            commands.SetComputeBufferParam(_compute, _applyKernel, Ids.BatchRanges, _rangeBuffer);
            commands.DispatchCompute(_compute, _applyKernel, CeilDiv(batchSize, GroupSize), 1, 1);
            commands.EndSample(s_applySampler);

            _frame++;
            return batchSize;
        }

        /// <summary>Reads the cache (every texel) back to the CPU, waiting for the GPU. For tests and debugging only.</summary>
        public PackedHalf4[] Read() {
            var texels = new PackedHalf4[Mathf.Max(TexelCount, GpuBox.FacesPerBox)];
            FaceBuffer.GetData(texels);
            return texels;
        }

        public void Dispose() {
            BoxBuffer.Release();
            BoxTexelBuffer.Release();
            CoverageBuffer.Release();
            BoxPatchBuffer.Release();
            PatchTexelBuffer.Release();
            TexelInfoBuffer.Release();
            CellSurfaceBuffer.Release();
            SurfaceBuffer.Release();
            FaceBuffer.Release();
            _batchBuffer.Release();
            _changedBuffer.Release();
            _rangeBuffer.Release();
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
            /// <summary>The face cache where a kernel writes it; the tracing kernels and the lookup read it as <see cref="FaceCache"/>.</summary>
            public static readonly int WritableFaceCache = Shader.PropertyToID("_SgWritableFaceCache");
            public static readonly int FaceBatch = Shader.PropertyToID("_SgFaceBatch");
            /// <summary>The batch where the tracing kernels write it; the apply kernel reads it as <see cref="FaceBatch"/>.</summary>
            public static readonly int WritableFaceBatch = Shader.PropertyToID("_SgWritableFaceBatch");
            public static readonly int ChangedBoxes = Shader.PropertyToID("_SgChangedBoxes");
            public static readonly int PreviousFaceCache = Shader.PropertyToID("_SgPreviousFaceCache");
            public static readonly int CopyRanges = Shader.PropertyToID("_SgCopyRanges");
            public static readonly int CopyRangeOffset = Shader.PropertyToID("_SgCopyRangeOffset");
            public static readonly int ChangedCount = Shader.PropertyToID("_SgChangedCount");
            public static readonly int HistoryAfterChange = Shader.PropertyToID("_SgHistoryAfterChange");
            public static readonly int BatchRanges = Shader.PropertyToID("_SgBatchRanges");
            public static readonly int RangeCount = Shader.PropertyToID("_SgRangeCount");
            public static readonly int BoxTexels = Shader.PropertyToID("_SgBoxTexels");
            public static readonly int BoxCoverage = Shader.PropertyToID("_SgBoxCoverage");
            public static readonly int BoxPatches = Shader.PropertyToID("_SgBoxPatches");
            public static readonly int PatchTexels = Shader.PropertyToID("_SgPatchTexels");
            public static readonly int TexelInfo = Shader.PropertyToID("_SgTexelInfo");
            public static readonly int CellSurfaces = Shader.PropertyToID("_SgCellSurfaces");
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
