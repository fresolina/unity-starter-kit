using System;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>The actor holds something, or a particular item.</summary>
    [Serializable, InteractionPart("Held item/Is holding")]
    public class IsHolding : IInteractionCondition {
        [SerializeField, Tooltip("Empty: anything.")]
        Interactable _item;
        [SerializeField, Tooltip("Off: met when NOT holding it.")]
        bool _expected = true;

        public IsHolding() { }

        public IsHolding(Interactable item, bool expected = true) {
            _item = item;
            _expected = expected;
        }

        public bool IsMet(in InteractionContext context) {
            bool holding = _item == null ? context.Held != null : context.Held == _item;
            return holding == _expected;
        }
    }

    /// <summary>The player is the one acting, not a trigger or an NPC.</summary>
    [Serializable, InteractionPart("Actor/Is the player")]
    public class ActorIsPlayer : IInteractionCondition {
        [SerializeField, Tooltip("Off: met when someone else acts.")]
        bool _expected = true;

        public bool IsMet(in InteractionContext context) => (context.Interactor != null) == _expected;
    }
}
