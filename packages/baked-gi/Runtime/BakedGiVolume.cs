using System;
using System.Collections.Generic;
using System.IO;
using Unity.Collections;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Acurati.BakedGi {
    /// <summary>
    /// The baked light of a scene's static geometry (Docs/baked-gi/design.md). The Editor builds the geometry into texels
    /// and bakes the light of each source alone, at unit strength: the emission, the sky's four patterns and every static
    /// light, in every state of the switches (doors) it depends on. At runtime this component composes them: the light
    /// texture is the sum of the layers, each times its light's colour and intensity and the weights of its switches, redone
    /// only when one of those changed, so switching, dimming or recolouring a light, changing the sky or opening a door
    /// costs one compute dispatch and nothing is traced. Surfaces read the texture with one fetch (Baked GI/Lit); moving
    /// objects read the probe of the room they stand in.
    /// </summary>
    // The volumes stay enabled into play mode (the demo enters it without a domain reload), so clearing the list would lose
    // them. Ids are shader property IDs, fixed for the process.
    [NoAutoStaticsCleanup]
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Rendering/Baked GI Volume")]
    public sealed class BakedGiVolume : MonoBehaviour {
        /// <summary>The global keyword that makes Baked GI/Lit read the light texture.</summary>
        public const string Keyword = "_BAKED_GI";
        /// <summary>The shader that reads the baked light: texel receivers through the light texture, moving objects from their room's probe.</summary>
        public const string LitShaderName = "Baked GI/Lit";
        /// <summary>
        /// A SubShader tag with which another shader says that it reads the baked light as Baked GI/Lit does (by including
        /// BakedGiLit.hlsl): "BakedGi" = "Lit". Without it, moving objects with that shader are given no light.
        /// </summary>
        public const string LightTag = "BakedGi";
        // The compose dispatches' groups in a row, as in BakedGiCompose.compute: a dispatch has at most 65,535 in one.
        const int GroupsPerRow = 1024;
        const string ComputePath = "BakedGi/BakedGiCompose";
        // How often the scene is searched for moving objects that read the light, in frames.
        const int ReaderSearchInterval = 30;
        static readonly List<BakedGiVolume> s_volumes = new List<BakedGiVolume>();

        [Header("Build")]
        [Tooltip("The size of the box, centred on this object and aligned with the world's axes, whose static geometry " +
            "(renderers with Contribute Global Illumination) is built.")]
        [SerializeField] Vector3 _size = new Vector3(10f, 5f, 10f);

        [Tooltip("The size of a texel on a surface, in metres: the only level of detail. Each renderer's Scale In Lightmap " +
            "scales it. Smaller is sharper light and a larger bake. Build Geometry after changing it.")]
        [SerializeField, Min(0.05f)] float _texelSize = 0.25f;

        [Tooltip("How far contact occlusion reaches from where surfaces meet, in metres: how wide the shading along a corner " +
            "is. Short, it stays a line at the seam; long, it spreads into a broad band. Build again after changing it.")]
        [SerializeField, Range(0.02f, 1f)] float _occlusionRadius = 0.12f;

        [Tooltip("The doors whose state changes the light (Docs/baked-gi/design.md, Switches): what each lamp, the sky and " +
            "the glowing surfaces give a room is baked in each state of the doors that change it. Build Geometry and Bake after changing them.")]
        [SerializeField] BakedGiSwitch[] _switches = Array.Empty<BakedGiSwitch>();

#if UNITY_EDITOR
        [Tooltip("Leave empty for automatic discovery. Otherwise list every interior room once. Uncovered space is exterior. Names are labels only.")]
        [SerializeField] BakedGiRoom[] _explicitRooms = Array.Empty<BakedGiRoom>();

        [Serializable]
        internal struct Portal {
            public BakedGiRoom From;
            public BakedGiRoom To;
            [Tooltip("Leave To empty and tick this for a portal to the exterior.")]
            public bool ToExterior;
            [Tooltip("A switched opening uses the switch's geometry. Leave Passage empty.")]
            public BakedGiSwitch Door;
            [Tooltip("For a permanent opening, place this transform at bottom center, facing out from From. Leave Door empty.")]
            public Transform Passage;
            [Tooltip("Width and height of a permanent opening, in metres.")]
            public Vector2 PassageSize;
            [Tooltip("Distance across the wall, between the two room interiors.")]
            public float PassageDepth;
        }

        [SerializeField] Portal[] _portals = Array.Empty<Portal>();
        internal BakedGiRoom[] ExplicitRooms => _explicitRooms;
        internal Portal[] Portals => _portals;

        // Only the Editor reads what a build derived from the static geometry (the BVH and everything to trace it): a field
        // that does not exist in the player does not pull the asset into a build.
        [Header("Built")]
        [Tooltip("What Build Geometry derived from the static geometry, for the Editor's bake. It is not part of a player build.")]
        [SerializeField] TextAsset _builtData;
        internal TextAsset BuiltData => _builtData;
#endif

        [SerializeField, HideInInspector] MeshRenderer[] _receivers = Array.Empty<MeshRenderer>();
        [SerializeField, HideInInspector] MeshRenderer[] _occluders = Array.Empty<MeshRenderer>();

        [Header("Baked")]
        [Tooltip("The baked layers, written by Bake: what a build of the player holds of the light.")]
        [SerializeField] TextAsset _bake;

        [SerializeField, HideInInspector] Light[] _bakedLights = Array.Empty<Light>();

        [Tooltip("Rays traced per texel by each bake, for every layer and door state: more is less noise and a longer bake.")]
        [SerializeField, Min(1024)] int _bakeRaysPerTexel = 16384;

        [Header("Light")]
        [Tooltip("How much the emissive surfaces' own light, and what they bounce, is multiplied by. Their layer is baked once, " +
            "at their material's emission.")]
        [SerializeField, Min(0f)] float _emissionScale = 1f;

        [Header("Shading")]
        [Tooltip("Darken the indirect light and reflections where surfaces meet, in the corners and gaps finer than the texels: " +
            "contact occlusion, traced at build time four times finer than the texels, within Occlusion Radius. Off, the " +
            "texels' light is shown as it is.")]
        [SerializeField] bool _ambientOcclusion = true;

        [Tooltip("How dark contact occlusion is: the traced value raised to this power. 1 is as traced; above 1 deepens it, " +
            "most where it is already dark, at a seam or the foot of a thin leg; below 1 softens it.")]
        [SerializeField, Range(0f, 4f)] float _occlusionStrength = 2f;

        [Tooltip("How much contact occlusion also darkens the direct light, as URP's SSAO does by its Direct Lighting Strength: " +
            "0 leaves it to the lights' own shadows, 1 darkens it fully. Forward and Forward+ only.")]
        [SerializeField, Range(0f, 1f)] float _occlusionOnDirect = 0.5f;

        [Tooltip("Shadow the baked point and spot lamps by the masks traced in the bake: no light through walls, and shadows with " +
            "no shadow maps. A lamp that also casts shadows in Unity is shadowed by both, so that moving objects still cast them.")]
        [SerializeField] bool _shadowMasks = true;

        [Tooltip("A rendering layer for realtime shadows of what is not in the bake, such as doors and loose objects. Set one, and " +
            "the baked lamps' shadow maps draw only those, the masks shading the rest; suns and lights not in the bake draw " +
            "everything. Objects without texels then know only roughly how much of a lamp their room sees. Needs Light Layers in " +
            "the URP asset and Shadow Masks. It takes effect in play mode. Nothing: the shadow maps draw everything.")]
        [SerializeField] RenderingLayerMask _movingShadowLayer;

        [Tooltip("Scale the reflections to the baked light, so a closed room does not mirror the bright sky (Docs/baked-gi/design.md, " +
            "Reflections). It evaluates the reflection probes a second time per pixel; off, the reflections are the probes' as they are.")]
        [SerializeField] bool _reflectionsFollowLight = true;

        // Loaded state.
        BakedGiBake _data;
        BakedGiMasks _masks;
        BakedGiMasks.Pass _lampPass;
        BakedGiEdgePixels _edgePixels;
        ComputeShader _compute;
        int _kernel;
        // The stored blocks, and per block of the light texture the terms that sum to it (BakedGiCompose.compute).
        GraphicsBuffer _pixels, _blockRanges, _blockTerms, _weightBuffer, _dirtyBuffer;
        RenderTexture _light;
        Texture2D _ao;
        // With PagedOcclusion: per block of the light texture, its page in _ao plus one, or 0: open all over.
        GraphicsBuffer _aoPages;
        /// <summary>Contact occlusion in pages; off for the dense texture, to compare with. Set before the volume loads.</summary>
        internal bool PagedOcclusion { get; set; } = true;
        Texture2D _roomProbes;
        Mesh[] _streams = Array.Empty<Mesh>();
#if UNITY_EDITOR
        // Installed by the Editor assembly on domain load. The player scene already contains these meshes.
        internal static Func<BakedGiVolume, BakedGiBake, Mesh[]> PreviewMeshes;
        internal static Func<TextAsset, BakedGiBake> ReadPreview;
        internal static Func<TextAsset, ulong> GeometryHash;
        readonly List<PreviewBinding> _previews = new();
        TextAsset _previewBake, _previewGeometry;
        Hash128 _bakeRevision, _geometryRevision;
        bool _unsavedPreview;
#endif
        string _status = "";

        // Per part, the first of its variants' weights; the weights now, a float4 each; per block, whether it is to be composed.
        int[] _firstWeight = Array.Empty<int>();
        Vector4[] _weights = Array.Empty<Vector4>();
        Vector4[] _roomSH = Array.Empty<Vector4>();
        bool[] _blockDirty = Array.Empty<bool>();
        int[] _dirty = Array.Empty<int>();
        // The sky is composed again when it has changed by more than this share of itself: less is not seen, and an ambient
        // probe that drifts would otherwise compose its rooms every frame. A baked light is not read for its colour or
        // intensity at all: it is on at the strength it was baked with, or off.
        const float ComposeThreshold = 0.01f;
        // What the last compose was made from: per layer its multiplier, per switch how open it was.
        Vector3[] _multipliers = Array.Empty<Vector3>();
        float[] _open = Array.Empty<float>();
        bool _composed;
        ComposeCounts _counts;
        int[] _lightChanges = Array.Empty<int>();
        // What the volume costs a frame, on the CPU: the update as a whole and its parts; the compose's dispatch is also
        // sampled on the GPU (ComposeGpuMilliseconds).
        static readonly ProfilerMarker s_updateMarker = new ProfilerMarker("Baked GI Update");
        static readonly ProfilerMarker s_composeMarker = new ProfilerMarker("Baked GI Compose");
        static readonly ProfilerMarker s_probesMarker = new ProfilerMarker("Baked GI Compose Probes");
        static readonly ProfilerMarker s_readersMarker = new ProfilerMarker("Baked GI Find Readers");
        static readonly ProfilerMarker s_fillMarker = new ProfilerMarker("Baked GI Fill");
        static readonly ProfilerMarker s_castersMarker = new ProfilerMarker("Baked GI Sort Shadow Casters");
        static readonly ProfilerMarker s_lampsMarker = new ProfilerMarker("Baked GI Number Lamps");
        static readonly ProfilingSampler s_composeSampler = new ProfilingSampler("Baked GI Compose");
        static bool s_recording; // ProfilingSampler.enableRecording has no getter
        readonly Vector3[] _sky = new Vector3[4];
        readonly List<MeshRenderer> _readers = new List<MeshRenderer>();
        readonly Dictionary<MeshRenderer, int> _readerRooms = new Dictionary<MeshRenderer, int>();
        // The scene's stated rooms, found with the readers: they know to the centimetre where the baked grid does not.
        List<(BakedGiRoom room, string name)> _statedRooms = new List<(BakedGiRoom, string)>();
        int _sinceReaderSearch = ReaderSearchInterval;
        // Where each reader stood when its value was last worked out, and the doors then: it is worked out again only when
        // one of them moved, and a few each frame in turn, all of them once between two searches.
        readonly Dictionary<MeshRenderer, (Matrix4x4 place, Vector3 anchor)> _readerPlaces = new();
        float[] _readerDoors = Array.Empty<float>();
        // Kept between searches, so that a search makes no garbage.
        readonly HashSet<MeshRenderer> _receiverSet = new();
        readonly HashSet<MeshRenderer> _foundReaders = new();
        readonly Dictionary<Material, bool> _readsLight = new();
        readonly List<Material> _materials = new();
        readonly HashSet<Renderer> _casters = new HashSet<Renderer>();
        bool _castersSorted;
        BakedGiFill _fill;
        // RoomOf as a delegate, made once: a method passed anew every frame is garbage every frame.
        Func<Vector3, int, int> _roomOf;
        int _sinceCasterSearch;

        public Bounds Bounds => new Bounds(transform.position, _size);
        public float TexelSize => _texelSize;
        /// <summary>The builder's levels of texels: one, the texel size.</summary>
        public int LevelCount => 1;
        public float OcclusionRadius => _occlusionRadius;
        /// <summary>The rooms are always found: they are what a moving object's probe and a door's two sides are.</summary>
        public bool SplitIntoRooms => true;
        public bool BuildRoomShading => true;
        public int BakeRaysPerTexel => _bakeRaysPerTexel;
        public TextAsset Bake => _bake;
        public IReadOnlyList<MeshRenderer> Receivers => _receivers;
#if UNITY_EDITOR
        internal IReadOnlyList<MeshRenderer> Occluders => _occluders;
#endif
        public IReadOnlyList<Light> BakedLights => _bakedLights;
        public IReadOnlyList<BakedGiSwitch> Switches => _switches;
        /// <summary>What the bake last said about itself when the volume loaded it, for the Inspector.</summary>
        public string Status => _status;
        /// <summary>Whether a bake is loaded and composed.</summary>
        public bool IsLoaded => _data != null && _light != null;
        /// <summary>The composed light texture, null while nothing is loaded.</summary>
        public RenderTexture LightTexture => _light;
        /// <summary>The sources of light in the bake: the glowing surfaces, the sky's four patterns and the baked lights.</summary>
        public int LayerCount => _data?.Layers.Length ?? 0;
        /// <summary>The pairs of a source and a room it lights that the bake stores.</summary>
        public int PartCount => _data?.Parts.Length ?? 0;
        /// <summary>The 8 x 8 blocks of light the bake stores, over all parts and their variants.</summary>
        public int StoredBlockCount { get; private set; }
        /// <summary>The rooms the bake found, the exterior last.</summary>
        public int RoomCount => _data?.RoomCount ?? 0;

        /// <summary>
        /// How often something changed that composes the light again, counted since the component was made, for profiling. A still
        /// scene composes once: a count that grows every frame is a source that never settles.
        /// </summary>
        public struct ComposeCounts {
            /// <summary>Composes that wrote blocks of the light texture, and the blocks they wrote.</summary>
            public int Composes;
            public long Blocks;
            /// <summary>Composes for which the sky, the glowing surfaces or a switch had changed.</summary>
            public int Sky, Emission, Switches;
        }

        public ComposeCounts Counts => _counts;
        /// <summary>Per light of <see cref="BakedLights"/>, the composes for which its colour or intensity had changed.</summary>
        public IReadOnlyList<int> LightChanges => _lightChanges;
        /// <summary>
        /// Whether the compose's dispatch is timed on the GPU (<see cref="ComposeGpuMilliseconds"/>). Off by default: it adds
        /// timestamp queries. Turn it on for a benchmark.
        /// </summary>
        public static bool Recording {
            get => s_recording;
            set {
                s_recording = value;
                s_composeSampler.enableRecording = value;
            }
        }
        /// <summary>
        /// The GPU time of the last compose's dispatch in milliseconds while <see cref="Recording"/> is on, or 0; valid a few
        /// frames after the compose, and as old as the last compose.
        /// </summary>
        public static float ComposeGpuMilliseconds => s_recording ? s_composeSampler.gpuElapsedTime : 0f;

        public float OcclusionStrength {
            get => _occlusionStrength;
            set { _occlusionStrength = Mathf.Clamp(value, 0f, 4f); BindGlobals(); }
        }

        public float OcclusionOnDirect {
            get => _occlusionOnDirect;
            set { _occlusionOnDirect = Mathf.Clamp01(value); BindGlobals(); }
        }

        public bool AmbientOcclusion {
            get => _ambientOcclusion;
            set { _ambientOcclusion = value; BindGlobals(); }
        }

        /// <summary>The rendering layer of the realtime shadows of what is not in the bake, or nothing (see the field).</summary>
        public RenderingLayerMask MovingShadowLayer {
            get => _movingShadowLayer;
            set {
                RestoreShadowCasters();
                _movingShadowLayer = value;
            }
        }

        // For tests, which run in Edit mode.
        internal bool SortsInEditMode { get; set; }

        public bool ShadowMasks {
            get => _shadowMasks;
            set {
                _shadowMasks = value;
                EnsureMasks();
                BindGlobals();
            }
        }

        /// <summary>The shadow mask tiles on the GPU: blocks whose lamps are not evenly seen or dark over them.</summary>
        public int MaskTileCount => _masks?.TileCount ?? 0;
        internal RenderTexture MaskTexture => _masks?.Atlas;

        public bool ReflectionsFollowLight {
            get => _reflectionsFollowLight;
            set { _reflectionsFollowLight = value; BindGlobals(); }
        }

        /// <summary>The volume that Baked GI/Lit reads: the first enabled one with its bake loaded, or null.</summary>
        internal static BakedGiVolume Active {
            get {
                foreach (BakedGiVolume volume in s_volumes) {
                    if (volume.IsLoaded) {
                        return volume;
                    }
                }
                return null;
            }
        }

        /// <summary>The doorways the build separates the rooms by: the switches, as listed.</summary>
        public int RoomDoorwayCount => _switches.Length;

        /// <summary>A doorway's plane, facing outward, and a point identifying the room behind it, in the world.</summary>
        public bool TryGetRoomDoorway(int index, out Plane plane, out Vector3 inside) {
            plane = default;
            inside = default;
            return index >= 0 && index < _switches.Length && _switches[index] != null && _switches[index].TryGetDoorway(out plane, out inside);
        }

        // A doorway's opening in the world: the middle of its bottom edge, its up and sideways directions, its size.
        internal (Vector3 bottom, Vector3 up, Vector3 right, Vector2 size) RoomOpening(int index) => _switches[index].Opening();

#if UNITY_EDITOR
        /// <summary>Shows a bake that is in no asset, on these renderers and lights: for tests.</summary>
        internal void ShowUnsaved(BakedGiBake bake, MeshRenderer[] receivers, Light[] lights) {
            Unload();
            _unsavedPreview = true;
            _receivers = receivers;
            _occluders = Array.Empty<MeshRenderer>();
            _bakedLights = lights;
            _compute = Resources.Load<ComputeShader>(ComputePath);
            Show(bake);
        }

        /// <summary>Replaces the built data and the renderers that read it. Called by the build; what was baked is out of date then.</summary>
        internal void SetBuilt(TextAsset data, MeshRenderer[] receivers, MeshRenderer[] occluders) {
            Unload();
            _builtData = data;
            _receivers = receivers;
            _occluders = occluders;
            if (isActiveAndEnabled) {
                Load();
            }
        }

        /// <summary>Hands the volume a bake and the lights it holds, by the indices of its light layers. Called by the bake.</summary>
        internal void SetBake(TextAsset bake, Light[] lights) {
            Unload();
            _bake = bake;
            _bakedLights = lights;
            if (isActiveAndEnabled) {
                Load();
            }
        }

        /// <summary>Sets the doors the light depends on, in their order. Called by the build and the bake.</summary>
        internal void SetSwitches(BakedGiSwitch[] switches) => _switches = switches;
#endif

        void OnEnable() {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.projectChanged += CheckPreview;
#endif
            RenderPipelineManager.beginCameraRendering += NumberLamps;
            s_volumes.Add(this);
            Load();
        }

        // Each camera numbers its lights anew: its shaders are told which are the baked lamps.
        void NumberLamps(ScriptableRenderContext context, Camera camera) {
            if (Active == this && IsLoaded) {
                _edgePixels ??= new BakedGiEdgePixels();
                _edgePixels.Enqueue(camera);
            }
            if (_masks == null || !_shadowMasks || Active != this) {
                return;
            }
            using var marker = s_lampsMarker.Auto();
            _lampPass ??= new BakedGiMasks.Pass();
            _lampPass.Masks = _masks;
            camera.GetUniversalAdditionalCameraData().scriptableRenderer?.EnqueuePass(_lampPass);
        }

        void OnDisable() {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.projectChanged -= CheckPreview;
#endif
            RenderPipelineManager.beginCameraRendering -= NumberLamps;
            s_volumes.Remove(this);
            Unload();
        }

        void OnValidate() {
            if (IsLoaded) {
                BindGlobals();
            }
        }

        void Update() {
#if UNITY_EDITOR
            // Inspector edits and Undo bypass SetBuilt and SetBake. Reload on the main thread.
            if (!_unsavedPreview && (_previewBake != _bake || _previewGeometry != _builtData))
                ReloadPreview();
#endif
            if (!IsLoaded) {
                return;
            }
            using var marker = s_updateMarker.Auto();
            // A device that drops its render textures drops what was composed: read the bake again.
            if (!_light.IsCreated() || (_masks != null && !_masks.Atlas.IsCreated())) {
                Reload();
                if (!IsLoaded) return;
            }
            if (_shadowMasks && _masks == null) {
                EnsureMasks();
                BindGlobals();
            }
            Compose();
            if (Active == this) {
                FindReaders();
                UpdateFill();
                SortShadowCasters();
            }
        }

#if UNITY_EDITOR
        internal static Hash128 PreviewRevision(TextAsset asset) {
            if (asset == null) return default;
            string path = UnityEditor.AssetDatabase.GetAssetPath(asset);
            return string.IsNullOrEmpty(path) ? default : UnityEditor.AssetDatabase.GetAssetDependencyHash(path);
        }

        void CheckPreview() {
            if (!_unsavedPreview && (_bakeRevision != PreviewRevision(_bake) ||
                _geometryRevision != PreviewRevision(_builtData))) ReloadPreview();
        }

        void ReloadPreview() {
            Unload();
            Load();
        }
#endif

        void Load() {
            _status = "";
#if UNITY_EDITOR
            _previewBake = _bake;
            _previewGeometry = _builtData;
            _bakeRevision = PreviewRevision(_bake);
            _geometryRevision = PreviewRevision(_builtData);
            // Prefab contents can be enabled before their stage is registered.
            if (UnityEditor.BuildPipeline.isBuildingPlayer ||
                UnityEditor.SceneManagement.EditorSceneManager.IsPreviewSceneObject(gameObject)) return;
#endif
            if (_bake == null) {
                return;
            }
            if (!SystemInfo.supportsComputeShaders) {
                Debug.LogWarning("Baked GI needs compute shaders, which this platform does not support.", this);
                return;
            }
            _compute = Resources.Load<ComputeShader>(ComputePath);
            if (_compute == null) {
                Debug.LogError("Baked GI could not load its compute shader from Resources/BakedGi.", this);
                return;
            }
            BakedGiBake bake;
            try {
#if UNITY_EDITOR
                bake = ReadPreview(_bake);
                // A geometry rebuild deliberately leaves the old lighting file in place until Bake.
                if (_builtData != null && GeometryHash(_builtData) != bake.BuildHash) {
                    _status = "Built geometry changed. Bake again to preview its lighting.";
                    Debug.LogWarning($"{name}: {_status}", this);
                    return;
                }
#else
                bake = BakedGiBake.ReadForUpload(_bake.bytes, deferMaskTiles: !_shadowMasks);
#endif
            } catch (InvalidDataException e) {
                _status = e.Message;
                Debug.LogError($"{name}: {e.Message}", this);
                return;
            }
            try {
                Show(bake);
#if !UNITY_EDITOR
                ReleaseUploads(bake);
                if (_masks != null) ReleaseMaskUploads(bake);
#endif
            } catch {
                Unload();
                throw;
            }
        }

#if UNITY_EDITOR
        // Shows a bake in place of the file's, as a loader of room chunks would (Docs/baked-gi/design.md, Room chunks), by
        // making everything again. For measuring only: the next reload brings the file back.
        internal void ShowInstead(BakedGiBake bake) {
            Unload();
            Show(bake);
        }
#endif

        // Makes it all again. The Editor still holds what it showed, saved or not; a player dropped the arrays and reads the file.
        void Reload() {
#if UNITY_EDITOR
            BakedGiBake bake = _data;
            bool unsaved = _unsavedPreview;
            Unload();
            _unsavedPreview = unsaved;
            Show(bake);
#else
            Unload();
            Load();
#endif
        }

        // The masks take their memory only once they are wanted.
        void EnsureMasks() {
            if (!_shadowMasks || _masks != null || _data == null) return;
#if !UNITY_EDITOR
            _data.RestoreMaskTiles();
#endif
            _masks = new BakedGiMasks(_data, _bakedLights);
            _masks.Compose(_open);
#if !UNITY_EDITOR
            ReleaseMaskUploads(_data);
#endif
        }

        // Drops the arrays that only filled the GPU: a player reads the file again whenever it makes that anew. Their counts
        // stay, which composing goes by. Never for the Editor's bake, which the volume shares with the Inspector.
        internal static void ReleaseUploads(BakedGiBake bake) {
            foreach (BakedGiBake.Part part in bake.Parts) {
                Array.Clear(part.Pixels, 0, part.Pixels.Length);
            }
            bake.AoPixels = Array.Empty<uint>();
            bake.AoBlocks = Array.Empty<byte>();
        }

        internal static void ReleaseMaskUploads(BakedGiBake bake) {
            foreach (BakedGiBake.MaskBlock mask in bake.MaskBlocks) {
                Array.Clear(mask.Tiles, 0, mask.Tiles.Length);
            }
        }

        // Makes what a bake needs on the GPU, composes it and gives it to the shaders.
        void Show(BakedGiBake bake) {
            if (bake.Layout != null && bake.SwitchNames.Length != _switches.Length) {
                _status = "The portal switches no longer match the bake. Build geometry and bake again.";
                Debug.LogError($"{name}: {_status}", this);
                return;
            }
            _data = bake;
            if (_data.ReceiverUv.Length != _receivers.Length) {
                _status = $"The bake has {_data.ReceiverUv.Length} receivers and the volume lists {_receivers.Length}: build and bake again.";
                Debug.LogError($"{name}: {_status}", this);
                _data = null;
                return;
            }
#if UNITY_EDITOR
            // Validate and prepare every cut before allocating GPU resources for this preview.
            if (bake.HasSceneMeshes) {
                try {
                    _streams = PreviewMeshes(this, bake);
                } catch (InvalidDataException e) {
                    _status = e.Message;
                    _data = null;
                    Debug.LogWarning($"{name}: {_status}", this);
                    return;
                }
            }
#endif
            _kernel = _compute.FindKernel("Compose");
            CreateBuffers();
            CreateTextures();
            AttachStreams();
            _composed = false;
            if (_shadowMasks) _masks = new BakedGiMasks(_data, _bakedLights);
            _fill = new BakedGiFill(_data);
            _status = $"{_data.Layers.Length} sources and {_data.RoomCount} rooms, {_data.Parts.Length} lit pairs of them in {StoredBlockCount:N0} blocks " +
                $"of a {_data.Width} x {_data.Height} light texture.";
            Compose();
            BindGlobals();
        }

        // The stored blocks in one buffer, and per block of the light texture its terms: which stored block, and which weight.
        void CreateBuffers() {
            BakedGiBake.Part[] parts = _data.Parts;
            int blockCount = _data.BlocksWide * _data.BlocksHigh;
            int weights = 0, stored = 0;
            _firstWeight = new int[parts.Length];
            var counts = new int[blockCount];
            for (int p = 0; p < parts.Length; p++) {
                _firstWeight[p] = weights;
                weights += parts[p].VariantCount;
                stored += parts[p].Blocks.Length * parts[p].VariantCount;
                foreach (int block in parts[p].Blocks) {
                    counts[block] += parts[p].VariantCount;
                }
            }
            StoredBlockCount = stored;
            var ranges = new Vector2Int[blockCount];
            var next = new int[blockCount];
            int terms = 0;
            for (int block = 0; block < blockCount; block++) {
                ranges[block] = new Vector2Int(terms, counts[block]);
                next[block] = terms;
                terms += counts[block];
            }

            // A buffer, not a texture array: R11G11B10 is not a format every device samples, and the compose pass only loads.
            _pixels = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, stored) * BakedGiBake.BlockPixels, 4) { name = "Baked GI blocks" };
            var blockTerms = new Vector2Int[Mathf.Max(1, terms)];
            int first = 0;
            for (int p = 0; p < parts.Length; p++) {
                BakedGiBake.Part part = parts[p];
                for (int v = 0; v < part.VariantCount; v++) {
                    if (part.Blocks.Length > 0) {
                        _pixels.SetData(part.Pixels[v], 0, first, part.Pixels[v].Length);
                    }
                    foreach (int block in part.Blocks) {
                        blockTerms[next[block]++] = new Vector2Int(first, _firstWeight[p] + v);
                        first += BakedGiBake.BlockPixels;
                    }
                }
            }
            _blockRanges = new GraphicsBuffer(GraphicsBuffer.Target.Structured, blockCount, 8);
            _blockRanges.SetData(ranges);
            _blockTerms = new GraphicsBuffer(GraphicsBuffer.Target.Structured, blockTerms.Length, 8);
            _blockTerms.SetData(blockTerms);
            _weights = new Vector4[Mathf.Max(1, weights)];
            _weightBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _weights.Length, 16);
            _dirtyBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, blockCount, 4);
            _blockDirty = new bool[blockCount];
            _dirty = new int[blockCount];
            _multipliers = new Vector3[_data.Layers.Length];
            _lightChanges = new int[_bakedLights.Length];
            _open = new float[_data.SwitchNames.Length];
            _roomSH = new Vector4[Mathf.Max(1, _data.RoomCount) * 3];
        }

        void CreateTextures() {
            // The rooms' probes: three texels a room, one per colour.
            _roomProbes = new Texture2D(3, Mathf.Max(1, _data.RoomCount), GraphicsFormat.R32G32B32A32_SFloat, TextureCreationFlags.None) {
                name = "Baked GI room probes", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
            };

            GraphicsFormat format = SystemInfo.IsFormatSupported(GraphicsFormat.B10G11R11_UFloatPack32, GraphicsFormatUsage.LoadStore)
                ? GraphicsFormat.B10G11R11_UFloatPack32 : GraphicsFormat.R16G16B16A16_SFloat;
            _light = new RenderTexture(new RenderTextureDescriptor(_data.Width, _data.Height, format, GraphicsFormat.None) { enableRandomWrite = true }) {
                name = "Baked GI light", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
            };
            _light.Create();

            if (PagedOcclusion) {
                CreateOcclusionPages();
                return;
            }
            _aoPages = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4) { name = "Baked GI occlusion pages" };
            // Contact occlusion: R8, AoSide texels to a light texture pixel per axis, so one filtered fetch reads it.
            int side = BakedGiBake.AoSide;
            int width = _data.Width * side, height = _data.Height * side;
            // Filled in the texture's own memory: no second copy the size of the texture.
            _ao = new Texture2D(width, height, GraphicsFormat.R8_UNorm, TextureCreationFlags.None) {
                name = "Baked GI contact occlusion", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
            };
            var open = _ao.GetPixelData<byte>(0);
            open.AsSpan().Fill(255);
            for (int i = 0; i < _data.AoPixels.Length; i++) {
                int px = (int)(_data.AoPixels[i] & 0xFFFFu) * side, py = (int)(_data.AoPixels[i] >> 16) * side;
                for (int j = 0; j < side; j++) {
                    NativeArray<byte>.Copy(_data.AoBlocks, (i * side + j) * side, open, (py + j) * width + px, side);
                }
            }
            _ao.Apply(false, true);
        }

        // A page is a block's occlusion texels and one around them for the bilinear fetch.
        const int AoPageSide = BakedGiBake.BlockSide * BakedGiBake.AoSide + 2;

        // Pages only for the blocks that hold occlusion or lie within a light texture pixel of some: the others are open all
        // over. A page's surrounding texels are its neighbours', so that filtering crosses from one block to the next.
        // Static, so that a test can read what it makes.
        internal static Texture2D OcclusionPagesOf(uint[] aoPixels, byte[] aoBlocks, int lightWidth, int lightHeight, bool readable,
                out uint[] pages) {
            const int side = BakedGiBake.AoSide, block = BakedGiBake.BlockSide, span = block * side;
            int across = (lightWidth + block - 1) / block, down = (lightHeight + block - 1) / block;
            int width = lightWidth * side, height = lightHeight * side;
            pages = new uint[across * down];
            uint count = 0;
            foreach (uint pixel in aoPixels) {
                int x = (int)(pixel & 0xFFFFu), y = (int)(pixel >> 16);
                for (int by = Mathf.Max(0, y - 1) / block; by <= Mathf.Min(lightHeight - 1, y + 1) / block; by++) {
                    for (int bx = Mathf.Max(0, x - 1) / block; bx <= Mathf.Min(lightWidth - 1, x + 1) / block; bx++) {
                        if (pages[by * across + bx] == 0) pages[by * across + bx] = ++count;
                    }
                }
            }
            int wide = Mathf.Max(1, Mathf.CeilToInt(Mathf.Sqrt(count))), tall = Mathf.Max(1, ((int)count + wide - 1) / wide);
            var texture = new Texture2D(wide * AoPageSide, tall * AoPageSide, GraphicsFormat.R8_UNorm, TextureCreationFlags.None) {
                name = "Baked GI contact occlusion", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
            };
            var open = texture.GetPixelData<byte>(0);
            open.AsSpan().Fill(255);

            // Where one occlusion texel along an axis is kept: in its block's page, around the neighbour's when it is at a
            // block's edge, and past the texture's edge a copy, as clamping gives.
            static int Places(int at, int size, Span<(int block, int texel)> places) {
                int b = at / span, within = at % span, n = 0;
                places[n++] = (b, within + 1);
                if (within == 0 && b > 0) places[n++] = (b - 1, span + 1);
                if (within == span - 1 && at + 1 < size) places[n++] = (b + 1, 0);
                if (at == 0) places[n++] = (0, 0);
                if (at == size - 1) places[n++] = (b, within + 2);
                return n;
            }
            Span<(int block, int texel)> xs = stackalloc (int, int)[4], ys = stackalloc (int, int)[4];
            for (int i = 0; i < aoPixels.Length; i++) {
                int px = (int)(aoPixels[i] & 0xFFFFu) * side, py = (int)(aoPixels[i] >> 16) * side;
                for (int j = 0; j < side; j++) {
                    int rows = Places(py + j, height, ys);
                    for (int k = 0; k < side; k++) {
                        byte value = aoBlocks[(i * side + j) * side + k];
                        int columns = Places(px + k, width, xs);
                        for (int r = 0; r < rows; r++) {
                            for (int c = 0; c < columns; c++) {
                                int page = (int)pages[ys[r].block * across + xs[c].block] - 1;
                                if (page < 0) continue;
                                open[(page / wide * AoPageSide + ys[r].texel) * texture.width + page % wide * AoPageSide + xs[c].texel] = value;
                            }
                        }
                    }
                }
            }
            texture.Apply(false, !readable);
            return texture;
        }

        void CreateOcclusionPages() {
            _ao = OcclusionPagesOf(_data.AoPixels, _data.AoBlocks, _data.Width, _data.Height, false, out uint[] pages);
            _aoPages = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pages.Length, 4) { name = "Baked GI occlusion pages" };
            _aoPages.SetData(pages);
        }

        // Only unchanged meshes need an additional UV1 stream. Cut meshes already carry the atlas coordinates.
        void AttachStreams() {
            if (_streams.Length == 0) _streams = new Mesh[_receivers.Length];
            for (int r = 0; r < _receivers.Length; r++) {
                MeshRenderer receiver = _receivers[r];
                if (receiver == null || !receiver.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null) {
                    continue;
                }
                Vector2[] uvs = _data.ReceiverUv[r];
                if (receiver.isPartOfStaticBatch) {
                    Debug.LogWarning($"{receiver.name} is statically batched, which drops its baked GI light: turn off its " +
                        "Batching Static (building the volume does). It keeps URP's ambient light until then.", receiver);
                    continue;
                }
                if (uvs.Length == 0) {
#if UNITY_EDITOR
                    _previews.Add(new PreviewBinding(receiver, filter, _streams[r]));
#else
                    receiver.SetShaderUserValue(1u);
#endif
                    continue;
                }
                if (filter.sharedMesh.vertexCount != uvs.Length) {
                    Debug.LogWarning($"{receiver.name}'s mesh has changed since the baked GI was built: build it again. " +
                        "It keeps URP's ambient light until then.", receiver);
                    continue;
                }
                var stream = _streams[r] = new Mesh { name = $"{receiver.name} (baked GI UV1)", hideFlags = HideFlags.DontSave };
                stream.SetVertexBufferParams(uvs.Length, new VertexAttributeDescriptor(VertexAttribute.TexCoord1, VertexAttributeFormat.Float32, 2));
                stream.SetVertexBufferData(uvs, 0, 0, uvs.Length);
                stream.UploadMeshData(true);
#if UNITY_EDITOR
                _previews.Add(new PreviewBinding(receiver, null, stream));
#else
                receiver.additionalVertexStreams = stream;
                receiver.SetShaderUserValue(1u);
#endif
            }
#if UNITY_EDITOR
            if (_previews.Count == 0) return;
            // Scene saves, fitting tools and subsequent builds must always see the source meshes.
            RenderPipelineManager.beginContextRendering += BeginPreview;
            RenderPipelineManager.endContextRendering += EndPreview;
#endif
        }

