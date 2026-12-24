using System;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Acurati.DynamicSky {
    /// <summary>How the weather is chosen.</summary>
    public enum SkyWeatherMode {
        /// <summary>The weather set in <see cref="DynamicSky.Weather"/>.</summary>
        Manual,
        /// <summary>Made up from the seed and the clock (<see cref="SkyWeatherGenerator"/>): the same at the same time, always.</summary>
        Procedural,
    }

    /// <summary>How the sky is drawn.</summary>
    public enum SkyQuality {
        /// <summary>Both cloud layers, lit with their own shadow, and the stars.</summary>
        Full,
        /// <summary>
        /// For when the sky must cost next to nothing, as on a headset: the air, the sun and moon, one cumulus layer
        /// without its own shadow, and the ground. No cirrus and no stars.
        /// </summary>
        SuperCheap,
    }

    /// <summary>Which of the two cloud layers the sky has. A layer left out costs nothing in the sky's pixels.</summary>
    public enum SkyCloudLayers {
        /// <summary>The low cumulus and the high cirrus.</summary>
        Both,
        CumulusOnly,
        CirrusOnly,
    }

    /// <summary>
    /// A dynamic sky (Docs/dynamic-sky/design.md): an atmosphere cached in an atlas of look-up tables, two layers of moving clouds, the
    /// sun, the moon with its phase and moonlight, and stars, all a function of a clock, a place and a seed. Put one in the
    /// scene. It makes the skybox, drives a sun and a moon light (colour and intensity from the air the light has crossed
    /// and the clouds in front of it, in nits: intensity is illuminance in lux over pi, so a white surface renders at
    /// its luminance), and sets the ambient light from the sky as a spherical-harmonics probe, so that renderers that
    /// read <see cref="RenderSettings.ambientProbe"/> (URP's Lit, the GI packages) light a room through its
    /// window with the real sky of the moment. Pair it with auto exposure: the sky spans eighteen stops.
    ///
    /// Everything random takes <see cref="Seed"/>, and everything that moves is a function of the time of day, the day
    /// and <see cref="ClockSeconds"/>: setting them gives the same sky on any frame rate. In play mode the light it gives the scene
    /// takes a second or two to follow: the ambient light after a jump, and a sun or moon that a cloud passes. One sky per scene: it
    /// sets the global shader values the sky reads.
    /// </summary>
    // Kept on entering play mode: the statics are shader property IDs.
    [NoAutoStaticsCleanup]
    [ExecuteAlways, DisallowMultipleComponent]
    [AddComponentMenu("Rendering/Dynamic Sky")]
    public sealed class DynamicSky : MonoBehaviour {
        public const float SunAngularRadius = 0.00465f;
        public const float MoonAngularRadius = 0.0045f;
        // The light the earth throws back on the moon, as a share of the sun's: what its unlit side shows.
        const float Earthshine = 0.0001f;
        // The sines of the sun's elevation between which it is a twilight.
        const float TwilightFrom = 0.05f, TwilightTo = -0.3f;
        // A cloud takes half of a light away in 0.8 times this many seconds, and nine tenths in twice as many; and how little left to go counts as none.
        const float CloudFade = 1f, CloudLeast = 0.001f;
        // How far the sun and the moon go before their lights turn after them, in degrees.
        const float LightTurn = 0.16f;
        // How much more of the newest ambient probe there is each time it is shown.
        const float LeastShare = 1f / 256f;

        [Header("Seed")]
        [SerializeField, Tooltip("Every random thing in the sky: the clouds' shapes, the stars, the made-up weather. The same seed and the same time give the same sky.")]
        int _seed = 1234;

        [Header("Time")]
        [SerializeField, Range(0f, 24f), Tooltip("Local solar time in hours: 12 is noon, the sun at its highest.")]
        float _timeOfDay = 10f;
        [SerializeField, Range(1, 365), Tooltip("1 is January 1. The sun's height at noon and the length of the day follow it.")]
        int _dayOfYear = 172;
        [SerializeField, Range(-90f, 90f), Tooltip("Degrees north.")]
        float _latitude = 55f;
        [SerializeField, Min(0f), Tooltip("Minutes per day at Clock Speed 1. Set to 0 to hold the time of day while clouds and weather can keep moving.")]
        float _dayLengthMinutes;
        [SerializeField, Tooltip("The moon's age in days at the start of the year (0 new, 14.8 full). It ages a day a day.")]
        float _moonAgeAtYearStart = 5f;
        [SerializeField, Min(0f), Tooltip("Seconds on the clock the clouds and the made-up weather run on. It advances in play mode by Clock Speed; set it for a repeatable cloud pattern.")]
        double _clockSeconds;
        [SerializeField, Min(0f), Tooltip("Multiplier for the day cycle, cloud drift and weather changes. Set to 0 to pause all three.")]
        float _clockSpeed = 1f;
        [SerializeField, Tooltip("Let time pass: the clock (clouds, weather) and the time of day advance by themselves. Off, the sky stands still and changes only when set by hand; use it to look at a light's convergence, or in tests.")]
        bool _useTimeOfDay = true;
        [SerializeField, Tooltip("Also advance time in Edit mode (the Editor repaints the Scene view while it runs).")]
        bool _animateInEditMode;

        [Header("Weather")]
        [SerializeField] SkyWeatherMode _weatherMode = SkyWeatherMode.Manual;
        [SerializeField] SkyWeather _weather = SkyWeather.Fair;
        [SerializeField, Min(1f), Tooltip("Seconds of clock the made-up weather takes to change to the next.")]
        float _weatherPeriodSeconds = 600f;

        [Header("Atmosphere")]
        [SerializeField] SkyAtmosphere _atmosphere = SkyAtmosphere.Default;
        [SerializeField, Min(0f), Tooltip("The sun's illuminance outside the atmosphere in lux; about 100,000 reach the ground at noon.")]
        float _sunIlluminance = 120000f;
        [SerializeField, Min(0f), Tooltip("The full moon's illuminance on the ground in lux; scaled by the phase.")]
        float _moonIlluminance = 0.25f;
        [SerializeField, Min(0.1f), Tooltip("The sun disc's size against the real sun's, 0.53 degrees. Eyes and cameras add glare, so a true-size disc looks small; its brightness follows its size, so the light does not change.")]
        float _sunSize = 3f;
        [SerializeField, Min(0.1f), Tooltip("The moon's size against the real moon's, 0.5 degrees: larger is easier to see.")]
        float _moonSize = 2f;
        [SerializeField, Min(0f), Tooltip("The sky's airglow with no sun or moon, in nits.")]
        Vector3 _nightSky = new Vector3(0.0004f, 0.0006f, 0.0012f);
        [SerializeField, Min(1f), Tooltip("The brightest a sun disc is drawn, in nits. The real one is 1.6 billion, which no exposure range holds.")]
        float _sunDiscMaxRadiance = 4e6f;

        [Header("Clouds")]
        [SerializeField, Tooltip("Both layers, or only one: the low, solid cumulus, or the high, thin cirrus. One layer is cheaper than " +
            "two, whatever the weather.")]
        SkyCloudLayers _cloudLayers = SkyCloudLayers.Both;
        [SerializeField, Range(0f, 1f), Tooltip("How much the seed changes the character of the clouds: their size and the size of the masses they come in (the zones). 0 gives every seed the same sizes and only moves them.")]
        float _cloudVariety = 1f;
        [SerializeField, Min(1f), Tooltip("Kilometres one repeat of the cumulus noise covers: larger makes larger clouds.")]
        float _cloudTileKm = 10f;
        [SerializeField, Min(0.2f)] float _cloudAltitudeKm = 2.5f;
        [SerializeField, Min(0.2f)] float _cirrusAltitudeKm = 8f;
        [SerializeField, Range(0f, 360f), Tooltip("The direction the wind blows towards, compass degrees.")]
        float _windDirection = 70f;
        [SerializeField, Min(0f), Tooltip("Wind speed at the clouds in km/h (their apparent speed follows it and their altitude).")]
        float _windSpeedKmh = 40f;
        [SerializeField, Range(0f, 2f), Tooltip("How much of the sky's light the clouds' undersides get.")]
        float _cloudAmbient = 0.9f;
        [SerializeField, Range(0.2f, 1f)] float _cloudAlbedo = 0.9f;

        [Header("Stars")]
        [SerializeField, Min(0f), Tooltip("The radiance of a bright star's pixel in nits; 0 turns the stars off.")]
        float _starBrightness = 0.2f;
        [SerializeField, Range(0f, 1f), Tooltip("The share of the star field's cells that hold a star.")]
        float _starDensity = 0.12f;
        [SerializeField, Range(0f, 1f), Tooltip("How much the brightness of the twinkling stars, about one in three, varies; 0 keeps every star steady.")]
        float _twinkle = 0.6f;

        [Header("Lights")]
        [SerializeField, Tooltip("The sun's light; made as a child if left empty.")] Light _sun;
        [SerializeField, Tooltip("The moon's light; made as a child if left empty.")] Light _moon;
        [SerializeField, Min(0f), Tooltip("The lights' Shadow Near Plane, in metres: how far each shadow cascade reaches toward the light past the part of the view it covers. " +
            "URP's 0.2 cuts off a long or tall caster that lies outside the cascade on the sun's side, which a low sun makes common: a wall's far end stops " +
            "shadowing and a bright wedge shows on the floor beside it. Larger costs a little depth precision. Applied to the sun and the moon.")]
        float _shadowNearPlane = 10f;
        [SerializeField, Tooltip("Dim the sun and moon by the clouds in front of them: a cloud drifting over the sun darkens the scene.")]
        bool _cloudShadows = true;
        [SerializeField, Tooltip("Set the ambient light from the sky.")]
        bool _driveAmbient = true;

        [SerializeField, Tooltip("Set the environment reflections from the sky: a small cubemap, drawn and blurred a step a frame while the sky " +
            "changes. A scene with a custom reflection cubemap of its own keeps it. Off, reflections stay as the scene has them.")]
        bool _driveReflections = true;
        [SerializeField, Range(32, 512), Tooltip("The side of a face of the reflection cubemap, rounded to a power of two.")]
        int _reflectionResolution = 128;

        [Header("Quality and cost")]
        [SerializeField, Tooltip("Full, or Super Cheap for headsets and weak GPUs: no cirrus, no stars, and cumulus without their own " +
            "shadow, from a much smaller shader. The ambient light and the reflections stay as full.")]
        SkyQuality _quality = SkyQuality.Full;
        [SerializeField, Range(0.01f, 1f), Tooltip("Degrees a light must move before its sky-view table is drawn again. Round sunset " +
            "and sunrise, where the sky's brightness changes fastest, the sun's takes a quarter of this.")]
        float _elevationStep = 0.1f;
        [SerializeField, Range(8, 40), Tooltip("Ray-march steps per sky-view texel.")]
        int _skyViewSteps = 24;
        [SerializeField, Min(0.05f), Tooltip("Seconds between ambient probe renders when the sky changes.")]
        float _ambientInterval = 0.25f;
        [SerializeField, Min(0f), Tooltip("Seconds between the starts of two drawings of the reflections while the sky changes.")]
        float _reflectionInterval = 2f;

        SkyLuts _luts;
        SkyNoise _noise;
        SkyReflection _reflection;
        Material _reflectionMaterial;
        Material _skyMaterial;
        Material _cheapMaterial;
        Material _probeMaterial;
        Material _starMaterial;
        SkyStarField _stars;
        Material _discMaterial;
        SkyDiscQuads _discs;
        bool _starsShow, _discsShow;
        RenderTexture _probeTexture;
        CommandBuffer _probeCommands;
        bool _probePending, _discardPendingProbe, _ambientUpdateDeferred;
        // Whether the probe being read back is a second one for the same sky.
        bool _probeAgain;
        // Kept so that a probe makes no garbage.
        readonly float[] _probeData = new float[SkyAmbient.Resolution * SkyAmbient.Resolution * 4];
        Action<AsyncGPUReadbackRequest> _onProbeRead;
        SkyTransmittanceMemo _sunThroughAir, _moonThroughAir;
        float _lastProbeTime = -100f;
        Color _ambientUp;
        // The ambient probe in play mode goes from the last one shown to the last one drawn while the sky goes on to the next.
        SkyAmbientSteps _probeSteps;
        SkyAmbientSteps.Sky _ambientSky;
        SphericalHarmonicsL2 _probeShown, _probeFrom, _probeTo;
        // When the last one drawn arrived, how much of it is shown, and whether there is any.
        float _probeArrived, _probeShare = 1f;
        bool _hasProbe;
        bool _dirty = true;
        bool _restoreValid;
        Material _oldSkybox;
        bool _ownsAmbient;
        AmbientMode _oldAmbientMode;
        SphericalHarmonicsL2 _oldAmbientProbe;
        Light _oldSun;
        SkyBodies _bodies;
        SkyWeather _currentWeather;
        SkyCloudState _clouds;
        // How much of the sun's and the moon's light gets through the clouds: as the scene is lit, how fast that changes, whether it still does, and when
        // it was worked out; and as the clouds are.
        float _sunCloud = 1f, _moonCloud = 1f, _sunCloudSpeed, _moonCloudSpeed, _cloudsAt = -1f;
        bool _cloudsPass;
        float _sunCloudNow = 1f, _moonCloudNow = 1f;
        float _groundSunSin, _groundMoonLux;

        public int Seed { get => _seed; set { _seed = value; _dirty = true; } }
        /// <summary>Local solar time in hours.</summary>
        public float TimeOfDay { get => _timeOfDay; set { _timeOfDay = Mathf.Repeat(value, 24f); _dirty = true; } }
        public int DayOfYear { get => _dayOfYear; set { _dayOfYear = Mathf.Clamp(value, 1, 365); _dirty = true; } }
        public float Latitude { get => _latitude; set { _latitude = value; _dirty = true; } }
        /// <summary>Minutes per day at clock speed 1. Zero holds the time of day.</summary>
        public float DayLengthMinutes { get => _dayLengthMinutes; set => _dayLengthMinutes = Mathf.Max(0f, value); }
        public double ClockSeconds { get => _clockSeconds; set { _clockSeconds = Math.Max(0.0, value); _dirty = true; } }
        /// <summary>Multiplier for the day cycle, cloud drift and weather changes.</summary>
        public float ClockSpeed { get => _clockSpeed; set => _clockSpeed = Mathf.Max(0f, value); }
        /// <summary>Whether time passes by itself (the clock and the time of day advance in Update). Off, the sky changes only when set.</summary>
        public bool UseTimeOfDay { get => _useTimeOfDay; set => _useTimeOfDay = value; }
        public SkyWeatherMode WeatherMode { get => _weatherMode; set { _weatherMode = value; _dirty = true; } }
        /// <summary>The weather used in <see cref="SkyWeatherMode.Manual"/> mode.</summary>
        public SkyWeather Weather { get => _weather; set { _weather = value; _dirty = true; } }
        public SkyAtmosphere Atmosphere { get => _atmosphere; set { _atmosphere = value; _dirty = true; } }
        public SkyCloudLayers CloudLayers { get => _cloudLayers; set { _cloudLayers = value; _dirty = true; } }
        public SkyQuality Quality { get => _quality; set { _quality = value; _dirty = true; } }
        public float WindDirection { get => _windDirection; set { _windDirection = value; _dirty = true; } }
        public float WindSpeedKmh { get => _windSpeedKmh; set { _windSpeedKmh = value; _dirty = true; } }
        public float MoonAgeAtYearStart { get => _moonAgeAtYearStart; set { _moonAgeAtYearStart = value; _dirty = true; } }
        public bool DriveAmbient {
            get => _driveAmbient;
            set {
                if (_driveAmbient == value) return;
                _driveAmbient = value;
                _dirty = true;
                if (!value) {
                    ReleaseAmbient();
                }
            }
        }
        public bool DriveReflections {
            get => _driveReflections;
            set {
                _driveReflections = value;
                _dirty = true;
                if (!value) {
                    ReleaseReflection();
                }
            }
        }
        /// <summary>How often the reflections have been drawn whole.</summary>
        public int ReflectionBuilds => _reflection?.Builds ?? 0;
        /// <summary>The reflection cubemap, or null when the sky does not drive the reflections.</summary>
        public RenderTexture ReflectionTexture => _reflection?.Current;
        public bool CloudShadows { get => _cloudShadows; set { _cloudShadows = value; _dirty = true; } }
        /// <summary>The sun's and the moon's Shadow Near Plane, in metres.</summary>
        public float ShadowNearPlane { get => _shadowNearPlane; set { _shadowNearPlane = Mathf.Max(0f, value); _dirty = true; } }

        /// <summary>The weather of this frame, after the mode and the clock.</summary>
        public SkyWeather CurrentWeather => _currentWeather;
        public SkyBodies Bodies => _bodies;
        public SkyCloudState Clouds => _clouds;
        /// <summary>
        /// The share of the sun's and the moon's light that reaches the scene through the clouds: in play mode it follows the clouds that are
        /// before them over about two seconds.
        /// </summary>
        public float SunCloudTransmittance => _sunCloud;
        public float MoonCloudTransmittance => _moonCloud;
        public Light SunLight => _sun;
        public Light MoonLight => _moon;
        /// <summary>The skybox's material, the one of the <see cref="Quality"/>.</summary>
        public Material SkyMaterial => _quality == SkyQuality.SuperCheap ? _cheapMaterial : _skyMaterial;
        public RenderTexture Atlas => _luts?.Atlas;
        public SkyNoise Noise => _noise;
        /// <summary>The ambient light's upward radiance of the last probe, in nits.</summary>
        public Color AmbientUp => _ambientUp;

        // What the caches did: for tests, and to see the sky is not working when nothing changed.
        public int AtmosphereBuilds => _luts?.AtmosphereBuilds ?? 0;
        public int SunViewBuilds => _luts?.SunViewBuilds ?? 0;
        public int MoonViewBuilds => _luts?.MoonViewBuilds ?? 0;
        public int AirMapBuilds => _luts?.AirMapBuilds ?? 0;
        public int AmbientRenders { get; private set; }

        static class Ids {
            public static readonly int Sun = Shader.PropertyToID("_DSky_Sun");
            public static readonly int SunE = Shader.PropertyToID("_DSky_SunE");
            public static readonly int Moon = Shader.PropertyToID("_DSky_Moon");
            public static readonly int MoonE = Shader.PropertyToID("_DSky_MoonE");
            public static readonly int MoonT = Shader.PropertyToID("_DSky_MoonT");
            public static readonly int MoonB = Shader.PropertyToID("_DSky_MoonB");
            public static readonly int MoonSun = Shader.PropertyToID("_DSky_MoonSun");
            public static readonly int Flags = Shader.PropertyToID("_DSky_Flags");
            public static readonly int Ground = Shader.PropertyToID("_DSky_Ground");
            public static readonly int NightSky = Shader.PropertyToID("_DSky_NightSky");
            public static readonly int Cloud0 = Shader.PropertyToID("_DSky_Cloud0");
            public static readonly int Cloud1 = Shader.PropertyToID("_DSky_Cloud1");
            public static readonly int CloudWind = Shader.PropertyToID("_DSky_CloudWind");
            public static readonly int CloudZone = Shader.PropertyToID("_DSky_CloudZone");
            public static readonly int LayersOff = Shader.PropertyToID("_DSky_LayersOff");
            public static readonly int CloudLight = Shader.PropertyToID("_DSky_CloudLight");
            public static readonly int Stars = Shader.PropertyToID("_DSky_Stars");
            public static readonly int DiscsOn = Shader.PropertyToID("_DSky_DiscsOn");
            public static readonly int Noise = Shader.PropertyToID("_DSky_Noise");
            public static readonly int PassSize = Shader.PropertyToID("_DSky_PassSize");
        }

        void OnEnable() {
            _probeCommands = new CommandBuffer { name = "Dynamic Sky Ambient" };
            _onProbeRead = OnProbeRead;
            _luts = new SkyLuts();
            _skyMaterial = new Material(LoadShader("DynamicSkybox")) { name = "Dynamic Skybox", hideFlags = HideFlags.HideAndDontSave };
            _cheapMaterial = new Material(LoadShader("DynamicSkyboxCheap")) { name = "Dynamic Skybox Cheap", hideFlags = HideFlags.HideAndDontSave };
            _probeMaterial = new Material(LoadShader("DynamicSkyProbe")) { hideFlags = HideFlags.HideAndDontSave };
            _probeMaterial.EnableKeyword("DSKY_NO_CLOUDS");
            _starMaterial = new Material(LoadShader("DynamicSkyStars")) { name = "Dynamic Sky Stars", hideFlags = HideFlags.HideAndDontSave };
            _stars = new SkyStarField(_starMaterial);
            _discMaterial = new Material(LoadShader("DynamicSkyDiscs")) { name = "Dynamic Sky Discs", hideFlags = HideFlags.HideAndDontSave };
            _discs = new SkyDiscQuads(_discMaterial);
            RenderPipelineManager.beginCameraRendering += DrawBodies;
            _reflectionMaterial = new Material(LoadShader("DynamicSkyReflection")) { hideFlags = HideFlags.HideAndDontSave };
            // Full floats, as it is read back: a web player (6000.7.0b11, WebGPU) turned some texels of a half-float probe into
            // NaN and huge values while converting them for the readback, which the ground's feedback then spread.
            _probeTexture = new RenderTexture(SkyAmbient.Resolution, SkyAmbient.Resolution, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear) {
                name = "Dynamic Sky Probe", filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave,
            };
            _probeTexture.Create();
            if (_sun == null) {
                _sun = FindOrCreateLight("Sun");
            }
            if (_moon == null) {
                _moon = FindOrCreateLight("Moon");
            }
            _oldSkybox = RenderSettings.skybox;
            _oldSun = RenderSettings.sun;
            _restoreValid = true;
            ForgetProbe();
            _dirty = true;
            Evaluate();
        }

        // The next ambient probe is the first.
        void ForgetProbe() {
            _probeSteps.Reset();
            _probeShare = 1f;
            _hasProbe = false;
        }

        void OnDisable() {
            RenderPipelineManager.beginCameraRendering -= DrawBodies;
            if (_restoreValid) {
                RenderSettings.skybox = _oldSkybox;
                RenderSettings.sun = _oldSun;
                _restoreValid = false;
            }
            ReleaseAmbient();
            ReleaseReflection();
            DestroyUnityObject(_reflectionMaterial);
            _reflectionMaterial = null;
            _luts?.Dispose();
            _luts = null;
            DestroyUnityObject(_skyMaterial);
            DestroyUnityObject(_cheapMaterial);
            DestroyUnityObject(_probeMaterial);
            _stars?.Dispose();
            _stars = null;
            DestroyUnityObject(_starMaterial);
            _starMaterial = null;
            _discs?.Dispose();
            _discs = null;
            DestroyUnityObject(_discMaterial);
            _discMaterial = null;
            if (_probeTexture != null) {
                _probeTexture.Release();
            }
            DestroyUnityObject(_probeTexture);
            _skyMaterial = null;
            _cheapMaterial = null;
            _probeMaterial = null;
            _probeTexture = null;
            _probeCommands?.Release();
            _probeCommands = null;
        }

        void OnValidate() {
            _dirty = true;
        }

        void Update() {
            bool animate = _clockSpeed > 0f && _useTimeOfDay && (Application.isPlaying || _animateInEditMode);
            if (animate) {
                Advance(Time.deltaTime);
            }
            bool ambientDue = _ambientUpdateDeferred && !AmbientWaits();
            if (_dirty || animate || ambientDue || _cloudsPass || (_luts != null && (_luts.Pending || NeedsAtlasBinding()))) {
                Evaluate();
            }
            if (Gradual) {
                BlendProbe();
            }
            if (Application.isPlaying) {
                // The twinkle goes on while the sky stands still.
                if (_starsShow) {
                    SetStarValues();
                }
                StepReflection();
            }
        }

        // Prefab Mode can replace the global atlas while leaving the scene sky enabled.
        bool NeedsAtlasBinding() => RenderSettings.skybox == SkyMaterial && !_luts.IsBound;

        /// <summary>
        /// Lets tests step in Edit mode, as they would in Play mode, reflections, updates of the haze, the ambient light and a cloud's shadow.
        /// </summary>
        internal bool CachesByHand { get; set; }

        // Whether what changes takes its time, and its work a share of each frame.
        bool Gradual => Application.isPlaying || CachesByHand;

        // One frame's share of drawing the reflection cubemap.
        internal void StepReflection() {
            if (_luts == null || _reflection == null) {
                return;
            }
            _reflection.Step(Snapshot(), _reflectionInterval);
            InstallReflection();
        }

        SkySnapshot Snapshot() => SkySnapshot.Capture(_seed, _luts.AtmosphereBuilds);

        // Updates the reflection cubemap in full for exact requests or jumps in the sky,
        // otherwise left to StepReflection.
        void SyncReflection(bool exact) {
            if (!_driveReflections) {
                ReleaseReflection();
                return;
            }
            _reflection ??= new SkyReflection(_reflectionMaterial);
            _reflection.Configure(Mathf.ClosestPowerOfTwo(_reflectionResolution));
            _reflection.Sync(Snapshot(), exact);
            InstallReflection();
        }

        // Makes the reflection cubemap the scene's, unless the scene has a custom cubemap of its own.
        void InstallReflection() {
            Texture current = RenderSettings.customReflectionTexture;
            if (!_reflection.Owns(current) && RenderSettings.defaultReflectionMode == DefaultReflectionMode.Custom && current != null) {
                return;
            }
            if (RenderSettings.defaultReflectionMode != DefaultReflectionMode.Custom) {
                RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
            }
            if (current != _reflection.Current) {
                RenderSettings.customReflectionTexture = _reflection.Current;
            }
        }

        void ReleaseReflection() {
            if (_reflection == null) {
                return;
            }
            if (_reflection.Owns(RenderSettings.customReflectionTexture)) {
                RenderSettings.customReflectionTexture = null;
                RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            }
            _reflection.Dispose();
            _reflection = null;
        }

        /// <summary>
        /// Draws the reflection cubemap immediately for tests and tools. In play mode it is normally drawn a step per
        /// frame. In Edit mode, <see cref="Evaluate"/> draws it whole.
        /// </summary>
        public void UpdateReflectionsNow() {
            if (_luts != null) {
                SyncReflection(true);
            }
        }

        /// <summary>Refreshes the reflection cubemap. See <see cref="UpdateReflectionsNow"/>.</summary>
        public void UpdateCachesNow() => UpdateReflectionsNow();

        /// <summary>Advances the clock and the time of day by real seconds (what Update does in Play mode).</summary>
        public void Advance(float seconds) {
            float clockDelta = seconds * _clockSpeed;
            _clockSeconds += clockDelta;
            if (_dayLengthMinutes > 0f && clockDelta != 0f) {
                _timeOfDay += clockDelta * 24f / (_dayLengthMinutes * 60f);
                while (_timeOfDay >= 24f) {
                    _timeOfDay -= 24f;
                    _dayOfYear = _dayOfYear % 365 + 1;
                }
            }
            _dirty = true;
        }

        static void SetKeyword(Material material, string keyword, bool on) {
            if (material.IsKeywordEnabled(keyword) == on) {
                return;
            }
            if (on) {
                material.EnableKeyword(keyword);
            } else {
                material.DisableKeyword(keyword);
            }
        }

        // The stars and the discs are drawn after the skybox, so only for the cameras that show this one.
        void DrawBodies(ScriptableRenderContext context, Camera camera) {
            if (!(_starsShow || _discsShow) || camera.cameraType == CameraType.Preview || camera.clearFlags != CameraClearFlags.Skybox
                || RenderSettings.skybox != SkyMaterial) {
                return;
            }
            // URP draws a camera's own Skybox component instead, enabled or not.
            if (camera.TryGetComponent(out Skybox own) && own.material != SkyMaterial) {
                return;
            }
            if (camera.TryGetComponent(out UniversalAdditionalCameraData data) && data.renderType == CameraRenderType.Overlay) {
                return;
            }
            if (_starsShow) {
                _stars.Draw(camera, gameObject.layer);
            }
            if (_discsShow) {
                _discs.Draw(camera, gameObject.layer);
            }
        }

        static Shader LoadShader(string name) {
            Shader shader = Resources.Load<Shader>("DynamicSky/" + name);
            if (shader == null) {
                throw new InvalidOperationException($"The shader DynamicSky/{name} is missing: is the package's Resources folder intact?");
            }
            return shader;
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

        Light FindOrCreateLight(string childName) {
            Transform child = transform.Find(childName);
            GameObject go = child != null ? child.gameObject : new GameObject(childName);
            go.transform.SetParent(transform, false);
            Light light = go.GetComponent<Light>();
            if (light == null) {
                light = go.AddComponent<Light>();
                light.type = LightType.Directional;
                light.shadows = LightShadows.Soft;
            }
            return light;
        }

        /// <summary>
        /// Brings everything up to date with the settings and the clock: the bodies, the weather, the tables that changed,
        /// the shader values, the lights, and, now and then, the ambient light. A frame in which nothing moved draws
        /// nothing.
        /// </summary>
        public void Evaluate() {
            if (_luts == null) {
                return;
            }
            _dirty = false;
            _noise = SkyNoise.Get(_seed);
            Shader.SetGlobalTexture(Ids.Noise, _noise.Texture);

            _bodies = SkyCalendar.Compute(_dayOfYear, _timeOfDay, _latitude, _moonAgeAtYearStart);
            _currentWeather = _weatherMode == SkyWeatherMode.Procedural
                ? SkyWeatherGenerator.At(_seed, _clockSeconds, _weatherPeriodSeconds)
                : _weather;
            _clouds = BuildClouds(_currentWeather);

            float haze = _currentWeather.Haze;
            _luts.UpdateAtmosphere(_atmosphere, haze, !Gradual);
            _atmosphere.Apply(haze);

            float sunSin = _bodies.SunDirection.y;
            float moonSin = _bodies.MoonDirection.y;
            bool sunTile = sunSin > Mathf.Sin(-20f * Mathf.Deg2Rad);
            float moonPhaseLight = Mathf.Pow(_bodies.MoonIllumination, 3f);
            float moonLux = _moonIlluminance * moonPhaseLight;
            bool moonTile = moonSin > Mathf.Sin(-5f * Mathf.Deg2Rad) && moonLux > 1e-5f;
            float step = _elevationStep * Mathf.Deg2Rad;
            // In a twilight the sky's brightness changes by a tenth in a tenth of a degree, which would show as steps.
            float sunStep = sunSin < TwilightFrom && sunSin > TwilightTo ? step * 0.25f : step;
            if (sunTile) {
                _luts.UpdateSkyView(false, Mathf.Asin(Mathf.Clamp(sunSin, -1f, 1f)), sunStep, _skyViewSteps);
            }
            if (moonTile) {
                _luts.UpdateSkyView(true, Mathf.Asin(Mathf.Clamp(moonSin, -1f, 1f)), step, _skyViewSteps);
            }

            PassClouds();
            UpdateLights(sunSin, moonSin, moonLux, haze);
            SetUniforms(sunTile, moonTile, moonLux, sunSin);
            _luts.UpdateAirMap(new SkyLuts.AirMapState {
                Sun = _bodies.SunDirection, Moon = _bodies.MoonDirection, NightSky = _nightSky,
                SunLit = sunTile, MoonLit = moonTile, SunLux = _sunIlluminance, MoonLux = moonLux,
            }, sunStep);
            UpdateRenderSettings();
            SyncReflection(!Gradual);
            UpdateAmbient(moonSin);
        }

        SkyCloudState BuildClouds(SkyWeather w) {
            float windRad = _windDirection * Mathf.Deg2Rad;
            Vector2 wind = new Vector2(Mathf.Sin(windRad), Mathf.Cos(windRad));
            float kmPerSecond = _windSpeedKmh / 3600f;
            double travel = kmPerSecond * _clockSeconds;
            // A fixed starting pattern per seed, so that a seed also picks where the clouds start.
            Vector2 phase = new Vector2(SkyRandom.Value(unchecked((uint)_seed), 11u), SkyRandom.Value(unchecked((uint)_seed), 12u));
            // What the seed makes of the clouds beyond where they are: how big they are and how big the masses they come in.
            uint seed = unchecked((uint)_seed);
            float sizeMul = Mathf.Lerp(1f, Mathf.Lerp(0.6f, 1.7f, SkyRandom.Value(seed, 21u)), _cloudVariety);
            float zoneSize = Mathf.Lerp(3f, Mathf.Lerp(1.8f, 5.5f, SkyRandom.Value(seed, 22u)), _cloudVariety);
            float tile = _cloudTileKm * sizeMul;
            Vector2 zonePhase = new Vector2(SkyRandom.Value(seed, 13u), SkyRandom.Value(seed, 14u));
            var s = new SkyCloudState {
                Coverage = w.CloudCoverage,
                Opacity = Mathf.Lerp(3f, 10f, w.CloudDensity),
                Altitude = _cloudAltitudeKm,
                TileKm = tile,
                ZoneSize = zoneSize,
                CirrusCoverage = w.Cirrus,
                CirrusOpacity = 0.5f,
                CirrusAltitude = _cirrusAltitudeKm,
                CirrusTileKm = tile * 3f,
                CirrusAngle = Mathf.Atan2(wind.y, wind.x),
                EdgeFade = 0.2f,
                CumulusOff = _cloudLayers == SkyCloudLayers.CirrusOnly,
                CirrusOff = _cloudLayers == SkyCloudLayers.CumulusOnly || _quality == SkyQuality.SuperCheap,
            };
            s.Offset = phase - wind * (float)((travel / tile) % 1024.0);
            s.ZoneOffset = zonePhase - wind * (float)((travel / (tile * zoneSize)) % 1024.0);
            s.CirrusOffset = new Vector2(phase.y - (float)((travel * 1.6 / s.CirrusTileKm) % 1024.0), phase.x);
            return s;
        }

        // The clouds before the sun and the moon. In play mode all of a light takes about two seconds to come or go, as long as a cloud's edge takes
        // across the sun in a day of its real length: in a short day the sun races past the clouds, and its light jumped.
        void PassClouds() {
            _sunCloudNow = _cloudShadows ? SkyClouds.Transmittance(_noise, _bodies.SunDirection, _clouds) : 1f;
            _moonCloudNow = _cloudShadows ? SkyClouds.Transmittance(_noise, _bodies.MoonDirection, _clouds) : 1f;
            float now = Time.realtimeSinceStartup, passed = now - _cloudsAt;
            bool first = _cloudsAt < 0f;
            _cloudsAt = now;
            if (!first && Gradual) {
                if (passed > 0f) {
                    _sunCloud = Mathf.SmoothDamp(_sunCloud, _sunCloudNow, ref _sunCloudSpeed, CloudFade, float.PositiveInfinity, passed);
                    _moonCloud = Mathf.SmoothDamp(_moonCloud, _moonCloudNow, ref _moonCloudSpeed, CloudFade, float.PositiveInfinity, passed);
                }
                _cloudsPass = Mathf.Abs(_sunCloud - _sunCloudNow) > CloudLeast || Mathf.Abs(_moonCloud - _moonCloudNow) > CloudLeast;
                if (_cloudsPass) {
                    return;
                }
            }
            _sunCloud = _sunCloudNow;
            _moonCloud = _moonCloudNow;
            _sunCloudSpeed = _moonCloudSpeed = 0f;
            _cloudsPass = false;
        }

        // How many times the moonlight the sunlight is, both without clouds, from where the moon light is switched off.
        const float MoonOutshone = 1000f;

        // The least share of its light the sun's light keeps behind cloud: the shadows stay, faint.
        const float SunCloudFloor = 0.08f;

        void UpdateLights(float sunSin, float moonSin, float moonLux, float haze) {
            float sunPeak = 0f;
            if (_sun != null) {
                // Below the horizon what it has there, faded: through no air at all, it would go out halfway.
                Vector3 t = _sunThroughAir.Of(_atmosphere, Mathf.Max(sunSin, 0f), haze);
                float fade = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.02f, 0.01f, sunSin));
                sunPeak = Mathf.Max(t.x, Mathf.Max(t.y, t.z)) * _sunIlluminance * fade;
                // Behind a thick cloud the light keeps a share of the sun's, so that it still casts a faint shadow.
                SetLight(_sun, _bodies.SunDirection, t * (_sunIlluminance * Mathf.Max(_sunCloud, SunCloudFloor) * fade), Vector3.one);
            }
            if (_moon != null) {
                Vector3 t = _moonThroughAir.Of(_atmosphere, Mathf.Max(moonSin, 0f), haze);
                float fade = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.02f, 0.01f, moonSin));
                // Next to the sun the moon adds nothing: off, it casts no shadows and is no light to anything that reads the
                // scene's lights. Without clouds, so that a passing one does not switch it.
                if (Mathf.Max(t.x, Mathf.Max(t.y, t.z)) * moonLux * fade * MoonOutshone < sunPeak) {
                    fade = 0f;
                }
                // The moon's light is the sun's, reflected: warm.
                SetLight(_moon, _bodies.MoonDirection, t * (moonLux * _moonCloud * fade), new Vector3(1f, 0.94f, 0.84f));
            }
        }

        // A directional light of the given illuminance per colour (lux): intensity is its brightest colour over pi (the
        // project's units: a white surface renders at its luminance), colour the rest.
        void SetLight(Light light, Vector3 direction, Vector3 lux, Vector3 tint) {
            lux = Vector3.Scale(lux, tint);
            float peak = Mathf.Max(lux.x, Mathf.Max(lux.y, lux.z));
            bool on = peak > 1e-6f;
            if (light.enabled != on) {
                light.enabled = on;
            }
            if (!Mathf.Approximately(light.shadowNearPlane, _shadowNearPlane)) {
                light.shadowNearPlane = _shadowNearPlane;
            }
            if (!on) {
                return;
            }
            var linear = new Color(lux.x / peak, lux.y / peak, lux.z / peak, 1f);
            Color c = QualitySettings.activeColorSpace == ColorSpace.Linear ? linear.gamma : linear;
            if (light.color != c) {
                light.color = c;
            }
            float intensity = peak / Mathf.PI;
            if (!Mathf.Approximately(light.intensity, intensity)) {
                light.intensity = intensity;
            }
            // One that has set shines from the horizon while it fades, where the air lifts it to: from below, the ground would shade all of it.
            direction.y = Mathf.Max(direction.y, 0f);
            // A little at a time: turned in every frame, its shadows' edges crawl, as the shadow map's pixels fall on them differently each time.
            if (Vector3.Angle(light.transform.forward, -direction) > LightTurn) {
                light.transform.rotation = Quaternion.LookRotation(-direction);
            }
        }

        void SetUniforms(bool sunTile, bool moonTile, float moonLux, float sunSin) {
            SkyBodies b = _bodies;
            Shader.SetGlobalVector(Ids.Sun, new Vector4(b.SunDirection.x, b.SunDirection.y, b.SunDirection.z, SunAngularRadius * _sunSize));
            Shader.SetGlobalVector(Ids.SunE, new Vector4(_sunIlluminance, _sunIlluminance, _sunIlluminance, _sunDiscMaxRadiance));
            float moonRadius = MoonAngularRadius * _moonSize;
            Shader.SetGlobalVector(Ids.Moon, new Vector4(b.MoonDirection.x, b.MoonDirection.y, b.MoonDirection.z, moonRadius));
            Shader.SetGlobalVector(Ids.MoonE, new Vector4(moonLux, moonLux, moonLux, 1f));

            Vector3 tAxis = Vector3.Cross(Vector3.up, b.MoonDirection);
            tAxis = tAxis.sqrMagnitude > 1e-6f ? tAxis.normalized : Vector3.right;
            Vector3 bAxis = Vector3.Cross(b.MoonDirection, tAxis);
            Vector3 toViewer = -b.MoonDirection;
            Shader.SetGlobalVector(Ids.MoonT, new Vector4(tAxis.x, tAxis.y, tAxis.z, 0.12f));
            Shader.SetGlobalVector(Ids.MoonB, new Vector4(bAxis.x, bAxis.y, bAxis.z, 0f));
            Shader.SetGlobalVector(Ids.MoonSun, new Vector4(Vector3.Dot(b.SunDirection, tAxis), Vector3.Dot(b.SunDirection, bAxis),
                Vector3.Dot(b.SunDirection, toViewer), Earthshine));

            _starsShow = _quality == SkyQuality.Full && _starBrightness > 0f && _starDensity > 0f && sunSin < 0.1f;
            if (_starsShow) {
                _stars.Configure(unchecked((int)(unchecked((uint)_seed) & 0xFFFFFFu)), _starDensity);
            }
            bool clouds = (!_clouds.CumulusOff && _clouds.Coverage > 0.01f) || (!_clouds.CirrusOff && _clouds.CirrusCoverage > 0.02f);
            Shader.SetGlobalVector(Ids.Flags, new Vector4(sunTile ? 1f : 0f, moonTile ? 1f : 0f, 0f, clouds ? 1f : 0f));
            // A disc shows while some of it is above where the sky has given way to the ground.
            bool sunDisc = sunTile && sunSin > -0.02f - 1.2f * SunAngularRadius * _sunSize;
            bool moonDisc = b.MoonDirection.y > -0.02f - 1.2f * moonRadius;
            _discsShow = sunDisc || moonDisc;
            Shader.SetGlobalVector(Ids.DiscsOn, new Vector4(sunDisc ? 1f : 0f, moonDisc ? 1f : 0f, 0f, 0f));
            // The skybox's smaller programs: what the keywords leave out, the flags would have skipped.
            SetKeyword(_skyMaterial, "DSKY_NO_CLOUDS", !clouds);
            SetKeyword(_cheapMaterial, "DSKY_NO_CLOUDS", !clouds);
            SetKeyword(_skyMaterial, "DSKY_NO_MOON", !moonTile);
            SetKeyword(_cheapMaterial, "DSKY_NO_MOON", !moonTile);

            _groundSunSin = sunSin;
            _groundMoonLux = moonLux;
            UpdateGround(_ambientUp, _sunCloud, _moonCloud);
            Shader.SetGlobalVector(Ids.NightSky, new Vector4(_nightSky.x, _nightSky.y, _nightSky.z, 0f));

            SkyCloudState c = _clouds;
            Shader.SetGlobalVector(Ids.LayersOff, new Vector4(c.CirrusOff ? 1f : 0f, c.CumulusOff ? 1f : 0f, 0f, 0f));
            Shader.SetGlobalVector(Ids.Cloud0, new Vector4(1f / c.TileKm, c.Coverage, c.Opacity, c.Altitude));
            Shader.SetGlobalVector(Ids.Cloud1, new Vector4(1f / c.CirrusTileKm, c.CirrusCoverage, c.CirrusOpacity, c.CirrusAltitude));
            Shader.SetGlobalVector(Ids.CloudWind, new Vector4(c.Offset.x, c.Offset.y, c.CirrusOffset.x, c.CirrusOffset.y));
            Shader.SetGlobalVector(Ids.CloudZone, new Vector4(1f / c.ZoneSize, c.ZoneOffset.x, c.ZoneOffset.y, 0f));
            Shader.SetGlobalVector(Ids.CloudLight, new Vector4(c.EdgeFade, c.CirrusAngle, _cloudAmbient, _cloudAlbedo));

            SetStarValues();
        }

        void SetStarValues() {
            double time = Application.isPlaying ? Time.timeAsDouble : _clockSeconds;
            Shader.SetGlobalVector(Ids.Stars, new Vector4(_starBrightness, 0.3f, _twinkle, (float)(time % 3600.0)));
        }

        // The ground lit by the sun and the moon, as much as the clouds let through of each, and by so much light from the sky: what the ambient
        // probe shows from above, so that it follows the sky a probe behind.
        void UpdateGround(Color fromSky, float sunCloud, float moonCloud) {
            // The same elevation the sun's light asked for, while the sun is up; down, it lights no ground.
            Vector3 sunT = _groundSunSin > 0f ? _sunThroughAir.Of(_atmosphere, _groundSunSin, _currentWeather.Haze) : Vector3.zero;
            Vector3 ground = sunT * (_sunIlluminance * Mathf.Max(_groundSunSin, 0f) * sunCloud / Mathf.PI);
            ground += Vector3.one * (_groundMoonLux * Mathf.Max(_bodies.MoonDirection.y, 0f) * moonCloud / Mathf.PI);
            ground += new Vector3(fromSky.r, fromSky.g, fromSky.b);
            ground *= _atmosphere.GroundAlbedo;
            Shader.SetGlobalVector(Ids.Ground, new Vector4(ground.x, ground.y, ground.z, 0f));
        }

        void UpdateRenderSettings() {
            SyncAmbientOwnership();
            if (RenderSettings.skybox != SkyMaterial) {
                RenderSettings.skybox = SkyMaterial;
            }
            Light main = _bodies.SunDirection.y > -0.05f ? _sun : _moon;
            if (RenderSettings.sun != main) {
                RenderSettings.sun = main;
            }
        }

        void SyncAmbientOwnership() {
            if (!_driveAmbient) {
                ReleaseAmbient();
                return;
            }
            if (!_ownsAmbient) {
                _oldAmbientMode = RenderSettings.ambientMode;
                _oldAmbientProbe = RenderSettings.ambientProbe;
                _ownsAmbient = true;
                ForgetProbe();
            }
            if (RenderSettings.ambientMode != AmbientMode.Custom) {
                RenderSettings.ambientMode = AmbientMode.Custom;
            }
        }

        void ReleaseAmbient() {
            if (!_ownsAmbient) return;
            _ownsAmbient = false;
            _ambientUpdateDeferred = false;
            // Let the outstanding readback finish so it cannot overwrite a probe from the next acquisition.
            _discardPendingProbe = _probePending;
            RenderSettings.ambientMode = _oldAmbientMode;
            RenderSettings.ambientProbe = _oldAmbientProbe;
        }

        // Whether the next probe has to wait: for the one that is read back, for the interval, or after a jump for its light to be there, as the ground in the
        // next would have some of the light from before; unless the sky has jumped again.
        bool AmbientWaits() => _probePending || (_probeSteps.Any && Time.realtimeSinceStartup - _lastProbeTime < _ambientInterval)
            || (_probeSteps.AfterJump && _probeShare < 1f && !_probeSteps.Jumped);

        // The probe is drawn again when the sky has moved on by a step (SkyAmbientSteps) and the interval has passed.
        void UpdateAmbient(float moonSin) {
            _ambientUpdateDeferred = false;
            if (!_driveAmbient) {
                return;
            }
            // The ambient light is the clear sky's: skylight changes little with cloud cover, so nothing the clouds do redraws it.
            _ambientSky = new SkyAmbientSteps.Sky {
                Sun = _bodies.SunDirection, MoonSin = moonSin, MoonLit = _bodies.MoonIllumination, Haze = _currentWeather.Haze, Kind = (int)_cloudLayers + 10 * (int)_quality,
            };
            if (!_probeSteps.Due(_ambientSky)) {
                return;
            }
            if (AmbientWaits()) {
                _ambientUpdateDeferred = true;
                return;
            }
            _probeSteps.Draw(_ambientSky);
            _lastProbeTime = Time.realtimeSinceStartup;
            // After a jump the light that is shown is not this sky's, and none is better than that.
            RequestProbe(_probeSteps.AfterJump ? Color.clear : _ambientUp);
        }

        void RequestProbe(Color onGround) {
            RenderProbe(onGround);
            _probePending = true;
            AsyncGPUReadback.Request(_probeTexture, 0, TextureFormat.RGBAFloat, _onProbeRead);
        }

        // Draws the sky, with so much of its light falling on the ground in it, and the sun's through the clouds that are there.
        void RenderProbe(Color onGround) {
            AmbientRenders++;
            UpdateGround(onGround, _sunCloudNow, _moonCloudNow);
            _probeCommands.Clear();
            _probeCommands.BeginSample(_probeCommands.name);
            _probeCommands.SetGlobalVector(Ids.PassSize, new Vector4(SkyAmbient.Resolution, SkyAmbient.Resolution, 0f, 0f));
            _probeCommands.SetRenderTarget(_probeTexture);
            _probeCommands.DrawProcedural(Matrix4x4.identity, _probeMaterial, 0, MeshTopology.Triangles, 3);
            _probeCommands.EndSample(_probeCommands.name);
            Graphics.ExecuteCommandBuffer(_probeCommands);
            UpdateGround(_ambientUp, _sunCloud, _moonCloud);
        }

        void OnProbeRead(AsyncGPUReadbackRequest request) {
            if (_dirty && this != null && isActiveAndEnabled) {
                // The hour or another setting is new since the last look, and this light may be of the one before.
                Evaluate();
            }
            _probePending = false;
            bool discard = _discardPendingProbe, again = _probeAgain;
            _discardPendingProbe = _probeAgain = false;
            if (discard || request.hasError || this == null || !isActiveAndEnabled || !_ownsAmbient || !_driveAmbient) {
                return;
            }
            SphericalHarmonicsL2 probe = Project(request.GetData<float>());
            if (_probeSteps.AfterJump && !again) {
                // Now that the sky's light is known, once more with that on the ground; but not if the sky has jumped again since, as when a saved hour
                // is set in a scene that has just begun: this light is not that sky's, whose own drawing is due next.
                bool past = _probeSteps.Jumped;
                if (!_hasProbe && !past) {
                    ShowProbe(probe);
                }
                _probeAgain = true;
                RequestProbe(past ? Color.clear : SkyAmbient.Evaluate(probe, Vector3.up));
                return;
            }
            ApplyProbe(probe, !Gradual);
        }

        SphericalHarmonicsL2 Project(Unity.Collections.NativeArray<float> data) {
            data.CopyTo(_probeData);
            return SkyAmbient.Project(_probeData);
        }

        // Takes a drawn probe: shown at once, or reached as the sky goes on.
        void ApplyProbe(SphericalHarmonicsL2 probe, bool atOnce) {
            float now = Time.realtimeSinceStartup;
            float since = now - _probeArrived;
            _probeArrived = now;
            _probeTo = probe;
            _probeShare = 1f;
            if (atOnce || !_hasProbe) {
                ShowProbe(probe);
                return;
            }
            _probeFrom = _probeShown;
            _probeShare = 0f;
            _probeSteps.Arrive(_ambientSky, since, _ambientInterval, now);
        }

        // A frame's step from one probe to the next: a probe drawn now and then would show as steps in the ambient light,
        // and in whatever exposes by it.
        void BlendProbe() {
            if (_probeShare >= 1f || !_hasProbe) {
                return;
            }
            float share = _probeSteps.Share(_ambientSky, Time.realtimeSinceStartup);
            // Not for less than can be seen, a thousandth or two of the light: setting it is work for whoever reads it.
            if (share < 1f && share - _probeShare < LeastShare) {
                return;
            }
            _probeShare = share;
            ShowProbe(_probeFrom * (1f - share) + _probeTo * share);
            UpdateGround(_ambientUp, _sunCloud, _moonCloud);
        }

        void ShowProbe(SphericalHarmonicsL2 probe) {
            _hasProbe = true;
            _probeShown = probe;
            _ambientUp = SkyAmbient.Evaluate(probe, Vector3.up);
            if (_ownsAmbient && _driveAmbient) {
                RenderSettings.ambientMode = AmbientMode.Custom;
                RenderSettings.ambientProbe = probe;
            }
        }

        /// <summary>
        /// Draws the ambient probe and applies it at once, waiting for the GPU: for tests and tools that need the ambient
        /// light of the sky right now. In normal running it arrives a few frames after the sky changes, without a stall.
        /// </summary>
        public void UpdateAmbientNow() {
            if (_luts == null) {
                return;
            }
            SyncAmbientOwnership();
            _probeSteps.Draw(_ambientSky);
            // One on its way is of an earlier sky.
            _discardPendingProbe = _probePending;
            // Twice: the ground's light is the first probe's.
            for (int pass = 0; pass < 2; pass++) {
                RenderProbe(pass == 0 ? Color.clear : _ambientUp);
                AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(_probeTexture, 0, TextureFormat.RGBAFloat);
                request.WaitForCompletion();
                if (request.hasError) {
                    return;
                }
                ApplyProbe(Project(request.GetData<float>()), true);
                UpdateGround(_ambientUp, _sunCloud, _moonCloud);
            }
        }
    }
}
