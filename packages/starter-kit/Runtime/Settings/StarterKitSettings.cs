using Unity.Scripting.LifecycleManagement;
using UnityEngine;
#if STARTERKIT_URP
using UnityEngine.Rendering.Universal;
#endif

namespace Acurati.StarterKit {
    public enum VrLocomotion {
        Teleport,
        Smooth,
    }

    public enum VrTurnStyle {
        Snap,
        Smooth,
    }

    public enum Handedness {
        Left,
        Right,
    }

    /// <summary>
    /// The settings every game built on the kit gets: controls for each <see cref="PlayerMode"/>,
    /// graphics, and audio. Components of the kit read these; the global ones (quality, volume,
    /// fullscreen, ...) are applied here whenever they change.
    /// Games add their own settings with <see cref="SettingsRegistry.Register{T}"/>.
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class StarterKitSettings {
        public const string ControlsCategory = "Controls";
        public const string VrCategory = "VR";
        public const string GraphicsCategory = "Graphics";
        public const string AudioCategory = "Audio";
        public const string GameplayCategory = "Gameplay";
        public const string LanguageCategory = "Language";

        // Controls

        // The settings are kept: they stay registered, and their initialisers do not run again.
        [NoAutoStaticsCleanup]
        public static readonly EnumSetting<PlayerModePreference> ControlMode = SettingsRegistry.Register(
            new EnumSetting<PlayerModePreference>("starterkit.controlMode", "Control mode", ControlsCategory,
                PlayerModePreference.Auto, "Automatic", "Mouse and keyboard", "Point and click", "Virtual joystick", "VR") {
                Tooltip = "Automatic picks VR when a headset is running, the virtual joystick on touch devices, and mouse and keyboard otherwise. Only the modes this device can use are listed.",
                OptionAvailable = PlayerModeDetection.CanUse,
            });

        [NoAutoStaticsCleanup]
        public static readonly FloatSetting MouseSensitivity = SettingsRegistry.Register(
            new FloatSetting("starterkit.mouseSensitivity", "Mouse sensitivity", ControlsCategory, 0.1f, 0.01f, 0.5f, 0.01f) {
                Tooltip = "Degrees turned per pixel of mouse movement.",
                IsVisible = () => CurrentMode == PlayerMode.Desktop,
            });

        [NoAutoStaticsCleanup]
        public static readonly FloatSetting GamepadLookSpeed = SettingsRegistry.Register(
            new FloatSetting("starterkit.gamepadLookSpeed", "Gamepad look speed", ControlsCategory, 150f, 30f, 360f, 10f, "0°/s") {
                IsVisible = () => CurrentMode == PlayerMode.Desktop,
            });

        [NoAutoStaticsCleanup]
        public static readonly BoolSetting InvertY = SettingsRegistry.Register(
            new BoolSetting("starterkit.invertY", "Invert look up/down", ControlsCategory, false) {
                IsVisible = () => CurrentMode != PlayerMode.VR,
            });

        [NoAutoStaticsCleanup]
        public static readonly FloatSetting DragLookSpeed = SettingsRegistry.Register(
            new FloatSetting("starterkit.dragLookSpeed", "Drag look speed", ControlsCategory, 120f, 30f, 360f, 10f, "0°") {
                Tooltip = "Degrees turned by dragging across the full height of the screen.",
                IsVisible = () => CurrentMode.TapsActions(),
            });

        // VR

        [NoAutoStaticsCleanup]
        public static readonly EnumSetting<VrLocomotion> Locomotion = SettingsRegistry.Register(
            new EnumSetting<VrLocomotion>("starterkit.vr.locomotion", "Movement", VrCategory, VrLocomotion.Teleport) {
                Tooltip = "Teleport: push the thumbstick forward to aim, release to jump. Smooth: walk with the left thumbstick.",
                IsVisible = IsVr,
            });

        [NoAutoStaticsCleanup]
        public static readonly FloatSetting VrMoveSpeed = SettingsRegistry.Register(
            new FloatSetting("starterkit.vr.moveSpeed", "Walk speed", VrCategory, 1.5f, 0.5f, 3f, 0.1f, "0.0 m/s") {
                IsVisible = () => IsVr() && Locomotion.Value == VrLocomotion.Smooth,
            });

        [NoAutoStaticsCleanup]
        public static readonly EnumSetting<VrTurnStyle> TurnStyle = SettingsRegistry.Register(
            new EnumSetting<VrTurnStyle>("starterkit.vr.turnStyle", "Turning", VrCategory, VrTurnStyle.Snap) {
                IsVisible = IsVr,
            });

        [NoAutoStaticsCleanup]
        public static readonly FloatSetting SnapTurnAngle = SettingsRegistry.Register(
            new FloatSetting("starterkit.vr.snapTurnAngle", "Snap turn angle", VrCategory, 45f, 15f, 90f, 15f, "0°") {
                IsVisible = () => IsVr() && TurnStyle.Value == VrTurnStyle.Snap,
            });

        [NoAutoStaticsCleanup]
        public static readonly FloatSetting SmoothTurnSpeed = SettingsRegistry.Register(
            new FloatSetting("starterkit.vr.smoothTurnSpeed", "Turn speed", VrCategory, 90f, 30f, 360f, 10f, "0°/s") {
                IsVisible = () => IsVr() && TurnStyle.Value == VrTurnStyle.Smooth,
            });

        [NoAutoStaticsCleanup]
        public static readonly EnumSetting<Handedness> DominantHand = SettingsRegistry.Register(
            new EnumSetting<Handedness>("starterkit.vr.dominantHand", "Pointing hand", VrCategory, Handedness.Right) {
                Tooltip = "The hand that points at menus.",
                IsVisible = IsVr,
            });

        // Graphics

        [NoAutoStaticsCleanup]
        public static readonly ChoiceSetting Quality = SettingsRegistry.Register(
            new ChoiceSetting("starterkit.quality", "Quality", GraphicsCategory,
                FirstQuality(PlayerModeDetection.IsPhoneBrowser(), QualitySettings.GetQualityLevel(), QualitySettings.names), () => QualitySettings.names));

        [NoAutoStaticsCleanup]
        public static readonly FloatSetting RenderScale = SettingsRegistry.Register(
            new FloatSetting("starterkit.renderScale", "Resolution scale", GraphicsCategory, 1f, 0.5f, 1.5f, 0.05f, "0%") {
                Tooltip = "Renders fewer or more pixels than the screen has. Lower it for speed on phones and headsets.",
                IsVisible = () => s_canScaleRendering,
            });

        [NoAutoStaticsCleanup]
        public static readonly BoolSetting Fullscreen = SettingsRegistry.Register(
            new BoolSetting("starterkit.fullscreen", "Fullscreen", GraphicsCategory, Screen.fullScreen) {
                IsVisible = () => !Application.isMobilePlatform && CurrentMode != PlayerMode.VR,
            });

        [NoAutoStaticsCleanup]
        public static readonly BoolSetting VSync = SettingsRegistry.Register(
            new BoolSetting("starterkit.vsync", "V-sync", GraphicsCategory, QualitySettings.vSyncCount > 0) {
                // Browsers, phones and headsets pace frames themselves.
                IsVisible = () => Application.platform is RuntimePlatform.WindowsPlayer or RuntimePlatform.OSXPlayer
                    or RuntimePlatform.LinuxPlayer or RuntimePlatform.WindowsEditor or RuntimePlatform.OSXEditor
                    or RuntimePlatform.LinuxEditor && CurrentMode != PlayerMode.VR,
            });

        [NoAutoStaticsCleanup]
        public static readonly FloatSetting FieldOfView = SettingsRegistry.Register(
            new FloatSetting("starterkit.fieldOfView", "Field of view", GraphicsCategory, 70f, 50f, 110f, 1f, "0°") {
                Tooltip = "Vertical field of view of the flat-screen camera.",
                IsVisible = () => CurrentMode != PlayerMode.VR,
            });

        // Gameplay

        [NoAutoStaticsCleanup]
        public static readonly BoolSetting ShowUnavailableActions = SettingsRegistry.Register(
            new BoolSetting("starterkit.showUnavailableActions", "Show actions you cannot do yet", GameplayCategory, true) {
                Tooltip = "List an action even when something it needs is missing; choosing it says what. Off: only actions that will work are listed.",
            });

        // Audio

        [NoAutoStaticsCleanup]
        public static readonly FloatSetting MasterVolume = SettingsRegistry.Register(
            new FloatSetting("starterkit.masterVolume", "Volume", AudioCategory, 1f, 0f, 1f, 0.05f, "0%"));

        [NoAutoStaticsCleanup]
        public static readonly FloatSetting VoiceVolume = SettingsRegistry.Register(
            new FloatSetting("starterkit.voiceVolume", "Voice volume", AudioCategory, 1f, 0f, 1f, 0.05f, "0%") {
                Tooltip = "How loud characters speak, relative to the volume.",
            });

        // Language

        [NoAutoStaticsCleanup]
        public static readonly LanguageSetting TextLanguage = SettingsRegistry.Register(
            new LanguageSetting("starterkit.language", "Language", LanguageCategory) {
                Tooltip = "The language of all text.",
            });

        [NoAutoStaticsCleanup]
        public static readonly LanguageSetting VoiceLanguage = SettingsRegistry.Register(
            new LanguageSetting("starterkit.voiceLanguage", "Voice language", LanguageCategory, "Same as text", voice: true) {
                Tooltip = "The language characters speak in, when it differs from the text.",
                IsVisible = AnyVoice,
            });

        [NoAutoStaticsCleanup]
        public static readonly BoolSetting Subtitles = SettingsRegistry.Register(
            new BoolSetting("starterkit.subtitles", "Subtitles", LanguageCategory, true) {
                Tooltip = "Show what characters say. Lines without recorded voice are always shown.",
            });

        [NoAutoStaticsCleanup]
        public static readonly FloatSetting SubtitleSize = SettingsRegistry.Register(
            new FloatSetting("starterkit.subtitleSize", "Subtitle size", LanguageCategory, 1f, 0.75f, 1.5f, 0.05f, "0%"));

        static bool AnyVoice() {
            foreach (LanguageInfo language in Localization.Languages) {
                if (Localization.HasVoice(language.Code)) return true;
            }
            return false;
        }

        static bool s_canScaleRendering;
        static bool s_initialized;

        /// <summary>
        /// The mode of the active <see cref="PlayerRigSwitcher"/>, or the detected mode when there is
        /// none. Used to show only the settings that matter right now.
        /// </summary>
        public static PlayerMode CurrentMode =>
            PlayerRigSwitcher.Instance != null ? PlayerRigSwitcher.Instance.Mode : PlayerModeDetection.Detect(ControlMode.Value);

        static bool IsVr() => CurrentMode == PlayerMode.VR;

        /// <summary>
        /// Registers the built-in settings and applies the global ones. Safe to call repeatedly; the
        /// kit's own components call it, so a game only needs to when it uses none of them.
        /// </summary>
        public static void Initialize() {
            if (s_initialized) return;
            s_initialized = true;

            // Unhook first: with domain reload disabled, statics outlive a play session.
            Quality.Changed -= ApplyQuality;
            Quality.Changed += ApplyQuality;
            RenderScale.Changed -= ApplyRenderScale;
            RenderScale.Changed += ApplyRenderScale;
            Fullscreen.Changed -= ApplyFullscreen;
            Fullscreen.Changed += ApplyFullscreen;
            VSync.Changed -= ApplyVSync;
            VSync.Changed += ApplyVSync;
            MasterVolume.Changed -= ApplyVolume;
            MasterVolume.Changed += ApplyVolume;

            ApplyQuality(null);
            ApplyFullscreen(null);
            ApplyVolume(null);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void RestoreRenderScale() {
            RenderScaleRestore.Reset();
        }

        /// <summary>
        /// The quality level a player starts on and gets back with the defaults. Unity has one for the web on every device, a computer's as a
        /// rule, which is too much for a phone: in the browser of a phone or a tablet it is the level named "Mobile", when the project has one.
        /// </summary>
        internal static int FirstQuality(bool phoneBrowser, int platformLevel, string[] names) {
            int mobile = phoneBrowser ? System.Array.IndexOf(names, "Mobile") : -1;
            return mobile >= 0 ? mobile : platformLevel;
        }

        static void ApplyQuality(Setting _) {
            if (QualitySettings.GetQualityLevel() != Quality.Value) {
                QualitySettings.SetQualityLevel(Quality.Value, applyExpensiveChanges: true);
            }
            // A quality level carries its own v-sync and, under URP, its own pipeline asset.
            ApplyVSync(null);
            ApplyRenderScale(null);
        }

        static void ApplyFullscreen(Setting _) {
            if (Application.isMobilePlatform) return;
            if (Screen.fullScreen != Fullscreen.Value) Screen.fullScreen = Fullscreen.Value;
        }

        static void ApplyVSync(Setting _) {
            if (!VSync.IsVisible()) return;
            QualitySettings.vSyncCount = VSync.Value ? 1 : 0;
        }

        static void ApplyVolume(Setting _) => AudioListener.volume = MasterVolume.Value;

        static void ApplyRenderScale(Setting _) {
#if STARTERKIT_URP
            // The quality level's pipeline asset wins over the default one. URP also applies the
            // scale to the eye textures in XR.
            var pipeline = QualitySettings.renderPipeline != null
                ? QualitySettings.renderPipeline
                : UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline;
            if (pipeline is UniversalRenderPipelineAsset asset) {
                s_canScaleRendering = true;
                RenderScaleRestore.Remember(asset);
                asset.renderScale = RenderScale.Value;
                return;
            }
#endif
            s_canScaleRendering = false;
        }

        /// <summary>
        /// Setting a property on a pipeline asset in the Editor changes the asset on disk. Put back
        /// what it was when play mode ends so that trying a setting never shows up in version control.
        /// The original values are kept in <c>SessionState</c>, not a static: a script recompile
        /// during play clears statics, and the scale would then stay changed and be saved.
        /// </summary>
        static class RenderScaleRestore {
#if STARTERKIT_URP && UNITY_EDITOR
            const string AssetsKey = "Acurati.StarterKit.RenderScaleRestore.Assets";
            const string ValuePrefix = "Acurati.StarterKit.RenderScaleRestore:";

            [UnityEditor.InitializeOnLoadMethod]
            static void Hook() {
                UnityEditor.EditorApplication.playModeStateChanged += state => {
                    if (state == UnityEditor.PlayModeStateChange.EnteredEditMode) Restore();
                };
                // Also after a recompile or an Editor restart outside play mode, in case play ended
                // while no restore was hooked.
                if (!UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode) {
                    UnityEditor.EditorApplication.delayCall += Restore;
                }
            }

            public static void Remember(UniversalRenderPipelineAsset asset) {
                string path = UnityEditor.AssetDatabase.GetAssetPath(asset);
                if (string.IsNullOrEmpty(path)) return;
                string paths = UnityEditor.SessionState.GetString(AssetsKey, "");
                if (System.Array.IndexOf(paths.Split('\n'), path) >= 0) return;
                UnityEditor.SessionState.SetFloat(ValuePrefix + path, asset.renderScale);
                UnityEditor.SessionState.SetString(AssetsKey, paths.Length == 0 ? path : paths + "\n" + path);
            }

            public static void Reset() {
                Restore();
            }

            static void Restore() {
                string paths = UnityEditor.SessionState.GetString(AssetsKey, "");
                if (paths.Length == 0) return;
                foreach (string path in paths.Split('\n')) {
                    var asset = UnityEditor.AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(path);
                    float original = UnityEditor.SessionState.GetFloat(ValuePrefix + path, float.NaN);
                    if (asset != null && !float.IsNaN(original)) asset.renderScale = original;
                    UnityEditor.SessionState.EraseFloat(ValuePrefix + path);
                }
                UnityEditor.SessionState.EraseString(AssetsKey);
            }
#else
#if STARTERKIT_URP
            public static void Remember(UniversalRenderPipelineAsset asset) { }
#endif
            public static void Reset() { }
#endif
        }
    }
}
