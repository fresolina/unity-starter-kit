using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>Starts the conversation on the target: a sign that reads itself out, a character that calls to the player.</summary>
    [Serializable, TypePickerMenu("Dialogue/Start conversation")]
    public class StartConversation : ComponentAction<Conversation> {
        protected override void Apply(Conversation conversation, in InteractionContext context) => conversation.Begin(context.Interactor);
    }

    /// <summary>
    /// Says a line without stopping the player: a remark on examining something. A line without a
    /// speaker is said by the character this object belongs to.
    /// </summary>
    [Serializable, TypePickerMenu("Dialogue/Say line")]
    public class SayLine : IInteractionAction, ISummarized {
        [SerializeField] SpokenLine _line = new();

        public SayLine() { }

        public SayLine(SpokenLine line) => _line = line;

        public SpokenLine Line => _line;

        public string Summary => _line == null || _line.IsEmpty ? null
            : _line.Speaker != null ? $"{_line.Speaker.Name}: {_line.Text.Source}" : _line.Text.Source;

        public void Run(in InteractionContext context) {
            DialogueActor actor = context.Self != null ? context.Self.GetComponentInParent<DialogueActor>() : null;
            DialogueRunner runner = DialogueRunner.Instance;
            runner.StartCoroutine(runner.Say(_line, actor));
        }
    }

    /// <summary>The target's conversation is running.</summary>
    [Serializable, TypePickerMenu("Dialogue/Conversation is running")]
    public class ConversationIsRunning : ComponentCondition<Conversation> {
        protected override bool Check(Conversation conversation, in InteractionContext context) => conversation.IsRunning;
    }

    /// <summary>A line is being spoken, or the player is choosing, anywhere.</summary>
    [Serializable, TypePickerMenu("Dialogue/Someone is speaking")]
    public class DialogueIsBusy : IInteractionCondition {
        [SerializeField, Tooltip("Off: met while nobody speaks.")]
        bool _expected = true;

        public bool IsMet(in InteractionContext context) => Dialogue.IsBusy == _expected;
    }

    static class DialogueParts {
#if UNITY_EDITOR
        /// <summary>
        /// Gives every repeated <c>[SerializeReference]</c> object in the step lists, nested ones
        /// included, its own copy: duplicating a list element in the Inspector shares them with the
        /// original. Returns whether anything changed.
        /// </summary>
        public static bool Unshare(params IList[] lists) {
            var seen = new HashSet<object>(ReferenceComparer.Instance);
            bool changed = false;
            foreach (IList list in lists) changed |= Unshare(list, seen);
            return changed;
        }

        static bool Unshare(IList list, HashSet<object> seen) {
            if (list == null) return false;
            bool changed = false;
            for (int i = 0; i < list.Count; i++) {
                object value = list[i];
                if (value == null) continue;
                if (!seen.Add(value)) {
                    value = Clone(value);
                    list[i] = value;
                    seen.Add(value);
                    changed = true;
                }
                switch (value) {
                    case ChoiceStep choice:
                        foreach (ChoiceOption option in choice.Options) {
                            if (option == null) continue;
                            changed |= Unshare(option.Conditions, seen);
                            changed |= Unshare(option.Steps, seen);
                        }
                        break;
                    case IfStep branch:
                        changed |= Unshare(branch.Conditions, seen);
                        changed |= Unshare(branch.Then, seen);
                        changed |= Unshare(branch.Else, seen);
                        break;
                    case DoStep action:
                        changed |= Unshare(action.Actions, seen);
                        break;
                }
            }
            return changed;
        }

        /// <summary>A deep copy; the editor's JSON keeps nested <c>[SerializeReference]</c> objects and object references.</summary>
        static object Clone(object value) {
            object copy = Activator.CreateInstance(value.GetType());
            UnityEditor.EditorJsonUtility.FromJsonOverwrite(UnityEditor.EditorJsonUtility.ToJson(value), copy);
            return copy;
        }

        sealed class ReferenceComparer : IEqualityComparer<object> {
            // Kept: it holds no state.
            [NoAutoStaticsCleanup]
            public static readonly ReferenceComparer Instance = new();
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }
#endif
    }
}
