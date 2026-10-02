using System;
using System.Collections.Generic;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// One thing that can be done with a <see cref="ConfigurableInteractable"/>, set up in the
    /// Inspector instead of written as a class: a label, when it is offered, what it needs, and the
    /// steps it runs. Entries are offered in list order, which is also the order of the keys.
    /// </summary>
    [Serializable]
    public class InteractionEntry : IInteraction {
        [SerializeField] string _label = "Use";
        [SerializeField, Tooltip("Shown instead of the label while the condition below holds, e.g. Close when the door is open.")]
        string _alternateLabel;
        [SerializeReference, TypePicker] IInteractionCondition _useAlternateLabelWhen;

        [SerializeField] InteractionUsage _usage = InteractionUsage.WhenTargeted;

        [SerializeReference, TypePicker, Tooltip("All must hold for the entry to be offered at all.")]
        List<IInteractionCondition> _conditions = new();

        [SerializeReference, TypePicker, Tooltip("All must hold to run. Unlike conditions, the entry can still be offered and explain what is missing.")]
        List<IInteractionCondition> _requirements = new();
        [SerializeField, Tooltip("Offer the entry even when a requirement is not met; choosing it shows the message below.")]
        bool _offerWhenRequirementsUnmet;
        [SerializeField, Tooltip("Optional: only offer it unmet while this bool setting is on.")]
        string _offerUnmetSettingKey;
        [SerializeField, TextArea] string _unmetMessage;

        [SerializeReference, TypePicker] List<IInteractionAction> _actions = new();

        public InteractionEntry() { }

        public InteractionEntry(string label, params IInteractionAction[] actions) {
            _label = label;
            _actions.AddRange(actions);
        }

        /// <summary>The interactable this entry belongs to; set when it is collected.</summary>
        public Interactable Owner { get; internal set; }

        public string Label { get => _label; set => _label = value; }
        public string AlternateLabel { get => _alternateLabel; set => _alternateLabel = value; }
        public IInteractionCondition UseAlternateLabelWhen { get => _useAlternateLabelWhen; set => _useAlternateLabelWhen = value; }
        public List<IInteractionCondition> Conditions => _conditions;
        public List<IInteractionCondition> Requirements => _requirements;
        public List<IInteractionAction> Actions => _actions;
        public bool OfferWhenRequirementsUnmet { get => _offerWhenRequirementsUnmet; set => _offerWhenRequirementsUnmet = value; }
        public string OfferUnmetSettingKey { get => _offerUnmetSettingKey; set => _offerUnmetSettingKey = value; }
        public string UnmetMessage { get => _unmetMessage; set => _unmetMessage = value; }

        public InteractionUsage Usage {
            get => _usage;
            set => _usage = value;
        }

        // IInteraction, used by the player's Interactor and HUD.

        public string DisplayName => GetLabel(InteractionContext.ForPlayer(null, Owner));

        public bool IsAvailable(Interactor interactor) => IsOffered(InteractionContext.ForPlayer(interactor, Owner));

        public void Execute(Interactor interactor) => TryRun(InteractionContext.ForPlayer(interactor, Owner));

        // The same, for any actor.

        public string GetLabel(in InteractionContext context) =>
            !string.IsNullOrEmpty(_alternateLabel) && _useAlternateLabelWhen != null && _useAlternateLabelWhen.IsMet(context)
                ? _alternateLabel
                : _label;

        /// <summary>Whether the entry should be offered: its conditions hold, and its requirements hold or it may be offered unmet.</summary>
        public bool IsOffered(in InteractionContext context) {
            if (!AllMet(_conditions, context)) return false;
            return AllMet(_requirements, context) || MayOfferUnmet();
        }

        /// <summary>
        /// Runs the actions if conditions and requirements hold. When only a requirement fails, the
        /// unmet message is shown instead (to the player; other actors get nothing). Returns whether
        /// the actions ran.
        /// </summary>
        public bool TryRun(in InteractionContext context) {
            if (!AllMet(_conditions, context)) return false;
            if (!AllMet(_requirements, context)) {
                if (context.Interactor != null && !string.IsNullOrEmpty(_unmetMessage)) PlayerMessages.Show(_unmetMessage);
                return false;
            }
            foreach (IInteractionAction action in _actions) {
                if (action == null) continue;
                try {
                    action.Run(context);
                } catch (Exception e) {
                    // One broken step must not stop the rest or the player's input.
                    Debug.LogException(e, Owner);
                }
            }
            return true;
        }

        bool MayOfferUnmet() {
            if (!_offerWhenRequirementsUnmet) return false;
            if (string.IsNullOrEmpty(_offerUnmetSettingKey)) return true;
            return SettingsRegistry.Find(_offerUnmetSettingKey) is BoolSetting setting && setting.Value;
        }

        static bool AllMet(List<IInteractionCondition> conditions, in InteractionContext context) {
            foreach (IInteractionCondition condition in conditions) {
                if (condition != null && !condition.IsMet(context)) return false;
            }
            return true;
        }
    }
}
