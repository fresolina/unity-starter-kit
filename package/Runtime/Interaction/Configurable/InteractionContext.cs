using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// Who is interacting with what. The player's <see cref="Interactor"/> fills one in, but anything
    /// can build one: a trigger zone, an NPC, a cutscene, a network message. Conditions and actions
    /// read the context instead of reaching for the player, so they work for all of them.
    /// </summary>
    public readonly struct InteractionContext {
        public InteractionContext(Interactable target, GameObject actor, Interactable held = null,
            Interactable aimed = null, Interactor interactor = null) {
            Target = target;
            Actor = actor;
            Held = held;
            Aimed = aimed;
            Interactor = interactor;
        }

        /// <summary>The object whose entry is being evaluated: what is aimed at, or what is held.</summary>
        public Interactable Target { get; }
        /// <summary>Who acts: the player, an NPC, the object that entered a trigger. May be null.</summary>
        public GameObject Actor { get; }
        /// <summary>What the actor holds, if anything.</summary>
        public Interactable Held { get; }
        /// <summary>
        /// What the actor points at (or tapped), if anything. For an entry on a held item this is the
        /// object the item is used on: the lock a key goes into.
        /// </summary>
        public Interactable Aimed { get; }
        /// <summary>The player's interactor, when the player acts; null otherwise.</summary>
        public Interactor Interactor { get; }
        /// <summary>The player's grabber, when the player acts and has one.</summary>
        public Grabber Grabber => Interactor != null ? Interactor.Grabber : null;
        /// <summary>Whether the target is the held item, rather than something in the world.</summary>
        public bool TargetIsHeld => Target != null && Target == Held;

        /// <summary>The context for the player's interactor evaluating <paramref name="target"/>'s entries.</summary>
        public static InteractionContext ForPlayer(Interactor interactor, Interactable target) {
            if (interactor == null) return new InteractionContext(target, null);
            Grabber grabber = interactor.Grabber;
            return new InteractionContext(target, interactor.gameObject, grabber != null ? grabber.Held : null,
                interactor.Target, interactor);
        }

        /// <summary>The context for anything else acting on <paramref name="target"/>.</summary>
        public static InteractionContext ForActor(Interactable target, GameObject actor, Interactable held = null,
            Interactable aimed = null) =>
            new(target, actor, held, aimed ?? target);
    }
}
