using System;
using UnityEngine;
using UnityEngine.Serialization;

namespace Lotec.StarterKit {
    /// <summary>Which object a condition or action works on: its target.</summary>
    /// <remarks>Saved by value; add new members at the end.</remarks>
    public enum InteractionTarget {
        /// <summary>The object the entry belongs to, held or lying in the world.</summary>
        [InspectorName("This object")] Self,
        /// <summary>What the actor holds.</summary>
        [InspectorName("Held item")] HeldItem,
        /// <summary>The actor: the player, an NPC, whatever entered a trigger.</summary>
        Actor,
        /// <summary>A component picked in the Inspector.</summary>
        Specific,
        /// <summary>What the actor points at: for an entry on a held item, what the item is used on.</summary>
        [InspectorName("Aimed object")] Aimed,
    }

    /// <summary>
    /// A condition on a component of type <typeparamref name="T"/>, found on its target: this object,
    /// the held item, the aimed object, the actor, or one picked in the Inspector. A missing component
    /// counts as the check failing, so with Expected off, "the held item is not a lit flame" also holds
    /// when nothing is held. Derived classes only say what to check:
    /// <code>
    /// [Serializable, InteractionPart("Door/Is open")]
    /// public class DoorIsOpen : ComponentCondition&lt;Door&gt; {
    ///     protected override bool Check(Door door, in InteractionContext context) => door.IsOpen;
    /// }
    /// </code>
    /// </summary>
    [Serializable]
    public abstract class ComponentCondition<T> : IInteractionCondition where T : Component {
        [SerializeField, FormerlySerializedAs("_subject")] InteractionTarget _target = InteractionTarget.Self;
        [SerializeField, Tooltip("Used when the target is Specific.")]
        T _specific;
        [SerializeField, Tooltip("Off: met when the check does not hold, including when the component is missing.")]
        bool _expected = true;

        protected ComponentCondition() { }

        /// <summary>For a part that usually checks one target, such as a key part on the aimed lock.</summary>
        protected ComponentCondition(InteractionTarget defaultTarget) => _target = defaultTarget;

        public InteractionTarget Target { get => _target; set => _target = value; }
        public T Specific { get => _specific; set => _specific = value; }
        public bool Expected { get => _expected; set => _expected = value; }

        public bool IsMet(in InteractionContext context) =>
            (InteractionTargets.TryResolve(context, _target, _specific, out T component)
            && Check(component, context)) == _expected;

        protected abstract bool Check(T component, in InteractionContext context);
    }

    /// <summary>
    /// An action on a component of type <typeparamref name="T"/>, found on its target like a
    /// <see cref="ComponentCondition{T}"/>'s. A missing component logs a warning and does nothing.
    /// </summary>
    [Serializable]
    public abstract class ComponentAction<T> : IInteractionAction where T : Component {
        [SerializeField, FormerlySerializedAs("_subject")] InteractionTarget _target = InteractionTarget.Self;
        [SerializeField, Tooltip("Used when the target is Specific.")]
        T _specific;

        protected ComponentAction() { }

        /// <summary>For a part that usually acts on one target, such as a key part on the aimed lock.</summary>
        protected ComponentAction(InteractionTarget defaultTarget) => _target = defaultTarget;

        public InteractionTarget Target { get => _target; set => _target = value; }
        public T Specific { get => _specific; set => _specific = value; }

        public void Run(in InteractionContext context) {
            if (InteractionTargets.TryResolve(context, _target, _specific, out T component)) {
                Apply(component, context);
            } else {
                Debug.LogWarning($"[Interaction] {GetType().Name}: no {typeof(T).Name} on its target ({_target}).", context.Self);
            }
        }

        protected abstract void Apply(T component, in InteractionContext context);
    }

    static class InteractionTargets {
        public static bool TryResolve<T>(in InteractionContext context, InteractionTarget target, T specific, out T component)
            where T : Component {
            component = null;
            switch (target) {
                case InteractionTarget.Self:
                    return context.Self != null && context.Self.TryGetComponent(out component);
                case InteractionTarget.HeldItem:
                    return context.Held != null && context.Held.TryGetComponent(out component);
                case InteractionTarget.Actor:
                    return context.Actor != null && context.Actor.TryGetComponent(out component);
                case InteractionTarget.Aimed:
                    return context.Aimed != null && context.Aimed.TryGetComponent(out component);
                default:
                    component = specific;
                    return component != null;
            }
        }
    }
}
