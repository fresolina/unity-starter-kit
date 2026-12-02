using System.Collections.Generic;

namespace Acurati.StarterKit {
    /// <summary>
    /// A language picked from the ones the game offers (<see cref="Localization.Languages"/>), stored
    /// by its code so adding a language keeps what players picked. The empty value is the automatic
    /// choice: the game's default language for the text language, the text's language for voice.
    /// </summary>
    public class LanguageSetting : Setting<string>, IChoiceSetting {
        readonly string _automaticLabel;
        readonly bool _voice;
        readonly List<string> _codes = new();
        readonly List<string> _labels = new();

        /// <param name="automaticLabel">Lists the automatic choice under this name; null for no such option (the text language, which always has a language).</param>
        /// <param name="voice">Offers only the languages with recorded voice.</param>
        public LanguageSetting(string key, string label, string category, string automaticLabel = null, bool voice = false)
            : base(key, label, category, string.Empty) {
            _automaticLabel = automaticLabel;
            _voice = voice;
        }

        public string[] Options {
            get {
                Collect();
                return _labels.ToArray();
            }
        }

        public bool IsOptionAvailable(int index) => true;

        public int Index {
            get {
                Collect();
                string value = Value;
                if (_automaticLabel == null && string.IsNullOrEmpty(value)) value = Localization.DefaultLanguage;
                int index = _codes.FindIndex(c => string.Equals(c, value, System.StringComparison.OrdinalIgnoreCase));
                return index >= 0 ? index : 0;
            }
            set {
                Collect();
                if (value >= 0 && value < _codes.Count) Value = _codes[value];
            }
        }

        protected override string Format(string value) {
            if (string.IsNullOrEmpty(value)) {
                return _automaticLabel != null ? Localization.Tr(_automaticLabel) : Localization.Find(Localization.DefaultLanguage)?.DisplayName;
            }
            return Localization.Find(value)?.DisplayName ?? value;
        }

        protected override string Read(ISettingsStore store, string key, string fallback) => store.GetString(key, fallback);
        protected override void Write(ISettingsStore store, string key, string value) => store.SetString(key, value ?? string.Empty);

        /// <summary>The automatic choice first, when offered, then each language (with voice, for the voice setting) by its own name.</summary>
        void Collect() {
            _codes.Clear();
            _labels.Clear();
            if (_automaticLabel != null) {
                _codes.Add(string.Empty);
                _labels.Add(Localization.Tr(_automaticLabel));
            }
            foreach (LanguageInfo language in Localization.Languages) {
                if (_voice && !Localization.HasVoice(language.Code)) continue;
                _codes.Add(language.Code);
                _labels.Add(language.DisplayName);
            }
        }
    }
}
