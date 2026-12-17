using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// The GPU side of a volume (Docs/texel-linked-realtime-gi/design.md, Layers and The update): the baked data in buffers;
    /// the light as layers, each kept per room in one store; up to <see cref="WorkingSets"/> layers worked on at once, a
    /// bounce an update until they settle; and the light texture composed from the layers times their multipliers, only in
    /// the rooms whose light changed. Knows nothing about scenes, so tests can drive it with data built by hand.
    /// </summary>
    [AutoStaticsCleanup]
    sealed partial class TexelLinkedGiRuntime : IDisposable {
        /// <summary>The most storage buffers one of the compute passes uses (compose). WebGPU guarantees only 8.</summary>
        public const int StorageBuffers = 8;
        /// <summary>Layers worked on at once (Docs/texel-linked-realtime-gi/design.md, Layers: memory); others wait their turn.</summary>
        public const int WorkingSets = 4;
        /// <summary>Bounces a layer is worked on after it changes, until the scheduler measures when it settles.</summary>
        public const int DefaultSettleBounces = 64;
        /// <summary>A layer is kept in the rooms where it gives at least this share of its brightest light.</summary>
        public const float KeepShare = 1f / 2000f;

        public const string ComputeResourcePath = "TexelLinkedGi/TexelLinkedGiUpdate";
        public const string InjectSampleName = "TexelLinkedGi.Inject";
        public const string GatherSampleName = "TexelLinkedGi.Gather";
        public const string ComposeSampleName = "TexelLinkedGi.Compose";
        const int GroupSize = 64;
        const int NoGroup = 0xFFFF;

        static CustomSampler s_injectSampler;
        static CustomSampler s_gatherSampler;
        static CustomSampler s_composeSampler;

        readonly ComputeShader _compute;
        readonly int _outgoingKernel;
        readonly int _levelKernel;
        readonly int _gatherKernel;
        readonly int _composeKernel;
        readonly int _paddingKernel;
        readonly int _clearStoreKernel;
        readonly int _copyStoreKernel;
        readonly int _roomMaxKernel;
        readonly int[] _levelFirst;
        readonly List<GraphicsBuffer> _buffers = new List<GraphicsBuffer>();
        readonly GraphicsBuffer _positions;
        readonly GraphicsBuffer _albedo;
        readonly GraphicsBuffer _emission;
        readonly GraphicsBuffer _sky;
        readonly GraphicsBuffer _pixels;
        readonly GraphicsBuffer _rooms;
        readonly GraphicsBuffer _links;
        readonly GraphicsBuffer _linkBlocks;
        readonly GraphicsBuffer _nodeChildren;
        readonly GraphicsBuffer _padding;
        readonly GraphicsBuffer _composed;

        // Rooms: each room's texels lie together, in order of room, the exterior last.
        readonly int[] _roomFirst;
        readonly Bounds[] _roomBounds;
        readonly uint[] _roomReach;
        readonly int _reachWords;

        // The store, and its free blocks: a block is a room's texels, so a room's free blocks fit any layer.
        GraphicsBuffer _store;
        int _storeUsed;
        readonly List<int>[] _freeBlocks;
        readonly List<(int first, int count)> _clears = new List<(int, int)>();

        // The layers, by index, and what compose reads.
        readonly List<TexelLinkedGiLayer> _layers = new List<TexelLinkedGiLayer>();
        readonly List<TexelLinkedGiLayer> _byIndex = new List<TexelLinkedGiLayer>();
        Vector4[] _multipliers = new Vector4[16];
        GraphicsBuffer _multiplierBuffer;
        readonly uint[] _roomLayers;
        readonly GraphicsBuffer _roomLayersBuffer;
        uint[] _entries = new uint[64];
        GraphicsBuffer _entriesBuffer;
        bool _tablesChanged = true;
        readonly bool[] _roomDirty;
        bool _anyDirty = true;

        readonly WorkingSet[] _sets = new WorkingSet[WorkingSets];

        public TexelLinkedGiRuntime(ComputeShader compute, TexelLinkedGiData data, bool loadBaked = true) {
            CreateSamplers();
            _compute = compute;
            _outgoingKernel = compute.FindKernel("CSOutgoing");
            _levelKernel = compute.FindKernel("CSLevel");
            _gatherKernel = compute.FindKernel("CSGather");
            _composeKernel = compute.FindKernel("CSCompose");
            _paddingKernel = compute.FindKernel("CSPadding");
            _clearStoreKernel = compute.FindKernel("CSClearStore");
            _copyStoreKernel = compute.FindKernel("CSCopyStore");
            _roomMaxKernel = compute.FindKernel("CSRoomMax");
            TexelCount = data.TexelCount;
            NodeCount = data.NodeCount;
            RoomCount = data.RoomCount;
            LinkSlots = data.Links.Length / 2;
            PaddingCount = data.PaddingCount;
            _levelFirst = Array.ConvertAll(data.LevelFirst, first => (int)first);

            _positions = Buffer(data.TexelPositions, 16);
            _albedo = Buffer(data.TexelAlbedo, 8);
            _emission = Buffer(data.TexelEmission, 8);
            _sky = Buffer(data.TexelSky, 8);
            _pixels = Buffer(data.TexelPixels, 4);
            _rooms = Buffer(data.TexelRooms, 4);
            _links = Buffer(data.Links, 8);
            _linkBlocks = Buffer(data.LinkBlocks, 8);
            _nodeChildren = Buffer(data.NodeChildren, 8);
            _padding = Buffer(data.Padding, 8);
            _composed = Buffer(new uint[Mathf.Max(TexelCount, 1) * 2], 8);

            int rooms = RoomCount + 1;
            _roomFirst = data.RoomRanges();
            _roomBounds = RoomBounds(data, _roomFirst);
            _reachWords = TexelLinkedGiData.ReachWords(RoomCount);
            _roomReach = data.RoomReach.Length == rooms * _reachWords ? data.RoomReach : AllReach(rooms, _reachWords);
            _freeBlocks = new List<int>[rooms];
            for (int r = 0; r < rooms; r++) {
                _freeBlocks[r] = new List<int>();
            }
            _store = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(TexelCount * 8, 1), 8) { name = "TexelLinkedGi Store" };
            _multiplierBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _multipliers.Length, 16);
            _roomLayers = new uint[rooms * 2];
            _roomLayersBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, rooms, 8);
            _entriesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _entries.Length / 2, 8);
            _roomDirty = new bool[rooms];
            for (int s = 0; s < WorkingSets; s++) {
                _sets[s] = new WorkingSet(this, rooms);
            }

            LightTexture = new RenderTexture(Mathf.Max(data.AtlasWidth, 1), Mathf.Max(data.AtlasHeight, 1), 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) {
                name = "TexelLinkedGi Light",
                enableRandomWrite = true,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
            };
            CreateLightTexture(null);
            CreateInjection(data);
            CreateLayers(data, loadBaked);
            MarkAllDirty();
        }

        public int TexelCount { get; }
        public int NodeCount { get; }
        /// <summary>Interior rooms; the exterior is room RoomCount.</summary>
        public int RoomCount { get; }
        /// <summary>Link slots in all, empty ones included.</summary>
        public int LinkSlots { get; }
        public int PaddingCount { get; }
        /// <summary>The light per texel, read by Texel Linked GI/Lit through UV1.</summary>
        public RenderTexture LightTexture { get; }
        /// <summary>Bounces a layer is worked on after it changes.</summary>
        public int SettleBounces { get; set; } = DefaultSettleBounces;
        /// <summary>Gathers dispatched so far, a layer's bounce each: for tests and the cost script.</summary>
        public int Gathers { get; private set; }
        /// <summary>Updates that composed the light texture so far.</summary>
        public int Composes { get; private set; }
        /// <summary>The sky's four layers: radiance 1, and 1 plus a direction's x, y and z.</summary>
        public TexelLinkedGiLayer[] SkyLayers { get; } = new TexelLinkedGiLayer[4];
        /// <summary>The emission layers by group; group 0, the constant layer, holds the texels in none.</summary>
        public TexelLinkedGiLayer[] EmissionLayers { get; private set; } = Array.Empty<TexelLinkedGiLayer>();
        /// <summary>The baked layers of lights, by their place in the volume's list of baked lights; null where none.</summary>
        public TexelLinkedGiLayer[] BakedLightLayers { get; private set; } = Array.Empty<TexelLinkedGiLayer>();
        public IReadOnlyList<TexelLinkedGiLayer> Layers => _layers;

        /// <summary>
        /// Adds a layer kept in the given rooms (per room, then the exterior), dark, to be worked on until it settles.
        /// </summary>
        public TexelLinkedGiLayer AddLayer(TexelLinkedGiLayer.LayerKind kind, int pattern, int group, TexelLinkedGiLights.Source[] lights,
            bool[] rooms, bool prune) {
            var layer = new TexelLinkedGiLayer(kind, pattern, group, lights) { Prune = prune };
            Register(layer, rooms, null);
            Work(layer);
            return layer;
        }

        /// <summary>A light's layer, kept in the rooms its light can reach, and dropped from those it hardly lights once settled.</summary>
        public TexelLinkedGiLayer AddLight(TexelLinkedGiLights.Source light) {
            TexelLinkedGiLayer layer = AddLayer(TexelLinkedGiLayer.LayerKind.Light, 0, 0, new[] { light }, RoomsFor(light), true);
            layer.Tolerance = light.Kind == TexelLinkedGiLights.Kind.Directional ? 0.1f : 0.01f;
            return layer;
        }

        /// <summary>Draws a light's layer again from where its light now is, in the rooms it now reaches, and works on it.</summary>
        public void MoveLight(TexelLinkedGiLayer layer, TexelLinkedGiLights.Source light) {
            layer.Lights = new[] { light };
            SetRooms(layer, RoomsFor(light));
            Work(layer);
        }

        /// <summary>Sets the lights drawn into a layer, each in its colour (the constant layer's), and works on it.</summary>
        public void SetLights(TexelLinkedGiLayer layer, TexelLinkedGiLights.Source[] lights) {
            layer.Lights = lights ?? Array.Empty<TexelLinkedGiLights.Source>();
            Work(layer);
        }

        /// <summary>Works on a layer again from its light as it is: it is drawn again and bounced until it settles.</summary>
        public void Work(TexelLinkedGiLayer layer) {
            layer.WorkLeft = Mathf.Max(SettleBounces, 1);
            layer.BouncesDone = 0;
            layer.Draw = true;
            layer.RoomMaxRecorded = false;
        }

        /// <summary>Removes a layer and frees its part of the store; the rooms it was kept in compose without it.</summary>
        public void RemoveLayer(TexelLinkedGiLayer layer) {
            if (layer == null || layer.Index < 0) {
                return;
            }
            if (layer.WorkingSet >= 0) {
                _sets[layer.WorkingSet].Layer = null;
                layer.WorkingSet = -1;
            }
            for (int r = 0; r < layer.Blocks.Length; r++) {
                if (layer.Blocks[r] >= 0) {
                    _freeBlocks[r].Add(layer.Blocks[r]);
                    layer.Blocks[r] = -1;
                    MarkDirty(r);
                }
            }
            layer.RoomMax?.Release();
            layer.RoomMax = null;
            _layers.Remove(layer);
            _byIndex[layer.Index] = null;
            layer.Index = -1;
            _tablesChanged = true;
        }

        /// <summary>
        /// Sets what a layer is multiplied by. It composes when it moved by more than the layer's tolerance; with
        /// <paramref name="exact"/>, at any change, as at the end of a fade.
        /// </summary>
        public void SetMultiplier(TexelLinkedGiLayer layer, Vector3 multiplier, bool exact = false) {
            layer.Multiplier = multiplier;
            if (layer.Index < 0) {
                return;
            }
            Vector3 change = multiplier - layer.Composed;
            float moved = MaxAbs(change);
            float scale = Mathf.Max(MaxAbs(multiplier), MaxAbs(layer.Composed), layer.Floor);
            if (exact ? moved > 0f : moved > layer.Tolerance * scale) {
                layer.Composed = multiplier;
                MarkDirty(layer);
            }
        }

        /// <summary>
        /// Sets the sky's four layers from URP's ambient probe: per colour, a pattern's weight is 1.5 times the probe's L1 along
        /// its axis, and the uniform pattern's the L0 less the other three, so that they sum to L0 + 1.5 L1 . direction.
        /// </summary>
        public void SetSky(SHCoefficients sky) {
            Vector4 r = sky.SHAr, g = sky.SHAg, b = sky.SHAb;
            var x = new Vector3(1.5f * r.x, 1.5f * g.x, 1.5f * b.x);
            var y = new Vector3(1.5f * r.y, 1.5f * g.y, 1.5f * b.y);
            var z = new Vector3(1.5f * r.z, 1.5f * g.z, 1.5f * b.z);
            var uniform = new Vector3(r.w, g.w, b.w) - x - y - z;
            float floor = Mathf.Max(Mathf.Abs(r.w), Mathf.Abs(g.w), Mathf.Abs(b.w));
            for (int p = 0; p < 4; p++) {
                if (SkyLayers[p] != null) {
                    SkyLayers[p].Floor = floor;
                }
            }
            SetMultiplierIfAny(SkyLayers[0], uniform);
            SetMultiplierIfAny(SkyLayers[1], x);
            SetMultiplierIfAny(SkyLayers[2], y);
            SetMultiplierIfAny(SkyLayers[3], z);
        }

        void SetMultiplierIfAny(TexelLinkedGiLayer layer, Vector3 multiplier) {
            if (layer != null) {
                SetMultiplier(layer, multiplier);
            }
        }

        /// <summary>
        /// Records one update into <paramref name="commands"/>: each layer worked on bounced once (its light drawn first when it
        /// changed), and the light texture composed where the light changed.
        /// </summary>
        public void Record(CommandBuffer commands) {
            if (TexelCount == 0) {
                return;
            }
            // A render texture is lost with the device (a reset, a driver update, Android pausing): made again, every room
            // composes into it.
            if (!LightTexture.IsCreated()) {
                CreateLightTexture(commands);
                MarkAllDirty();
            }
            ReadRoomMaxima(false);
            commands.SetComputeIntParam(_compute, Ids.TexelCount, TexelCount);
            commands.SetComputeIntParam(_compute, Ids.PaddingCount, PaddingCount);
            RecordClears(commands);
            AssignWorkingSets();
            for (int s = 0; s < WorkingSets; s++) {
                if (_sets[s].Layer != null) {
                    RecordWork(commands, _sets[s]);
                }
            }
            if (_anyDirty) {
                RecordCompose(commands);
            }
        }

        // Every layer waiting for work takes a free working set: first those that show (a multiplier above 0), then those
        // that do not yet (a dark sky, a light switched off), each in the order they were added.
        void AssignWorkingSets() {
            AssignWorkingSets(true);
            AssignWorkingSets(false);
        }

        void AssignWorkingSets(bool showing) {
            foreach (TexelLinkedGiLayer layer in _layers) {
                if (layer.WorkLeft <= 0 || layer.WorkingSet >= 0 || (MaxAbs(layer.Multiplier) > 0f) != showing) {
                    continue;
                }
                for (int s = 0; s < WorkingSets; s++) {
                    if (_sets[s].Layer == null) {
                        _sets[s].Layer = layer;
                        layer.WorkingSet = s;
                        layer.Draw = true;
                        break;
                    }
                }
            }
        }

        // One bounce of the set's layer: its light drawn when it changed, outgoing, the pyramid's levels and the gather into
        // the store; once settled, its brightest light per room measured for pruning, and its set freed.
        void RecordWork(CommandBuffer commands, WorkingSet set) {
            TexelLinkedGiLayer layer = set.Layer;
            set.Upload(commands, layer, _roomFirst);
            commands.BeginSample(s_injectSampler);
            if (layer.Draw) {
                RecordDraw(commands, set.Direct, layer.Lights, layer.Kind == TexelLinkedGiLayer.LayerKind.Light);
                layer.Draw = false;
            }
            commands.SetComputeIntParam(_compute, Ids.EmissionGroup, layer.Kind == TexelLinkedGiLayer.LayerKind.Emission ? layer.Group : NoGroup);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.TexelRooms, _rooms);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.Bases, set.Bases);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.Direct, set.Direct);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.Store, _store);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.TexelAlbedo, _albedo);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.TexelEmission, _emission);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.WritableOutgoing, set.Outgoing);
            commands.DispatchCompute(_compute, _outgoingKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
            commands.SetComputeBufferParam(_compute, _levelKernel, Ids.NodeChildren, _nodeChildren);
            commands.SetComputeBufferParam(_compute, _levelKernel, Ids.WritableOutgoing, set.Outgoing);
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
            Vector4 pattern = layer.Kind == TexelLinkedGiLayer.LayerKind.Sky ? SkyPattern(layer.Pattern) : Vector4.zero;
            commands.SetComputeVectorParam(_compute, Ids.SkyPattern, pattern);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.TexelRooms, _rooms);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.Bases, set.Bases);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.TexelSky, _sky);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.Links, _links);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.LinkBlocks, _linkBlocks);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.Outgoing, set.Outgoing);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.Store, _store);
            commands.DispatchCompute(_compute, _gatherKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
            commands.EndSample(s_gatherSampler);
            Gathers++;
            layer.WorkLeft--;
            layer.BouncesDone++;
            MarkDirty(layer);

            if (layer.WorkLeft <= 0) {
                if (layer.Prune) {
                    layer.RoomMax ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, RoomCount + 1, 4) { name = "TexelLinkedGi Room Maxima" };
                    commands.SetBufferData(layer.RoomMax, set.Zeros);
                    commands.SetComputeBufferParam(_compute, _roomMaxKernel, Ids.TexelRooms, _rooms);
                    commands.SetComputeBufferParam(_compute, _roomMaxKernel, Ids.Bases, set.Bases);
                    commands.SetComputeBufferParam(_compute, _roomMaxKernel, Ids.Direct, set.Direct);
                    commands.SetComputeBufferParam(_compute, _roomMaxKernel, Ids.Store, _store);
                    commands.SetComputeBufferParam(_compute, _roomMaxKernel, Ids.RoomMax, layer.RoomMax);
                    commands.DispatchCompute(_compute, _roomMaxKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
                    layer.RoomMaxRecorded = true;
                    layer.RoomMaxPending = false;
                }
                set.Layer = null;
                layer.WorkingSet = -1;
            }
        }

        // The sky pattern's weights of a texel's escaped share and summed escaped directions.
        static Vector4 SkyPattern(int pattern) => pattern switch {
            1 => new Vector4(1f, 1f, 0f, 0f),
            2 => new Vector4(1f, 0f, 1f, 0f),
            3 => new Vector4(1f, 0f, 0f, 1f),
            _ => new Vector4(1f, 0f, 0f, 0f),
        };

        void RecordCompose(CommandBuffer commands) {
            commands.BeginSample(s_composeSampler);
            if (_tablesChanged) {
                BuildTables();
            }
            for (int r = 0; r <= RoomCount; r++) {
                _roomLayers[r * 2 + 1] = (_roomLayers[r * 2 + 1] & 0x7FFFFFFFu) | (_roomDirty[r] ? 0x80000000u : 0u);
                _roomDirty[r] = false;
            }
            for (int i = 0; i < _byIndex.Count; i++) {
                TexelLinkedGiLayer layer = _byIndex[i];
                _multipliers[i] = layer != null ? (Vector4)layer.Composed : Vector4.zero;
            }
            commands.SetBufferData(_multiplierBuffer, _multipliers);
            commands.SetBufferData(_roomLayersBuffer, _roomLayers);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.TexelRooms, _rooms);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.RoomLayers, _roomLayersBuffer);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.LayerEntries, _entriesBuffer);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.Multipliers, _multiplierBuffer);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.Store, _store);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.Composed, _composed);
            commands.SetComputeBufferParam(_compute, _composeKernel, Ids.TexelPixels, _pixels);
            commands.SetComputeTextureParam(_compute, _composeKernel, Ids.WritableLight, LightTexture);
            commands.DispatchCompute(_compute, _composeKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
            if (PaddingCount > 0) {
                commands.SetComputeBufferParam(_compute, _paddingKernel, Ids.Padding, _padding);
                commands.SetComputeBufferParam(_compute, _paddingKernel, Ids.Composed, _composed);
                commands.SetComputeTextureParam(_compute, _paddingKernel, Ids.WritableLight, LightTexture);
                commands.DispatchCompute(_compute, _paddingKernel, CeilDiv(PaddingCount, GroupSize), 1, 1);
            }
            commands.EndSample(s_composeSampler);
            _anyDirty = false;
            Composes++;
        }

        // Per room, the layers kept there and where their light lies in the store, for compose. Rebuilt when layers come,
        // go or change rooms, which allocates; an update that changes none of them does not.
        void BuildTables() {
            int count = 0;
            for (int r = 0; r <= RoomCount; r++) {
                int first = count;
                foreach (TexelLinkedGiLayer layer in _layers) {
                    if (layer.Blocks[r] < 0) {
                        continue;
                    }
                    if ((count + 1) * 2 > _entries.Length) {
                        Array.Resize(ref _entries, _entries.Length * 2);
                    }
                    _entries[count * 2] = (uint)layer.Index;
                    _entries[count * 2 + 1] = unchecked((uint)(layer.Blocks[r] - _roomFirst[r]));
                    count++;
                }
                _roomLayers[r * 2] = (uint)first;
                _roomLayers[r * 2 + 1] = (uint)(count - first);
            }
            if (_entriesBuffer.count * 2 < _entries.Length) {
                _entriesBuffer.Release();
                _entriesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _entries.Length / 2, 8);
            }
            _entriesBuffer.SetData(_entries);
            _tablesChanged = false;
        }

        void MarkDirty(TexelLinkedGiLayer layer) {
            for (int r = 0; r < layer.Blocks.Length; r++) {
                if (layer.Blocks[r] >= 0) {
                    MarkDirty(r);
                }
            }
        }

        void MarkDirty(int room) {
            _roomDirty[room] = true;
            _anyDirty = true;
        }

        void MarkAllDirty() {
            for (int r = 0; r <= RoomCount; r++) {
                MarkDirty(r);
            }
        }

        // Takes a layer into the tables and the store: its rooms' blocks allocated, cleared, or filled with its baked light
        // (the light of each of its rooms in turn, as TexelLinkedGiData.BakedLight holds it).
        void Register(TexelLinkedGiLayer layer, bool[] rooms, uint[] baked, int bakedFirst = 0) {
            int index = _byIndex.IndexOf(null);
            if (index < 0) {
                index = _byIndex.Count;
                _byIndex.Add(null);
            }
            _byIndex[index] = layer;
            layer.Index = index;
            if (_multipliers.Length < _byIndex.Count) {
                Array.Resize(ref _multipliers, _multipliers.Length * 2);
                _multiplierBuffer.Release();
                _multiplierBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _multipliers.Length, 16);
            }
            _layers.Add(layer);
            layer.Blocks = new int[RoomCount + 1];
            Array.Fill(layer.Blocks, -1);
            layer.Rooms = new bool[RoomCount + 1];
            int bakedSlot = bakedFirst;
            for (int r = 0; r <= RoomCount; r++) {
                if (rooms == null || r >= rooms.Length || !rooms[r]) {
                    continue;
                }
                int size = _roomFirst[r + 1] - _roomFirst[r];
                if (size <= 0) {
                    continue;
                }
                layer.Rooms[r] = true;
                layer.Blocks[r] = Allocate(r, baked == null);
                if (baked != null) {
                    _store.SetData(baked, bakedSlot * 2, layer.Blocks[r] * 2, size * 2);
                    bakedSlot += size;
                }
                MarkDirty(r);
            }
            _tablesChanged = true;
        }

        /// <summary>Keeps a layer in the given rooms: blocks freed where it is no longer kept, new ones dark.</summary>
        public void SetRooms(TexelLinkedGiLayer layer, bool[] rooms) {
            for (int r = 0; r <= RoomCount; r++) {
                bool keep = rooms != null && r < rooms.Length && rooms[r] && _roomFirst[r + 1] > _roomFirst[r];
                if (keep == layer.Blocks[r] >= 0) {
                    continue;
                }
                if (keep) {
                    layer.Blocks[r] = Allocate(r, true);
                } else {
                    _freeBlocks[r].Add(layer.Blocks[r]);
                    layer.Blocks[r] = -1;
                }
                layer.Rooms[r] = keep;
                MarkDirty(r);
                _tablesChanged = true;
            }
            if (layer.WorkingSet >= 0) {
                _sets[layer.WorkingSet].Changed = true;
            }
        }

        // A block for a room's texels: a freed one, or a new one at the end of the store, which grows when full.
        int Allocate(int room, bool clear) {
            int size = _roomFirst[room + 1] - _roomFirst[room];
            int block;
            List<int> free = _freeBlocks[room];
            if (free.Count > 0) {
                block = free[free.Count - 1];
                free.RemoveAt(free.Count - 1);
            } else {
                block = _storeUsed;
                _storeUsed += size;
                if (_storeUsed > _store.count) {
                    Grow(Mathf.Max(_store.count * 2, _storeUsed));
                }
            }
            if (clear) {
                _clears.Add((block, size));
            }
            return block;
        }

        // A larger store, with the old one's contents copied on the GPU, at once: in order with the uploads and dispatches
        // that follow. In chunks, as a dispatch has at most 65,535 groups.
        void Grow(int count) {
            var grown = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, 8) { name = "TexelLinkedGi Store" };
            _compute.SetBuffer(_copyStoreKernel, Ids.StoreSource, _store);
            _compute.SetBuffer(_copyStoreKernel, Ids.Store, grown);
            const int chunk = 65535 * GroupSize;
            for (int first = 0; first < _store.count; first += chunk) {
                int size = Mathf.Min(chunk, _store.count - first);
                _compute.SetInt(Ids.StoreFirst, first);
                _compute.SetInt(Ids.StoreCount, size);
                _compute.Dispatch(_copyStoreKernel, CeilDiv(size, GroupSize), 1, 1);
            }
            _store.Release();
            _store = grown;
        }

        void RecordClears(CommandBuffer commands) {
            if (_clears.Count == 0) {
                return;
            }
            commands.SetComputeBufferParam(_compute, _clearStoreKernel, Ids.Store, _store);
            foreach ((int first, int count) in _clears) {
                commands.SetComputeIntParam(_compute, Ids.StoreFirst, first);
                commands.SetComputeIntParam(_compute, Ids.StoreCount, count);
                commands.DispatchCompute(_compute, _clearStoreKernel, CeilDiv(count, GroupSize), 1, 1);
            }
            _clears.Clear();
        }

        /// <summary>
        /// The rooms a light can light (per room, then the exterior): those its range reaches, for a directional light all,
        /// and those their texels link to, twice over: its light's first two bounces.
        /// </summary>
        public bool[] RoomsFor(TexelLinkedGiLights.Source light) {
            int rooms = RoomCount + 1;
            var reached = new bool[rooms];
            for (int r = 0; r < rooms; r++) {
                if (_roomFirst[r + 1] <= _roomFirst[r]) {
                    continue;
                }
                reached[r] = light.Kind == TexelLinkedGiLights.Kind.Directional
                    || _roomBounds[r].SqrDistance(light.Position) <= light.Range * light.Range;
            }
            for (int pass = 0; pass < 2; pass++) {
                var next = (bool[])reached.Clone();
                for (int r = 0; r < rooms; r++) {
                    if (!reached[r]) {
                        continue;
                    }
                    for (int other = 0; other < rooms; other++) {
                        if ((_roomReach[r * _reachWords + other / 32] & (1u << (other % 32))) != 0u) {
                            next[other] = true;
                        }
                    }
                }
                reached = next;
            }
            return reached;
        }

        // Reads the brightest light per room of layers that settled and drops the rooms where they give less than KeepShare
        // of their brightest; waiting for the GPU when asked to.
        void ReadRoomMaxima(bool wait) {
            for (int i = 0; i < _layers.Count; i++) {
                TexelLinkedGiLayer layer = _layers[i];
                if (layer.RoomMaxRecorded && !layer.RoomMaxPending) {
                    layer.RoomMaxRequest = AsyncGPUReadback.Request(layer.RoomMax);
                    layer.RoomMaxPending = true;
                    layer.RoomMaxRecorded = false;
                }
                if (!layer.RoomMaxPending) {
                    continue;
                }
                if (wait) {
                    layer.RoomMaxRequest.WaitForCompletion();
                }
                if (!layer.RoomMaxRequest.done) {
                    continue;
                }
                layer.RoomMaxPending = false;
                if (layer.RoomMaxRequest.hasError || layer.WorkLeft > 0) {
                    continue; // changed meanwhile: measured again when it settles
                }
                NativeArray<uint> maxima = layer.RoomMaxRequest.GetData<uint>();
                float brightest = 0f;
                for (int r = 0; r < maxima.Length; r++) {
                    brightest = Mathf.Max(brightest, BitConverter.Int32BitsToSingle((int)maxima[r]));
                }
                bool changed = false;
                var keep = (bool[])layer.Rooms.Clone();
                for (int r = 0; r < maxima.Length && r < keep.Length; r++) {
                    if (keep[r] && BitConverter.Int32BitsToSingle((int)maxima[r]) < brightest * KeepShare) {
                        keep[r] = false;
                        changed = true;
                    }
                }
                if (changed) {
                    SetRooms(layer, keep);
                }
            }
        }

        /// <summary>Waits for the measurements of settled layers and drops the rooms they hardly light. For tests and the bake.</summary>
        public void FinishPruning() {
            ReadRoomMaxima(true);
            ReadRoomMaxima(true);
        }

        // The sky's four layers, the emission groups' and the baked lights': settled from the data's baked layers, or dark and
        // worked on.
        void CreateLayers(TexelLinkedGiData data, bool loadBaked) {
            var all = new bool[RoomCount + 1];
            Array.Fill(all, true);
            EmissionLayers = new TexelLinkedGiLayer[Mathf.Max(data.EmissionGroupCount, 1)];
            BakedLightLayers = new TexelLinkedGiLayer[data.BakedLightCount];
            if (loadBaked) {
                int slot = 0;
                for (int b = 0; b < data.BakedLayerCount; b++) {
                    TexelLinkedGiData.BakedLayer baked = data.Baked(b);
                    var layer = new TexelLinkedGiLayer(baked.Kind, baked.Kind == TexelLinkedGiLayer.LayerKind.Sky ? baked.Source : 0,
                        baked.Kind == TexelLinkedGiLayer.LayerKind.Emission ? baked.Source : 0,
                        baked.Kind == TexelLinkedGiLayer.LayerKind.Light ? new[] { baked.Light } : null) { Prune = true, Baked = true };
                    Register(layer, baked.Rooms, data.BakedLight, slot);
                    slot += baked.Slots;
                    if (baked.Kind == TexelLinkedGiLayer.LayerKind.Light) {
                        layer.Tolerance = baked.Light.Kind == TexelLinkedGiLights.Kind.Directional ? 0.1f : 0.01f;
                    }
                    switch (baked.Kind) {
                        case TexelLinkedGiLayer.LayerKind.Sky:
                            SkyLayers[baked.Source] = layer;
                            break;
                        case TexelLinkedGiLayer.LayerKind.Emission:
                            EmissionLayers[baked.Source] = layer;
                            SetMultiplier(layer, Vector3.one, true);
                            break;
                        default:
                            BakedLightLayers[baked.Source] = layer;
                            break;
                    }
                }
            }
            for (int p = 0; p < 4; p++) {
                SkyLayers[p] ??= AddLayer(TexelLinkedGiLayer.LayerKind.Sky, p, 0, null, all, true);
            }
            for (int g = 0; g < EmissionLayers.Length; g++) {
                if (EmissionLayers[g] == null && (data.Glows(g) || g == 0)) {
                    EmissionLayers[g] = AddLayer(TexelLinkedGiLayer.LayerKind.Emission, 0, g, null, all, true);
                    SetMultiplier(EmissionLayers[g], Vector3.one, true);
                }
            }
        }

        // Each room's bounds, from its texels' centroids, a texel wider all round.
        static Bounds[] RoomBounds(TexelLinkedGiData data, int[] roomFirst) {
            var bounds = new Bounds[roomFirst.Length - 1];
            for (int r = 0; r < bounds.Length; r++) {
                bool any = false;
                float side = 0f;
                for (int t = roomFirst[r]; t < roomFirst[r + 1]; t++) {
                    Vector3 p = data.TexelPositions[t];
                    side = Mathf.Max(side, Mathf.Sqrt(data.TexelPositions[t].w));
                    if (!any) {
                        bounds[r] = new Bounds(p, Vector3.zero);
                        any = true;
                    } else {
                        bounds[r].Encapsulate(p);
                    }
                }
                bounds[r].Expand(side * 2f);
            }
            return bounds;
        }

        // Without the bake's reach, every room reaches every other.
        static uint[] AllReach(int rooms, int words) {
            var reach = new uint[rooms * words];
            Array.Fill(reach, 0xFFFFFFFFu);
            return reach;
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

        /// <summary>Reads every texel's composed light back, waiting for the GPU. For tests and debugging only.</summary>
        public Vector3[] ReadIncoming() {
            var words = new uint[Mathf.Max(TexelCount, 1) * 2];
            _composed.GetData(words);
            return Unpack(words, TexelCount);
        }

        /// <summary>Reads a layer's light per texel back (dark outside its rooms), waiting for the GPU. For tests.</summary>
        public Vector3[] ReadLayer(TexelLinkedGiLayer layer) {
            var light = new Vector3[TexelCount];
            for (int r = 0; r <= RoomCount; r++) {
                int size = _roomFirst[r + 1] - _roomFirst[r];
                if (layer.Blocks[r] < 0 || size <= 0) {
                    continue;
                }
                var words = new uint[size * 2];
                _store.GetData(words, 0, layer.Blocks[r] * 2, size * 2);
                Array.Copy(Unpack(words, size), 0, light, _roomFirst[r], size);
            }
            return light;
        }

        /// <summary>A layer's light in its rooms, room by room, as the data's baked layers keep it. For the bake.</summary>
        public uint[] ReadLayerWords(TexelLinkedGiLayer layer) {
            var all = new List<uint>();
            for (int r = 0; r <= RoomCount; r++) {
                int size = _roomFirst[r + 1] - _roomFirst[r];
                if (layer.Blocks[r] < 0 || size <= 0) {
                    continue;
                }
                var words = new uint[size * 2];
                _store.GetData(words, 0, layer.Blocks[r] * 2, size * 2);
                all.AddRange(words);
            }
            return all.ToArray();
        }

        static Vector3[] Unpack(uint[] words, int count) {
            var light = new Vector3[count];
            for (int i = 0; i < count; i++) {
                uint a = words[i * 2], b = words[i * 2 + 1];
                light[i] = new Vector3(Mathf.HalfToFloat((ushort)(a & 0xFFFF)), Mathf.HalfToFloat((ushort)(a >> 16)), Mathf.HalfToFloat((ushort)(b & 0xFFFF)));
            }
            return light;
        }

        public void Dispose() {
            foreach (GraphicsBuffer buffer in _buffers) {
                buffer.Release();
            }
            _buffers.Clear();
            foreach (TexelLinkedGiLayer layer in _layers) {
                layer.RoomMax?.Release();
                layer.RoomMax = null;
                layer.Index = -1;
            }
            _layers.Clear();
            _store?.Release();
            _multiplierBuffer?.Release();
            _roomLayersBuffer?.Release();
            _entriesBuffer?.Release();
            foreach (WorkingSet set in _sets) {
                set?.Release();
            }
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

        static float MaxAbs(Vector3 v) => Mathf.Max(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

        static int CeilDiv(int value, int divisor) => Mathf.Max(1, (value + divisor - 1) / divisor);

        static void CreateSamplers() {
            if (s_injectSampler != null) {
                return;
            }
            s_injectSampler = CustomSampler.Create(InjectSampleName, true);
            s_gatherSampler = CustomSampler.Create(GatherSampleName, true);
            s_composeSampler = CustomSampler.Create(ComposeSampleName, true);
        }

        /// <summary>
        /// A layer's working buffers while it is worked on (Docs/texel-linked-realtime-gi/design.md, Layers: memory): its direct
        /// light, its senders' outgoing light, and where its rooms' light lies in the store.
        /// </summary>
        sealed class WorkingSet {
            public readonly GraphicsBuffer Outgoing;
            public readonly GraphicsBuffer Direct;
            public readonly GraphicsBuffer Bases;
            public readonly uint[] Zeros;
            readonly uint[] _bases;
            TexelLinkedGiLayer _layer;
            public bool Changed = true;

            public WorkingSet(TexelLinkedGiRuntime runtime, int rooms) {
                Outgoing = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(runtime.NodeCount, 1), 8) { name = "TexelLinkedGi Outgoing" };
                Direct = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(runtime.TexelCount, 1), 16) { name = "TexelLinkedGi Direct" };
                Bases = new GraphicsBuffer(GraphicsBuffer.Target.Structured, rooms, 8) { name = "TexelLinkedGi Bases" };
                _bases = new uint[rooms * 2];
                Zeros = new uint[rooms];
            }

            public TexelLinkedGiLayer Layer {
                get => _layer;
                set {
                    _layer = value;
                    Changed = true;
                }
            }

            // Where the layer's rooms lie in the store, when it took the set or its rooms changed.
            public void Upload(CommandBuffer commands, TexelLinkedGiLayer layer, int[] roomFirst) {
                if (!Changed) {
                    return;
                }
                for (int r = 0; r < layer.Blocks.Length; r++) {
                    bool kept = layer.Blocks[r] >= 0;
                    _bases[r * 2] = kept ? unchecked((uint)(layer.Blocks[r] - roomFirst[r])) : 0u;
                    _bases[r * 2 + 1] = kept ? 1u : 0u;
                }
                commands.SetBufferData(Bases, _bases);
                Changed = false;
            }

            public void Release() {
                Outgoing.Release();
                Direct.Release();
                Bases.Release();
            }
        }

        static class Ids {
            public static readonly int TexelPositions = Shader.PropertyToID("_TexelPositions");
            public static readonly int TexelAlbedo = Shader.PropertyToID("_TexelAlbedo");
            public static readonly int TexelEmission = Shader.PropertyToID("_TexelEmission");
            public static readonly int TexelSky = Shader.PropertyToID("_TexelSky");
            public static readonly int TexelPixels = Shader.PropertyToID("_TexelPixels");
            public static readonly int TexelRooms = Shader.PropertyToID("_TexelRooms");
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
            public static readonly int Store = Shader.PropertyToID("_Store");
            public static readonly int Bases = Shader.PropertyToID("_Bases");
            public static readonly int Outgoing = Shader.PropertyToID("_Outgoing");
            public static readonly int WritableOutgoing = Shader.PropertyToID("_WritableOutgoing");
            public static readonly int WritableLight = Shader.PropertyToID("_WritableLight");
            public static readonly int RoomLayers = Shader.PropertyToID("_RoomLayers");
            public static readonly int LayerEntries = Shader.PropertyToID("_LayerEntries");
            public static readonly int Multipliers = Shader.PropertyToID("_Multipliers");
            public static readonly int Composed = Shader.PropertyToID("_Composed");
            public static readonly int RoomMax = Shader.PropertyToID("_RoomMax");
            public static readonly int TexelCount = Shader.PropertyToID("_TexelCount");
            public static readonly int LinkBlocks = Shader.PropertyToID("_LinkBlocks");
            public static readonly int PaddingCount = Shader.PropertyToID("_PaddingCount");
            public static readonly int StoreFirst = Shader.PropertyToID("_StoreFirst");
            public static readonly int StoreCount = Shader.PropertyToID("_StoreCount");
            public static readonly int StoreSource = Shader.PropertyToID("_StoreSource");
            public static readonly int SkyPattern = Shader.PropertyToID("_SkyPattern");
            public static readonly int EmissionGroup = Shader.PropertyToID("_EmissionGroup");
        }
    }
}
