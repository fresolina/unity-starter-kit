using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.SimpleGi {
    /// <summary>
    /// Dynamic GI for URP. Turns every mesh renderer into a box, traces rays between the boxes on the GPU,
    /// and keeps the indirect light arriving at each box face in a cache that updates over a few frames and
    /// stops when nothing changes. Add one to a scene; turning it off stops all of its work.
    /// See docs/design.md.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Rendering/Simple GI")]
    public sealed class SimpleGiSystem : MonoBehaviour {
        public enum DebugView {
            Off,
            [InspectorName("Indirect light")] Indirect,
            [InspectorName("Indirect light × albedo")] IndirectTimesAlbedo,
            [InspectorName("Albedo")] Albedo,
        }

        internal const string DebugShaderResourcePath = "SimpleGi/SimpleGiDebugBoxes";
        const int CubeVertexCount = 36;

        static readonly List<SimpleGiSystem> s_active = new List<SimpleGiSystem>();
        static readonly int s_debugBoxesId = Shader.PropertyToID("_SgBoxes");
        static readonly int s_debugSurfacesId = Shader.PropertyToID("_SgBoxSurfaces");
        static readonly int s_debugFacesId = Shader.PropertyToID("_SgFaceCache");
        static readonly int s_debugViewId = Shader.PropertyToID("_SgDebugView");
        static readonly int s_debugExposureId = Shader.PropertyToID("_SgDebugExposure");

        [Header("Scene")]
        [Tooltip("Layers whose mesh renderers become boxes.")]
        [SerializeField] LayerMask _layers = ~0;

        [Tooltip("The sun. Empty uses Lighting > Sun Source, or else the brightest directional light in the scene.")]
        [SerializeField] Light _sun;

        [Tooltip("The smallest half thickness of a box, in metres. Flat meshes are inflated to it so rays cannot slip through.")]
        [SerializeField, Min(0.001f)] float _minHalfThickness = 0.02f;

        [Tooltip("How far a ray starts off the surface it leaves, in metres, so it cannot hit that surface.")]
        [SerializeField, Min(0.0001f)] float _rayOffset = 0.002f;

        [Tooltip("A ray that travels further than this, in metres, without hitting anything sees the sky.")]
        [SerializeField, Min(1f)] float _maxRayDistance = 1000f;

        [SerializeField] SimpleGiQuality _quality = new SimpleGiQuality();

        [Header("Debug")]
        [Tooltip("Draws every box over the scene, each face coloured by its cached light.")]
        [SerializeField] DebugView _debugView = DebugView.Off;

        [Tooltip("Multiplies the light shown by the debug view.")]
        [SerializeField, Min(0f)] float _debugExposure = 1f;

        readonly SceneBoxes _scene = new SceneBoxes();
        readonly List<int> _changed = new List<int>();

        ComputeShader _compute;
        FaceCache _cache;
        CommandBuffer _commands;
        Material _debugMaterial;

        Light _fallbackSun;
        FaceCache.Lighting _lighting;
        long _facesSinceChange;
        bool _settingsChanged;
        LayerMask _builtLayers;
        float _builtMinHalfThickness;

        /// <summary>How many boxes the scene was turned into.</summary>
        public int BoxCount => _scene.Count;

        /// <summary>True when the light has settled and no work is done until something changes.</summary>
        public bool Converged =>
            _cache == null || _facesSinceChange >= (long)_quality.ConvergedPasses * _cache.FaceCount;

        public SimpleGiQuality Quality => _quality;

        internal FaceCache Cache => _cache;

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
        /// Finds the scene's mesh renderers again and starts the light over. Call it after adding or removing
        /// objects or changing their materials; moving, scaling and switching objects on and off is noticed by itself.
        /// </summary>
        public void Rebuild() {
            if (_compute == null) {
                return;
            }
            _scene.Collect(_layers, _minHalfThickness);
            _builtLayers = _layers;
            _builtMinHalfThickness = _minHalfThickness;
            _fallbackSun = FindBrightestDirectionalLight();

            _cache?.Dispose();
            _cache = new FaceCache(_compute, _scene.Count);
            _cache.SetBoxes(_scene.Boxes, 0, _scene.Count);
            _cache.SetSurfaces(_scene.Surfaces, 0, _scene.Count);
            _facesSinceChange = 0;

            if (_debugMaterial != null) {
                _debugMaterial.SetBuffer(s_debugBoxesId, _cache.BoxBuffer);
                _debugMaterial.SetBuffer(s_debugSurfacesId, _cache.SurfaceBuffer);
                _debugMaterial.SetBuffer(s_debugFacesId, _cache.FaceBuffer);
            }
        }

        void OnEnable() {
            if (!SystemInfo.supportsComputeShaders) {
                Debug.LogWarning("Simple GI needs compute shaders, which this platform does not support. It stays off.", this);
                return;
            }
            _compute = Resources.Load<ComputeShader>(FaceCache.ComputeResourcePath);
            if (_compute == null) {
                Debug.LogError($"Simple GI could not load its compute shader from Resources/{FaceCache.ComputeResourcePath}.", this);
                return;
            }
            _commands = new CommandBuffer { name = "Simple GI" };
            Shader debugShader = Resources.Load<Shader>(DebugShaderResourcePath);
            if (debugShader != null) {
                _debugMaterial = new Material(debugShader) { hideFlags = HideFlags.HideAndDontSave };
            }

            s_active.Add(this);
            RenderPipelineManager.beginCameraRendering += DrawDebugView;
            Rebuild();
        }

        void OnDisable() {
            RenderPipelineManager.beginCameraRendering -= DrawDebugView;
            s_active.Remove(this);
            _cache?.Dispose();
            _cache = null;
            _commands?.Release();
            _commands = null;
            if (_debugMaterial != null) {
                if (Application.isPlaying) {
                    Destroy(_debugMaterial);
                } else {
                    DestroyImmediate(_debugMaterial);
                }
                _debugMaterial = null;
            }
            _compute = null;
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
                if (_layers.value != _builtLayers.value || _minHalfThickness != _builtMinHalfThickness) {
                    // Layers and thickness change the boxes themselves.
                    Rebuild();
                } else {
                    // Quality settings only change how the light settles: let it settle again.
                    _facesSinceChange = 0;
                }
            }

            _scene.FindChanges(_changed);
            if (_changed.Count > 0) {
                int first = _changed[0];
                _cache.SetBoxes(_scene.Boxes, first, _changed[_changed.Count - 1] - first + 1);
                _cache.MarkChanged(_changed);
                _facesSinceChange = 0;
            }
            if (UpdateLighting()) {
                _facesSinceChange = 0;
            }
            if (Converged) {
                return;
            }

            var settings = new FaceCache.Settings {
                RayGroupsPerUpdate = _quality.RayGroupsPerUpdate,
                FacesPerUpdate = _quality.FacesPerFrame,
                HistoryLength = _quality.HistoryLength,
                HistoryAfterChange = _quality.HistoryAfterChange,
                RayOffset = _rayOffset,
                MaxRayDistance = _maxRayDistance,
            };
            _commands.Clear();
            _facesSinceChange += _cache.Update(_commands, settings, _lighting);
            Graphics.ExecuteCommandBuffer(_commands);
        }

        /// <summary>Reads the sun and the sky, and returns whether either changed since the last frame.</summary>
        bool UpdateLighting() {
            var lighting = new FaceCache.Lighting { Sky = new SHCoefficients(RenderSettings.ambientProbe) };
            Light sun = _sun != null ? _sun : RenderSettings.sun != null ? RenderSettings.sun : _fallbackSun;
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
            if (_debugView == DebugView.Off || _cache == null || _scene.Count == 0 || _debugMaterial == null
                || (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView)) {
                return;
            }
            _debugMaterial.SetInteger(s_debugViewId, (int)_debugView);
            _debugMaterial.SetFloat(s_debugExposureId, _debugExposure);
            var renderParams = new RenderParams(_debugMaterial) {
                camera = camera,
                layer = gameObject.layer,
                worldBounds = new Bounds(Vector3.zero, Vector3.one * (2f * _maxRayDistance)),
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
            };
            Graphics.RenderPrimitives(renderParams, MeshTopology.Triangles, CubeVertexCount, _scene.Count);
        }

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