#if UNITY_EDITOR
        // Keep authored references visible to scene/prefab serialization, undo and mesh fitting.
        internal sealed class PreviewBinding {
            readonly MeshRenderer _receiver;
            readonly MeshFilter _filter; // Only a cut changes the base mesh.
            readonly Mesh _preview;
            Mesh _original, _stream;
            uint _value;
            bool _bound;

            internal PreviewBinding(MeshRenderer receiver, MeshFilter filter, Mesh preview) {
                _receiver = receiver;
                _filter = filter;
                _preview = preview;
            }

            internal void Bind() {
                if (_receiver == null) return;
                _stream = _receiver.additionalVertexStreams;
                _value = _receiver.GetShaderUserValue();
                _bound = true;
                if (_filter != null) {
                    _original = _filter.sharedMesh;
                    if (_stream != null) _receiver.additionalVertexStreams = null;
                    _filter.sharedMesh = _preview;
                } else {
                    _receiver.additionalVertexStreams = _preview;
                }
                _receiver.SetShaderUserValue(1u);
            }

            internal void Restore() {
                if (!_bound) return;
                _bound = false;
                if (_filter != null && _filter.sharedMesh == _preview) _filter.sharedMesh = _original;
                if (_receiver != null) {
                    if (_receiver.additionalVertexStreams == (_filter != null ? null : _preview))
                        _receiver.additionalVertexStreams = _stream;
                    if (_receiver.GetShaderUserValue() == 1u) _receiver.SetShaderUserValue(_value);
                }
                _original = _stream = null;
            }
        }

        int _renderDepth;
        void BeginPreview(ScriptableRenderContext context, List<Camera> cameras) {
            if (_renderDepth++ != 0) return;
            foreach (var binding in _previews) binding.Bind();
        }

        void EndPreview(ScriptableRenderContext context, List<Camera> cameras) {
            if (--_renderDepth == 0) RestorePreview();
        }

        void RestorePreview() {
            foreach (var binding in _previews) binding.Restore();
        }
