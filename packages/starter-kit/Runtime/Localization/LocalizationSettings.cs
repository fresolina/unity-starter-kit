using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>A language a game is offered in.</summary>
    [Serializable]
    public class LanguageInfo {
        [Tooltip("A language code: en, sv, zh-Hans. Tables and voice banks name their language by it.")]
        public string Code;
        [Tooltip("The name in the menu, in the language itself: Svenska, 简体中文.")]
        public string NativeName;
        [Tooltip("How long a line takes to read, relative to English, for lines without voice. Chinese packs far more into each character: about 3.")]
        [Min(0.1f)] public float ReadingTime = 1f;
        [Tooltip("Fonts for letters the UI's own font lacks, such as Chinese characters. Bundle one for web builds, which have no system fonts.")]
        public List<Font> Fonts = new();
        [Tooltip("Fonts installed on the player's system to fall back on when none of Fonts is bundled, tried in order.")]
        public List<string> SystemFonts = new();
        [Tooltip("The system language that picks this one when the player has not chosen.")]
        public SystemLanguage SystemLanguage = SystemLanguage.Unknown;

        public LanguageInfo() { }

        public LanguageInfo(string code, string nativeName, SystemLanguage systemLanguage = SystemLanguage.Unknown) {
            Code = code;
            NativeName = nativeName;
            SystemLanguage = systemLanguage;
        }

        public string DisplayName => string.IsNullOrEmpty(NativeName) ? Code : NativeName;
    }

    /// <summary>
    /// The languages a game is offered in, with their translations and voice. The game's own goes in
    /// a Resources folder as <c>LocalizationSettings</c> (Assets/Resources/LocalizationSettings.asset);
    /// without one the kit's own is used, with English, Swedish and Chinese. The kit's tables are
    /// always loaded under the game's, so the kit's own menus and prompts are translated in every
    /// language it ships, and a game's table can change any of them.
    /// Create one with Assets > Create > Acurati Starter Kit > Localization > Localization Settings.
    /// </summary>
    [CreateAssetMenu(menuName = "Acurati Starter Kit/Localization/Localization Settings", fileName = "LocalizationSettings")]
    public class LocalizationSettings : ScriptableObject {
        /// <summary>The resource a game's settings are loaded from.</summary>
        public const string GameResource = "LocalizationSettings";
        /// <summary>The resource of the kit's own settings and tables.</summary>
        public const string KitResource = "Acurati.StarterKit/Localization/LocalizationSettings";

        [SerializeField, Tooltip("The languages offered, in menu order. English, the language every text is written in, is always offered first, whether listed or not.")]
        List<LanguageInfo> _languages = new() { new LanguageInfo(Localization.SourceLanguage, "English", SystemLanguage.English) };
        [SerializeField, Tooltip("The language the game starts in until the player picks one. Empty: the system's language when offered, otherwise English.")]
        string _defaultLanguage;
        [SerializeField, Tooltip("Translations: CSV files (key,en,sv), one per language or several.")]
        List<TextAsset> _tables = new();
        [SerializeField, Tooltip("Recorded voice, one bank per language or several.")]
        List<VoiceBank> _voiceBanks = new();

        public List<LanguageInfo> Languages => _languages;
        public string DefaultLanguage {
            get => _defaultLanguage;
            set => _defaultLanguage = value;
        }
        /// <summary>The translation files; read each with <see cref="StringTable.Of"/>.</summary>
        public List<TextAsset> Tables => _tables;
        public List<VoiceBank> VoiceBanks => _voiceBanks;

        void OnValidate() => Localization.NotifyTablesChanged();
    }
}
