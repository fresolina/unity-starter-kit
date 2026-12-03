using System;
using System.Collections.Generic;
using UnityEngine;

// Fields that were strings are texts under their old names, and the old string is read into a
// hidden field through [FormerlySerializedAs] with that same name. The analyzer flags the shared
// name, which here is what moves the value over.
#pragma warning disable UAC1018

namespace Acurati.StarterKit {
    /// <summary>
    /// One thing that can be done with a <see cref="ConfigurableInteractable"/>, composed from small
    /// condition and action classes:
    /// <list type="bullet">
    /// <item><b>Conditions</b> decide whether the entry exists right now (the stove is not lit yet).</item>
    /// <item><b>Requirements</b> decide whether it works (a lit candle in hand). When one is missing
    /// and the entry has a <b>hint</b>, it is still offered while the player's "Show actions you
    /// cannot do yet" setting is on, and choosing it shows the hint instead of running.</item>
    /// <item><b>Actions</b> run in order.</item>
    /// </list>
    /// On an item that can be picked up, an entry applies both lying in the world and held, unless
    /// a <see cref="IsHeld"/> condition says which. For a label that depends on state, use two
    /// entries with opposite conditions ("Open" when closed, "Close" when open).
    /// </summary>
    [Serializable]
    public class InteractionEntry : IExplainedInteraction, ICombiningInteraction, ISerializationCallbackReceiver {
        [SerializeField] LocalizedText _label = new("Use");
        [SerializeField, Tooltip("The button that runs it. Auto: Interact on the object the player aims at or with the held item on it, Use on the held item.")]
        InteractionButton _button;
        [SerializeField, Tooltip("Runs when an item touches a Touch Area of this object, or when this item touches one: a flame in the fire, a key in the keyhole. In VR that is the only way, as hands do not act at a distance; on flat screens it keeps its button too.")]
        bool _runOnTouch;
        [SerializeReference, TypePicker, Tooltip("All must hold for the entry to be offered at all.")]
        List<IInteractionCondition> _conditions = new();
        [SerializeReference, TypePicker, Tooltip("All must hold for the entry to run. A missing one shows the hint, if any.")]
        List<IInteractionCondition> _requirements = new();
        [SerializeField, LongText, Tooltip("Shown when a requirement is missing. Empty: the entry is hidden until the requirements hold.")]
        LocalizedText _hint = new();
        [SerializeReference, TypePicker] List<IInteractionAction> _actions = new();
        // Strings before the kit was translated; moved into the texts above as they load.
        [SerializeField, HideInInspector, UnityEngine.Serialization.FormerlySerializedAs("_label")] string _legacyLabel;
        [SerializeField, HideInInspector, UnityEngine.Serialization.FormerlySerializedAs("_hint")] string _legacyHint;

        public InteractionEntry() { }

        public InteractionEntry(string label) {
            _label = new LocalizedText(label);
        }

        /// <summary>The interactable this entry belongs to; set when it is collected.</summary>
        public Interactable Owner { get; internal set; }

        /// <summary>The label in English. Setting it sets an English text.</summary>
        public string Label { get => _label?.Source; set => _label = new LocalizedText(value); }
        public LocalizedText LabelText { get => _label; set => _label = value ?? new LocalizedText(); }
        public InteractionButton Button { get => _button; set => _button = value; }
        /// <summary>
        /// Whether a <see cref="TouchArea"/> runs it on contact. In VR it is then not offered on a
        /// button, so the player has to bring the item there; on flat screens it is offered as usual.
        /// </summary>
        public bool RunOnTouch { get => _runOnTouch; set => _runOnTouch = value; }
        /// <summary>The hint in English. Setting it sets an English text.</summary>
        public string Hint { get => _hint?.Source; set => _hint = new LocalizedText(value); }
        public LocalizedText HintText { get => _hint; set => _hint = value ?? new LocalizedText(); }
        public List<IInteractionCondition> Conditions => _conditions;
        public List<IInteractionCondition> Requirements => _requirements;
        public List<IInteractionAction> Actions => _actions;

        // Fluent setup, for code and Editor scripts.

        public InteractionEntry When(IInteractionCondition condition) {
            _conditions.Add(condition);
            return this;
        }

        public InteractionEntry Requires(IInteractionCondition requirement, string hint = null) {
            _requirements.Add(requirement);
            if (hint != null) _hint = new LocalizedText(hint);
            return this;
        }

        public InteractionEntry Do(IInteractionAction action) {
            _actions.Add(action);
            return this;
        }

        // IInteraction: the player's Interactor and HUD use these.

        public string DisplayName => _label?.Text;
        public bool IsAvailable(Interactor interactor) =>
            !(_runOnTouch && IsVr(interactor)) && IsOffered(InteractionContext.ForPlayer(interactor, Owner));

        static bool IsVr(Interactor interactor) =>
            interactor != null && interactor.Rig != null && interactor.Rig.Mode == PlayerMode.VR;
        public void Execute(Interactor interactor) => TryRun(InteractionContext.ForPlayer(interactor, Owner));

        /// <summary>The hint while a requirement is missing, null when the entry can run.</summary>
        public string GetMissing(Interactor interactor) =>
            InteractionParts.AllMet(_requirements, InteractionContext.ForPlayer(interactor, Owner)) ? null : _hint?.Text;

        public bool Combines(Interactor interactor) => Combines(InteractionContext.ForPlayer(interactor, Owner));

        // The same for any actor: a trigger, an NPC.

        /// <summary>
        /// Whether the entry works now only with both: an entry of the aimed object that would not
        /// with empty hands, or one of the held item that would not without that object.
        /// </summary>
        public bool Combines(in InteractionContext context) {
            if (context.Held == null || context.Aimed == null || context.Aimed == context.Held || !Works(context)) return false;
            bool ofHeld = context.SelfIsHeld;
            return !Works(new InteractionContext(context.Self, context.Actor, ofHeld ? context.Held : null,
                ofHeld ? null : context.Aimed, context.Interactor));
        }

        bool Works(in InteractionContext context) =>
            InteractionParts.AllMet(_conditions, context) && InteractionParts.AllMet(_requirements, context);

        /// <summary>Whether the entry is offered: its conditions hold, and its requirements hold or it can explain what is missing.</summary>
        public bool IsOffered(in InteractionContext context) {
            if (!InteractionParts.AllMet(_conditions, context)) return false;
            return InteractionParts.AllMet(_requirements, context) || CanExplain();
        }

        /// <summary>
        /// Runs the actions if conditions and requirements hold. When only a requirement is missing,
        /// the player sees the hint instead, unless <paramref name="explain"/> is off (a touch, which
        /// may be a brush in passing). Returns whether the actions ran.
        /// </summary>
        public bool TryRun(in InteractionContext context, bool explain = true) {
            if (!InteractionParts.AllMet(_conditions, context)) return false;
            if (!InteractionParts.AllMet(_requirements, context)) {
                if (explain && context.Interactor != null && !IsEmpty(_hint)) PlayerMessages.Show(_hint.Text);
                return false;
            }
            InteractionParts.RunAll(_actions, context, Owner);
            return true;
        }

        bool CanExplain() => !IsEmpty(_hint) && StarterKitSettings.ShowUnavailableActions.Value;

        static bool IsEmpty(LocalizedText text) => text == null || text.IsEmpty;

        void ISerializationCallbackReceiver.OnBeforeSerialize() { }

        void ISerializationCallbackReceiver.OnAfterDeserialize() {
            LocalizedText.Upgrade(ref _legacyLabel, ref _label);
            LocalizedText.Upgrade(ref _legacyHint, ref _hint);
        }
    }
}
