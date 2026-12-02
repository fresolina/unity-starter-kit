using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Acurati.StarterKit.Tests {
    /// <summary>A view that records what it is asked to show.</summary>
    class FakeDialogueView : IDialogueView {
        public readonly List<string> Lines = new();
        public readonly List<string> Speakers = new();
        public DialogueLineView? Shown;
        public IReadOnlyList<DialogueChoiceView> Choices;
        public Action<int> Pick;

        public void ShowLine(in DialogueLineView line) {
            Shown = line;
            Lines.Add(line.Text);
            Speakers.Add(line.SpeakerName);
        }

        public void HideLine() => Shown = null;

        public void ShowChoices(IReadOnlyList<DialogueChoiceView> choices, Action<int> pick) {
            Choices = choices;
            Pick = pick;
        }

        public void HideChoices() {
            Choices = null;
            Pick = null;
        }
    }

    public class DialogueTests {
        ISettingsStore _previousStore;
        LocalizationSettings _settings;
        GameObject _runnerObject;
        DialogueRunner _runner;
        FakeDialogueView _view;
        Speaker _speaker;
        readonly List<Object> _created = new();

        [SetUp]
        public void SetUp() {
            _previousStore = SettingsRegistry.Store;
            SettingsRegistry.Store = new MemorySettingsStore();
            StarterKitSettings.TextLanguage.Reload();
            StarterKitSettings.VoiceLanguage.Reload();
            StarterKitSettings.Subtitles.Reload();
#if UNITY_EDITOR
            Localization.EditorLanguage = null;
#endif

            var swedish = new StringTable("sv");
            swedish.Set("hello.line.abcd", "Hello there.", "Hej där.");
            _settings = Create<LocalizationSettings>();
            _settings.DefaultLanguage = "en";
            _settings.Languages.Add(new LanguageInfo("sv", "Svenska"));
            _settings.Languages.Add(new LanguageInfo("zh-Hans", "简体中文") { ReadingTime = 3f });
            var swedishFile = new TextAsset(swedish.ToCsv()) { name = "Test.sv" };
            _created.Add(swedishFile);
            _settings.Tables.Add(swedishFile);
            Localization.Use(_settings);

            _speaker = Create<Speaker>();
            _speaker.name = "Göran";
            _runnerObject = new GameObject("Dialogue");
            _runner = _runnerObject.AddComponent<DialogueRunner>();
            _view = new FakeDialogueView();
            _runner.View = _view;
        }

        [TearDown]
        public void TearDown() {
            Object.DestroyImmediate(_runnerObject);
            Localization.Use(null);
            SettingsRegistry.Store = _previousStore;
            StarterKitSettings.TextLanguage.Reload();
            StarterKitSettings.VoiceLanguage.Reload();
            StarterKitSettings.Subtitles.Reload();
            foreach (Object created in _created) Object.DestroyImmediate(created);
            _created.Clear();
            GameplayInput.Unblock(_runner);
        }

        T Create<T>() where T : ScriptableObject {
            var instance = ScriptableObject.CreateInstance<T>();
            _created.Add(instance);
            return instance;
        }

        SpokenLine Line(string text, string id = null) => new(_speaker, new LocalizedText(id, text));

        /// <summary>Ticks until <paramref name="routine"/> ends; returns the seconds it took.</summary>
        float Run(IEnumerator routine, float step = 0.1f, Func<int, bool> advanceOnTick = null, int maxTicks = 1000) {
            float seconds = 0f;
            for (int tick = 0; tick < maxTicks; tick++) {
                if (!routine.MoveNext()) return seconds;
                _runner.Tick(step, advanceOnTick != null && advanceOnTick(tick));
                seconds += step;
            }
            Assert.Fail("The line never ended.");
            return seconds;
        }

        [Test]
        public void ALineIsShownWithItsSpeakerAndHiddenAfterItsReadingTime() {
            IEnumerator say = _runner.Say(Line("Hello there."));
            Assert.That(say.MoveNext(), Is.True);
            Assert.That(_view.Shown?.Text, Is.EqualTo("Hello there."));
            Assert.That(_view.Shown?.SpeakerName, Is.EqualTo("Göran"));
            Assert.That(_view.Shown?.Waits, Is.True);
            float seconds = Run(say, 0.05f);
            Assert.That(seconds, Is.EqualTo(_runner.ReadingTime("Hello there.")).Within(0.11f));
            Assert.That(_view.Shown, Is.Null);
        }

        [Test]
        public void ReadingTimeFollowsTheLanguage() {
            float english = _runner.ReadingTime("你好你好你好");
            Localization.Current = "zh-Hans";
            float chinese = _runner.ReadingTime("你好你好你好");
            Assert.That(chinese, Is.GreaterThan(english));
            Assert.That(_runner.ReadingTime("a b"), Is.EqualTo(_runner.ReadingTime("ab")), "Spaces are not read.");
        }

        [Test]
        public void TheAdvanceInputSkipsTheLineButNotOnItsFirstFrame() {
            float seconds = Run(_runner.Say(Line("A long line that would take a while to read through.")), 0.1f, _ => true);
            Assert.That(seconds, Is.LessThan(0.5f));
            Assert.That(seconds, Is.GreaterThan(0.1f), "The press that started the line does not skip it.");
        }

        [Test]
        public void AVoicedLineLastsAsLongAsItsClip() {
            VoiceBank bank = Create<VoiceBank>();
            bank.Language = "en";
            AudioClip clip = AudioClip.Create("hello", 8000 * 3, 1, 8000, false);
            _created.Add(clip);
            bank.Set("hello.line.abcd", clip);
            _settings.VoiceBanks.Add(bank);
            Localization.Use(_settings);

            float seconds = Run(_runner.Say(Line("Hello there.", "hello.line.abcd")), 0.1f);
            Assert.That(seconds, Is.EqualTo(3.3f).Within(0.15f));
        }

        [Test]
        public void SubtitlesOffHideOnlyVoicedLines() {
            StarterKitSettings.Subtitles.Value = false;
            _runner.Bark(Line("Hello there."));
            Assert.That(_view.Shown?.Subtitled, Is.True, "A line without voice is always shown.");
        }

        [Test]
        public void TheNextLineCutsOffABark() {
            _runner.Bark(Line("Ouch!"));
            Assert.That(_runner.IsSpeaking, Is.True);
            IEnumerator say = _runner.Say(Line("Hello there."));
            say.MoveNext();
            Assert.That(_view.Lines, Is.EqualTo(new[] { "Ouch!", "Hello there." }));
            Assert.That(_view.Shown?.Text, Is.EqualTo("Hello there."));
        }

        [Test]
        public void ALineShowsInTheCurrentLanguage() {
            Localization.Current = "sv";
            _runner.Bark(Line("Hello there.", "hello.line.abcd"));
            Assert.That(_view.Shown?.Text, Is.EqualTo("Hej där."));
        }

        [Test]
        public void SpeechTagsAreLeftOutOfTheShownLineAndItsReadingTime() {
            IEnumerator say = _runner.Say(Line("[sighs] Hello there."));
            Assert.That(say.MoveNext(), Is.True);
            Assert.That(_view.Shown?.Text, Is.EqualTo("Hello there."));
            Assert.That(Run(say, 0.05f), Is.EqualTo(_runner.ReadingTime("Hello there.")).Within(0.11f));
        }

        [Test]
        public void ChoosingBlocksGameplayAndReturnsThePick() {
            int picked = -1;
            IEnumerator choose = _runner.Choose(() => new[] { new DialogueChoiceView("One", false), new DialogueChoiceView("Two", true) }, i => picked = i);
            Assert.That(choose.MoveNext(), Is.True);
            Assert.That(_view.Choices.Count, Is.EqualTo(2));
            Assert.That(_view.Choices[1].Dimmed, Is.True);
            Assert.That(GameplayInput.IsBlocked, Is.True);
            _view.Pick(1);
            Assert.That(choose.MoveNext(), Is.False);
            Assert.That(picked, Is.EqualTo(1));
            Assert.That(_view.Choices, Is.Null);
            Assert.That(GameplayInput.IsBlocked, Is.False);
        }
    }
}
