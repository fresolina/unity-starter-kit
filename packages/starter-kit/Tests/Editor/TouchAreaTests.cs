using System;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Acurati.StarterKit.Tests {
    public class TouchAreaTests {
        [Serializable]
        class CountAction : IInteractionAction {
            public int Runs;
            public Interactable Self, Held, Aimed;

            public void Run(in InteractionContext context) {
                Runs++;
                Self = context.Self;
                Held = context.Held;
                Aimed = context.Aimed;
            }
        }

        [Serializable]
        class Flag : IInteractionCondition {
            public bool Value;

            public Flag(bool value) => Value = value;

            public bool IsMet(in InteractionContext context) => Value;
        }

        GameObject _player;
        Grabber _grabber;
        GameObject _fireplace;
        ConfigurableInteractable _hearth;
        TouchArea _area;
        GameObject _candle;
        ConfigurableInteractable _item;
        ISettingsStore _previousStore;

        [SetUp]
        public void SetUp() {
            _previousStore = SettingsRegistry.Store;
            SettingsRegistry.Store = new MemorySettingsStore();

            _player = new GameObject("Player");
            _grabber = _player.AddComponent<Grabber>();
            var interactor = _player.AddComponent<Interactor>();
            // Awake does not run in edit mode; wire up what it would have found.
            var serialized = new SerializedObject(interactor);
            serialized.FindProperty("_grabber").objectReferenceValue = _grabber;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            _fireplace = new GameObject("Fireplace");
            _hearth = _fireplace.AddComponent<ConfigurableInteractable>();
            var bed = new GameObject("Touch Area");
            bed.transform.SetParent(_fireplace.transform, false);
            bed.AddComponent<BoxCollider>().isTrigger = true;
            _area = bed.AddComponent<TouchArea>();
            var area = new SerializedObject(_area);
            area.FindProperty("_interactable").objectReferenceValue = _hearth;
            area.ApplyModifiedPropertiesWithoutUndo();

            _candle = new GameObject("Candle");
            _item = _candle.AddComponent<ConfigurableInteractable>();
            // As a VR hand takes it; the flat hold needs a rig.
            _grabber.HoldInHand(_item, null, Handedness.Right);
        }

        [TearDown]
        public void TearDown() {
            SettingsRegistry.Store = _previousStore;
            Object.DestroyImmediate(_candle);
            Object.DestroyImmediate(_fireplace);
            Object.DestroyImmediate(_player);
        }

        [Test]
        public void TouchRunsTheTouchedObjectsTouchEntriesOnly() {
            var light = new CountAction();
            var read = new CountAction();
            _hearth.AddEntry(new InteractionEntry("Light fire") { RunOnTouch = true }.Do(light));
            _hearth.AddEntry(new InteractionEntry("Read").Do(read));

            Assert.That(_area.Touch(_item, _grabber), Is.EqualTo(1));
            Assert.That(light.Runs, Is.EqualTo(1));
            Assert.That(read.Runs, Is.Zero, "Not ticked Run on touch.");
            Assert.That(light.Self, Is.SameAs(_hearth));
            Assert.That(light.Held, Is.SameAs(_item), "The touching item is the held item.");
            Assert.That(light.Aimed, Is.SameAs(_hearth));
        }

        [Test]
        public void ATouchThatDoesNotWorkExplainsNothing() {
            var light = new CountAction();
            _hearth.AddEntry(new InteractionEntry("Light fire") { RunOnTouch = true }
                .Requires(new Flag(false), "I need something burning to light it with.")
                .Do(light));
            string shown = null;
            void OnShown(PlayerMessages.Message message) => shown = message.Text;
            PlayerMessages.Shown += OnShown;
            try {
                Assert.That(_area.Touch(_item, _grabber), Is.Zero);
                Assert.That(light.Runs, Is.Zero);
                Assert.That(shown, Is.Null);
            } finally {
                PlayerMessages.Shown -= OnShown;
            }
        }

        [Test]
        public void TheHeldItemsTouchEntryActsOnWhatItTouches() {
            // A key's "Unlock door", run by touching the lock rather than aiming at it.
            var unlock = new CountAction();
            _item.AddEntry(new InteractionEntry("Unlock door") { RunOnTouch = true }
                .When(new IsHeld())
                .Do(unlock)
                .Do(new DropHeld()));

            Assert.That(_area.Touch(_item, _grabber), Is.EqualTo(1));
            Assert.That(unlock.Self, Is.SameAs(_item));
            Assert.That(unlock.Aimed, Is.SameAs(_hearth), "The touched object is what the item is used on.");
            Assert.That(_grabber.Holds(_item), Is.False, "Held item actions work on the touching item.");
        }

        [Test]
        public void ALooseItemIsTheHeldItemForTheTouchedObjectOnly() {
            // A burning candle thrown into the fire: the fire lights, the candle's own in-hand entries do not run.
            var light = new CountAction();
            var own = new CountAction();
            _hearth.AddEntry(new InteractionEntry("Light fire") { RunOnTouch = true }.Do(light));
            _item.AddEntry(new InteractionEntry("Blow out") { RunOnTouch = true }.Do(own));
            _grabber.Drop(_item);

            Assert.That(_area.Touch(_item, null), Is.EqualTo(1));
            Assert.That(light.Held, Is.SameAs(_item));
            Assert.That(own.Runs, Is.Zero);
        }

        [Test]
        public void DroppingAnItemLetsGoOfThatOneWithBothHandsFull() {
            var other = new GameObject("Key").AddComponent<Interactable>();
            try {
                _grabber.HoldInHand(other, null, Handedness.Left);
                Assert.That(_grabber.Held, Is.SameAs(other), "The item taken last counts as held.");

                Assert.That(_grabber.Drop(_item), Is.SameAs(_item));
                Assert.That(_grabber.Holds(_item), Is.False);
                Assert.That(_grabber.Holds(other), Is.True);
            } finally {
                Object.DestroyImmediate(other.gameObject);
            }
        }
    }
}
