using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Acurati.StarterKit.Tests {
    public class InteractionTests {
        GameObject _player;
        GameObject _item;
        Interactor _interactor;
        Grabber _grabber;
        Interactable _interactable;
        Grab _grab;

        [SetUp]
        public void SetUp() {
            // The names are checked in English, whatever language the Editor's player picked.
            Localization.EditorLanguage = Localization.SourceLanguage;
            _player = new GameObject("Player");
            _grabber = _player.AddComponent<Grabber>();
            _interactor = _player.AddComponent<Interactor>();
            // Awake does not run in edit mode; wire up what it would have found.
            var serialized = new SerializedObject(_interactor);
            serialized.FindProperty("_grabber").objectReferenceValue = _grabber;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            _item = new GameObject("Candle");
            _interactable = _item.AddComponent<Interactable>();
            _grab = _item.AddComponent<Grab>();
        }

        [TearDown]
        public void TearDown() {
            Localization.EditorLanguage = null;
            Object.DestroyImmediate(_item);
            Object.DestroyImmediate(_player);
        }

        [Test]
        public void DisplayNameDefaultsToClassNameInWords() {
            Assert.That(Interaction.ToWords("LightFire"), Is.EqualTo("Light fire"));
            Assert.That(Interaction.ToWords("OpenDoor2"), Is.EqualTo("Open door2"));
            Assert.That(Interaction.ToWords("Grab"), Is.EqualTo("Grab"));
        }

        [Test]
        public void InteractionFindsItsInteractable() {
            Assert.That(_grab.Interactable, Is.SameAs(_interactable));
            Assert.That(_grab.DisplayName, Is.EqualTo("Pick up Candle"));
        }

        [Test]
        public void AvailableInteractionIsListed() {
            var result = new List<IInteraction>();
            _interactable.GetAvailableInteractions(_interactor, result);
            Assert.That(result, Is.EqualTo(new IInteraction[] { _grab }));
        }

        [Test]
        public void DisabledInteractionIsNotListed() {
            _grab.enabled = false;
            var result = new List<IInteraction>();
            _interactable.GetAvailableInteractions(_interactor, result);
            Assert.That(result, Is.Empty);
        }

        [Test]
        public void UnavailableInteractionIsNotListed() {
            // Grab needs a grabber; without one it is unavailable.
            var serialized = new SerializedObject(_interactor);
            serialized.FindProperty("_grabber").objectReferenceValue = null;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            var result = new List<IInteraction>();
            _interactable.GetAvailableInteractions(_interactor, result);
            Assert.That(result, Is.Empty);
        }

        sealed class NeedsKey : Interaction, IExplainedInteraction {
            public bool HasKey;
            public int Runs;
            public override bool IsAvailable(Interactor interactor) => true;
            public string GetMissing(Interactor interactor) => HasKey ? null : "Needs a key";
            public override void Execute(Interactor interactor) => Runs++;
        }

        [Test]
        public void ExplainedInteractionShowsItsHintInsteadOfRunning() {
            var door = _item.AddComponent<NeedsKey>();
            var shown = new List<string>();
            void OnShown(PlayerMessages.Message message) => shown.Add(message.Text);
            PlayerMessages.Shown += OnShown;
            try {
                Assert.That(_interactor.Interact(door), Is.False);
                Assert.That(door.Runs, Is.EqualTo(0));
                Assert.That(shown, Is.EqualTo(new[] { "Needs a key" }));

                door.HasKey = true;
                Assert.That(_interactor.Interact(door), Is.True);
                Assert.That(door.Runs, Is.EqualTo(1));
            } finally {
                PlayerMessages.Shown -= OnShown;
            }
        }

        [Test]
        public void WithoutGrabAnchorItemIsHeldAtItsOrigin() {
            Assert.That(_grab.PoseInHand, Is.EqualTo(Pose.identity));
        }

        [Test]
        public void GrabAnchorLandsOnTheHand() {
            _item.transform.SetPositionAndRotation(new Vector3(3f, 1f, -2f), Quaternion.Euler(10f, 40f, 0f));
            var anchor = new GameObject("Grab Anchor").transform;
            anchor.SetParent(_item.transform, false);
            anchor.SetLocalPositionAndRotation(new Vector3(-0.1f, 0f, 0f), Quaternion.Euler(0f, 90f, 0f));
            _grab.GrabAnchor = anchor;

            var hand = new GameObject("Hand").transform;
            try {
                hand.SetPositionAndRotation(new Vector3(-1f, 2f, 5f), Quaternion.Euler(0f, -30f, 20f));
                Pose pose = _grab.PoseInHand;
                _item.transform.SetParent(hand, false);
                _item.transform.SetLocalPositionAndRotation(pose.position, pose.rotation);

                Assert.That(Vector3.Distance(anchor.position, hand.position), Is.LessThan(1e-4f));
                Assert.That(Quaternion.Angle(anchor.rotation, hand.rotation), Is.LessThan(0.01f));
            } finally {
                _item.transform.SetParent(null, false);
                Object.DestroyImmediate(hand.gameObject);
            }
        }

        [Test]
        public void DropIsOnlyAvailableWhileHolding() {
            Assert.That(_grabber.DropInteraction.IsAvailable(_interactor), Is.False);
        }

        [Test]
        public void WhereAnInteractionIsOfferedPicksItsButtonUnlessItAsks() {
            Assert.That(_grab.Button, Is.EqualTo(InteractionButton.Auto));
            Assert.That(new InteractionEntry("Read").Button, Is.EqualTo(InteractionButton.Auto));
            Assert.That(_grabber.DropInteraction.Button, Is.EqualTo(InteractionButton.Drop));
        }

        [Test]
        public void HeldItemsActionsGoOnUse() {
            var candle = new GameObject("Held candle");
            try {
                var item = candle.AddComponent<ConfigurableInteractable>();
                InteractionEntry light = item.AddEntry(new InteractionEntry("Light candle"));
                InteractionEntry read = item.AddEntry(new InteractionEntry("Read label") { Button = InteractionButton.Other });
                // As a VR hand takes it; the flat hold needs a rig.
                _grabber.HoldInHand(item, null, Handedness.Right);
                _interactor.Refresh();

                Assert.That(_interactor.Available, Is.EqualTo(new IInteraction[] { light, read }));
                Assert.That(_interactor.Buttons, Is.EqualTo(new[] { InteractionButton.Use, InteractionButton.Other }));
            } finally {
                Object.DestroyImmediate(candle);
            }
        }

        static readonly InteractionButton[] DefaultBindings = {
            InteractionButton.Interact, InteractionButton.Other, InteractionButton.Use, InteractionButton.Drop,
        };

        static int[] Assign(params InteractionButton[] actions) {
            var result = new int[DefaultBindings.Length];
            InteractorInput.Assign(actions, DefaultBindings, result);
            return result;
        }

        [Test]
        public void EachActionTakesItsOwnButton() {
            // Aiming at the fireplace with a lit candle in hand: Light fire, Blow out candle, Drop.
            Assert.That(Assign(InteractionButton.Interact, InteractionButton.Use, InteractionButton.Drop),
                Is.EqualTo(new[] { 0, -1, 1, 2 }));
        }

        [Test]
        public void ASecondActionGoesOnOtherAndNeverOnAnotherKindOfButton() {
            // Three actions on the aimed object with empty hands: Use and Drop stay free.
            Assert.That(Assign(InteractionButton.Interact, InteractionButton.Interact, InteractionButton.Interact),
                Is.EqualTo(new[] { 0, 1, -1, -1 }));
        }

        [Test]
        public void AnActionAskingForOtherGetsItBeforeOneLeftOver() {
            // A note whose Read entry asks for Other, so Pick up after it keeps Interact.
            Assert.That(Assign(InteractionButton.Other, InteractionButton.Interact, InteractionButton.Interact),
                Is.EqualTo(new[] { 1, 0, -1, -1 }));
        }

        [Test]
        public void ASecondBindingForAButtonTakesItsSecondAction() {
            var result = new int[3];
            InteractorInput.Assign(new[] { InteractionButton.Use, InteractionButton.Use },
                new[] { InteractionButton.Use, InteractionButton.Use, InteractionButton.Other }, result);
            Assert.That(result, Is.EqualTo(new[] { 0, 1, -1 }));
        }

        [Test]
        public void DefaultKeysAreEInteractRUseQDropFOther() {
            var input = _player.AddComponent<InteractorInput>();
            var keys = new Dictionary<InteractionButton, string>();
            foreach (InteractorInput.Binding binding in input.Bindings) keys.Add(binding.Button, binding.Input.action.bindings[0].path);
            Assert.That(keys[InteractionButton.Interact], Is.EqualTo("<Keyboard>/e"));
            Assert.That(keys[InteractionButton.Use], Is.EqualTo("<Keyboard>/r"));
            Assert.That(keys[InteractionButton.Drop], Is.EqualTo("<Keyboard>/q"));
            Assert.That(keys[InteractionButton.Other], Is.EqualTo("<Keyboard>/f"));
        }
    }
}