#endif

        // With a Moving Shadow Layer: the baked lamps' shadow maps draw that layer only, and every renderer not in the bake
        // is put on it, looked for every so many frames. A sun has no mask, so its shadow map keeps drawing everything.
        // In play mode only: in Edit mode the changed renderers and lights would be saved with the scene. The picture is the
        // same there, as no light has moved.
        void SortShadowCasters() {
            using var marker = s_castersMarker.Auto();
            uint layer = _movingShadowLayer;
            bool on = layer != 0u && _shadowMasks && _masks != null && (Application.isPlaying || SortsInEditMode)
                && UniversalRenderPipeline.asset != null && UniversalRenderPipeline.asset.useRenderingLayers;
            if (!on) {
                RestoreShadowCasters();
                return;
            }
            if (!_castersSorted || ++_sinceCasterSearch >= ReaderSearchInterval) {
                _castersSorted = true;
                _sinceCasterSearch = 0;
                var baked = new HashSet<Renderer>(_receivers);
                baked.UnionWith(_occluders);
                foreach (Renderer renderer in FindObjectsByType<Renderer>(FindObjectsInactive.Exclude)) {
                    if (baked.Contains(renderer)) {
                        renderer.renderingLayerMask &= ~layer;
                    } else {
                        renderer.renderingLayerMask |= layer;
                        _casters.Add(renderer);
                    }
                }
            }
            foreach (Light light in _bakedLights) {
                if (light != null && light.type != LightType.Directional) {
                    UniversalAdditionalLightData data = light.GetUniversalAdditionalLightData();
                    data.shadowRenderingLayers = _movingShadowLayer;
                    data.customShadowLayers = true;
                }
            }
        }

        void RestoreShadowCasters() {
            if (!_castersSorted) {
                return;
            }
            _castersSorted = false;
            uint layer = _movingShadowLayer;
            foreach (Renderer renderer in _casters) {
                if (renderer != null) {
                    renderer.renderingLayerMask &= ~layer;
                }
            }
            _casters.Clear();
            foreach (Light light in _bakedLights) {
                if (light != null && light.type != LightType.Directional) {
                    light.GetUniversalAdditionalLightData().customShadowLayers = false;
                }
            }
        }

        void Unload() {
#if UNITY_EDITOR
            RenderPipelineManager.beginContextRendering -= BeginPreview;
            RenderPipelineManager.endContextRendering -= EndPreview;
            _renderDepth = 0;
            RestorePreview();
            _previews.Clear();
            _unsavedPreview = false;
#endif
            RestoreShadowCasters();
            for (int r = 0; r < _streams.Length; r++) {
#if !UNITY_EDITOR
                bool sceneMesh = _data.ReceiverUv[r].Length == 0;
                if (!sceneMesh && _streams[r] == null) continue;
                if (r < _receivers.Length && _receivers[r] != null) {
                    if (!sceneMesh) _receivers[r].additionalVertexStreams = null;
                    _receivers[r].SetShaderUserValue(0u);
                }
#endif
                DestroyUnityObject(_streams[r]);
            }
            _streams = Array.Empty<Mesh>();
            foreach (MeshRenderer reader in _readers) {
                if (reader != null) {
                    reader.SetShaderUserValue(0u);
                }
            }
            _readers.Clear();
            _readerRooms.Clear();
            _readerPlaces.Clear();
            _sinceReaderSearch = ReaderSearchInterval;
            if (_light != null) {
                _light.Release();
            }
            DestroyUnityObject(_light);
            _pixels?.Release();
            _blockRanges?.Release();
            _blockTerms?.Release();
            _weightBuffer?.Release();
            _dirtyBuffer?.Release();
            _aoPages?.Release();
            _aoPages = null;
            DestroyUnityObject(_ao);
            DestroyUnityObject(_roomProbes);
            _pixels = _blockRanges = _blockTerms = _weightBuffer = _dirtyBuffer = null;
            _light = null;
            _ao = null;
            _roomProbes = null;
            _data = null;
            _masks?.Dispose();
            _masks = null;
            _fill?.Dispose();
            _fill = null;
            StoredBlockCount = 0;
            _composed = false;
            BindGlobals();
        }

        static void DestroyUnityObject(UnityEngine.Object o) {
            if (o == null) {
                return;
            }
            if (Application.isPlaying) {
                Destroy(o);
            } else {
                DestroyImmediate(o);
            }
        }

        // Each part's weights are its source's multiplier now, times the weight of each of its variants by the switches that
        // change it. Only when a multiplier or a switch changed, and then only the blocks of the parts whose weights did.
        internal void Compose() {
            if (!ReadSources() && _composed) {
                return;
            }
            using var marker = s_composeMarker.Auto();
            bool probes = !_composed;
            int dirty = 0;
            if (!_composed) {
                // The whole texture, the blocks no part lights too: they are black.
                for (int block = 0; block < _blockDirty.Length; block++) {
                    _blockDirty[block] = true;
                    _dirty[dirty++] = block;
                }
            }
            for (int p = 0; p < _data.Parts.Length; p++) {
                BakedGiBake.Part part = _data.Parts[p];
                Vector3 m = _multipliers[part.Layer];
                bool changed = false;
                for (int v = 0; v < part.VariantCount; v++) {
                    float weight = VariantWeight(part.Switches, v);
                    Vector4 value = weight <= 1e-3f ? Vector4.zero : new Vector4(m.x * weight, m.y * weight, m.z * weight, 0f);
                    ref Vector4 current = ref _weights[_firstWeight[p] + v];
                    if (!current.Equals(value)) {
                        current = value;
                        changed = true;
                    }
                }
                if (!changed) {
                    continue;
                }
                probes = true;
                foreach (int block in part.Blocks) {
                    if (!_blockDirty[block]) {
                        _blockDirty[block] = true;
                        _dirty[dirty++] = block;
                    }
                }
            }
            _composed = true;
            _masks?.Compose(_open);
            if (dirty > 0) {
                _counts.Composes++;
                _counts.Blocks += dirty;
                _weightBuffer.SetData(_weights);
                _dirtyBuffer.SetData(_dirty, 0, 0, dirty);
                CommandBuffer commands = CommandBufferPool.Get("Baked GI Compose");
                using (new ProfilingScope(commands, s_composeSampler)) {
                    commands.SetComputeBufferParam(_compute, _kernel, "_Pixels", _pixels);
                    commands.SetComputeBufferParam(_compute, _kernel, "_Blocks", _blockRanges);
                    commands.SetComputeBufferParam(_compute, _kernel, "_Terms", _blockTerms);
                    commands.SetComputeBufferParam(_compute, _kernel, "_Weights", _weightBuffer);
                    commands.SetComputeBufferParam(_compute, _kernel, "_Dirty", _dirtyBuffer);
                    commands.SetComputeTextureParam(_compute, _kernel, "_Result", _light);
                    commands.SetComputeIntParam(_compute, "_DirtyCount", dirty);
                    commands.SetComputeIntParam(_compute, "_BlocksWide", _data.BlocksWide);
                    commands.SetComputeIntParams(_compute, "_Size", _data.Width, _data.Height);
                    commands.DispatchCompute(_compute, _kernel, Mathf.Min(dirty, GroupsPerRow), (dirty + GroupsPerRow - 1) / GroupsPerRow, 1);
                }
                Graphics.ExecuteCommandBuffer(commands);
                CommandBufferPool.Release(commands);
                Array.Clear(_blockDirty, 0, _blockDirty.Length);
            }
            if (probes) {
                ComposeProbes();
            }
        }

        // Reads what the sources and the switches are now; whether any differs enough from what was last composed.
        bool ReadSources() {
            bool changed = false, sky = false, emission = false, switched = false;
            SkyMultipliers(new SHCoefficients(RenderSettings.ambientProbe), _sky);
            // The sky's four patterns are summed and may cancel each other: a change counts against the largest of them.
            float skyScale = Mathf.Max(Mathf.Max(Largest(_sky[0]), Largest(_sky[1])), Mathf.Max(Largest(_sky[2]), Largest(_sky[3])));
            for (int l = 0; l < _data.Layers.Length; l++) {
                BakedGiBake.Layer layer = _data.Layers[l];
                Vector3 m = layer.Source switch {
                    BakedGiBake.Source.Emission => Vector3.one * _emissionScale,
                    BakedGiBake.Source.Sky => layer.Index >= 0 && layer.Index < 4 ? _sky[layer.Index] : Vector3.zero,
                    _ => layer.Index >= 0 && layer.Index < _bakedLights.Length && IsOn(_bakedLights[layer.Index]) ? layer.Strength : Vector3.zero,
                };
                float scale = Mathf.Max(layer.Source == BakedGiBake.Source.Sky ? skyScale : Largest(m), Largest(_multipliers[l]));

                // Measured from what was composed, so that small changes add up; to and from black always counts.
                if (Largest(m - _multipliers[l]) > ComposeThreshold * scale) {
                    _multipliers[l] = m;
                    changed = true;
                    sky |= layer.Source == BakedGiBake.Source.Sky;
                    emission |= layer.Source == BakedGiBake.Source.Emission;
                    if (layer.Source != BakedGiBake.Source.Sky && layer.Source != BakedGiBake.Source.Emission
                        && layer.Index >= 0 && layer.Index < _lightChanges.Length) {
                        _lightChanges[layer.Index]++;
                    }
                }
            }
            for (int s = 0; s < _open.Length; s++) {
                float open = s < _switches.Length && _switches[s] != null ? _switches[s].Open : 1f;
                if (open != _open[s]) {
                    _open[s] = open;
                    changed = switched = true;
                }
            }
            _counts.Sky += sky ? 1 : 0;
            _counts.Emission += emission ? 1 : 0;
            _counts.Switches += switched ? 1 : 0;
            return changed;
        }

        // A baked light gives its baked strength while it is enabled and still takes part in the GI.
        static bool IsOn(Light light) => light != null && light.isActiveAndEnabled && BakedGiPlacement.InGi(light);

        static float Largest(Vector3 v) => Mathf.Max(Mathf.Abs(v.x), Mathf.Max(Mathf.Abs(v.y), Mathf.Abs(v.z)));

        void ComposeProbes() {
            using var marker = s_probesMarker.Auto();
            Array.Clear(_roomSH, 0, _roomSH.Length);
            for (int p = 0; p < _data.Parts.Length; p++) {
                BakedGiBake.Part part = _data.Parts[p];
                for (int v = 0; v < part.VariantCount; v++) {
                    Vector4 weight = _weights[_firstWeight[p] + v];
                    if (weight == Vector4.zero) {
                        continue;
                    }
                    for (int c = 0; c < 3; c++) {
                        _roomSH[part.Room * 3 + c] += part.SH[v][c] * weight[c];
                    }
                }
            }
            _roomProbes.SetPixelData(_roomSH, 0);
            _roomProbes.Apply(false);
        }

        // A variant's weight: the product over the part's switches of how far the switch is open (the variant has it open)
        // or closed.
        float VariantWeight(int[] switches, int variant) {
            float weight = 1f;
            for (int bit = 0; bit < switches.Length; bit++) {
                float open = switches[bit] < _open.Length ? _open[switches[bit]] : 1f;
                weight *= ((variant >> bit) & 1) == 1 ? open : 1f - open;
            }
            return weight;
        }

        /// <summary>
        /// The sky's layers' multipliers for an ambient probe (Docs/baked-gi/design.md, Layers). URP's probe is stored convolved for
        /// diffuse light, so the sky's radiance in a direction d is, per colour, L0 + 1.5 L1 . d. The layers hold the light
        /// under the patterns 1, 1 + x, 1 + y and 1 + z, all non-negative so that their light is too; any such radiance is a sum of
        /// them: a0 + ax (1 + x) + ay (1 + y) + az (1 + z), with ax = 1.5 L1x and so on, and a0 = L0 - ax - ay - az. The
        /// multipliers may be negative; what they compose is the sky's light.
        /// </summary>
        internal static void SkyMultipliers(SHCoefficients sky, Vector3[] multipliers) {
            Vector4 r = sky.SHAr, g = sky.SHAg, b = sky.SHAb;
            var l0 = new Vector3(r.w, g.w, b.w);
            var ax = 1.5f * new Vector3(r.x, g.x, b.x);
            var ay = 1.5f * new Vector3(r.y, g.y, b.y);
            var az = 1.5f * new Vector3(r.z, g.z, b.z);
            multipliers[0] = l0 - ax - ay - az;
            multipliers[1] = ax;
            multipliers[2] = ay;
            multipliers[3] = az;
        }

        /// <summary>Points Baked GI/Lit at the active volume's light texture, or turns its keyword off when there is none.</summary>
        static void BindGlobals() {
            BakedGiVolume active = Active;
            BindShadowState(active != null);
            if (active == null) {
                Shader.DisableKeyword(Keyword);
                Shader.SetGlobalInteger(Ids.RoomCount, 0);
                BakedGiMasks.Unbind();
                BakedGiFill.Unbind();
                return;
            }
            active._fill?.Bind();
            Shader.SetGlobalTexture(Ids.Light, active._light);
            Shader.SetGlobalTexture(Ids.Ao, active._ao);
            Shader.SetGlobalBuffer(Ids.AoPages, active._aoPages);
            Shader.SetGlobalInteger(Ids.AoPaged, active.PagedOcclusion ? 1 : 0);
            Shader.SetGlobalVector(Ids.AoSize, new Vector4(active._data.Width, active._data.Height, 1f / active._ao.width, 1f / active._ao.height));
            Shader.SetGlobalInteger(Ids.AoBlocksWide, active._data.BlocksWide);
            Shader.SetGlobalInteger(Ids.AoPagesWide, active._ao.width / AoPageSide);
            Shader.SetGlobalInteger(Ids.AoOn, active._ambientOcclusion ? 1 : 0);
            Shader.SetGlobalFloat(Ids.AoStrength, active._occlusionStrength);
            Shader.SetGlobalFloat(Ids.AoDirect, active._occlusionOnDirect);
            Shader.SetGlobalInteger(Ids.ReflectionsFollowLight, active._reflectionsFollowLight ? 1 : 0);
            Shader.SetGlobalInteger(Ids.RoomCount, active._data.RoomCount);
            Shader.SetGlobalTexture(Ids.RoomProbes, active._roomProbes);
            if (active._shadowMasks && active._masks != null) {
                active._masks.Bind();
            } else {
                BakedGiMasks.Unbind();
            }
            Shader.EnableKeyword(Keyword);
        }

        // The render state of the shadow caster pass of Baked GI/Lit: while a volume lights the scene, both sides
        // (BakedGiShadowPass.hlsl), else URP's. Such a pass has Cull [_BakedGiShadowCull] and Offset [_BakedGiShadowSlope],
        // [_BakedGiShadowUnits], and declares none of the three as a property.
        static void BindShadowState(bool baked) {
            Shader.SetGlobalFloat(Ids.ShadowCull, (float)(baked ? CullMode.Off : CullMode.Back));
            // Cancels the depth bias URP sets around every shadow slice (slope 2.5, constant 1), and then moves casters 3
            // texels of slope towards the light, for lamps: BakedGiShadowPass.hlsl takes those back for the sun.
            Shader.SetGlobalFloat(Ids.ShadowSlope, baked ? -5.5f : 0f);
            Shader.SetGlobalFloat(Ids.ShadowUnits, baked ? -1f : 0f);
            Shader.SetGlobalFloat(Ids.ShadowTexels, baked ? ShadowTexels() : 0f);
        }

        // The texels across one cascade of the main light's shadow map, as URP lays them out: for BakedGiShadowPass.hlsl.
        static float ShadowTexels() {
            if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset pipeline) {
                return 0f;
            }
            return pipeline.mainLightShadowmapResolution / (pipeline.shadowCascadeCount > 1 ? 2f : 1f);
        }

        // A global nobody has set is zero, which for Cull means off: set them before anything renders.
