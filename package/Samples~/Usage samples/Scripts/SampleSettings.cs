namespace Lotec.StarterKit.Samples {
    /// <summary>
    /// A game's own settings: registered once, they appear under their category in the settings
    /// menu next to the kit's built-in ones, and are saved with them.
    /// </summary>
    public static class SampleSettings {
        public const string Category = StarterKitSettings.GameplayCategory;

        public static readonly BoolSetting HardcoreMode = SettingsRegistry.Register(
            new BoolSetting("sample.hardcore", "Hardcore mode", Category, false) {
                Tooltip = "An example of a game's own setting: listed and saved like the kit's, but nothing in the sample reads it.",
            });

        /// <summary>
        /// Registers the settings before the first scene loads, so the menu lists them even if no
        /// code has read them yet. Reading a field is what runs the static initialisers.
        /// </summary>
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Register() => _ = HardcoreMode;
    }
}
