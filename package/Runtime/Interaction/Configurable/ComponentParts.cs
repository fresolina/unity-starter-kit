using System;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>Which object a condition or action works on.</summary>
    public enum InteractionSubject {
        /// <summary>The interactable the entry belongs to.</summary>
        Target,
        /// <summary>What the actor holds.</summary>
        HeldItem,
        /// <summary>The actor: the player, an NPC, whatever entered a trigger.</summary>
        Actor,
        /// <summary>A component picked in the Inspector.</summary>
        Specific,
        /// <summary>What the actor points at: for an entry on a held item, what the item is used on.</summary>
        Aimed,
    }

    /// <summary>
    /// A condition on a component of type <typeparamref name="T"/>, found on the target, the held
    /// item, the actor, or picked in the Inspector. A missing component counts as the check failing,
    /// so with Expected off, "the held item is not a lit flame" also holds when nothing is held.
    /// Derived classes only say what to check:
    /// <code>
    /// [Serializable, InteractionPart("Door/Is open")]
    /// public class DoorIsOpen : ComponentCondition&lt;Door&gt; {
    ///     protected override bool Check(Door door, in InteractionContext context) => door.IsOpen;
    /// }
    /// </code>
    /// </summary>
    [Serializable]
    public abstract class ComponentCondition<T> : IInteractionCondition where T : Component {
        [SerializeField] InteractionSubject _subject = InteractionSubject.Target;
        [SerializeField, Tooltip("Used when the subject is Specific.")]
        T _specific;
        [SerializeField, Tooltip("Off: met when the check does not hold, including when the component is missing.")]
        bool _expected = true;

        protected ComponentCondition() { }

        /// <summary>For a part that usually works on one subject, such as a key part on the Aimed lock.</summary>
        protected ComponentCondition(InteractionSubject defaultSubject) => _subject = defaultSubject;

        public InteractionSubject Subject { get => _subject; set => _subject = value; }
        public T Specific { get => _specific; set => _specific = value; }
        public bool Expected { get => _expected; set => _expected = value; }

        public bool IsMet(in InteractionContext context) =>
            (InteractionSubjects.TryResolve(context, _subject, _specific, out T component)
            && Check(component, context)) == _expected;

        protected abstract bool Check(T component, in InteractionContext context);
    }

    /// <summary>
    /// An action on a component of type <typeparamref name="T"/>, found like a
    /// <see cref="ComponentCondition{T}"/>'s. A missing component logs a warning and does nothing.
    /// </summary>
    [Serializable]
    public abstract class ComponentAction<T> : IInteractionAction where T : Component {
        [SerializeField] InteractionSubject _subject = InteractionSubject.Target;
        [SerializeField, Tooltip("Used when the subject is Specific.")]
        T _specific;

        protected ComponentAction() { }

        /// <summary>For a part that usually works on one subject, such as a key part on the Aimed lock.</summary>
        protected ComponentAction(InteractionSubject defaultSubject) => _subject = defaultSubject;

        public InteractionSubject Subject { get => _subject; set => _subject = value; }
        public T Specific { get => _specific; set => _specific = value; }

        public void Run(in InteractionContext context) {
            if (InteractionSubjects.TryResolve(context, _subject, _specific, out T component)) {
                Apply(component, context);
            } else {
                Debug.LogWarning($"[Interaction] {GetType().Name}: no {typeof(T).Name} on the {_subject}.", context.Target);
            }
        }

        protected abstract void Apply(T component, in InteractionContext context);
    }

    static class InteractionSubjects {
        public static bool TryResolve<T>(in InteractionContext context, InteractionSubject subject, T specific, out T component)
            where T : Component {
            component = null;
            switch (subject) {
                case InteractionSubject.Target:
                    return context.Target != null && context.Target.TryGetComponent(out component);
                case InteractionSubject.HeldItem:
                    return context.Held != null && context.Held.TryGetComponent(out component);
                case InteractionSubject.Actor:
                    return context.Actor != null && context.Actor.TryGetComponent(out component);
                case InteractionSubject.Aimed:
                    return context.Aimed != null && context.Aimed.TryGetComponent(out component);
                default:
                    component = specific;
                    return component != null;
            }
        }
    }
}
