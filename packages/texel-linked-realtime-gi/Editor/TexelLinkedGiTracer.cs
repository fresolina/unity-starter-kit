using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// The bake's rays on the GPU (Docs/texel-linked-realtime-gi/design.md, Rays): the static triangles in Baked GI's
    /// stackless hierarchy (<see cref="GpuBvh"/>), and rays made per texel as <see cref="TexelLinkedGiRays"/> makes them on
    /// the CPU, traced a slice of texels at a time; or rays given, for probes and tests. Each ray comes back as a record:
    /// the triangle it hit, by its index in the list the hierarchy was built from, its distance and barycentrics, a back
    /// face, and the openings it crossed before it ended. Mirrors Editor/Resources/TexelLinkedGi/TexelLinkedGiTrace.compute.
    /// </summary>
    sealed class TexelLinkedGiTracer : IDisposable {
        const string ShaderPath = "TexelLinkedGi/TexelLinkedGiTrace";
        const int GroupSize = 64;
        const int MaxGroups = 65535;
        const int WordsPerRecord = 4;
        public const uint NoTriangle = 0xFFFFFFFFu;
        public const uint NoOpening = 0xFFu;
        /// <summary>The most openings a volume holds: the GPU's candidate keys name an opening in six bits, less one for none.</summary>
        public const int MaxOpenings = 63;

        /// <summary>One ray's record.</summary>
        public struct Ray {
            /// <summary>The triangle it hit, as listed when the tracer was made, or <see cref="NoTriangle"/>.</summary>
            public uint Triangle;
            /// <summary>Its distance to the hit; its longest distance when it hit nothing.</summary>
            public float T;
            /// <summary>The hit's barycentrics, to 1 / 65,535.</summary>
            public float U;
            public float V;
            public bool BackFace;
            /// <summary>The first and second opening it crossed before it ended, nearest first, or <see cref="NoOpening"/>.</summary>
            public uint FirstOpening;
            public uint SecondOpening;
        }

        /// <summary>
        /// A trace's records as they came back, four words a ray, each read when asked for: turning them all into
        /// <see cref="Ray"/>s at once took as long as tracing them. They hold the tracer's own array: they are good until
        /// it traces again.
        /// </summary>
        public readonly struct Records {
            readonly uint[] _words;
            readonly int[] _order;

            public int Count { get; }

            internal Records(uint[] words, int count, int[] order) {
                _words = words;
                _order = order;
                Count = count;
            }

            public Ray this[int i] {
                get {
                    int w = i * WordsPerRecord;
                    uint triangle = _words[w];
                    uint uv = _words[w + 2];
                    uint flags = _words[w + 3];
                    return new Ray {
                        Triangle = triangle == NoTriangle ? NoTriangle : (uint)_order[triangle],
                        T = BitConverter.Int32BitsToSingle((int)_words[w + 1]),
                        U = (uv & 0xFFFFu) * (1f / 65535f),
                        V = (uv >> 16) * (1f / 65535f),
                        BackFace = (flags & 0x80000000u) != 0u,
                        FirstOpening = flags & 0xFFu,
                        SecondOpening = (flags >> 8) & 0xFFu,
                    };
                }
            }
        }

        readonly ComputeShader _shader;
        readonly int _texelKernel;
        readonly int _rayKernel;
        readonly int _filterKernel;
        readonly int _referenceKernel;
        readonly GraphicsBuffer _nodes;
        readonly GraphicsBuffer _triangles;
        readonly GraphicsBuffer _openings;
        readonly int[] _order;
        readonly int _nodeCount;
        readonly int _openingCount;
        GraphicsBuffer _records;
        GraphicsBuffer _texelInfo;
        GraphicsBuffer _positions;
        GraphicsBuffer _normals;
        GraphicsBuffer _results;
        readonly List<GraphicsBuffer> _sceneBuffers = new List<GraphicsBuffer>();
        GraphicsBuffer _texelInfoAll;
        GraphicsBuffer _samplePositions;
        GraphicsBuffer _sampleNormals;
        GraphicsBuffer _texelNormals;
        GraphicsBuffer _triangleInfo;
        GraphicsBuffer _receivers;
        GraphicsBuffer _pixelTexels;
        GraphicsBuffer _texelBlocks;
        GraphicsBuffer _blocks;
        GraphicsBuffer _blockNeighbours;
        int _atlasWidth;
        GraphicsBuffer _referenceLight;
        int _referenceLights;
        int _referenceTexels;
        GraphicsBuffer _candidates;
        GraphicsBuffer _texelList;
        GraphicsBuffer _candidateCount;
        int _occlusionKernel;
        GraphicsBuffer _aoPoints;
        GraphicsBuffer _aoNormals;
        GraphicsBuffer _aoOpen;
        Pending _pending;

        /// <summary>The bytes read back from the GPU so far.</summary>
        public long BytesReadBack { get; private set; }
        uint[] _words = Array.Empty<uint>();

        /// <summary>Whether this machine can trace on the GPU.</summary>
        public static bool Supported => SystemInfo.supportsComputeShaders && Resources.Load<ComputeShader>(ShaderPath) != null;

        /// <summary>
        /// A tracer of the triangles over <paramref name="vertices"/>, three <paramref name="indices"/> each, and the openings,
        /// all relative to <paramref name="origin"/>, as the rays it will trace.
        /// </summary>
        public TexelLinkedGiTracer(IReadOnlyList<Vector3> vertices, IReadOnlyList<int> indices, IReadOnlyList<TexelLinkedGiOpening> openings,
            Vector3 origin = default) {
            if (openings.Count > MaxOpenings) {
                throw new InvalidOperationException($"{openings.Count} openings; a volume holds at most {MaxOpenings}.");
            }
            _shader = Resources.Load<ComputeShader>(ShaderPath);
            _texelKernel = _shader.FindKernel("CSTrace");
            _rayKernel = _shader.FindKernel("CSTraceRays");
            _filterKernel = _shader.FindKernel("CSFilter");
            _referenceKernel = _shader.FindKernel("CSReference");
            _occlusionKernel = _shader.FindKernel("CSOcclusion");
            (uint[] nodes, Vector4[] triangles, int[] order) = GpuBvh.Build(vertices, indices);
            _order = order;
            _nodeCount = nodes.Length / 8;
            _nodes = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, nodes.Length / 4), 16);
            if (nodes.Length > 0) {
                _nodes.SetData(nodes);
            }
            _triangles = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, triangles.Length), 16);
            if (triangles.Length > 0) {
                _triangles.SetData(triangles);
            }
            _openingCount = openings.Count;
            var packed = new Vector4[Mathf.Max(1, openings.Count) * 4];
            for (int o = 0; o < openings.Count; o++) {
                var opening = new TexelLinkedGiRays.Opening(openings[o], origin);
                packed[o * 4] = new Vector4(opening.Centre.x, opening.Centre.y, opening.Centre.z, opening.HalfWidth);
                packed[o * 4 + 1] = new Vector4(opening.Right.x, opening.Right.y, opening.Right.z, opening.HalfHeight);
                packed[o * 4 + 2] = opening.Up;
                packed[o * 4 + 3] = opening.Outward;
            }
            _openings = new GraphicsBuffer(GraphicsBuffer.Target.Structured, packed.Length, 16);
            _openings.SetData(packed);
        }

        /// <summary>Words of a texel's results from the filter (TexelLinkedGiTrace.compute's CSFilter): a header, its visibility map, its sky, its candidates.</summary>
        public const int ResultHeader = 10;
        public const int ResultVisibility = TexelLinkedGiData.VisibilityWordsPerTexel;
        public const int SkyPaths = 8;
        public const int ResultSky = SkyPaths * 5;
        /// <summary>The most candidate links a texel's table holds; past it, the texel overflows and is traced again in parts.</summary>
        public const int MaxCandidates = 2048;
        public const int ResultStride = ResultHeader + ResultVisibility + ResultSky;

        /// <summary>What the filter needs of the bake beyond the triangles (TexelLinkedGiTrace.compute's CSFilter).</summary>
        public sealed class FilterScene {
            /// <summary>Per texel, four: its first sample point, their count, its pattern, flags (bit 0: it lost sample points).</summary>
            public uint[] TexelInfo;
            public Vector4[] SamplePositions;
            public Vector4[] SampleNormals;
            public Vector4[] TexelNormals;
            /// <summary>
            /// Per triangle, as listed when the tracer was made, two: its UV in atlas pixels at its first vertex (xy) and second
            /// (zw); at its third (xy), its receiver (z, its index as a value; -1 for an occluder) and its texels per metre (w).
            /// </summary>
            public Vector4[] TriangleInfo;
            /// <summary>Per receiver, four: its bordered rect's corner in the atlas, x and y, and its side.</summary>
            public uint[] Receivers;
            /// <summary>Per atlas pixel: the texel it holds or copies, bit 31 if its own; <see cref="NoTriangle"/> for none.</summary>
            public uint[] PixelTexels;
            public int AtlasWidth;
            /// <summary>The pyramid: per texel per level its block; per block four (node, sends, x, y); per block nine neighbours.</summary>
            public uint[] TexelBlocks;
            public uint[] Blocks;
            public uint[] BlockNeighbours;
        }

        /// <summary>
        /// A slice's filtered results (<see cref="DispatchFilter"/>), per texel of the slice: its candidate links, as keys
        /// (node, and path above it) and weights in fixed point (TexelLinkedGiLinks.One), in no order; how its rays ended;
        /// whether its table overflowed; its visibility map; its sky per opening path. They hold the array they were
        /// collected into: good until it is reused.
        /// </summary>
        public readonly struct FilterResults {
            readonly uint[] _words;

            public int Count { get; }

            readonly uint[] _candidates;

            internal FilterResults(uint[] words, uint[] candidates, int count) {
                _candidates = candidates;
                _words = words;
                Count = count;
            }

            public int CandidateCount(int texel) => (int)_words[texel * ResultStride];
            public (uint key, uint weight) Candidate(int texel, int k) {
                int at = ((int)_words[texel * ResultStride + 8] + k) * 2;
                return (_candidates[at], _candidates[at + 1]);
            }
            /// <summary>Rays that reached the sky, a back face, an occluder, a receiver without a texel they reach, a texel.</summary>
            public uint Fate(int texel, int fate) => _words[texel * ResultStride + 1 + fate];
            /// <summary>Whether it had more candidates than its table holds: some are missing.</summary>
            public bool Overflowed(int texel) => (_words[texel * ResultStride + 6] & 1u) != 0u;
            /// <summary>Whether it sees sky through more paths than it has slots for: some of it is missing.</summary>
            public bool SkyOverflowed(int texel) => (_words[texel * ResultStride + 6] & 2u) != 0u;
            /// <summary>The rays it traced: its rays, unless the GPU skipped some.</summary>
            public uint Traced(int texel) => _words[texel * ResultStride + 7];
            public uint Visibility(int texel, int word) => _words[texel * ResultStride + ResultHeader + word];
            /// <summary>A sky slot: its path (0xFFFF none, <see cref="NoTriangle"/> unused), its rays, their directions summed in 1 / 65,536.</summary>
            public (uint path, uint count, int x, int y, int z) Sky(int texel, int slot) {
                int at = texel * ResultStride + ResultHeader + ResultVisibility + slot * 5;
                return (_words[at], _words[at + 1], (int)_words[at + 2], (int)_words[at + 3], (int)_words[at + 4]);
            }
        }

        /// <summary>
        /// Work dispatched to the GPU and read back: one slice an Editor update, so that Unity releases its readback memory
        /// between updates. A bake that read every slice back in one call kept each slice's readback memory until the call
        /// ended: half a gigabyte a bake of the Rooms sample, and a run of bakes used up the laptop's GPU memory, which lost
        /// the device.
        /// </summary>
        public sealed class Pending {
            internal uint[] Words;
            internal uint[] Candidates;
            internal int WordCount;
            internal int Count;
            internal bool Read;

            /// <summary>Whether its words have come back.</summary>
            public bool Done => Read;
        }

        /// <summary>Hands the filter its scene; once, before <see cref="DispatchFilter"/>.</summary>
        public void SetScene(FilterScene scene) {
            var info = new Vector4[_order.Length * 2];
            for (int i = 0; i < _order.Length; i++) {
                info[i * 2] = scene.TriangleInfo[_order[i] * 2];
                info[i * 2 + 1] = scene.TriangleInfo[_order[i] * 2 + 1];
            }
            _sceneBuffers.Add(_texelInfoAll = Upload(scene.TexelInfo, 16));
            _sceneBuffers.Add(_samplePositions = Upload(scene.SamplePositions, 16));
            _sceneBuffers.Add(_sampleNormals = Upload(scene.SampleNormals, 16));
            _sceneBuffers.Add(_texelNormals = Upload(scene.TexelNormals, 16));
            _sceneBuffers.Add(_triangleInfo = Upload(info, 16));
            _sceneBuffers.Add(_receivers = Upload(scene.Receivers, 16));
            _sceneBuffers.Add(_pixelTexels = Upload(scene.PixelTexels, 4));
            _sceneBuffers.Add(_texelBlocks = Upload(scene.TexelBlocks, 4));
            _sceneBuffers.Add(_blocks = Upload(scene.Blocks, 16));
            _sceneBuffers.Add(_blockNeighbours = Upload(scene.BlockNeighbours, 4));
            _atlasWidth = scene.AtlasWidth;
        }

        /// <summary>
        /// Starts tracing and filtering the rays of <paramref name="count"/> texels from <paramref name="firstTexel"/> on, a
        /// group of threads each, and returns at once; collect the results with <see cref="CollectFilter"/>. One slice is on
        /// its way at a time. With <paramref name="texels"/>, the texels are those from <paramref name="firstTexel"/> on in that list, each
        /// traced <paramref name="parts"/> times: result t * parts + p is texel t's with part p of its candidates, all else complete.
        /// </summary>
        public Pending DispatchFilter(int firstTexel, int count, int rays, float smoothing, float maxDistance, uint[] texels = null, int parts = 1) {
            if (_pending != null) {
                throw new InvalidOperationException("A slice is already on its way back; collect it first.");
            }
            if (_texelInfoAll == null) {
                throw new InvalidOperationException("Hand the filter its scene first (SetScene).");
            }
            if (texels != null) {
                Grow(ref _texelList, count, 4);
                _texelList.SetData(texels, firstTexel, 0, count);
                count *= parts;
            }
            Grow(ref _texelList, 1, 4);
            int words = count * ResultStride;
            var pending = new Pending { Count = count, WordCount = words };
            _pending = pending;
            if (count == 0) {
                pending.Read = true;
                return pending;
            }
            Grow(ref _results, words, 4);
            int columns = TexelLinkedGiRays.Columns(rays);
            int kernel = _filterKernel;
            Bind(kernel);
            _shader.SetBuffer(kernel, "_TexelInfo", _texelInfoAll);
            _shader.SetBuffer(kernel, "_SamplePositions", _samplePositions);
            _shader.SetBuffer(kernel, "_SampleNormals", _sampleNormals);
            _shader.SetBuffer(kernel, "_TexelNormals", _texelNormals);
            _shader.SetBuffer(kernel, "_TriangleInfo", _triangleInfo);
            _shader.SetBuffer(kernel, "_Receivers", _receivers);
            _shader.SetBuffer(kernel, "_PixelTexels", _pixelTexels);
            _shader.SetBuffer(kernel, "_TexelBlocks", _texelBlocks);
            _shader.SetBuffer(kernel, "_Blocks", _blocks);
            _shader.SetBuffer(kernel, "_BlockNeighbours", _blockNeighbours);
            _shader.SetBuffer(kernel, "_Results", _results);
            Grow(ref _candidates, count * MaxCandidates, 8);
            _candidateCount ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4);
            _candidateCount.SetData(new uint[1]);
            _shader.SetBuffer(kernel, "_Candidates", _candidates);
            _shader.SetBuffer(kernel, "_CandidateCount", _candidateCount);
            _shader.SetInt("_AtlasWidth", _atlasWidth);
            _shader.SetInt("_FirstTexel", firstTexel);
            _shader.SetInt("_Parts", texels != null ? parts : 1);
            _shader.SetBuffer(kernel, "_TexelList", _texelList);
            _shader.SetInt("_Rays", rays);
            _shader.SetInt("_Columns", columns);
            _shader.SetInt("_PatternRows", (rays + columns - 1) / columns);
            _shader.SetInt("_Share", (int)(TexelLinkedGiLinks.One / rays));
            _shader.SetFloat("_Smoothing", smoothing);
            _shader.SetFloat("_MaxDistance", maxDistance);
            _shader.Dispatch(kernel, count, 1, 1);
            Readback(pending, _results);
            var written = new uint[1];
            _candidateCount.GetData(written);
            pending.Candidates = new uint[written[0] * 2];
            if (written[0] > 0) {
                _candidates.GetData(pending.Candidates, 0, 0, pending.Candidates.Length);
            }
            BytesReadBack += 4L + pending.Candidates.Length * 4L;
            return pending;
        }

        /// <summary>The most lights a reference gathers at once (TexelLinkedGiTrace.compute's CSReference).</summary>
        public const int ReferenceLights = 8;

        /// <summary>
        /// Hands the reference its lights, for <see cref="DispatchReference"/>: per light, per texel, the light that texel sends;
        /// <paramref name="lightCount"/> of them, at most <see cref="ReferenceLights"/>.
        /// </summary>
        public void SetReferenceLight(float[] light, int lightCount, int texelCount) {
            _referenceLight?.Dispose();
            _referenceLight = Upload(light, 4);
            _referenceLights = Mathf.Min(lightCount, ReferenceLights);
            _referenceTexels = texelCount;
        }

        /// <summary>
        /// Starts tracing the rays of <paramref name="count"/> texels from <paramref name="firstTexel"/> on and adding up the
        /// light along them, with no links: what each receives, to the rays' noise. Collect with <see cref="CollectReference"/>.
        /// </summary>
        public Pending DispatchReference(int firstTexel, int count, int rays, float maxDistance) {
            if (_pending != null) {
                throw new InvalidOperationException("A slice is already on its way back; collect it first.");
            }
            var pending = new Pending { Count = count, WordCount = count * ReferenceLights };
            _pending = pending;
            if (count == 0) {
                pending.Read = true;
                return pending;
            }
            Grow(ref _results, pending.WordCount, 4);
            int columns = TexelLinkedGiRays.Columns(rays);
            int kernel = _referenceKernel;
            Bind(kernel);
            _shader.SetBuffer(kernel, "_TexelInfo", _texelInfoAll);
            _shader.SetBuffer(kernel, "_SamplePositions", _samplePositions);
            _shader.SetBuffer(kernel, "_SampleNormals", _sampleNormals);
            _shader.SetBuffer(kernel, "_TriangleInfo", _triangleInfo);
            _shader.SetBuffer(kernel, "_Receivers", _receivers);
            _shader.SetBuffer(kernel, "_PixelTexels", _pixelTexels);
            _shader.SetBuffer(kernel, "_TexelLight", _referenceLight);
            _shader.SetBuffer(kernel, "_Results", _results);
            _shader.SetInt("_AtlasWidth", _atlasWidth);
            _shader.SetInt("_FirstTexel", firstTexel);
            _shader.SetInt("_TexelCount", _referenceTexels);
            _shader.SetInt("_LightCount", _referenceLights);
            _shader.SetInt("_Rays", rays);
            _shader.SetInt("_Columns", columns);
            _shader.SetInt("_PatternRows", (rays + columns - 1) / columns);
            _shader.SetFloat("_MaxDistance", maxDistance);
            _shader.Dispatch(kernel, count, 1, 1);
            Readback(pending, _results);
            return pending;
        }

        /// <summary>Contact occlusion's rays per point (TexelLinkedGiTrace.compute's AO_RAYS), a 16 x 16 pattern.</summary>
        public const int OcclusionRays = 256;

        /// <summary>The points <see cref="TraceOcclusion"/> traces from: position (xyz) and 1, or 0 for none (w); normals.</summary>
        public void SetOcclusionPoints(Vector4[] positions, Vector4[] normals) {
            _aoPoints?.Dispose();
            _aoNormals?.Dispose();
            _aoPoints = Upload(positions, 16);
            _aoNormals = Upload(normals, 16);
        }

        /// <summary>
        /// How open each of <paramref name="count"/> points from <paramref name="first"/> on is within <paramref name="radius"/>
        /// (TexelLinkedGiTrace.compute's CSOcclusion): 1 open, 0 shut, -1 buried, -2 no point. Waits for the GPU.
        /// </summary>
        public float[] TraceOcclusion(int first, int count, float radius) {
            var open = new float[count];
            if (count == 0) {
                return open;
            }
            Grow(ref _aoOpen, count, 4);
            int kernel = _occlusionKernel;
            Bind(kernel);
            _shader.SetBuffer(kernel, "_AoPoints", _aoPoints);
            _shader.SetBuffer(kernel, "_AoNormals", _aoNormals);
            _shader.SetBuffer(kernel, "_AoOpen", _aoOpen);
            _shader.SetInt("_AoFirst", first);
            _shader.SetInt("_AoCount", count);
            _shader.SetFloat("_AoRadius", radius);
            _shader.SetInt("_Columns", 16);
            _shader.SetInt("_PatternRows", OcclusionRays / 16);
            _shader.Dispatch(kernel, (count + 63) / 64, 1, 1);
            _aoOpen.GetData(open, 0, 0, count);
            BytesReadBack += count * 4L;
            return open;
        }

        /// <summary>A pending reference slice's light: per texel of the slice, <see cref="ReferenceLights"/> values.</summary>
        public float[] CollectReference(Pending pending) {
            uint[] words = null;
            CopyOut(pending, ref words);
            var light = new float[pending.Count * ReferenceLights];
            Buffer.BlockCopy(words, 0, light, 0, light.Length * 4);
            return light;
        }

        /// <summary>A pending slice's filtered results, waiting for them if they have not come back yet, copied into <paramref name="words"/>.</summary>
        public FilterResults CollectFilter(Pending pending, ref uint[] words) {
            CopyOut(pending, ref words);
            return new FilterResults(words, pending.Candidates ?? Array.Empty<uint>(), pending.Count);
        }

        /// <summary>
        /// Traces every texel's rays and waits for each ray's record: per texel its first sample point, its sample point count
        /// and its pattern (<see cref="TexelLinkedGiRays.Pattern"/>), the sample points' positions and normals, and the rays
        /// per texel. Ray r of a texel leaves from its sample point r modulo their count. Records come back texel by texel, ray
        /// by ray. For tests: the bake filters its rays on the GPU (<see cref="DispatchFilter"/>).
        /// </summary>
        public Records Trace(IReadOnlyList<(int first, int count, uint pattern)> texels, Vector4[] samplePositions, Vector4[] sampleNormals,
            int rays, float maxDistance) {
            var info = new uint[Mathf.Max(1, texels.Count) * 4];
            for (int t = 0; t < texels.Count; t++) {
                info[t * 4] = (uint)texels[t].first;
                info[t * 4 + 1] = (uint)texels[t].count;
                info[t * 4 + 2] = texels[t].pattern;
            }
            Grow(ref _texelInfo, texels.Count, 16);
            Grow(ref _positions, samplePositions.Length, 16);
            Grow(ref _normals, sampleNormals.Length, 16);
            _texelInfo.SetData(info);
            _positions.SetData(samplePositions);
            _normals.SetData(sampleNormals);
            int columns = TexelLinkedGiRays.Columns(rays);
            _shader.SetBuffer(_texelKernel, "_Texels", _texelInfo);
            _shader.SetBuffer(_texelKernel, "_SamplePositions", _positions);
            _shader.SetBuffer(_texelKernel, "_SampleNormals", _normals);
            _shader.SetInt("_TexelCount", texels.Count);
            _shader.SetInt("_Rays", rays);
            _shader.SetInt("_Columns", columns);
            _shader.SetInt("_PatternRows", (rays + columns - 1) / columns);
            _shader.SetFloat("_MaxDistance", maxDistance);
            return TraceRecords(_texelKernel, texels.Count * rays);
        }

        /// <summary>Traces rays given, and waits for their records: per ray its origin and longest distance (w), and its direction.</summary>
        public Records TraceRays(Vector4[] origins, Vector4[] directions) {
            int total = origins.Length;
            Grow(ref _positions, total, 16);
            Grow(ref _normals, total, 16);
            if (total > 0) {
                _positions.SetData(origins);
                _normals.SetData(directions);
            }
            _shader.SetBuffer(_rayKernel, "_RayOrigins", _positions);
            _shader.SetBuffer(_rayKernel, "_RayDirections", _normals);
            _shader.SetInt("_RayCount", total);
            return TraceRecords(_rayKernel, total);
        }

        // Dispatches a ray kernel and waits for its records. One records buffer for every call, grown as needed: every ray
        // writes its own slot, so nothing is read from an earlier call.
        Records TraceRecords(int kernel, int total) {
            var pending = new Pending { Count = total, WordCount = total * WordsPerRecord };
            _pending = pending;
            if (total == 0) {
                pending.Read = true;
            } else {
                Grow(ref _records, total, 16);
                Bind(kernel);
                _shader.SetBuffer(kernel, "_Records", _records);
                // Rows of at most MaxGroups groups: a dispatch has at most that many on an axis.
                int groups = (total + GroupSize - 1) / GroupSize;
                int columns = Mathf.Min(groups, MaxGroups);
                _shader.SetInt("_RowRays", columns * GroupSize);
                _shader.Dispatch(kernel, columns, (groups + columns - 1) / columns, 1);
                Readback(pending, _records);
            }
            CopyOut(pending, ref _words);
            return new Records(_words, total, _order);
        }

        void Bind(int kernel) {
            _shader.SetBuffer(kernel, "_BvhNodes", _nodes);
            _shader.SetBuffer(kernel, "_BvhTriangles", _triangles);
            _shader.SetInt("_BvhNodeCount", _nodeCount);
            _shader.SetBuffer(kernel, "_Openings", _openings);
            _shader.SetInt("_OpeningCount", _openingCount);
        }

        // Reads the results back at once, waiting for the GPU: one slice an Editor update, sized to about 100 ms, so no update
        // waits long, and Unity releases each slice's readback memory between updates. An asynchronous readback never came
        // back while the Editor was unfocused, as it renders no frames then.
        void Readback(Pending pending, GraphicsBuffer source) {
            var words = new uint[pending.WordCount];
            source.GetData(words, 0, 0, words.Length);
            pending.Words = words;
            BytesReadBack += words.Length * 4L;
            pending.Read = true;
        }

        // Hands over a slice's words: the caller's array, if long enough, is filled; else it gets the slice's own.
        void CopyOut(Pending pending, ref uint[] words) {
            if (pending != _pending) {
                throw new InvalidOperationException("Not this tracer's work on its way back.");
            }
            _pending = null;
            if (pending.Words == null) {
                words ??= Array.Empty<uint>();
                return;
            }
            if (words != null && words.Length >= pending.WordCount) {
                Array.Copy(pending.Words, words, pending.WordCount);
            } else {
                words = pending.Words;
            }
        }

        GraphicsBuffer Upload<T>(T[] data, int stride) where T : struct {
            int elementSize = System.Runtime.InteropServices.Marshal.SizeOf<T>();
            int count = data.Length * elementSize / stride;
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, count), stride);
            if (count > 0) {
                buffer.SetData(data);
            }
            return buffer;
        }

        static void Grow(ref GraphicsBuffer buffer, int count, int stride) {
            if (buffer == null || buffer.count < count) {
                buffer?.Dispose();
                buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, count), stride);
            }
        }

        public void Dispose() {
            _pending = null;
            _nodes?.Dispose();
            _triangles?.Dispose();
            _openings?.Dispose();
            _records?.Dispose();
            _texelInfo?.Dispose();
            _positions?.Dispose();
            _normals?.Dispose();
            _results?.Dispose();
            _candidates?.Dispose();
            _texelList?.Dispose();
            _candidateCount?.Dispose();
            _aoPoints?.Dispose();
            _aoNormals?.Dispose();
            _aoOpen?.Dispose();
            _referenceLight?.Dispose();
            foreach (GraphicsBuffer buffer in _sceneBuffers) {
                buffer.Dispose();
            }
            _sceneBuffers.Clear();
        }
    }
}
