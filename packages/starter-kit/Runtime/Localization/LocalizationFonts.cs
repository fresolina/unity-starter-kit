using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

namespace Acurati.StarterKit {
    /// <summary>
    /// Fonts for letters a panel's own font lacks, such as Chinese characters in a Latin skin. The
    /// kit's panels share one text settings whose fallback fonts follow the current language: its
    /// bundled <see cref="LanguageInfo.Fonts"/>, or else the first of its
    /// <see cref="LanguageInfo.SystemFonts"/> the system has. A game's own panels get the same with
    /// <see cref="Apply"/>.
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class LocalizationFonts {
        // Kept: panels hold on to these text settings, and a reset would not destroy them or the fonts made below.
        [NoAutoStaticsCleanup]
        static PanelTextSettings s_textSettings;
        [NoAutoStaticsCleanup]
        static readonly Dictionary<Font, FontAsset> s_fromFonts = new();
        [NoAutoStaticsCleanup]
        static readonly Dictionary<string, FontAsset> s_fromSystem = new();
        static string s_appliedLanguage;
        static HashSet<string> s_installed;

        /// <summary>The text settings the kit's panels use, with the current language's fallback fonts.</summary>
        public static PanelTextSettings TextSettings {
            get {
                if (s_textSettings == null) {
                    s_textSettings = ScriptableObject.CreateInstance<PanelTextSettings>();
                    s_textSettings.name = "Acurati Starter Kit Text Settings";
                    s_textSettings.hideFlags = HideFlags.DontSave;
                    s_textSettings.fallbackFontAssets = new List<FontAsset>();
                    s_appliedLanguage = null;
                }
                Localization.Changed -= Refresh;
                Localization.Changed += Refresh;
                Refresh();
                return s_textSettings;
            }
        }

        /// <summary>
        /// Gives <paramref name="panel"/> the kit's text settings unless it has its own, so its text
        /// falls back to the current language's fonts.
        /// </summary>
        public static void Apply(PanelSettings panel) {
            if (panel != null && panel.textSettings == null) panel.textSettings = TextSettings;
        }

        static void Refresh() {
            if (s_textSettings == null) return;
            string language = Localization.Current;
            if (language == s_appliedLanguage) return;
            s_appliedLanguage = language;

            List<FontAsset> fallbacks = s_textSettings.fallbackFontAssets;
            fallbacks.Clear();
            LanguageInfo info = Localization.Find(language);
            if (info == null) return;
            foreach (Font font in info.Fonts) {
                if (font == null) continue;
                if (!s_fromFonts.TryGetValue(font, out FontAsset asset) || asset == null) {
                    asset = FontAsset.CreateFontAsset(font);
                    if (asset != null) asset.hideFlags = HideFlags.DontSave;
                    s_fromFonts[font] = asset;
                }
                if (asset != null) fallbacks.Add(asset);
            }
            if (fallbacks.Count > 0) return;
            foreach (string family in info.SystemFonts) {
                FontAsset asset = FromSystem(family);
                if (asset == null) continue;
                fallbacks.Add(asset);
                return;
            }
        }

        static FontAsset FromSystem(string family) {
            if (string.IsNullOrEmpty(family)) return null;
            if (s_fromSystem.TryGetValue(family, out FontAsset asset)) return asset;
            s_installed ??= new HashSet<string>(Font.GetOSInstalledFontNames());
            if (s_installed.Contains(family)) {
                asset = FontAsset.CreateFontAsset(family, "Regular", 90);
                if (asset != null) asset.hideFlags = HideFlags.DontSave;
            }
            s_fromSystem[family] = asset;
            return asset;
        }
    }
}
