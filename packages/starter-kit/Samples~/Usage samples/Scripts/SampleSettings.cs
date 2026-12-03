using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Acurati.StarterKit.Samples {
    /// <summary>
    /// A game's own settings: registered once, they appear under their category in the settings
    /// menu next to the kit's built-in ones, and are saved with them.
    /// </summary>
    public static class SampleSettings {
        public const string Category = StarterKitSettings.GameplayCategory;

        // The settings are kept: they stay registered, and their initialisers do not run again.
        [NoAutoStaticsCleanup]
        public static readonly BoolSetting HardcoreMode = SettingsRegistry.Register(
            new BoolSetting("sample.hardcore", "Hardcore mode", Category, false) {
                Tooltip = "An example of a game's own setting: listed and saved like the kit's, but nothing in the sample reads it.",
            });

        // The kit's skins, as UiTheme assets in Resources/Acurati.StarterKit/Skins. Null: the default look.
        static readonly string[] s_skins = { null, "FantasyTheme", "DetectiveTheme" };

        /// <summary>
        /// Previews the kit's UI skins. A game would usually pick its skin once, by assigning a
        /// UiTheme or setting UiTheme.Current, rather than offer it as a setting.
        /// </summary>
        [NoAutoStaticsCleanup]
        public static readonly ChoiceSetting InterfaceSkin = SettingsRegistry.Register(
            new ChoiceSetting("sample.interfaceSkin", "Interface skin", StarterKitSettings.GraphicsCategory, 0,
                "Default", "Fantasy", "London detective") {
                Tooltip = "The look of the HUD and this menu: the kit's UiTheme skins, switched live through UiTheme.Current.",
            });

        /// <summary>
        /// First or third person on flat screens. A game would usually pick one for the player, on
        /// the Flat Player Rig's View, rather than offer it as a setting.
        /// </summary>
        [NoAutoStaticsCleanup]
        public static readonly EnumSetting<FlatCameraView> CameraView = SettingsRegistry.Register(
            new EnumSetting<FlatCameraView>("sample.cameraView", "Camera view", StarterKitSettings.ControlsCategory, FlatCameraView.FirstPerson) {
                Tooltip = "First person aims at the screen centre; third person shows the body and reaches what is in front of it.",
                IsVisible = () => StarterKitSettings.CurrentMode != PlayerMode.VR,
            });

        /// <summary>
        /// Registers the settings before the first scene loads, so the menu lists them even if no
        /// code has read them yet. Reading a field is what runs the static initialisers.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Register() {
            _ = HardcoreMode;
            InterfaceSkin.Changed -= ApplySkin;
            InterfaceSkin.Changed += ApplySkin;
            ApplySkin(InterfaceSkin);
            CameraView.Changed -= ApplyCameraView;
            CameraView.Changed += ApplyCameraView;
            SceneManager.sceneLoaded -= ApplyCameraView;
            SceneManager.sceneLoaded += ApplyCameraView;
        }

        static void ApplyCameraView(Scene scene, LoadSceneMode mode) => ApplyCameraView(CameraView);

        static void ApplyCameraView(Setting _) {
            foreach (FlatPlayerRig rig in Object.FindObjectsByType<FlatPlayerRig>(FindObjectsInactive.Include)) rig.View = CameraView.Value;
        }

        static void ApplySkin(Setting _) {
            string skin = s_skins[Mathf.Clamp(InterfaceSkin.Value, 0, s_skins.Length - 1)];
            UiTheme.Current = skin == null ? null : Resources.Load<UiTheme>("Acurati.StarterKit/Skins/" + skin);
        }
    }
}
