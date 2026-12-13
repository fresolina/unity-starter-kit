using System.Reflection;
using Unity.Collections;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Acurati.TracedGi {
    /// <summary>
    /// Human vision for physically scaled light (Docs/traced-surface-gi/design.md, Exposure): meters the view and drives URP's pre-exposure
    /// (the Exposure volume's fixed EV; turn on Use Exposure in the Graphics settings) so that what the eye looks at lands
    /// near middle grey, within the limits of the eye's adaptation, adapting over time; and, below about 0.04 nits, fades
    /// colour to the bluish grey of rod vision, pixel by pixel. URP shows a pixel times 2^-EV, applied by each shader to
    /// its own lighting, so there is no full-screen pass of its own and lighting is summed in full float. Pair it with a
    /// tonemapper (AgX) in the scene's volume: the eye compresses highlights, and without one a window ten stops brighter
    /// than the room clips to white.
    ///
    /// Meant for light in nits: a light's intensity its illuminance in lux divided by pi, so that a white surface it
    /// lights renders at its luminance in cd/m2 (the sun about 31,800, the full moon about 0.08).
    ///
    /// Metering: every few frames a hidden camera renders the main camera's view into a 64 x 64 target of its own, which
    /// is read back asynchronously; the centre-weighted log-average of its luminance, times 2^EV, is the scene's. It never
    /// reads the frame itself: on a tile-based GPU (Quest) reading the camera's colour mid-frame breaks the render pass
    /// and writes the whole multisampled image out to memory, and URP's Tile-Only mode forbids it. The global
    /// _ExposureLinear (2^-EV) is published too, for shaders that expose themselves.
    /// </summary>
    // Kept on entering play mode: the statics are a shader property ID, a table of constants and a reflected field, all
    // fixed for the process.
    [NoAutoStaticsCleanup]
    [DisallowMultipleComponent, ExecuteAlways]
    [AddComponentMenu("Rendering/Traced Surface GI Auto Exposure")]
    public sealed class TracedGiAutoExposure : MonoBehaviour {
        [SerializeField, Tooltip("The metered average is exposed to this value: 0.18 is middle grey.")]
        float _key = 0.18f;
        [SerializeField, Tooltip("EV limits. The sun-lit outdoors needs about 15. The lower one is how far the eye's adaptation " +
            "makes up for a dark scene: at -2.5 a moonlit white surface (0.06 nits) shows as a dim grey, as it looks to the " +
            "dark-adapted eye. Much lower and moonlight looks like daylight.")]
        float _minEv = -2.5f;
        [SerializeField] float _maxEv = 16f;
        [SerializeField, Range(0.3f, 1f), Tooltip("How far the eye adapts to a scene darker than Full Adaptation Nits: 1 is all the way (every " +
            "scene averages middle grey), less leaves a dark scene darker. The shown average is middle grey times (luminance / " +
            "Full Adaptation Nits) ^ (1 - Adaptation), a power law like the eye's own brightness response.")]
        float _adaptation = 0.8f;
        [SerializeField, Min(0.01f), Tooltip("The scene luminance, in nits, from which the eye is fully adapted: brighter scenes average middle grey. " +
            "Below it the scene is shown darker (see Adaptation). About 100 is a well lit room.")]
        float _fullAdaptationNits = 100f;
        [SerializeField, Range(0f, 1f), Tooltip("How much the metering favours the middle of the view, where the eye looks: " +
            "look out of a window and it adapts to the outside, as the eye does, instead of to the room around it. 0 meters " +
            "the whole view evenly.")]
        float _centreWeight = 0.85f;
        [SerializeField, Min(0f), Tooltip("How many stops the metering of the middle of the view may differ from that of the whole view. " +
            "Without a limit, a dark object filling the middle (a black sign in daylight) brightens everything else.")]
        float _centreBiasEv = 2f;
        [SerializeField, Min(1f), Tooltip("The most stops below the bright part of the view that the metering counts: a dark object " +
            "(a black sign in daylight) counts as this dark, not its true black, so it cannot raise the exposure much.")]
        float _rangeEv = 5f;
        [SerializeField, Min(1f), Tooltip("The most stops the brightest 2 % of the view may lie above the metered average. A small sunlit " +
            "patch seen past a big dark object (a black sign filling the view) is then not raised to white: the exposure is lowered " +
            "until it is this far above.")]
        float _highlightEv = 1.5f;
        [SerializeField, Tooltip("EV per second while brightening (adapting to a darker scene) and darkening.")]
        float _speedUp = 1.5f;
        [SerializeField] float _speedDown = 3f;
        [SerializeField, Tooltip("Starting EV, used until the first measurement.")]
        float _startEv = 8f;
        [SerializeField, Min(1), Tooltip("Frames between measurements. Each renders the view again at 64 x 64, with its shadows: " +
            "cheap in pixels, but the scene's draw calls and shadow map once more. The eye adapts over seconds, so a few " +
            "measurements a second are plenty.")]
        int _meterInterval = 8;

        [Header("Rod vision")]
        [SerializeField, Tooltip("Below about 0.04 nits the eye sees with its rods: colour fades to a bluish grey, pixel by " +
            "pixel, so a moonlit room is grey and blue while the fire-lit part keeps its colour. Drives the Lum vs Sat and " +
            "the red, green and blue curves of the volume's Color Curves; built for URP's LDR colour grading.")]
        bool _rodVision = true;
        [SerializeField, Tooltip("The luminance in nits at which rods and cones contribute equally (Krawczyk et al. 2005: 0.04).")]
        float _rodLuminance = 0.04f;
        [SerializeField, Tooltip("The colour of rod vision, multiplied into the grey: the Purkinje shift towards blue.")]
        Color _rodTint = new Color(0.78f, 0.9f, 1.15f);

        const int MeterSize = 64;
        // Every face of a probe uses the same EV. URP stores it on the probe and reverses it when sampling the cubemap.
        const float ReflectionEv = 8f;
        // The weighted log-average of the pixels between these percentiles of luminance: a plain average was ruled by the
        // black pixels of a moonlit room (shadow, and the night outside) and pinned the exposure at its limit, while the few
        // lit ones are what the eye adapts to. The brightest few (a flame, the sun's disc) are left out as well.
        const float LowPercentile = 0.3f, HighPercentile = 0.98f;
        // The part of the view that counts as its bright part, for the floor under what is metered.
        const float BrightPercentile = 0.9f;
        // The width of the centre weighting's Gaussian, in fractions of the view's width.
        const float CentreSigma = 0.12f;
        // Seconds after which a readback that has not answered counts as lost.
        const float LostAfter = 2f;
        // While following (Follow): frames between measurements, and the most stops a brightening view lags behind.
        const int FollowInterval = 2;
        const float FollowDazzleEv = 2f;
        static readonly int s_exposureLinear = Shader.PropertyToID("_ExposureLinear");
        // The display values the rod curves are sampled at, denser in the dark where they change.
        static readonly float[] s_curveX = { 0f, 0.001f, 0.0025f, 0.005f, 0.01f, 0.02f, 0.04f, 0.07f, 0.12f, 0.2f, 0.35f, 0.6f, 1f };
        static readonly FieldInfo s_rendererIndex =
            typeof(UniversalAdditionalCameraData).GetField("m_RendererIndex", BindingFlags.Instance | BindingFlags.NonPublic);

        Volume _volume;
        VolumeProfile _profile;
        ExposureVolume _exposure;
        ColorCurves _curves;
        float _ev;
        float _curvesEv = float.NaN;
        float _measuredLog2 = float.NaN; // log2 of the metered (pre-exposed) average, and the EV it was taken at
        float _measuredAtEv;

        // The meter: a hidden camera of its own and its target.
        Camera _meterCamera;
        UniversalAdditionalCameraData _meterData;
        RenderTexture _meterTarget;
        int _framesToMeter;
        float _followUntil;
        bool _pending;
        float _requestedAt;
        readonly float[] _logs = new float[MeterSize * MeterSize];
        readonly float[] _weights = new float[MeterSize * MeterSize];
        readonly float[] _centre = CentreWeights();
        string _lastWarning;
        // What the meter got through, for the warning when no measurement arrives.
        float _enabledAt;
        bool _warnedUnmeasured;
        int _rendered, _answered;

        /// <summary>
        /// For the next <paramref name="seconds"/> the view is metered every other frame and a brighter scene is followed to
        /// within two stops at
        /// once, the rest as ever. Call it, each frame or once, while something changes the light quickly, a door opening onto daylight or a lamp
        /// switched on: at the usual rate the dark-adapted view is whited out before the next measurement. Darker scenes are
        /// adapted to as slowly as ever.
        /// </summary>
        public void Follow(float seconds) {
            if (!Following) {
                _framesToMeter = 0;
            }
            _followUntil = Mathf.Max(_followUntil, Time.unscaledTime + seconds);
        }

        bool Following => Time.unscaledTime < _followUntil;

        /// <summary>The EV in use now.</summary>
        public float Ev => _ev;

        /// <summary>The scene's average luminance as last metered, in nits; NaN before the first measurement.</summary>
        public float SceneLuminance => Mathf.Pow(2f, _measuredLog2 + _measuredAtEv);

        void OnEnable() {
            _ev = _startEv;
            _curvesEv = float.NaN;
            _enabledAt = Time.realtimeSinceStartup;
            _warnedUnmeasured = false;
            _rendered = _answered = 0;
            _followUntil = 0f;
            _pending = false;
            _profile = ScriptableObject.CreateInstance<VolumeProfile>();
            _profile.hideFlags = HideFlags.DontSave;
            _exposure = _profile.Add<ExposureVolume>(true);
            _curves = _profile.Add<ColorCurves>();
            // After a script reload in the Editor the reference is gone but the hidden volume is still there.
            if (_volume == null) {
                _volume = GetComponent<Volume>();
            }
            if (_volume == null) {
                _volume = gameObject.AddComponent<Volume>();
                _volume.hideFlags = HideFlags.DontSave | HideFlags.NotEditable;
                _volume.isGlobal = true;
                _volume.priority = 1000f;
            }
            _volume.sharedProfile = _profile;
            _volume.enabled = true;
            RenderPipelineManager.beginCameraRendering += BeginCameraRendering;
            RenderPipelineManager.endCameraRendering += EndCameraRendering;
            CreateMeter();
            Apply();
        }

        // The volume is only switched off: a component cannot be destroyed while its GameObject is being deactivated (a
        // scene unloading), and it goes with the GameObject anyway. It is never saved (DontSave). The meter's camera is a
        // GameObject of its own, so it can go.
        void OnDisable() {
            RenderPipelineManager.beginCameraRendering -= BeginCameraRendering;
            RenderPipelineManager.endCameraRendering -= EndCameraRendering;
            DestroyMeter();
            if (_volume != null) {
                _volume.enabled = false;
            }
            if (_curves != null) {
                ReleaseCurves();
            }
            if (_profile != null) {
                DestroyImmediate(_profile);
            }
            _profile = null;
            _curves = null;
            Shader.SetGlobalFloat(s_exposureLinear, 1f);
        }

        static bool ShowingDebugLight => TracedGiVolume.Active?.View == TracedGiView.Light;

        void Update() {
            if (ShowingDebugLight) {
                _curves.active = false;
                return;
            }
            if (Application.isPlaying && float.IsNaN(_measuredLog2) && !_warnedUnmeasured && Time.realtimeSinceStartup - _enabledAt > 5f) {
                _warnedUnmeasured = true;
                Debug.LogWarning($"Traced GI Auto Exposure: no measurement 5 s after starting, so EV stays at {_ev:F1}. Main camera " +
                    $"{(Camera.main ? Camera.main.name : "none")}; views rendered {_rendered}, readbacks answered {_answered}.", this);
            }
            if (!float.IsNaN(_measuredLog2)) {
                float sceneEv = _measuredLog2 + _measuredAtEv; // log2 of the scene's average luminance
                // The EV that shows the average at the key, darker in dark scenes.
                float target = sceneEv - Mathf.Log(_key, 2f);
                // Partial adaptation: below the full-adaptation luminance the shown average falls as a power law of the scene's, so
                // a dim room and a moonlit night stay darker than middle grey. Above it, the average is middle grey.
                float darker = Mathf.Max(Mathf.Log(_fullAdaptationNits, 2f) - sceneEv, 0f);
                target = Mathf.Clamp(target + (1f - _adaptation) * darker, _minEv, _maxEv);
                float speed = target < _ev ? _speedUp : _speedDown;
                // Following (Follow): never whiter than this, the rest as ever, so that small steps stay gentle.
                if (Following) _ev = Mathf.Max(_ev, target - FollowDazzleEv);
                _ev = Mathf.MoveTowards(_ev, target, speed * Mathf.Max(Time.unscaledDeltaTime, 0f) * Mathf.Max(1f, Mathf.Abs(target - _ev)));
            }
            Apply();
        }

        // After the cameras have moved for the frame.
        void LateUpdate() {
            if (!ShowingDebugLight) Meter();
        }

        void Apply() {
            ApplyExposure(_ev);
            ApplyRodVision();
        }

        // URP updates the camera's volume stack after beginCameraRendering, so only the reflection draw reads this EV.
        void BeginCameraRendering(ScriptableRenderContext context, Camera camera) {
            if (camera.cameraType == CameraType.Reflection) {
                ApplyExposure(ReflectionEv);
            }
        }

        void EndCameraRendering(ScriptableRenderContext context, Camera camera) {
            if (camera.cameraType == CameraType.Reflection) {
                ApplyExposure(_ev);
            }
        }

        void ApplyExposure(float ev) {
            _exposure.mode.Override(ExposureVolume.Mode.Fixed);
            _exposure.fixedExposure.Override(ev);
            Shader.SetGlobalFloat(s_exposureLinear, Mathf.Pow(2f, -ev));
        }

        // Rod vision, through the LUT's curves: a display value x is a luminance of about x * 2^EV nits (the tonemapper's
        // toe, where rods matter, is close to linear), whose rod share is sigma = r / (r + L) (Krawczyk et al. 2005). Lum vs
        // Sat takes that share of the colour away, and the per-channel curves, which come after it, tint the grey that is
        // left by the same share. Rebuilt only when the EV has moved, since each rebuild makes new curve textures.
        void ApplyRodVision() {
            _curves.active = _rodVision;
            if (!_rodVision || Mathf.Abs(_ev - _curvesEv) < 0.05f) {
                return;
            }
            _curvesEv = _ev;
            float scale = Mathf.Pow(2f, _ev);
            int n = s_curveX.Length;
            var sat = new float[n];
            var r = new float[n];
            var g = new float[n];
            var b = new float[n];
            for (int i = 0; i < n; i++) {
                float x = s_curveX[i];
                float rod = _rodLuminance / (_rodLuminance + x * scale);
                sat[i] = 0.5f * (1f - rod); // 0.5 leaves saturation as it is
                r[i] = Mathf.Min(1f, x * Mathf.Lerp(1f, _rodTint.r, rod));
                g[i] = Mathf.Min(1f, x * Mathf.Lerp(1f, _rodTint.g, rod));
                b[i] = Mathf.Min(1f, x * Mathf.Lerp(1f, _rodTint.b, rod));
            }
            ReleaseCurves();
            _curves.lumVsSat.Override(Curve(sat, 0.5f));
            _curves.red.Override(Curve(r, 0f));
            _curves.green.Override(Curve(g, 0f));
            _curves.blue.Override(Curve(b, 0f));
        }

        // Piecewise linear through the samples: each key's tangents are the slopes of the segments beside it.
        static TextureCurve Curve(float[] y, float zero) {
            int n = y.Length;
            var keys = new Keyframe[n];
            for (int i = 0; i < n; i++) {
                float inSlope = i > 0 ? (y[i] - y[i - 1]) / (s_curveX[i] - s_curveX[i - 1]) : 0f;
                float outSlope = i < n - 1 ? (y[i + 1] - y[i]) / (s_curveX[i + 1] - s_curveX[i]) : inSlope;
                keys[i] = new Keyframe(s_curveX[i], y[i], i > 0 ? inSlope : outSlope, outSlope);
            }
            return new TextureCurve(keys, zero, false, new Vector2(0f, 1f));
        }

        void ReleaseCurves() {
            if (!_curves.lumVsSat.overrideState) {
                return; // still the defaults, shared with every other ColorCurves
            }
            _curves.lumVsSat.value.Release();
            _curves.red.value.Release();
            _curves.green.value.Release();
            _curves.blue.value.Release();
        }

        void CreateMeter() {
            _meterTarget = new RenderTexture(MeterSize, MeterSize, 24, GraphicsFormat.R16G16B16A16_SFloat) {
                name = "Traced GI Auto Exposure Meter", hideFlags = HideFlags.HideAndDontSave,
            };
            _meterTarget.Create();
            var go = new GameObject("Traced GI Auto Exposure Meter") { hideFlags = HideFlags.HideAndDontSave };
            _meterCamera = go.AddComponent<Camera>();
            _meterCamera.enabled = false; // renders only when the meter asks
            _meterCamera.targetTexture = _meterTarget;
            _meterCamera.allowMSAA = false;
            _meterCamera.allowHDR = true;
            _meterData = _meterCamera.GetUniversalAdditionalCameraData();
            _meterData.renderPostProcessing = false; // the pre-exposed light, before any tonemapping
            // One view into its own texture, not the headset's two eyes. URP's own switch: it ignores the camera's
            // stereoTargetEye, and warns when it is set.
            _meterData.allowXRRendering = false;
            _meterData.antialiasing = AntialiasingMode.None;
            _meterData.requiresColorOption = CameraOverrideOption.Off;
            _meterData.requiresDepthOption = CameraOverrideOption.Off;
            _meterData.renderShadows = true; // a sunlit patch is most of what a sunny room's exposure is about
        }

        void DestroyMeter() {
            if (_meterCamera != null) {
                if (Application.isPlaying) {
                    Destroy(_meterCamera.gameObject);
                } else {
                    DestroyImmediate(_meterCamera.gameObject);
                }
            }
            _meterCamera = null;
            _meterData = null;
            if (_meterTarget != null) {
                _meterTarget.Release();
                DestroyImmediate(_meterTarget);
            }
            _meterTarget = null;
            _pending = false;
        }

        // The main camera in play mode; in the Editor outside it, the Scene view's, so the scene is edited exposed.
        static Camera MeteredCamera() {
            if (Application.isPlaying) {
                return Camera.main;
            }
#if UNITY_EDITOR
            return UnityEditor.SceneView.lastActiveSceneView != null ? UnityEditor.SceneView.lastActiveSceneView.camera : null;
#else
            return null;
#endif
        }

        void Meter() {
            if (_meterCamera == null || _meterTarget == null) {
                return;
            }
            if (_pending) {
                // One readback in flight at a time; one that never answers must not stop the metering for good.
                if (Time.realtimeSinceStartup - _requestedAt < LostAfter) {
                    return;
                }
                Warn("an exposure readback never completed; requesting another");
                _pending = false;
            }
            if (--_framesToMeter > 0) {
                return;
            }
            _framesToMeter = Following ? Mathf.Min(FollowInterval, _meterInterval) : _meterInterval;
            Camera source = MeteredCamera();
            if (source == null) {
                return;
            }
            // The source's view: its pose (in VR the centre eye), its vertical field of view, what it draws and with which
            // renderer, so a level that switches the main camera's renderer is metered as it is seen.
            _meterCamera.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);
            _meterCamera.fieldOfView = source.fieldOfView;
            _meterCamera.aspect = 1f;
            _meterCamera.nearClipPlane = source.nearClipPlane;
            _meterCamera.farClipPlane = source.farClipPlane;
            _meterCamera.cullingMask = source.cullingMask;
            _meterCamera.clearFlags = source.clearFlags;
            _meterCamera.backgroundColor = source.backgroundColor;
            if (s_rendererIndex != null && source.TryGetComponent(out UniversalAdditionalCameraData sourceData)) {
                _meterData.SetRenderer((int)s_rendererIndex.GetValue(sourceData));
            }
            var request = new UniversalRenderPipeline.SingleCameraRequest { destination = _meterTarget };
            if (!RenderPipeline.SupportsRenderRequest(_meterCamera, request)) {
                Warn("the render pipeline cannot render the meter's view");
                return;
            }
            RenderPipeline.SubmitRenderRequest(_meterCamera, request);
            _rendered++;
            float ev = _ev;
            _pending = true;
            _requestedAt = Time.realtimeSinceStartup;
            // In the target's own format: a readback that converts formats fails on some mobile GPUs.
            AsyncGPUReadback.Request(_meterTarget, 0, request2 => OnReadback(request2, ev));
        }

        // Once per kind: the exposure stays where it is while the meter cannot measure, which on a device looks like a
        // black (or white) scene with nothing in the log to say why.
        void Warn(string why) {
            if (why == _lastWarning) {
                return;
            }
            _lastWarning = why;
            Debug.LogWarning($"Traced GI Auto Exposure: {why} (EV stays at {_ev:F1}).", this);
        }

        static float[] CentreWeights() {
            var centre = new float[MeterSize * MeterSize];
            for (int y = 0; y < MeterSize; y++) {
                for (int x = 0; x < MeterSize; x++) {
                    float u = (x + 0.5f) / MeterSize - 0.5f, v = (y + 0.5f) / MeterSize - 0.5f;
                    centre[y * MeterSize + x] = Mathf.Exp(-(u * u + v * v) / (2f * CentreSigma * CentreSigma));
                }
            }
            return centre;
        }

        // The weighted log-average of the pre-exposed view's luminance, with the EV it was drawn with.
        void OnReadback(AsyncGPUReadbackRequest request, float ev) {
            _pending = false;
            if (this == null) {
                return; // destroyed while the readback was on its way (a level unloaded): nothing to update
            }
            _answered++;
            if (request.hasError) {
                Warn("the exposure readback failed");
                return;
            }
            NativeArray<ushort> halves = request.GetData<ushort>(); // R16G16B16A16_SFloat: four halves a pixel
            int n = 0;
            float total = 0f;
            for (int i = 0; i < halves.Length / 4; i++) {
                float r = Mathf.HalfToFloat(halves[i * 4]), g = Mathf.HalfToFloat(halves[i * 4 + 1]), b = Mathf.HalfToFloat(halves[i * 4 + 2]);
                float luminance = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                if (float.IsNaN(luminance) || float.IsInfinity(luminance)) {
                    continue;
                }
                _logs[n] = Mathf.Log(Mathf.Max(luminance, 1e-6f), 2f);
                _weights[n] = Mathf.Lerp(1f, _centre[i], _centreWeight);
                total += _weights[n];
                n++;
            }
            if (n == 0 || total <= 0f) {
                return;
            }
            System.Array.Sort(_logs, _weights, 0, n);
            // The eye does not weigh the black of a sign or a shadow as it would a surface of its own: no pixel counts for more than
            // so many stops below the bright part of the view (its 90th percentile), so a big dark thing cannot raise the exposure
            // to show it. Still sorted, as the floor only lifts the lowest.
            float floor = _logs[Mathf.Min(n - 1, (int)(n * BrightPercentile))] - _rangeEv;
            for (int i = 0; i < n && _logs[i] < floor; i++) {
                _logs[i] = floor;
            }
            // The weighted percentiles: the pixels whose cumulative weight lies in the band, the edges partly.
            float from = total * LowPercentile, to = total * HighPercentile, below = 0f;
            double sum = 0, weight = 0;
            for (int i = 0; i < n; i++) {
                float w = _weights[i];
                float inBand = Mathf.Max(0f, Mathf.Min(below + w, to) - Mathf.Max(below, from));
                sum += inBand * _logs[i];
                weight += inBand;
                below += w;
            }
            if (weight > 0) {
                float centred = (float)(sum / weight);
                // The same band of the whole view, unweighted: _logs is sorted. The centre may differ from it by only so much, so
                // that a dark object in the middle (a black sign in daylight) cannot light the rest of the view up.
                int lo = Mathf.Min(n - 1, (int)(n * LowPercentile)), hi = Mathf.Max(lo + 1, Mathf.CeilToInt(n * HighPercentile));
                double whole = 0;
                for (int i = lo; i < hi; i++) {
                    whole += _logs[i];
                }
                float wholeLog = (float)(whole / (hi - lo));
                float measured = Mathf.Clamp(centred, wholeLog - _centreBiasEv, wholeLog + _centreBiasEv);
                // The bright end may not clip: a higher measure is a lower exposure. A few pixels (a sun disc, a lamp) do not count.
                float bright = _logs[Mathf.Min(n - 1, (int)(n * HighPercentile))];
                _measuredLog2 = Mathf.Max(measured, bright - _highlightEv);
                _measuredAtEv = ev;
            }
        }
    }
}
