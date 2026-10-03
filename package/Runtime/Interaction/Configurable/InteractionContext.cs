using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// Who is interacting with what. The player's <see cref="Interactor"/> fills one in, but anything
    /// can build one: a trigger zone, an NPC, a cutscene, a network message. Conditions and actions
    /// read the context instead of reaching for the player, so they work for all of them.
    /// The objects it names — <see cref="Self"/>, <see cref="Aimed"/>, <see cref="Held"/>,
    /// <see cref="Actor"/> — are what a part's <see cref="InteractionTarget"/> picks from.
    /// </summary>
    public readonly struct InteractionContext {
        public InteractionContext(Interactable self, GameObject actor, Interactable held = null,
            Interactable aimed = null, Interactor interactor = null) {
            Self = self;
            Actor = actor;
            Held = held;
            Aimed = aimed;
            Interactor = interactor;
        }

        /// <summary>The object whose entry is being evaluated, held or lying in the world.</summary>
        public Interactable Self { get; }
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
        /// <summary>Whether this object is the held item, rather than something in the world.</summary>
        public bool SelfIsHeld => Self != null && Self == Held;

        /// <summary>The context for the player's interactor evaluating <paramref name="self"/>'s entries.</summary>
        public static InteractionContext ForPlayer(Interactor interactor, Interactable self) {
            if (interactor == null) return new InteractionContext(self, null);
            Grabber grabber = interactor.Grabber;
            return new InteractionContext(self, interactor.gameObject, grabber != null ? grabber.Held : null,
                interactor.Aimed, interactor);
        }

        /// <summary>The context for anything else acting on <paramref name="self"/>, which is then also what it aims at.</summary>
        public static InteractionContext ForActor(Interactable self, GameObject actor, Interactable held = null,
            Interactable aimed = null) =>
            new(self, actor, held, aimed ?? self);
    }
}
