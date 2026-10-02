using System;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Lotec.StarterKit.Tests {
    public class ConfigurableInteractionTests {
        [Serializable]
        class CountAction : IInteractionAction {
            public int Runs;
            public GameObject LastActor;

            public void Run(in InteractionContext context) {
                Runs++;
                LastActor = context.Actor;
            }
        }

        [Serializable]
        class Flag : IInteractionCondition {
            public bool Value;

            public Flag(bool value) => Value = value;

            public bool IsMet(in InteractionContext context) => Value;
        }

        GameObject _object;
        ConfigurableInteractable _interactable;
        ISettingsStore _previousStore;

        [SetUp]
        public void SetUp() {
            _previousStore = SettingsRegistry.Store;
            SettingsRegistry.Store = new MemorySettingsStore();
            _object = new GameObject("Chest");
            _interactable = _object.AddComponent<ConfigurableInteractable>();
        }

        [TearDown]
        public void TearDown() {
            UnityEngine.Object.DestroyImmediate(_object);
            SettingsRegistry.Store = _previousStore;
        }

        [Test]
        public void AnyActorCanRunAnEntry() {
            var count = new CountAction();
            _interactable.AddEntry(new InteractionEntry("Open", count));
            var npc = new GameObject("NPC");
            try {
                Assert.That(_interactable.Interact("Open", npc), Is.True);
                Assert.That(count.Runs, Is.EqualTo(1));
                Assert.That(count.LastActor, Is.SameAs(npc));
            } finally {
                UnityEngine.Object.DestroyImmediate(npc);
            }
        }

        [Test]
        public void UnmetConditionHidesAndBlocks() {
            var count = new CountAction();
            var entry = _interactable.AddEntry(new InteractionEntry("Open", count));
            entry.Conditions.Add(new Flag(false));
            var context = InteractionContext.ForActor(_interactable, null);
            Assert.That(entry.IsOffered(context), Is.False);
            Assert.That(entry.TryRun(context), Is.False);
            Assert.That(count.Runs, Is.Zero);
        }

        [Test]
        public void UnmetRequirementCanStillBeOffered() {
            var count = new CountAction();
            var entry = _interactable.AddEntry(new InteractionEntry("Light", count));
            entry.Requirements.Add(new Flag(false));
            var context = InteractionContext.ForActor(_interactable, null);
            Assert.That(entry.IsOffered(context), Is.False);

            entry.OfferWhenRequirementsUnmet = true;
            Assert.That(entry.IsOffered(context), Is.True);
            Assert.That(entry.TryRun(context), Is.False, "Offered, but the requirement still blocks running.");
            Assert.That(count.Runs, Is.Zero);
        }

        [Test]
        public void OfferingUnmetCanFollowASetting() {
            var setting = SettingsRegistry.Register(new BoolSetting("test.offerUnmet", "Offer", "Test", false));
            try {
                var entry = _interactable.AddEntry(new InteractionEntry("Light", new CountAction()));
                entry.Requirements.Add(new Flag(false));
                entry.OfferWhenRequirementsUnmet = true;
                entry.OfferUnmetSettingKey = setting.Key;
                var context = InteractionContext.ForActor(_interactable, null);
                Assert.That(entry.IsOffered(context), Is.False);
                setting.Value = true;
                Assert.That(entry.IsOffered(context), Is.True);
            } finally {
                SettingsRegistry.Unregister(setting);
            }
        }

        [Test]
        public void AlternateLabelFollowsComponentState() {
            var collider = _object.AddComponent<BoxCollider>();
            var entry = _interactable.AddEntry(new InteractionEntry("Open") {
                AlternateLabel = "Close",
                UseAlternateLabelWhen = new BoolMemberIs(InteractionSubject.Target, "BoxCollider.isTrigger"),
            });
            var context = InteractionContext.ForActor(_interactable, null);
            Assert.That(entry.GetLabel(context), Is.EqualTo("Open"));
            collider.isTrigger = true;
            Assert.That(entry.GetLabel(context), Is.EqualTo("Close"));
        }

        [Test]
        public void BoolMemberOnMissingSubjectIsNeverMet() {
            var context = InteractionContext.ForActor(_interactable, null);
            Assert.That(new BoolMemberIs(InteractionSubject.HeldItem, "Flame.IsLit", expected: false).IsMet(context), Is.False);
            Assert.That(new BoolMemberIs(InteractionSubject.Target, "NoSuchComponent.Value", expected: false).IsMet(context), Is.False);
        }

        [Test]
        public void EntriesComeBeforeInteractionComponents() {
            var entry = _interactable.AddEntry(new InteractionEntry("Read"));
            var grab = _object.AddComponent<Grab>();
            _interactable.RefreshInteractions();
            Assert.That(_interactable.Interactions, Is.EqualTo(new IInteraction[] { entry, grab }));
            Assert.That(entry.Owner, Is.SameAs(_interactable));
        }

        [Test]
        public void DuplicatedEntryGetsItsOwnActions() {
            _interactable.AddEntry(new InteractionEntry("Read", new ShowMessage("Hello", 2f)));
            var serialized = new SerializedObject(_interactable);
            // What the Inspector's Duplicate Array Element does; it shares managed references.
            serialized.FindProperty("_entries").GetArrayElementAtIndex(0).DuplicateCommand();
            serialized.ApplyModifiedPropertiesWithoutUndo();

            IInteractionAction original = _interactable.Entries[0].Actions[0];
            IInteractionAction copy = _interactable.Entries[1].Actions[0];
            Assert.That(copy, Is.Not.SameAs(original));
            Assert.That(JsonUtility.ToJson(copy), Is.EqualTo(JsonUtility.ToJson(original)));
        }
    }
}