#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
#endif
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void BindInitialShadowState() => BindShadowState(Active != null);

        // The probe readers: every so many frames, the renderers in the box with Baked GI/Lit that are not texel receivers
        // (small and moving objects); every frame, each is given the room it stands in, or two (ReaderValue).
        void FindReaders() {
            using var marker = s_readersMarker.Auto();
            if (_data.RoomCount == 0) {
                return;
            }
            bool search = ++_sinceReaderSearch >= ReaderSearchInterval;
            bool doors = DoorsMoved();
            if (search) {
                SearchReaders();
            }
            for (int i = 0; i < _readers.Count; i++) {
                MeshRenderer reader = _readers[i];
                if (reader == null) {
                    continue;
                }
                // Unity's own way to say where an object takes its light from, such as a door's face from the room before it.
                Transform anchor = reader.probeAnchor;
                var at = (reader.transform.localToWorldMatrix, anchor != null ? anchor.position : default);
                // Its turn: for what else it goes by, a room box moved or a Rigidbody added.
                bool turn = i % ReaderSearchInterval == _sinceReaderSearch;
                if (!turn && !doors && _readerPlaces.TryGetValue(reader, out var was) && was.Equals(at)) {
                    continue;
                }
                _readerPlaces[reader] = at;
                if (!_readerRooms.TryGetValue(reader, out int previous)) {
                    previous = -1;
                }
                uint value = anchor == null ? ReaderValueOf(reader, previous) : ReaderValue(RoomOf(anchor.position, previous));
                _readerRooms[reader] = (int)(value & 0xFFu) - 2;
                reader.SetShaderUserValue(value);
            }
        }

        bool DoorsMoved() {
            if (_readerDoors.Length != _switches.Length) _readerDoors = new float[_switches.Length];
            bool moved = false;
            for (int s = 0; s < _switches.Length; s++) {
                float open = _switches[s] != null ? _switches[s].Open : 1f;
                moved |= open != _readerDoors[s];
                _readerDoors[s] = open;
            }
            return moved;
        }

        void SearchReaders() {
            _sinceReaderSearch = 0;
            _receiverSet.Clear();
            _receiverSet.UnionWith(_receivers);
            _readsLight.Clear();
            _foundReaders.Clear();
            Bounds box = Bounds;
            foreach (MeshRenderer renderer in FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude)) {
                if (_receiverSet.Contains(renderer) || !renderer.enabled || !box.Contains(renderer.bounds.center)) {
                    continue;
                }
                renderer.GetSharedMaterials(_materials);
                foreach (Material material in _materials) {
                    if (material == null) continue;
                    // Asked once a material: its shader's name is a new string every time.
                    if (!_readsLight.TryGetValue(material, out bool reads)) _readsLight[material] = reads = ReadsLight(material);
                    if (reads) {
                        _foundReaders.Add(renderer);
                        break;
                    }
                }
            }
            foreach (MeshRenderer reader in _readers) {
                if (!_foundReaders.Contains(reader)) {
                    // Destroyed renderers still have managed dictionary keys, but no native renderer to reset.
                    if (reader != null) reader.SetShaderUserValue(0u);
                    _readerRooms.Remove(reader);
                    _readerPlaces.Remove(reader);
                }
            }
            // A reader keeps the room it was last in over a search: the grid knows none close to a wall.
            _readers.Clear();
            _readers.AddRange(_foundReaders);
            if (_data.Layout == null) _statedRooms = BakedGiRoom.Named(FindObjectsByType<BakedGiRoom>());
            _fill.Find(FindObjectsByType<BakedGiBounceLight>());
        }

        // The room at a point. Beside a wall or in a doorway the grid knows none: what was in one stays there, and what
        // never was is outside.
        int RoomOf(Vector3 position, int previous) {
            int room = StatedRoomAt(position);
            if (room < 0) {
                room = _data.RoomAt(position);
            }
            if (room < 0) {
                room = _data.RoomAt(position + Vector3.up * 0.25f);
            }
            return room >= 0 ? room : previous >= 0 ? previous : _data.RoomCount - 1;
        }

        // What a probe reader's user value holds. Bits 0-7: 2 + the room it reads (1 and 0 are a texel receiver and none, as
        // Renderer.SetShaderUserValue's other users); 8-15: with two rooms, the room that its back reads + 1, else 0; 16-23: the
        // direction its front faces, the yaw in 256 steps; for a door in a switch's doorway 24-30: how open the switch is, in 127
        // steps, and 31: whether the room it swings into is the back's. BakedGiLit.hlsl picks one of the two for each pixel by the way the
        // pixel faces.
        static uint ReaderValue(int front, int back = -1, Vector3 facing = default) {
            if (back < 0 || back == front) {
                return 2u + (uint)front;
            }
            uint yaw = (uint)(Mathf.RoundToInt(Mathf.Atan2(facing.x, facing.z) / (2f * Mathf.PI) * 256f) & 255);
            return 2u + (uint)front | (uint)(back + 1) << 8 | yaw << 16;
        }

        // A thin object such as a door stands in a wall's plane between two rooms. It takes the room just beyond each
        // face: the front's for the pixels that face front, the back's for those that face back. A plate (a door) is thin along
        // one axis of its own, measured there so that a door swinging shut is as thin as when it stands shut. What has no thin
        // axis takes one room, the one it is in, when it is a loose thing on a Rigidbody (a carried candle); fixed to something
        // (a lock plate on a door) it faces along its own forward. A thick object goes by RoomOf.
        uint ReaderValueOf(MeshRenderer reader, int previous) {
            Vector3 centre = reader.bounds.center;
            Vector3 size = Vector3.Scale(reader.localBounds.extents, Abs(reader.transform.lossyScale));
            int axis = size.x < size.y ? (size.x < size.z ? 0 : 2) : (size.y < size.z ? 1 : 2);
            float thin = size[axis];
            if (thin > 0.25f) {
                return ReaderValue(RoomOf(centre, previous));
            }
            float second = Mathf.Min(axis == 0 ? size.y : size.x, axis == 2 ? size.y : size.z);
            Vector3 normal = reader.transform.TransformDirection(axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward);
            if (second < 2f * thin || Mathf.Abs(normal.y) > 0.7f) {
                if (reader.GetComponentInParent<Rigidbody>() != null) {
                    return ReaderValue(RoomOf(centre, previous));
                }
                normal = reader.transform.forward;
            }
            normal.y = 0f;
            if (normal.sqrMagnitude < 1e-4f) {
                return ReaderValue(RoomOf(centre, previous));
            }
            normal.Normalize();
            if (TryDoorwayValue(reader.transform, centre, normal, out uint doorway)) {
                return doorway;
            }
            // In an authored layout only a portal has two sides. A thin object near a wall stays in its own room.
            if (_data.Layout != null) return ReaderValue(_data.RoomAt(centre));
            // Past a double wall of 10 cm each, which a door hangs in one half of, and two voxels of a coarse grid.
            float past = thin + Mathf.Max(0.25f, 2f * _data.RoomSpacing);
            int front = KnownRoomAt(centre + normal * past);
            int back = KnownRoomAt(centre - normal * past);
            if (front < 0 && back < 0) {
                return ReaderValue(RoomOf(centre, previous));
            }
            return ReaderValue(front >= 0 ? front : back, back >= 0 ? back : front, normal);
        }

        // A door in a switch's doorway, and what is fixed to it (a lock plate): shut, each face reads its side of the doorway, and
        // as the switch opens both fade to the side the door has swung to, in step with the rooms' own light. The rooms come from
        // the doorway, not from where the door is, so nothing changes in one step as it swings. A door here is what hangs from a
        // parent on the doorway's jamb or in it: its hinge.
        bool TryDoorwayValue(Transform reader, Vector3 centre, Vector3 front, out uint value) {
            value = 0u;
            // What is fixed to a door panel goes by the panel: its hinge, and where it has swung to.
            Transform panel = reader;
            while (panel.parent != null && panel.parent.TryGetComponent(out MeshRenderer _)) {
                panel = panel.parent;
            }
            if (panel.parent == null) {
                return false;
            }
            if (panel != reader) {
                centre = panel.GetComponent<MeshRenderer>().bounds.center;
            }
            for (int i = 0; i < _switches.Length; i++) {
                BakedGiSwitch door = _switches[i];
                if (door == null || !door.TryGetDoorway(out Plane plane, out _)) {
                    continue;
                }
                (Vector3 bottom, _, _, Vector2 size) = door.Opening();
                Vector3 hinge = panel.parent.position;
                Vector3 shutArm = Flat(bottom - hinge);
                if (shutArm.magnitude > size.x * 0.5f + 0.2f || Flat(centre - bottom).magnitude > size.x
                    || centre.y < bottom.y - 0.2f || centre.y > bottom.y + size.y + 0.2f) {
                    continue;
                }
                Vector3 outward = plane.normal;
                int behind, beyond;
                if (_data.Layout != null) {
                    var link = _data.Layout.Portals[i];
                    outward = link.Outward;
                    behind = link.From;
                    beyond = link.To;
                } else {
                    Vector3 middle = bottom + Vector3.up * (size.y * 0.5f);
                    float past = door.Thickness * 0.5f + Mathf.Max(0.25f, 2f * _data.RoomSpacing);
                    beyond = KnownRoomAt(middle + outward * past);
                    behind = KnownRoomAt(middle - outward * past);
                }
                if (beyond < 0 || behind < 0 || beyond == behind) {
                    return false;
                }
                // The way the front faced when shut: the door as it is, or, swung far, turned back by the swing of its arm.
                Vector3 shut = Mathf.Abs(Vector3.Dot(front, outward)) >= 0.7f ? front
                    : Quaternion.AngleAxis(Vector3.SignedAngle(Flat(centre - hinge), shutArm, Vector3.up), Vector3.up) * front;
                bool frontIsBeyond = Vector3.Dot(shut, outward) > 0f;
                bool swungBeyond = Vector3.Dot(centre - bottom, outward) > 0f;
                uint open = (uint)Mathf.RoundToInt(door.Open * 127f);
                value = ReaderValue(frontIsBeyond ? beyond : behind, frontIsBeyond ? behind : beyond, front)
                    | open << 24 | (frontIsBeyond != swungBeyond ? 1u << 31 : 0u);
                return true;
            }
            return false;
        }

        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        static Vector3 Abs(Vector3 v) => new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

        int KnownRoomAt(Vector3 point) {
            int room = StatedRoomAt(point);
            if (room < 0) {
                room = _data.RoomAt(point);
            }
            return room >= 0 ? room : _data.RoomAt(point + Vector3.up * 0.25f);
        }

        // The bounce of the lights that were not baked, into the room each is in.
        void UpdateFill() {
            using var marker = s_fillMarker.Auto();
            if (_data.RoomCount == 0 || _fill == null) {
                return;
            }
            _fill.Update(_roomOf ??= RoomOf, Application.isPlaying ? Time.deltaTime : 0f);
            _fill.Bind();
        }

        // The baked room of the stated room box a point is in, or -1.
        int StatedRoomAt(Vector3 point) {
            if (_data.Layout != null) return _data.Layout.RoomAt(point);
            foreach ((BakedGiRoom stated, string name) in _statedRooms) {
                if (stated != null && stated.Box.Contains(point)) {
                    int room = Array.IndexOf(_data.RoomNames, name);
                    if (room >= 0) {
                        return room;
                    }
                }
            }
            return -1;
        }

        internal static bool ReadsLight(Material material) => material != null && material.shader != null
            && (material.shader.name == LitShaderName || material.GetTag(LightTag, false) == "Lit");

        void OnDrawGizmosSelected() {
            Gizmos.color = new Color(0.4f, 0.8f, 1f, 0.8f);
            Gizmos.DrawWireCube(transform.position, _size);
        }

        static class Ids {
            public static readonly int Light = Shader.PropertyToID("_BakedGiLight");
            public static readonly int Ao = Shader.PropertyToID("_BakedGiAo");
            public static readonly int AoOn = Shader.PropertyToID("_BakedGiAoOn");
            public static readonly int AoStrength = Shader.PropertyToID("_BakedGiAoStrength");
            public static readonly int AoDirect = Shader.PropertyToID("_BakedGiAoDirect");
            public static readonly int AoPages = Shader.PropertyToID("_BakedGiAoPages");
            public static readonly int AoPaged = Shader.PropertyToID("_BakedGiAoPaged");
            public static readonly int AoSize = Shader.PropertyToID("_BakedGiAoSize");
            public static readonly int AoBlocksWide = Shader.PropertyToID("_BakedGiAoBlocksWide");
            public static readonly int AoPagesWide = Shader.PropertyToID("_BakedGiAoPagesWide");
            public static readonly int ReflectionsFollowLight = Shader.PropertyToID("_BakedGiReflectionsFollowLight");
            public static readonly int RoomProbes = Shader.PropertyToID("_BakedGiRoomProbes");
            public static readonly int RoomCount = Shader.PropertyToID("_BakedGiRoomCount");
            public static readonly int ShadowCull = Shader.PropertyToID("_BakedGiShadowCull");
            public static readonly int ShadowSlope = Shader.PropertyToID("_BakedGiShadowSlope");
            public static readonly int ShadowUnits = Shader.PropertyToID("_BakedGiShadowUnits");
            public static readonly int ShadowTexels = Shader.PropertyToID("_BakedGiShadowTexels");
        }
    }
}
