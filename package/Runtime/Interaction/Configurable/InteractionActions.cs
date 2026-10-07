using System;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>Shows a line of text to the player through <see cref="PlayerMessages"/>.</summary>
    [Serializable, TypePickerMenu("Feedback/Show message")]
    public class ShowMessage : IInteractionAction {
        [SerializeField, TextArea] string _text;
        [SerializeField, Min(0.5f)] float _duration = 4f;

        public ShowMessage() { }

        public ShowMessage(string text, float duration = 4f) {
            _text = text;
            _duration = duration;
        }

        public void Run(in InteractionContext context) => PlayerMessages.Show(_text, _duration);
    }

    /// <summary>Changes an interactable's description: a fireplace that reads "Warm." once lit.</summary>
    [Serializable, TypePickerMenu("Interactable/Set description")]
    public class SetDescription : ComponentAction<Interactable> {
        [SerializeField, TextArea] string _description;

        public SetDescription() { }

        public SetDescription(string description) => _description = description;

        protected override void Apply(Interactable interactable, in InteractionContext context) =>
            interactable.Description = _description;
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
