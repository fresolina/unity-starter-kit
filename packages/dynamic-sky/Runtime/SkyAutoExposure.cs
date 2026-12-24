using System.Reflection;
using Unity.Collections;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Acurati.DynamicSky {
    /// <summary>
    /// Human vision for physically scaled light (Docs/dynamic-sky/design.md, Exposure): meters the view and drives URP's pre-exposure
    /// (the Exposure volume's fixed EV; turn on Use Exposure in the Graphics settings) so that the light around the viewer lands
    /// near middle grey, within the limits of the eye's adaptation, adapting over time. A window or a flame seen from a dim room
    /// hardly changes it, as to the eye, and what is outside by day is seen with its colours and detail all the same (Keep
    /// Highlights). A dark room stays dark (Dark EV). Below about 0.04 nits colour fades to the bluish grey of rod vision, pixel by
    /// pixel. URP shows a pixel times 2^-EV, applied by each shader to its own lighting, and the rest is part of URP's colour
    /// grading, so there is no full-screen pass of its own and lighting is summed in full float. Pair it with a tonemapper (AgX) in
    /// the scene's volume, and set Grading Mode in the URP asset to High Dynamic Range: without it, highlights cannot be kept, and a
    /// window ten stops brighter than the room is white.
    ///
    /// Meant for light in nits: a light's intensity its illuminance in lux divided by pi, so that a white surface it
    /// lights renders at its luminance in cd/m2 (the sun about 31,800, the full moon about 0.08).
    ///
    /// Metering: every few frames a hidden camera renders the main camera's view into a 64 x 64 target of its own, which
    /// is read back asynchronously; what the eye adapts to in it (SkyLightMeter), back in nits, is the scene's light. It never
    /// reads the frame itself: on a tile-based GPU (Quest) reading the camera's colour mid-frame breaks the render pass
    /// and writes the whole multisampled image out to memory, and URP's Tile-Only mode forbids it. The global
    /// _ExposureLinear (2^-EV) is published too, for shaders that expose themselves.
    /// </summary>
    // Kept on entering play mode: the statics are a shader property ID and a reflected field, both fixed for the process.
    [NoAutoStaticsCleanup]
    [DisallowMultipleComponent, ExecuteAlways]
    [AddComponentMenu("Rendering/Auto Exposure")]
    public sealed class SkyAutoExposure : MonoBehaviour {
        [SerializeField, Tooltip("What the eye is adapted to is exposed to this value: 0.18 is middle grey.")]
        float _key = 0.18f;
        [SerializeField, Tooltip("EV limits, whatever there is to see. The sun-lit outdoors needs about 15. In the dark the exposure goes no lower than " +
            "one or two EV below Dark EV, so the lower limit only matters where that is set much lower too.")]
        float _minEv = -2.5f;
        [SerializeField] float _maxEv = 16f;
        [SerializeField, Tooltip("How dark a dark room stays: where the exposure rests with nothing to see, as in a shut room without a lamp. What is hardly to be " +
            "seen at this exposure opens it only a little further, so a lit room is not burnt out when seen from a dark one. Lower, and the " +
            "eye gets used to deeper darkness.")]
        float _darkEv = 0f;
        [SerializeField, Range(0.3f, 1f), Tooltip("How far the eye adapts to a scene darker than Full Adaptation Nits: 1 is all the way (every " +
            "scene averages middle grey), less leaves a dark scene darker. The shown average is middle grey times (luminance / " +
            "Full Adaptation Nits) ^ (1 - Adaptation), a power law like the eye's own brightness response.")]
        float _adaptation = 0.8f;
        [SerializeField, Min(0.01f), Tooltip("The scene luminance, in nits, from which the eye is fully adapted: brighter scenes average middle grey. " +
            "Below it the scene is shown darker (see Adaptation). About 100 is a well lit room.")]
        float _fullAdaptationNits = 100f;
        [SerializeField, Range(0f, 1f), Tooltip("How much the metering favours the middle of the view, where the eye looks. 0 meters " +
            "the whole view evenly.")]
        float _centreWeight = 0.5f;
        [SerializeField, Min(1f), Tooltip("What is far brighter than the rest of the view (a window seen from a dim room, a flame, a lamp) counts as " +
            "at most this many stops brighter. It then darkens the rest by how much of the view it fills, not by how bright it is. " +
            "Higher, and the room around a bright window gets darker.")]
        float _brightLimitEv = 3f;
        [SerializeField, Tooltip("Layers that the metering leaves out: what is not light. UI in the world, such as the text of a sign, is drawn as bright " +
            "at any exposure, so it would be taken for a dark thing in daylight and for a lamp at night.")]
        LayerMask _ignoredLayers = 1 << 5; // UI
        [SerializeField, Tooltip("EV per second while brightening (adapting to a darker scene) and darkening.")]
        float _speedUp = 1.5f;
        [SerializeField] float _speedDown = 3f;
        [SerializeField, Tooltip("Starting EV, used until the first measurement.")]
        float _startEv = 8f;
        [SerializeField, Min(1), Tooltip("Frames between measurements. Each renders the view again at 64 x 64, with its shadows: " +
            "cheap in pixels, but the scene's draw calls and shadow map once more. The eye adapts over seconds, so a few " +
            "measurements a second are plenty.")]
        int _meterInterval = 8;

        [Header("Highlights")]
        [SerializeField, Tooltip("Shows daylight that is far brighter than the scene with its colours and detail, as the eye does, which adapts to each part of a " +
            "view by itself: the landscape outside a dim room's window. Off, it is white. By night, and by a candle in a cellar, it changes nothing: there a " +
            "flame or a lamp dazzles. How light it is outdoors is read from the scene's sun (Lighting > Environment > Sun Source, or else its brightest " +
            "directional light) and its ambient light. Without a directional light that is switched on it is always day, so set Sun Source if your game " +
            "switches its sun off by night. Drives the master and Lum vs Sat curves of the volume's Color Curves, and Color Adjustments' Post " +
            "Exposure and Color Filter. Needs Grading Mode in the URP asset set to High Dynamic Range.")]
        bool _keepHighlights = true;
        [SerializeField, Min(100f), Tooltip("The brightest light, in nits, that keeps its detail: a sunlit wall is about 10,000, a blue sky 5,000. Lower shows " +
            "what is outside a window with more contrast, and burns out what is brighter. Never more than the daylight of the hour, about 12,000 at noon, " +
            "so a higher value changes nothing. In a dark room less keeps its detail, whatever this is " +
            "set to: at most 9.5 stops over middle grey, which is 12,000 nits from EV 6.5 up and 4,000 at EV 5.")]
        float _brightestNits = 12000f;

        [Header("Rod vision")]
        [SerializeField, Tooltip("Below about 0.04 nits the eye sees with its rods: colour fades to a bluish grey, pixel by " +
            "pixel, so a moonlit room is grey and blue while the fire-lit part keeps its colour. Drives the Lum vs Sat and " +
            "the red, green and blue curves of the volume's Color Curves.")]
        bool _rodVision = true;
        [SerializeField, Tooltip("The luminance in nits at which rods and cones contribute equally (Krawczyk et al. 2005: 0.04).")]
        float _rodLuminance = 0.04f;
        [SerializeField, Tooltip("The colour of rod vision, multiplied into the grey: the Purkinje shift towards blue.")]
        Color _rodTint = new Color(0.78f, 0.9f, 1.15f);

        const int MeterSize = 64;
        // Every face of a probe uses the same EV. URP stores it on the probe and reverses it when sampling the cubemap.
        const float ReflectionEv = 8f;
        // The brightest there is to see outdoors, against what a white surface shows by the sky's light from above, and by the sun's: the sky
        // itself, and a wall in the sun. In Playground, from noon to dusk, a few hundredths of what is seen outdoors at most are brighter than the larger
        // of the two, and up to a fifth towards a low sun.
        const float SkyToBrightest = 4f, SunToBrightest = 0.35f;
        // A noon's, in nits: for a scene that does not say how light it is outdoors.
        const float Noon = 12000f;
        // How fast the curve for highlights follows the daylight, in stops a second, and from how many stops on it does at once: after a night's
        // sleep. The sky draws its ambient light anew now and then, so that at dusk it falls by a stop or three within a second.
        const float DaylightSpeed = 0.5f, DaylightJump = 6f;
        // The width of the centre weighting's Gaussian, in fractions of the view's width: a player's eyes wander about the middle.
        const float CentreSigma = 0.25f;
        // Seconds after which a readback that has not answered counts as lost.
        const float LostAfter = 2f;
        // While following (Follow): frames between measurements, and the most stops a brightening view lags behind.
        const int FollowInterval = 2;
        const float FollowDazzleEv = 2f;
        static readonly int s_exposureLinear = Shader.PropertyToID("_ExposureLinear");
        static readonly FieldInfo s_rendererIndex =
            typeof(UniversalAdditionalCameraData).GetField("m_RendererIndex", BindingFlags.Instance | BindingFlags.NonPublic);

        Volume _volume;
        VolumeProfile _profile;
        ExposureVolume _exposure;
        SkyEyeResponse _response;
        float _ev;
        float _adapted = float.NaN; // log2 of the luminance the eye adapts to in the view last metered, in nits
        float _daylight = float.NaN; // log2 of the brightest there is to see outdoors, in nits, as followed

        // The meter: a hidden camera of its own and its target.
        Camera _meterCamera;
        UniversalAdditionalCameraData _meterData;
        RenderTexture _meterTarget;
        int _framesToMeter;
        float _followUntil;
        bool _pending;
        float _requestedAt;
        readonly SkyLightMeter _meter = new SkyLightMeter();
        readonly float[] _centre = CentreWeights();
        string _lastWarning;
        // What the meter got through, for the warning when no measurement arrives.
        float _enabledAt;
        bool _warnedUnmeasured, _warnedGrading;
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

        /// <summary>The luminance the eye adapts to in the view, as last metered, in nits; NaN before the first measurement.</summary>
        public float SceneLuminance => Mathf.Pow(2f, _adapted);

        void OnEnable() {
            _ev = _startEv;
            _enabledAt = Time.realtimeSinceStartup;
            _warnedUnmeasured = _warnedGrading = false;
            _rendered = _answered = 0;
            _followUntil = 0f;
            _pending = false;
            _daylight = float.NaN;
            _profile = ScriptableObject.CreateInstance<VolumeProfile>();
            _profile.hideFlags = HideFlags.DontSave;
            _exposure = _profile.Add<ExposureVolume>(true);
            _response = new SkyEyeResponse(_profile);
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
            _response?.Release();
            _response = null;
            if (_profile != null) {
                DestroyImmediate(_profile);
            }
            _profile = null;
            Shader.SetGlobalFloat(s_exposureLinear, 1f);
        }

        void OnValidate() => _response?.SetDirty();

        void Update() {
            if (Application.isPlaying && float.IsNaN(_adapted) && !_warnedUnmeasured && Time.realtimeSinceStartup - _enabledAt > 5f) {
                _warnedUnmeasured = true;
                Debug.LogWarning($"Auto Exposure: no measurement 5 s after starting, so EV stays at {_ev:F1}. Main camera " +
                    $"{(Camera.main ? Camera.main.name : "none")}; views rendered {_rendered}, readbacks answered {_answered}.", this);
            }
            if (!float.IsNaN(_adapted)) {
                float target = TargetEv(_adapted);
                float speed = target < _ev ? _speedUp : _speedDown;
                // Following (Follow): never whiter than this, the rest as ever, so that small steps stay gentle.
                if (Following) _ev = Mathf.Max(_ev, target - FollowDazzleEv);
                _ev = Mathf.MoveTowards(_ev, target, speed * Mathf.Max(Time.unscaledDeltaTime, 0f) * Mathf.Max(1f, Mathf.Abs(target - _ev)));
            }
            Apply();
        }

        // The EV that shows light of so many log2 nits at the key, darker in dark scenes.
        internal float TargetEv(float sceneEv) {
            // Partial adaptation: below the full-adaptation luminance the shown average falls as a power law of the scene's, so
            // a dim room and a moonlit night stay darker than middle grey. Above it, the average is middle grey.
            float darker = Mathf.Max(Mathf.Log(_fullAdaptationNits, 2f) - sceneEv, 0f);
            return Mathf.Clamp(sceneEv - Mathf.Log(_key, 2f) + (1f - _adaptation) * darker, _minEv, _maxEv);
        }

        // The other way round: the light, in log2 nits, that Dark EV is right for.
        float DarkLight() {
            float key = _darkEv + Mathf.Log(_key, 2f);
            return Mathf.Min(key, (key - (1f - _adaptation) * Mathf.Log(_fullAdaptationNits, 2f)) / _adaptation);
        }

        // After the cameras have moved for the frame.
        void LateUpdate() => Meter();

        void Apply() {
            ApplyExposure(_ev);
            // The scene's own, as this component leaves it alone: of the camera drawn last, which is soon enough.
            ColorAdjustments scene = VolumeManager.instance.stack?.GetComponent<ColorAdjustments>();
            _response.Apply(_ev, _keepHighlights ? _brightestNits : 0f, FollowedDaylight(), _rodVision ? _rodLuminance : 0f, _rodTint, scene != null ? scene.contrast.value : 0f);
            if (Application.isPlaying && _keepHighlights && !_warnedGrading && !SkyEyeResponse.GradesInHdr) {
                _warnedGrading = true;
                RenderPipelineAsset pipeline = GraphicsSettings.currentRenderPipeline;
                Debug.LogWarning($"Auto Exposure: Keep Highlights needs Grading Mode set to High Dynamic Range in {(pipeline ? pipeline.name : "the URP asset")}. " +
                    "Without it, what is far brighter than the scene is white.", this);
            }
        }

        float FollowedDaylight() {
            float now = Mathf.Log(Daylight(), 2f);
            _daylight = Application.isPlaying ? Followed(_daylight, now, Mathf.Max(Time.unscaledDeltaTime, 0f)) : now;
            return Mathf.Pow(2f, _daylight);
        }

        // In stops: what the daylight is taken for so many seconds after it was taken for `before`, or for the first time (NaN), when it is `now`.
        internal static float Followed(float before, float now, float seconds) =>
            float.IsNaN(before) || Mathf.Abs(now - before) > DaylightJump ? now : Mathf.MoveTowards(before, now, DaylightSpeed * seconds);

        // The brightest there is to see outdoors, roughly, in nits, by what the scene says lights it. By night that is next to nothing, however well a
        // room is lit; the exposure alone does not tell, as a room by a fire is as light as a dim one by day.
        static float Daylight() {
            Light sun = RenderSettings.sun; // where none is set, the brightest directional light
            if (sun == null) {
                return Noon;
            }
            // From above: the probe's average holds the ground too, whose light is that of the sky drawn before.
            float light = SkyToBrightest * Luminance(SkyAmbient.Evaluate(RenderSettings.ambientProbe, Vector3.up));
            // Switched off, a light keeps the intensity it had.
            if (sun.isActiveAndEnabled) {
                Color colour = QualitySettings.activeColorSpace == ColorSpace.Linear ? sun.color.linear : sun.color;
                light = Mathf.Max(light, SunToBrightest * sun.intensity * Luminance(colour));
            }
            return Mathf.Max(light, 1e-3f); // of which there is a logarithm
        }

        static float Luminance(Color light) => 0.2126f * light.r + 0.7152f * light.g + 0.0722f * light.b;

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

        void CreateMeter() {
            _meterTarget = new RenderTexture(MeterSize, MeterSize, 24, GraphicsFormat.R16G16B16A16_SFloat) {
                name = "Auto Exposure Meter", hideFlags = HideFlags.HideAndDontSave,
            };
            _meterTarget.Create();
            var go = new GameObject("Auto Exposure Meter") { hideFlags = HideFlags.HideAndDontSave };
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
            if (source != null) {
                Meter(source);
            }
        }

        // Has the view of `source` metered; the answer comes some frames later.
        internal void Meter(Camera source) {
            // The source's view, squeezed into a square: its pose (in VR the centre eye), what it draws and with which renderer, so a
            // level that switches the main camera's renderer is metered as it is seen.
            _meterCamera.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);
            _meterCamera.fieldOfView = source.fieldOfView;
            _meterCamera.aspect = source.aspect;
            _meterCamera.nearClipPlane = source.nearClipPlane;
            _meterCamera.farClipPlane = source.farClipPlane;
            _meterCamera.cullingMask = source.cullingMask & ~_ignoredLayers.value;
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
            // A requested view is drawn with the volumes of the camera drawn last, usually the main camera's a frame ago: with their
            // EV, which is not yet this frame's, nor this component's at all if that camera does not see its volume.
            ExposureVolume drawn = VolumeManager.instance.stack?.GetComponent<ExposureVolume>();
            float ev = drawn != null ? drawn.fixedExposure.value : _ev;
            RenderPipeline.SubmitRenderRequest(_meterCamera, request);
            _rendered++;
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
            Debug.LogWarning($"Auto Exposure: {why} (EV stays at {_ev:F1}).", this);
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

        // What of the pre-exposed view's light the eye adapts to, with the EV it was drawn with.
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
            _meter.Clear();
            for (int i = 0; i < halves.Length / 4; i++) {
                float r = Mathf.HalfToFloat(halves[i * 4]), g = Mathf.HalfToFloat(halves[i * 4 + 1]), b = Mathf.HalfToFloat(halves[i * 4 + 2]);
                float luminance = Luminance(new Color(r, g, b));
                if (float.IsNaN(luminance) || float.IsInfinity(luminance)) {
                    continue;
                }
                // Back to nits. Of black this is negative infinity.
                _meter.Add(Mathf.Log(Mathf.Max(luminance, 0f), 2f) + ev, Mathf.Lerp(1f, _centre[i], _centreWeight));
            }
            float adapted = _meter.Adapted(_brightLimitEv, DarkLight());
            if (!float.IsNaN(adapted)) {
                _adapted = adapted;
            }
        }
    }
}
