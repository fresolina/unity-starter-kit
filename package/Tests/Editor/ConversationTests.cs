using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.StarterKit.Tests {
    public class ConversationTests {
        ISettingsStore _previousStore;
        GameObject _runnerObject;
        DialogueRunner _runner;
        FakeDialogueView _view;
        GameObject _npc;
        Conversation _conversation;
        Speaker _player;
        Speaker _goran;
        readonly List<Object> _created = new();

        [SetUp]
        public void SetUp() {
            _previousStore = SettingsRegistry.Store;
            SettingsRegistry.Store = new MemorySettingsStore();
            StarterKitSettings.TextLanguage.Reload();
            _runnerObject = new GameObject("Dialogue");
            _runner = _runnerObject.AddComponent<DialogueRunner>();
            _view = new FakeDialogueView();
            _runner.View = _view;

            _player = ScriptableObject.CreateInstance<Speaker>();
            _player.name = "Joakim";
            _goran = ScriptableObject.CreateInstance<Speaker>();
            _goran.name = "Göran";
            _created.Add(_player);
            _created.Add(_goran);

            _npc = new GameObject("Göran");
            _npc.AddComponent<Interactable>();
            _npc.AddComponent<DialogueActor>().Speaker = _goran;
            _conversation = _npc.AddComponent<Conversation>();
            _conversation.PlayerSpeaker = _player;
        }

        [TearDown]
        public void TearDown() {
            // Edit mode calls no OnDisable, so a conversation left running keeps its block.
            GameplayInput.Unblock(_conversation);
            GameplayInput.Unblock(_runner);
            Object.DestroyImmediate(_npc);
            Object.DestroyImmediate(_runnerObject);
            foreach (Object created in _created) Object.DestroyImmediate(created);
            _created.Clear();
            SettingsRegistry.Store = _previousStore;
            StarterKitSettings.TextLanguage.Reload();
        }

        static SayStep Say(string text) => new(new SpokenLine(null, text));

        static ChoiceOption Option(string label, AfterOption then, params IDialogueStep[] steps) {
            var option = new ChoiceOption(new LocalizedText(label), then);
            option.Steps.AddRange(steps);
            return option;
        }

        /// <summary>
        /// Runs the conversation to its end, ending each line at once and picking options from
        /// <paramref name="picks"/>, by their text. Returns every line shown.
        /// </summary>
        List<string> Play(params string[] picks) {
            var queue = new Queue<string>(picks);
            var stack = new Stack<IEnumerator>();
            stack.Push(_conversation.Play(new DialogueContext(_conversation, _conversation.Actor, _player,
                InteractionContext.ForActor(_npc.GetComponent<Interactable>(), null))));
            for (int guard = 0; stack.Count > 0; guard++) {
                Assert.That(guard, Is.LessThan(10000), "The conversation never ended.");
                IEnumerator top = stack.Peek();
                if (!top.MoveNext()) {
                    stack.Pop();
                    continue;
                }
                if (top.Current is IEnumerator nested) {
                    stack.Push(nested);
                    continue;
                }
                if (_view.Pick != null) {
                    Assert.That(queue.Count, Is.GreaterThan(0), "Asked to choose with no pick left.");
                    string pick = queue.Dequeue();
                    int index = -1;
                    for (int i = 0; i < _view.Choices.Count; i++) {
                        if (_view.Choices[i].Text == pick) index = i;
                    }
                    Assert.That(index, Is.GreaterThanOrEqualTo(0), $"\"{pick}\" is not offered.");
                    _view.Pick(index);
                } else {
                    _runner.Tick(100f, false);
                }
            }
            return _view.Lines;
        }

        List<string> Offered() {
            var texts = new List<string>();
            foreach (DialogueChoiceView choice in _view.Choices) texts.Add(choice.Text);
            return texts;
        }

        [Test]
        public void StepsRunInOrder() {
            _conversation.Steps.Add(Say("Hello."));
            _conversation.Steps.Add(Say("Bye."));
            Assert.That(Play(), Is.EqualTo(new[] { "Hello.", "Bye." }));
            Assert.That(_conversation.IsRunning, Is.False);
        }

        [Test]
        public void LinesWithoutASpeakerAreSaidByTheConversationsCharacter() {
            _conversation.Steps.Add(Say("Hello."));
            Play();
            Assert.That(_view.Speakers, Is.EqualTo(new[] { "Göran" }));
        }

        [Test]
        public void AListOfQuestionsComesBackUntilThePlayerIsDone() {
            var choice = new ChoiceStep();
            choice.Options.Add(Option("What is the problem?", AfterOption.BackToChoice, Say("A branch.")));
            choice.Options.Add(Option("Does it hurt?", AfterOption.BackToChoice, Say("Yes.")));
            choice.Options.Add(Option("That is all.", AfterOption.End));
            _conversation.Steps.Add(choice);
            _conversation.Steps.Add(Say("Never said."));

            List<string> lines = Play("Does it hurt?", "What is the problem?", "That is all.");
            Assert.That(lines, Is.EqualTo(new[] {
                "Does it hurt?", "Yes.", "What is the problem?", "A branch.", "That is all.",
            }), "The player says each option, then its steps run.");
            Assert.That(_conversation.WasChosen("Does it hurt?"), Is.True);
        }

        [Test]
        public void TheOptionIsSaidByThePlayerSpeaker() {
            var choice = new ChoiceStep();
            choice.Options.Add(Option("Bye.", AfterOption.End));
            _conversation.Steps.Add(choice);
            Play("Bye.");
            Assert.That(_view.Speakers, Is.EqualTo(new[] { "Joakim" }));
        }

        [Test]
        public void ChosenOptionsAreDimmedOrHidden() {
            var choice = new ChoiceStep();
            ChoiceOption dim = Option("Dim me.", AfterOption.BackToChoice);
            ChoiceOption hide = Option("Hide me.", AfterOption.BackToChoice);
            hide.OnceChosen = ChosenOption.Hide;
            choice.Options.Add(dim);
            choice.Options.Add(hide);
            choice.Options.Add(Option("Done.", AfterOption.End));
            _conversation.Steps.Add(choice);

            var offered = new List<List<string>>();
            var dimmed = new List<bool>();
            _runner.View = new RecordingView(_view, offered, dimmed);
            Play("Dim me.", "Hide me.", "Done.");
            Assert.That(offered[0], Is.EqualTo(new[] { "Dim me.", "Hide me.", "Done." }));
            Assert.That(dimmed[1], Is.True, "Picked before: dimmed the second time.");
            Assert.That(offered[2], Is.EqualTo(new[] { "Dim me.", "Done." }));
        }

        [Test]
        public void OptionsAreOfferedOnlyWhileTheirConditionsHold() {
            GameObject door = new("Door");
            _created.Add(door);
            var choice = new ChoiceStep();
            ChoiceOption open = Option("Open the door.", AfterOption.BackToChoice);
            open.Conditions.Add(new IsActive(door, expected: false));
            open.Steps.Add(Do(new SetActive(ActiveChange.Enable, door)));
            choice.Options.Add(open);
            choice.Options.Add(Option("Done.", AfterOption.End));
            _conversation.Steps.Add(choice);
            door.SetActive(false);

            var offered = new List<List<string>>();
            _runner.View = new RecordingView(_view, offered, new List<bool>());
            Play("Open the door.", "Done.");
            Assert.That(door.activeSelf, Is.True, "The option's Do step ran.");
            Assert.That(offered[1], Is.EqualTo(new[] { "Done." }), "Open is no longer offered once the door is open.");
        }

        static DoStep Do(IInteractionAction action) {
            var step = new DoStep();
            step.Actions.Add(action);
            return step;
        }

        [Test]
        public void IfRunsThenOrElse() {
            GameObject flag = new("Flag");
            _created.Add(flag);
            var branch = new IfStep();
            branch.Conditions.Add(new IsActive(flag));
            branch.Then.Add(Say("On."));
            branch.Else.Add(Say("Off."));
            _conversation.Steps.Add(branch);

            Assert.That(Play(), Is.EqualTo(new[] { "On." }));
            _view.Lines.Clear();
            flag.SetActive(false);
            Assert.That(Play(), Is.EqualTo(new[] { "Off." }));
        }

        [Test]
        public void EndStopsTheConversation() {
            _conversation.Steps.Add(Say("One."));
            _conversation.Steps.Add(new EndStep());
            _conversation.Steps.Add(Say("Two."));
            Assert.That(Play(), Is.EqualTo(new[] { "One." }));
        }

        [Test]
        public void GameplayIsBlockedWhileItRuns() {
            _conversation.Steps.Add(Say("Hello."));
            IEnumerator play = _conversation.Play(new DialogueContext(_conversation, _conversation.Actor, _player, default));
            play.MoveNext();
            Assert.That(_conversation.IsRunning, Is.True);
            Assert.That(GameplayInput.IsBlocked, Is.True);
            Assert.That(_conversation.CanStart(default), Is.False);
            while (play.MoveNext()) {
                if (play.Current is IEnumerator nested) {
                    while (nested.MoveNext()) _runner.Tick(100f, false);
                }
            }
            Assert.That(GameplayInput.IsBlocked, Is.False);
        }

        [Test]
        public void DuplicatedOptionsGetTheirOwnSteps() {
            var choice = new ChoiceStep();
            ChoiceOption original = Option("A.", AfterOption.BackToChoice, Say("Line."));
            choice.Options.Add(original);
            var copy = new ChoiceOption(new LocalizedText("B."));
            copy.Steps.Add(original.Steps[0]);
            choice.Options.Add(copy);
            _conversation.Steps.Add(choice);

            Assert.That(DialogueParts.Unshare(_conversation.Conditions, _conversation.Steps), Is.True);
            Assert.That(copy.Steps[0], Is.Not.SameAs(original.Steps[0]));
            Assert.That(((SayStep)copy.Steps[0]).Line.Text.Source, Is.EqualTo("Line."));
        }

        /// <summary>Records each set of options before handing them to the real fake view.</summary>
        class RecordingView : IDialogueView {
            readonly FakeDialogueView _inner;
            readonly List<List<string>> _offered;
            readonly List<bool> _firstDimmed;

            public RecordingView(FakeDialogueView inner, List<List<string>> offered, List<bool> firstDimmed) {
                _inner = inner;
                _offered = offered;
                _firstDimmed = firstDimmed;
            }

            public void ShowLine(in DialogueLineView line) => _inner.ShowLine(line);
            public void HideLine() => _inner.HideLine();

            public void ShowChoices(IReadOnlyList<DialogueChoiceView> choices, System.Action<int> pick) {
                var texts = new List<string>();
                foreach (DialogueChoiceView choice in choices) texts.Add(choice.Text);
                _offered.Add(texts);
                _firstDimmed.Add(choices.Count > 0 && choices[0].Dimmed);
                _inner.ShowChoices(choices, pick);
            }

            public void HideChoices() => _inner.HideChoices();
        }
    }
}
