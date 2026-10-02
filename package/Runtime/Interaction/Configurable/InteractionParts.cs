using System;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// A check an <see cref="InteractionEntry"/> makes before it is offered or run: "the door is
    /// open", "holding a lit candle", "a setting is on". Implement it in a small
    /// <c>[Serializable]</c> class to add a kind of check; its public or serialized fields become
    /// the settings shown in the Inspector.
    /// </summary>
    public interface IInteractionCondition {
        bool IsMet(in InteractionContext context);
    }

    /// <summary>
    /// One step an <see cref="InteractionEntry"/> runs: show a message, call a method, pick the
    /// object up. Implement it in a small <c>[Serializable]</c> class to add a kind of step.
    /// </summary>
    public interface IInteractionAction {
        void Run(in InteractionContext context);
    }

    /// <summary>
    /// On a <c>[SerializeReference]</c> field or list, shows a menu in the Inspector to pick which
    /// implementation of the field's type to create.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    public class TypePickerAttribute : PropertyAttribute { }

    /// <summary>The name shown for a condition or action type in the Inspector's type menu.</summary>
    [AttributeUsage(AttributeTargets.Class)]
    public class InteractionPartAttribute : Attribute {
        public InteractionPartAttribute(string menuName) => MenuName = menuName;

        /// <summary>Path in the menu; use "/" for submenus.</summary>
        public string MenuName { get; }
    }
}
