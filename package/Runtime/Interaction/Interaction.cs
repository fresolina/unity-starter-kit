using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// Something the player can do: "Open door", "Light candle", "Drop". The interactor asks both
    /// the object pointed at and the held item, so whether an action makes sense held, lying in the
    /// world or both is up to <see cref="IsAvailable"/>.
    /// </summary>
    public interface IInteraction {
        string DisplayName { get; }
        /// <summary>Whether the action can be offered now. Called every frame for listed targets; keep it cheap.</summary>
        bool IsAvailable(Interactor interactor);
        void Execute(Interactor interactor);
    }

    /// <summary>
    /// An interaction that can be offered before it is possible, so the player learns what it
    /// needs. The HUD shows it dimmed; the reason is for the message shown when the player tries it.
    /// </summary>
    public interface IExplainedInteraction : IInteraction {
        /// <summary>What is missing before the action can run ("Needs a key"), or null when it can run now.</summary>
        string GetMissing(Interactor interactor);
    }

    /// <summary>
    /// Base for interactions: put a subclass next to an <see cref="Interactable"/> and implement
    /// <see cref="Execute"/>. The display name defaults to the class name in words, so a class
    /// <c>LightFire</c> is offered as "Light fire".
    /// </summary>
    [RequireComponent(typeof(Interactable))]
    public abstract class Interaction : MonoBehaviour, IInteraction {
        [SerializeField, Tooltip("Shown to the player. Empty uses the class name.")]
        string _displayName;

        // Caches. NonSerialized: entering play mode restores private fields, a null string as "",
        // which would read as already cached.
        [System.NonSerialized] string _defaultName;
        [System.NonSerialized] Interactable _interactable;

        public virtual string DisplayName => string.IsNullOrEmpty(_displayName)
            ? _defaultName ??= ToWords(GetType().Name)
            : _displayName;

        /// <summary>The interactable this interaction belongs to.</summary>
        public Interactable Interactable => _interactable != null ? _interactable : _interactable = GetComponent<Interactable>();

        public virtual bool IsAvailable(Interactor interactor) => true;
        public abstract void Execute(Interactor interactor);

        /// <summary>
        /// Whether <paramref name="interactor"/> holds this interaction's object, for an action that only
        /// makes sense in one role ("Light candle" in hand). The class counterpart of the
        /// <see cref="IsHeld"/> condition.
        /// </summary>
        protected bool IsHeld(Interactor interactor) =>
            interactor != null && interactor.Grabber != null && interactor.Grabber.Held == Interactable;

        /// <summary>"PickUpItem" to "Pick up item".</summary>
        public static string ToWords(string name) => SettingsText.Nicify(name);
    }
}
