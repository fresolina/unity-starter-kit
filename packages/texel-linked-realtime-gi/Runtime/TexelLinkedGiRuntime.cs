using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// The GPU side of a volume (Docs/texel-linked-realtime-gi/design.md, The update): Barringer's light map, one bounce
    /// gathered an update from the last, while anything that lights it changes and until it settles. Each light's direct
    /// light is drawn in white when it is added or moves and kept, and their sum in their colours is made again when one
    /// is switched, dimmed or recoloured, or a door leaf in its reach moves; the sky, the emission groups' scales and how far each
    /// door stands open are read by the bounce itself. What changes slowly, the sun and the sky, bounces once a step (TexelLinkedGiSlow.cs).
    /// Knows nothing about scenes, so tests can drive it with data built by hand.
    /// </summary>
    [AutoStaticsCleanup]
    sealed partial class TexelLinkedGiRuntime : IDisposable {
        /// <summary>The most storage buffers one of the compute passes uses (inject, gather, room light). WebGPU guarantees only 8.</summary>
        public const int StorageBuffers = 8;
        /// <summary>The most bounces gathered after a change; the light usually settles sooner (<see cref="SettledChange"/>).</summary>
        public const int DefaultSettleBounces = 64;
        /// <summary>The change of a light's colour or the sky, as a share of its largest channel, that bounces again: 1 %.</summary>
        public const float Tolerance = 0.01f;

        public const string ComputeResourcePath = "TexelLinkedGi/TexelLinkedGiUpdate";
        const int GroupSize = 64;

        // GPU markers: the whole update, and within it each dispatch, a pyramid level each.
        readonly ProfilingSampler _updateSampler = new ProfilingSampler("TexelLinkedGi.Update");
        readonly ProfilingSampler _outgoingSampler = new ProfilingSampler("TexelLinkedGi.Outgoing");
        readonly ProfilingSampler[] _levelSamplers;
        readonly ProfilingSampler _gatherSampler = new ProfilingSampler("TexelLinkedGi.Gather");
        readonly ProfilingSampler _filterSampler = new ProfilingSampler("TexelLinkedGi.Filter");
        readonly ProfilingSampler _paddingSampler = new ProfilingSampler("TexelLinkedGi.Padding");
        readonly ProfilingSampler _addDirectSampler = new ProfilingSampler("TexelLinkedGi.AddDirect");

        readonly ComputeShader _compute;
        readonly int _outgoingKernel;
        readonly int _levelKernel;
        readonly int[] _levelFirst;
        readonly int _gatherKernel;
        readonly int _paddingKernel;
        readonly int _addDirectKernel;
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
        readonly GraphicsBuffer _direct;
        readonly GraphicsBuffer _groupScales;
        readonly float[] _scales;
        readonly Vector4[] _skyVectors = new Vector4[3];
        readonly Vector4[] _newSky = new Vector4[3];
        readonly List<DrawnLight> _lights = new List<DrawnLight>();
        readonly TexelLinkedGiLights.Source[] _one = new TexelLinkedGiLights.Source[1];
        bool _combine;
        bool _scalesChanged;
        bool _filter = true;
        readonly int _filterKernel;
        readonly GraphicsBuffer _shown;

        /// <summary>A light's direct light as drawn once, in white, and what of it no leaf changes.</summary>
        internal sealed class LightDrawing {
            /// <summary>The light as it was drawn.</summary>
            public TexelLinkedGiLights.Source Source;
            public GraphicsBuffer Direct;
            /// <summary>Its flux per node, before it is spread, from its view outside the box a leaf moves in; whether it is made, and the box.</summary>
            public GraphicsBuffer Rest;
            public bool HasRest;
            public Bounds Part;

            public void Release() {
                Direct?.Release();
                Rest?.Release();
                Direct = Rest = null;
            }
        }

        /// <summary>A light the runtime keeps the direct light of, drawn in white, and the colour it is summed in.</summary>
        public sealed class DrawnLight {
            /// <summary>The light as it was last drawn; one on its way, as in the drawing it comes from.</summary>
            public TexelLinkedGiLights.Source Source => Drawn.Source;
            /// <summary>Its colour as summed: linear, times intensity and Indirect Multiplier; zero while it is off.</summary>
            public Vector3 Colour { get; internal set; }
            /// <summary>Its colour as last set: summed at the next bounce for a slow change, if it differs too little to bounce by itself.</summary>
            internal Vector3 Wanted;
            /// <summary>Its drawing; of a directional light on its way, the one it comes from.</summary>
            internal LightDrawing Drawn = new LightDrawing();
            /// <summary>Of a directional light on its way: where it is, the drawing it goes to, and whether that is still to be made.</summary>
            internal TexelLinkedGiTurning Turning;
            internal TexelLinkedGiLights.Source Now;
            internal LightDrawing Ahead;
            internal bool DrawAhead;
            /// <summary>How much of <see cref="Ahead"/> there is in the sum of the lights; the rest is of <see cref="Drawn"/>.</summary>
            internal float Summed;
            /// <summary>Whether all of it is to be drawn again, where it is now.</summary>
            internal bool Draw;
            /// <summary>Whether a leaf in its range moved since it was drawn, and the box of where it was and is.</summary>
            internal bool HasMoved;
            internal Bounds Moved;

            internal void Release() {
                Drawn.Release();
                Ahead?.Release();
            }
        }

        /// <param name="leaves">Per opening, in the bake's order, its door's leaf; none: shut doors send nothing back.</param>
        public TexelLinkedGiRuntime(ComputeShader compute, TexelLinkedGiData data, Leaf[] leaves = null) : this(compute, data, leaves, FewestTriangles) { }

        /// <param name="fewestTriangles">The fewest triangles of a block (TexelLinkedGiBlocks.cs): fewer for a test's small scene.</param>
        internal TexelLinkedGiRuntime(ComputeShader compute, TexelLinkedGiData data, Leaf[] leaves, int fewestTriangles) {
            leaves ??= Array.Empty<Leaf>();
            _compute = compute;
            _outgoingKernel = compute.FindKernel("CSOutgoing");
            _levelKernel = compute.FindKernel("CSLevel");
            _gatherKernel = compute.FindKernel("CSGather");
            _paddingKernel = compute.FindKernel("CSPadding");
            _filterKernel = compute.FindKernel("CSFilter");
            _addDirectKernel = compute.FindKernel("CSAddDirect");
            TexelCount = data.TexelCount;
            NodeCount = data.NodeCount;
            // One node past the bake's sends nothing: what a link through a door to the sky reads.
            (uint[] links, uint[] linkBlocks) = LinksWithSkyDoors(data, leaves, NodeCount);
            LinkSlots = links.Length / 2;
            PaddingCount = data.PaddingCount;
            _levelFirst = Array.ConvertAll(data.LevelFirst, first => (int)first);
            _levelSamplers = LevelSamplers("TexelLinkedGi.Level");
            _pushDownSamplers = LevelSamplers("TexelLinkedGi.PushDown");

            _positions = Buffer(data.TexelPositions, 16);
            _albedo = Buffer(data.TexelAlbedo, 8);
            _emission = Buffer(data.TexelEmission, 8);
            _sky = Buffer(data.TexelSky, 8);
            _pixels = Buffer(data.TexelPixels, 4);
            _links = Buffer(links, 8);
            _linkBlocks = Buffer(linkBlocks, 8);
            _nodeChildren = Buffer(data.NodeChildren, 8);
            _padding = Buffer(data.Padding, 8);
            // The light starts dark, and the first updates bounce it in; a new buffer holds whatever was in that memory
            // before, not zeros.
            _incoming = Buffer(new uint[Mathf.Max(TexelCount, 1) * 2], 8);
            _outgoing = Buffer(new uint[(NodeCount + 1) * 2], 8);
            _direct = Buffer(new Vector4[Mathf.Max(TexelCount, 1)], 16);
            _shown = Buffer(new uint[Mathf.Max(TexelCount, 1) * 2], 8);
            _scales = new float[Mathf.Max(data.EmissionGroupCount, 1)];
            Array.Fill(_scales, 1f);
            _groupScales = Buffer(_scales, 4);

            LightTexture = new RenderTexture(Mathf.Max(data.AtlasWidth, 1), Mathf.Max(data.AtlasHeight, 1), 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) {
                name = "TexelLinkedGi Light",
                enableRandomWrite = true,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
            };
            CreateLightTexture(null);
            CreateInjection(data, fewestTriangles);
            CreateDoors(data, leaves);
            CreateScheduler(data);
            CreateLeaves(leaves);
            CreateProbes(data);
            // The first updates write the light texture from the light, and bounce it with the lights as they are found.
            Work();
        }

        public int TexelCount { get; }
        public int NodeCount { get; }
        /// <summary>Link slots in all, empty ones included.</summary>
        public int LinkSlots { get; }
        public int PaddingCount { get; }
        /// <summary>The indirect light per texel, read by Texel Linked GI/Lit through UV1.</summary>
        public RenderTexture LightTexture { get; }
        /// <summary>Whether the last <see cref="Record"/> had to make the light texture again, so that its memory is another.</summary>
        public bool LightTextureMadeAgain { get; private set; }
        /// <summary>The most bounces gathered after a change, where the light does not settle before or cannot be read back.</summary>
        public int SettleBounces { get; set; } = DefaultSettleBounces;
        /// <summary>
        /// Whether the light shown is blended with each texel's neighbours on its own chart and side (TexelLinkedGiUpdate's
        /// CSFilter), evening out blotches between neighbours; the bounce itself is not. A change shows at the next gather.
        /// </summary>
        public bool Filter {
            get => _filter;
            set {
                if (_filter != value) {
                    _filter = value;
                    Work();
                }
            }
        }
        /// <summary>
        /// The most bounces still to gather; 0 once settled, and an update then dispatches nothing. While light changes slowly there is always some,
        /// and only the updates of its steps bounce.
        /// </summary>
        public int WorkLeft { get; private set; }
        /// <summary>Gathers dispatched so far, a bounce each: for tests and the cost script.</summary>
        public int Gathers { get; private set; }
        /// <summary>Lights drawn whole so far; only where a leaf moved: <see cref="PartDraws"/>.</summary>
        public int Draws { get; private set; }
        public IReadOnlyList<DrawnLight> Lights => _lights;

        /// <summary>Adds a light: drawn at the next update it is on, in white, and summed in its colour.</summary>
        public DrawnLight AddLight(TexelLinkedGiLights.Source source) {
            var light = new DrawnLight();
            light.Colour = light.Wanted = new Vector3(source.Colour.r, source.Colour.g, source.Colour.b);
            MoveLight(light, source);
            _lights.Add(light);
            return light;
        }

        /// <summary>Draws a light again from where it now is, at the next update it is on.</summary>
        public void MoveLight(DrawnLight light, TexelLinkedGiLights.Source source) {
            light.Drawn.Source = light.Now = source;
            light.Turning.Hold(source.Forward);
            light.DrawAhead = false;
            light.Draw = true;
        }

        /// <summary>
        /// Sets the colour a light's direct light is summed in: zero switches it off. A change of more than
        /// <see cref="Tolerance"/>, or to or from zero, bounces the light again; the bounce follows over the next updates.
        /// </summary>
        /// <param name="slowly">Whether the colour changes slowly, as the sun's does: a step then bounces once, unless it is large.</param>
        public void SetColour(DrawnLight light, Vector3 colour, bool slowly = false) {
            Vector3 old = light.Colour;
            light.Wanted = colour;
            float scale = Mathf.Max(MaxAbs(colour), MaxAbs(old)), change = MaxAbs(colour - old);
            bool switched = (MaxAbs(colour) == 0f) != (MaxAbs(old) == 0f);
            if (switched || change > (slowly ? Sudden : Tolerance) * scale) {
                light.Colour = colour;
                _combine = true;
                Work();
            } else {
                _slowDue |= slowly && change > SlowStep * scale;
            }
        }

        public void RemoveLight(DrawnLight light) {
            if (light == null || !_lights.Remove(light)) {
                return;
            }
            light.Release();
            _combine = true;
            Work();
        }

        /// <summary>Sets the sky from URP's ambient probe; a change of more than <see cref="Tolerance"/> bounces it again.</summary>
        /// <param name="slowly">Whether the sky changes slowly, as over a day: a step then bounces once, unless it is large.</param>
        public void SetSky(SHCoefficients sky, bool slowly = false) {
            _newSky[0] = sky.SHAr;
            _newSky[1] = sky.SHAg;
            _newSky[2] = sky.SHAb;
            float change = 0f, scale = 0f;
            for (int c = 0; c < 3; c++) {
                change = Mathf.Max(change, MaxAbs(_newSky[c] - _skyVectors[c]));
                scale = Mathf.Max(scale, Mathf.Max(MaxAbs(_newSky[c]), MaxAbs(_skyVectors[c])));
            }
            if (change > (slowly ? Sudden : Tolerance) * scale) {
                _newSky.CopyTo(_skyVectors, 0);
                Work();
            } else {
                _slowDue |= slowly && change > SlowStep * scale;
            }
        }

        /// <summary>Sets an emission group's scale (group 1 up; group 0, glow in no group, stays 1); a change bounces again.</summary>
        public void SetGroupScale(int group, float scale) {
            if (group <= 0 || group >= _scales.Length || Mathf.Abs(_scales[group] - scale) <= Tolerance * Mathf.Max(_scales[group], scale)) {
                return;
            }
            _scales[group] = scale;
            _scalesChanged = true;
            Work();
        }

        /// <summary>Bounces the light again until it settles, at most <see cref="SettleBounces"/> updates.</summary>
        public void Work() {
            Unsettle();
            WorkLeft = _suddenLeft = Mathf.Max(SettleBounces, 1);
        }

        /// <summary>
        /// Records one update into <paramref name="commands"/>: lights that moved, or a leaf in them, drawn again, the lights' direct light summed
        /// again when one changed, and while there is work, a bounce: the texels' outgoing light from the direct light and the
        /// light they received last update, the pyramid's levels, the gather with the sky, and the padding; then the light of what
        /// reads the probes.
        /// </summary>
        public void Record(CommandBuffer commands) {
            if (TexelCount == 0) {
                return;
            }
            // A render texture is lost with the device (a reset, a driver update, Android pausing): made again and
            // cleared, the next gathers and padding fill it.
            LightTextureMadeAgain = !LightTexture.IsCreated();
            if (LightTextureMadeAgain) {
                CreateLightTexture(commands);
                Work();
            }
            _sinceSlow++;
            _slowBounce = false;
            if (_slowDue) {
                TakeSlowChanges();
            }
            commands.SetComputeIntParam(_compute, Ids.TexelCount, TexelCount);
            commands.SetComputeIntParam(_compute, Ids.PaddingCount, PaddingCount);
            _updateSampler.Begin(commands);
            foreach (DrawnLight light in _lights) {
                // One that is off gives no light to find: it is drawn once it is on.
                if (MaxAbs(light.Colour) == 0f) {
                    light.Draw |= light.HasMoved;
                    continue;
                }
                bool changed = light.Draw;
                if (light.Draw) {
                    MoveLight(light, light.Now);
                    RecordDrawing(commands, light.Drawn);
                    light.Draw = light.HasMoved = false;
                }
                if (light.HasMoved) {
                    // In both drawings of one on its way: it goes on as if no leaf had moved.
                    changed = RecordLeafMoved(commands, light.Drawn, light.Moved);
                    if (light.Turning.OnItsWay && !light.DrawAhead) {
                        changed |= RecordLeafMoved(commands, light.Ahead, light.Moved);
                    }
                    light.HasMoved = false;
                }
                if (light.DrawAhead) {
                    RecordDrawing(commands, light.Ahead);
                    light.DrawAhead = false;
                }
                if (changed) {
                    _combine = true;
                    Work();
                }
            }
            if (_combine) {
                RecordCombine(commands);
                _combine = false;
            }
            if (_scalesChanged) {
                commands.SetBufferData(_groupScales, _scales);
                _scalesChanged = false;
            }
            if (WorkLeft > 0 && Bounces()) {
                RecordBounce(commands);
            }
            RecordReaders(commands);
            RecordRoomLight(commands);
            _updateSampler.End(commands);
        }

        // Draws a light from where the drawing has it, all of it.
        void RecordDrawing(CommandBuffer commands, LightDrawing drawing) {
            drawing.Direct ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(TexelCount, 1), 16) { name = "TexelLinkedGi Light Direct" };
            _one[0] = drawing.Source;
            RecordDraw(commands, drawing.Direct, _one, true);
            drawing.HasRest = false;
            Draws++;
        }

        // One bounce: the texels' outgoing light, the pyramid's levels, the gather, its filter and the padding.
        void RecordBounce(CommandBuffer commands) {
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.Direct, _direct);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.TexelAlbedo, _albedo);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.TexelEmission, _emission);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.GroupScales, _groupScales);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.Incoming, _incoming);
            commands.SetComputeBufferParam(_compute, _outgoingKernel, Ids.WritableOutgoing, _outgoing);
            Dispatch(commands, _outgoingSampler, _outgoingKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
            commands.SetComputeBufferParam(_compute, _levelKernel, Ids.NodeChildren, _nodeChildren);
            commands.SetComputeBufferParam(_compute, _levelKernel, Ids.WritableOutgoing, _outgoing);
            for (int level = 1; level + 1 < _levelFirst.Length; level++) {
                int count = _levelFirst[level + 1] - _levelFirst[level];
                if (count <= 0) {
                    continue;
                }
                commands.SetComputeIntParam(_compute, Ids.LevelFirst, _levelFirst[level]);
                commands.SetComputeIntParam(_compute, Ids.LevelEnd, _levelFirst[level + 1]);
                Dispatch(commands, _levelSamplers[level], _levelKernel, CeilDiv(count, GroupSize), 1, 1);
            }

            RecordDoors(commands);
            RecordRooms(commands);
            commands.SetComputeVectorArrayParam(_compute, Ids.Sky, _skyVectors);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.SkyNow, _skyNow);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.Doorways, _doorways);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.TexelPixels, _pixels);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.TexelRooms, _texelRooms);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.Links, _links);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.LinkBlocks, _linkBlocks);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.Outgoing, _outgoing);
            commands.SetComputeBufferParam(_compute, _gatherKernel, Ids.WritableIncoming, _incoming);
            commands.SetComputeTextureParam(_compute, _gatherKernel, Ids.WritableLight, LightTexture);
            commands.SetComputeIntParam(_compute, Ids.GatherWritesLight, _filter ? 0 : 1);
            Dispatch(commands, _gatherSampler, _gatherKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
            if (_filter) {
                commands.SetComputeIntParam(_compute, Ids.AtlasWidth, _atlasWidth);
                commands.SetComputeBufferParam(_compute, _filterKernel, Ids.Incoming, _incoming);
                commands.SetComputeBufferParam(_compute, _filterKernel, Ids.TexelPixels, _pixels);
                commands.SetComputeBufferParam(_compute, _filterKernel, Ids.TexelRooms, _texelRooms);
                commands.SetComputeBufferParam(_compute, _filterKernel, Ids.PixelTexels, _pixelTexels);
                commands.SetComputeBufferParam(_compute, _filterKernel, Ids.TexelSides, _sides);
                commands.SetComputeBufferParam(_compute, _filterKernel, Ids.WritableShown, _shown);
                commands.SetComputeTextureParam(_compute, _filterKernel, Ids.WritableLight, LightTexture);
                Dispatch(commands, _filterSampler, _filterKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
            }
            _roomLightStale = true;
            _probesStale = true;
            Gathers++;
            WorkLeft--;

            if (PaddingCount > 0) {
                commands.SetComputeBufferParam(_compute, _paddingKernel, Ids.Padding, _padding);
                commands.SetComputeBufferParam(_compute, _paddingKernel, Ids.Incoming, _filter ? _shown : _incoming);
                commands.SetComputeTextureParam(_compute, _paddingKernel, Ids.WritableLight, LightTexture);
                Dispatch(commands, _paddingSampler, _paddingKernel, CeilDiv(PaddingCount, GroupSize), 1, 1);
            }
        }

        // The direct light made again: each light that is on, its white light times its colour; one on its way, that of both its drawings.
        void RecordCombine(CommandBuffer commands) {
            commands.SetComputeBufferParam(_compute, _clearDirectKernel, Ids.WritableDirect, _direct);
            Dispatch(commands, _clearDirectSampler, _clearDirectKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
            foreach (DrawnLight light in _lights) {
                light.Summed = light.Turning.Mix;
                if (MaxAbs(light.Colour) == 0f) {
                    continue;
                }
                RecordAdd(commands, light.Drawn, light.Colour * (1f - light.Summed));
                if (light.Summed > 0f) {
                    RecordAdd(commands, light.Ahead, light.Colour * light.Summed);
                }
            }
        }

        void RecordAdd(CommandBuffer commands, LightDrawing light, Vector3 colour) {
            commands.SetComputeVectorParam(_compute, Ids.LightColour, colour);
            commands.SetComputeBufferParam(_compute, _addDirectKernel, Ids.CachedDirect, light.Direct);
            commands.SetComputeBufferParam(_compute, _addDirectKernel, Ids.WritableDirect, _direct);
            Dispatch(commands, _addDirectSampler, _addDirectKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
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
            return Unpack(words, TexelCount);
        }

        /// <summary>Reads every texel's direct light from the lights back, waiting for the GPU. For tests and debugging only.</summary>
        public Vector3[] ReadDirect() {
            var values = new Vector4[Mathf.Max(TexelCount, 1)];
            _direct.GetData(values);
            var direct = new Vector3[TexelCount];
            for (int t = 0; t < TexelCount; t++) {
                direct[t] = values[t];
            }
            return direct;
        }

        static Vector3[] Unpack(uint[] words, int count) {
            var light = new Vector3[count];
            for (int i = 0; i < count; i++) {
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
            foreach (DrawnLight light in _lights) {
                light.Release();
            }
            _lights.Clear();
            DisposeInjection();
            DisposeProbes();
            _roomLightValues = null;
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

        static float MaxAbs(Vector4 v) => Mathf.Max(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z), Mathf.Abs(v.w));

        static int CeilDiv(int value, int divisor) => Mathf.Max(1, (value + divisor - 1) / divisor);

        void Dispatch(CommandBuffer commands, ProfilingSampler sampler, int kernel, int x, int y, int z) {
            sampler.Begin(commands);
            commands.DispatchCompute(_compute, kernel, x, y, z);
            sampler.End(commands);
        }

        // A sampler per level of the pyramid, level 1 up; the texels, level 0, have none.
        ProfilingSampler[] LevelSamplers(string name) {
            var samplers = new ProfilingSampler[_levelFirst.Length];
            for (int level = 1; level < samplers.Length; level++) {
                samplers[level] = new ProfilingSampler($"{name} {level}");
            }
            return samplers;
        }

        static class Ids {
            public static readonly int TexelPositions = Shader.PropertyToID("_TexelPositions");
            public static readonly int TexelAlbedo = Shader.PropertyToID("_TexelAlbedo");
            public static readonly int TexelEmission = Shader.PropertyToID("_TexelEmission");
            public static readonly int GroupScales = Shader.PropertyToID("_GroupScales");
            public static readonly int TexelSky = Shader.PropertyToID("_TexelSky");
            public static readonly int TexelPixels = Shader.PropertyToID("_TexelPixels");
            public static readonly int NodeCount = Shader.PropertyToID("_NodeCount");
            public static readonly int AtlasWidth = Shader.PropertyToID("_AtlasWidth");
            public static readonly int AtlasHeight = Shader.PropertyToID("_AtlasHeight");
            public static readonly int Direct = Shader.PropertyToID("_Direct");
            public static readonly int WritableDirect = Shader.PropertyToID("_WritableDirect");
            public static readonly int CachedDirect = Shader.PropertyToID("_CachedDirect");
            public static readonly int Flux = Shader.PropertyToID("_Flux");
            public static readonly int InjectIds = Shader.PropertyToID("_Ids");
            public static readonly int PixelTexels = Shader.PropertyToID("_PixelTexels");
            public static readonly int NodeInfo = Shader.PropertyToID("_NodeInfo");
            public static readonly int TexelSides = Shader.PropertyToID("_TexelSides");
            public static readonly int IdsSize = Shader.PropertyToID("_IdsSize");
            public static readonly int IdsSlices = Shader.PropertyToID("_IdsSlices");
            public static readonly int InjectFirst = Shader.PropertyToID("_InjectFirst");
            public static readonly int InjectParts = Shader.PropertyToID("_InjectParts");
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
            public static readonly int PaddingCount = Shader.PropertyToID("_PaddingCount");
            public static readonly int Sky = Shader.PropertyToID("_Sky");
            public static readonly int LinkBlocks = Shader.PropertyToID("_LinkBlocks");
            public static readonly int SkyNow = Shader.PropertyToID("_SkyNow");
            public static readonly int WritableSkyNow = Shader.PropertyToID("_WritableSkyNow");
            public static readonly int OpeningSky = Shader.PropertyToID("_OpeningSky");
            public static readonly int OpeningSkyRanges = Shader.PropertyToID("_OpeningSkyRanges");
            public static readonly int Openness = Shader.PropertyToID("_Openness");
            public static readonly int Doorways = Shader.PropertyToID("_Doorways");
            public static readonly int WritableDoorways = Shader.PropertyToID("_WritableDoorways");
            public static readonly int Leaves = Shader.PropertyToID("_Leaves");
            public static readonly int GatherWritesLight = Shader.PropertyToID("_GatherWritesLight");
            public static readonly int WritableShown = Shader.PropertyToID("_WritableShown");
            public static readonly int TexelRooms = Shader.PropertyToID("_TexelRooms");
            public static readonly int RoomsGathered = Shader.PropertyToID("_RoomsGathered");
            public static readonly int DoorSides = Shader.PropertyToID("_DoorSides");
            public static readonly int DoorTexels = Shader.PropertyToID("_DoorTexels");
            public static readonly int DoorSideCount = Shader.PropertyToID("_DoorSideCount");
            public static readonly int DoorSidesAt = Shader.PropertyToID("_DoorSidesAt");
            public static readonly int RoomFirst = Shader.PropertyToID("_RoomFirst");
            public static readonly int WritableRoomLight = Shader.PropertyToID("_WritableRoomLight");
            public static readonly int ProbePositions = Shader.PropertyToID("_ProbePositions");
            public static readonly int ProbeSky = Shader.PropertyToID("_ProbeSky");
            public static readonly int ProbeLinkRanges = Shader.PropertyToID("_ProbeLinkRanges");
            public static readonly int ProbeLinks = Shader.PropertyToID("_ProbeLinks");
            public static readonly int ProbeDistances = Shader.PropertyToID("_ProbeDistances");
            public static readonly int ProbeFirst = Shader.PropertyToID("_ProbeFirst");
            public static readonly int Probes = Shader.PropertyToID("_Probes");
            public static readonly int WritableProbes = Shader.PropertyToID("_WritableProbes");
            public static readonly int ReaderPlaces = Shader.PropertyToID("_ReaderPlaces");
            public static readonly int WritableReaders = Shader.PropertyToID("_WritableReaders");
            public static readonly int ProbeCount = Shader.PropertyToID("_ProbeCount");
            public static readonly int ReaderCount = Shader.PropertyToID("_ReaderCount");
            public static readonly int Exterior = Shader.PropertyToID("_Exterior");
        }
    }
}
