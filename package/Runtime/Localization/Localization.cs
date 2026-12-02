using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>How far a text is translated into a language.</summary>
    public enum TranslationState {
        /// <summary>The language is English, the language every text is written in.</summary>
        Source,
        /// <summary>Translated from the English the text has now.</summary>
        Translated,
        /// <summary>Translated, but from English that has changed since; English is shown until it is fixed.</summary>
        Outdated,
        /// <summary>Not translated; English is shown.</summary>
        Missing,
    }

    /// <summary>
    /// The player's language and the translations of every <see cref="LocalizedText"/>. Every text is
    /// written in English; the translations come from the string tables (CSV files) of the game's
    /// <see cref="LocalizationSettings"/>, over the kit's own. The language is the player's
    /// <see cref="StarterKitSettings.TextLanguage"/> setting; <see cref="Changed"/> tells the UI to
    /// show the new one.
    /// </summary>
    public static class Localization {
        /// <summary>The language every text is written in.</summary>
        public const string SourceLanguage = "en";

        static LocalizationSettings s_override;
        static LocalizationSettings s_game;
        static LocalizationSettings s_kit;
        static bool s_loaded;
        static bool s_indexed;
        static string s_current;
        static string s_editorLanguage;
        static readonly List<LanguageInfo> s_languages = new();
        // Per language, its tables with the game's first, so the game's translation wins.
        static readonly Dictionary<string, List<StringTable>> s_tables = new(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, List<VoiceBank>> s_voice = new(StringComparer.OrdinalIgnoreCase);
        static bool s_hooked;
        static readonly List<LocalizationSettings> s_extra = new();

        /// <summary>Raised when the language changes, or the voice language does.</summary>
        public static event Action Changed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() {
            s_override = null;
            s_loaded = false;
            s_indexed = false;
            s_current = null;
            s_hooked = false;
            s_extra.Clear();
            Changed = null;
        }

        /// <summary>The settings in use: the game's, or the kit's when the game has none.</summary>
        public static LocalizationSettings Settings {
            get {
                Load();
                return s_override != null ? s_override : s_game != null ? s_game : s_kit;
            }
        }

        /// <summary>
        /// Uses <paramref name="settings"/> instead of the ones in Resources, for a game that keeps its
        /// settings elsewhere, and for tests. Null goes back to Resources.
        /// </summary>
        public static void Use(LocalizationSettings settings) {
            s_override = settings;
            s_indexed = false;
            s_current = null;
            Changed?.Invoke();
        }

        /// <summary>
        /// Adds the tables and voice banks of <paramref name="extra"/> under the game's, until
        /// <see cref="Remove"/>: a level's own lines, a sample's. Its languages are not offered; the
        /// game's settings decide those. <see cref="LocalizationSource"/> does this for a scene.
        /// </summary>
        public static void Add(LocalizationSettings extra) {
            if (extra == null || s_extra.Contains(extra)) return;
            s_extra.Add(extra);
            s_indexed = false;
            Changed?.Invoke();
        }

        public static void Remove(LocalizationSettings extra) {
            if (!s_extra.Remove(extra)) return;
            s_indexed = false;
            Changed?.Invoke();
        }

        /// <summary>The settings added with <see cref="Add"/>.</summary>
        public static IReadOnlyList<LocalizationSettings> Added => s_extra;

        /// <summary>The languages offered, English first.</summary>
        public static IReadOnlyList<LanguageInfo> Languages {
            get {
                Index();
                return s_languages;
            }
        }

        /// <summary>The language offered under <paramref name="code"/>, or null.</summary>
        public static LanguageInfo Find(string code) {
            if (string.IsNullOrEmpty(code)) return null;
            foreach (LanguageInfo language in Languages) {
                if (string.Equals(language.Code, code, StringComparison.OrdinalIgnoreCase)) return language;
            }
            return null;
        }

        /// <summary>
        /// The language texts are shown in, by code. Setting it sets the player's
        /// <see cref="StarterKitSettings.TextLanguage"/>, which is saved.
        /// </summary>
        public static string Current {
            get {
                Hook();
#if UNITY_EDITOR
                if (!Application.isPlaying && !string.IsNullOrEmpty(s_editorLanguage)) return s_editorLanguage;
#endif
                return s_current ??= Resolve(StarterKitSettings.TextLanguage.Value);
            }
            set {
                Hook();
                StarterKitSettings.TextLanguage.Value = value ?? string.Empty;
            }
        }

        /// <summary>The current language's details: its name, reading time and fonts.</summary>
        public static LanguageInfo CurrentInfo => Find(Current) ?? Languages[0];

        /// <summary>The language voice is played in: the player's voice language, or the text language.</summary>
        public static string VoiceLanguage {
            get {
                string voice = StarterKitSettings.VoiceLanguage.Value;
                return string.IsNullOrEmpty(voice) || Find(voice) == null ? Current : Find(voice).Code;
            }
        }

        /// <summary>
        /// The language a player who has not chosen gets: the settings' default, else the system's
        /// language when offered, else English.
        /// </summary>
        public static string DefaultLanguage {
            get {
                LocalizationSettings settings = Settings;
                LanguageInfo language = settings != null ? Find(settings.DefaultLanguage) : null;
                if (language != null) return language.Code;
                foreach (LanguageInfo offered in Languages) {
                    if (offered.SystemLanguage != SystemLanguage.Unknown && offered.SystemLanguage == Application.systemLanguage) return offered.Code;
                }
                return SourceLanguage;
            }
        }

#if UNITY_EDITOR
        /// <summary>
        /// The language the Editor shows outside play mode, in previews and the Inspector; empty for
        /// the player's setting. Editor only.
        /// </summary>
        public static string EditorLanguage {
            get => s_editorLanguage;
            set {
                if (s_editorLanguage == value) return;
                s_editorLanguage = value;
                Changed?.Invoke();
            }
        }
#endif

        /// <summary><paramref name="code"/> if offered, else the default language.</summary>
        static string Resolve(string code) => Find(code)?.Code ?? DefaultLanguage;

        static void Hook() {
            if (s_hooked) return;
            s_hooked = true;
            StarterKitSettings.TextLanguage.Changed -= OnTextLanguageChanged;
            StarterKitSettings.TextLanguage.Changed += OnTextLanguageChanged;
            StarterKitSettings.VoiceLanguage.Changed -= OnVoiceLanguageChanged;
            StarterKitSettings.VoiceLanguage.Changed += OnVoiceLanguageChanged;
        }

        static void OnTextLanguageChanged(Setting _) {
            string language = Resolve(StarterKitSettings.TextLanguage.Value);
            if (language == s_current) return;
            s_current = language;
            Changed?.Invoke();
        }

        static void OnVoiceLanguageChanged(Setting _) => Changed?.Invoke();

        // Lookup

        /// <summary>The text with id <paramref name="id"/> and English <paramref name="source"/> in the current language.</summary>
        public static string Get(string id, string source) => Get(id, source, Current);

        /// <summary>
        /// The text in <paramref name="language"/>: its translation when there is one made from this
        /// English, otherwise the English.
        /// </summary>
        public static string Get(string id, string source, string language) {
            if (string.IsNullOrEmpty(source) || IsSource(language)) return source ?? string.Empty;
            string key = string.IsNullOrEmpty(id) ? source : id;
            if (!TryGetEntry(key, language, out StringTable.Entry entry) || string.IsNullOrEmpty(entry.Text)) return source;
            return IsCurrent(entry, source) ? entry.Text : source;
        }

        /// <summary>How far the text is translated into <paramref name="language"/>.</summary>
        public static TranslationState GetState(string id, string source, string language) {
            if (IsSource(language)) return TranslationState.Source;
            string key = string.IsNullOrEmpty(id) ? source : id;
            if (!TryGetEntry(key, language, out StringTable.Entry entry) || string.IsNullOrEmpty(entry.Text)) return TranslationState.Missing;
            return IsCurrent(entry, source) ? TranslationState.Translated : TranslationState.Outdated;
        }

        public static TranslationState GetState(LocalizedText text, string language) =>
            text == null ? TranslationState.Missing : GetState(text.Id, text.Source, language);

        /// <summary>The translation of <paramref name="key"/> in <paramref name="language"/>, from the game's tables first.</summary>
        public static bool TryGetEntry(string key, string language, out StringTable.Entry entry) {
            entry = null;
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(language)) return false;
            Index();
            if (!s_tables.TryGetValue(language, out List<StringTable> tables)) return false;
            foreach (StringTable table in tables) {
                if (table != null && table.TryGet(key, out entry)) return true;
            }
            return false;
        }

        // An entry without its English recorded (typed straight into the table) counts as current.
        static bool IsCurrent(StringTable.Entry entry, string source) =>
            string.IsNullOrEmpty(entry.Source) || Normalize(entry.Source) == Normalize(source);

        /// <summary>Line endings differ between a CSV from a spreadsheet and the Inspector.</summary>
        static string Normalize(string text) => text?.Replace("\r\n", "\n").Trim();

        public static bool IsSource(string language) =>
            string.IsNullOrEmpty(language) || string.Equals(language, SourceLanguage, StringComparison.OrdinalIgnoreCase);

        /// <summary>A code string in the current language, looked up by its English: <c>Localization.Tr("Volume")</c>.</summary>
        public static string Tr(string source) => Get(null, source);

        /// <summary>A code string with <c>{0}</c>... filled in: <c>Localization.Tr("Pick up {0}", item)</c>.</summary>
        public static string Tr(string source, params object[] args) => Format(Get(null, source), args);

        /// <summary><see cref="string.Format(string, object[])"/> that shows a broken translation as it is instead of throwing.</summary>
        public static string Format(string format, params object[] args) {
            if (string.IsNullOrEmpty(format) || args == null || args.Length == 0) return format ?? string.Empty;
            try {
                return string.Format(format, args);
            } catch (FormatException) {
                Debug.LogWarning($"[Localization] Text has placeholders that do not fit: \"{format}\"");
                return format;
            }
        }

        // Voice

        /// <summary>The recorded voice of <paramref name="key"/> in <paramref name="language"/>, or null.</summary>
        public static AudioClip GetVoice(string key, string language) {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(language)) return null;
            Index();
            if (!s_voice.TryGetValue(language, out List<VoiceBank> banks)) return null;
            foreach (VoiceBank bank in banks) {
                if (bank != null && bank.TryGet(key, out AudioClip clip)) return clip;
            }
            return null;
        }

        /// <summary>Whether any voice is recorded in <paramref name="language"/>.</summary>
        public static bool HasVoice(string language) {
            Index();
            return !string.IsNullOrEmpty(language) && s_voice.TryGetValue(language, out List<VoiceBank> banks) && banks.Count > 0;
        }

        // Loading

        /// <summary>Tables or settings were edited: look them up again.</summary>
        internal static void NotifyTablesChanged() {
            s_indexed = false;
            StringTable.ClearCache();
        }

        static void Load() {
            if (s_loaded) return;
            s_loaded = true;
            s_game = Resources.Load<LocalizationSettings>(LocalizationSettings.GameResource);
            s_kit = Resources.Load<LocalizationSettings>(LocalizationSettings.KitResource);
        }

        static void Index() {
            if (s_indexed) return;
            s_indexed = true;
            Load();
            s_languages.Clear();
            s_tables.Clear();
            s_voice.Clear();

            LocalizationSettings settings = s_override != null ? s_override : s_game != null ? s_game : s_kit;
            // The game's first, then the kit's under them.
            if (settings != null) AddSources(settings);
            foreach (LocalizationSettings extra in s_extra) {
                if (extra != null && extra != settings) AddSources(extra);
            }
            if (s_kit != null && s_kit != settings) AddSources(s_kit);

            if (settings != null) {
                foreach (LanguageInfo language in settings.Languages) AddLanguage(language);
            }
            if (s_languages.Count == 0 || !IsSource(s_languages[0].Code)) {
                LanguageInfo english = s_languages.Find(l => IsSource(l.Code)) ?? new LanguageInfo(SourceLanguage, "English", SystemLanguage.English);
                s_languages.Remove(english);
                s_languages.Insert(0, english);
            }
            // Reading the settings loads their tables, and in the Editor a table's OnValidate on load
            // marks the index stale. Nothing changed, so keep it: a stale mark would rebuild
            // s_languages under a caller still looping over it.
            s_indexed = true;
        }

        static void AddLanguage(LanguageInfo language) {
            if (language == null || string.IsNullOrEmpty(language.Code)) return;
            if (s_languages.Exists(l => string.Equals(l.Code, language.Code, StringComparison.OrdinalIgnoreCase))) return;
            s_languages.Add(language);
        }

        static void AddSources(LocalizationSettings settings) {
            foreach (TextAsset file in settings.Tables) {
                StringTable table = StringTable.Of(file);
                if (table == null || string.IsNullOrEmpty(table.Language)) continue;
                if (!s_tables.TryGetValue(table.Language, out List<StringTable> list)) s_tables[table.Language] = list = new List<StringTable>();
                if (!list.Contains(table)) list.Add(table);
            }
            foreach (VoiceBank bank in settings.VoiceBanks) {
                if (bank == null || string.IsNullOrEmpty(bank.Language)) continue;
                if (!s_voice.TryGetValue(bank.Language, out List<VoiceBank> list)) s_voice[bank.Language] = list = new List<VoiceBank>();
                if (!list.Contains(bank)) list.Add(bank);
            }
        }
    }
}
