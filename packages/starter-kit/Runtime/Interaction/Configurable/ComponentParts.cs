using System;
using UnityEngine;

namespace Acurati.StarterKit {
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
    /// The shared half of <see cref="ComponentCondition{T}"/> and <see cref="ComponentAction{T}"/>:
    /// which object to work on, and finding the <typeparamref name="T"/> on it.
    /// </summary>
    [Serializable]
    public abstract class ComponentPart<T> where T : Component {
        [SerializeField] InteractionTarget _target = InteractionTarget.Self;
        [SerializeField, Tooltip("Used when the target is Specific.")]
        T _specific;

        protected ComponentPart() { }

        /// <summary>For a part that usually works on one target, such as a key part on the aimed lock.</summary>
        protected ComponentPart(InteractionTarget defaultTarget) => _target = defaultTarget;

        public InteractionTarget Target { get => _target; set => _target = value; }
        public T Specific { get => _specific; set => _specific = value; }

        protected bool TryResolve(in InteractionContext context, out T component) {
            if (_target == InteractionTarget.Specific) {
                component = _specific;
                return component != null;
            }
            Component source = _target switch {
                InteractionTarget.Self => context.Self,
                InteractionTarget.HeldItem => context.Held,
                InteractionTarget.Aimed => context.Aimed,
                _ => context.Actor != null ? context.Actor.transform : null,
            };
            component = null;
            return source != null && source.TryGetComponent(out component);
        }
    }

    /// <summary>
    /// A condition on a component of type <typeparamref name="T"/>, found on its target: this object,
    /// the held item, the aimed object, the actor, or one picked in the Inspector. A missing component
    /// counts as the check failing, so with Expected off, "the held item is not a lit flame" also holds
    /// when nothing is held. Derived classes only say what to check:
    /// <code>
    /// [Serializable, TypePickerMenu("Door/Is open")]
    /// public class DoorIsOpen : ComponentCondition&lt;Door&gt; {
    ///     protected override bool Check(Door door, in InteractionContext context) => door.IsOpen;
    /// }
    /// </code>
    /// </summary>
    [Serializable]
    public abstract class ComponentCondition<T> : ComponentPart<T>, IInteractionCondition where T : Component {
        [SerializeField, Tooltip("Off: met when the check does not hold, including when the component is missing.")]
        bool _expected = true;

        protected ComponentCondition() { }
        protected ComponentCondition(InteractionTarget defaultTarget) : base(defaultTarget) { }

        public bool Expected { get => _expected; set => _expected = value; }

        public bool IsMet(in InteractionContext context) =>
            (TryResolve(context, out T component) && Check(component, context)) == _expected;

        protected abstract bool Check(T component, in InteractionContext context);
    }

    /// <summary>
    /// An action on a component of type <typeparamref name="T"/>, found on its target like a
    /// <see cref="ComponentCondition{T}"/>'s. A missing component logs a warning and does nothing.
    /// </summary>
    [Serializable]
    public abstract class ComponentAction<T> : ComponentPart<T>, IInteractionAction where T : Component {
        protected ComponentAction() { }
        protected ComponentAction(InteractionTarget defaultTarget) : base(defaultTarget) { }

        public void Run(in InteractionContext context) {
            if (TryResolve(context, out T component)) {
                Apply(component, context);
            } else {
                Debug.LogWarning($"[Interaction] {GetType().Name}: no {typeof(T).Name} on its target ({Target}).", context.Self);
            }
        }

        protected abstract void Apply(T component, in InteractionContext context);
    }
}
