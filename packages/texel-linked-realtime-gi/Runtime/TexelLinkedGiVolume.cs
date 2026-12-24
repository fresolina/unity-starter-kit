using System;
using System.Collections.Generic;
using System.IO;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// Texel Linked Realtime GI for the static geometry in a box: diffuse light that bounces between surfaces, from lights
    /// that can all move and change. Bake it in the Editor (the Bake button): the bake stores how the surfaces see each
    /// other and the sky, never light. At runtime the lights are injected and the light is gathered once per frame on
    /// the GPU, and materials using Texel Linked GI/Lit read it as their ambient light. See Docs/texel-linked-realtime-gi/design.md.
    /// </summary>
    [AutoStaticsCleanup]
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Rendering/Texel Linked GI Volume")]
    public sealed partial class TexelLinkedGiVolume : MonoBehaviour {
        /// <summary>The global keyword that makes Texel Linked GI/Lit read the light texture.</summary>
        public const string Keyword = "_TEXEL_LINKED_GI";

        // How often the scene is searched for reflection probes to render, in frames.
        const int ProbeSearchInterval = 60;

        static readonly List<TexelLinkedGiVolume> s_volumes = new List<TexelLinkedGiVolume>();

        // The main thread's time; the GPU's is by dispatch, in TexelLinkedGiRuntime.
        [NoAutoStaticsCleanup] static readonly ProfilerMarker s_updateMarker = new ProfilerMarker("Texel Linked GI Update"); // A name only.
        [NoAutoStaticsCleanup] static readonly ProfilerMarker s_lightsMarker = new ProfilerMarker("Texel Linked GI Find Lights"); // A name only.
        [NoAutoStaticsCleanup] static readonly ProfilerMarker s_doorsMarker = new ProfilerMarker("Texel Linked GI Find Doors"); // A name only.
        [NoAutoStaticsCleanup] static readonly ProfilerMarker s_readersMarker = new ProfilerMarker("Texel Linked GI Find Readers"); // A name only.
        [NoAutoStaticsCleanup] static readonly ProfilerMarker s_viewMarker = new ProfilerMarker("Texel Linked GI Rooms In View"); // A name only.
        [NoAutoStaticsCleanup] static readonly ProfilerMarker s_probesMarker = new ProfilerMarker("Texel Linked GI Reflection Probes"); // A name only.
        [NoAutoStaticsCleanup] static readonly ProfilerMarker s_recordMarker = new ProfilerMarker("Texel Linked GI Record"); // A name only.

        [Header("Bake")]
        [Tooltip("The size of the box, centred on this object and aligned with the world's axes, whose static geometry " +
            "(renderers with Contribute Global Illumination) is baked.")]
        [SerializeField] Vector3 _size = new Vector3(10f, 5f, 10f);

        [Tooltip("The size of a light texel on a surface, in metres. Each renderer's Scale In Lightmap scales it.")]
        [SerializeField, Min(0.05f)] float _texelSize = 0.25f;

        [Tooltip("The size of a light texel on surfaces outside every room (no Texel Linked GI Room holds them), in metres: " +
            "bounce light outdoors is soft, so coarser texels cost less for the same look.")]
        [SerializeField, Min(0.05f)] float _exteriorTexelSize = 1f;

        [Tooltip("Rays traced from each texel at bake time. More gives less noise in how surfaces see each other and a " +
            "slower bake.")]
        [SerializeField, Range(64, 16384)] int _raysPerTexel = 4096;

        [Tooltip("The most links a texel keeps to the surfaces it sees, at most 64, what a Quest 3 gathers in its frame. Fewer " +
            "cost less at runtime; past them, the weakest links are coarsened, so far surfaces are seen through larger patches.")]
        [SerializeField, Range(8, 64)] int _linkBudget = 64;

        [Tooltip("How widely each ray's hit is spread over the surface it lands on, against how far apart the rays land " +
            "there. More gives coarser links, fewer of them and smoother light; less, sharper bounce and more noise.")]
        [SerializeField, Range(0.25f, 8f)] float _smoothing = 1f;

        [Tooltip("How far contact occlusion looks for surfaces near a point, in metres: the dark line where a box meets the " +
            "floor, finer than the texels. Larger gives broader bands, which the texels' own links already darken.")]
        [SerializeField, Range(0.02f, 0.5f)] float _occlusionRadius = 0.12f;

        [Header("Reading")]
        [Tooltip("Blend each texel's bounce light with its neighbours' on the same surface, as it is shown: evens out blotches " +
            "between neighbouring texels, at one pass over the texels while the light changes. Never across a corner or a wall's foot.")]
        [SerializeField] bool _filterLight = true;

        [Tooltip("Scale the reflections to the light received, so a closed room does not mirror the bright sky " +
            "(Docs/texel-linked-realtime-gi/design.md, Reading the light). It evaluates the reflection probes a second time per pixel; off, " +
            "the reflections are the probes' as they are.")]
        [SerializeField] bool _reflectionsFollowLight = true;

        [Tooltip("In Play mode, render the reflection probes in the box that are of type Custom and have no cubemap, into memory: " +
            "once the light shows, and again when it has changed (Docs/texel-linked-realtime-gi/design.md, Reflection probes).")]
        [SerializeField] bool _captureReflectionProbes = true;

        [Tooltip("Darken the light where surfaces meet, finer than the texels (Docs/texel-linked-realtime-gi/design.md, Ambient " +
            "occlusion). Off, the shader skips its fetch.")]
        [SerializeField] bool _contactOcclusion = true;

        [Tooltip("The power contact occlusion is raised to: more deepens the seams and keeps open floor open.")]
        [SerializeField, Range(0.5f, 4f)] float _occlusionStrength = 2f;

        [Tooltip("How much contact occlusion darkens the lights' direct light too, as URP's SSAO does by its Direct Lighting " +
            "Strength: where a lamp lights a table leg, the bounce is too small a part of what shows for contact shading to read.")]
        [SerializeField, Range(0f, 1f)] float _occlusionOnDirect = 0.5f;

        [Header("Baked")]
        [Tooltip("The baked occlusion and materials, written by Bake. It holds no light.")]
        [SerializeField] TextAsset _bakedData;

        [SerializeField, HideInInspector] MeshRenderer[] _receivers = Array.Empty<MeshRenderer>();
        [SerializeField, HideInInspector] Vector4[] _receiverRects = Array.Empty<Vector4>();
        // The emission groups, group 1 first, in the order the bake gave them their numbers.
        [SerializeField, HideInInspector] TexelLinkedGiEmission[] _emissionGroups = Array.Empty<TexelLinkedGiEmission>();
        // The openings in the order the bake gave them their numbers, which the links' paths name.
        [SerializeField, HideInInspector] TexelLinkedGiOpening[] _openings = Array.Empty<TexelLinkedGiOpening>();
        // Per opening, the room in front of it and the room behind it.
        [SerializeField, HideInInspector] Vector2Int[] _openingRooms = Array.Empty<Vector2Int>();
        // Per opening, the albedo of its door's leaf, linear, as the bake works out a surface's; black for no door. None: a volume
        // baked before they were kept, whose shut doors send no light back.
        [SerializeField, HideInInspector] Vector3[] _leafAlbedos = Array.Empty<Vector3>();
        // The rooms' boxes in the world, with the numbers the bake gave the rooms. None: a volume baked before they were kept.
        [SerializeField, HideInInspector] TexelLinkedGiView.RoomBox[] _roomBoxes = Array.Empty<TexelLinkedGiView.RoomBox>();

        TexelLinkedGiRuntime _runtime;
        TexelLinkedGiLights _lights;
        TexelLinkedGiDoors _doors;
        TexelLinkedGiView _view;
        TexelLinkedGiReaders _readers;
        TexelLinkedGiReflectionCaptures _captures;
        TexelLinkedGiStreams _streams;
        TexelLinkedGiLightmaps.Entry _lightmap;
        int _sinceProbeSearch;
        // The frame the light was last updated in.
        int _updatedFrame = -1;
        // The buffer and count of readers last given to the shader.
        GraphicsBuffer _boundReaders;
        int _boundReaderCount;
        CommandBuffer _commands;
        TexelLinkedGiEdgePixels _edgePixels;
        GraphicsBuffer _rects;
        Texture2D _ao;
        GraphicsBuffer _aoTable;
        int _lightWidth;
        int _lightHeight;


        /// <summary>The box whose static geometry is baked, in world space.</summary>
        public Bounds Bounds => new Bounds(transform.position, _size);
        public float TexelSize => _texelSize;
        public float ExteriorTexelSize => _exteriorTexelSize;
        public int RaysPerTexel => _raysPerTexel;
        public int LinkBudget => _linkBudget;
        public float Smoothing => _smoothing;
        public float OcclusionRadius => _occlusionRadius;
        public TextAsset BakedData => _bakedData;

        /// <summary>Whether Texel Linked GI/Lit scales the environment reflection to the light a surface receives.</summary>
        public bool ReflectionsFollowLight {
            get => _reflectionsFollowLight;
            set { _reflectionsFollowLight = value; BindGlobals(); }
        }

        /// <summary>
        /// Whether Play mode renders the reflection probes in the box that are of type Custom and have no cubemap. Off, they have none.
        /// </summary>
        public bool CaptureReflectionProbes {
            get => _captureReflectionProbes;
            set => _captureReflectionProbes = value;
        }

        /// <summary>
        /// Renders those probes again: for a change that leaves the light as it was, such as an object moved or a new material.
        /// </summary>
        public void RecaptureReflectionProbes() => _captures?.Invalidate();

        /// <summary>What a volume holds and what it has done since it was loaded, for measuring.</summary>
        public struct UpdateCounts {
            public int Texels;
            public int Nodes;
            /// <summary>Link slots in all, empty ones included: what a gather reads.</summary>
            public int LinkSlots;
            public int PaddingPixels;
            public int Probes;
            /// <summary>Renderers without texels that take their light from the probes: in a room, and outdoors near an opening to one.</summary>
            public int ProbeReaders;
            /// <summary>Bounces gathered, at most one a frame.</summary>
            public int Bounces;
            /// <summary>Lights drawn to find where their light falls.</summary>
            public int LightDraws;
            /// <summary>Reflection probes rendered.</summary>
            public int ReflectionCaptures;
            /// <summary>Whether the light is at rest: nothing is left to bounce, not even what a slow change has left for later.</summary>
            public bool Settled;
        }

        /// <summary>See <see cref="UpdateCounts"/>; all zero while no baked data is loaded.</summary>
        public UpdateCounts Counts => _runtime == null ? default : new UpdateCounts {
            Texels = _runtime.TexelCount,
            Nodes = _runtime.NodeCount,
            LinkSlots = _runtime.LinkSlots,
            PaddingPixels = _runtime.PaddingCount,
            Probes = _runtime.ProbeCount,
            ProbeReaders = _runtime.ReaderCount,
            Bounces = _runtime.Gathers,
            LightDraws = _runtime.Draws,
            ReflectionCaptures = _captures?.Count ?? 0,
            Settled = _runtime.WorkLeft == 0,
        };

        /// <summary>True when baked data is loaded and the light is being updated.</summary>
        public bool IsRunning => _runtime != null;
        internal TexelLinkedGiRuntime Runtime => _runtime;
        internal IReadOnlyList<MeshRenderer> Receivers => _receivers;

        /// <summary>
        /// Whether a renderer has texels of its own in the bake, so that a shader that reads lightmaps shows its light. All others, moving
        /// objects among them, need Texel Linked GI/Lit to take the light of the room they stand in.
        /// </summary>
        public bool HasTexels(MeshRenderer renderer) => renderer != null && Array.IndexOf(_receivers, renderer) >= 0;

        /// <summary>The volume Texel Linked GI/Lit reads: the first enabled one with its data loaded, or null.</summary>
        internal static TexelLinkedGiVolume Active {
            get {
                foreach (TexelLinkedGiVolume volume in s_volumes) {
                    if (volume._runtime != null) {
                        return volume;
                    }
                }
                return null;
            }
        }

        /// <summary>Replaces the baked data and the renderers that read it, and loads them. Called by the bake.</summary>
        internal void SetBaked(TextAsset data, MeshRenderer[] receivers, Vector4[] rects, TexelLinkedGiEmission[] groups, TexelLinkedGiOpening[] openings,
            Vector2Int[] openingRooms, Vector3[] leafAlbedos, TexelLinkedGiView.RoomBox[] roomBoxes) {
            Unload();
            _bakedData = data;
            _receivers = receivers;
            _receiverRects = rects;
            _emissionGroups = groups ?? Array.Empty<TexelLinkedGiEmission>();
            _openings = openings ?? Array.Empty<TexelLinkedGiOpening>();
            _openingRooms = openingRooms ?? Array.Empty<Vector2Int>();
            _leafAlbedos = leafAlbedos ?? Array.Empty<Vector3>();
            _roomBoxes = roomBoxes ?? Array.Empty<TexelLinkedGiView.RoomBox>();
            if (isActiveAndEnabled) {
                Load();
            }
        }

        void OnEnable() {
            s_volumes.Add(this);
            RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            Load();
        }

        void OnDisable() {
            RenderPipelineManager.beginContextRendering -= OnBeginContextRendering;
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            s_volumes.Remove(this);
            Unload();
        }

        // Not while a camera renders, as a probe's faces are cameras of their own. Not in Edit mode, where Unity renders no faces for a
        // request while only the Scene view redraws.
        void Update() {
            if (_runtime == null || !Application.isPlaying || !_captureReflectionProbes || Active != this) {
                _captures?.Clear();
                _captures = null;
                return;
            }
            using var marker = s_probesMarker.Auto();
            if (_captures == null) {
                _captures = new TexelLinkedGiReflectionCaptures(_runtime, _roomBoxes);
                _sinceProbeSearch = ProbeSearchInterval;
            }
            if (++_sinceProbeSearch >= ProbeSearchInterval) {
                _sinceProbeSearch = 0;
                _captures.Find(Bounds);
            }
            _captures.Step(Time.realtimeSinceStartupAsDouble);
        }

        /// <summary>Gives the doors' leaves back their own light probes until the next frame: while the scene is saved.</summary>
        internal void ReleaseLeaves() => _doors?.Release();

        void Load() {
            if (_bakedData == null) {
                return;
            }
            if (!SystemInfo.supportsComputeShaders) {
                Debug.LogWarning("Texel Linked GI needs compute shaders, which this platform does not support.", this);
                return;
            }
            if (SystemInfo.maxComputeBufferInputsCompute < TexelLinkedGiRuntime.StorageBuffers) {
                Debug.LogWarning($"Texel Linked GI needs {TexelLinkedGiRuntime.StorageBuffers} storage buffers in a compute shader, and "
                    + $"this device has {SystemInfo.maxComputeBufferInputsCompute}. It stays off.", this);
                return;
            }
            var compute = Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath);
            if (compute == null) {
                Debug.LogError("Texel Linked GI could not load its compute shader from Resources/TexelLinkedGi.", this);
                return;
            }
            TexelLinkedGiData data;
            try {
                data = Decode(_bakedData);
            } catch (InvalidDataException e) {
                Debug.LogError($"{name}: {e.Message}", this);
                return;
            }
            var leaves = new TexelLinkedGiRuntime.Leaf[_openingRooms.Length];
            for (int i = 0; i < leaves.Length; i++) {
                leaves[i] = new TexelLinkedGiRuntime.Leaf {
                    Rooms = _openingRooms[i], Albedo = i < _leafAlbedos.Length ? _leafAlbedos[i] : Vector3.zero,
                    Doorway = i < _openings.Length && _openings[i] != null && _openings[i].IsDoor ? new TexelLinkedGiDoorway(_openings[i]) : default,
                };
            }
            _runtime = new TexelLinkedGiRuntime(compute, data, leaves);
            _runtime.Filter = _filterLight;
            _lights = new TexelLinkedGiLights(_runtime, _emissionGroups);
            _doors = new TexelLinkedGiDoors(_runtime, _openings, _openingRooms);
            // Without the rooms' boxes, which rooms the cameras see is unknown, and every room gathers every update.
            _view = _roomBoxes.Length > 0 ? new TexelLinkedGiView(_roomBoxes, _openings, _openingRooms, data.RoomCount) : null;
            // Nor is it then known which room a reader stands in.
            _readers = _roomBoxes.Length > 0 && data.ProbeCount > 0
                ? new TexelLinkedGiReaders(_runtime, _roomBoxes, _openings, _openingRooms, data.RoomCount, Bounds, _receivers, (uint)_receivers.Length + 1u) : null;
            // No name: a named buffer adds a marker of its own, which the GPU markers inside it do not nest in
            // (ProfilingScope's remarks). The update's marker names it instead.
            _commands = new CommandBuffer();

            // Index 0 is no rect, so a renderer whose user value Unity left at 0 keeps URP's ambient light.
            var rects = new Vector4[_receivers.Length + 1];
            for (int i = 0; i < _receivers.Length && i < _receiverRects.Length; i++) {
                rects[i + 1] = _receiverRects[i];
            }
            _streams = new TexelLinkedGiStreams(_receivers, data);
            var lit = new List<MeshRenderer>();
            var litRects = new List<Vector4>();
            foreach ((MeshRenderer receiver, int index) in _streams.Readers) {
                if (index < _receiverRects.Length) {
                    lit.Add(receiver);
                    litRects.Add(_receiverRects[index]);
                }
            }
            _lightmap = TexelLinkedGiLightmaps.Add(_runtime.LightTexture, lit.ToArray(), litRects.ToArray());
            _updatedFrame = -1;
            _rects = new GraphicsBuffer(GraphicsBuffer.Target.Structured, rects.Length, 16);
            _rects.SetData(rects);
            _lightWidth = Mathf.Max(data.AtlasWidth, 1);
            _lightHeight = Mathf.Max(data.AtlasHeight, 1);
            _ao = TexelLinkedGiOcclusion.Pages(data.AoPixels, data.AoBytes(), _lightWidth, _lightHeight, false, out uint[] table);
            _aoTable = new GraphicsBuffer(GraphicsBuffer.Target.Structured, table.Length, 4) { name = "Texel Linked GI occlusion table" };
            _aoTable.SetData(table);
            BindGlobals();
        }

        void Unload() {
            TexelLinkedGiLightmaps.Remove(_lightmap);
            _lightmap = null;
            _streams?.Release();
            _streams = null;
            _doors?.Release();
            _readers?.Release();
            _readers = null;
            _boundReaders = null;
            _captures?.Clear();
            _captures = null;
            _runtime?.Dispose();
            _runtime = null;
            _lights = null;
            _doors = null;
            _view = null;
            _rects?.Release();
            _rects = null;
            _aoTable?.Release();
            _aoTable = null;
            if (_ao != null) {
                DestroyImmediate(_ao);
                _ao = null;
            }
            _commands?.Release();
            _commands = null;
            BindGlobals();
        }

