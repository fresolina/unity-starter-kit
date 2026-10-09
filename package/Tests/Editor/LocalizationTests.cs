using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Lotec.StarterKit.Tests {
    public class LocalizationTests {
        ISettingsStore _previousStore;
        LocalizationSettings _settings;
        StringTable _swedish;
        StringTable _chinese;
        readonly List<Object> _created = new();

        [SetUp]
        public void SetUp() {
            _previousStore = SettingsRegistry.Store;
            SettingsRegistry.Store = new MemorySettingsStore();
            StarterKitSettings.TextLanguage.Reload();
            StarterKitSettings.VoiceLanguage.Reload();
#if UNITY_EDITOR
            Localization.EditorLanguage = null;
#endif

            _swedish = Create<StringTable>();
            _swedish.Language = "sv";
            _swedish.Set("goran.thanks.abcd", "Thank you, doctor!", "Tack, doktorn!");
            _swedish.Set("Volume", "Volume", "Volym");
            _chinese = Create<StringTable>();
            _chinese.Language = "zh-Hans";
            _chinese.Set("goran.thanks.abcd", "Thank you, doctor!", "谢谢你，医生！");

            _settings = Create<LocalizationSettings>();
            _settings.DefaultLanguage = "en";
            _settings.Languages.Add(new LanguageInfo("sv", "Svenska"));
            _settings.Languages.Add(new LanguageInfo("zh-Hans", "简体中文") { ReadingTime = 3f });
            _settings.Tables.Add(_swedish);
            _settings.Tables.Add(_chinese);
            Localization.Use(_settings);
        }

        [TearDown]
        public void TearDown() {
            Localization.Use(null);
            SettingsRegistry.Store = _previousStore;
            StarterKitSettings.TextLanguage.Reload();
            StarterKitSettings.VoiceLanguage.Reload();
            foreach (Object created in _created) Object.DestroyImmediate(created);
            _created.Clear();
        }

        T Create<T>() where T : ScriptableObject {
            var instance = ScriptableObject.CreateInstance<T>();
            _created.Add(instance);
            return instance;
        }

        [Test]
        public void EnglishIsOfferedFirst() {
            Assert.That(Localization.Languages[0].Code, Is.EqualTo("en"));
            Assert.That(Localization.Languages.Count, Is.EqualTo(3));
        }

        [Test]
        public void TextIsShownInTheCurrentLanguage() {
            var text = new LocalizedText("goran.thanks.abcd", "Thank you, doctor!");
            Assert.That(text.Text, Is.EqualTo("Thank you, doctor!"));
            Localization.Current = "sv";
            Assert.That(text.Text, Is.EqualTo("Tack, doktorn!"));
            Localization.Current = "zh-Hans";
            Assert.That(text.Text, Is.EqualTo("谢谢你，医生！"));
        }

        [Test]
        public void UntranslatedTextFallsBackToEnglish() {
            Localization.Current = "sv";
            var text = new LocalizedText("other.line.wxyz", "Hello");
            Assert.That(text.Text, Is.EqualTo("Hello"));
            Assert.That(Localization.GetState(text, "sv"), Is.EqualTo(TranslationState.Missing));
        }

        [Test]
        public void CodeStringsAreLookedUpByTheirEnglish() {
            Localization.Current = "sv";
            Assert.That(Localization.Tr("Volume"), Is.EqualTo("Volym"));
            Assert.That(new LocalizedText("Volume").Text, Is.EqualTo("Volym"));
        }

        [Test]
        public void ChangedEnglishMakesTheTranslationOutdated() {
            Localization.Current = "sv";
            var text = new LocalizedText("goran.thanks.abcd", "Thanks a lot, doctor!");
            Assert.That(text.Text, Is.EqualTo("Thanks a lot, doctor!"));
            Assert.That(Localization.GetState(text, "sv"), Is.EqualTo(TranslationState.Outdated));
            Assert.That(Localization.GetState(text, "en"), Is.EqualTo(TranslationState.Source));
        }

        [Test]
        public void LineEndingsDoNotMakeATranslationOutdated() {
            _swedish.Set("two.lines.abcd", "One\r\nTwo", "Ett\nTvå");
            var text = new LocalizedText("two.lines.abcd", "One\nTwo");
            Assert.That(Localization.GetState(text, "sv"), Is.EqualTo(TranslationState.Translated));
        }

        [Test]
        public void TheFirstTableWithAnEntryWins() {
            StringTable game = Create<StringTable>();
            game.Language = "sv";
            game.Set("Volume", "Volume", "Ljudnivå");
            _settings.Tables.Insert(0, game);
            Localization.Use(_settings);
            Localization.Current = "sv";
            Assert.That(Localization.Tr("Volume"), Is.EqualTo("Ljudnivå"));
        }

        [Test]
        public void TheDefaultLanguageIsUsedUntilThePlayerPicks() {
            _settings.DefaultLanguage = "sv";
            Localization.Use(_settings);
            Assert.That(Localization.Current, Is.EqualTo("sv"));
            StarterKitSettings.TextLanguage.Value = "xx";
            Assert.That(Localization.Current, Is.EqualTo("sv"), "A language the game does not offer gives the default.");
            Localization.Current = "zh-Hans";
            Assert.That(Localization.Current, Is.EqualTo("zh-Hans"));
        }

        [Test]
        public void ChangingTheLanguageRaisesChanged() {
            int changes = 0;
            void Count() => changes++;
            Localization.Changed += Count;
            try {
                _ = Localization.Current;
                Localization.Current = "sv";
                Localization.Current = "sv";
                Assert.That(changes, Is.EqualTo(1));
            } finally {
                Localization.Changed -= Count;
            }
        }

        [Test]
        public void TheLanguageSettingListsLanguagesByTheirOwnNames() {
            Assert.That(StarterKitSettings.TextLanguage.Options, Is.EqualTo(new[] { "English", "Svenska", "简体中文" }));
            StarterKitSettings.TextLanguage.Index = 2;
            Assert.That(Localization.Current, Is.EqualTo("zh-Hans"));
            Assert.That(StarterKitSettings.TextLanguage.ValueText, Is.EqualTo("简体中文"));
        }

        [Test]
        public void VoiceFollowsTheTextUnlessChosen() {
            Localization.Current = "sv";
            Assert.That(Localization.VoiceLanguage, Is.EqualTo("sv"));
            StarterKitSettings.VoiceLanguage.Value = "en";
            Assert.That(Localization.VoiceLanguage, Is.EqualTo("en"));
        }

        [Test]
        public void VoiceIsFoundByKeyAndLanguage() {
            VoiceBank bank = Create<VoiceBank>();
            bank.Language = "sv";
            AudioClip clip = AudioClip.Create("goran.thanks.abcd", 100, 1, 8000, false);
            _created.Add(clip);
            bank.Set("goran.thanks.abcd", clip);
            _settings.VoiceBanks.Add(bank);
            Localization.Use(_settings);
            Assert.That(Localization.GetVoice("goran.thanks.abcd", "sv"), Is.SameAs(clip));
            Assert.That(Localization.GetVoice("goran.thanks.abcd", "en"), Is.Null);
            Assert.That(Localization.HasVoice("sv"), Is.True);
        }

        [Test]
        public void PlaceholdersAreFilledInAndABrokenOneIsShownAsItIs() {
            _swedish.Set("Pick up {0}", "Pick up {0}", "Ta {0}");
            Localization.Current = "sv";
            Assert.That(Localization.Tr("Pick up {0}", "nyckeln"), Is.EqualTo("Ta nyckeln"));
            UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("placeholders"));
            Assert.That(Localization.Format("Ta {1}", "nyckeln"), Is.EqualTo("Ta {1}"));
        }

        [Test]
        public void AStringFieldMovesIntoItsReplacement() {
            string legacy = "Open";
            LocalizedText text = null;
            LocalizedText.Upgrade(ref legacy, ref text);
            Assert.That(text.Source, Is.EqualTo("Open"));
            Assert.That(legacy, Is.Null);

            legacy = "Old";
            LocalizedText.Upgrade(ref legacy, ref text);
            Assert.That(text.Source, Is.EqualTo("Old"), "The old string wins over a default the text was made with.");
        }

        public void CsvRoundTripsCommasQuotesLineBreaksAndLetters() {
            var rows = new List<IReadOnlyList<string>> {
                new[] { "key", "en", "sv", "zh-Hans" },
                new[] { "a.b.cdef", "Hello, \"doctor\"", "Hej,\ndoktorn", "你好" },
                new[] { "empty", "", " space ", "åäö" },
            };
            string text = Csv.Write(rows);
            List<List<string>> read = Csv.Read(text);
            Assert.That(read.Count, Is.EqualTo(3));
            for (int r = 0; r < rows.Count; r++) Assert.That(read[r], Is.EqualTo(rows[r]));
        }

        [Test]
        public void CsvReadsAByteOrderMarkAndSkipsBlankLines() {
            List<List<string>> read = Csv.Read("﻿key,en\r\n\r\na,\"b\"\"c\"\r\n");
            Assert.That(read.Count, Is.EqualTo(2));
            Assert.That(read[0][0], Is.EqualTo("key"));
            Assert.That(read[1][1], Is.EqualTo("b\"c"));
        }
    }
}
