using System;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using Object = UnityEngine.Object;

namespace Acurati.StarterKit.Tests {
    /// <summary>Each VR hand has its own interactor, held item and buttons.</summary>
    public class HandsTests {
        [Serializable]
        class CountAction : IInteractionAction {
            public int Runs;
            public Interactor Interactor;

            public void Run(in InteractionContext context) {
                Runs++;
                Interactor = context.Interactor;
            }
        }

        GameObject _player;
        Grabber _grabber;
        Interactor _right;
        Interactor _left;
        GameObject _candle;
        GameObject _key;
        ConfigurableInteractable _candleItem;
        ConfigurableInteractable _keyItem;
        ISettingsStore _previousStore;

        [SetUp]
        public void SetUp() {
            _previousStore = SettingsRegistry.Store;
            SettingsRegistry.Store = new MemorySettingsStore();

            _player = new GameObject("Player");
            _grabber = _player.AddComponent<Grabber>();
            _right = _player.AddComponent<Interactor>();
            var leftHand = new GameObject("Left Hand Interactor");
            leftHand.transform.SetParent(_player.transform, false);
            _left = leftHand.AddComponent<Interactor>();
            // Awake does not run in edit mode; wire up what it would have found.
            Wire(_right, Handedness.Right);
            Wire(_left, Handedness.Left);

            _candle = new GameObject("Candle");
            _candleItem = _candle.AddComponent<ConfigurableInteractable>();
            _key = new GameObject("Key");
            _keyItem = _key.AddComponent<ConfigurableInteractable>();
            _grabber.HoldInHand(_candleItem, null, Handedness.Right);
            _grabber.HoldInHand(_keyItem, null, Handedness.Left);
        }

        void Wire(Interactor interactor, Handedness hand) {
            var serialized = new SerializedObject(interactor);
            serialized.FindProperty("_grabber").objectReferenceValue = _grabber;
            serialized.FindProperty("_hand").enumValueIndex = (int)hand;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        [TearDown]
        public void TearDown() {
            SettingsRegistry.Store = _previousStore;
            Object.DestroyImmediate(_candle);
            Object.DestroyImmediate(_key);
            Object.DestroyImmediate(_player);
        }

        [Test]
        public void EachHandHoldsItsOwnItem() {
            Assert.That(_grabber.HeldIn(Handedness.Right), Is.SameAs(_candleItem));
            Assert.That(_grabber.HeldIn(Handedness.Left), Is.SameAs(_keyItem));
            Assert.That(_right.Held, Is.SameAs(_candleItem));
            Assert.That(_left.Held, Is.SameAs(_keyItem));
            Assert.That(_grabber.Held, Is.SameAs(_keyItem), "Without a hand, the item taken last.");
        }

        [Test]
        public void EachHandOffersOnlyItsOwnItemsActions() {
            InteractionEntry light = _candleItem.AddEntry(new InteractionEntry("Light candle").When(new IsHeld()));
            InteractionEntry unlock = _keyItem.AddEntry(new InteractionEntry("Unlock door").When(new IsHeld()));
            _right.Refresh();
            _left.Refresh();
            Assert.That(_right.Available, Is.EqualTo(new IInteraction[] { light }));
            Assert.That(_left.Available, Is.EqualTo(new IInteraction[] { unlock }));
        }

        [Test]
        public void ATouchActsThroughTheHandThatHoldsTheItem() {
            var door = new GameObject("Door");
            try {
                var area = door.AddComponent<BoxCollider>().gameObject.AddComponent<TouchArea>();
                var serialized = new SerializedObject(area);
                serialized.FindProperty("_interactable").objectReferenceValue = door.AddComponent<ConfigurableInteractable>();
                serialized.ApplyModifiedPropertiesWithoutUndo();
                var unlock = new CountAction();
                _keyItem.AddEntry(new InteractionEntry("Unlock door") { RunOnTouch = true }.Do(unlock));

                Assert.That(area.Touch(_keyItem, _grabber), Is.EqualTo(1));
                Assert.That(unlock.Interactor, Is.SameAs(_left));
            } finally {
                Object.DestroyImmediate(door);
            }
        }

        [Test]
        public void EachHandsButtonsKeepOnlyItsOwnController() {
            var leftInput = _left.gameObject.AddComponent<InteractorInput>();
            var rightInput = _player.AddComponent<InteractorInput>();
            Wire(leftInput, _left);
            Wire(rightInput, _right);
            leftInput.KeepOwnHand();
            rightInput.KeepOwnHand();

            InputAction leftInteract = leftInput.Bindings[0].Input.action;
            InputAction rightInteract = rightInput.Bindings[0].Input.action;
            Assert.That(Active(leftInteract), Is.EqualTo(new[] { InputActionFactory.LeftHand + "/{TriggerButton}" }),
                "The left hand: its own trigger, no keyboard.");
            Assert.That(Active(rightInteract), Does.Contain("<Keyboard>/e").And.Contain(InputActionFactory.RightHand + "/{TriggerButton}")
                .And.Not.Contain(InputActionFactory.LeftHand + "/{TriggerButton}"));
        }

        static void Wire(InteractorInput input, Interactor interactor) {
            var serialized = new SerializedObject(input);
            serialized.FindProperty("_interactor").objectReferenceValue = interactor;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        static string[] Active(InputAction action) {
            var paths = new System.Collections.Generic.List<string>();
            foreach (InputBinding binding in action.bindings) {
                if (!string.IsNullOrEmpty(binding.effectivePath)) paths.Add(binding.effectivePath);
            }
            return paths.ToArray();
        }
    }
}
