using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Acurati.TracedGi {
    /// <summary>
    /// The GPU side of a loaded volume (Docs/traced-surface-gi/design.md, Frame): its data in buffers, the light texture, and each frame's
    /// dispatches in TracedGiUpdate.compute. Layer 0 is emission, layers 1 .. 8 a light each, at unit strength, and
    /// layers 9 .. 12 the sky under its four patterns (SkyMultipliers); their incoming light, times each layer's
    /// multiplier, is the light texture. A layer whose light moves is
    /// cleared and traced again until its records have <see cref="RaysToConverge"/> rays each; then it stops tracing,
    /// and switching, dimming or recolouring its light only composes again.
    /// </summary>
    sealed class TracedGiRuntime : IDisposable {
        /// <summary>The most storage buffers one of the compute passes uses (the trace). WebGPU guarantees only 8.</summary>
        public const int StorageBuffers = 20;

        public const string ComputeResourcePath = "TracedGi/TracedGiUpdate";
        /// <summary>The most rays of a record's bounce phase (<see cref="BounceRays"/>).</summary>
        public const int MaxBounceRays = 2048;
        /// <summary>Rays per record at runtime unless set otherwise; a bake takes more (TracedGiVolume).</summary>
        public const int DefaultRaysPerTexel = 4096;
        /// <summary>The highest <see cref="RaysPerTexel"/> (TracedGiUpdate.compute, MAX_HISTORY).</summary>
        public const int MaxRaysPerTexel = 65536;
        /// <summary>
        /// The most rays a record or a probe takes of a light before it stops tracing, its bounce phase's included. More rays,
        /// less noise, and longer to converge: a bake takes more than runtime does.
        /// </summary>
        public int RaysPerTexel {
            get => _raysPerTexel;
            set => _raysPerTexel = Mathf.Clamp(value, GroupSize, MaxRaysPerTexel);
        }
        int _raysPerTexel = DefaultRaysPerTexel;
        /// <summary><see cref="RaysPerTexel"/> in whole groups of rays: where a record stops.</summary>
        public int RaysToConverge => _raysPerTexel / GroupSize * GroupSize;
        /// <summary>The first rays of a record, in which each frame replaces the estimate, so the bounces settle: half of
        /// <see cref="RaysToConverge"/>, at most <see cref="MaxBounceRays"/>. The rest are averaged.</summary>
        public int BounceRays => Mathf.Min(MaxBounceRays, RaysToConverge / 2 / GroupSize * GroupSize);
        // The rays a record counts after its light moved: its bounce phase's and a little history, which the new rays outweigh.
        internal int CutRays => BounceRays + Mathf.Min(256, (RaysToConverge - BounceRays) / 16 / GroupSize * GroupSize);
        /// <summary>Rays a record traces at a time: a thread group's (TracedGiUpdate.compute, GROUP_SIZE).</summary>
        public const int GroupSize = 64;
        /// <summary>Hits kept per record for the re-gather (TracedGiUpdate.compute, HIT_CACHE).</summary>
        const int HitCache = 16;
        /// <summary>Frames after a light moves during which its layer is re-gathered.</summary>
        const uint RegatherFrames = 30;
        const int Layers = TracedGiLights.Layers;

        readonly ComputeShader _compute;
        readonly int _directKernel;
        readonly int _traceKernel;
        readonly int _scheduleKernel;
        readonly int _argsKernel;
        readonly int _composeKernel;
        readonly int _padKernel;
        readonly int _refineKernel;
        readonly int _clearKernel;
        readonly int _cutKernel;
        readonly int _regatherKernel;
        readonly int _fadeKernel;
        readonly GraphicsBuffer _fade;
        // Frames a level takes to fade in all the way (TracedGiUpdate.compute, FADE_STEP), and how many compose still has.
        const int FadeFrames = 17;
        int _fadeFramesLeft;
        readonly int _probeTraceKernel;
        readonly int _readersKernel;
        /// <summary>The most probe readers a volume serves.</summary>
        public const int MaxReaders = 256;
        readonly GraphicsBuffer _probePositions, _probeGrid, _probeSH, _probeSamples, _readerCentres;
        readonly Vector4 _probeOrigin;
        readonly int[] _probeDims;
        readonly Vector4[] _readerCentreData = new Vector4[MaxReaders];
        int _readerCount;
        bool _readersMoved;
        readonly List<GraphicsBuffer> _buffers = new List<GraphicsBuffer>();
        readonly GraphicsBuffer _recordPlace, _recordAlbedo, _recordEmission, _recordParent;
        readonly GraphicsBuffer _texelPixels, _texelSampleCount, _samplePositions, _sampleNormals;
        readonly GraphicsBuffer _recordRanges, _recordMembers, _lists, _listCounts, _arguments, _texelCells, _recordNeighbours;
        readonly GraphicsBuffer _triangleChart, _triangleGrid, _charts, _blocks, _tileTexels;
        readonly GraphicsBuffer _bvhNodes, _bvhTriangles;
        // Cells (Docs/traced-surface-gi/design.md, Cells): per cell its hierarchy's node range, per texel its cell; a single dummy each without.
        readonly GraphicsBuffer _cellNodes, _texelCell;
        // The data whose coarse grid gives a light's cell, and the lights as uploaded, each with its cell.
        readonly TracedGiData _cellData;
        Vector4[] _lightsWithCells = Array.Empty<Vector4>();

        // The lights' data with each point or spot light's cell in its fourth vector's y (Docs/traced-surface-gi/design.md, Cells): a shadow
        // ray from that cell traces only it. -1 for a directional light, or one in no certain cell.
        Vector4[] WithCells(Vector4[] lights) {
            if (CellCount == 0) {
                return lights;
            }
            if (_lightsWithCells.Length != lights.Length) {
                _lightsWithCells = new Vector4[lights.Length];
            }
            Array.Copy(lights, _lightsWithCells, lights.Length);
            for (int i = 0; i + 3 < lights.Length; i += 4) {
                Vector4 a = lights[i];
                _lightsWithCells[i + 3].y = a.w == 0f ? -1f : _cellData.CellAt(new Vector3(a.x, a.y, a.z));
            }
            return _lightsWithCells;
        }
        /// <summary>The volume's cells, a room each, or 0 when it is not split into rooms.</summary>
        public int CellCount { get; }
        readonly GraphicsBuffer _direct, _incoming, _samples, _padding, _hitCache;
        // Which texel a ray that hits a refined chart reads (TracedGiData.HitTexels).
        readonly GraphicsBuffer _chartHits, _hitTexels;
        // The pixels of refined charts and their texels (TracedGiData.Refined), and per texel the value compose made, which
        // the refine pass blends into them (Docs/traced-surface-gi/design.md, Charts that run under a wall).
        readonly GraphicsBuffer _refined, _shown;
        // The light the texels send out, in two buffers used in turn: compose writes one while the rays read the other,
        // and the re-gather compares them (Docs/traced-surface-gi/design.md, Data, Composed outgoing light).
        readonly GraphicsBuffer[] _outgoingBuffers = new GraphicsBuffer[2];
        int _outgoingNewest;
        readonly uint[] _lastMove = new uint[Layers];
        static readonly uint[] s_zeros = new uint[TracedGiData.Levels + 2];
        // Levels are scheduled coarsest first, a level's cells nearest the camera first, and a level of a layer is shown per cell once it can be
        // (TracedGiUpdate.compute, CELL_SLOTS). Cell slot 32 holds the records in no cell, and cells past 31 share slot 31.
        const int CellSlots = 33;
        const int NoCellSlot = CellSlots - 1;
        static readonly uint[] s_zeroLayers = new uint[2 * TracedGiLights.Layers];
        static readonly uint[] s_zeroNeeded = new uint[TracedGiData.Levels * CellSlots];
        readonly GraphicsBuffer _layerWanting;
        readonly uint[] _zeroPending = new uint[Layers * TracedGiData.Levels * CellSlots];
        readonly uint[] _cellRanks = new uint[CellSlots];
        readonly float[] _cellDistances = new float[CellSlots];
        // Per record its cell slot, per cell slot its rank by distance from the camera (0 nearest), the records each cell
        // needed (written by this frame's schedule, read by the next one's, in turn), and per layer, level and cell slot the
        // records still without their rays.
        readonly GraphicsBuffer _recordCell, _cellRank, _levelPending, _levelPublished;
        readonly int _publishKernel;
        readonly GraphicsBuffer[] _cellNeeded = new GraphicsBuffer[2];
        int _cellNeededWrite;
        /// <summary>The camera's position, to solve the cells nearest it first; null when there is none, and the cells take
        /// the budget alike.</summary>
        public Vector3? CameraPosition { get; set; }

        // Each cell's rank: how many cells are nearer the camera than it (a camera inside a cell's box is at distance 0).
        void RankCells() {
            Array.Clear(_cellRanks, 0, CellSlots);
            if (CameraPosition is Vector3 camera && CellCount > 1) {
                int cameraCell = _cellData.CellAt(camera);
                int slots = Mathf.Min(CellCount, NoCellSlot);
                for (int c = 0; c < slots; c++) {
                    Vector3 min = _cellData.CellBoxes[c * 2], max = _cellData.CellBoxes[c * 2 + 1];
                    Vector3 outside = Vector3.Max(Vector3.Max(min - camera, camera - max), Vector3.zero);
                    _cellDistances[c] = c == cameraCell ? -1f : outside.sqrMagnitude;
                }
                for (int c = 0; c < slots; c++) {
                    for (int other = 0; other < slots; other++) {
                        if (_cellDistances[other] < _cellDistances[c]) {
                            _cellRanks[c]++;
                        }
                    }
                }
            }
            _cellRank.SetData(_cellRanks);
        }
        uint _lastChange;
        uint _occupied;
        // The baked layers, loaded and not moved since (see Record).
        uint _frozen;
        readonly uint[] _publishedOnes = Enumerable.Repeat(1u, TracedGiData.Levels * CellSlots).ToArray();
        bool _settled;
        // The probes: a layer's run starts once its records have settled (ProbeReady), and goes on in ProbeBudget probes a frame
        // until every probe has had the visits the records had. _probeWork counts the frames a layer's run has left; _probeFirst is
        // the round robin: where the next frame's probes start.
        int _probeFirst;
        readonly int[] _probeWork = new int[Layers];
        // Every layer's multiplier this frame: the lights' as given, the sky's from its SH (SkyMultipliers).
        readonly Vector4[] _multipliers = new Vector4[Layers];
        bool _cleared;

        /// <summary>
        /// The sky's layers' multipliers for an ambient probe (Docs/traced-surface-gi/design.md, Layers). URP's probe is stored convolved for
        /// diffuse light, so the sky's radiance in a direction d is, per colour, L0 + 1.5 L1 . d (a cosine-weighted average
        /// gives back L0 + L1 . n). Its layers hold the light under the patterns 1, 1 + x, 1 + y and 1 + z, all
        /// non-negative so that their light is too, as the noise estimates need; any such radiance is a sum of them:
        /// a0 + ax (1 + x) + ay (1 + y) + az (1 + z), with ax = 1.5 L1x and so on, and a0 = L0 - ax - ay - az. The
        /// multipliers may be negative; what they compose is the sky's light. Returns whether they changed.
        /// </summary>
        static bool SkyMultipliers(SHCoefficients sky, Vector4[] multipliers) {
            Vector4 r = sky.SHAr, g = sky.SHAg, b = sky.SHAb;
            Vector3 L0 = new Vector3(r.w, g.w, b.w);
            Vector3 ax = 1.5f * new Vector3(r.x, g.x, b.x), ay = 1.5f * new Vector3(r.y, g.y, b.y), az = 1.5f * new Vector3(r.z, g.z, b.z);
            Vector3 a0 = L0 - ax - ay - az;
            int k = TracedGiLights.SkyFirst;
            bool changed = false;
            foreach (Vector3 m in new[] { a0, ax, ay, az }) {
                var v = new Vector4(m.x, m.y, m.z, 0f);
                if (multipliers[k] != v) {
                    multipliers[k] = v;
                    changed = true;
                }
                k++;
            }
            return changed;
        }
        uint _frame;

        public RenderTexture LightTexture { get; }
        /// <summary>
        /// Per flicker slot, its light's layer at unit strength, laid out as <see cref="LightTexture"/>, which leaves it out
        /// (Docs/traced-surface-gi/design.md, Flickering lights). Black for a slot with no light.
        /// </summary>
        public RenderTexture[] FlickerTextures { get; }
        /// <summary>
        /// The flickering light layers to compose apart, one per slot (0 for none), as TracedGiLights.Flickering gives them.
        /// A change composes everything again on the next <see cref="Record"/>.
        /// </summary>
        public int[] FlickerLayers { get; } = new int[TracedGiLights.FlickerSlots];
        /// <summary>The flicker layers the light textures hold now: those of the last compose.</summary>
        public int[] ComposedFlickerLayers { get; } = new int[TracedGiLights.FlickerSlots];
        /// <summary>Contact occlusion: R8, AoSide texels to a light texture pixel per axis, filtered (<see cref="ContactOcclusion"/>).</summary>
        public Texture2D AoTexture { get; private set; }
        public int TexelCount { get; }
        public int RecordCount { get; }
        public int TileCount { get; }
        public int PaddingCount { get; }
        /// <summary>Pixels of the charts that run under a wall, filled by the refine pass.</summary>
        public int RefinedCount { get; }
        /// <summary>Top records: a chart's coarsest, one per island.</summary>
        public int TopCount { get; }
        /// <summary>Records traced at most per frame, 64 rays each: the frame's ray budget (Docs/traced-surface-gi/design.md, Frame step 4).</summary>
        public int Budget { get; set; } = 4096;
        /// <summary>
        /// Probes traced at most per frame, 64 rays each, in turn: a volume with more probes visits each less often, and
        /// solves them more slowly. Records have <see cref="Budget"/>; probes had none, and in a large open volume (6,096 of them
        /// in the demo's Playground, 5.5 ms of a Quest 3's GPU) they were the largest stage.
        /// </summary>
        public int ProbeBudget { get; set; } = DefaultProbeBudget;
        public const int DefaultProbeBudget = 1024;
        /// <summary>A record is shown once it has this share of <see cref="RaysPerTexel"/>, or sooner once its noise is at most
        /// <see cref="FadeInNoise"/>. A sun that moved is shown only once every record has this share of the rays it traces after
        /// a move (<see cref="HeldReadyRays"/>), whatever its noise.</summary>
        public float FadeInRays { get; set; } = DefaultFadeInRays;
        public const float DefaultFadeInRays = 0.5f;
        /// <summary>The noise, the standard
        /// error of a record's light against the light, at which it is shown before it has <see cref="FadeInRays"/>.</summary>
        public float FadeInNoise { get; set; } = DefaultFadeInNoise;
        public const float DefaultFadeInNoise = 0.1f;
        /// <summary>
        /// How far a record that is still noisy is pulled toward the record above it in its chain, which averages the rays of the
        /// records beside it: 0 off, 1 fully by the inverse variance. A record whose light differs from its parent's by more than
        /// their noise explains (a shadow's edge) keeps its own. Shown light only: the rays and the baked data are unchanged.
        /// </summary>
        public float Denoise { get; set; }
        /// <summary>
        /// When true, a record starts tracing only once its parent has all its <see cref="RaysToConverge"/> rays, so each
        /// level starts from a converged coarser one; when false, once its parent's bounces have settled, so levels overlap.
        /// </summary>
        public bool WaitForParents { get; set; }
        /// <summary>Nodes of the hierarchy rays are traced against (Docs/traced-surface-gi/design.md, Data).</summary>
        public int BvhNodeCount { get; }
        public int TriangleCount { get; }
        /// <summary>Probes, for renderers that read light from them (Docs/traced-surface-gi/design.md, Frame step 8).</summary>
        public int ProbeCount { get; }
        /// <summary>Per probe reader, three float4: its light as SH L1 (xyz) and L0 (w) per colour, convolved; read by Traced Surface GI/Lit.</summary>
        public GraphicsBuffer ReaderSH { get; }

        /// <summary>Per layer and texel, direct light at unit strength (layer * TexelCount + texel); for tests.</summary>
        internal GraphicsBuffer DirectBuffer => _direct;
        /// <summary>Per layer and record, incoming light (rgb) and second moment (w); for tests.</summary>
        internal GraphicsBuffer IncomingBuffer => _incoming;
        /// <summary>Per layer and texel, the light it sends out; for tests.</summary>
        internal GraphicsBuffer OutgoingBuffer => _outgoingBuffers[_outgoingNewest];
        /// <summary>Per layer and record, rays accumulated; for tests.</summary>
        internal GraphicsBuffer SamplesBuffer => _samples;
        /// <summary>Per layer and record, how much of its own estimate is shown over its parent's; for tests.</summary>
        internal GraphicsBuffer FadeBuffer => _fade;
        internal GraphicsBuffer LevelPendingBuffer => _levelPending;
        internal GraphicsBuffer LevelPublishedBuffer => _levelPublished;
        /// <summary>Per layer and probe, three float4 of SH; for tests.</summary>
        internal GraphicsBuffer ProbeSHBuffer => _probeSH;

        // Baked layers to load after their layer is cleared (Docs/traced-surface-gi/design.md, Baked lights).
        readonly Dictionary<int, TracedGiBake.Layer> _bakedPending = new Dictionary<int, TracedGiBake.Layer>();

        /// <summary>
        /// Loads a baked layer into a layer that starts empty in the next <see cref="Record"/> (one of its fresh layers, or
        /// any on the runtime's first): its records' light as converged, with all their rays and shown fully, its direct
        /// light and its probes'. Nothing traces it unless its light moves, which then goes on from it as from any light.
        /// </summary>
        public void LoadBaked(int layer, TracedGiBake.Layer baked) {
            if (baked.Incoming.Length != RecordCount || baked.Direct.Length != TexelCount || (ProbeCount > 0 && baked.ProbeSH.Length != ProbeCount * 3)) {
                throw new ArgumentException("The baked layer was baked on other built data.", nameof(baked));
            }
            _bakedPending[layer] = baked;
        }

        // Uploads the pending baked layers that this frame clears, after the clear; returns them.
        uint UploadBaked(CommandBuffer commands, uint fresh) {
            uint loaded = 0u;
            foreach (KeyValuePair<int, TracedGiBake.Layer> entry in _bakedPending) {
                int layer = entry.Key;
                if ((fresh & (1u << layer)) == 0u) {
                    continue;
                }
                TracedGiBake.Layer baked = entry.Value;
                var incoming = new Vector4[RecordCount];
                for (int r = 0; r < RecordCount; r++) {
                    Vector3 c = baked.Incoming[r];
                    float l = 0.2126f * c.x + 0.7152f * c.y + 0.0722f * c.z;
                    incoming[r] = new Vector4(c.x, c.y, c.z, l * l); // no spread: as converged as can be
                }
                var samples = new uint[Mathf.Max(RecordCount, ProbeCount)];
                Array.Fill(samples, (uint)RaysToConverge);
                var shown = new float[RecordCount];
                // Not yet set (-1): the first Fade takes the weight a record should have at once, so a baked layer does not show every
                // record in full and then ease the hidden ones out over FadeFrames, as patches.
                Array.Fill(shown, -1f);
                commands.SetBufferData(_incoming, incoming, 0, layer * RecordCount, RecordCount);
                commands.SetBufferData(_samples, samples, 0, layer * RecordCount, RecordCount);
                commands.SetBufferData(_fade, shown, 0, layer * RecordCount, RecordCount);
                // Every level of a baked layer is solved: published, with no schedule to say so (a frozen layer is not scheduled).
                commands.SetBufferData(_levelPublished, _publishedOnes, 0, layer * TracedGiData.Levels * CellSlots, TracedGiData.Levels * CellSlots);
                commands.SetBufferData(_direct, baked.Direct, 0, layer * TexelCount, TexelCount);
                if (ProbeCount > 0) {
                    commands.SetBufferData(_probeSH, baked.ProbeSH, 0, layer * ProbeCount * 3, ProbeCount * 3);
                    commands.SetBufferData(_probeSamples, samples, 0, layer * ProbeCount, ProbeCount);
                }
                loaded |= 1u << layer;
            }
            _bakedPending.Clear();
            return loaded;
        }
        /// <summary>Per texel, the light-texture value compose made (rgb), whatever pixels show it; for tests.</summary>
        internal GraphicsBuffer ShownBuffer => _shown;

        /// <summary>GPU memory held: every buffer (the contact occlusion's too) and the light texture, in bytes.</summary>
        public long GpuBytes {
            get {
                long bytes = 0;
                foreach (GraphicsBuffer buffer in _buffers) {
                    bytes += (long)buffer.count * buffer.stride;
                }
                // The light texture and the flicker slots' textures, alike.
                return bytes + (1L + FlickerTextures.Length) * LightTexture.width * LightTexture.height
                    * (LightTexture.graphicsFormat == GraphicsFormat.B10G11R11_UFloatPack32 ? 4 : 8)
                    + (AoTexture != null ? (long)AoTexture.width * AoTexture.height : 0);
            }
        }

        /// <summary>Frames recorded since the runtime was made: one per update while anything is left to do.</summary>
        public uint Frame { get; private set; }
        /// <summary>Records each level's list held in the last frame read back (a few frames late), 25 cm first.</summary>
        public int[] LastListCounts { get; } = new int[TracedGiData.Levels];
        /// <summary>True once a frame after the last change scheduled nothing: the light no longer changes.</summary>
        public bool Settled => _settled;

        /// <summary>The layers still tracing: a bit per layer.</summary>
        public uint Converging { get; private set; }

        /// <summary>
        /// True when the last update had no light to solve and no fade left to compose: the light texture shows the
        /// solved light. A change of multipliers only (a light dimmed) is composed at once and leaves it true.
        /// </summary>
        public bool Quiet { get; private set; }

        /// <summary>
        /// Whether the light of the last change is shown at its coarsest level at least: the 2 m records have their rays
        /// and have faded in, or the runtime is <see cref="Quiet"/>. The finer levels may still be solving.
        /// </summary>
        public bool CoarseShown => Quiet || (_coarseSolved != NotSolved && Frame >= _coarseSolved + FadeFrames);
        const int RoomCapacity = CellSlots;
        const int RoomSites = 8;
        Vector4[] _roomOrigins;
#if UNITY_EDITOR
        GraphicsBuffer _roomDisplayLevelBits;
        bool _roomDisplayReadPending;
        double _roomDisplayReadAfter;
        readonly uint[] _displayedRoomLevels = new uint[CellSlots * (1 + TracedGiData.Levels)];
        readonly int[] _diagnosticRoomRecords = new int[CellSlots];
        internal int DiagnosticRoomRecordCount(int slot) => _diagnosticRoomRecords[slot];
        internal bool HasRoomDisplayLevels { get; private set; }
        internal int DiagnosticRoomCount => Mathf.Min(CellCount, NoCellSlot) + 1;
        internal int DiagnosticRoomSlot(int row) => row == DiagnosticRoomCount - 1 ? NoCellSlot : row;
        internal string DiagnosticRoomName(int slot) => slot == NoCellSlot ? "Exterior / unassigned" : _cellData.CellNames[slot];
        internal float DiagnosticTexelSize => _cellData.TexelSize;
        internal bool IsDoorwayRoom(int slot) => slot < 32 && (CellMask(uint.MaxValue) & (1u << slot)) != 0u;
        internal int RoomSolvePriority(int slot) => (int)_cellRanks[slot] + 1;
        internal uint RoomDisplayLevelBits(int slot) => _displayedRoomLevels[slot];
        /// <summary>The fewest rays a record of the level in the room has, in any lit layer; -1 with no record there.</summary>
        internal long RoomLevelRays(int slot, int level) {
            uint rays = _displayedRoomLevels[CellSlots + slot * TracedGiData.Levels + level];
            return rays == uint.MaxValue ? -1L : rays;
        }

        internal void RefreshRoomDisplayLevels(double now) {
            if (_roomDisplayReadPending || now < _roomDisplayReadAfter || !_cleared || !SystemInfo.supportsAsyncGPUReadback) return;
            _roomDisplayReadAfter = now + 0.5;
            _roomDisplayReadPending = true;
            _roomDisplayLevelBits ??= Empty(_displayedRoomLevels.Length, 4);
            uint visibleLayers = 0u;
            for (int layer = 0; layer < Layers; layer++) {
                Vector4 light = _multipliers[layer];
                if ((_occupied & (1u << layer)) != 0u && (light.x != 0f || light.y != 0f || light.z != 0f)) {
                    visibleLayers |= 1u << layer;
                }
            }

            var commands = CommandBufferPool.Get("Traced GI room display diagnostics");
            int kernel = _compute.FindKernel("RoomDisplayLevels");
            var cleared = new uint[_displayedRoomLevels.Length];
            Array.Fill(cleared, uint.MaxValue, CellSlots, cleared.Length - CellSlots);
            commands.SetBufferData(_roomDisplayLevelBits, cleared);
            commands.SetComputeIntParam(_compute, Ids.RecordCount, RecordCount);
            commands.SetComputeIntParam(_compute, Ids.RoomDisplayLayers, (int)visibleLayers);
            commands.SetComputeBufferParam(_compute, kernel, Ids.RecordPlace, _recordPlace);
            commands.SetComputeBufferParam(_compute, kernel, Ids.RecordCell, _recordCell);
            commands.SetComputeBufferParam(_compute, kernel, Ids.FadeRead, _fade);
            commands.SetComputeBufferParam(_compute, kernel, Ids.SamplesRead, _samples);
            commands.SetComputeBufferParam(_compute, kernel, Ids.RoomDisplayLevelBits, _roomDisplayLevelBits);
            if (RecordCount > 0) commands.DispatchCompute(_compute, kernel, CeilDiv(RecordCount, GroupSize), 1, 1);
            commands.RequestAsyncReadback(_roomDisplayLevelBits, request => {
                _roomDisplayReadPending = false;
                if (request.hasError) return;
                request.GetData<uint>().CopyTo(_displayedRoomLevels);
                HasRoomDisplayLevels = true;
            });
            Graphics.ExecuteCommandBuffer(commands);
            CommandBufferPool.Release(commands);
        }
#endif

        internal RenderTexture DebugTexture { get; private set; }
        public int RoomProbeCount { get; private set; }
        internal bool UseRoomTapFilter => RoomProbeCount > 0 && !_cellData.PaddedRoomSeams;
        /// <summary>
        /// A doorway's room probes, behind its plane and beyond it (the exterior's, the last one, when it leads outside).
        /// </summary>
        internal struct Doorway {
            public int Room, Other;
            public Vector4 Plane;
        }

        internal Doorway[] Doorways { get; private set; } = Array.Empty<Doorway>();
        public int DoorwayCount => Doorways.Length;
        // The doorways changed since the last picture was released, a bit each.
        uint _heldDoorways;
        // Per cell slot, the sample points of its texels, to count a door change's shadow rays.
        readonly long[] _cellSamplePoints = new long[CellSlots];

        // The cells on both sides of these doorways, a bit each.
        uint CellMask(uint doorways) {
            uint mask = 0u;
            for (int i = 0; i < DoorwayCount; i++) {
                if ((doorways & (1u << i)) == 0u) continue;
                mask |= 1u << _cellData.Doorways[i].Cell;
                if (_cellData.Doorways[i].OtherCell >= 0) mask |= 1u << _cellData.Doorways[i].OtherCell;
            }
            return mask;
        }

        /// <summary>The rooms on both sides of the doorways held through a change, a bit per room probe.</summary>
        internal uint HeldRoomMask {
            get {
                uint mask = 0u;
                for (int i = 0; i < DoorwayCount; i++) {
                    if ((_heldDoorways & (1u << i)) == 0u) continue;
                    if (Doorways[i].Room < 32) mask |= 1u << Doorways[i].Room;
                    if (Doorways[i].Other < 32) mask |= 1u << Doorways[i].Other;
                }
                return mask;
            }
        }
        int[] _roomByCell;
        public RenderTexture RoomLighting { get; private set; }
        public Texture2D RoomAtlas { get; private set; }
        public RenderTexture PreviousRoomLighting { get; private set; }
        public RenderTexture[] PreviousAtlas { get; private set; }
        public bool RoomLightingReady { get; private set; }
        public bool RoomAtlasHeld { get; private set; }
        internal bool CanHoldSunLighting { get; set; }
        internal bool SunAtlasHeld => _sunDisplayLayers != 0u;
        uint _sunDisplayLayers;
        uint _sunDisplayFrame;
        uint _doorRefreshFrame;
        uint _doorCoarseSolved = NotSolved;
        internal bool DoorAtlasHeld => RoomAtlasHeld && !SunAtlasHeld;
        internal bool IsDoorRefreshCell(int slot) =>
            slot == NoCellSlot || (slot < 32 && (CellMask(_heldDoorways) & (1u << slot)) != 0u);
        internal bool DoorDisplayReady => _doorCoarseSolved != NotSolved && Frame >= _doorCoarseSolved + FadeFrames;
        readonly uint[] _unshownAt = new uint[Layers];


        /// <summary>The rays every record of a moved sun is to have before its new light replaces the old picture: those the
        /// move leaves it, and the <see cref="FadeInRays"/> share of those it still has to trace.</summary>
        internal int HeldReadyRays => CutRays + Mathf.RoundToInt(FadeInRays * (RaysToConverge - CutRays));

        internal bool SunDisplayReady {
            get {
                if (!SunAtlasHeld || _answeredFrame <= _sunDisplayFrame) return false;
                for (int layer = 0; layer < Layers; layer++) {
                    if ((_sunDisplayLayers & (1u << layer)) == 0u) continue;
                    // Readback can stop at the first idle frame; the fade still advances on later frames.
                    if (_answeredFrame <= _unshownAt[layer] || Frame < _unshownAt[layer] + FadeFrames) return false;
                }
                return true;
            }
        }
        bool _roomProbeDirty;

        internal static bool SupportsRoomProbes(TracedGiData data) =>
            data.RoomSurfaceIds.Length > 0 && data.RoomSurfaceIds.Length == data.TexelCount
            && data.CellBoxes.Length >= 2 && data.ProbePositions.Length > 0
            && data.ProbeCell.Length == data.ProbePositions.Length
            && SystemInfo.IsFormatSupported(GraphicsFormat.R32G32B32A32_SFloat, GraphicsFormatUsage.LoadStore)
            && (SystemInfo.copyTextureSupport & UnityEngine.Rendering.CopyTextureSupport.Basic) != 0;

        void CreateRoomProbes(TracedGiData data) {
            _roomOrigins = new Vector4[RoomCapacity * RoomSites];
            var roomByCell = Enumerable.Repeat(-1, CellCount).ToArray();
            for (int cell = 0; cell < Mathf.Min(CellCount, RoomCapacity - 1); cell++) {
                AddRoom(cell);
            }
            AddRoom(-1); // Exterior is the last result and the fallback.
            if (RoomProbeCount == 0) return;
            // All or none: a doorway's index is the volume's.
            if (data.Doorways.All(d => d.Cell >= 0 && d.Cell < roomByCell.Length && roomByCell[d.Cell] >= 0
                && d.OtherCell < roomByCell.Length)) {
                Doorways = data.Doorways.Select(d => new Doorway {
                    Room = roomByCell[d.Cell],
                    Other = d.OtherCell >= 0 && roomByCell[d.OtherCell] >= 0 ? roomByCell[d.OtherCell] : RoomProbeCount - 1,
                    Plane = d.Plane,
                }).ToArray();
            }
            _roomByCell = roomByCell;
            RoomAtlas = CreateRoomAtlas(data, roomByCell);
            RoomLighting = MakeRoomTexture("Traced GI room probes");
            PreviousRoomLighting = MakeRoomTexture("Traced GI previous room probes");
            PreviousAtlas = new RenderTexture[3];
            PreviousAtlas[0] = Snapshot(LightTexture);
            PreviousAtlas[1] = Snapshot(FlickerTextures[0]);
            PreviousAtlas[2] = Snapshot(FlickerTextures[1]);
            _roomProbeDirty = true;

            void AddRoom(int cell) {
                int[] sites = Enumerable.Range(0, data.ProbePositions.Length)
                    .Where(p => data.ProbeCell[p] == cell).ToArray();
                if (sites.Length == 0 && cell < 0) {
                    sites = Enumerable.Range(0, data.ProbePositions.Length).ToArray();
                }
                if (sites.Length == 0) return;
                int index = RoomProbeCount++;
                if (cell >= 0) roomByCell[cell] = index;
                for (int i = 0; i < RoomSites; i++) {
                    Vector3 p = data.ProbePositions[sites[(2 * i + 1) * sites.Length / (2 * RoomSites)]];
                    _roomOrigins[index * RoomSites + i] = new Vector4(p.x, p.y, p.z, cell);
                }
            }

            RenderTexture MakeRoomTexture(string name) {
                var texture = new RenderTexture(new RenderTextureDescriptor(3, RoomProbeCount,
                    GraphicsFormat.R32G32B32A32_SFloat, GraphicsFormat.None) { enableRandomWrite = true }) { name = name };
                texture.Create();
                return texture;
            }

            static RenderTexture Snapshot(RenderTexture source) {
                var texture = new RenderTexture(source.descriptor) { name = source.name + " before door change" };
                texture.Create();
                return texture;
            }
        }

        internal int CoarseRoomAt(Vector3 position) {
            int cell = _cellData.CellAt(position);
            if (cell < 0) cell = _cellData.CellAt(position + Vector3.up * 0.25f);
            return cell >= 0 && cell < _roomByCell.Length ? _roomByCell[cell] : -1;
        }

        internal bool NearRoom(int room, Vector3 position) {
            for (int cell = 0; cell < _roomByCell.Length; cell++) {
                if (_roomByCell[cell] != room) continue;
                Vector3 min = _cellData.CellBoxes[cell * 2], max = _cellData.CellBoxes[cell * 2 + 1];
                var bounds = new Bounds((min + max) * 0.5f, max - min);
                bounds.Expand(_cellData.CellGridSpacing);
                return bounds.Contains(position);
            }
            return false;
        }

        // Older builds can contain fine labels. Use them only when constructing the static atlas.
        // New builds assign boundary samples before serializing the texels.
        int StaticRoomId(TracedGiData data, int texel, int[] roomByCell) {
            if (data.RoomSurfaceIds.Length != 0) {
                int id = data.RoomSurfaceIds[texel];
                if (id == TracedGiData.RoomExterior) return RoomProbeCount;
                return id > 0 && id <= roomByCell.Length && roomByCell[id - 1] >= 0 ? roomByCell[id - 1] + 1 : 0;
            }
            if (data.RoomGrid.Length == 0) return 0;
            Vector3Int dims = data.RoomGridDims;
            for (int sample = 0; sample < data.TexelSampleCount[texel]; sample++) {
                int at = texel * TracedGiData.MaxSamplePoints + sample;
                for (int step = 1; step <= 4; step++) {
                    Vector3 p = (data.SamplePositions[at] + data.SampleNormals[at] * (data.TexelSize * 0.5f * step)
                        - data.RoomGridOrigin) / data.RoomGridSpacing;
                    int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y), z = Mathf.FloorToInt(p.z);
                    if (x < 0 || y < 0 || z < 0 || x >= dims.x || y >= dims.y || z >= dims.z) continue;
                    int cell = data.RoomGrid[x + dims.x * (y + dims.y * z)];
                    if (cell == TracedGiData.RoomExterior) return RoomProbeCount;
                    if (cell < roomByCell.Length && roomByCell[cell] >= 0) return roomByCell[cell] + 1;
                }
            }
            return 0;
        }

        Texture2D CreateRoomAtlas(TracedGiData data, int[] roomByCell) {
            int width = LightTexture.width, height = LightTexture.height;
            var pixels = new byte[width * height];
            var texelRooms = new byte[data.TexelCount];
            for (int texel = 0; texel < texelRooms.Length; texel++) {
                int cell = data.TexelCell.Length > texel ? data.TexelCell[texel] : -1;
                int room = cell >= 0 && cell < roomByCell.Length ? roomByCell[cell] : -1;
                texelRooms[texel] = (byte)(room >= 0 ? room + 1 : StaticRoomId(data, texel, roomByCell));
            }
            for (int texel = 0; texel < data.TexelCount; texel++) {
                uint pixel = data.TexelPixels[texel];
                if ((pixel & TracedGiData.RefinedTexel) == 0) Write(pixel, texel);
            }
            for (int i = 0; i < data.Padding.Length; i += 2) {
                Write(data.Padding[i], (int)data.Padding[i + 1]);
            }
            for (int i = 0; i < data.Refined.Length; i += TracedGiData.RefinedStride) {
                uint weights = data.Refined[i + 5];
                int best = -1;
                uint bestWeight = 0;
                for (int k = 0; k < 4; k++) {
                    int texel = (int)data.Refined[i + 1 + k];
                    uint weight = (weights >> (k * 8)) & 255u;
                    if (texel >= 0 && weight > bestWeight) {
                        bestWeight = weight;
                        best = texel;
                    }
                }
                if (best >= 0) Write(data.Refined[i], best);
            }
            // IDs fit in seven bits. The high bit marks pixels that can bilinearly sample a different room.
            // Check the eight neighbours because the nearest pixel can be any of the four taps.
            for (int y = 0; y < height; y++) {
                for (int x = 0; x < width; x++) {
                    int at = x + y * width;
                    int room = pixels[at] & 127;
                    if (room == 0) continue;
                    bool boundary = false;
                    for (int ny = Math.Max(0, y - 1); ny <= Math.Min(height - 1, y + 1) && !boundary; ny++) {
                        for (int nx = Math.Max(0, x - 1); nx <= Math.Min(width - 1, x + 1); nx++) {
                            int other = pixels[nx + ny * width] & 127;
                            if (other != 0 && other != room) {
                                boundary = true;
                                break;
                            }
                        }
                    }
                    if (boundary) pixels[at] |= 128;
                }
            }

            var texture = new Texture2D(width, height, GraphicsFormat.R8_UNorm, TextureCreationFlags.None) {
                name = "Traced GI surface room IDs", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
            };
            texture.SetPixelData(pixels, 0);
            texture.Apply(false, true);
            return texture;

            void Write(uint pixel, int texel) {
                pixels[(int)(pixel >> 16) * width + (int)(pixel & 0x7fffu)] = texelRooms[texel];
            }

        }

        internal void HoldRoomLighting(CommandBuffer commands) {
            _sunDisplayLayers = 0u;
            if (!RoomLightingReady) return;
            if (!RoomAtlasHeld) {
                commands.CopyTexture(LightTexture, PreviousAtlas[0]);
                commands.CopyTexture(FlickerTextures[0], PreviousAtlas[1]);
                commands.CopyTexture(FlickerTextures[1], PreviousAtlas[2]);
                commands.CopyTexture(RoomLighting, PreviousRoomLighting);
            }
            RoomAtlasHeld = true;
        }

        internal void ReleaseRoomAtlas() {
            RoomAtlasHeld = false;
            _heldDoorways = 0u;
            _sunDisplayLayers = 0u;
        }

        void BindHitTexels(CommandBuffer commands, int kernel) {
            commands.SetComputeBufferParam(_compute, kernel, "_ChartHits", _chartHits);
            commands.SetComputeBufferParam(_compute, kernel, "_HitTexels", _hitTexels);
        }

        void RecordRoomPreview(CommandBuffer commands, GraphicsBuffer outgoing) {
            int kernel = _compute.FindKernel("RoomPreview");
            BindTrace(commands, _compute, kernel);
            commands.SetComputeBufferParam(_compute, kernel, Ids.TriangleChart, _triangleChart);
            commands.SetComputeBufferParam(_compute, kernel, Ids.TriangleGrid, _triangleGrid);
            commands.SetComputeBufferParam(_compute, kernel, Ids.Charts, _charts);
            commands.SetComputeBufferParam(_compute, kernel, Ids.Blocks, _blocks);
            commands.SetComputeBufferParam(_compute, kernel, Ids.TileTexels, _tileTexels);
            BindHitTexels(commands, kernel);
            commands.SetComputeBufferParam(_compute, kernel, Ids.OutgoingRead, outgoing);
            commands.SetComputeTextureParam(_compute, kernel, "_RoomPreviewResult", RoomLighting);
            commands.SetComputeVectorArrayParam(_compute, "_RoomPreviewOrigins", _roomOrigins);
            TracedGiProfiling.RoomPreview.Begin(commands);
            commands.DispatchCompute(_compute, kernel, RoomProbeCount, 1, 1);
            TracedGiProfiling.RoomPreview.End(commands);
            _roomProbeDirty = false;
            RoomLightingReady = true;
        }


        /// <summary>
        /// Changes taken since the runtime was made: updates that started or added a layer, or moved one that is not a
        /// directional light's (those show in <see cref="TowardsSuns"/>).
        /// </summary>
        public int Changes { get; private set; }

        /// <summary>Each layer's direction towards its directional light at the last update, zero for any other layer.</summary>
        internal Vector3[] TowardsSuns { get; } = new Vector3[TracedGiLights.LightLayers];

        const uint NotSolved = uint.MaxValue;
        // The frame the 2 m records were first found solved after the last change.
        uint _coarseSolved = NotSolved;

        /// <summary>Every layer's multiplier at the last update.</summary>
        internal Vector4[] Multipliers => _multipliers;

        /// <summary>
        /// Rays cast since the runtime was made: the records' (64 per record traced, counted as the lists' counts are read
        /// back, a few frames late), the probes' (64 per probe a frame) and the direct light's shadow rays (one per sample
        /// point and moved light, at most: a point facing away from the light or out of its range casts none). Not counted:
        /// the second ray a hit on a texel that lost sample points traces to check it sees the texel.
        /// </summary>
        public long RecordRays { get; private set; }
        public long ProbeRays { get; private set; }
        public long ShadowRays { get; private set; }
        /// <summary>Rays the records cast in the last frame read back.</summary>
        public int LastRecordRays { get; private set; }
        readonly int _samplePointCount;

        /// <summary>How many levels of records the built data has, at most <see cref="TracedGiData.Levels"/>.</summary>
        public int LevelCount { get; } = 1;

        public TracedGiRuntime(ComputeShader compute, TracedGiData data, bool roomProbes = false) {
            _compute = compute;
            _directKernel = compute.FindKernel("Direct");
            _traceKernel = compute.FindKernel("Trace");
            _scheduleKernel = compute.FindKernel("Schedule");
            _argsKernel = compute.FindKernel("Args");
            _composeKernel = compute.FindKernel("Compose");
            _padKernel = compute.FindKernel("Pad");
            _refineKernel = compute.FindKernel("Refine");
            _clearKernel = compute.FindKernel("Clear");
            _cutKernel = compute.FindKernel("Cut");
            _regatherKernel = compute.FindKernel("Regather");
            _fadeKernel = compute.FindKernel("Fade");
            _publishKernel = compute.FindKernel("Publish");
            _probeTraceKernel = compute.FindKernel("ProbeTrace");
            _readersKernel = compute.FindKernel("Readers");
            TexelCount = data.TexelCount;
            RecordCount = data.RecordCount;
            foreach (var chart in data.Charts) LevelCount = Mathf.Max(LevelCount, chart.TopLevel + 1);
            TileCount = data.TileCount;
            PaddingCount = data.Padding.Length / 2;
            RefinedCount = data.Refined.Length / TracedGiData.RefinedStride;
            BvhNodeCount = data.SceneNodes;
            TriangleCount = data.SceneTriangles;
            CellCount = data.CellNodes.Length / 2;

            _recordPlace = Buffer(4, data.RecordPlace);
            _recordAlbedo = Buffer(8, data.RecordAlbedo, data.RecordCount);
            _recordEmission = Buffer(8, data.RecordEmission, data.RecordCount);
            _recordParent = Buffer(4, Array.ConvertAll(data.RecordParent, p => (uint)p));
            _texelPixels = Buffer(4, data.TexelPixels);
            _texelSampleCount = Buffer(4, Array.ConvertAll(data.TexelSampleCount, c => (uint)c));
            foreach (int count in data.TexelSampleCount) {
                _samplePointCount += count;
            }
            _samplePositions = Buffer(16, Array.ConvertAll(data.SamplePositions, p => (Vector4)p));
            _sampleNormals = Buffer(16, Array.ConvertAll(data.SampleNormals, n => (Vector4)n));

            // Per record, its texels: a texel itself, a coarse record its island's, found by walking each texel's parents.
            var members = new List<uint>[data.RecordCount];
            for (int t = 0; t < data.TexelCount; t++) {
                for (int record = t; record != TracedGiData.NoRecord; record = data.RecordParent[record]) {
                    (members[record] ??= new List<uint>()).Add((uint)t);
                }
            }
            var ranges = new Vector2Int[data.RecordCount];
            var flat = new List<uint>();
            for (int r = 0; r < data.RecordCount; r++) {
                List<uint> list = members[r] ?? new List<uint>();
                ranges[r] = new Vector2Int(flat.Count, list.Count);
                flat.AddRange(list);
                if (data.RecordParent[r] == TracedGiData.NoRecord) {
                    TopCount++;
                }
            }
            _recordRanges = Buffer(8, ranges);
            _recordMembers = Buffer(4, flat.ToArray());
            _texelCells = Buffer(4, data.TexelCells);
            _recordNeighbours = Buffer(4, Array.ConvertAll(data.RecordNeighbours, n => (uint)n));
            // A record's cell: its first texel's (a coarse record's texels share a room but for those at a wall).
            var recordCell = new uint[Mathf.Max(1, data.RecordCount)];
            for (int r = 0; r < data.RecordCount; r++) {
                int cell = ranges[r].y > 0 && CellCount > 0 ? data.TexelCell[flat[ranges[r].x]] : -1;
                recordCell[r] = cell < 0 ? (uint)NoCellSlot : (uint)Mathf.Min(cell, NoCellSlot - 1);
                if (r < data.TexelCount) _cellSamplePoints[recordCell[r]] += data.TexelSampleCount[r];
            }
#if UNITY_EDITOR
            for (int record = 0; record < data.RecordCount; record++) _diagnosticRoomRecords[recordCell[record]]++;
#endif
            _recordCell = Buffer(4, recordCell);
            _cellRank = Empty(CellSlots, 4);
            _cellNeeded[0] = Empty(TracedGiData.Levels * CellSlots, 4);
            _cellNeeded[1] = Empty(TracedGiData.Levels * CellSlots, 4);
            _layerWanting = Empty(3 * Layers, 4);
            _levelPending = Empty(Layers * TracedGiData.Levels * CellSlots, 4);
            _levelPublished = Empty(Layers * TracedGiData.Levels * CellSlots, 4);
            _levelPublished.SetData(_zeroPending);
            _lists = Empty(TracedGiData.Levels * Mathf.Max(1, RecordCount), 4);
            _listCounts = Empty(TracedGiData.Levels + 2, 4);
            _arguments = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Structured, TracedGiData.Levels * 3, 4);
            _buffers.Add(_arguments);

            _triangleChart = Buffer(4, Array.ConvertAll(data.TriangleChart, c => (uint)c));
            _triangleGrid = Buffer(8, data.TriangleGrid);
            _charts = Buffer(16, Array.ConvertAll(data.Charts, c => new Vector4Int(c.FirstBlock, c.BlocksX, c.Width, c.Height)));
            _blocks = Buffer(4, data.Blocks);
            _tileTexels = Buffer(4, data.TileTexels);
            // Per chart: x where its pixels start in the hit texels (NoRecord for none), y and z its pixels per texel.
            var chartHits = new Vector4Int[Mathf.Max(1, data.Charts.Length)];
            for (int c = 0; c < chartHits.Length; c++) {
                bool has = c < data.HitStarts.Length && data.HitStarts[c] >= 0;
                chartHits[c] = has ? new Vector4Int(data.HitStarts[c], data.Charts[c].ScaleX, data.Charts[c].ScaleY, 0)
                    : new Vector4Int(TracedGiData.NoRecord, 1, 1, 0);
            }
            _chartHits = Buffer(16, chartHits);
            _hitTexels = Buffer(4, data.HitTexels.Length > 0 ? data.HitTexels : new[] { TracedGiData.NoRecord });
            _bvhNodes = Buffer(16, data.BvhNodes, data.BvhNodes.Length / 4);
            _bvhTriangles = Buffer(16, data.BvhTriangles);
            _cellNodes = Buffer(8, CellCount > 0 ? data.CellNodes : new uint[2], Mathf.Max(1, CellCount));
            _texelCell = Buffer(4, CellCount > 0 ? Array.ConvertAll(data.TexelCell, c => (uint)c) : new uint[1]);
            _padding = Buffer(8, data.Padding, PaddingCount);
            _refined = Buffer(4, data.Refined);
            // The composed light per texel, then each flicker slot's (TracedGiUpdate.compute, _Shown).
            _shown = Empty(Mathf.Max(1, TexelCount) * (1 + TracedGiLights.FlickerSlots), 16);

            _direct = Empty(Layers * Mathf.Max(1, TexelCount), 4);
            _outgoingBuffers[0] = Empty(Layers * Mathf.Max(1, TexelCount), 16);
            _outgoingBuffers[1] = Empty(Layers * Mathf.Max(1, TexelCount), 16);
            var noHits = new uint[Mathf.Max(1, RecordCount) * HitCache];
            Array.Fill(noHits, 0xFFFFFFFFu);
            _hitCache = Buffer(4, noHits);
            ProbeCount = roomProbes ? 0 : data.ProbePositions.Length;
            // A probe's cell in w (Docs/traced-surface-gi/design.md, Cells), -1 for none.
            _probePositions = Buffer(16, data.ProbePositions.Take(ProbeCount).Select((p, i) => new Vector4(p.x, p.y, p.z,
                i < data.ProbeCell.Length ? data.ProbeCell[i] : -1)).ToArray());
            _cellData = data;
            _probeGrid = Buffer(4, roomProbes ? new[] { uint.MaxValue } : Array.ConvertAll(data.ProbeGrid, g => (uint)g));
            _probeSH = Empty(Layers * Mathf.Max(1, ProbeCount) * 3, 16);
            _probeSamples = Empty(Layers * Mathf.Max(1, ProbeCount), 4);
            _probeOrigin = new Vector4(data.ProbeOrigin.x, data.ProbeOrigin.y, data.ProbeOrigin.z, data.ProbeSpacing);
            _probeDims = new[] { data.ProbeDims.x, data.ProbeDims.y, data.ProbeDims.z, 0 };
            _readerCentres = Empty(MaxReaders, 16);
            // The readers' light, then each flicker slot's at unit strength (TracedGiUpdate.compute, Readers).
            ReaderSH = Empty(MaxReaders * 3 * (1 + TracedGiLights.FlickerSlots), 16);
            _incoming = Empty(Layers * Mathf.Max(1, RecordCount), 16);
            _samples = Empty(Layers * Mathf.Max(1, RecordCount), 4);
            _fade = Empty(Layers * Mathf.Max(1, RecordCount), 4);

            LightTexture = new RenderTexture(new RenderTextureDescriptor(Mathf.Max(1, data.AtlasWidth), Mathf.Max(1, data.AtlasHeight),
                LightFormat(), GraphicsFormat.None) { enableRandomWrite = true, useMipMap = false, autoGenerateMips = false }) {
                name = "Traced GI Light",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave,
            };
            LightTexture.Create();
            FlickerTextures = new RenderTexture[TracedGiLights.FlickerSlots];
            for (int slot = 0; slot < FlickerTextures.Length; slot++) {
                FlickerTextures[slot] = new RenderTexture(LightTexture.descriptor) {
                    name = $"Traced GI Flicker Light {slot}",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.DontSave,
                };
                FlickerTextures[slot].Create();
            }
            ContactOcclusion(data);
            if (roomProbes) CreateRoomProbes(data);
        }

        /// <summary>
        /// Contact occlusion (Docs/traced-surface-gi/design.md, Contact occlusion), dense: one R8 texture of AoSide x AoSide texels to a light
        /// texture pixel, so the shader reads it with one filtered fetch. Each pixel's square is its block: a texel's
        /// (TracedGiData.AoTexels), or a refined chart pixel's own (TracedGiData.AoPixels). A padding pixel takes its
        /// texel's block stretched outward, per axis: its first column or row repeated when the texel lies after it, its
        /// last when before, so filtering across a chart's edge does not reach into the open. A padding pixel that copies
        /// another chart's light across a seam stretches its own chart's edge pixel instead: the other chart's block is
        /// oriented as that chart is, not as this one. A pixel without a block, or whose texel has none, is open (255).
        /// </summary>
        void ContactOcclusion(TracedGiData data) {
            const int side = TracedGiData.AoSide;
            int width = Mathf.Max(1, data.AtlasWidth), height = Mathf.Max(1, data.AtlasHeight);
            int texelBlocks = data.AoTexels.Length;
            if (Mathf.Max(width, height) * side > SystemInfo.maxTextureSize) {
                throw new System.IO.InvalidDataException(
                    $"The traced GI atlas ({width} x {height}) needs a {width * side} x {height * side} contact occlusion texture, more than this GPU's {SystemInfo.maxTextureSize}.");
            }
            byte[] dense = DenseOcclusion(data);
            AoTexture = new Texture2D(width * side, height * side, GraphicsFormat.R8_UNorm, TextureCreationFlags.None) {
                name = "Traced GI Contact Occlusion",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.DontSave,
            };
            AoTexture.SetPixelData(dense, 0);
            AoTexture.Apply(false, true);
        }

        /// <summary>The contact occlusion texture's texels, row by row (<see cref="ContactOcclusion"/>).</summary>
        internal static byte[] DenseOcclusion(TracedGiData data) {
            const int side = TracedGiData.AoSide;
            int width = Mathf.Max(1, data.AtlasWidth), height = Mathf.Max(1, data.AtlasHeight);
            int texelBlocks = data.AoTexels.Length;
            // Per light texture pixel: its block's slot (0 none, then the texels' blocks, then the refined pixels'), and in
            // the top four bits how a padding pixel stretches it, per axis (bits 28-29 x, 30-31 y): 1 first, 2 last.
            var slotOf = new uint[data.TexelCount];
            for (int b = 0; b < texelBlocks; b++) {
                slotOf[data.AoTexels[b]] = (uint)(b + 1);
            }
            var index = new uint[width * height];
            for (int t = 0; t < data.TexelCount; t++) {
                uint pixel = data.TexelPixels[t];
                if ((pixel & TracedGiData.RefinedTexel) != 0u) {
                    continue;
                }
                index[TracedGiData.PixelY(pixel) * width + TracedGiData.PixelX(pixel)] = slotOf[t];
            }
            for (int p = 0; p < data.AoPixels.Length; p++) {
                uint pixel = data.AoPixels[p];
                index[TracedGiData.PixelY(pixel) * width + TracedGiData.PixelX(pixel)] = (uint)(texelBlocks + p + 1);
            }
            // Which chart's rect, gutter included, a pixel lies in.
            var chartAt = new int[width * height];
            for (int c = 0; c < data.Charts.Length; c++) {
                TracedGiData.Chart chart = data.Charts[c];
                int x1 = Mathf.Min(width, chart.AtlasX + chart.Width * chart.ScaleX + TracedGiData.Gutter);
                int y1 = Mathf.Min(height, chart.AtlasY + chart.Height * chart.ScaleY + TracedGiData.Gutter);
                for (int y = Mathf.Max(0, chart.AtlasY - TracedGiData.Gutter); y < y1; y++) {
                    for (int x = Mathf.Max(0, chart.AtlasX - TracedGiData.Gutter); x < x1; x++) {
                        chartAt[y * width + x] = c;
                    }
                }
            }
            // The chart's own padding first: the pixels across a seam then stretch what its edge holds, own padding included.
            for (int pass = 0; pass < 2; pass++) {
                for (int p = 0; p + 1 < data.Padding.Length; p += 2) {
                    uint pixel = data.Padding[p], texel = data.Padding[p + 1];
                    if (texel >= slotOf.Length) {
                        continue;
                    }
                    int x = (int)(pixel & 0xFFFFu), y = (int)(pixel >> 16);
                    int own = chartAt[y * width + x];
                    bool across = data.RecordChart[texel] != own;
                    if (across != (pass == 1)) {
                        continue;
                    }
                    uint slot = slotOf[texel], stretch = 0u;
                    int sourceX, sourceY;
                    if (across) {
                        TracedGiData.Chart chart = data.Charts[own];
                        sourceX = Mathf.Clamp(x, chart.AtlasX, chart.AtlasX + chart.Width * chart.ScaleX - 1);
                        sourceY = Mathf.Clamp(y, chart.AtlasY, chart.AtlasY + chart.Height * chart.ScaleY - 1);
                        uint edge = index[sourceY * width + sourceX];
                        slot = edge & 0x0FFFFFFFu;
                        stretch = edge >> 28;
                    } else {
                        sourceX = (int)(data.TexelPixels[texel] & 0x7FFFu);
                        sourceY = (int)(data.TexelPixels[texel] >> 16);
                    }
                    int dx = sourceX - x, dy = sourceY - y;
                    if (dx != 0) {
                        stretch = (stretch & ~3u) | (dx > 0 ? 1u : 2u);
                    }
                    if (dy != 0) {
                        stretch = (stretch & ~12u) | (dy > 0 ? 4u : 8u);
                    }
                    if (slot != 0u) {
                        index[y * width + x] = slot | (stretch << 28);
                    }
                }
            }
            int denseWidth = width * side;
            var dense = new byte[denseWidth * height * side];
            for (int y = 0; y < height; y++) {
                for (int x = 0; x < width; x++) {
                    uint entry = index[y * width + x];
                    int slot = (int)(entry & 0x0FFFFFFFu);
                    uint stretchX = (entry >> 28) & 3u, stretchY = entry >> 30;
                    byte[] source = slot <= texelBlocks ? data.AoBlocks : data.AoPixelBlocks;
                    int first = (slot <= texelBlocks ? slot - 1 : slot - 1 - texelBlocks) * side * side;
                    for (int ly = 0; ly < side; ly++) {
                        int sy = stretchY == 1u ? 0 : stretchY == 2u ? side - 1 : ly;
                        int at = (y * side + ly) * denseWidth + x * side;
                        for (int lx = 0; lx < side; lx++) {
                            int sx = stretchX == 1u ? 0 : stretchX == 2u ? side - 1 : lx;
                            dense[at + lx] = slot == 0 ? (byte)255 : source[first + sy * side + sx];
                        }
                    }
                }
            }
            return dense;
        }

        /// <summary>
        /// R11G11B10 float: half the bytes of RGBA half, enough for HDR indirect light. Compute writes it, so it must be a
        /// storage format where it runs; RGBA half where it is not (Docs/traced-surface-gi/design.md, Data).
        /// </summary>
        public static GraphicsFormat LightFormat() =>
            SystemInfo.IsFormatSupported(GraphicsFormat.B10G11R11_UFloatPack32, GraphicsFormatUsage.LoadStore)
                ? GraphicsFormat.B10G11R11_UFloatPack32
                : GraphicsFormat.R16G16B16A16_SFloat;

        struct Vector4Int {
            public int X, Y, Z, W;
            public Vector4Int(int x, int y, int z, int w) {
                X = x;
                Y = y;
                Z = z;
                W = w;
            }
        }

        // A buffer of count elements (all of data by default; data holds count of them, or count * stride / its stride).
        GraphicsBuffer Buffer<T>(int stride, T[] data, int count = -1) where T : struct {
            count = count < 0 ? data.Length : count;
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, count), stride);
            if (count > 0) {
                buffer.SetData(data);
            }
            _buffers.Add(buffer);
            return buffer;
        }

        GraphicsBuffer Empty(int count, int stride) {
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, stride);
            _buffers.Add(buffer);
            return buffer;
        }

        void BindProbes(CommandBuffer commands, int kernel) {
            commands.SetComputeBufferParam(_compute, kernel, Ids.ProbePositions, _probePositions);
            commands.SetComputeBufferParam(_compute, kernel, Ids.ProbeGrid, _probeGrid);
            commands.SetComputeVectorParam(_compute, Ids.ProbeOrigin, _probeOrigin);
            commands.SetComputeIntParams(_compute, Ids.ProbeDims, _probeDims);
            commands.SetComputeIntParam(_compute, Ids.ProbeCount, ProbeCount);
        }

        /// <summary>
        /// The probe readers' bounds' centres, in reader order (each reader's index in ReaderSH). Their light is blended
        /// again in the next recorded frame when one moved, or whenever the light changes.
        /// </summary>
        public void SetReaders(IReadOnlyList<Vector3> centres) {
            int count = Mathf.Min(centres.Count, MaxReaders);
            bool moved = count != _readerCount;
            for (int i = 0; i < count; i++) {
                var centre = (Vector4)centres[i];
                moved |= _readerCentreData[i] != centre;
                _readerCentreData[i] = centre;
            }
            _readerCount = count;
            _readersMoved |= moved;
        }

        internal void BlendDoorDisplay(CommandBuffer commands, float step) {
            int atlas = _compute.FindKernel("DoorBlendAtlas");
            commands.SetComputeFloatParam(_compute, "_DoorBlendStep", step);
            BlendAtlas(PreviousAtlas[0], LightTexture);
            BlendAtlas(PreviousAtlas[1], FlickerTextures[0]);
            BlendAtlas(PreviousAtlas[2], FlickerTextures[1]);

            void BlendAtlas(RenderTexture output, RenderTexture next) {
                commands.SetComputeTextureParam(_compute, atlas, "_DoorNextAtlas", next);
                commands.SetComputeTextureParam(_compute, atlas, "_DoorVisibleAtlas", output);
                commands.DispatchCompute(_compute, atlas, CeilDiv(output.width, 8), CeilDiv(output.height, 8), 1);
            }
        }

        /// <summary>Binds the hierarchy for a kernel that includes TracedGiTrace.hlsl.</summary>
        public void BindTrace(CommandBuffer commands, ComputeShader compute, int kernel) {
            commands.SetComputeBufferParam(compute, kernel, Ids.BvhNodes, _bvhNodes);
            commands.SetComputeBufferParam(compute, kernel, Ids.BvhTriangles, _bvhTriangles);
            commands.SetComputeIntParam(compute, Ids.BvhNodeCount, BvhNodeCount);
            commands.SetComputeBufferParam(compute, kernel, Ids.CellNodes, _cellNodes);
            commands.SetComputeIntParam(compute, Ids.CellCount, CellCount);
        }

        /// <summary>
        /// Whether a directional light's move (a sun that moves a little every frame) waits for its layer to finish solving the
        /// light's last one, instead of cutting the layer's history at once: the layer keeps its solved light, and the move that
        /// is waiting is applied, to the light as it is by then, when no record of the layer wants rays (Docs/traced-surface-gi/design.md, A moving
        /// sun). Other lights, whose moves are rare and large, are always applied at once.
        /// </summary>
        public bool DeferDirectionalMoves { get; set; }

        /// <summary>
        /// How many levels, coarsest first (1 the 2 m records only, the quickest; 4 all of them: the default), a layer whose move is applied
        /// solves again. The finer levels of such a layer are not solved and not shown: its light has that resolution, until it starts
        /// again or a move is applied with all four.
        /// </summary>
        public int MoveSolveLevels { get; set; } = TracedGiData.Levels;

        /// <summary>The layers whose light moved and whose solve of the move before has not finished (bit per layer).</summary>
        public uint PendingMoves => _pendingMoves;

        // Frames a layer must have wanted nothing, as the readbacks of the schedule answer, to be idle: the readbacks come back a few
        // frames late, and the frame a move is applied counts as wanting.
        const uint IdleFrames = 3;
        uint _pendingMoves;
        uint _limitedLayers;
        uint _answeredFrame;
        readonly uint[] _wantedAt = new uint[Layers];

        // Whether a layer's records all had their rays, as the readbacks of the schedule say.
        bool LayerIdle(int layer) => _settled || (_answeredFrame >= _wantedAt[layer] && _answeredFrame - _wantedAt[layer] >= IdleFrames);

        // The moves to apply this frame: all of them with deferral off; with it on, a directional light's wait in _pendingMoves until
        // its layer is idle, which a settled volume's layers all are.
        uint DeferMoves(uint moved, uint fresh, Vector4[] lights, uint frame) {
            _pendingMoves &= ~fresh;
            for (int layer = 0; layer < Layers; layer++) {
                if ((fresh & (1u << layer)) != 0u) {
                    _wantedAt[layer] = frame;
                }
            }
            if (DeferDirectionalMoves || SunAtlasHeld) {
                uint directional = 0u;
                for (int layer = 1; layer < TracedGiLights.LightLayers; layer++) {
                    int i = (layer - 1) * TracedGiLights.VectorsPerLight;
                    if (i < lights.Length && lights[i].w == 0f) {
                        directional |= 1u << layer;
                    }
                }
                _pendingMoves |= moved & directional;
                moved &= ~directional;
                uint idle = 0u;
                for (int layer = 1; layer < TracedGiLights.LightLayers; layer++) {
                    // A move also waits for its layer's probes to finish their run: a probe run is never cut off by the next move.
                    if (LayerIdle(layer) && _probeWork[layer] == 0) {
                        idle |= 1u << layer;
                    }
                }
                uint apply = SunAtlasHeld ? 0u : _pendingMoves & idle;
                _pendingMoves &= ~apply;
                moved |= apply;
            } else {
                _pendingMoves = 0u;
            }
            for (int layer = 0; layer < Layers; layer++) {
                if ((moved & (1u << layer)) != 0u) {
                    _wantedAt[layer] = frame;
                }
            }
            // A layer moved with fewer than all levels is limited from now on; one moved with all of them, or started again, is not.
            _limitedLayers = MoveSolveLevels < LevelCount ? (_limitedLayers | moved) & ~fresh : _limitedLayers & ~moved & ~fresh;
            return moved;
        }

        /// <summary>
        /// Records a frame: clears the layers in <paramref name="moved"/> and computes their lights' direct light; while
        /// any record of a layer in <paramref name="occupied"/> still needs rays, schedules them on the GPU and traces the
        /// frame's budget of them, coarsest first; and composes when anything changed or <paramref name="composeNeeded"/>.
        /// Whether records still need rays comes back from the GPU a few frames late (an asynchronous readback of the work
        /// lists' counts), so tracing stops by itself once everything has converged. Returns whether anything was recorded.
        /// </summary>
        public bool Record(CommandBuffer commands, TracedGiView view, int level, uint occupied, uint moved, uint fresh,
            Vector4[] lights, Vector4[] multipliers, SHCoefficients sky, bool composeNeeded, uint changedDoorways = 0u) {
            // The sky's layers are always there to trace, and a sky that changed recomposes them at once.
            occupied |= TracedGiLights.SkyMask;
            for (int layer = 0; layer < TracedGiLights.SkyFirst; layer++) {
                _multipliers[layer] = layer < multipliers.Length ? multipliers[layer] : Vector4.zero;
            }
            if (SkyMultipliers(sky, _multipliers)) {
                composeNeeded = true;
            }
            // Another light flickering, or one that stopped: its layer moves between the light texture and its own.
            if (!FlickerLayers.SequenceEqual(ComposedFlickerLayers)) {
                composeNeeded = true;
            }
            if (!_cleared) {
                // Pixels between the atlas's charts belong to no chart and are never written: black, once. Every layer
                // starts empty: new buffers hold whatever the memory held.
                commands.SetRenderTarget(LightTexture);
                commands.ClearRenderTarget(false, true, Color.clear);
                foreach (RenderTexture flicker in FlickerTextures) {
                    commands.SetRenderTarget(flicker);
                    commands.ClearRenderTarget(false, true, Color.clear);
                }
                fresh = (1u << Layers) - 1u;
                _cleared = true;
            }
            moved &= ~fresh;
            uint frame = _frame++;
            moved = DeferMoves(moved, fresh, lights, frame);
            uint doorReset = changedDoorways != 0u && DoorwayCount > 0 ? occupied & ~fresh & ~_frozen : 0u;
            if (changedDoorways != 0u) {
                _heldDoorways = (RoomAtlasHeld ? _heldDoorways : 0u) | changedDoorways;
                _doorRefreshFrame = frame;
                _doorCoarseSolved = NotSolved;
            }
            // Layers whose light was switched on again: not idle until the schedule has answered, and their levels are published
            // anew, at once where already solved.
            uint woken = occupied & ~_occupied & ~fresh & ~_frozen;
            for (int layer = 0; layer < Layers; layer++) {
                if ((woken & (1u << layer)) != 0u) {
                    _wantedAt[layer] = frame;
                    commands.SetBufferData(_levelPublished, _zeroPending, 0, layer * TracedGiData.Levels * CellSlots, TracedGiData.Levels * CellSlots);
                }
            }
            if (moved != 0u || fresh != 0u || doorReset != 0u || (occupied & ~_occupied) != 0u) {
                _lastChange = frame;
                _settled = false;
                _coarseSolved = NotSolved;
            }
            uint directional = 0u;
            for (int layer = 1; layer < TracedGiLights.LightLayers; layer++) {
                int i = (layer - 1) * TracedGiLights.VectorsPerLight;
                bool sun = (occupied & (1u << layer)) != 0u && i < lights.Length && lights[i].w == 0f;
                TowardsSuns[layer] = sun ? ((Vector3)lights[i]).normalized : Vector3.zero;
                directional |= sun ? 1u << layer : 0u;
            }
            if (CanHoldSunLighting && RoomLightingReady && !RoomAtlasHeld && (moved & directional) != 0u) {
                // Capture before the cut and compose commands touch any displayed texels.
                HoldRoomLighting(commands);
                _sunDisplayLayers = moved & directional;
                _sunDisplayFrame = frame;
                // Not ready before its fades have had time to move, even if every record can be shown at once.
                for (int layer = 0; layer < Layers; layer++) {
                    if ((_sunDisplayLayers & (1u << layer)) != 0u) _unshownAt[layer] = frame;
                }
            }
            if (fresh != 0u || (moved & ~directional) != 0u || (occupied & ~_occupied) != 0u) {
                Changes++;
            }
            // A baked layer is frozen: it is neither scheduled nor given rays. A ray serves every layer, so while any other layer wanted
            // a record (the sun, say), the baked layers' copies of it took new rays too, their noise estimates jumped from the baked
            // zero spread, and their levels faded in and out as patches. A moved or restarted layer thaws.
            _frozen &= ~(moved | fresh);
            foreach (int layer in _bakedPending.Keys) {
                if ((fresh & (1u << layer)) != 0u) {
                    _frozen |= 1u << layer;
                }
            }
            uint regather = 0u;
            for (int layer = 0; layer < Layers; layer++) {
                if ((fresh & (1u << layer)) != 0u) {
                    _lastMove[layer] = 0u;
                } else if ((moved & (1u << layer)) != 0u) {
                    _lastMove[layer] = frame + 1u;
                }
                if (_lastMove[layer] != 0u && frame + 1u - _lastMove[layer] < RegatherFrames) {
                    regather |= 1u << layer;
                }
            }
            // A layer that moved, restarted or appeared gets a whole run of probes, which waits for its records (below).
            int probesPerFrame = Mathf.Clamp(ProbeBudget, 1, Mathf.Max(1, ProbeCount));
            int runFrames = CeilDiv(Mathf.Max(1, ProbeCount), probesPerFrame) * (RaysToConverge / GroupSize);
            uint started = moved | fresh | (occupied & ~_occupied);
            _occupied = occupied;
            if ((occupied & ~_frozen) == 0u) {
                _settled = true; // nothing but baked layers: nothing to solve
            }
            uint trace = _settled ? 0u : occupied & ~_frozen;
            // A layer's probes trace only once its records have converged (they read the records' light), and then without a stop,
            // so they are not restarted while the records are still being solved again.
            uint probeTrace = 0u;
            uint probePending = 0u;
            for (int layer = 0; layer < Layers; layer++) {
                uint bit = 1u << layer;
                if ((occupied & ~_frozen & bit) == 0u || ProbeCount == 0) {
                    _probeWork[layer] = 0;
                } else if ((started & bit) != 0u) {
                    _probeWork[layer] = runFrames;
                }
                if (_probeWork[layer] > 0) {
                    probePending |= bit;
                    if (LayerIdle(layer)) {
                        probeTrace |= bit;
                    }
                }
            }
            Frame = frame;
            regather &= occupied;
            Converging = trace | probePending;
            // Compose keeps running a little after the last change, until every fade has arrived (FADE_STEP).
            if (moved != 0u || fresh != 0u || Converging != 0u) {
                _fadeFramesLeft = FadeFrames;
            }
            Quiet = moved == 0u && fresh == 0u && Converging == 0u && _fadeFramesLeft <= 0;
            if (moved == 0u && fresh == 0u && Converging == 0u && !composeNeeded && !_readersMoved && _fadeFramesLeft <= 0) {
                return false;
            }
            _fadeFramesLeft--;
            GraphicsBuffer outgoingRead = _outgoingBuffers[_outgoingNewest];
            GraphicsBuffer outgoingWrite = _outgoingBuffers[1 - _outgoingNewest];
            commands.SetComputeIntParam(_compute, Ids.TexelCount, TexelCount);
            commands.SetComputeIntParam(_compute, Ids.RecordCount, RecordCount);
            commands.SetComputeIntParam(_compute, Ids.PaddingCount, PaddingCount);
            commands.SetComputeIntParam(_compute, Ids.Frame, (int)frame);
            commands.SetComputeIntParam(_compute, Ids.View, (int)TracedGiView.Off);
            commands.SetComputeIntParam(_compute, Ids.FlickerLayer0, FlickerLayers[0]);
            commands.SetComputeIntParam(_compute, Ids.FlickerLayer1, FlickerLayers[1]);
            commands.SetComputeIntParam(_compute, Ids.Level, Mathf.Clamp(level, 0, LevelCount - 1));
            commands.SetComputeIntParam(_compute, Ids.ClearLayers, (int)fresh);
            commands.SetComputeIntParam(_compute, Ids.DoorResetLayers, (int)doorReset);
            uint resetCells = CellMask(changedDoorways);
            commands.SetComputeIntParam(_compute, Ids.DoorResetCells, (int)resetCells);
            commands.SetComputeIntParam(_compute, Ids.DoorCells,
                (int)(doorReset != 0u || DoorAtlasHeld ? CellMask(_heldDoorways) : 0u));
            commands.SetComputeIntParam(_compute, Ids.CutLayers, (int)moved);
            commands.SetComputeIntParam(_compute, Ids.LevelCount, LevelCount);
            commands.SetComputeIntParam(_compute, Ids.MoveSolveLevels, Mathf.Clamp(MoveSolveLevels, 1, LevelCount));
            commands.SetComputeIntParam(_compute, Ids.LimitedLayers, (int)_limitedLayers);
            // The levels a limited layer does not solve were published: they are not any more, and fade out.
            for (int layer = 0; layer < Layers; layer++) {
                if ((moved & _limitedLayers & (1u << layer)) != 0u) {
                    for (int l = 0; l < LevelCount - Mathf.Clamp(MoveSolveLevels, 1, LevelCount); l++) {
                        commands.SetBufferData(_levelPublished, _zeroPending, 0, (layer * TracedGiData.Levels + l) * CellSlots, CellSlots);
                    }
                }
            }
            commands.SetComputeIntParam(_compute, Ids.RegatherLayers, (int)regather);
            // A baked layer loaded this frame brings its direct light.
            uint baking = 0u;
            foreach (int layer in _bakedPending.Keys) {
                baking |= (fresh & (1u << layer));
            }
            uint direct = (moved | fresh) & ~baking & ~1u & ~TracedGiLights.SkyMask;
            commands.SetComputeIntParam(_compute, Ids.DirectLayers, (int)direct);
            commands.SetComputeIntParam(_compute, Ids.TraceLayers, (int)trace);
            commands.SetComputeIntParam(_compute, Ids.Budget, Budget);
            commands.SetComputeIntParam(_compute, Ids.RaysToConverge, RaysToConverge);
            commands.SetComputeIntParam(_compute, Ids.BounceRays, BounceRays);
            commands.SetComputeIntParam(_compute, Ids.CutRays, CutRays);
            commands.SetComputeIntParam(_compute, Ids.WaitForParents, WaitForParents ? 1 : 0);
            commands.SetComputeFloatParam(_compute, Ids.FadeInNoise, FadeInNoise);
            commands.SetComputeFloatParam(_compute, Ids.Denoise, Mathf.Clamp01(Denoise));
            commands.SetComputeIntParam(_compute, Ids.FadeInRays, Mathf.Max(1, Mathf.RoundToInt(FadeInRays * RaysToConverge)));
            commands.SetComputeIntParam(_compute, Ids.HeldLayers, (int)_sunDisplayLayers);
            commands.SetComputeIntParam(_compute, Ids.HeldReadyRays, HeldReadyRays);
            commands.SetComputeVectorArrayParam(_compute, Ids.Lights, WithCells(lights));
            commands.SetComputeVectorArrayParam(_compute, Ids.Multipliers, _multipliers);

            int recordGroups = CeilDiv(Mathf.Max(1, RecordCount), GroupSize);
            if ((fresh | doorReset) != 0u) {
                commands.SetComputeBufferParam(_compute, _clearKernel, Ids.RecordCell, _recordCell);
                commands.SetComputeBufferParam(_compute, _clearKernel, Ids.Incoming, _incoming);
                commands.SetComputeBufferParam(_compute, _clearKernel, Ids.Samples, _samples);
                commands.SetComputeBufferParam(_compute, _clearKernel, Ids.Fade, _fade);
                commands.SetComputeBufferParam(_compute, _clearKernel, Ids.Direct, _direct);
                commands.SetComputeBufferParam(_compute, _clearKernel, Ids.Outgoing, outgoingWrite);
                commands.SetComputeBufferParam(_compute, _clearKernel, Ids.OutgoingOther, outgoingRead);
                commands.SetComputeBufferParam(_compute, _clearKernel, Ids.ProbeSH, _probeSH);
                commands.SetComputeBufferParam(_compute, _clearKernel, Ids.ProbeSamples, _probeSamples);
                commands.SetComputeIntParam(_compute, Ids.ProbeCount, ProbeCount);
                TracedGiProfiling.Clear.Begin(commands);
                commands.DispatchCompute(_compute, _clearKernel, CeilDiv(Mathf.Max(1, Mathf.Max(RecordCount, TexelCount)), GroupSize), 1, 1);
                // A layer that starts again publishes its levels again as each has solved.
                for (int layer = 0; layer < Layers; layer++) {
                    if ((fresh & (1u << layer)) != 0u) {
                        commands.SetBufferData(_levelPublished, _zeroPending, 0, layer * TracedGiData.Levels * CellSlots, TracedGiData.Levels * CellSlots);
                    }
                }
                UploadBaked(commands, fresh);
                TracedGiProfiling.Clear.End(commands);
            }
            if (moved != 0u) {
                commands.SetComputeBufferParam(_compute, _cutKernel, Ids.Samples, _samples);
                commands.SetComputeBufferParam(_compute, _cutKernel, Ids.RecordPlace, _recordPlace);
                commands.SetComputeBufferParam(_compute, _cutKernel, Ids.ProbeSamples, _probeSamples);
                commands.SetComputeIntParam(_compute, Ids.ProbeCount, ProbeCount);
                TracedGiProfiling.Cut.Begin(commands);
                commands.DispatchCompute(_compute, _cutKernel, CeilDiv(Mathf.Max(1, Mathf.Max(RecordCount, ProbeCount)), GroupSize), 1, 1);
                TracedGiProfiling.Cut.End(commands);
            }
            uint doorDirect = doorReset & ~1u & ~TracedGiLights.SkyMask;
            if ((direct | doorDirect) != 0u && TexelCount > 0) {
                BindTrace(commands, _compute, _directKernel);
                commands.SetComputeBufferParam(_compute, _directKernel, Ids.RecordCell, _recordCell);
                commands.SetComputeBufferParam(_compute, _directKernel, Ids.TexelSampleCount, _texelSampleCount);
            commands.SetComputeBufferParam(_compute, _directKernel, Ids.TexelCell, _texelCell);
                commands.SetComputeBufferParam(_compute, _directKernel, Ids.SamplePositions, _samplePositions);
                commands.SetComputeBufferParam(_compute, _directKernel, Ids.SampleNormals, _sampleNormals);
                commands.SetComputeBufferParam(_compute, _directKernel, Ids.Direct, _direct);
                TracedGiProfiling.Direct.Begin(commands);
                commands.DispatchCompute(_compute, _directKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
                TracedGiProfiling.Direct.End(commands);
                long doorSamples = _cellSamplePoints[NoCellSlot];
                for (int cell = 0; cell < NoCellSlot; cell++) {
                    if ((resetCells & (1u << cell)) != 0u) doorSamples += _cellSamplePoints[cell];
                }
                ShadowRays += (long)_samplePointCount * BitCount(direct & occupied) + doorSamples * BitCount(doorDirect & ~direct);
            }
            if (regather != 0u && RecordCount > 0) {
                // The light sent out last frame against the frame before: the buffer compose writes this frame still holds
                // the frame before's.
                commands.SetComputeBufferParam(_compute, _regatherKernel, Ids.HitCacheRead, _hitCache);
                commands.SetComputeBufferParam(_compute, _regatherKernel, Ids.OutgoingRead, outgoingRead);
                commands.SetComputeBufferParam(_compute, _regatherKernel, Ids.OutgoingPrev, outgoingWrite);
                commands.SetComputeBufferParam(_compute, _regatherKernel, Ids.Incoming, _incoming);
                commands.SetComputeBufferParam(_compute, _regatherKernel, Ids.Samples, _samples);
                TracedGiProfiling.Regather.Begin(commands);
                commands.DispatchCompute(_compute, _regatherKernel, recordGroups, 1, 1);
                TracedGiProfiling.Regather.End(commands);
            }
            if (trace != 0u && RecordCount > 0) {
                TracedGiProfiling.Schedule.Begin(commands);
                commands.SetBufferData(_listCounts, s_zeros);
                // Coarse levels, then the cells nearest the camera, have the budget first; this frame's needs are counted for the next.
                RankCells();
                GraphicsBuffer neededWrite = _cellNeeded[_cellNeededWrite], neededPrev = _cellNeeded[_cellNeededWrite ^ 1];
                _cellNeededWrite ^= 1;
                commands.SetBufferData(neededWrite, s_zeroNeeded);
                commands.SetBufferData(_levelPending, _zeroPending);
                commands.SetBufferData(_layerWanting, s_zeroLayers);
                commands.SetComputeBufferParam(_compute, _scheduleKernel, Ids.LayerWanting, _layerWanting);
                commands.SetComputeBufferParam(_compute, _scheduleKernel, Ids.RecordCell, _recordCell);
                commands.SetComputeBufferParam(_compute, _scheduleKernel, Ids.CellRank, _cellRank);
                commands.SetComputeBufferParam(_compute, _scheduleKernel, Ids.CellNeededPrev, neededPrev);
                commands.SetComputeBufferParam(_compute, _scheduleKernel, Ids.CellNeeded, neededWrite);
                commands.SetComputeBufferParam(_compute, _scheduleKernel, Ids.LevelPending, _levelPending);
                commands.SetComputeBufferParam(_compute, _scheduleKernel, Ids.RecordPlace, _recordPlace);
                commands.SetComputeBufferParam(_compute, _scheduleKernel, Ids.RecordParent, _recordParent);
                commands.SetComputeBufferParam(_compute, _scheduleKernel, Ids.Samples, _samples);
                commands.SetComputeBufferParam(_compute, _scheduleKernel, Ids.IncomingRead, _incoming);
                commands.SetComputeBufferParam(_compute, _scheduleKernel, Ids.Lists, _lists);
                commands.SetComputeBufferParam(_compute, _scheduleKernel, Ids.ListCounts, _listCounts);
                commands.DispatchCompute(_compute, _scheduleKernel, CeilDiv(RecordCount, GroupSize), 1, 1);
                commands.SetComputeBufferParam(_compute, _argsKernel, Ids.ListCounts, _listCounts);
                commands.SetComputeBufferParam(_compute, _argsKernel, Ids.Arguments, _arguments);
                commands.DispatchCompute(_compute, _argsKernel, 1, 1, 1);
                // The levels whose records all have their rays are published, and stay so.
                commands.SetComputeBufferParam(_compute, _publishKernel, Ids.LevelPending, _levelPending);
                commands.SetComputeBufferParam(_compute, _publishKernel, Ids.LevelPublished, _levelPublished);
                commands.DispatchCompute(_compute, _publishKernel, CeilDiv(Layers * TracedGiData.Levels * CellSlots, GroupSize), 1, 1);
                TracedGiProfiling.Schedule.End(commands);
                // Settled once a frame after the last change scheduled nothing.
                uint asked = frame;
                // Which layers still wanted rays, for the moves that wait (DeferDirectionalMoves).
                commands.RequestAsyncReadback(_layerWanting, request => {
                    if (request.hasError) {
                        return;
                    }
                    var wanting = request.GetData<uint>();
                    for (int layer = 0; layer < Layers; layer++) {
                        uint count = wanting[layer];
                        if (wanting[Layers + layer] != 0u && asked > _unshownAt[layer]) _unshownAt[layer] = asked;
                        if (count != 0u && asked > _wantedAt[layer]) {
                            _wantedAt[layer] = asked;
                        }
                    }
                    if (asked > _answeredFrame) {
                        _answeredFrame = asked;
                    }
                });
                commands.RequestAsyncReadback(_listCounts, request => {
                    if (request.hasError) {
                        return;
                    }
                    var counts = request.GetData<uint>();
                    if (DoorAtlasHeld && asked >= _doorRefreshFrame && counts[TracedGiData.Levels] == 0u && _doorCoarseSolved == NotSolved) {
                        _doorCoarseSolved = Frame;
                    }
                    // The records traced: the lists cut to the budget, coarsest level first, as Args cuts them.
                    int left = Budget;
                    for (int l = LastListCounts.Length - 1; l >= 0; l--) {
                        LastListCounts[l] = (int)counts[l];
                        left -= Mathf.Min(LastListCounts[l], left);
                    }
                    LastRecordRays = (Budget - left) * GroupSize;
                    RecordRays += LastRecordRays;
                    // The coarsest level's records that cannot be shown, counted whether or not they were scheduled.
                    if (asked >= _lastChange && _coarseSolved == NotSolved && counts[TracedGiData.Levels + 1] == 0u) {
                        _coarseSolved = Frame;
                    }
                    if (asked >= _lastChange && asked - _lastChange >= RaysToConverge / GroupSize) {
                        if (LastListCounts.All(count => count == 0)) {
                            _settled = true;
                        }
                    }
                });

                BindTrace(commands, _compute, _traceKernel);
                commands.SetComputeBufferParam(_compute, _traceKernel, Ids.RecordPlace, _recordPlace);
                commands.SetComputeBufferParam(_compute, _traceKernel, Ids.TexelSampleCount, _texelSampleCount);
            commands.SetComputeBufferParam(_compute, _traceKernel, Ids.TexelCell, _texelCell);
                commands.SetComputeBufferParam(_compute, _traceKernel, Ids.SamplePositions, _samplePositions);
                commands.SetComputeBufferParam(_compute, _traceKernel, Ids.SampleNormals, _sampleNormals);
                commands.SetComputeBufferParam(_compute, _traceKernel, Ids.RecordRanges, _recordRanges);
                commands.SetComputeBufferParam(_compute, _traceKernel, Ids.RecordMembers, _recordMembers);
                commands.SetComputeBufferParam(_compute, _traceKernel, Ids.ListsRead, _lists);
                commands.SetComputeBufferParam(_compute, _traceKernel, Ids.TriangleChart, _triangleChart);
                commands.SetComputeBufferParam(_compute, _traceKernel, Ids.TriangleGrid, _triangleGrid);
                commands.SetComputeBufferParam(_compute, _traceKernel, Ids.Charts, _charts);
                commands.SetComputeBufferParam(_compute, _traceKernel, Ids.Blocks, _blocks);
                commands.SetComputeBufferParam(_compute, _traceKernel, Ids.TileTexels, _tileTexels);
                BindHitTexels(commands, _traceKernel);
                commands.SetComputeBufferParam(_compute, _traceKernel, Ids.OutgoingRead, outgoingRead);
                commands.SetComputeBufferParam(_compute, _traceKernel, Ids.HitCache, _hitCache);
                commands.SetComputeBufferParam(_compute, _traceKernel, Ids.Incoming, _incoming);
                commands.SetComputeBufferParam(_compute, _traceKernel, Ids.Samples, _samples);
                TracedGiProfiling.Trace.Begin(commands);
                for (int l = TracedGiData.Levels - 1; l >= 0; l--) {
                    commands.SetComputeIntParam(_compute, Ids.ListOffset, l * RecordCount);
                    commands.DispatchCompute(_compute, _traceKernel, _arguments, (uint)(l * 3 * sizeof(uint)));
                }
                TracedGiProfiling.Trace.End(commands);
            }
            if (probeTrace != 0u && ProbeCount > 0) {
                BindTrace(commands, _compute, _probeTraceKernel);
                BindProbes(commands, _probeTraceKernel);
                commands.SetComputeBufferParam(_compute, _probeTraceKernel, Ids.TriangleChart, _triangleChart);
                commands.SetComputeBufferParam(_compute, _probeTraceKernel, Ids.TriangleGrid, _triangleGrid);
                commands.SetComputeBufferParam(_compute, _probeTraceKernel, Ids.Charts, _charts);
                commands.SetComputeBufferParam(_compute, _probeTraceKernel, Ids.Blocks, _blocks);
                commands.SetComputeBufferParam(_compute, _probeTraceKernel, Ids.TileTexels, _tileTexels);
                BindHitTexels(commands, _probeTraceKernel);
                commands.SetComputeBufferParam(_compute, _probeTraceKernel, Ids.OutgoingRead, outgoingRead);
                commands.SetComputeBufferParam(_compute, _probeTraceKernel, Ids.ProbeSH, _probeSH);
                commands.SetComputeBufferParam(_compute, _probeTraceKernel, Ids.ProbeSamples, _probeSamples);
                TracedGiProfiling.ProbeTrace.Begin(commands);
                commands.SetComputeIntParam(_compute, Ids.TraceLayers, (int)probeTrace);
                commands.SetComputeIntParam(_compute, Ids.ProbeFirst, _probeFirst);
                commands.DispatchCompute(_compute, _probeTraceKernel, probesPerFrame, 1, 1);
                TracedGiProfiling.ProbeTrace.End(commands);
                ProbeRays += (long)probesPerFrame * GroupSize;
                _probeFirst = (_probeFirst + probesPerFrame) % ProbeCount;
                for (int layer = 0; layer < Layers; layer++) {
                    if ((probeTrace & (1u << layer)) != 0u) {
                        _probeWork[layer]--;
                    }
                }
            }
            if (_readerCount > 0 && ProbeCount > 0) {
                commands.SetBufferData(_readerCentres, _readerCentreData, 0, 0, _readerCount);
                BindTrace(commands, _compute, _readersKernel);
                BindProbes(commands, _readersKernel);
                commands.SetComputeBufferParam(_compute, _readersKernel, Ids.ProbeSHRead, _probeSH);
                commands.SetComputeBufferParam(_compute, _readersKernel, Ids.ReaderCentres, _readerCentres);
                commands.SetComputeBufferParam(_compute, _readersKernel, Ids.ReaderSH, ReaderSH);
                commands.SetComputeIntParam(_compute, Ids.ReaderCount, _readerCount);
                TracedGiProfiling.Readers.Begin(commands);
                commands.DispatchCompute(_compute, _readersKernel, CeilDiv(_readerCount, GroupSize), 1, 1);
                TracedGiProfiling.Readers.End(commands);
                _readersMoved = false;
            }
            // The fades first: each record eased a step toward the weight it should have.
            commands.SetComputeBufferParam(_compute, _fadeKernel, Ids.Fade, _fade);
            commands.SetComputeBufferParam(_compute, _fadeKernel, Ids.SamplesRead, _samples);
            commands.SetComputeBufferParam(_compute, _fadeKernel, Ids.IncomingRead, _incoming);
            commands.SetComputeBufferParam(_compute, _fadeKernel, Ids.RecordParent, _recordParent);
            commands.SetComputeBufferParam(_compute, _fadeKernel, Ids.RecordRanges, _recordRanges);
            commands.SetComputeBufferParam(_compute, _fadeKernel, Ids.RecordMembers, _recordMembers);
            commands.SetComputeBufferParam(_compute, _fadeKernel, Ids.RecordPlace, _recordPlace);
            commands.SetComputeBufferParam(_compute, _fadeKernel, Ids.RecordCell, _recordCell);
            commands.SetComputeBufferParam(_compute, _fadeKernel, Ids.LevelPublishedRead, _levelPublished);
            TracedGiProfiling.Fade.Begin(commands);
            commands.DispatchCompute(_compute, _fadeKernel, CeilDiv(Mathf.Max(1, RecordCount), GroupSize), 1, 1);
            TracedGiProfiling.Fade.End(commands);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.RecordAlbedo, _recordAlbedo);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.RecordEmission, _recordEmission);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.RecordParent, _recordParent);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.RecordPlace, _recordPlace);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.TexelPixels, _texelPixels);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.DirectRead, _direct);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.IncomingRead, _incoming);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.SamplesRead, _samples);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.FadeRead, _fade);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.TexelCells, _texelCells);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.RecordNeighbours, _recordNeighbours);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.Outgoing, outgoingWrite);
            commands.SetComputeTextureParam(_compute, _composeKernel, Ids.Light, LightTexture);
            commands.SetComputeTextureParam(_compute, _composeKernel, Ids.FlickerLight0, FlickerTextures[0]);
            commands.SetComputeTextureParam(_compute, _composeKernel, Ids.FlickerLight1, FlickerTextures[1]);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.Shown, _shown);
            if (TexelCount > 0) {
                TracedGiProfiling.Compose.Begin(commands);
                commands.DispatchCompute(_compute, _composeKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
                TracedGiProfiling.Compose.End(commands);
            }
            if (PaddingCount > 0) {
                commands.SetComputeBufferParam(_compute, _padKernel, Ids.Padding, _padding);
                commands.SetComputeBufferParam(_compute, _padKernel, Ids.ShownRead, _shown);
                commands.SetComputeTextureParam(_compute, _padKernel, Ids.Light, LightTexture);
                commands.SetComputeTextureParam(_compute, _padKernel, Ids.FlickerLight0, FlickerTextures[0]);
                commands.SetComputeTextureParam(_compute, _padKernel, Ids.FlickerLight1, FlickerTextures[1]);
                TracedGiProfiling.Pad.Begin(commands);
                commands.DispatchCompute(_compute, _padKernel, CeilDiv(PaddingCount, GroupSize), 1, 1);
                TracedGiProfiling.Pad.End(commands);
            }
            if (RefinedCount > 0) {
                commands.SetComputeIntParam(_compute, Ids.RefinedCount, RefinedCount);
                commands.SetComputeBufferParam(_compute, _refineKernel, Ids.Refined, _refined);
                commands.SetComputeBufferParam(_compute, _refineKernel, Ids.ShownRead, _shown);
                commands.SetComputeTextureParam(_compute, _refineKernel, Ids.Light, LightTexture);
                commands.SetComputeTextureParam(_compute, _refineKernel, Ids.FlickerLight0, FlickerTextures[0]);
                commands.SetComputeTextureParam(_compute, _refineKernel, Ids.FlickerLight1, FlickerTextures[1]);
                TracedGiProfiling.Refine.Begin(commands);
                commands.DispatchCompute(_compute, _refineKernel, CeilDiv(RefinedCount, GroupSize), 1, 1);
                TracedGiProfiling.Refine.End(commands);
            }
            if (view == TracedGiView.Albedo || view == TracedGiView.Records || view == TracedGiView.Convergence || view == TracedGiView.ExtraPatches) {
                if (DebugTexture == null) {
                    DebugTexture = new RenderTexture(LightTexture.descriptor) {
                        name = "Traced GI Debug",
                        filterMode = FilterMode.Point,
                        wrapMode = TextureWrapMode.Clamp,
                        hideFlags = HideFlags.DontSave,
                    };
                    DebugTexture.Create();
                    commands.SetRenderTarget(DebugTexture);
                    commands.ClearRenderTarget(false, true, Color.clear);
                }
                commands.SetComputeIntParam(_compute, Ids.View, (int)view);
                commands.SetComputeIntParam(_compute, Ids.DebugLayers, (int)(occupied & ~_frozen));
                commands.SetComputeTextureParam(_compute, _composeKernel, Ids.Light, DebugTexture);
                if (TexelCount > 0) commands.DispatchCompute(_compute, _composeKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
                if (PaddingCount > 0) {
                    commands.SetComputeTextureParam(_compute, _padKernel, Ids.Light, DebugTexture);
                    commands.DispatchCompute(_compute, _padKernel, CeilDiv(PaddingCount, GroupSize), 1, 1);
                }
                if (RefinedCount > 0) {
                    commands.SetComputeTextureParam(_compute, _refineKernel, Ids.Light, DebugTexture);
                    commands.DispatchCompute(_compute, _refineKernel, CeilDiv(RefinedCount, GroupSize), 1, 1);
                }
            }
            // The rooms read the light just composed: every few updates while it changes, and at the last one.
            if (RoomProbeCount > 0 && (_roomProbeDirty || fresh != 0u || direct != 0u || doorReset != 0u || frame % 8u == 0u
                || _fadeFramesLeft == 0)) {
                RecordRoomPreview(commands, outgoingWrite);
            }
            // Compose wrote the other buffer: it is now the newest, which next frame's rays read.
            _outgoingNewest = 1 - _outgoingNewest;
            FlickerLayers.CopyTo(ComposedFlickerLayers, 0);
            return true;
        }

        static int CeilDiv(int value, int divisor) => (value + divisor - 1) / divisor;

        static int BitCount(uint mask) {
            int count = 0;
            for (; mask != 0u; mask &= mask - 1u) {
                count++;
            }
            return count;
        }

        static void ReleaseRoomTexture(RenderTexture texture) {
            if (texture == null) return;
            texture.Release();
            if (Application.isPlaying) UnityEngine.Object.Destroy(texture);
            else UnityEngine.Object.DestroyImmediate(texture);
        }

        public void Dispose() {
            if (RoomAtlas != null) {
                if (Application.isPlaying) UnityEngine.Object.Destroy(RoomAtlas);
                else UnityEngine.Object.DestroyImmediate(RoomAtlas);
            }
            ReleaseRoomTexture(RoomLighting);
            ReleaseRoomTexture(PreviousRoomLighting);
            if (PreviousAtlas != null) {
                foreach (RenderTexture texture in PreviousAtlas) ReleaseRoomTexture(texture);
            }
            foreach (GraphicsBuffer buffer in _buffers) {
                buffer.Release();
            }
            _buffers.Clear();
            ReleaseRoomTexture(DebugTexture);
            if (LightTexture != null) {
                LightTexture.Release();
                if (Application.isPlaying) {
                    UnityEngine.Object.Destroy(LightTexture);
                } else {
                    UnityEngine.Object.DestroyImmediate(LightTexture);
                }
            }
            foreach (RenderTexture flicker in FlickerTextures ?? Array.Empty<RenderTexture>()) {
                if (flicker == null) {
                    continue;
                }
                flicker.Release();
                if (Application.isPlaying) {
                    UnityEngine.Object.Destroy(flicker);
                } else {
                    UnityEngine.Object.DestroyImmediate(flicker);
                }
            }
            if (AoTexture != null) {
                if (Application.isPlaying) {
                    UnityEngine.Object.Destroy(AoTexture);
                } else {
                    UnityEngine.Object.DestroyImmediate(AoTexture);
                }
                AoTexture = null;
            }
        }

        static class Ids {
            public static readonly int RecordPlace = Shader.PropertyToID("_RecordPlace");
            public static readonly int RecordAlbedo = Shader.PropertyToID("_RecordAlbedo");
            public static readonly int RecordEmission = Shader.PropertyToID("_RecordEmission");
            public static readonly int RecordParent = Shader.PropertyToID("_RecordParent");
            public static readonly int RecordCount = Shader.PropertyToID("_RecordCount");
            public static readonly int TexelPixels = Shader.PropertyToID("_TexelPixels");
            public static readonly int TexelSampleCount = Shader.PropertyToID("_TexelSampleCount");
            public static readonly int SamplePositions = Shader.PropertyToID("_SamplePositions");
            public static readonly int SampleNormals = Shader.PropertyToID("_SampleNormals");
            public static readonly int TexelCount = Shader.PropertyToID("_TexelCount");
            public static readonly int RecordRanges = Shader.PropertyToID("_RecordRanges");
            public static readonly int RecordMembers = Shader.PropertyToID("_RecordMembers");
            public static readonly int Lists = Shader.PropertyToID("_Lists");
            public static readonly int ListsRead = Shader.PropertyToID("_ListsRead");
            public static readonly int ListCounts = Shader.PropertyToID("_ListCounts");
            public static readonly int RecordCell = Shader.PropertyToID("_RecordCell");
            public static readonly int LayerWanting = Shader.PropertyToID("_LayerWanting");
            public static readonly int LevelCount = Shader.PropertyToID("_LevelCount");
            public static readonly int MoveSolveLevels = Shader.PropertyToID("_MoveSolveLevels");
            public static readonly int LimitedLayers = Shader.PropertyToID("_LimitedLayers");
            public static readonly int HeldLayers = Shader.PropertyToID("_HeldLayers");
            public static readonly int HeldReadyRays = Shader.PropertyToID("_HeldReadyRays");
            public static readonly int CellRank = Shader.PropertyToID("_CellRank");
            public static readonly int CellNeededPrev = Shader.PropertyToID("_CellNeededPrev");
            public static readonly int CellNeeded = Shader.PropertyToID("_CellNeeded");
            public static readonly int LevelPending = Shader.PropertyToID("_LevelPending");
            public static readonly int LevelPublished = Shader.PropertyToID("_LevelPublished");
            public static readonly int LevelPublishedRead = Shader.PropertyToID("_LevelPublishedRead");
            public static readonly int Arguments = Shader.PropertyToID("_Arguments");
            public static readonly int ListOffset = Shader.PropertyToID("_ListOffset");
            public static readonly int Budget = Shader.PropertyToID("_Budget");
            public static readonly int RaysToConverge = Shader.PropertyToID("_RaysToConverge");
            public static readonly int WaitForParents = Shader.PropertyToID("_WaitForParents");
            public static readonly int BounceRays = Shader.PropertyToID("_BounceRays");
            public static readonly int CutRays = Shader.PropertyToID("_CutRays");
            public static readonly int FadeInNoise = Shader.PropertyToID("_FadeInNoise");
            public static readonly int Denoise = Shader.PropertyToID("_Denoise");
            public static readonly int FadeInRays = Shader.PropertyToID("_FadeInRays");
            public static readonly int SamplesRead = Shader.PropertyToID("_SamplesRead");
            public static readonly int Fade = Shader.PropertyToID("_Fade");
            public static readonly int FadeRead = Shader.PropertyToID("_FadeRead");
            public static readonly int TexelCells = Shader.PropertyToID("_TexelCells");
            public static readonly int RecordNeighbours = Shader.PropertyToID("_RecordNeighbours");
            public static readonly int TriangleChart = Shader.PropertyToID("_TriangleChart");
            public static readonly int TriangleGrid = Shader.PropertyToID("_TriangleGrid");
            public static readonly int Charts = Shader.PropertyToID("_Charts");
            public static readonly int ProbePositions = Shader.PropertyToID("_ProbePositions");
            public static readonly int ProbeSH = Shader.PropertyToID("_ProbeSH");
            public static readonly int ProbeSHRead = Shader.PropertyToID("_ProbeSHRead");
            public static readonly int ProbeSamples = Shader.PropertyToID("_ProbeSamples");
            public static readonly int ProbeGrid = Shader.PropertyToID("_ProbeGrid");
            public static readonly int ProbeOrigin = Shader.PropertyToID("_ProbeOrigin");
            public static readonly int ProbeDims = Shader.PropertyToID("_ProbeDims");
            public static readonly int ProbeCount = Shader.PropertyToID("_ProbeCount");
            public static readonly int ProbeFirst = Shader.PropertyToID("_ProbeFirst");
            public static readonly int ReaderCentres = Shader.PropertyToID("_ReaderCentres");
            public static readonly int ReaderSH = Shader.PropertyToID("_ReaderSH");
            public static readonly int ReaderCount = Shader.PropertyToID("_ReaderCount");
            public static readonly int Blocks = Shader.PropertyToID("_Blocks");
            public static readonly int TileTexels = Shader.PropertyToID("_TileTexels");
            public static readonly int Direct = Shader.PropertyToID("_Direct");
            public static readonly int DirectRead = Shader.PropertyToID("_DirectRead");
            public static readonly int Incoming = Shader.PropertyToID("_Incoming");
            public static readonly int IncomingRead = Shader.PropertyToID("_IncomingRead");
            public static readonly int Samples = Shader.PropertyToID("_Samples");
            public static readonly int Outgoing = Shader.PropertyToID("_Outgoing");
            public static readonly int OutgoingRead = Shader.PropertyToID("_OutgoingRead");
            public static readonly int Padding = Shader.PropertyToID("_Padding");
            public static readonly int PaddingCount = Shader.PropertyToID("_PaddingCount");
            public static readonly int Refined = Shader.PropertyToID("_Refined");
            public static readonly int RefinedCount = Shader.PropertyToID("_RefinedCount");
            public static readonly int Shown = Shader.PropertyToID("_Shown");
            public static readonly int ShownRead = Shader.PropertyToID("_ShownRead");
            public static readonly int Light = Shader.PropertyToID("_Light");
            public static readonly int FlickerLight0 = Shader.PropertyToID("_FlickerLight0");
            public static readonly int FlickerLight1 = Shader.PropertyToID("_FlickerLight1");
            public static readonly int FlickerLayer0 = Shader.PropertyToID("_FlickerLayer0");
            public static readonly int FlickerLayer1 = Shader.PropertyToID("_FlickerLayer1");
            public static readonly int Lights = Shader.PropertyToID("_Lights");
            public static readonly int Multipliers = Shader.PropertyToID("_Multipliers");
            public static readonly int DirectLayers = Shader.PropertyToID("_DirectLayers");
            public static readonly int TraceLayers = Shader.PropertyToID("_TraceLayers");
            public static readonly int ClearLayers = Shader.PropertyToID("_ClearLayers");
            public static readonly int DoorResetLayers = Shader.PropertyToID("_DoorResetLayers");
            public static readonly int DoorResetCells = Shader.PropertyToID("_DoorResetCells");
            public static readonly int DoorCells = Shader.PropertyToID("_DoorCells");
            public static readonly int CutLayers = Shader.PropertyToID("_CutLayers");
            public static readonly int RegatherLayers = Shader.PropertyToID("_RegatherLayers");
            public static readonly int HitCache = Shader.PropertyToID("_HitCache");
            public static readonly int HitCacheRead = Shader.PropertyToID("_HitCacheRead");
            public static readonly int OutgoingPrev = Shader.PropertyToID("_OutgoingPrev");
            public static readonly int OutgoingOther = Shader.PropertyToID("_OutgoingOther");
            public static readonly int Frame = Shader.PropertyToID("_Frame");
            public static readonly int View = Shader.PropertyToID("_View");
            public static readonly int DebugLayers = Shader.PropertyToID("_DebugLayers");
#if UNITY_EDITOR
            public static readonly int RoomDisplayLayers = Shader.PropertyToID("_RoomDisplayLayers");
            public static readonly int RoomDisplayLevelBits = Shader.PropertyToID("_RoomDisplayLevelBits");
#endif
            public static readonly int Level = Shader.PropertyToID("_Level");
            public static readonly int BvhNodes = Shader.PropertyToID("_TracedGiBvhNodes");
            public static readonly int BvhTriangles = Shader.PropertyToID("_TracedGiBvhTriangles");
            public static readonly int BvhNodeCount = Shader.PropertyToID("_TracedGiBvhNodeCount");
            public static readonly int CellNodes = Shader.PropertyToID("_TracedGiCellNodes");
            public static readonly int CellCount = Shader.PropertyToID("_TracedGiCellCount");
            public static readonly int TexelCell = Shader.PropertyToID("_TexelCell");
        }
    }

    internal enum TracedGiLightDisplay {
        Exposed,
        FalseColor,
    }

    /// <summary>Debug display for static surface GI receivers.</summary>
    public enum TracedGiView {
        /// <summary>Normal material shading with traced GI.</summary>
        Off = 0,
        /// <summary>Each texel's albedo at the chosen level, area-averaged over its island, as if it were the light.</summary>
        Albedo = 1,
        /// <summary>A colour per record at the chosen level: the texels each coarse record, and so each island, holds.</summary>
        Records = 2,
        /// <summary>Traced indirect light from the surface atlas, displayed without material shading.</summary>
        Light = 3,
        /// <summary>Fraction of the ray target reached by the least sampled live layer of each record.</summary>
        Convergence = 4,
        /// <summary>Split-off record islands, refined atlas pixels and room-filter boundaries.</summary>
        ExtraPatches = 5,
    }
}
