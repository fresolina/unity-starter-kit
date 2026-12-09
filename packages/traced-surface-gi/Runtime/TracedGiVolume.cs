using System;
using System.Collections.Generic;
using System.IO;
using Unity.Profiling;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Acurati.TracedGi {
    /// <summary>
    /// Traced surface GI for the static geometry in a box (Docs/traced-surface-gi/design.md). In the Editor, Build Geometry derives everything the
    /// static geometry alone decides: the charts and their texel grids at up to four levels, the tiles, the islands, the sample
    /// points, the atlas of the light texture, the probes, contact occlusion and the BVH. At load, each receiver gets its
    /// UV1 in that atlas as an additional vertex stream, and materials using Traced Surface GI/Lit read the light texture
    /// as their ambient light. The light is traced on the GPU, a layer per light, and the sky, emission and Mixed lights
    /// can be baked in the Editor and loaded converged. <see cref="View"/> shows the texel layout instead, for debugging.
    /// </summary>
    // Kept on entering play mode: s_volumes is kept by OnEnable/OnDisable, also in edit mode, and with scene reload off
    // the volumes stay enabled into play mode, so clearing it would lose them. Ids are shader property IDs, fixed for the process.
    [NoAutoStaticsCleanup]
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Rendering/Traced Surface GI Volume")]
    public sealed class TracedGiVolume : MonoBehaviour, ISerializationCallbackReceiver {
        /// <summary>The global keyword that makes Traced Surface GI/Lit read the light texture.</summary>
        public const string Keyword = "_TRACED_SURFACE_GI";

        static readonly List<TracedGiVolume> s_volumes = new List<TracedGiVolume>();
        internal const int LightLegendFirstStop = -12;
        internal const int LightLegendStep = 4;
        internal static readonly Color32[] s_lightLegend = {
            new(32, 24, 78, 255), new(50, 79, 181, 255), new(40, 154, 227, 255), new(50, 207, 165, 255),
            new(173, 224, 89, 255), new(255, 207, 73, 255), new(247, 107, 56, 255), new(255, 226, 238, 255),
        };
        static readonly Vector4[] s_linearLightLegend = Array.ConvertAll(s_lightLegend, color => (Vector4)((Color)color).linear);
        static readonly Vector4[] s_gammaLightLegend = Array.ConvertAll(s_lightLegend, color => (Vector4)(Color)color);
        // The CPU side of a frame's update: the lights' changes, the readers, recording the commands.
        static readonly ProfilerMarker s_recordMarker = new ProfilerMarker("Traced Surface GI.Record");

        [Header("Build")]
        [Tooltip("The size of the box, centred on this object and aligned with the world's axes, whose static geometry " +
            "(renderers with Contribute Global Illumination) is built.")]
        [SerializeField] Vector3 _size = new Vector3(10f, 5f, 10f);

        [Tooltip("The size of the coarsest texel on a surface, in metres. Each renderer's Scale In Lightmap scales it. Build " +
            "Geometry after changing it.")]
        [SerializeField, Min(0.1f)] float _coarsestTexelSize = 2f;

        [Tooltip("How many levels of texels there are, each half the size of the one above: from a 2 m coarsest texel, 4 levels " +
            "end at 25 cm and 3 at 50 cm. Build Geometry after changing it.")]
        [SerializeField, Range(1, TracedGiData.Levels)] int _levels = TracedGiData.Levels;

        // The finest texel's size, as saved before the coarsest size and the level count replaced it.
        [SerializeField, HideInInspector] float _texelSize;

        [Tooltip("How far contact occlusion reaches from where surfaces meet, in metres: how wide the shading along a corner " +
            "is. Short, it stays a line at the seam; long, it spreads into a broad band. Build again after changing it.")]
        [SerializeField, Range(0.02f, 1f)] float _occlusionRadius = 0.12f;

        [Tooltip("Split the volume into cells, one per room the build finds (Docs/traced-surface-gi/design.md, Cells): each with a hierarchy of " +
            "only the geometry bordering it, which a ray traces first, going on into the whole scene only when it leaves the " +
            "room through an opening. Experimental; build again after changing it.")]
        [SerializeField] bool _splitIntoRooms;

        [Tooltip("Use room probes for moving objects and the surface GI preview. Build Geometry after changing this.")]
        [SerializeField] bool _buildRoomShading;
        [Tooltip("The doorways with doors that change at runtime, up to four. Build Geometry after changing them.")]
        [SerializeField] TracedGiDoorway[] _roomDoorways = Array.Empty<TracedGiDoorway>();

        // The one doorway, as saved before there was a list of them.
        [SerializeField, HideInInspector] bool _buildRoomDoorway;
        [SerializeField, HideInInspector] Vector3 _roomDoorwayPoint, _roomDoorwayOutward, _roomDoorwayInside;
        [SerializeField, HideInInspector] Vector2 _roomDoorwaySize;

        /// <summary>The most doorways a volume can have.</summary>
        public const int MaxDoorways = 4;

        public bool BuildRoomShading => _buildRoomShading;

        /// <summary>How many doorways are authored: none without room shading.</summary>
        public int RoomDoorwayCount => _buildRoomShading ? _roomDoorways.Length : 0;

        /// <summary>A doorway's plane, facing outward, and a point identifying the room behind it, in the world.</summary>
        public bool TryGetRoomDoorway(int index, out Plane plane, out Vector3 inside) {
            plane = default;
            inside = default;
            if (index < 0 || index >= RoomDoorwayCount) return false;
            TracedGiDoorway doorway = _roomDoorways[index];
            inside = transform.TransformPoint(doorway.Inside);
            Vector3 outward = transform.TransformDirection(doorway.Outward);
            if (outward.sqrMagnitude < 1e-6f) return false;
            plane = new Plane(outward.normalized, transform.TransformPoint(doorway.Point));
            return true;
        }

        // A doorway's opening in the world: the middle of its bottom edge, its up and sideways directions, its size.
        internal (Vector3 bottom, Vector3 up, Vector3 right, Vector2 size) RoomOpening(int index) {
            TracedGiDoorway doorway = _roomDoorways[index];
            Vector3 up = transform.up;
            Vector3 right = Vector3.Cross(up, transform.TransformDirection(doorway.Outward)).normalized;
            return (transform.TransformPoint(doorway.Point), up, right, doorway.Size);
        }

        [Header("Built")]
        [Tooltip("What Build derived from the static geometry: texels, tiles, islands and the atlas. It holds no light.")]
        [SerializeField] TextAsset _builtData;

        [SerializeField, HideInInspector] MeshRenderer[] _receivers = Array.Empty<MeshRenderer>();

        [Header("Baked")]
        [Tooltip("The baked light (Docs/traced-surface-gi/design.md, Baked lights): the sky and emission, and the lights whose Mode is Mixed, " +
            "converged in the Editor by Bake. They start solved; a light moved since, or a sky changed, converges as at runtime.")]
        [SerializeField] TextAsset _bake;

        [SerializeField, HideInInspector] Light[] _bakedLights = Array.Empty<Light>();

        [Header("Shading")]
        [Tooltip("Darken the indirect light and reflections where surfaces meet, in the corners and gaps finer than the texels: " +
            "contact occlusion, traced at build time four times finer than the texels, within Occlusion Radius. Off, the " +
            "texels' light is shown as it is.")]
        [SerializeField] bool _ambientOcclusion = true;

        [Tooltip("How dark contact occlusion is: the traced value raised to this power. 1 is as traced; above 1 deepens it, " +
            "most where it is already dark, at a seam or the foot of a thin leg; below 1 softens it.")]
        [SerializeField, Range(0f, 4f)] float _occlusionStrength = 2f;

        [Tooltip("How much contact occlusion also darkens the direct light, as URP's SSAO does by its Direct Lighting Strength: " +
            "0 leaves it to the lights' own shadows, 1 darkens it fully. Lit surfaces show contact shading only through it. " +
            "Forward and Forward+ only.")]
        [SerializeField, Range(0f, 1f)] float _occlusionOnDirect = 0.5f;

        [Tooltip("Scale the reflections to the traced light, so a closed room does not mirror the bright sky (Docs/traced-surface-gi/design.md, " +
            "Reflections). It evaluates the reflection probes a second time per pixel; off, the reflections are the probes' " +
            "as they are.")]
        [SerializeField] bool _reflectionsFollowLight = true;

        [Tooltip("In Play Mode, render the reflection probes in the box that are of type Custom and have no cubemap, into memory, once the " +
            "light shows at its coarsest level, and again after it has changed (Docs/traced-surface-gi/design.md, Captured probes). Nothing " +
            "is saved. A probe with a cubemap of its own is left alone.")]
        [SerializeField] bool _captureReflectionProbes = true;

        [Tooltip("How far a directional light moves, in degrees (up), before those probes are captured again, by its " +
            "elevation above the horizon in degrees (across): often around sunrise and sunset, seldom with the sun high.")]
        [SerializeField] AnimationCurve _probeSunStep = TracedGiReflectionCaptures.DefaultSunStep();

        [Tooltip("Give a light whose brightness changes nearly every frame, such as a flickering fire, a light map of its own, " +
            "at most two of them (Docs/traced-surface-gi/design.md, Flickering lights). Its flicker then changes a shader value instead of " +
            "composing the light again every frame, for one more texture read per pixel while it flickers.")]
        [SerializeField] bool _flickerMaps = true;

        [Header("Solving")]
        [Tooltip("The most rays each texel and coarse record takes of a light at runtime before it stops tracing. The first half, " +
            "at most 2048, settle the bounces and the rest are averaged. More rays, less noise, and longer to converge.")]
        [SerializeField, Range(TracedGiRuntime.GroupSize, TracedGiRuntime.MaxRaysPerTexel)] int _raysPerTexel = TracedGiRuntime.DefaultRaysPerTexel;

        [Tooltip("Light probes (for objects that move) traced each frame, 64 rays each, in turn. A volume with more probes solves " +
            "them more slowly; every probe is traced every frame while the light is solving, so a large volume's probes can cost " +
            "more than its surfaces.")]
        [SerializeField, Min(1)] int _probesPerFrame = TracedGiRuntime.DefaultProbeBudget;

        [Tooltip("The most rays each texel and coarse record takes in a bake: more than at runtime, since a bake has no frame to keep.")]
        [SerializeField, Range(TracedGiRuntime.GroupSize, TracedGiRuntime.MaxRaysPerTexel)] int _bakeRaysPerTexel = 4 * TracedGiRuntime.DefaultRaysPerTexel;

        [Tooltip("A record starts tracing only once its coarser parent has all its rays, so each level starts from a converged " +
            "one: 2 m first, then 1 m, 50 cm and 25 cm. Off, a record starts once its parent's bounces have settled, so the " +
            "levels overlap and the fine ones arrive sooner. Changing it starts the light again from nothing.")]
        [SerializeField] bool _waitForParents;

        [Tooltip("A texel or coarse record is faded in once it has this many percent of Rays Per Texel (in a bake, of Bake Rays " +
            "Per Texel), or sooner once its noise is low enough (Fade In Noise Percent). When the sun moves, the old picture stays " +
            "until every texel and record has this share of the rays it traces after a move: higher is smoother and later. Changing it " +
            "starts the light again from nothing.")]
        [SerializeField, Range(0f, 100f)] float _fadeInRaysPercent = 100f * TracedGiRuntime.DefaultFadeInRays;

        [Tooltip("The noise, in percent (the standard error of a texel's light against the light), at which it is faded in before it " +
            "has Fade In Rays Percent. Higher, light shows sooner and rougher. Changing it starts the light again from nothing.")]
        [SerializeField, Range(1f, 100f)] float _fadeInNoisePercent = 100f * TracedGiRuntime.DefaultFadeInNoise;

        [Tooltip("How far a record whose light is still noisy is shown pulled toward the record above it (a coarser one, which averages " +
            "the rays of the records beside it): 0 off, 1 weighs the two by their noise. A record that is as quiet as its parent, or " +
            "whose light differs from the parent's by more than their noise explains (a shadow's edge), keeps its own. It changes what " +
            "is shown, not the rays or a bake, and it fades away as the rays accumulate.")]
        [SerializeField, Range(0f, 1f)] float _denoise;

        [Header("Moving sun")]
        [Tooltip("A directional light (a sun or a moon) that keeps moving does not make its layer solve again every frame: its layer keeps " +
            "the light it has solved, and the move that is waiting is applied, to the light as it is by then, once no record of the layer " +
            "wants rays. A slow sun then changes the light in steps, each solved in full, instead of never settling. Point and spot " +
            "lights, whose moves are rare, always solve at once.")]
        [SerializeField] bool _deferSunMoves = true;
        [Tooltip("How many record levels, coarsest first, a layer solves again when its move is applied: 1 the 2 m records only (the " +
            "quickest), 2 down to 1 m, 3 down to 50 cm, 4 all of them. The finer levels of such a layer are not solved and not shown: " +
            "its light has that resolution (blocky at 1) until it starts again or a move is applied with 4.")]
        [SerializeField, Range(1, 4)] int _moveSolveLevels = 4;
        [Header("Editor")]
        [Tooltip("Solve the light in the Editor outside Play mode, as it converges and when lights change. Off, the light texture " +
            "keeps what it last held; in Play mode the light is always solved.")]
        [SerializeField] bool _resolveInEditor = true;

        [Header("Debug")]
        [Tooltip("Off keeps normal shading. Light shows the traced surface atlas without material shading. Albedo, Records " +
            "and Convergence show the selected record level. Extra Patches highlights split islands, fine pixels and room seams.")]
        [SerializeField] TracedGiView _view;

        [SerializeField, HideInInspector] TracedGiLightDisplay _lightDisplay;
        [SerializeField, HideInInspector, Range(-24f, 24f)] float _debugExposureStops = 0f;

        [Tooltip("The level the debug views show: 0 is the finest texel, each next one twice its size.")]
        [SerializeField, Range(0, TracedGiData.Levels - 1)] int _level;

        TracedGiRuntime _runtime;
        CommandBuffer _commands;
        TracedGiLights _lights;
        Mesh[] _streams = Array.Empty<Mesh>();
        // Probe readers (Docs/traced-surface-gi/design.md, Frame step 8): renderers with Traced Surface GI/Lit in the box that are not texel
        // receivers, small or moving objects. Searched for again every so many frames; their centres are sent each frame.
        const int ReaderSearchInterval = 30;
        readonly List<MeshRenderer> _readers = new List<MeshRenderer>();
        readonly List<Vector3> _readerCentres = new List<Vector3>();
        int _sinceReaderSearch = ReaderSearchInterval;
        bool _composeNeeded;
        readonly TracedGiReflectionCaptures _captures = new TracedGiReflectionCaptures();
        int _sinceProbeSearch = ReaderSearchInterval;
        // The bake as loaded with the built data, null when there is none or it does not fit; whether its emission and sky
        // layers are still to be loaded (on the runtime's first frame); and what became of each baked layer, for the
        // inspector.
        TracedGiBake _bakeData;
        bool _skyPending;
        string _bakeStatus = "";

        /// <summary>The box whose static geometry is built, in world space.</summary>
        public Bounds Bounds => new Bounds(transform.position, _size);
        /// <summary>The finest texel's size, in metres: the coarsest halved down through the levels (build time).</summary>
        public float TexelSize => _coarsestTexelSize / (1 << (_levels - 1));
        /// <summary>The coarsest texel's size, in metres (build time).</summary>
        public float CoarsestTexelSize {
            get => _coarsestTexelSize;
            set => _coarsestTexelSize = Mathf.Max(0.1f, value);
        }
        /// <summary>How many levels of texels there are, each half the size of the one above (build time).</summary>
        public int LevelCount {
            get => _levels;
            set => _levels = Mathf.Clamp(value, 1, TracedGiData.Levels);
        }

        void ISerializationCallbackReceiver.OnBeforeSerialize() { }

        void ISerializationCallbackReceiver.OnAfterDeserialize() {
            if (_texelSize > 0f) {
                _coarsestTexelSize = _texelSize * 8f;
                _texelSize = 0f;
            }
            if (_buildRoomDoorway) {
                _roomDoorways = new[] { new TracedGiDoorway {
                    Point = _roomDoorwayPoint, Outward = _roomDoorwayOutward, Inside = _roomDoorwayInside, Size = _roomDoorwaySize,
                } };
                _buildRoomDoorway = false;
            }
        }

        /// <summary>How far contact occlusion reaches, in metres (build time).</summary>
        public float OcclusionRadius => _occlusionRadius;
        /// <summary>Whether the build splits the volume into a cell per room (build time).</summary>
        public bool SplitIntoRooms {
            get => _splitIntoRooms;
            set => _splitIntoRooms = value;
        }

        /// <summary>How much contact occlusion darkens the direct light, 0 to 1.</summary>
        public float OcclusionOnDirect {
            get => _occlusionOnDirect;
            set {
                _occlusionOnDirect = value;
                if (_runtime != null) {
                    BindGlobals();
                }
            }
        }

        /// <summary>The power contact occlusion is raised to when shown.</summary>
        public float OcclusionStrength {
            get => _occlusionStrength;
            set {
                _occlusionStrength = value;
                if (_runtime != null) {
                    BindGlobals();
                }
            }
        }

        public TextAsset BuiltData => _builtData;
        /// <summary>The baked light, or null.</summary>
        public TextAsset Bake => _bake;
        internal IReadOnlyList<Light> BakedLights => _bakedLights;
        /// <summary>What became of the baked light at the last load: loaded, out of date, or why it was not.</summary>
        public string BakeStatus => _bakeStatus;

        /// <summary>Replaces the baked light and the lights it holds, and starts the light again with it. Called by a bake.</summary>
        internal void SetBake(TextAsset bake, Light[] lights) {
            _bake = bake;
            _bakedLights = lights ?? Array.Empty<Light>();
            Restart();
        }
        /// <summary>True when built data is loaded and the light texture is bound.</summary>
        public bool IsRunning => _runtime != null;
        internal TracedGiRuntime Runtime => _runtime;
#if UNITY_EDITOR
        internal float RoomProbePreviewWeight => _runtime != null && _runtime.RoomLightingReady && Active == this
            ? Shader.GetGlobalFloat("_TracedGiRoomSurfaceWeight") : 0f;
#endif

        /// <summary>Whether the light is solved in the Editor outside Play mode; in Play mode it always is.</summary>
        public bool ResolveInEditor {
            get => _resolveInEditor;
            set => _resolveInEditor = value;
        }

        /// <summary>Whether the reflections are scaled to the traced light (a second probe evaluation per pixel).</summary>
        public bool ReflectionsFollowLight {
            get => _reflectionsFollowLight;
            set {
                _reflectionsFollowLight = value;
                if (_runtime != null) {
                    BindGlobals();
                }
            }
        }

        /// <summary>
        /// Whether Play Mode captures the reflection probes in the box of type Custom with no cubemap into memory
        /// once the light shows at its coarsest level.
        /// </summary>
        public bool CaptureReflectionProbes {
            get => _captureReflectionProbes;
            set => _captureReflectionProbes = value;
        }

        /// <summary>
        /// Captures those probes again: for a change the volume cannot see, such as an object
        /// moved or a material changed.
        /// </summary>
        public void RecaptureReflectionProbes() {
            _captures.Invalidate();
#if UNITY_EDITOR
            UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
#endif
        }

        /// <summary>Whether flickering lights get light maps of their own, so their flicker composes nothing.</summary>
        public bool FlickerMaps {
            get => _flickerMaps;
            set => _flickerMaps = value;
        }

        /// <summary>Whether contact occlusion darkens the indirect light and reflections.</summary>
        public bool AmbientOcclusion {
            get => _ambientOcclusion;
            set {
                _ambientOcclusion = value;
                if (_runtime != null) {
                    BindGlobals();
                }
            }
        }

        /// <summary>The most rays per record at runtime (<see cref="TracedGiRuntime.RaysPerTexel"/>).</summary>
        public int RaysPerTexel {
            get => _raysPerTexel;
            set => _raysPerTexel = Mathf.Clamp(value, TracedGiRuntime.GroupSize, TracedGiRuntime.MaxRaysPerTexel);
        }

        /// <summary>Probes traced per frame at runtime (<see cref="TracedGiRuntime.ProbeBudget"/>).</summary>
        public int ProbesPerFrame {
            get => _probesPerFrame;
            set => _probesPerFrame = Mathf.Max(1, value);
        }

        /// <summary>Averaged rays per record in a bake.</summary>
        public int BakeRaysPerTexel {
            get => _bakeRaysPerTexel;
            set => _bakeRaysPerTexel = Mathf.Clamp(value, TracedGiRuntime.GroupSize, TracedGiRuntime.MaxRaysPerTexel);
        }

        /// <summary>The percent of the rays per record at which light is faded in (<see cref="TracedGiRuntime.FadeInRays"/>).</summary>
        public float FadeInRays {
            get => _fadeInRaysPercent;
            set => _fadeInRaysPercent = Mathf.Clamp(value, 0f, 100f);
        }

        /// <summary>The noise in percent at which light is faded in before that (<see cref="TracedGiRuntime.FadeInNoise"/>).</summary>
        public float FadeInNoise {
            get => _fadeInNoisePercent;
            set => _fadeInNoisePercent = Mathf.Clamp(value, 1f, 100f);
        }

        /// <summary>Whether a record waits for its parent to have all its rays before it starts tracing.</summary>
        public bool WaitForParents {
            get => _waitForParents;
            set => _waitForParents = value;
        }

        /// <summary>Whether a moving directional light's layer finishes solving the light's last move before it takes the next.</summary>
        public bool DeferSunMoves {
            get => _deferSunMoves;
            set => _deferSunMoves = value;
        }

        /// <summary>How many record levels, coarsest first, a layer solves again when its move is applied (1 only the coarsest).</summary>
        public int MoveSolveLevels {
            get => _moveSolveLevels;
            set => _moveSolveLevels = Mathf.Clamp(value, 1, TracedGiData.Levels);
        }

        /// <summary>
        /// Starts the light again from nothing: the built data loaded anew, every layer converging from its first frame.
        /// Unlike switching the component off and on, it leaves the scene unmodified.
        /// </summary>
        public void Restart() {
            Unload();
            Load();
#if UNITY_EDITOR
            UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
            UnityEditor.SceneView.RepaintAll();
#endif
        }
        readonly Bounds?[] _doorSlabs = new Bounds?[MaxDoorways];
        readonly MeshRenderer[] _doorPanels = new MeshRenderer[MaxDoorways];
        readonly Vector4[] _slabMin = new Vector4[MaxDoorways], _slabMax = new Vector4[MaxDoorways];
        readonly Vector4[] _doorwayRooms = new Vector4[MaxDoorways], _doorwayPlanes = new Vector4[MaxDoorways],
            _doorMiddles = new Vector4[MaxDoorways];
        readonly Dictionary<MeshRenderer, (Vector3 position, int room)> _roomReaders = new();
        readonly List<MeshRenderer> _roomReadersToRemove = new();
        // The doorways whose occluder changed since the last update, a bit each.
        uint _changedDoorways;
        // Whether the held picture is a traced one: then it stays up until the new light is ready, without the room estimate.
        bool _doorHasPicture;
        double _doorFadeStart = -1;
        float _doorFadeProgress;
        double _roomPreviewStart = -1;

        /// <summary>Sets an authored doorway's opaque, axis-aligned closed panel, or clears it when open.</summary>
        /// <param name="closedSlab">The closed panel's bounds, which block the traced light, or null when open.</param>
        /// <param name="panel">
        /// The door's renderer. It and the renderers under it (a lock plate, a handle) are lit on each side of the door's
        /// middle by the room on that side.
        /// </param>
        /// <param name="doorway">Which of the volume's doorways, as listed.</param>
        public void SetDoorwayOccluder(Bounds? closedSlab, MeshRenderer panel, int doorway = 0) {
            if (!_buildRoomShading || _runtime == null || doorway < 0 || doorway >= _runtime.DoorwayCount) return;
            _doorPanels[doorway] = panel;
            if (Nullable.Equals(_doorSlabs[doorway], closedSlab)) return;
            _doorSlabs[doorway] = closedSlab;
            _changedDoorways |= 1u << doorway;
        }

        internal IReadOnlyList<MeshRenderer> Receivers => _receivers;

        public TracedGiView View {
            get => _view;
            set {
                _view = value;
                _composeNeeded = true;
            }
        }

        public int Level {
            get => _level;
            set {
                _level = Mathf.Clamp(value, 0, TracedGiData.Levels - 1);
                _composeNeeded = true;
            }
        }

        /// <summary>The volume Traced Surface GI/Lit reads: the first enabled one with its data loaded, or null.</summary>
        internal static TracedGiVolume Active {
            get {
                foreach (TracedGiVolume volume in s_volumes) {
                    if (volume._runtime != null) {
                        return volume;
                    }
                }
                return null;
            }
        }

        /// <summary>Replaces the built data and the renderers that read it, and loads them. Called by the build.</summary>
        internal void SetBuilt(TextAsset data, MeshRenderer[] receivers) {
            Unload();
            _builtData = data;
            _receivers = receivers;
            if (isActiveAndEnabled) {
                Load();
            }
        }

        void OnEnable() {
            s_volumes.Add(this);
            RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
            Load();
        }

        void OnDisable() {
            RenderPipelineManager.beginContextRendering -= OnBeginContextRendering;
            s_volumes.Remove(this);
            Unload();
        }

        // Outside the render callback: a probe is asked to render between frames.
        void Update() {
            if (_runtime == null || Active != this || (!Application.isPlaying && !_resolveInEditor)) {
                return;
            }
            // Unity can queue a native probe render in Edit Mode without drawing it, then carry its stale
            // render ID into Play Mode. Keep the editor GI preview running without scheduling those requests.
            if (!Application.isPlaying || !_captureReflectionProbes) {
                _captures.Clear();
                _sinceProbeSearch = ReaderSearchInterval;
                return;
            }
            if (++_sinceProbeSearch >= ReaderSearchInterval) {
                _sinceProbeSearch = 0;
                _captures.Find(Bounds);
            }
            if (_view == TracedGiView.Off && !_runtime.RoomAtlasHeld) {
                _captures.Step(_runtime, Time.realtimeSinceStartupAsDouble, _probeSunStep);
            }
            QueueEditorFrame();
        }

        // The Editor draws only when something changes: while a layer converges, or a probe waits for its capture, ask for
        // the next frame.
        void QueueEditorFrame() {
#if UNITY_EDITOR
            if (!Application.isPlaying && _runtime != null && (_runtime.Converging != 0u || _captures.Pending || _runtime.RoomAtlasHeld || (_doorFadeStart >= 0 && _doorFadeProgress < 1f))) {
                UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
                UnityEditor.SceneView.RepaintAll();
            }
#endif
        }

        void OnValidate() {
            _composeNeeded = true;
            if (_runtime != null) {
                BindGlobals();
            }
        }

        void Load() {
            if (_builtData == null) {
                return;
            }
            if (!SystemInfo.supportsComputeShaders) {
                Debug.LogWarning("Traced surface GI needs compute shaders, which this platform does not support.", this);
                return;
            }
            if (SystemInfo.maxComputeBufferInputsCompute < TracedGiRuntime.StorageBuffers) {
                Debug.LogWarning($"Traced surface GI needs {TracedGiRuntime.StorageBuffers} storage buffers in a compute shader, and this "
                    + $"device has {SystemInfo.maxComputeBufferInputsCompute}. It stays off.", this);
                return;
            }
            var compute = Resources.Load<ComputeShader>(TracedGiRuntime.ComputeResourcePath);
            if (compute == null) {
                Debug.LogError("Traced surface GI could not load its compute shader from Resources/TracedGi.", this);
                return;
            }
            TracedGiData data;
            try {
                data = TracedGiData.FromBytes(_builtData.bytes);
            } catch (InvalidDataException e) {
                Debug.LogError($"{name}: {e.Message}", this);
                return;
            }
            if (data.ReceiverUv.Length != _receivers.Length) {
                Debug.LogError($"{name}: the built data has {data.ReceiverUv.Length} receivers and the volume lists " +
                    $"{_receivers.Length}: build it again.", this);
                return;
            }
            bool roomProbes = _buildRoomShading && TracedGiRuntime.SupportsRoomProbes(data);
            if (_buildRoomShading && !roomProbes) {
                Debug.LogWarning($"{name}: room shading needs rebuilt room data and support for its GPU textures. Using the probe grid.", this);
            }
            _runtime = new TracedGiRuntime(compute, data, roomProbes: roomProbes);
            _commands ??= new CommandBuffer { name = "Traced Surface GI" };
            _lights = new TracedGiLights();
            AttachStreams(data);
            LoadBake(data);
            _composeNeeded = true;
            BindGlobals();
        }

        // The bake, if it was baked on this built data; its layers are handed to the runtime as their layers start.
        void LoadBake(TracedGiData data) {
            _bakeData = null;
            _skyPending = false;
            _bakeStatus = "";
            if (_bake == null || (_runtime.RoomProbeCount > 0 && data.Doorways.Length > 0)) {
                return;
            }
            try {
                _bakeData = TracedGiBake.FromBytes(_bake.bytes);
            } catch (InvalidDataException e) {
                _bakeStatus = e.Message;
                Debug.LogWarning($"{name}: {e.Message}", this);
                return;
            }
            if (_bakeData.DataHash != TracedGiBake.Hash(_builtData.bytes) || _bakeData.RecordCount != data.RecordCount
                || _bakeData.TexelCount != data.TexelCount || _bakeData.ProbeCount != data.ProbePositions.Length) {
                _bakeData = null;
                _bakeStatus = "Baked on other built data: bake again. The light converges at runtime until then.";
                Debug.LogWarning($"{name}: the baked light was baked on other built data: bake again.", this);
                return;
            }
            _skyPending = true;
        }

        // The baked layers for the layers starting this frame: the emission and sky layers on the runtime's first (they
        // hold for any sky), and a baked light's when it gets its layer. A light placed otherwise than when it was baked
        // converges as at runtime.
        void HandBakedLayers(uint fresh) {
            if (_bakeData == null) {
                return;
            }
            var notes = new List<string>();
            bool skyLoaded = false;
            foreach (TracedGiBake.Layer baked in _bakeData.Layers) {
                if (!baked.IsLight) {
                    if (_skyPending && baked.Index >= 0 && baked.Index < TracedGiLights.Layers) {
                        _runtime.LoadBaked(baked.Index, baked);
                        skyLoaded = true;
                    }
                    continue;
                }
                Light light = baked.LightIndex >= 0 && baked.LightIndex < _bakedLights.Length ? _bakedLights[baked.LightIndex] : null;
                for (int layer = 1; layer < TracedGiLights.LightLayers; layer++) {
                    if ((fresh & (1u << layer)) == 0u || light == null || _lights.LightOf(layer) != light) {
                        continue;
                    }
                    if (TracedGiLights.Moved(baked.Placement, TracedGiLights.Place(light))) {
                        notes.Add($"{light.name}: moved since the bake, converging");
                    } else {
                        _runtime.LoadBaked(layer, baked);
                        notes.Add($"{light.name}: baked");
                    }
                }
            }
            if (skyLoaded) {
                notes.Insert(0, "sky and emission: baked");
            }
            _skyPending = false;
            if (notes.Count > 0) {
                _bakeStatus = string.Join("; ", notes) + ".";
            }
        }

        // Each receiver's UV1 in the atlas, as an additional vertex stream that overrides the mesh's own UV1 without
        // changing the mesh asset (Docs/traced-surface-gi/design.md, Atlas). The streams are not saved with the scene: they are made at
        // every load from the built data.
        void AttachStreams(TracedGiData data) {
            _streams = new Mesh[_receivers.Length];
            for (int r = 0; r < _receivers.Length; r++) {
                MeshRenderer receiver = _receivers[r];
                if (receiver == null || !receiver.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null) {
                    continue;
                }
                Vector2[] uvs = data.ReceiverUv[r];
                if (receiver.isPartOfStaticBatch) {
                    Debug.LogWarning($"{receiver.name} is statically batched, which drops its traced GI light: turn off its " +
                        "Batching Static (building the traced GI does). It keeps URP's ambient light until then.", receiver);
                    continue;
                }
                if (filter.sharedMesh.vertexCount != uvs.Length) {
                    Debug.LogWarning($"{receiver.name}'s mesh has changed since the traced GI was built: build it again. " +
                        "It keeps URP's ambient light until then.", receiver);
                    continue;
                }
                var stream = new Mesh { name = $"{receiver.name} (traced GI UV1)", hideFlags = HideFlags.DontSave };
                stream.SetVertexBufferParams(uvs.Length, new VertexAttributeDescriptor(VertexAttribute.TexCoord1, VertexAttributeFormat.Float32, 2));
                stream.SetVertexBufferData(uvs, 0, 0, uvs.Length);
                stream.UploadMeshData(true);
                receiver.additionalVertexStreams = stream;
                receiver.SetShaderUserValue(1u);
                _streams[r] = stream;
            }
        }

        void Unload() {
            for (int r = 0; r < _streams.Length; r++) {
                if (_streams[r] == null) {
                    continue;
                }
                if (r < _receivers.Length && _receivers[r] != null) {
                    _receivers[r].additionalVertexStreams = null;
                    _receivers[r].SetShaderUserValue(0u);
                }
                if (Application.isPlaying) {
                    Destroy(_streams[r]);
                } else {
                    DestroyImmediate(_streams[r]);
                }
            }
            _streams = Array.Empty<Mesh>();
            foreach (MeshRenderer reader in _readers) {
                if (reader != null) {
                    reader.SetShaderUserValue(0u);
                }
            }
            _readers.Clear();
            _roomReaders.Clear();
            _sinceReaderSearch = ReaderSearchInterval;
            _captures.Clear();
            _sinceProbeSearch = ReaderSearchInterval;
            _runtime?.Dispose();
            _runtime = null;
            _changedDoorways = 0u;
            _doorFadeStart = -1;
            _roomPreviewStart = -1;
            _doorFadeProgress = 0f;
            _commands?.Release();
            _commands = null;
            BindGlobals();
        }

        /// <summary>Points Traced Surface GI/Lit at the active volume's light texture, or turns its keyword off when there is none.</summary>
        static void BindGlobals() {
            TracedGiVolume active = Active;
            BindShadowState(active != null);
            Shader.SetGlobalInteger("_TracedGiRoomCount", 0);
            Shader.SetGlobalInteger(Ids.RoomTapFilter, active != null && active._runtime.UseRoomTapFilter ? 1 : 0);
            Shader.SetGlobalInteger(Ids.DebugView, active == null ? 0 : (int)active._view);
            if (active == null) {
                Shader.SetGlobalInteger(Ids.DoorAtlasHeld, 0);
                Shader.DisableKeyword(Keyword);
                Shader.SetKeyword(FlickerKeywordId, false);
                return;
            }
            TracedGiRuntime visible = active._runtime;
            Shader.SetGlobalVector(Ids.AtlasSize, new Vector4(visible.LightTexture.width, visible.LightTexture.height, 0f, 0f));
            Shader.SetGlobalTexture(Ids.Light, visible.SunAtlasHeld ? visible.PreviousAtlas[0] : visible.LightTexture);
            Shader.SetGlobalTexture(Ids.FlickerLight0, visible.SunAtlasHeld ? visible.PreviousAtlas[1] : visible.FlickerTextures[0]);
            Shader.SetGlobalTexture(Ids.FlickerLight1, visible.SunAtlasHeld ? visible.PreviousAtlas[2] : visible.FlickerTextures[1]);
            Shader.SetGlobalInteger(Ids.DoorAtlasHeld, visible.DoorAtlasHeld ? 1 : 0);
            if (visible.DoorAtlasHeld) {
                Shader.SetGlobalTexture(Ids.DoorLight, visible.PreviousAtlas[0]);
                Shader.SetGlobalTexture(Ids.DoorFlickerLight0, visible.PreviousAtlas[1]);
                Shader.SetGlobalTexture(Ids.DoorFlickerLight1, visible.PreviousAtlas[2]);
            }
            active.SetFlickerMultipliers();
            Shader.SetGlobalTexture(Ids.Ao, active._runtime.AoTexture);
            Shader.SetGlobalInteger(Ids.AoOn, active._ambientOcclusion ? 1 : 0);
            Shader.SetGlobalFloat(Ids.AoStrength, active._occlusionStrength);
            Shader.SetGlobalFloat(Ids.AoDirect, active._occlusionOnDirect);
            Shader.SetGlobalInteger(Ids.ReflectionsFollowLight, active._reflectionsFollowLight ? 1 : 0);
            Shader.SetGlobalBuffer(Ids.ReaderSH, visible.ReaderSH);
            Shader.SetGlobalInteger(Ids.ReaderCount, active._readers.Count);
            Shader.EnableKeyword(Keyword);
        }

        // The render state of the shadow caster pass of Traced Surface GI/Lit, and of other shaders that read this light:
        // while a volume lights the scene, both sides (TracedGiShadowPass.hlsl), else URP's. Such a pass has
        // Cull [_TracedGiShadowCull] and Offset [_TracedGiShadowSlope], [_TracedGiShadowUnits], and declares none of the
        // three as a property.
        static void BindShadowState(bool traced) {
            Shader.SetGlobalFloat(Ids.ShadowCull, (float)(traced ? CullMode.Off : CullMode.Back));
            // Cancels the depth bias URP sets around every shadow slice (slope 2.5, constant 1), and then moves casters 3
            // texels of slope towards the light, for lamps: TracedGiShadowPass.hlsl takes those back for the sun.
            Shader.SetGlobalFloat(Ids.ShadowSlope, traced ? -5.5f : 0f);
            Shader.SetGlobalFloat(Ids.ShadowUnits, traced ? -1f : 0f);
            Shader.SetGlobalFloat(Ids.ShadowTexels, traced ? ShadowTexels() : 0f);
        }

        // The texels across one cascade of the main light's shadow map, as URP lays them out: for TracedGiShadowPass.hlsl.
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

        // Before any camera renders: the light doesn't depend on the view, so it is updated once for every camera and both
        // eyes, and only while something is left to do: a layer converging, or a multiplier or the view changed.
        void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras) {
            if (_runtime == null || Active != this) {
                return;
            }
            // In the Editor, outside Play mode: only when resolving there is on.
            bool editing = !Application.isPlaying;
            if (editing && !_resolveInEditor) {
                return;
            }
            s_recordMarker.Begin();
            FindReaders();
            uint moved = _lights.Update(out bool _, out uint fresh);
            uint changedDoorways = _changedDoorways;
            HandBakedLayers(fresh);
            // A flickering light's own changes need no compose: the shader multiplies its map (SetFlickerMultipliers).
            for (int slot = 0; slot < TracedGiLights.FlickerSlots; slot++) {
                _runtime.FlickerLayers[slot] = _flickerMaps ? _lights.Flickering[slot] : 0;
            }
            uint flickering = 0u;
            foreach (int layer in _runtime.FlickerLayers) {
                flickering |= layer > 0 ? 1u << layer : 0u;
            }
            bool multipliersChanged = (_lights.ChangedMultipliers & ~flickering) != 0u;
            _commands.Clear();
            if (changedDoorways != 0u) {
                // Before the first traced picture has faded in there is nothing older to show than the room estimate.
                if (!_runtime.RoomAtlasHeld) _doorHasPicture = _doorFadeProgress >= 1f;
                _runtime.HoldRoomLighting(_commands);
                _changedDoorways = 0u;
                _roomPreviewStart = Time.realtimeSinceStartupAsDouble;
                _doorFadeStart = -1;
                _doorFadeProgress = 0f;
                BindGlobals();
            }
            int slabs = 0;
            foreach (Bounds? closed in _doorSlabs) {
                if (!(closed is Bounds slab)) continue;
                _slabMin[slabs] = slab.min;
                _slabMax[slabs++] = slab.max;
            }
            _commands.SetGlobalInteger(Ids.SlabCount, slabs);
            _commands.SetGlobalVectorArray(Ids.SlabMin, _slabMin);
            _commands.SetGlobalVectorArray(Ids.SlabMax, _slabMax);
            _runtime.WaitForParents = _waitForParents;
            _runtime.FadeInRays = _fadeInRaysPercent / 100f;
            _runtime.FadeInNoise = _fadeInNoisePercent / 100f;
            if (!Mathf.Approximately(_runtime.Denoise, _denoise)) {
                _runtime.Denoise = _denoise;
                _composeNeeded = true;
            }
            _runtime.DeferDirectionalMoves = _deferSunMoves;
            _runtime.MoveSolveLevels = _moveSolveLevels;
            // The cells nearest a camera are solved first: a game camera's, else the first camera's (the Scene view's).
            Camera nearest = null;
            foreach (Camera camera in cameras) {
                if (camera != null && (nearest == null || (camera.cameraType == CameraType.Game && nearest.cameraType != CameraType.Game))) {
                    nearest = camera;
                }
            }
            // Auxiliary render contexts may have no cameras; retain the last real view's priority.
            if (nearest != null) _runtime.CameraPosition = nearest.transform.position;
            _runtime.RaysPerTexel = _raysPerTexel;
            _runtime.ProbeBudget = _probesPerFrame;
            _runtime.CanHoldSunLighting = _doorFadeProgress >= 1f && !_runtime.RoomAtlasHeld;
            bool sunWasHeld = _runtime.SunAtlasHeld;
            TracedGiProfiling.Update.Begin(_commands);
            bool recorded = _runtime.Record(_commands, _view, _level, _lights.Occupied, moved, fresh, _lights.Data, _lights.Multipliers,
                new SHCoefficients(RenderSettings.ambientProbe), _composeNeeded || multipliersChanged, changedDoorways);
            TracedGiProfiling.Update.End(_commands);
            s_recordMarker.End();
            if (recorded) {
                context.ExecuteCommandBuffer(_commands);
                TracedGiProfiling.LastUpdateFrame = Time.frameCount;
            }
            _composeNeeded = false;
            if (!sunWasHeld && _runtime.SunAtlasHeld) {
                _doorHasPicture = true;
                _doorFadeStart = -1;
                _doorFadeProgress = 0f;
                BindGlobals();
            }
            BlendDoorLighting(context);
            // The quality level may have changed the shadow map.
            Shader.SetGlobalFloat(Ids.ShadowTexels, ShadowTexels());
            Shader.SetGlobalInteger(Ids.DebugView, (int)_view);
            if (_view == TracedGiView.Light) {
                Shader.SetGlobalInteger(Ids.LightDisplay, (int)_lightDisplay);
                Shader.SetGlobalFloat(Ids.DebugExposureScale, Mathf.Pow(2f, _debugExposureStops));
                if (_lightDisplay == TracedGiLightDisplay.FalseColor) {
                    Shader.SetGlobalVectorArray(Ids.LightLegend, QualitySettings.activeColorSpace == ColorSpace.Linear
                        ? s_linearLightLegend : s_gammaLightLegend);
                    Shader.SetGlobalVector(Ids.LightLegendRange, new Vector4(LightLegendFirstStop, 1f / LightLegendStep, s_lightLegend.Length - 1, 0f));
                }
            }
            if (_runtime.DebugTexture != null) Shader.SetGlobalTexture(Ids.DebugAtlas, _runtime.DebugTexture);
            SetFlickerMultipliers();
            QueueEditorFrame();
        }

        void BlendDoorLighting(ScriptableRenderContext context) {
            if (!_runtime.RoomLightingReady) return;
            double now = Time.realtimeSinceStartupAsDouble;
            bool sunHeld = _runtime.SunAtlasHeld;
            float preview = _runtime.RoomAtlasHeld ? Mathf.Clamp01((float)(now - _roomPreviewStart) / 0.25f) : 1f;
            bool displayReady = sunHeld ? _runtime.SunDisplayReady : _runtime.DoorAtlasHeld ? _runtime.DoorDisplayReady : _runtime.CoarseShown;
            if (_doorFadeStart < 0 && displayReady) _doorFadeStart = now;
            float progress = _doorFadeStart < 0 ? 0f : Mathf.Clamp01((float)(now - _doorFadeStart) / 0.5f);
            if (_runtime.RoomAtlasHeld && progress > _doorFadeProgress) {
                if (progress >= 1f) {
                    uint relit = _runtime.HeldRoomMask;
                    _runtime.ReleaseRoomAtlas();
                    if (sunHeld) _captures.Invalidate();
                    else _captures.InvalidateDoorway(_runtime, relit);
                    BindGlobals();
                } else {
                    _commands.Clear();
                    _runtime.BlendDoorDisplay(_commands, (progress - _doorFadeProgress) / (1f - _doorFadeProgress));
                    context.ExecuteCommandBuffer(_commands);
                }
            }
            _doorFadeProgress = progress;
            Shader.SetGlobalInteger("_TracedGiRoomCount", _runtime.RoomProbeCount);
            for (int i = 0; i < _runtime.DoorwayCount; i++) {
                TracedGiRuntime.Doorway doorway = _runtime.Doorways[i];
                _doorwayRooms[i] = new Vector4(doorway.Room, doorway.Other);
                _doorwayPlanes[i] = doorway.Plane;
                if (_doorPanels[i] != null) {
                    Vector3 forward = _doorPanels[i].transform.forward;
                    _doorMiddles[i] = new Vector4(forward.x, forward.y, forward.z, -Vector3.Dot(forward, _doorPanels[i].bounds.center));
                }
            }
            Shader.SetGlobalInteger("_TracedGiDoorwayCount", _runtime.DoorwayCount);
            Shader.SetGlobalVectorArray("_TracedGiDoorwayRooms", _doorwayRooms);
            Shader.SetGlobalVectorArray("_TracedGiDoorwayPlanes", _doorwayPlanes);
            Shader.SetGlobalVectorArray("_TracedGiDoorMiddles", _doorMiddles);
            Shader.SetGlobalInteger("_TracedGiDoorRoomMask", (int)_runtime.HeldRoomMask);
            Shader.SetGlobalTexture("_TracedGiRoomLighting", _runtime.RoomLighting);
            Shader.SetGlobalTexture("_TracedGiRoomAtlas", _runtime.RoomAtlas);
            Shader.SetGlobalTexture("_TracedGiPreviousRooms",
                _runtime.RoomAtlasHeld ? _runtime.PreviousRoomLighting : _runtime.RoomLighting);
            // A held traced picture, surfaces and moving objects alike, crossfades straight to the new light.
            bool keepOld = sunHeld || (_runtime.RoomAtlasHeld && _doorHasPicture);
            Shader.SetGlobalFloat("_TracedGiRoomBlend", keepOld ? progress : preview);
            Shader.SetGlobalFloat("_TracedGiRoomSurfaceWeight", keepOld ? 0f : preview * (1f - progress));
        }

        // Each flicker slot's multiplier as its light has it now, for the slots the light textures hold (zero for an empty
        // slot): what the Lit copy multiplies the slot's map and readers' SH by. Set every frame, as the flicker changes it.
        void SetFlickerMultipliers() {
            int[] composed = _runtime.ComposedFlickerLayers;
            Vector4[] multipliers = _lights?.Multipliers;
            Shader.SetGlobalVector(Ids.Flicker0, composed[0] > 0 && multipliers != null ? multipliers[composed[0]] : Vector4.zero);
            Shader.SetGlobalVector(Ids.Flicker1, composed[1] > 0 && multipliers != null ? multipliers[composed[1]] : Vector4.zero);
            // The maps' reads are compiled in only while a slot holds a light: unused, they still cost the shader speed.
            Shader.SetKeyword(FlickerKeywordId, composed[0] > 0 || composed[1] > 0);
        }

        /// <summary>The keyword that compiles the flickering lights' maps into Traced Surface GI/Lit.</summary>
        public const string FlickerKeyword = "_TRACED_GI_FLICKER";
        // Made on first use: Unity refuses GlobalKeyword.Create from a MonoBehaviour's field initializers.
        static GlobalKeyword s_flickerKeyword;
        static bool s_flickerKeywordMade;
        static GlobalKeyword FlickerKeywordId {
            get {
                if (!s_flickerKeywordMade) {
                    s_flickerKeyword = GlobalKeyword.Create(FlickerKeyword);
                    s_flickerKeywordMade = true;
                }
                return s_flickerKeyword;
            }
        }

        // The probe readers: every so many frames, the renderers in the box with Traced Surface GI/Lit that are not texel
        // receivers, each given its index (user value 2 + index) into the readers' light; every frame, their centres.
        void FindReaders() {
            if (++_sinceReaderSearch >= ReaderSearchInterval) {
                _sinceReaderSearch = 0;
                foreach (MeshRenderer reader in _readers) {
                    if (reader != null) {
                        reader.SetShaderUserValue(0u);
                    }
                }
                _readers.Clear();
                var receivers = new HashSet<MeshRenderer>(_receivers);
                Bounds box = Bounds;
                foreach (MeshRenderer renderer in FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude)) {
                    if (_readers.Count == TracedGiRuntime.MaxReaders) {
                        break;
                    }
                    if (receivers.Contains(renderer) || !renderer.enabled || !box.Contains(renderer.bounds.center)
                        || !Array.Exists(renderer.sharedMaterials, ReadsLight)) {
                        continue;
                    }
                    if (_runtime.RoomProbeCount == 0) renderer.SetShaderUserValue(2u + (uint)_readers.Count);
                    _readers.Add(renderer);
                }
                if (_roomReaders.Count > 0) {
                    var current = new HashSet<MeshRenderer>(_readers);
                    _roomReadersToRemove.Clear();
                    foreach (MeshRenderer reader in _roomReaders.Keys) {
                        if (!current.Contains(reader)) _roomReadersToRemove.Add(reader);
                    }
                    foreach (MeshRenderer reader in _roomReadersToRemove) _roomReaders.Remove(reader);
                }
                Shader.SetGlobalInteger(Ids.ReaderCount, _readers.Count);
            }
            if (_runtime.RoomProbeCount > 0) {
                UpdateRoomReaders();
                return;
            }
            _readerCentres.Clear();
            foreach (MeshRenderer reader in _readers) {
                _readerCentres.Add(reader != null ? reader.bounds.center : Vector3.zero);
            }
            _runtime.SetReaders(_readerCentres);
        }

        void UpdateRoomReaders() {
            const uint roomValue = 258u; // Grid readers occupy values 2 through 257.
            const uint doorValue = 291u; // Up to 33 room values occupy 258 through 290; then a value per doorway.
            int yard = _runtime.RoomProbeCount - 1;
            int doorways = Mathf.Min(_runtime.DoorwayCount, _roomDoorways.Length);
            foreach (MeshRenderer renderer in _readers) {
                if (renderer == null) continue;
                int panel = DoorPanelOf(renderer.transform);
                if (panel >= 0) {
                    renderer.SetShaderUserValue(doorValue + (uint)panel);
                    continue;
                }
                Vector3 position = renderer.bounds.center;
                int detected = _runtime.CoarseRoomAt(position);
                int room = detected >= 0 ? detected : yard;
                if (_roomReaders.TryGetValue(renderer, out var previous)) {
                    if (detected < 0 && _runtime.NearRoom(previous.room, position)) room = previous.room;
                    for (int i = 0; i < doorways; i++) {
                        if (_doorSlabs[i] != null) continue;
                        TracedGiRuntime.Doorway doorway = _runtime.Doorways[i];
                        Vector4 plane = doorway.Plane;
                        float from = Vector4.Dot(plane, new Vector4(previous.position.x, previous.position.y, previous.position.z, 1));
                        float to = Vector4.Dot(plane, new Vector4(position.x, position.y, position.z, 1));
                        if ((from > 0) != (to > 0)
                            && InRoomDoorway(Vector3.Lerp(previous.position, position, from / (from - to)), plane, _roomDoorways[i])) {
                            room = to > 0 ? doorway.Other : doorway.Room;
                        }
                    }
                }
                _roomReaders[renderer] = (position, room);
                renderer.SetShaderUserValue(roomValue + (uint)room);
            }
        }

        // The doorway whose door panel the transform is, or is mounted on, or -1.
        int DoorPanelOf(Transform part) {
            for (int i = 0; i < _runtime.DoorwayCount && i < _doorPanels.Length; i++) {
                if (_doorPanels[i] != null && part.IsChildOf(_doorPanels[i].transform)) {
                    return i;
                }
            }
            return -1;
        }

        bool InRoomDoorway(Vector3 position, Vector4 plane, in TracedGiDoorway doorway) {
            Vector3 offset = position - transform.TransformPoint(doorway.Point);
            Vector3 up = transform.up;
            Vector3 right = Vector3.Cross(up, (Vector3)plane).normalized;
            float height = Vector3.Dot(offset, up);
            return height >= 0f && height <= doorway.Size.y
                && Mathf.Abs(Vector3.Dot(offset, right)) <= doorway.Size.x * 0.5f;
        }

        /// <summary>The shader that reads the traced light: texel receivers through the light texture, readers from probes.</summary>
        public const string LitShaderName = "Traced Surface GI/Lit";

        /// <summary>
        /// A SubShader tag with which another shader says that it reads the traced light as Traced Surface GI/Lit does
        /// (by including TracedGiLit.hlsl): "TracedSurfaceGi" = "Lit". Without it, moving objects with that shader are
        /// given no light from the probes.
        /// </summary>
        public const string LightTag = "TracedSurfaceGi";

        internal static bool ReadsLight(Material material) => material != null && material.shader != null
            && (material.shader.name == LitShaderName || material.GetTag(LightTag, false) == "Lit");

        void OnDrawGizmosSelected() {
            Gizmos.color = new Color(0.4f, 0.8f, 1f, 0.8f);
            Gizmos.DrawWireCube(transform.position, _size);
        }

        static class Ids {
            public static readonly int SlabMin = Shader.PropertyToID("_TracedGiSlabMins");
            public static readonly int SlabMax = Shader.PropertyToID("_TracedGiSlabMaxs");
            public static readonly int SlabCount = Shader.PropertyToID("_TracedGiSlabCount");
            public static readonly int Light = Shader.PropertyToID("_TracedGiLight");
            public static readonly int AtlasSize = Shader.PropertyToID("_TracedGiAtlasSize");
            public static readonly int RoomTapFilter = Shader.PropertyToID("_TracedGiRoomTapFilter");
            public static readonly int DoorAtlasHeld = Shader.PropertyToID("_TracedGiDoorAtlasHeld");
            public static readonly int DoorLight = Shader.PropertyToID("_TracedGiDoorLight");
            public static readonly int DoorFlickerLight0 = Shader.PropertyToID("_TracedGiDoorFlickerLight0");
            public static readonly int DoorFlickerLight1 = Shader.PropertyToID("_TracedGiDoorFlickerLight1");
            public static readonly int DebugView = Shader.PropertyToID("_TracedGiDebugView");
            public static readonly int LightDisplay = Shader.PropertyToID("_TracedGiLightDisplay");
            public static readonly int DebugExposureScale = Shader.PropertyToID("_TracedGiDebugExposureScale");
            public static readonly int LightLegend = Shader.PropertyToID("_TracedGiLightLegend");
            public static readonly int LightLegendRange = Shader.PropertyToID("_TracedGiLightLegendRange");
            public static readonly int DebugAtlas = Shader.PropertyToID("_TracedGiDebugAtlas");
            public static readonly int FlickerLight0 = Shader.PropertyToID("_TracedGiFlickerLight0");
            public static readonly int FlickerLight1 = Shader.PropertyToID("_TracedGiFlickerLight1");
            public static readonly int Flicker0 = Shader.PropertyToID("_TracedGiFlicker0");
            public static readonly int Flicker1 = Shader.PropertyToID("_TracedGiFlicker1");
            public static readonly int Ao = Shader.PropertyToID("_TracedGiAo");
            public static readonly int AoOn = Shader.PropertyToID("_TracedGiAoOn");
            public static readonly int AoStrength = Shader.PropertyToID("_TracedGiAoStrength");
            public static readonly int AoDirect = Shader.PropertyToID("_TracedGiAoDirect");
            public static readonly int ReflectionsFollowLight = Shader.PropertyToID("_TracedGiReflectionsFollowLight");
            public static readonly int ReaderSH = Shader.PropertyToID("_TracedGiReaderSH");
            public static readonly int ReaderCount = Shader.PropertyToID("_TracedGiReaderCount");
            public static readonly int ShadowCull = Shader.PropertyToID("_TracedGiShadowCull");
            public static readonly int ShadowSlope = Shader.PropertyToID("_TracedGiShadowSlope");
            public static readonly int ShadowUnits = Shader.PropertyToID("_TracedGiShadowUnits");
            public static readonly int ShadowTexels = Shader.PropertyToID("_TracedGiShadowTexels");
        }
    }
}
