using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Lotec.StarterKit.Tests {
    public class InteractionTests {
        GameObject _player;
        GameObject _item;
        Interactor _interactor;
        Grabber _grabber;
        Interactable _interactable;
        Grab _grab;

        [SetUp]
        public void SetUp() {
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
        public void AvailableInteractionIsListedWhenTargeted() {
            var result = new List<IInteraction>();
            _interactable.GetAvailableInteractions(_interactor, held: false, result);
            Assert.That(result, Is.EqualTo(new IInteraction[] { _grab }));
        }

        [Test]
        public void TargetedInteractionIsNotListedWhileHeld() {
            var result = new List<IInteraction>();
            _interactable.GetAvailableInteractions(_interactor, held: true, result);
            Assert.That(result, Is.Empty);
        }

        [Test]
        public void DisabledInteractionIsNotListed() {
            _grab.enabled = false;
            var result = new List<IInteraction>();
            _interactable.GetAvailableInteractions(_interactor, held: false, result);
            Assert.That(result, Is.Empty);
        }

        [Test]
        public void UnavailableInteractionIsNotListed() {
            // Grab needs a grabber; without one it is unavailable.
            var serialized = new SerializedObject(_interactor);
            serialized.FindProperty("_grabber").objectReferenceValue = null;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            var result = new List<IInteraction>();
            _interactable.GetAvailableInteractions(_interactor, held: false, result);
            Assert.That(result, Is.Empty);
        }

        [Test]
        public void DropIsOnlyAvailableWhileHolding() {
            Assert.That(_grabber.DropInteraction.IsAvailable(_interactor), Is.False);
            Assert.That(_grabber.DropInteraction.Usage, Is.EqualTo(InteractionUsage.WhenHeld));
        }
    }
}
