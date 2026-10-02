using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// A check before an entry is offered or run: "the door is open", "holding a lit candle".
    /// Write one as a small <c>[Serializable]</c> class; its serialized fields are its settings.
    /// For a check on a component, derive from <see cref="ComponentCondition{T}"/>.
    /// </summary>
    public interface IInteractionCondition {
        bool IsMet(in InteractionContext context);
    }

    /// <summary>
    /// One step an entry runs: open the door, show a message, pick the object up.
    /// For a step on a component, derive from <see cref="ComponentAction{T}"/>.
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

    static class InteractionParts {
        public static bool AllMet(List<IInteractionCondition> conditions, in InteractionContext context) {
            foreach (IInteractionCondition condition in conditions) {
                if (condition != null && !condition.IsMet(context)) return false;
            }
            return true;
        }

        public static void RunAll(List<IInteractionAction> actions, in InteractionContext context, UnityEngine.Object owner) {
            foreach (IInteractionAction action in actions) {
                if (action == null) continue;
                try {
                    action.Run(context);
                } catch (Exception e) {
                    // One broken step must not stop the rest, or the player's input.
                    Debug.LogException(e, owner);
                }
            }
        }

#if UNITY_EDITOR
        /// <summary>
        /// Duplicating a list element in the Inspector shares its <c>[SerializeReference]</c> objects
        /// with the original (verified on 6000.6), so editing one would change both. Replaces every
        /// repeat with its own copy. Call from <c>OnValidate</c>; returns whether anything changed.
        /// </summary>
        public static bool Unshare(params IList[] lists) {
            var seen = new List<object>();
            bool changed = false;
            foreach (IList list in lists) {
                for (int i = 0; i < list.Count; i++) {
                    object value = list[i];
                    if (value == null) continue;
                    if (seen.Exists(s => ReferenceEquals(s, value))) {
                        value = JsonUtility.FromJson(JsonUtility.ToJson(value), value.GetType());
                        list[i] = value;
                        changed = true;
                    }
                    seen.Add(value);
                }
            }
            return changed;
        }
#endif
    }
}
