using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// A conversation with a character, built from steps in the Inspector: lines, choices with their
    /// own steps, conditions, actions. Put it on the character (next to its
    /// <see cref="DialogueActor"/>) with a <see cref="Talk"/> interaction to start it, or start it from
    /// an entry's <i>Dialogue/Start conversation</i> action or from code with <see cref="Begin"/>.
    /// Gameplay input is blocked while it runs. Which options the player has picked is saved, through
    /// a <see cref="Saveable"/> on the character.
    /// </summary>
    public class Conversation : MonoBehaviour {
        [SerializeField, Tooltip("The character it is with, who says the lines that have no speaker. Empty: the actor on this object or above it.")]
        DialogueActor _actor;
        [SerializeField, Tooltip("Who says the options the player picks.")]
        Speaker _playerSpeaker;
        [SerializeReference, TypePicker, Tooltip("All must hold for the conversation to start.")]
        List<IInteractionCondition> _conditions = new();
        [SerializeReference, TypePicker] List<IDialogueStep> _steps = new();
        [SerializeField, HideInInspector, Saved] List<string> _chosen = new();

        public DialogueActor Actor {
            get {
                if (_actor == null) _actor = GetComponentInParent<DialogueActor>();
                return _actor;
            }
            set => _actor = value;
        }

        public Speaker PlayerSpeaker {
            get => _playerSpeaker;
            set => _playerSpeaker = value;
        }

        public List<IInteractionCondition> Conditions => _conditions;
        public List<IDialogueStep> Steps => _steps;
        public bool IsRunning { get; private set; }

        public event Action<Conversation> Started;
        public event Action<Conversation> Ended;

        /// <summary>Whether it can start now: not running, and its conditions hold for <paramref name="context"/>.</summary>
        public bool CanStart(in InteractionContext context) => !IsRunning && InteractionParts.AllMet(_conditions, context);

        /// <summary>Whether the player has picked the option with key <paramref name="key"/>.</summary>
        public bool WasChosen(string key) => !string.IsNullOrEmpty(key) && _chosen.Contains(key);

        internal void MarkChosen(string key) {
            if (!string.IsNullOrEmpty(key) && !_chosen.Contains(key)) _chosen.Add(key);
        }

        /// <summary>Forgets which options were picked, so every option is new again.</summary>
        public void ForgetChoices() => _chosen.Clear();

        /// <summary>Starts the conversation with <paramref name="interactor"/>'s player, unless it is running already.</summary>
        public void Begin(Interactor interactor = null) {
            if (IsRunning) return;
            StartCoroutine(Play(interactor));
        }

        /// <summary>Runs the conversation and waits until it is over. Does nothing while it runs already.</summary>
        public IEnumerator Play(Interactor interactor = null) {
            if (IsRunning) yield break;
            TryGetComponent(out Interactable self);
            InteractionContext interaction = interactor != null
                ? InteractionContext.ForPlayer(interactor, self)
                : InteractionContext.ForActor(self, null);
            yield return Play(new DialogueContext(this, Actor, _playerSpeaker, interaction));
        }

        /// <summary>Runs the conversation in <paramref name="context"/>; for tests and games with their own context.</summary>
        public IEnumerator Play(DialogueContext context) {
            if (IsRunning) yield break;
            IsRunning = true;
            GameplayInput.Block(this, needsCursor: false);
            Started?.Invoke(this);
            try {
                yield return context.Run(_steps);
            } finally {
                End();
            }
        }

        void End() {
            if (!IsRunning) return;
            IsRunning = false;
            GameplayInput.Unblock(this);
            Ended?.Invoke(this);
        }

        // A coroutine stopped with its object never reaches its finally.
        void OnDisable() => End();

#if UNITY_EDITOR
        void OnValidate() {
            // Duplicated list elements share their [SerializeReference] objects; give each its own.
            if (DialogueParts.Unshare(_conditions, _steps)) UnityEditor.EditorUtility.SetDirty(this);
        }
#endif
    }
}
