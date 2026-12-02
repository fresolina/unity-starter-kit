using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// One step of a <see cref="Conversation"/>: a line, a choice, a wait, anything that takes time.
    /// Write one as a small <c>[Serializable]</c> class with a <see cref="TypePickerMenuAttribute"/>;
    /// its serialized fields are its settings. For a step on a component, derive from
    /// <see cref="ComponentStep{T}"/>.
    /// </summary>
    public interface IDialogueStep {
        /// <summary>Runs the step; a coroutine, so it can wait for a line or an animation.</summary>
        IEnumerator Run(DialogueContext context);
    }

    /// <summary>
    /// A one-line description of a part, shown in the Inspector next to its type: "Göran: Hi, I need
    /// help…". Implement it on a step, condition or action whose settings say more than its type.
    /// </summary>
    public interface ISummarized {
        string Summary { get; }
    }

    /// <summary>
    /// A conversation as it runs: who speaks, who answers for the player, and the
    /// <see cref="InteractionContext"/> its conditions and actions read (this object, the player).
    /// </summary>
    public sealed class DialogueContext {
        public DialogueContext(Conversation conversation, DialogueActor actor, Speaker playerSpeaker, InteractionContext interaction) {
            Conversation = conversation;
            Actor = actor;
            PlayerSpeaker = playerSpeaker;
            Interaction = interaction;
        }

        public Conversation Conversation { get; }
        /// <summary>The character the conversation is with; says the lines that have no speaker.</summary>
        public DialogueActor Actor { get; }
        /// <summary>Who says the options the player picks.</summary>
        public Speaker PlayerSpeaker { get; }
        /// <summary>For conditions and actions: <see cref="InteractionContext.Self"/> is the conversation's object, the actor the player.</summary>
        public InteractionContext Interaction { get; }
        /// <summary>Whether an End step or an option has ended the conversation.</summary>
        public bool Ended { get; private set; }

        public void End() => Ended = true;

        /// <summary>Runs <paramref name="steps"/> in order, until one ends the conversation.</summary>
        public IEnumerator Run(List<IDialogueStep> steps) {
            if (steps == null) yield break;
            foreach (IDialogueStep step in steps) {
                if (Ended) yield break;
                if (step == null) continue;
                IEnumerator routine = step.Run(this);
                if (routine != null) yield return routine;
            }
        }
    }

    /// <summary>
    /// A step on a component of type <typeparamref name="T"/>, found on its target as a
    /// <see cref="ComponentAction{T}"/>'s is: the conversation's object, the player, or one picked in
    /// the Inspector. A missing component logs a warning and the step does nothing.
    /// <code>
    /// [Serializable, TypePickerMenu("Patient/Lie down")]
    /// public class LieDown : ComponentStep&lt;Patient&gt; {
    ///     protected override IEnumerator Run(Patient patient, DialogueContext context) => patient.LieDown();
    /// }
    /// </code>
    /// </summary>
    [System.Serializable]
    public abstract class ComponentStep<T> : ComponentPart<T>, IDialogueStep where T : Component {
        protected ComponentStep() { }
        protected ComponentStep(InteractionTarget defaultTarget) : base(defaultTarget) { }

        public IEnumerator Run(DialogueContext context) {
            if (TryResolve(context.Interaction, out T component)) return Run(component, context);
            Debug.LogWarning($"[Dialogue] {GetType().Name}: no {typeof(T).Name} on its target ({Target}).", context.Conversation);
            return null;
        }

        protected abstract IEnumerator Run(T component, DialogueContext context);
    }
}
