using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.BakedGi.Editor {
    /// <summary>
    /// Bakes the shadow masks (Docs/baked-gi/design.md, Shadow masks): per block of the light texture, how much of up to four
    /// lamps each of its mask texels sees, again with doors shut where they change it, and per lamp and room how much of the
    /// room sees the lamp. <see cref="Step"/> traces a batch at a time; <see cref="Write"/> puts the result in the bake.
    /// </summary>
    sealed class BakedGiMaskBaker : IDisposable {
        const int Side = BakedGiBake.BlockSide * BakedGiBake.MaskScale;
        const int Tile = BakedGiBake.MaskTileSide;
        const int TileTexels = Tile * Tile; // as TEXELS_PER_JOB in BakedGiMask.compute
        const int Channels = BakedGiBake.MaskChannels;
        const ushort DontCare = 256;
        const int JobsPerBatch = 48;
        // A switch changes a tile when some texel's visibility differs by more than this between its two states.
        const int DependencyThreshold = 2;

        // A tile under one lamp with some doors shut.
        struct Job {
            public int Block;
            public int Lamp;
            public int[] Closed;
        }


        sealed class Block {
            public int Index;
            public Bounds Bounds;
            /// <summary>The lamps it keeps, up to four, ascending.</summary>
            public int[] Lamps = Array.Empty<int>();
            public readonly List<int> Follows = new List<int>();
        }

        enum Stage { Open, OneShut, Combinations, Done }

        readonly BakedGiData _data;
        readonly BakedGiPlacement[] _lamps;
        readonly float[] _brightness;
        readonly int[] _lampLights;
        readonly Bounds[] _slabs;
        readonly Func<BakedGiRuntime> _runtime;
        readonly BakedGiBakeCache _cache;
        readonly byte[][] _lampKeys;
        readonly BakedGiBakeTimes _times;
        readonly ComputeShader _compute;
        readonly int _kernel;
        readonly int[] _pixelRooms;
        readonly int _maskWidth, _blocksWide;
        // Per block of the light texture that a surface covers: per mask texel of it, the triangle there, or -1.
        readonly Dictionary<int, int[]> _triangles = new Dictionary<int, int[]>();
        readonly Dictionary<int, Block> _blocks = new Dictionary<int, Block>();
        readonly Dictionary<(int block, int lamp, string closed), BakedGiMaskSeen> _seen = new Dictionary<(int, int, string), BakedGiMaskSeen>();
        readonly Queue<Job> _jobs = new Queue<Job>();
        readonly Vector4[] _points = new Vector4[JobsPerBatch * TileTexels];
        readonly Vector4[] _normals = new Vector4[JobsPerBatch * TileTexels];
        readonly int[] _rooms = new int[JobsPerBatch * TileTexels];
        readonly Vector4[] _lampData = new Vector4[JobsPerBatch * 3];
        readonly uint[] _result = new uint[JobsPerBatch * TileTexels];
        readonly GraphicsBuffer _pointBuffer, _normalBuffer, _lampBuffer, _resultBuffer;
        Stage _stage;
        // Which surfaces the masks cover and what to trace first: seconds of CPU work, done on another thread.
        Task _preparing;
        internal Task Working => _preparing;
        double _rasterSeconds, _planSeconds;
        volatile bool _disposed;
        int _planned, _done;

        /// <summary>The blocks that more than four lamps reach: the dimmest of those are left dark there.</summary>
        public int CrowdedBlocks { get; private set; }
        public float Progress => _preparing != null ? 0f : _stage == Stage.Done ? 1f : _done / (float)Mathf.Max(1, _planned);
        /// <summary>Tiles traced, and taken from the last bake.</summary>
        public int Traced => _done;
        public int Reused { get; private set; }

        /// <summary>
        /// <paramref name="lights"/> are the bake's lights; its point and spot lamps get masks. <paramref name="runtime"/> holds
        /// the geometry the rays are traced against, and <paramref name="pixelRooms"/> the room of each light texture pixel.
        /// </summary>
        public BakedGiMaskBaker(BakedGiData data, Light[] lights, BakedGiSwitch[] switches, Func<BakedGiRuntime> runtime, int[] pixelRooms,
                BakedGiBakeTimes times, BakedGiBakeCache cache = null) {
            _cache = cache;
            _times = times;
            _data = data;
            _runtime = runtime;
            _pixelRooms = pixelRooms;
            _slabs = switches.Select(s => s != null ? s.ClosedSlab() : new Bounds(Vector3.positiveInfinity, Vector3.zero)).ToArray();
            _lampLights = Enumerable.Range(0, lights.Length)
                .Where(i => lights[i].type == LightType.Point || lights[i].type == LightType.Spot).ToArray();
            _lamps = _lampLights.Select(i => BakedGiPlacement.Of(lights[i])).ToArray();
            _brightness = _lampLights.Select(i => Mathf.Max(1e-3f, lights[i].intensity * lights[i].color.maxColorComponent)).ToArray();
            _lampKeys = _lamps.Select(LampKey).ToArray();
            if (_lamps.Length >= ushort.MaxValue) {
                throw new InvalidOperationException($"{_lamps.Length} lamps: the shadow masks number them in 16 bits.");
            }
            _compute = Resources.Load<ComputeShader>("BakedGi/BakedGiMask");
            _kernel = _compute.FindKernel("Trace");
            _blocksWide = (data.AtlasWidth + BakedGiBake.BlockSide - 1) / BakedGiBake.BlockSide;
            _maskWidth = data.AtlasWidth * BakedGiBake.MaskScale;
            _pointBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _points.Length, 16);
            _normalBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _normals.Length, 16);
            _lampBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _lampData.Length, 16);
            _resultBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _result.Length, 4);
            if (_lamps.Length > 0) {
                _preparing = Task.Run(Prepare);
            } else {
                _stage = Stage.Done;
            }
        }

        void Prepare() {
            var time = Stopwatch.StartNew();
            if (_cache?.Shape != null) {
                foreach (KeyValuePair<int, int[]> block in _cache.Shape.Triangles) {
                    _triangles[block.Key] = block.Value;
                }
            } else {
                Rasterise();
            }
            _rasterSeconds = time.Elapsed.TotalSeconds;
            PlanOpen();
            _planSeconds = time.Elapsed.TotalSeconds - _rasterSeconds;
        }

        /// <summary>A lamp by where and how it shines.</summary>
        internal static byte[] LampKey(BakedGiPlacement lamp) {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream)) {
                writer.Write((int)lamp.Type);
                foreach (float value in new[] { lamp.Position.x, lamp.Position.y, lamp.Position.z, lamp.Forward.x, lamp.Forward.y,
                        lamp.Forward.z, lamp.Range, lamp.SpotAngle }) {
                    writer.Write(value);
                }
            }
            return stream.ToArray();
        }

        ulong TileKey(int block, int lamp, int[] closed) => BakedGiBakeCache.Key(writer => {
            writer.Write(block);
            writer.Write(_lampKeys[lamp]);
            foreach (Bounds slab in closed.Select(s => _slabs[s]).OrderBy(b => b.center.x).ThenBy(b => b.center.y).ThenBy(b => b.center.z)) {
                foreach (Vector3 value in new[] { slab.center, slab.extents }) {
                    writer.Write(value.x);
                    writer.Write(value.y);
                    writer.Write(value.z);
                }
            }
        });

        public void Dispose() {
            _disposed = true;
            _pointBuffer.Dispose();
            _normalBuffer.Dispose();
            _lampBuffer.Dispose();
            _resultBuffer.Dispose();
        }

        // Which triangle covers each mask texel: the receivers' triangles in the light texture's atlas, MaskScale times finer.
        void Rasterise() {
            for (int t = 0; t < _data.TriangleChart.Length && !_disposed; t++) {
                int c = _data.TriangleChart[t];
                if (c < 0) {
                    continue;
                }
                Vector2 a = MaskPoint(c, _data.TriangleGrid[t * 3]), b = MaskPoint(c, _data.TriangleGrid[t * 3 + 1]),
                    d = MaskPoint(c, _data.TriangleGrid[t * 3 + 2]);
                float area = (b.x - a.x) * (d.y - a.y) - (d.x - a.x) * (b.y - a.y);
                if (Mathf.Abs(area) < 1e-6f) {
                    continue;
                }
                int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, b.x, d.x))), x1 = Mathf.Min(_maskWidth - 1, Mathf.FloorToInt(Mathf.Max(a.x, b.x, d.x)));
                int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, b.y, d.y))), y1 = Mathf.Min(_data.AtlasHeight * BakedGiBake.MaskScale - 1, Mathf.FloorToInt(Mathf.Max(a.y, b.y, d.y)));
                for (int y = y0; y <= y1; y++) {
                    for (int x = x0; x <= x1; x++) {
                        (float wb, float wc) = Weights(new Vector2(x + 0.5f, y + 0.5f), a, b, d, area);
                        if (wb < -1e-4f || wc < -1e-4f || wb + wc > 1.0001f) {
                            continue;
                        }
                        int block = y / Side * _blocksWide + x / Side;
                        if (!_triangles.TryGetValue(block, out int[] texels)) {
                            _triangles[block] = texels = Enumerable.Repeat(-1, Side * Side).ToArray();
                        }
                        ref int texel = ref texels[y % Side * Side + x % Side];
                        if (texel < 0) {
                            texel = t;
                        }
                    }
                }
            }
        }

        Vector2 MaskPoint(int chart, Vector2 grid) {
            BakedGiData.Chart c = _data.Charts[chart];
            return new Vector2(c.AtlasX + grid.x * c.ScaleX, c.AtlasY + grid.y * c.ScaleY) * BakedGiBake.MaskScale;
        }

        static (float, float) Weights(Vector2 p, Vector2 a, Vector2 b, Vector2 c, float area) =>
            (((p.x - a.x) * (c.y - a.y) - (c.x - a.x) * (p.y - a.y)) / area,
                ((b.x - a.x) * (p.y - a.y) - (p.x - a.x) * (b.y - a.y)) / area);

        // The surface at a mask texel of the atlas, if a triangle covers it.
        bool Surface(int x, int y, out Vector3 position, out Vector3 normal) {
            position = normal = default;
            if (x < 0 || y < 0 || x >= _maskWidth || !_triangles.TryGetValue(y / Side * _blocksWide + x / Side, out int[] texels)) {
                return false;
            }
            int t = texels[y % Side * Side + x % Side];
            if (t < 0) {
                return false;
            }
            int c = _data.TriangleChart[t];
            Vector2 a = MaskPoint(c, _data.TriangleGrid[t * 3]), b = MaskPoint(c, _data.TriangleGrid[t * 3 + 1]),
                d = MaskPoint(c, _data.TriangleGrid[t * 3 + 2]);
            (float wb, float wc) = Weights(new Vector2(x + 0.5f, y + 0.5f), a, b, d, (b.x - a.x) * (d.y - a.y) - (d.x - a.x) * (b.y - a.y));
            Vector3 v0 = _data.BvhTriangles[t * 3], e1 = _data.BvhTriangles[t * 3 + 1], e2 = _data.BvhTriangles[t * 3 + 2];
            position = v0 + e1 * wb + e2 * wc;
            normal = Vector3.Cross(e1, e2).normalized;
            return true;
        }

        // Every covered block under every lamp whose range reaches it, with the doors open.
        void PlanOpen() {
            var shape = _cache?.Shape ?? new BakedGiBakeCache.MaskShape { Triangles = _triangles };
            foreach (int index in _triangles.Keys.OrderBy(k => k)) {
                if (_disposed) {
                    return;
                }
                var block = new Block { Index = index };
                if (!shape.Bounds.TryGetValue(index, out Bounds bounds)) {
                    bool first = true;
                    int x0 = index % _blocksWide * Side, y0 = index / _blocksWide * Side;
                    for (int i = 0; i < Side * Side; i++) {
                        if (Surface(x0 + i % Side, y0 + i / Side, out Vector3 position, out _)) {
                            if (first) {
                                bounds = new Bounds(position, Vector3.zero);
                                first = false;
                            } else {
                                bounds.Encapsulate(position);
                            }
                        }
                    }
                    shape.Bounds[index] = bounds;
                }
                block.Bounds = bounds;
                _blocks[index] = block;
                for (int lamp = 0; lamp < _lamps.Length; lamp++) {
                    float range = _lamps[lamp].Range;
                    if (block.Bounds.SqrDistance(_lamps[lamp].Position) < range * range) {
                        Plan(index, lamp, Array.Empty<int>());
                    }
                }
            }
            if (_cache != null) {
                _cache.Shape = shape;
                _cache.Lamps = new HashSet<ulong>(_lampKeys.Select(k => BakedGiBake.Hash(k)));
            }
            if (_blocks.Count == 0) {
                _stage = Stage.Done;
            }
        }

        void Plan(int block, int lamp, int[] closed) {
            var key = (block, lamp, string.Join(",", closed));
            if (_seen.ContainsKey(key)) {
                return;
            }
            if (_cache != null && _cache.TryMask(TileKey(block, lamp, closed), out BakedGiMaskSeen kept)) {
                _seen[key] = kept;
                Reused++;
                return;
            }
            _seen[key] = null;
            _jobs.Enqueue(new Job { Block = block, Lamp = lamp, Closed = closed });
            _planned++;
        }

        // The lamps each block keeps, then each door shut alone for the blocks and lamps with it between them.
        void PlanOneShut() {
            foreach (Block block in _blocks.Values) {
                var seen = new List<(int lamp, float score)>();
                for (int lamp = 0; lamp < _lamps.Length; lamp++) {
                    if (_seen.TryGetValue((block.Index, lamp, ""), out BakedGiMaskSeen found) && found.Any) {
                        seen.Add((lamp, found.Score * _brightness[lamp]));
                    }
                }
                if (seen.Count > Channels) {
                    CrowdedBlocks++;
                }
                block.Lamps = seen.OrderByDescending(s => s.score).Take(Channels).Select(s => s.lamp).OrderBy(l => l).ToArray();
                foreach (int lamp in block.Lamps) {
                    for (int s = 0; s < _slabs.Length; s++) {
                        if (Between(block, lamp, s)) {
                            Plan(block.Index, lamp, new[] { s });
                        }
                    }
                }
            }
        }

        // Whether a door's slab can lie between a block and a lamp.
        bool Between(Block block, int lamp, int s) {
            Bounds reach = block.Bounds;
            reach.Encapsulate(_lamps[lamp].Position);
            return reach.Intersects(_slabs[s]);
        }

        void PlanCombinations() {
            foreach (Block block in _blocks.Values) {
                for (int s = 0; s < _slabs.Length; s++) {
                    foreach (int lamp in block.Lamps) {
                        if (_seen.TryGetValue((block.Index, lamp, s.ToString()), out BakedGiMaskSeen shut)
                            && Differs(_seen[(block.Index, lamp, "")].Texels, shut.Texels)) {
                            block.Follows.Add(s);
                            break;
                        }
                    }
                }
                for (int v = 0; v < 1 << block.Follows.Count; v++) {
                    int[] closed = Closed(block.Follows, v);
                    if (closed.Length < 2) {
                        continue;
                    }
                    foreach (int lamp in block.Lamps) {
                        Plan(block.Index, lamp, closed);
                    }
                }
            }
        }

        static bool Differs(ushort[] open, ushort[] shut) {
            for (int i = 0; i < open.Length; i++) {
                if (open[i] != DontCare && shut[i] != DontCare && Mathf.Abs(open[i] - shut[i]) > DependencyThreshold) {
                    return true;
                }
            }
            return false;
        }

        // The switches shut in a variant: bit k of the variant is the k-th switch followed, 1 open.
        static int[] Closed(List<int> follows, int variant) => follows.Where((_, k) => (variant & (1 << k)) == 0).ToArray();

        /// <summary>Traces a batch; true once everything is traced.</summary>
        public bool Step() {
            if (_preparing != null) {
                if (!BakedGiBaker.Finished(_preparing)) {
                    return false;
                }
                _preparing = null;
                _times.Add("mask raster", _rasterSeconds);
                _times.Add("mask plan", _planSeconds);
            }
            while (_jobs.Count == 0 && _stage != Stage.Done) {
                using var planning = _times.Measure("mask plan");
                if (++_stage == Stage.OneShut) {
                    PlanOneShut();
                } else if (_stage == Stage.Combinations) {
                    PlanCombinations();
                }
            }
            if (_stage == Stage.Done) {
                return true;
            }
            // A batch holds jobs with the same doors shut: the slabs are the batch's.
            var batch = new List<Job>(JobsPerBatch);
            string closed = string.Join(",", _jobs.Peek().Closed);
            while (batch.Count < JobsPerBatch && _jobs.Count > 0 && string.Join(",", _jobs.Peek().Closed) == closed) {
                batch.Add(_jobs.Dequeue());
            }
            Trace(batch, closed);
            _done += batch.Count;
            return false;
        }

        void Trace(List<Job> batch, string closed) {
            using var scoring = _times.Measure("mask score");
            var preparing = _times.Measure("mask prepare");
            for (int j = 0; j < batch.Count; j++) {
                Job job = batch[j];
                int x0 = job.Block % _blocksWide * Side - 1, y0 = job.Block / _blocksWide * Side - 1;
                for (int i = 0; i < TileTexels; i++) {
                    int x = x0 + i % Tile, y = y0 + i / Tile, at = j * TileTexels + i;
                    if (Surface(x, y, out Vector3 position, out Vector3 normal)) {
                        _points[at] = new Vector4(position.x, position.y, position.z, 1f);
                        _normals[at] = normal;
                        // The tile's border is a neighbour's: it counts there.
                        bool own = i % Tile > 0 && i % Tile < Tile - 1 && i / Tile > 0 && i / Tile < Tile - 1;
                        _rooms[at] = own ? _pixelRooms[y / BakedGiBake.MaskScale * _data.AtlasWidth + x / BakedGiBake.MaskScale] : -1;
                    } else {
                        _points[at] = Vector4.zero;
                        _rooms[at] = -1;
                    }
                }
                BakedGiPlacement lamp = _lamps[job.Lamp];
                float cone = lamp.Type == LightType.Spot ? Mathf.Cos(Mathf.Deg2Rad * lamp.SpotAngle * 0.5f) : -2f;
                _lampData[j * 3] = new Vector4(lamp.Position.x, lamp.Position.y, lamp.Position.z, lamp.Range);
                _lampData[j * 3 + 1] = new Vector4(lamp.Forward.x, lamp.Forward.y, lamp.Forward.z, cone);
            }
            preparing.Dispose();
            var tracing = _times.Measure("mask trace submit");
            int texels = batch.Count * TileTexels;
            BakedGiRuntime runtime = _runtime();
            runtime.SetSlabs(batch[0].Closed.Select(s => _slabs[s]).ToArray());
            _pointBuffer.SetData(_points, 0, 0, texels);
            _normalBuffer.SetData(_normals, 0, 0, texels);
            _lampBuffer.SetData(_lampData);
            var commands = new CommandBuffer { name = "Baked GI shadow masks" };
            runtime.BindTrace(commands, _compute, _kernel);
            commands.SetComputeBufferParam(_compute, _kernel, "_Points", _pointBuffer);
            commands.SetComputeBufferParam(_compute, _kernel, "_Normals", _normalBuffer);
            commands.SetComputeBufferParam(_compute, _kernel, "_Lamps", _lampBuffer);
            commands.SetComputeBufferParam(_compute, _kernel, "_Visibility", _resultBuffer);
            commands.SetComputeIntParam(_compute, "_TexelCount", texels);
            commands.DispatchCompute(_compute, _kernel, (texels + 63) / 64, 1, 1);
            Graphics.ExecuteCommandBuffer(commands);
            commands.Release();
            tracing.Dispose();
            using (_times.Measure("readback wait")) {
                _resultBuffer.GetData(_result, 0, 0, texels);
            }
            _times.ReadBytes += texels * 4L;

            var rooms = new Dictionary<int, (int sum, int count)>();
            for (int j = 0; j < batch.Count; j++) {
                Job job = batch[j];
                var seen = new BakedGiMaskSeen { Texels = new ushort[TileTexels] };
                rooms.Clear();
                BakedGiPlacement lamp = _lamps[job.Lamp];
                for (int i = 0; i < TileTexels; i++) {
                    int at = j * TileTexels + i;
                    ushort value = (ushort)_result[at];
                    seen.Texels[i] = value;
                    if (value == DontCare || _rooms[at] < 0) {
                        continue;
                    }
                    rooms.TryGetValue(_rooms[at], out (int sum, int count) room);
                    rooms[_rooms[at]] = (room.sum + value, room.count + 1);
                    if (value > 0) {
                        seen.Any = true;
                        float squared = ((Vector3)_points[at] - lamp.Position).sqrMagnitude;
                        seen.Score += value / Mathf.Max(0.25f, squared);
                    }
                }
                seen.Rooms = rooms.Select(r => (r.Key, r.Value.sum, r.Value.count)).ToArray();
                _seen[(job.Block, job.Lamp, closed)] = seen;
                _cache?.Add(TileKey(job.Block, job.Lamp, job.Closed), seen);
            }
        }

        // A tile under a lamp with these doors shut: of the block's own doors, as the others do not change it.
        BakedGiMaskSeen Under(Block block, int lamp, int[] closed) {
            string key = string.Join(",", closed.Where(block.Follows.Contains).OrderBy(s => s));
            return _seen.TryGetValue((block.Index, lamp, key), out BakedGiMaskSeen seen) && seen != null ? seen : _seen[(block.Index, lamp, "")];
        }

        /// <summary>Puts the masks in the bake.</summary>
        public void Write(BakedGiBake bake) {
            bake.MaskLamps = _lampLights;
            var masks = new List<BakedGiBake.MaskBlock>();
            foreach (Block block in _blocks.Values.OrderBy(b => b.Index)) {
                if (block.Lamps.Length == 0) {
                    continue; // no lamp is seen from it: the shader reads none there
                }
                var mask = new BakedGiBake.MaskBlock { Block = block.Index };
                for (int k = 0; k < block.Lamps.Length; k++) {
                    mask.Lamps[k] = (ushort)(block.Lamps[k] + 1);
                }
                var variants = new BakedGiMaskSeen[1 << block.Follows.Count][];
                for (int v = 0; v < variants.Length; v++) {
                    int[] closed = Closed(block.Follows, v);
                    variants[v] = block.Lamps.Select(lamp => Under(block, lamp, closed)).ToArray();
                }
                bool flat = true;
                uint constant = 0u;
                for (int k = 0; k < block.Lamps.Length && flat; k++) {
                    int value = -1;
                    foreach (BakedGiMaskSeen[] variant in variants) {
                        foreach (ushort texel in variant[k].Texels) {
                            if (texel == DontCare) {
                                continue;
                            }
                            if (value < 0) {
                                value = texel;
                            } else if (value != texel) {
                                flat = false;
                            }
                        }
                    }
                    constant |= (uint)Mathf.Max(0, value) << (k * 8);
                }
                if (flat) {
                    mask.Constant = constant;
                } else {
                    mask.Switches = block.Follows.ToArray();
                    mask.Tiles = variants.Select(variant => {
                        var tile = new byte[TileTexels * Channels];
                        for (int k = 0; k < variant.Length; k++) {
                            byte[] filled = Fill(variant[k].Texels);
                            for (int i = 0; i < TileTexels; i++) {
                                tile[i * Channels + k] = filled[i];
                            }
                        }
                        return tile;
                    }).ToArray();
                }
                masks.Add(mask);
            }
            bake.MaskBlocks = masks.ToArray();
            bake.MaskRooms = Rooms();
        }

        // Texels no surface holds, or that lie inside something, take the darkest of their neighbours that do, a few steps
        // out: a bilinear fetch beside them then blends towards shadow, never towards light.
        static byte[] Fill(ushort[] texels) {
            var values = (ushort[])texels.Clone();
            for (int step = 0; step < 4; step++) {
                var next = (ushort[])values.Clone();
                for (int i = 0; i < TileTexels; i++) {
                    if (values[i] != DontCare) {
                        continue;
                    }
                    int x = i % Tile, y = i / Tile;
                    ushort darkest = DontCare;
                    for (int ny = Mathf.Max(0, y - 1); ny <= Mathf.Min(Tile - 1, y + 1); ny++) {
                        for (int nx = Mathf.Max(0, x - 1); nx <= Mathf.Min(Tile - 1, x + 1); nx++) {
                            ushort value = values[ny * Tile + nx];
                            if (value < darkest) {
                                darkest = value;
                            }
                        }
                    }
                    next[i] = darkest;
                }
                values = next;
            }
            return values.Select(v => v == DontCare ? (byte)0 : (byte)v).ToArray();
        }

        // Per lamp and room, how much of the room sees it, for the objects that have no texels: twice the share of the
        // surfaces facing it that see it, at most all, so that its own room's objects are lit in full and a room that only
        // glimpses it through an opening barely is.
        BakedGiBake.MaskRoom[] Rooms() {
            var blocks = new Dictionary<(int lamp, int room), List<Block>>();
            foreach (Block block in _blocks.Values) {
                for (int lamp = 0; lamp < _lamps.Length; lamp++) {
                    if (!_seen.TryGetValue((block.Index, lamp, ""), out BakedGiMaskSeen seen)) {
                        continue;
                    }
                    foreach ((int room, int _, int _) in seen.Rooms) {
                        if (!blocks.TryGetValue((lamp, room), out List<Block> list)) {
                            blocks[(lamp, room)] = list = new List<Block>();
                        }
                        list.Add(block);
                    }
                }
            }
            var rooms = new List<BakedGiBake.MaskRoom>();
            foreach (KeyValuePair<(int lamp, int room), List<Block>> entry in blocks.OrderBy(b => b.Key)) {
                (int lamp, int room) = entry.Key;
                byte Value(int[] closed) {
                    long sum = 0, count = 0;
                    foreach (Block block in entry.Value) {
                        foreach ((int r, int s, int c) in Under(block, lamp, closed).Rooms) {
                            if (r == room) {
                                sum += s;
                                count += c;
                            }
                        }
                    }
                    return count == 0 ? (byte)0 : (byte)Math.Min(255L, 2 * sum / count);
                }
                byte open = Value(Array.Empty<int>());
                List<int> follows = entry.Value.SelectMany(b => b.Follows).Distinct().OrderBy(s => s)
                    .Where(s => Mathf.Abs(Value(new[] { s }) - open) > DependencyThreshold).ToList();
                var values = new byte[1 << follows.Count];
                for (int v = 0; v < values.Length; v++) {
                    values[v] = Value(Closed(follows, v));
                }
                if (values.Any(v => v > 0)) {
                    rooms.Add(new BakedGiBake.MaskRoom { Lamp = lamp, Room = room, Switches = follows.ToArray(), Values = values });
                }
            }
            return rooms.ToArray();
        }
    }
}
