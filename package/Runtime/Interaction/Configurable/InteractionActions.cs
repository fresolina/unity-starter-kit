using System;
using UnityEngine;
using UnityEngine.Events;

namespace Lotec.StarterKit {
    /// <summary>
    /// Calls methods set up in the Inspector, like a button's On Click: the way an entry drives the
    /// object's own behaviour (Door.Toggle, Flame.SetLit).
    /// </summary>
    [Serializable, InteractionPart("Call/Unity event")]
    public class InvokeEvent : IInteractionAction {
        [SerializeField] UnityEvent _event = new();

        public UnityEvent Event => _event;

        public void Run(in InteractionContext context) => _event.Invoke();
    }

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

    /// <summary>The player picks up the interactable. Needs a <see cref="Grabber"/> on the player.</summary>
    [Serializable, InteractionPart("Held item/Pick up")]
    public class PickUp : IInteractionAction {
        public void Run(in InteractionContext context) {
            if (context.Grabber != null) context.Grabber.Grab(context.Target);
        }
    }

    /// <summary>The player drops what they hold.</summary>
    [Serializable, InteractionPart("Held item/Drop")]
    public class DropHeld : IInteractionAction {
        public void Run(in InteractionContext context) {
            if (context.Grabber != null) context.Grabber.Drop();
        }
    }
}