#if UNITY_EDITOR
        // Decoded data kept in the Editor across Play mode, by asset and its contents' hash: entering Play mode decoded the
        // file again each time, which took most of Baked GI's entry time. Kept on entering Play mode, which reloads no
        // domain: that is what it is for.
        [NoAutoStaticsCleanup] static readonly Dictionary<string, (Hash128 hash, TexelLinkedGiData data)> s_decoded =
            new Dictionary<string, (Hash128, TexelLinkedGiData)>();
#endif

        // The data in a baked asset, from the Editor's cache where it was decoded before.
        static TexelLinkedGiData Decode(TextAsset asset) {
#if UNITY_EDITOR
            string path = UnityEditor.AssetDatabase.GetAssetPath(asset);
            if (!string.IsNullOrEmpty(path)) {
                Hash128 hash = UnityEditor.AssetDatabase.GetAssetDependencyHash(path);
                if (s_decoded.TryGetValue(path, out (Hash128 hash, TexelLinkedGiData data) cached) && cached.hash == hash) {
                    return cached.data;
                }
                TexelLinkedGiData decoded = TexelLinkedGiData.FromBytes(asset.bytes);
                s_decoded[path] = (hash, decoded);
                return decoded;
            }
#endif
            return TexelLinkedGiData.FromBytes(asset.bytes);
        }

        /// <summary>Points Texel Linked GI/Lit at the active volume's light, or turns its keyword off when there is none.</summary>
        internal static void BindGlobals() {
            TexelLinkedGiVolume active = Active;
            if (active == null) {
                Shader.DisableKeyword(Keyword);
                return;
            }
            Shader.SetGlobalTexture(Ids.Light, active._runtime.LightTexture);
            Shader.SetGlobalBuffer(Ids.Rects, active._rects);
            Shader.SetGlobalInteger(Ids.RectCount, active._rects.count);
            active._boundReaders = active._runtime.ReaderLight;
            active._boundReaderCount = active._runtime.ReaderCount;
            Shader.SetGlobalBuffer(Ids.Readers, active._boundReaders);
            Shader.SetGlobalInteger(Ids.ReaderCount, active._boundReaderCount);
            Shader.SetGlobalInteger(Ids.ReflectionsFollowLight, active._reflectionsFollowLight ? 1 : 0);
            Shader.SetGlobalTexture(Ids.Ao, active._ao);
            Shader.SetGlobalBuffer(Ids.AoTable, active._aoTable);
            Shader.SetGlobalVector(Ids.AoSize, new Vector4(active._lightWidth, active._lightHeight, 1f / active._ao.width, 1f / active._ao.height));
            Shader.SetGlobalInteger(Ids.AoBlocksWide, TexelLinkedGiOcclusion.BlocksWide(active._lightWidth));
            Shader.SetGlobalInteger(Ids.AoPagesWide, active._ao.width / TexelLinkedGiOcclusion.PageSide);
            Shader.SetGlobalInteger(Ids.AoOn, active._contactOcclusion ? 1 : 0);
            Shader.SetGlobalFloat(Ids.AoStrength, active._occlusionStrength);
            Shader.SetGlobalFloat(Ids.AoDirect, active._occlusionOnDirect);
            Shader.EnableKeyword(Keyword);
        }

        void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera) {
            if (_runtime != null && Active == this) {
                _edgePixels ??= new TexelLinkedGiEdgePixels();
                _edgePixels.Enqueue(camera);
            }
        }

        // Whether contexts share a frame's update. Not in Edit mode nor paused, where views are drawn without the frame count
        // moving on, and each has to bring the light further.
        static bool FramesPass {
            get {
#if UNITY_EDITOR
                if (UnityEditor.EditorApplication.isPaused) {
                    return false;
                }
#endif
                return Application.isPlaying;
            }
        }

        // Before any camera renders: the light doesn't depend on the view, so it is updated once a frame for every camera and
        // both eyes. Cameras that render by request, as auto exposure's metering and the reflection probes do, come in contexts
        // of their own, often before the player's: those after the first only say which rooms they see, for the next update.
        void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras) {
            if (_runtime == null || Active != this) {
                return;
            }
            if (FramesPass && Time.frameCount == _updatedFrame) {
                using (s_viewMarker.Auto()) {
                    RoomsInView(cameras);
                }
                return;
            }
            _updatedFrame = Time.frameCount;
            _view?.NextFrame();
            using var marker = s_updateMarker.Auto();
            // Where no frames pass, a view is all the time there is to show a change in.
            bool slowly = FramesPass;
            using (s_lightsMarker.Auto()) {
                _lights.Update(slowly);
            }
            using (s_doorsMarker.Auto()) {
                _doors.Update();
            }
            if (_readers != null) {
                using (s_readersMarker.Auto()) {
                    _readers.Update();
                }
                if (_runtime.ReaderLight != _boundReaders || _runtime.ReaderCount != _boundReaderCount) {
                    BindGlobals();
                }
            }
            _runtime.SetSky(new SHCoefficients(RenderSettings.ambientProbe), slowly);
            using (s_viewMarker.Auto()) {
                _runtime.SetRoomsInView(RoomsInView(cameras));
            }
            using (s_recordMarker.Auto()) {
                _commands.Clear();
                _runtime.Record(_commands);
                TexelLinkedGiLightmaps.Refresh(_lightmap, _runtime.LightTextureMadeAgain);
                context.ExecuteCommandBuffer(_commands);
            }
        }

        // The rooms seen by these cameras and those before them, back to the frame before, or null when unknown: an asset's preview
        // stands in no room.
        bool[] RoomsInView(List<Camera> cameras) {
            if (_view == null) {
                return null;
            }
            foreach (Camera camera in cameras) {
                if (camera.cameraType != CameraType.Preview) {
                    _view.Add(camera, _runtime);
                }
            }
            return _view.Any ? _view.InView : null;
        }

        void OnValidate() {
            if (_runtime != null) {
                _runtime.Filter = _filterLight;
            }
            if (Active == this) {
                BindGlobals();
            }
        }

        void OnDrawGizmosSelected() {
            Gizmos.color = new Color(1f, 0.8f, 0.3f, 0.8f);
            Gizmos.DrawWireCube(transform.position, _size);
        }

        static class Ids {
            public static readonly int Light = Shader.PropertyToID("_TexelLinkedGiLight");
            public static readonly int Rects = Shader.PropertyToID("_TexelLinkedGiRects");
            public static readonly int RectCount = Shader.PropertyToID("_TexelLinkedGiRectCount");
            public static readonly int Readers = Shader.PropertyToID("_TexelLinkedGiReaders");
            public static readonly int ReaderCount = Shader.PropertyToID("_TexelLinkedGiReaderCount");
            public static readonly int ReflectionsFollowLight = Shader.PropertyToID("_TexelLinkedGiReflectionsFollowLight");
            public static readonly int Ao = Shader.PropertyToID("_TexelLinkedGiAo");
            public static readonly int AoTable = Shader.PropertyToID("_TexelLinkedGiAoTable");
            public static readonly int AoSize = Shader.PropertyToID("_TexelLinkedGiAoSize");
            public static readonly int AoBlocksWide = Shader.PropertyToID("_TexelLinkedGiAoBlocksWide");
            public static readonly int AoPagesWide = Shader.PropertyToID("_TexelLinkedGiAoPagesWide");
            public static readonly int AoOn = Shader.PropertyToID("_TexelLinkedGiAoOn");
            public static readonly int AoStrength = Shader.PropertyToID("_TexelLinkedGiAoStrength");
            public static readonly int AoDirect = Shader.PropertyToID("_TexelLinkedGiAoDirect");
        }
    }
}
