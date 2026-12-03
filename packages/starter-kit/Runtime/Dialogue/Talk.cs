using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// "Talk to Göran": starts the <see cref="Conversation"/> on the same object. Offered while the
    /// conversation can start and nobody else is talking. Its name is "Talk to" and the
    /// interactable's name unless the Display Name says otherwise.
    /// </summary>
    public class Talk : Interaction {
        // Kept: a constant.
        [NoAutoStaticsCleanup]
        static readonly LocalizedText s_defaultName = new("Talk to {0}");

        [SerializeField, Tooltip("The conversation to start. Empty: the one on this object.")]
        Conversation _conversation;

        public Conversation Conversation {
            get {
                if (_conversation == null) _conversation = GetComponent<Conversation>();
                return _conversation;
            }
            set => _conversation = value;
        }

        public override string DisplayName => HasDisplayName ? base.DisplayName : s_defaultName.Format(Interactable.DisplayName);

        public override bool IsAvailable(Interactor interactor) {
            Conversation conversation = Conversation;
            return conversation != null && !Dialogue.IsBusy
                && conversation.CanStart(InteractionContext.ForPlayer(interactor, Interactable));
        }

        public override void Execute(Interactor interactor) => Conversation.Begin(interactor);
    }
}
