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
    }
}
