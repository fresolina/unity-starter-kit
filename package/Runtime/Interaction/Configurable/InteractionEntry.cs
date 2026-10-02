using System;
using System.Collections.Generic;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// One thing that can be done with a <see cref="ConfigurableInteractable"/>: a label, when it is
    /// offered, the conditions that must all hold, and the actions run in order. Conditions and
    /// actions are small classes; the entry only composes them.
    /// For a label that depends on state, use two entries with opposite conditions ("Open" when
    /// closed, "Close" when open).
    /// </summary>
    [Serializable]
    public class InteractionEntry : IInteraction {
        [SerializeField] string _label = "Use";
        [SerializeField] InteractionUsage _usage = InteractionUsage.WhenTargeted;
        [SerializeReference, TypePicker] List<IInteractionCondition> _conditions = new();
        [SerializeReference, TypePicker] List<IInteractionAction> _actions = new();

        public InteractionEntry() { }

        public InteractionEntry(string label, InteractionUsage usage = InteractionUsage.WhenTargeted) {
            _label = label;
            _usage = usage;
        }

        /// <summary>The interactable this entry belongs to; set when it is collected.</summary>
        public Interactable Owner { get; internal set; }

        public string Label { get => _label; set => _label = value; }
        public InteractionUsage Usage { get => _usage; set => _usage = value; }
        public List<IInteractionCondition> Conditions => _conditions;
        public List<IInteractionAction> Actions => _actions;

        /// <summary>Adds a condition; returns the entry, for setting entries up in code.</summary>
        public InteractionEntry When(IInteractionCondition condition) {
            _conditions.Add(condition);
            return this;
        }

        /// <summary>Adds an action; returns the entry, for setting entries up in code.</summary>
        public InteractionEntry Do(IInteractionAction action) {
            _actions.Add(action);
            return this;
        }

        // IInteraction: the player's Interactor and HUD use these.

        public string DisplayName => _label;
        public bool IsAvailable(Interactor interactor) => IsMet(InteractionContext.ForPlayer(interactor, Owner));
        public void Execute(Interactor interactor) => TryRun(InteractionContext.ForPlayer(interactor, Owner));

        // The same for any actor: a trigger, an NPC.

        public bool IsMet(in InteractionContext context) => InteractionParts.AllMet(_conditions, context);

        /// <summary>Runs the actions if every condition holds; returns whether they ran.</summary>
        public bool TryRun(in InteractionContext context) {
            if (!IsMet(context)) return false;
            InteractionParts.RunAll(_actions, context, Owner);
            return true;
        }
    }
}
