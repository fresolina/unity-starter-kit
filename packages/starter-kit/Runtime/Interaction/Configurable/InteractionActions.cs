using System;
using UnityEngine;
using UnityEngine.Serialization;

// Fields that were strings are texts under their old names, and the old string is read into a
// hidden field through [FormerlySerializedAs] with that same name. The analyzer flags the shared
// name, which here is what moves the value over.
#pragma warning disable UAC1018

namespace Acurati.StarterKit {
    /// <summary>Shows a line of text to the player through <see cref="PlayerMessages"/>.</summary>
    [Serializable, TypePickerMenu("Feedback/Show message")]
    public class ShowMessage : IInteractionAction, ISummarized, ISerializationCallbackReceiver {
        [SerializeField, LongText] LocalizedText _text = new();
        [SerializeField, Min(0.5f)] float _duration = 4f;
        // The string before the kit was translated; moved into the text above as it loads.
        [SerializeField, HideInInspector, FormerlySerializedAs("_text")] string _legacyText;

        public ShowMessage() { }

        public ShowMessage(string text, float duration = 4f) {
            _text = new LocalizedText(text);
            _duration = duration;
        }

        public ShowMessage(LocalizedText text, float duration = 4f) {
            _text = text ?? new LocalizedText();
            _duration = duration;
        }

        public string Summary => _text?.Source;

        public void Run(in InteractionContext context) => PlayerMessages.Show(_text?.Text, _duration);

        void ISerializationCallbackReceiver.OnBeforeSerialize() { }
        void ISerializationCallbackReceiver.OnAfterDeserialize() => LocalizedText.Upgrade(ref _legacyText, ref _text);
    }

    /// <summary>Changes an interactable's description: a fireplace that reads "Warm." once lit.</summary>
    [Serializable, TypePickerMenu("Interactable/Set description")]
    public class SetDescription : ComponentAction<Interactable>, ISummarized, ISerializationCallbackReceiver {
        [SerializeField, LongText] LocalizedText _description = new();
        // The string before the kit was translated; moved into the text above as it loads.
        [SerializeField, HideInInspector, FormerlySerializedAs("_description")] string _legacyDescription;

        public SetDescription() { }

        public SetDescription(string description) => _description = new LocalizedText(description);

        public SetDescription(LocalizedText description) => _description = description ?? new LocalizedText();

        public string Summary => _description?.Source;

        protected override void Apply(Interactable interactable, in InteractionContext context) =>
            interactable.DescriptionText = _description;

        void ISerializationCallbackReceiver.OnBeforeSerialize() { }
        void ISerializationCallbackReceiver.OnAfterDeserialize() => LocalizedText.Upgrade(ref _legacyDescription, ref _description);
    }

    /// <summary>The player drops what they hold.</summary>
    [Serializable, TypePickerMenu("Held item/Drop")]
    public class DropHeld : IInteractionAction {
        public void Run(in InteractionContext context) {
            if (context.Grabber != null) context.Grabber.Drop(context.Held);
        }
    }

    /// <summary>Takes what the player holds out of their hand and destroys it: a key that stays in the lock, a used charge.</summary>
    [Serializable, TypePickerMenu("Held item/Use up")]
    public class UseUpHeld : IInteractionAction {
        public void Run(in InteractionContext context) {
            if (context.Grabber == null) return;
            Interactable item = context.Grabber.Drop(context.Held);
            if (item != null) UnityEngine.Object.Destroy(item.gameObject);
        }
    }
}
