using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.SimpleGi {
    /// <summary>
    /// Dynamic GI for URP. Turns every mesh renderer into a box, traces rays between the boxes on the GPU,
    /// and keeps the indirect light arriving at each box face in a cache that updates over a few frames and
    /// stops when nothing changes. Add one to a scene; turning it off stops all of its work.
    /// See Docs/simple-gi/design.md.
    /// </summary>
    [AutoStaticsCleanup]
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Rendering/Simple GI")]
    public sealed partial class SimpleGiSystem : MonoBehaviour {
        public enum DebugView {
            Off,
            [InspectorName("Indirect light")] Indirect,
            [InspectorName("Indirect light × albedo")] IndirectTimesAlbedo,
            [InspectorName("Albedo")] Albedo,
        }

        internal const string DebugShaderResourcePath = "SimpleGi/SimpleGiDebugBoxes";
        internal const string OutlineShaderResourcePath = "SimpleGi/SimpleGiDebugBoxOutlines";
        /// <summary>The global keyword that makes Simple GI/Lit read the face cache instead of URP's ambient light.</summary>
        internal const string LitKeyword = "_SIMPLE_GI";
        const int CubeVertexCount = 36;
        const int CubeEdgeVertexCount = 24;

        static readonly List<SimpleGiSystem> s_active = new List<SimpleGiSystem>();
        static readonly int s_debugViewId = Shader.PropertyToID("_SgDebugView");
        static readonly int s_debugExposureId = Shader.PropertyToID("_SgDebugExposure");

        [Header("Scene")]
        [Tooltip("Layers whose mesh renderers become boxes.")]
        [SerializeField] LayerMask _layers = ~0;

        [Tooltip("The sun. Empty uses Lighting > Sun Source, or else the brightest directional light in the scene.")]
        [SerializeField] Light _sun;

        [Tooltip("The smallest half thickness of a box, in metres. Flat meshes are inflated to it so rays cannot slip through.")]
        [SerializeField, Min(0.001f)] float _minHalfThickness = 0.02f;

        [Tooltip("The size of one light texel on a box face, in metres. Smaller shows light varying across large " +
            "surfaces in more detail and costs more; each face gets at most Quality > Max Texels Per Side.")]
        [SerializeField, Min(0.05f)] float _texelSize = 0.5f;

        [Tooltip("How far a ray starts off the surface it leaves, in metres, so it cannot hit that surface.")]
        [SerializeField, Min(0.0001f)] float _rayOffset = 0.002f;

        [Tooltip("A ray that travels further than this, in metres, without hitting anything sees the sky.")]
        [SerializeField, Min(1f)] float _maxRayDistance = 1000f;

        [Tooltip("When an object moves or is switched on or off, the light is updated on the boxes within this many of " +
            "its radii, where it was and where it is. Further away, it covers too little of a surface's view to matter " +
            "(at 8 radii, under 2 %). Larger catches more of its effect and updates more.")]
        [SerializeField, Min(1f)] float _changeReach = 8f;

        [SerializeField] SimpleGiQuality _quality = new SimpleGiQuality();

        [Header("Debug")]
        [Tooltip("Draws every box over the scene, each face coloured by its cached light.")]
        [SerializeField] DebugView _debugView = DebugView.Off;

        [Tooltip("Multiplies the light shown by the debug view.")]
        [SerializeField, Min(0f)] float _debugExposure = 1f;

        [Tooltip("Outlines every box over the scene, each in its own colour, with or without a debug view.")]
        [SerializeField] bool _boxOutlines;

        readonly SceneBoxes _scene = new SceneBoxes();
        readonly List<int> _changed = new List<int>();
        readonly List<GpuBox> _changedBefore = new List<GpuBox>();
        readonly List<Vector2Int> _ranges = new List<Vector2Int>();
        readonly List<int> _previousOf = new List<int>();
        readonly List<GpuBox> _dropped = new List<GpuBox>();
        readonly List<int> _restyled = new List<int>();
        DirtyBoxes _dirty;

        ComputeShader _compute;
        ComputeShader _albedoCompute;
        ComputeShader _coverageCompute;
        Material _coverageMaterial;
        FaceCache _cache;
        // Counts up with every rebuild, so that coverage arriving for an earlier one is dropped.
        int _partsRequest;
        CommandBuffer _commands;
        Material _debugMaterial;
        Material _outlineMaterial;

        Light _fallbackSun;
        FaceCache.Lighting _lighting;
        bool _settingsChanged;
        LayerMask _builtLayers;
        float _builtMinHalfThickness;
        float _builtTexelSize;
        int _builtMaxTexelsPerSide;

        /// <summary>How many boxes the scene was turned into.</summary>
        public int BoxCount => _scene.Count;

        /// <summary>True when the light has settled and no work is done until something changes.</summary>
        public bool Converged => _cache == null || _dirty.DirtyCount == 0;

        /// <summary>How many boxes still have light to settle.</summary>
        internal int DirtyBoxCount => _dirty?.DirtyCount ?? 0;

        /// <summary>How many texels the last frame updated.</summary>
        internal int TexelsUpdatedLastFrame { get; private set; }

        public SimpleGiQuality Quality => _quality;

        /// <summary>
        /// The light Simple GI treats as the sun: the Sun field, else Lighting > Sun Source, else the brightest directional
        /// light found when the scene was last collected. Null when there is none.
        /// </summary>
        public Light Sun => _sun != null ? _sun : RenderSettings.sun != null ? RenderSettings.sun : _fallbackSun;

        internal FaceCache Cache => _cache;

        /// <summary>The boxes, in the cache's order.</summary>
        internal GpuBox[] Boxes => _scene.Boxes;

        /// <summary>The system whose light Simple GI/Lit receives: the first enabled one with its buffers ready, or null.</summary>
        internal static SimpleGiSystem Active {
            get {
                foreach (SimpleGiSystem system in s_active) {
                    if (system._cache != null) {
                        return system;
                    }
                }
                return null;
            }
        }

        /// <summary>True while any active system still has light to settle; the Editor keeps updating until it does.</summary>
        internal static bool AnyWorkPending {
            get {
                foreach (SimpleGiSystem system in s_active) {
                    if (!system.Converged) {
                        return true;
                    }
                }
                return false;
            }
        }

        /// <summary>
        /// Updates the light now, one frame's work after another, until it has settled or <paramref name="maxUpdates"/>
        /// updates have run, and returns how many ran. Changes to objects, the sun and the sky are picked up first. For a
        /// loading screen or rendering stills: all the GPU work is queued at once.
        /// </summary>
        public int Settle(int maxUpdates = 10000) {
            int updates = 0;
            while (updates < maxUpdates) {
                Update();
                updates++;
                if (Converged) {
                    break;
                }
            }
            return updates;
        }

        /// <summary>
        /// Finds the scene's mesh renderers again, all anew, and starts the light over. <see cref="Refresh"/> does the
        /// same for added, removed and changed objects only, keeping the light of the rest; this one also puts every box
        /// back in spatial order and refits boxes to their objects' current size.
        /// </summary>
        public void Rebuild() {
            if (_compute == null) {
                return;
            }
            _scene.ClearRendererValues();
            _scene.Collect(_layers, _minHalfThickness);
            _builtLayers = _layers;
            _builtMinHalfThickness = _minHalfThickness;
            _builtTexelSize = _texelSize;
            _builtMaxTexelsPerSide = _quality.MaxTexelsPerSide;
            _fallbackSun = FindBrightestDirectionalLight();

            int request = ++_partsRequest;
            if (!BoxCoverage.MustReadLater) {
                StartOver();
                return;
            }
            // The boxes have changed under the cache in use, so there is no light until the new one's coverage arrives.
            _cache?.Dispose();
            _cache = null;
            BindLitGlobals();
            _scene.BuildPartsLater(_coverageMaterial, _coverageCompute, _builtTexelSize, _builtMaxTexelsPerSide,
                () => request == _partsRequest, StartOver);
        }

        void StartOver() {
            FaceCache cache = CreateCache();
            _dirty = CreateDirtyBoxes(cache);
            _dirty.MarkAll(_quality.ConvergedPasses);
            Install(cache);
        }

        /// <summary>
        /// Picks up objects added or removed since the last <see cref="Rebuild"/> or Refresh, and changed meshes and
        /// materials, keeping the light of every other box. Only the new boxes' meshes are drawn and labelled, so its cost
        /// grows with what was added, not with the scene. The new boxes' light starts from nothing and settles over the
        /// next frames, and the boxes near an added, removed or restyled object are updated again, as when an object is
        /// switched on or off. Moving, scaling and switching objects on and off is noticed without it. Where the GPU cannot be
        /// waited for (WebGPU), it is a <see cref="Rebuild"/>: the light starts over.
        /// </summary>
        public void Refresh() {
            if (_compute == null) {
                return;
            }
            if (_cache == null || LayoutSettingsChanged || BoxCoverage.MustReadLater) {
                Rebuild();
                return;
            }
            int countBefore = _scene.Count;
            _scene.Refresh(_layers, _previousOf, _dropped, _restyled);
            _fallbackSun = FindBrightestDirectionalLight();
            if (_dropped.Count == 0 && _restyled.Count == 0 && _scene.Count == countBefore) {
                // Every box was kept, in its place, with its materials: the cache in use is still right.
                return;
            }

            FaceCache cache = CreateCache();
            cache.CopyLightFrom(_cache, _previousOf);
            DirtyBoxes before = _dirty;
            _dirty = CreateDirtyBoxes(cache);
            int passes = _quality.ConvergedPasses;
            for (int box = 0; box < _previousOf.Count; box++) {
                int previous = _previousOf[box];
                if (previous >= 0) {
                    // A kept box carries on with the passes it had left.
                    _dirty.Mark(box, before.PassesLeft(previous));
                } else {
                    _dirty.Mark(box, passes);
                    MarkAround(_scene.Boxes[box]);
                }
            }
            foreach (int box in _restyled) {
                // Its new albedo changes the light it sends to the boxes around it.
                MarkAround(_scene.Boxes[box]);
            }
            foreach (GpuBox box in _dropped) {
                MarkAround(box);
            }
            Install(cache);
        }

        /// <summary>Whether a setting that shapes the boxes or their texel layout changed since the last <see cref="Rebuild"/>.</summary>
        bool LayoutSettingsChanged => _layers.value != _builtLayers.value || _minHalfThickness != _builtMinHalfThickness
            || _texelSize != _builtTexelSize || _quality.MaxTexelsPerSide != _builtMaxTexelsPerSide;

        /// <summary>A face cache for the scene's boxes as they are now, with their boxes and albedo uploaded.</summary>
        FaceCache CreateCache() {
            // Where each mesh covers its box's faces (a box it leaves partly uncovered is open, BoxCoverage), and each
            // face's texels following the connected surfaces the coverage shows: made only for boxes that have none yet.
            _scene.BuildParts(_coverageMaterial, _coverageCompute, _builtTexelSize, _builtMaxTexelsPerSide);
            var cache = new FaceCache(_compute, _scene.Parts);
            cache.SetBoxes(_scene.Boxes, 0, _scene.Count);
            cache.SetSurfaces(_scene.Surfaces, 0, _scene.Count);
            SurfaceAlbedo.Apply(_albedoCompute, cache, _scene.TexturedSurfaces);
            return cache;
        }

        /// <summary>Makes <paramref name="cache"/> the one in use, in place of the last, and points renderers and shaders at it.</summary>
        void Install(FaceCache cache) {
            _scene.AssignRendererValues();
            _cache?.Dispose();
            _cache = cache;
            if (_debugMaterial != null) {
                _cache.SetLookupBuffers(_debugMaterial);
            }
            if (_outlineMaterial != null) {
                _cache.SetLookupBuffers(_outlineMaterial);
            }
            BindLitGlobals();
        }

        /// <summary>
        /// Points Simple GI/Lit at the active system's boxes and face cache and turns its keyword on, or turns the
        /// keyword off when no system is active, so the shader falls back to URP's own ambient light.
        /// </summary>
        static void BindLitGlobals() {
            SimpleGiSystem active = Active;
            if (active == null) {
                Shader.DisableKeyword(LitKeyword);
                return;
            }
            active._cache.SetLookupGlobals();
            Shader.EnableKeyword(LitKeyword);
        }

        void OnEnable() {
            if (!SystemInfo.supportsComputeShaders) {
                Debug.LogWarning("Simple GI needs compute shaders, which this platform does not support. It stays off.", this);
                return;
            }
            if (SystemInfo.maxComputeBufferInputsCompute < FaceCache.StorageBuffers) {
                Debug.LogWarning($"Simple GI needs {FaceCache.StorageBuffers} storage buffers in a compute shader, and this device has "
                    + $"{SystemInfo.maxComputeBufferInputsCompute}. It stays off.", this);
                return;
            }
            _compute = Resources.Load<ComputeShader>(FaceCache.ComputeResourcePath);
            _albedoCompute = Resources.Load<ComputeShader>(SurfaceAlbedo.ComputeResourcePath);
            _coverageCompute = Resources.Load<ComputeShader>(BoxCoverage.ComputeResourcePath);
            Shader coverageShader = Resources.Load<Shader>(BoxCoverage.DrawShaderResourcePath);
            if (_compute == null || _albedoCompute == null || _coverageCompute == null || coverageShader == null) {
                Debug.LogError("Simple GI could not load its shaders from Resources/SimpleGi.", this);
                _compute = null;
                return;
            }
            _coverageMaterial = new Material(coverageShader) { hideFlags = HideFlags.HideAndDontSave };
            _commands = new CommandBuffer { name = "Simple GI" };
            Shader debugShader = Resources.Load<Shader>(DebugShaderResourcePath);
            if (debugShader != null) {
                _debugMaterial = new Material(debugShader) { hideFlags = HideFlags.HideAndDontSave };
            }
            Shader outlineShader = Resources.Load<Shader>(OutlineShaderResourcePath);
            if (outlineShader != null) {
                _outlineMaterial = new Material(outlineShader) { hideFlags = HideFlags.HideAndDontSave };
            }

            s_active.Add(this);
            RenderPipelineManager.beginCameraRendering += DrawDebugView;
            Rebuild();
        }

        void OnDisable() {
            _partsRequest++;
            RenderPipelineManager.beginCameraRendering -= DrawDebugView;
            s_active.Remove(this);
            _scene.ClearRendererValues();
            _cache?.Dispose();
            _cache = null;
            BindLitGlobals();
            _commands?.Release();
            _commands = null;
            DestroyOwned(ref _debugMaterial);
            DestroyOwned(ref _outlineMaterial);
            DestroyOwned(ref _coverageMaterial);
            _compute = null;
        }

        static void DestroyOwned(ref Material material) {
            if (material == null) {
                return;
            }
            if (Application.isPlaying) {
                Destroy(material);
            } else {
                DestroyImmediate(material);
            }
            material = null;
        }

        void OnValidate() {
            // Rebuilding is not allowed here (OnValidate runs during serialization), so it waits for Update.
            _settingsChanged = true;
        }

        void Update() {
            if (_cache == null) {
                return;
            }
            if (_settingsChanged) {
                _settingsChanged = false;
                if (LayoutSettingsChanged) {
                    // Layers and thickness change the boxes themselves, texel size and count their texel layout.
                    Rebuild();
                } else {
                    // Quality settings only change how the light settles: let it settle again.
                    _dirty.MarkAll(_quality.ConvergedPasses);
                }
            }

            _scene.FindChanges(_changed, _changedBefore);
            if (_changed.Count > 0) {
                int first = _changed[0];
                _cache.SetBoxes(_scene.Boxes, first, _changed[_changed.Count - 1] - first + 1);
                // A changed box's own light starts over (rule 5); the boxes near where it was and where it is now are
                // updated again, keeping their history.
                _cache.MarkChanged(_changed);
                for (int i = 0; i < _changed.Count; i++) {
                    MarkAround(_changedBefore[i]);
                    MarkAround(_scene.Boxes[_changed[i]]);
                    _dirty.Mark(_changed[i], _quality.ConvergedPasses);
                }
            }
            if (UpdateLighting()) {
                // The sun or sky lights every box.
                _dirty.MarkAll(_quality.ConvergedPasses);
            }
            TexelsUpdatedLastFrame = 0;
            if (Converged) {
                return;
            }

            var settings = new FaceCache.Settings {
                RaysPerUpdate = _quality.RaysPerUpdate,
                TexelsPerUpdate = _quality.TexelsPerFrame,
                HistoryLength = _quality.HistoryLength,
                HistoryAfterChange = _quality.HistoryAfterChange,
                RayOffset = _rayOffset,
                MaxRayDistance = _maxRayDistance,
            };
            _dirty.Next(Mathf.Clamp(_quality.TexelsPerFrame, 1, FaceCache.MaxTexelsPerUpdate), _ranges);
            _commands.Clear();
            TexelsUpdatedLastFrame = _cache.Update(_commands, settings, _lighting, _ranges);
            Graphics.ExecuteCommandBuffer(_commands);
        }

        /// <summary>Marks the boxes within Change Reach of a changed box (where it was, or where it is now).</summary>
        void MarkAround(GpuBox changed) {
            if (!changed.Enabled) {
                return;
            }
            Vector3 halfSize = changed.HalfSize;
            _dirty.MarkNear(_scene.Boxes, changed.Center, _changeReach * halfSize.magnitude, _quality.ConvergedPasses);
        }

        static DirtyBoxes CreateDirtyBoxes(FaceCache cache) {
            var firstTexel = new int[cache.BoxCount];
            var texelCount = new int[cache.BoxCount];
            for (int box = 0; box < cache.BoxCount; box++) {
                firstTexel[box] = cache.FirstTexel(box, 0);
                texelCount[box] = cache.TexelsInBox(box);
            }
            return new DirtyBoxes(firstTexel, texelCount);
        }

        /// <summary>Reads the sun and the sky, and returns whether either changed since the last frame.</summary>
        bool UpdateLighting() {
            var lighting = new FaceCache.Lighting { Sky = new SHCoefficients(RenderSettings.ambientProbe) };
            Light sun = Sun;
            if (sun != null && sun.isActiveAndEnabled && sun.type == LightType.Directional) {
                lighting.SunDirection = -sun.transform.forward;
                lighting.SunColor = LightColor(sun);
            }
            bool changed = lighting.SunDirection != _lighting.SunDirection || lighting.SunColor != _lighting.SunColor
                || lighting.Sky != _lighting.Sky;
            _lighting = lighting;
            return changed;
        }

        /// <summary>The light's colour as URP lights a surface with it: linear, times intensity and colour temperature.</summary>
        static Color LightColor(Light light) {
            Color color = GraphicsSettings.lightsUseLinearIntensity
                ? light.color.linear * light.intensity
                : (light.color * light.intensity).linear;
            if (GraphicsSettings.lightsUseColorTemperature && light.useColorTemperature) {
                color *= Mathf.CorrelatedColorTemperatureToRGB(light.colorTemperature);
            }
            return color;
        }

        void DrawDebugView(ScriptableRenderContext context, Camera camera) {
            if (_cache == null || _scene.Count == 0
                || (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView)) {
                return;
            }
            if (_debugView != DebugView.Off && _debugMaterial != null) {
                _debugMaterial.SetInteger(s_debugViewId, (int)_debugView);
                _debugMaterial.SetFloat(s_debugExposureId, _debugExposure);
                Graphics.RenderPrimitives(DebugRenderParams(_debugMaterial, camera), MeshTopology.Triangles, CubeVertexCount, _scene.Count);
            }
            if (_boxOutlines && _outlineMaterial != null) {
                Graphics.RenderPrimitives(DebugRenderParams(_outlineMaterial, camera), MeshTopology.Lines, CubeEdgeVertexCount, _scene.Count);
            }
        }

        RenderParams DebugRenderParams(Material material, Camera camera) => new RenderParams(material) {
            camera = camera,
            layer = gameObject.layer,
            worldBounds = new Bounds(Vector3.zero, Vector3.one * (2f * _maxRayDistance)),
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false,
        };

        static Light FindBrightestDirectionalLight() {
            Light brightest = null;
            foreach (Light light in FindObjectsByType<Light>()) {
                if (light.type == LightType.Directional && (brightest == null || light.intensity > brightest.intensity)) {
                    brightest = light;
                }
            }
            return brightest;
        }
    }
}
