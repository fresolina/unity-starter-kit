using System;
using System.Collections.Generic;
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
        // Added to the main light's number while it also casts realtime shadows: objects with no texels then leave it to those.
        const int RealtimeShadows = 1 << 16;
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
        // Per sun, where it was baked: one that has turned since is left to its realtime shadows.
        readonly Dictionary<Light, BakedGiPlacement> _suns = new Dictionary<Light, BakedGiPlacement>();
        int _mainId;
        bool _composed;

        public int TileCount => _tiled.Count;
        /// <summary>The composed tiles.</summary>
        public RenderTexture Atlas => _atlas;

        public BakedGiMasks(BakedGiBake bake, Light[] lights) {
            _bake = bake;
            for (int i = 0; i < bake.MaskLamps.Length; i++) {
                int light = bake.MaskLamps[i];
                if (light >= 0 && light < lights.Length && lights[light] != null) {
                    _ids[lights[light]] = i + 1;
                    BakedGiBake.Layer layer = Array.Find(bake.Layers, l => l.Source == BakedGiBake.Source.Light && l.Index == light);
                    if (layer != null && layer.Placement.Type == LightType.Directional) {
                        _suns[lights[light]] = layer.Placement;
                    }
                }
            }

            // Per block of the light texture, for its lamps and then its suns: which they are, their tile (0: none) or their one
            // value each.
            var index = new uint[bake.BlocksWide * bake.BlocksHigh * 8];
            int weights = 0, stored = 0;
            var firstWeight = new List<int>();
            foreach (BakedGiBake.MaskBlock mask in bake.MaskBlocks) {
                int at = mask.Block * 8 + (mask.Suns ? 4 : 0);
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

            _pixels = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, stored) * Tile * Tile, 4) { name = "Baked GI mask tiles" };
            var ranges = new Vector2Int[Mathf.Max(1, _tiled.Count)];
            var terms = new Vector2Int[Mathf.Max(1, stored)];
            int term = 0;
            var words = new uint[Tile * Tile];
            for (int t = 0; t < _tiled.Count; t++) {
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

            int lamps = Mathf.Max(1, bake.MaskLamps.Length), rooms = Mathf.Max(1, bake.RoomCount);
            _roomValues = new byte[lamps * rooms];
            _rooms = new Texture2D(lamps, rooms, GraphicsFormat.R8_UNorm, TextureCreationFlags.None) {
                name = "Baked GI lamps per room", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
            };

            _compute = Resources.Load<ComputeShader>(ComputePath);
            _kernel = _compute.FindKernel("ComposeMask");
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
            int dirty = 0;
            for (int t = 0; t < _tiled.Count; t++) {
                BakedGiBake.MaskBlock mask = _tiled[t];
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
                _compute.SetBuffer(_kernel, "_Pixels", _pixels);
                _compute.SetBuffer(_kernel, "_Tiles", _tileRanges);
                _compute.SetBuffer(_kernel, "_Terms", _terms);
                _compute.SetBuffer(_kernel, "_Weights", _weightBuffer);
                _compute.SetBuffer(_kernel, "_Dirty", _dirtyBuffer);
                _compute.SetTexture(_kernel, "_Result", _atlas);
                _compute.SetInt("_TilesWide", _tilesWide);
                // A dispatch has at most 65535 groups a side: far more tiles than an atlas holds.
                _compute.Dispatch(_kernel, Tile, dirty, 1);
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

        // A light's number among the masks, 0 for none: for a sun only while it is where it was baked.
        int IdOf(Light light) {
            if (light == null || !_ids.TryGetValue(light, out int id)) {
                return 0;
            }
            return _suns.TryGetValue(light, out BakedGiPlacement baked) && BakedGiPlacement.Moved(baked, BakedGiPlacement.Of(light)) ? 0 : id;
        }

        // URP orders its additional lights per camera: the shader learns which of them is which baked light, and which the
        // main light is.
        void FillVisible(UniversalLightData lights) {
            Array.Clear(_visibleIds, 0, _visibleIds.Length);
            _mainId = 0;
            var visible = lights.visibleLights;
            for (int i = 0, at = 0; i < visible.Length; i++) {
                Light light = visible[i].light;
                if (i == lights.mainLightIndex) {
                    _mainId = IdOf(light);
                    if (_mainId != 0 && light.shadows != LightShadows.None
                        && GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset { supportsMainLightShadows: true }) {
                        _mainId |= RealtimeShadows;
                    }
                } else if (at < MaxVisibleLights) {
                    _visibleIds[at++] = IdOf(light);
                }
            }
        }

        /// <summary>The pass that tells a camera's shaders which of its lights are baked lamps.</summary>
        public sealed class Pass : ScriptableRenderPass {
            public BakedGiMasks Masks;

            class Data {
                public float[] Ids;
                public float MainId;
            }

            public Pass() => renderPassEvent = RenderPassEvent.BeforeRendering;

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData) {
                if (Masks == null) {
                    return;
                }
                Masks.FillVisible(frameData.Get<UniversalLightData>());
                using var builder = renderGraph.AddUnsafePass<Data>("Baked GI lamps", out Data data);
                data.Ids = Masks._visibleIds;
                data.MainId = Masks._mainId;
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (Data pass, UnsafeGraphContext context) => {
                    context.cmd.SetGlobalFloatArray(BakedGiMasks.Ids.Lamps, pass.Ids);
                    context.cmd.SetGlobalFloat(BakedGiMasks.Ids.MainLight, pass.MainId);
                });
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
            public static readonly int MainLight = Shader.PropertyToID("_BakedGiMainLampId");
        }
    }
}
