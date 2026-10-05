using System;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>Shows a line of text to the player through <see cref="PlayerMessages"/>.</summary>
    [Serializable, InteractionPart("Feedback/Show message")]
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
    [Serializable, InteractionPart("Interactable/Set description")]
    public class SetDescription : ComponentAction<Interactable> {
        [SerializeField, TextArea] string _description;

        public SetDescription() { }

        public SetDescription(string description) => _description = description;

        protected override void Apply(Interactable interactable, in InteractionContext context) =>
            interactable.Description = _description;
    }

    /// <summary>The player drops what they hold.</summary>
    [Serializable, InteractionPart("Held item/Drop")]
    public class DropHeld : IInteractionAction {
        public void Run(in InteractionContext context) {
            if (context.Grabber != null) context.Grabber.Drop();
        }
    }

    /// <summary>Takes what the player holds out of their hand and destroys it: a key that stays in the lock, a used charge.</summary>
    [Serializable, InteractionPart("Held item/Use up")]
    public class UseUpHeld : IInteractionAction {
        public void Run(in InteractionContext context) {
            if (context.Grabber == null) return;
            Interactable item = context.Grabber.Drop();
            if (item != null) UnityEngine.Object.Destroy(item.gameObject);
        }
    }
}
