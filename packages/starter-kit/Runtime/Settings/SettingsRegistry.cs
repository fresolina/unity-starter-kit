using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// The settings a game exposes to the player. The <see cref="SettingsMenu"/> lists every
    /// registered setting, grouped by <see cref="Setting.Category"/> in registration order.
    /// </summary>
    /// <example>
    /// <code>
    /// public static class MyGameSettings {
    ///     [NoAutoStaticsCleanup]    // registered once: not to be reset on entering play mode
    ///     public static readonly BoolSetting HardcoreMode = SettingsRegistry.Register(
    ///         new BoolSetting("mygame.hardcore", "Hardcore mode", "Gameplay", false));
    /// }
    /// </code>
    /// </example>
    [AutoStaticsCleanup]
    public static partial class SettingsRegistry {
        // Kept: settings are registered by static initialisers, which do not run again.
        [NoAutoStaticsCleanup]
        static readonly List<Setting> s_settings = new();
        // Kept with the settings, whose values were read from this store.
        [NoAutoStaticsCleanup]
        static ISettingsStore s_store = new PlayerPrefsSettingsStore();
        [NoAutoStaticsCleanup]
        static bool s_dirty;

        public static IReadOnlyList<Setting> All => s_settings;

        /// <summary>
        /// Where values are kept. PlayerPrefs by default, which on WebGL is the browser's IndexedDB.
        /// Replacing the store reloads every registered setting from the new one.
        /// </summary>
        public static ISettingsStore Store {
            get => s_store;
            set {
                s_store = value ?? throw new ArgumentNullException(nameof(value));
                for (int i = 0; i < s_settings.Count; i++) s_settings[i].Reload();
            }
        }

        /// <summary>Raised after any registered setting changed.</summary>
        public static event Action<Setting> SettingChanged;

        /// <summary>
        /// Adds a setting. Registering a second setting with the same key replaces the first, so a
        /// static field re-initialised after a domain reload does not leave a stale copy listed.
        /// </summary>
        public static T Register<T>(T setting) where T : Setting {
            if (setting == null) throw new ArgumentNullException(nameof(setting));
            int existing = s_settings.FindIndex(s => s.Key == setting.Key);
            if (existing >= 0) {
                if (!ReferenceEquals(s_settings[existing], setting)) {
                    Debug.LogWarning($"[Settings] '{setting.Key}' registered twice; the newer one replaces the older.");
                }
                s_settings[existing] = setting;
            } else {
                s_settings.Add(setting);
            }
            return setting;
        }

        public static bool Unregister(Setting setting) => s_settings.Remove(setting);

        public static Setting Find(string key) => s_settings.Find(s => s.Key == key);

        /// <summary>Categories in the order their first setting was registered.</summary>
        public static List<string> GetCategories(bool visibleOnly = true) {
            var categories = new List<string>();
            GetCategories(categories, visibleOnly);
            return categories;
        }

        /// <summary>Adds the categories to <paramref name="result"/>, without allocating.</summary>
        public static void GetCategories(List<string> result, bool visibleOnly = true) {
            foreach (Setting setting in s_settings) {
                if (visibleOnly && !setting.IsVisible()) continue;
                if (!result.Contains(setting.Category)) result.Add(setting.Category);
            }
        }

        public static List<Setting> GetSettings(string category, bool visibleOnly = true) {
            var result = new List<Setting>();
            GetSettings(category, result, visibleOnly);
            return result;
        }

        /// <summary>Adds the settings in <paramref name="category"/> to <paramref name="result"/>, without allocating.</summary>
        public static void GetSettings(string category, List<Setting> result, bool visibleOnly = true) {
            foreach (Setting setting in s_settings) {
                if (setting.Category != category) continue;
                if (visibleOnly && !setting.IsVisible()) continue;
                result.Add(setting);
            }
        }

        /// <summary>Resets every setting, or only those in <paramref name="category"/>.</summary>
        public static void ResetToDefaults(string category = null) {
            // Copy: a Changed handler may register further settings.
            foreach (Setting setting in s_settings.ToArray()) {
                if (category == null || setting.Category == category) setting.ResetToDefault();
            }
            Save();
        }

        /// <summary>
        /// Writes pending changes to disk. Values are written to the store at once but flushed
        /// only here, so a dragged slider does not hit the disk every frame. The menu saves on
        /// close; quitting and losing focus also save.
        /// </summary>
        public static void Save() {
            if (!s_dirty) return;
            s_dirty = false;
            s_store.Flush();
        }

        internal static void MarkDirty() => s_dirty = true;

        internal static void RaiseSettingChanged(Setting setting) => SettingChanged?.Invoke(setting);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void HookSaveOnExit() {
            // Static state survives play mode when domain reload is disabled: unhook first.
            Application.quitting -= Save;
            Application.quitting += Save;
            Application.focusChanged -= OnFocusChanged;
            Application.focusChanged += OnFocusChanged;
        }

        // Mobile apps and browser tabs are often killed in the background without a quit event.
        static void OnFocusChanged(bool focused) {
            if (!focused) Save();
        }
    }
}
