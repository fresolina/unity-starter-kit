using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>A line: who says it and what.</summary>
    [Serializable, TypePickerMenu("Dialogue/Say")]
    public class SayStep : IDialogueStep, ISummarized {
        [SerializeField] SpokenLine _line = new();

        public SayStep() { }

        public SayStep(SpokenLine line) => _line = line;

        public SpokenLine Line => _line;

        public IEnumerator Run(DialogueContext context) => DialogueRunner.Instance.Say(_line, context.Actor);

        public string Summary => _line == null || _line.IsEmpty ? null
            : _line.Speaker != null ? $"{_line.Speaker.Name}: {_line.Text.Source}" : _line.Text.Source;
    }

    /// <summary>What happens to an option once the player has picked it.</summary>
    /// <remarks>Saved by value; add new members at the end.</remarks>
    public enum ChosenOption {
        /// <summary>It stays as it was.</summary>
        Keep,
        /// <summary>It is shown fainter, so the player sees what they have asked.</summary>
        Dim,
        /// <summary>It is not offered again.</summary>
        Hide,
    }

    /// <summary>Where the conversation goes after an option's steps.</summary>
    /// <remarks>Saved by value; add new members at the end.</remarks>
    public enum AfterOption {
        /// <summary>Back to the same choice, as with a list of questions.</summary>
        [InspectorName("Back to the choice")] BackToChoice,
        /// <summary>On to the step after the choice.</summary>
        Continue,
        /// <summary>The conversation ends.</summary>
        [InspectorName("End the conversation")] End,
    }

    /// <summary>One option of a <see cref="ChoiceStep"/>.</summary>
    [Serializable]
    public class ChoiceOption : ISummarized {
        [SerializeField, Tooltip("What the player picks, and says when Player Says It is on.")]
        LocalizedText _label = new();
        [SerializeField, Tooltip("The player says the label before the option's steps, as the conversation's Player Speaker.")]
        bool _playerSaysIt = true;
        [SerializeField, Tooltip("Escape picks this option while it is offered, as the number keys pick an option. Put it on the option that leaves the conversation: one per choice.")]
        bool _escapePicksIt;
        [SerializeReference, TypePicker, Tooltip("All must hold for the option to be offered.")]
        List<IInteractionCondition> _conditions = new();
        [SerializeField, Tooltip("What happens to the option once picked.")]
        ChosenOption _onceChosen = ChosenOption.Dim;
        [SerializeReference, TypePicker] List<IDialogueStep> _steps = new();
        [SerializeField, Tooltip("Where the conversation goes after the steps.")]
        AfterOption _then;

        public ChoiceOption() { }

        public ChoiceOption(LocalizedText label, AfterOption then = AfterOption.BackToChoice) {
            _label = label;
            _then = then;
        }

        public LocalizedText Label => _label;
        public bool PlayerSaysIt {
            get => _playerSaysIt;
            set => _playerSaysIt = value;
        }
        public bool EscapePicksIt {
            get => _escapePicksIt;
            set => _escapePicksIt = value;
        }
        public List<IInteractionCondition> Conditions => _conditions;
        public ChosenOption OnceChosen {
            get => _onceChosen;
            set => _onceChosen = value;
        }
        public List<IDialogueStep> Steps => _steps;
        public AfterOption Then {
            get => _then;
            set => _then = value;
        }

        /// <summary>What the conversation remembers the option by: its text's key.</summary>
        public string Key => _label?.Key;

        public string Summary => _label?.Source;
    }

    /// <summary>
    /// Options for the player to pick from, each with its own steps. After an option the conversation
    /// goes back to the choice (a list of questions), carries on, or ends. A choice with no option
    /// left to offer is passed over.
    /// </summary>
    [Serializable, TypePickerMenu("Dialogue/Choice")]
    public class ChoiceStep : IDialogueStep, ISummarized {
        [SerializeField] List<ChoiceOption> _options = new();

        public List<ChoiceOption> Options => _options;

        public string Summary => _options.Count == 1 ? "1 option" : $"{_options.Count} options";

        public IEnumerator Run(DialogueContext context) {
            var offered = new List<ChoiceOption>();
            while (!context.Ended) {
                offered.Clear();
                foreach (ChoiceOption option in _options) {
                    if (IsOffered(option, context)) offered.Add(option);
                }
                if (offered.Count == 0) yield break;

                int picked = -1;
                int escape = offered.FindIndex(option => option.EscapePicksIt);
                yield return DialogueRunner.Instance.Choose(() => Views(offered, context), i => picked = i, escape);
                // Cut short (the runner went away): the conversation is over.
                if (picked < 0 || picked >= offered.Count) {
                    context.End();
                    yield break;
                }

                ChoiceOption chosen = offered[picked];
                context.Conversation.MarkChosen(chosen.Key);
                if (chosen.PlayerSaysIt) yield return DialogueRunner.Instance.Say(new SpokenLine(context.PlayerSpeaker, chosen.Label));
                yield return context.Run(chosen.Steps);
                if (context.Ended) yield break;
                switch (chosen.Then) {
                    case AfterOption.Continue:
                        yield break;
                    case AfterOption.End:
                        context.End();
                        yield break;
                }
            }
        }

        static bool IsOffered(ChoiceOption option, DialogueContext context) {
            if (option == null || option.Label == null || option.Label.IsEmpty) return false;
            if (option.OnceChosen == ChosenOption.Hide && context.Conversation.WasChosen(option.Key)) return false;
            return InteractionParts.AllMet(option.Conditions, context.Interaction);
        }

        static IReadOnlyList<DialogueChoiceView> Views(List<ChoiceOption> offered, DialogueContext context) {
            var views = new List<DialogueChoiceView>(offered.Count);
            foreach (ChoiceOption option in offered) {
                bool dimmed = option.OnceChosen == ChosenOption.Dim && context.Conversation.WasChosen(option.Key);
                views.Add(new DialogueChoiceView(SpeechTags.Strip(option.Label.Text), dimmed));
            }
            return views;
        }
    }

    /// <summary>Steps that run only when conditions hold, and others when they do not.</summary>
    [Serializable, TypePickerMenu("Dialogue/If")]
    public class IfStep : IDialogueStep, ISummarized {
        [SerializeReference, TypePicker, Tooltip("All must hold for Then to run; otherwise Else runs.")]
        List<IInteractionCondition> _conditions = new();
        [SerializeReference, TypePicker] List<IDialogueStep> _then = new();
        [SerializeReference, TypePicker] List<IDialogueStep> _else = new();

        public List<IInteractionCondition> Conditions => _conditions;
        public List<IDialogueStep> Then => _then;
        public List<IDialogueStep> Else => _else;

        public string Summary => _conditions.Count == 1 ? "1 condition" : $"{_conditions.Count} conditions";

        public IEnumerator Run(DialogueContext context) =>
            context.Run(InteractionParts.AllMet(_conditions, context.Interaction) ? _then : _else);
    }

    /// <summary>
    /// Runs interaction actions at once: switch an object on, change a description, set a game's own
    /// state with its parts.
    /// </summary>
    [Serializable, TypePickerMenu("Dialogue/Do")]
    public class DoStep : IDialogueStep, ISummarized {
        [SerializeReference, TypePicker] List<IInteractionAction> _actions = new();

        public List<IInteractionAction> Actions => _actions;

        public string Summary => _actions.Count == 1 ? "1 action" : $"{_actions.Count} actions";

        public IEnumerator Run(DialogueContext context) {
            InteractionParts.RunAll(_actions, context.Interaction, context.Conversation);
            return null;
        }
    }

    /// <summary>A pause.</summary>
    [Serializable, TypePickerMenu("Dialogue/Wait")]
    public class WaitStep : IDialogueStep, ISummarized {
        [SerializeField, Min(0f)] float _seconds = 1f;

        public WaitStep() { }

        public WaitStep(float seconds) => _seconds = seconds;

        public string Summary => $"{_seconds:0.##} s";

        public IEnumerator Run(DialogueContext context) {
            for (float t = 0f; t < _seconds; t += Time.deltaTime) yield return null;
        }
    }

    /// <summary>Ends the conversation here.</summary>
    [Serializable, TypePickerMenu("Dialogue/End")]
    public class EndStep : IDialogueStep {
        public IEnumerator Run(DialogueContext context) {
            context.End();
            return null;
        }
    }
}
