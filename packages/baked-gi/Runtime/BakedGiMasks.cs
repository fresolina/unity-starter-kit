using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Acurati.BakedGi {
    /// <summary>
    /// A bake's shadow masks on the GPU (Docs/baked-gi/design.md, Shadow masks): per block of the light texture which lamps it
    /// holds and where their visibility is, the tiles of visibility, composed again when a door moves, per lamp and room how
    /// much of the room sees the lamp, and for each camera which of URP's lights is which baked lamp.
    /// </summary>
    sealed class BakedGiMasks : IDisposable {
        const string ComputePath = "BakedGi/BakedGiComposeMask";
        const int Tile = BakedGiBake.MaskTileSide;
        // As many as URP's MAX_VISIBLE_LIGHTS on any platform.
        const int MaxVisibleLights = 256;

        readonly BakedGiBake _bake;
        readonly ComputeShader _compute;
        readonly int _kernel;
        readonly GraphicsBuffer _blocks;
        readonly Texture2D _rooms;
        readonly RenderTexture _atlas;
        readonly GraphicsBuffer _pixels, _tileRanges, _terms, _weightBuffer, _dirtyBuffer;
        // The masks with tiles, in the order of the atlas, and per tile the first of its variants' weights.
        readonly List<BakedGiBake.MaskBlock> _tiled = new List<BakedGiBake.MaskBlock>();
        readonly int[] _firstWeight;
        readonly float[] _weights;
        readonly int[] _dirty;
        readonly byte[] _roomValues;
        readonly int _tilesWide;
        readonly Dictionary<Light, int> _ids = new Dictionary<Light, int>();
        readonly float[] _visibleIds = new float[MaxVisibleLights];
        bool _composed;
        // The doors as last composed, and how many tiles composing has looked at: none while no door moves.
        float[] _open = Array.Empty<float>();
        internal long TileVisits { get; private set; }

        public int TileCount => _tiled.Count;
        /// <summary>The composed tiles.</summary>
        public RenderTexture Atlas => _atlas;

        public BakedGiMasks(BakedGiBake bake, Light[] lights) {
            _bake = bake;
            for (int i = 0; i < bake.MaskLamps.Length; i++) {
                int light = bake.MaskLamps[i];
                if (light >= 0 && light < lights.Length && lights[light] != null) {
                    _ids[lights[light]] = i + 1;
                }
            }

            // Per block of the light texture: its lamps, its tile (0: none) or its one value per lamp.
            var index = new uint[bake.BlocksWide * bake.BlocksHigh * 4];
            int weights = 0, stored = 0;
            var firstWeight = new List<int>();
            foreach (BakedGiBake.MaskBlock mask in bake.MaskBlocks) {
                int at = mask.Block * 4;
                index[at] = mask.Lamps[0] | (uint)mask.Lamps[1] << 16;
                index[at + 1] = mask.Lamps[2] | (uint)mask.Lamps[3] << 16;
                index[at + 3] = mask.Constant;
                if (mask.Tiles.Length == 0) {
                    continue;
                }
                _tiled.Add(mask);
                index[at + 2] = (uint)_tiled.Count;
                firstWeight.Add(weights);
                weights += mask.Tiles.Length;
                stored += mask.Tiles.Length;
            }
            _firstWeight = firstWeight.ToArray();
            _tilesWide = Mathf.Max(1, Mathf.CeilToInt(Mathf.Sqrt(_tiled.Count)));
            int tilesHigh = Mathf.Max(1, (_tiled.Count + _tilesWide - 1) / _tilesWide);

            _blocks = new GraphicsBuffer(GraphicsBuffer.Target.Structured, index.Length / 4, 16) { name = "Baked GI shadow mask blocks" };
            _blocks.SetData(index);

            _atlas = new RenderTexture(new RenderTextureDescriptor(_tilesWide * Tile, tilesHigh * Tile, GraphicsFormat.R8G8B8A8_UNorm,
                GraphicsFormat.None) { enableRandomWrite = true }) {
                name = "Baked GI shadow masks", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
            };
            _atlas.Create();

            // Only the tiles a door changes keep their sources on the GPU. The others are written to the atlas once, below.
            stored = 0;
            foreach (BakedGiBake.MaskBlock mask in _tiled) {
                if (mask.Switches.Length > 0) stored += mask.Tiles.Length;
            }
            _pixels = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, stored) * Tile * Tile, 4) { name = "Baked GI mask tiles" };
            var ranges = new Vector2Int[Mathf.Max(1, _tiled.Count)];
            var terms = new Vector2Int[Mathf.Max(1, stored)];
            int term = 0;
            var words = new uint[Tile * Tile];
            for (int t = 0; t < _tiled.Count; t++) {
                if (_tiled[t].Switches.Length == 0) continue;
                ranges[t] = new Vector2Int(term, _tiled[t].Tiles.Length);
                for (int v = 0; v < _tiled[t].Tiles.Length; v++) {
                    Buffer.BlockCopy(_tiled[t].Tiles[v], 0, words, 0, words.Length * 4);
                    _pixels.SetData(words, 0, term * Tile * Tile, words.Length);
                    terms[term] = new Vector2Int(term * Tile * Tile, _firstWeight[t] + v);
                    term++;
                }
            }
            _tileRanges = new GraphicsBuffer(GraphicsBuffer.Target.Structured, ranges.Length, 8);
            _tileRanges.SetData(ranges);
            _terms = new GraphicsBuffer(GraphicsBuffer.Target.Structured, terms.Length, 8);
            _terms.SetData(terms);
            _weights = new float[Mathf.Max(1, weights)];
            _weightBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _weights.Length, 4);
            _dirtyBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, _tiled.Count), 4);
            _dirty = new int[Mathf.Max(1, _tiled.Count)];

            _compute = Resources.Load<ComputeShader>(ComputePath);
            _kernel = _compute.FindKernel("ComposeMask");
            WriteFixedTiles();
            int lamps = Mathf.Max(1, bake.MaskLamps.Length), rooms = Mathf.Max(1, bake.RoomCount);
            _roomValues = new byte[lamps * rooms];
            _rooms = new Texture2D(lamps, rooms, GraphicsFormat.R8_UNorm, TextureCreationFlags.None) {
                name = "Baked GI lamps per room", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
            };

        }

        void Dispatch(GraphicsBuffer pixels, GraphicsBuffer ranges, GraphicsBuffer terms, GraphicsBuffer weights, int dirty) {
            CommandBuffer commands = CommandBufferPool.Get("Baked GI Compose Masks");
            using (new ProfilingScope(commands, s_composeSampler)) {
                commands.SetComputeBufferParam(_compute, _kernel, "_Pixels", pixels);
                commands.SetComputeBufferParam(_compute, _kernel, "_Tiles", ranges);
                commands.SetComputeBufferParam(_compute, _kernel, "_Terms", terms);
                commands.SetComputeBufferParam(_compute, _kernel, "_Weights", weights);
                commands.SetComputeBufferParam(_compute, _kernel, "_Dirty", _dirtyBuffer);
                commands.SetComputeTextureParam(_compute, _kernel, "_Result", _atlas);
                commands.SetComputeIntParam(_compute, "_TilesWide", _tilesWide);
                // A dispatch has at most 65535 groups a side: far more tiles than an atlas holds.
                commands.DispatchCompute(_compute, _kernel, Tile, dirty, 1);
            }
            Graphics.ExecuteCommandBuffer(commands);
            CommandBufferPool.Release(commands);
        }

        // The tiles no door changes: composed once from buffers that are dropped again.
        void WriteFixedTiles() {
            int[] tiles = Enumerable.Range(0, _tiled.Count).Where(t => _tiled[t].Switches.Length == 0).ToArray();
            if (tiles.Length == 0) return;
            var words = new uint[Tile * Tile];
            using var pixels = new GraphicsBuffer(GraphicsBuffer.Target.Structured, tiles.Length * words.Length, 4);
            using var ranges = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _tiled.Count, 8);
            using var terms = new GraphicsBuffer(GraphicsBuffer.Target.Structured, tiles.Length, 8);
            using var weights = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4);
            var range = new Vector2Int[_tiled.Count];
            var term = new Vector2Int[tiles.Length];
            for (int i = 0; i < tiles.Length; i++) {
                Buffer.BlockCopy(_tiled[tiles[i]].Tiles[0], 0, words, 0, words.Length * 4);
                pixels.SetData(words, 0, i * words.Length, words.Length);
                range[tiles[i]] = new Vector2Int(i, 1);
                term[i] = new Vector2Int(i * words.Length, 0);
            }
            ranges.SetData(range);
            terms.SetData(term);
            weights.SetData(new[] { 1f });
            _dirtyBuffer.SetData(tiles);
            Dispatch(pixels, ranges, terms, weights, tiles.Length);
        }

        public void Dispose() {
            _atlas.Release();
            Destroy(_atlas);
            _blocks.Release();
            Destroy(_rooms);
            _pixels.Release();
            _tileRanges.Release();
            _terms.Release();
            _weightBuffer.Release();
            _dirtyBuffer.Release();
        }

        static void Destroy(UnityEngine.Object o) {
            if (Application.isPlaying) {
                UnityEngine.Object.Destroy(o);
            } else {
                UnityEngine.Object.DestroyImmediate(o);
            }
        }

        /// <summary>Shows the masks with the switches this far open. Call when one of them moved, and once at first.</summary>
        public void Compose(float[] open) {
            using var marker = s_composeMarker.Auto();
            // Only the doors change the masks: a lamp or the sky changing leaves every tile and room as it is.
            if (_composed && ((ReadOnlySpan<float>)open).SequenceEqual(_open)) return;
            _open = (float[])open.Clone();
            TileVisits += _tiled.Count;
            int dirty = 0;
            for (int t = 0; t < _tiled.Count; t++) {
                BakedGiBake.MaskBlock mask = _tiled[t];
                if (mask.Switches.Length == 0) continue;
                bool changed = !_composed;
                for (int v = 0; v < mask.Tiles.Length; v++) {
                    float weight = Weight(mask.Switches, v, open);
                    ref float current = ref _weights[_firstWeight[t] + v];
                    if (current != weight) {
                        current = weight;
                        changed = true;
                    }
                }
                if (changed) {
                    _dirty[dirty++] = t;
                }
            }
            if (dirty > 0) {
                _weightBuffer.SetData(_weights);
                _dirtyBuffer.SetData(_dirty, 0, 0, dirty);
                Dispatch(_pixels, _tileRanges, _terms, _weightBuffer, dirty);
            }

            bool rooms = !_composed;
            foreach (BakedGiBake.MaskRoom room in _bake.MaskRooms) {
                float value = 0f;
                for (int v = 0; v < room.Values.Length; v++) {
                    value += Weight(room.Switches, v, open) * room.Values[v];
                }
                var rounded = (byte)Mathf.Clamp(Mathf.RoundToInt(value), 0, 255);
                int at = room.Room * _rooms.width + room.Lamp;
                if (_roomValues[at] != rounded) {
                    _roomValues[at] = rounded;
                    rooms = true;
                }
            }
            if (rooms) {
                _rooms.SetPixelData(_roomValues, 0);
                _rooms.Apply(false);
            }
            _composed = true;
        }

        static float Weight(int[] switches, int variant, float[] open) {
            float weight = 1f;
            for (int bit = 0; bit < switches.Length; bit++) {
                float state = switches[bit] < open.Length ? open[switches[bit]] : 1f;
                weight *= ((variant >> bit) & 1) == 1 ? state : 1f - state;
            }
            return weight;
        }

        public void Bind() {
            Shader.SetGlobalBuffer(Ids.Blocks, _blocks);
            Shader.SetGlobalTexture(Ids.Mask, _atlas);
            Shader.SetGlobalTexture(Ids.Rooms, _rooms);
            Shader.SetGlobalVector(Ids.Size, new Vector4(_bake.Width, _bake.Height, 1f / _atlas.width, 1f / _atlas.height));
            Shader.SetGlobalInteger(Ids.TilesWide, _tilesWide);
            Shader.SetGlobalInteger(Ids.BlocksWide, _bake.BlocksWide);
            Shader.SetGlobalInteger(Ids.On, 1);
        }

        public static void Unbind() => Shader.SetGlobalInteger(Ids.On, 0);

        // URP orders its additional lights per camera: the shader learns which of them is which baked lamp (0: none).
        void FillVisible(UniversalLightData lights) {
            Array.Clear(_visibleIds, 0, _visibleIds.Length);
            var visible = lights.visibleLights;
            for (int i = 0, at = 0; i < visible.Length && at < MaxVisibleLights; i++) {
                if (i == lights.mainLightIndex) {
                    continue;
                }
                Light light = visible[i].light;
                if (light != null && _ids.TryGetValue(light, out int id)) {
                    _visibleIds[at] = id;
                }
                at++;
            }
        }

        static readonly ProfilerMarker s_composeMarker = new ProfilerMarker("Baked GI Masks Compose");
        static readonly ProfilerMarker s_lampsMarker = new ProfilerMarker("Baked GI Lamp Numbers");
        // On the GPU. A name only, so nothing to reset between play sessions.
        [NoAutoStaticsCleanup] static readonly ProfilingSampler s_composeSampler = new ProfilingSampler("Baked GI Compose Masks");

        /// <summary>The pass that tells a camera's shaders which of its lights are baked lamps.</summary>
        public sealed class Pass : ScriptableRenderPass {
            public BakedGiMasks Masks;

            class Data {
                public float[] Ids;
            }

            public Pass() => renderPassEvent = RenderPassEvent.BeforeRendering;

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData) {
                if (Masks == null) {
                    return;
                }
                using var marker = s_lampsMarker.Auto();
                Masks.FillVisible(frameData.Get<UniversalLightData>());
                using var builder = renderGraph.AddUnsafePass<Data>("Baked GI lamps", out Data data);
                data.Ids = Masks._visibleIds;
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (Data pass, UnsafeGraphContext context) =>
                    context.cmd.SetGlobalFloatArray(BakedGiMasks.Ids.Lamps, pass.Ids));
            }
        }

        static class Ids {
            public static readonly int Blocks = Shader.PropertyToID("_BakedGiMaskBlocks");
            public static readonly int Mask = Shader.PropertyToID("_BakedGiMask");
            public static readonly int Rooms = Shader.PropertyToID("_BakedGiLampRooms");
            public static readonly int Size = Shader.PropertyToID("_BakedGiMaskSize");
            public static readonly int TilesWide = Shader.PropertyToID("_BakedGiMaskTilesWide");
            public static readonly int BlocksWide = Shader.PropertyToID("_BakedGiMaskBlocksWide");
            public static readonly int On = Shader.PropertyToID("_BakedGiMaskOn");
            public static readonly int Lamps = Shader.PropertyToID("_BakedGiLampIds");
        }
    }
}
