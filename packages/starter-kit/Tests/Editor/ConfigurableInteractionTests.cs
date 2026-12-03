using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Acurati.StarterKit.Tests {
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

        // Typed parts on a built-in component, the way a game writes them for its own.
        [Serializable]
        class ColliderIsTrigger : ComponentCondition<BoxCollider> {
            protected override bool Check(BoxCollider collider, in InteractionContext context) => collider.isTrigger;
        }

        [Serializable]
        class MakeTrigger : ComponentAction<BoxCollider> {
            protected override void Apply(BoxCollider collider, in InteractionContext context) => collider.isTrigger = true;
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
            SettingsRegistry.Store = _previousStore;
            UnityEngine.Object.DestroyImmediate(_object);
        }

        [Test]
        public void AnyActorCanRunAnEntry() {
            var count = new CountAction();
            _interactable.AddEntry(new InteractionEntry("Open").Do(count));
            var npc = new GameObject("NPC");
            try {
                Assert.That(_interactable.Interact(0, npc), Is.True);
                Assert.That(count.Runs, Is.EqualTo(1));
                Assert.That(count.LastActor, Is.SameAs(npc));
            } finally {
                UnityEngine.Object.DestroyImmediate(npc);
            }
        }

        [Test]
        public void UnmetConditionHidesAndBlocks() {
            var count = new CountAction();
            InteractionEntry entry = _interactable.AddEntry(new InteractionEntry("Open").When(new Flag(false)).Do(count));
            var context = InteractionContext.ForActor(_interactable, null);
            Assert.That(entry.IsOffered(context), Is.False);
            Assert.That(entry.TryRun(context), Is.False);
            Assert.That(count.Runs, Is.Zero);
        }

        [Test]
        public void MissingRequirementWithHintIsOfferedAndExplains() {
            var count = new CountAction();
            InteractionEntry entry = _interactable.AddEntry(new InteractionEntry("Light")
                .Requires(new Flag(false), "I need a match.")
                .Do(count));
            var player = new GameObject("Player").AddComponent<Interactor>();
            string shown = null;
            void OnShown(PlayerMessages.Message message) => shown = message.Text;
            PlayerMessages.Shown += OnShown;
            try {
                Assert.That(entry.IsOffered(InteractionContext.ForPlayer(player, _interactable)), Is.True);
                Assert.That(entry.TryRun(InteractionContext.ForPlayer(player, _interactable)), Is.False);
                Assert.That(count.Runs, Is.Zero);
                Assert.That(shown, Is.EqualTo("I need a match."));
                Assert.That(entry.GetMissing(player), Is.EqualTo("I need a match."), "The HUD shows what is missing.");
            } finally {
                PlayerMessages.Shown -= OnShown;
                UnityEngine.Object.DestroyImmediate(player.gameObject);
            }
        }

        [Test]
        public void MissingRequirementIsHiddenWithoutHintOrWithTheSettingOff() {
            InteractionEntry entry = _interactable.AddEntry(new InteractionEntry("Light").Requires(new Flag(false)));
            var context = InteractionContext.ForActor(_interactable, null);
            Assert.That(entry.IsOffered(context), Is.False, "No hint: nothing to explain.");

            entry.Hint = "I need a match.";
            StarterKitSettings.ShowUnavailableActions.Value = false;
            Assert.That(entry.IsOffered(context), Is.False, "The player chose to see only actions that work.");
            StarterKitSettings.ShowUnavailableActions.Value = true;
            Assert.That(entry.IsOffered(context), Is.True);
        }

        [Test]
        public void MetRequirementRuns() {
            var count = new CountAction();
            InteractionEntry entry = _interactable.AddEntry(new InteractionEntry("Light").Requires(new Flag(true), "unused").Do(count));
            Assert.That(entry.GetMissing(null), Is.Null, "Nothing missing: the HUD shows it as possible.");
            Assert.That(_interactable.Interact(0, null), Is.True);
            Assert.That(count.Runs, Is.EqualTo(1));
        }

        [Test]
        public void ComponentPartsWorkOnTheTarget() {
            var collider = _object.AddComponent<BoxCollider>();
            var isTrigger = new ColliderIsTrigger();
            InteractionEntry entry = _interactable.AddEntry(new InteractionEntry("Make trigger")
                .When(new ColliderIsTrigger { Expected = false })
                .Do(new MakeTrigger()));
            var context = InteractionContext.ForActor(_interactable, null);

            Assert.That(isTrigger.IsMet(context), Is.False);
            Assert.That(entry.TryRun(context), Is.True);
            Assert.That(collider.isTrigger, Is.True);
            Assert.That(isTrigger.IsMet(context), Is.True);
            Assert.That(entry.IsOffered(context), Is.False, "Expected = false inverts the check.");
        }

        [Test]
        public void MissingComponentCountsAsTheCheckFailing() {
            var context = InteractionContext.ForActor(_interactable, null);
            Assert.That(new ColliderIsTrigger().IsMet(context), Is.False, "No collider on the target.");
            Assert.That(new ColliderIsTrigger { Expected = false }.IsMet(context), Is.True, "Not a trigger collider, as there is none.");
            Assert.That(new ColliderIsTrigger { Target = InteractionTarget.HeldItem, Expected = false }.IsMet(context), Is.True,
                "Nothing held is not holding a trigger collider: how 'no lit flame in hand' is written.");
        }

        [Test]
        public void SpecificTargetUsesThePickedComponent() {
            var other = new GameObject("Other");
            try {
                var collider = other.AddComponent<BoxCollider>();
                collider.isTrigger = true;
                var condition = new ColliderIsTrigger { Target = InteractionTarget.Specific, Specific = collider };
                Assert.That(condition.IsMet(InteractionContext.ForActor(_interactable, null)), Is.True);
            } finally {
                UnityEngine.Object.DestroyImmediate(other);
            }
        }

        [Test]
        public void SetActiveAndIsActiveDriveAGameObject() {
            var fire = new GameObject("Fire");
            fire.transform.SetParent(_object.transform);
            fire.SetActive(false);
            _interactable.AddEntry(new InteractionEntry("Light")
                .When(new IsActive(fire, expected: false))
                .Do(new SetActive(ActiveChange.Enable, fire)));
            _interactable.AddEntry(new InteractionEntry("Put out")
                .When(new IsActive(fire))
                .Do(new SetActive(ActiveChange.Disable, fire)));
            var context = InteractionContext.ForActor(_interactable, null);

            Assert.That(_interactable.Entries[1].IsOffered(context), Is.False);
            Assert.That(_interactable.Interact(0, null), Is.True);
            Assert.That(fire.activeSelf, Is.True);
            Assert.That(_interactable.Entries[0].IsOffered(context), Is.False);
            Assert.That(_interactable.Interact(1, null), Is.True);
            Assert.That(fire.activeSelf, Is.False);
        }

        [Test]
        public void ToggleFlipsEachObjectOnItsOwn() {
            var a = new GameObject("A");
            var b = new GameObject("B");
            try {
                b.SetActive(false);
                new SetActive(ActiveChange.Toggle, a, b).Run(InteractionContext.ForActor(_interactable, null));
                Assert.That(a.activeSelf, Is.False);
                Assert.That(b.activeSelf, Is.True);
            } finally {
                UnityEngine.Object.DestroyImmediate(a);
                UnityEngine.Object.DestroyImmediate(b);
            }
        }

        [Test]
        public void CombinesOnlyWhenItTakesBothTheHeldItemAndTheTarget() {
            var item = new GameObject("Item");
            try {
                var held = item.AddComponent<ConfigurableInteractable>();
                InteractionEntry light = _interactable.AddEntry(new InteractionEntry("Light").Requires(new IsHolding()));
                InteractionEntry open = _interactable.AddEntry(new InteractionEntry("Open"));
                InteractionEntry blowOut = held.AddEntry(new InteractionEntry("Blow out"));
                var atTarget = InteractionContext.ForActor(_interactable, null, held: held);
                var inHand = InteractionContext.ForActor(held, null, held: held, aimed: _interactable);

                Assert.That(light.Combines(atTarget), Is.True);
                Assert.That(open.Combines(atTarget), Is.False, "works with empty hands too");
                Assert.That(blowOut.Combines(inHand), Is.False, "works without the target too");
                Assert.That(light.Combines(InteractionContext.ForActor(_interactable, null)), Is.False, "empty hands");
            } finally {
                UnityEngine.Object.DestroyImmediate(item);
            }
        }

        [Test]
        public void IsHeldTellsTheTwoRolesApart() {
            var lying = InteractionContext.ForActor(_interactable, null);
            var inHand = InteractionContext.ForActor(_interactable, null, held: _interactable);
            Assert.That(new IsHeld().IsMet(lying), Is.False);
            Assert.That(new IsHeld().IsMet(inHand), Is.True);
            Assert.That(new IsHeld(expected: false).IsMet(lying), Is.True);
        }

        [Test]
        public void EntryWithoutConditionsIsListed() {
            InteractionEntry entry = _interactable.AddEntry(new InteractionEntry("Read"));
            var available = new List<IInteraction>();
            _interactable.GetAvailableInteractions(null, available);
            Assert.That(available, Has.Member(entry));
        }

        [Test]
        public void AimedTargetIsWhatAHeldItemIsUsedOn() {
            var door = new GameObject("Door");
            try {
                var doorInteractable = door.AddComponent<ConfigurableInteractable>();
                var collider = door.AddComponent<BoxCollider>();
                collider.isTrigger = true;
                // An entry on the held item (_interactable), aimed at the door.
                var context = new InteractionContext(_interactable, null, held: _interactable, aimed: doorInteractable);
                Assert.That(new ColliderIsTrigger { Target = InteractionTarget.Aimed }.IsMet(context), Is.True);
                Assert.That(new ColliderIsTrigger().IsMet(context), Is.False, "The held item itself has no collider.");
            } finally {
                UnityEngine.Object.DestroyImmediate(door);
            }
        }

        [Test]
        public void AnActorActsOnWhatItTargets() {
            var context = InteractionContext.ForActor(_interactable, null);
            Assert.That(context.Aimed, Is.SameAs(_interactable));
        }

        [Test]
        public void EntriesComeBeforeInteractionComponents() {
            InteractionEntry entry = _interactable.AddEntry(new InteractionEntry("Read"));
            var grab = _object.AddComponent<Grab>();
            _interactable.RefreshInteractions();
            Assert.That(_interactable.Interactions, Is.EqualTo(new IInteraction[] { entry, grab }));
            Assert.That(entry.Owner, Is.SameAs(_interactable));
        }

        [Test]
        public void SetDescriptionChangesTheDescription() {
            _interactable.Description = "Cold.";
            _interactable.AddEntry(new InteractionEntry("Light fire").Do(new SetDescription("Warm.")));
            Assert.That(_interactable.Interact(0, null), Is.True);
            Assert.That(_interactable.Description, Is.EqualTo("Warm."));
        }

        [Test]
        public void DuplicatedEntryGetsItsOwnActions() {
            _interactable.AddEntry(new InteractionEntry("Read").Do(new ShowMessage("Hello", 2f)));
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
