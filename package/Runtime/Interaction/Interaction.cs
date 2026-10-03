using System.Text.RegularExpressions;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>Something the player can do: "Open door", "Light candle", "Drop".</summary>
    public interface IInteraction {
        string DisplayName { get; }
        /// <summary>When the action is listed: on what the player points at, or on what they hold.</summary>
        InteractionUsage Usage { get; }
        /// <summary>Whether the action can be offered now. Called every frame for listed targets; keep it cheap.</summary>
        bool IsAvailable(Interactor interactor);
        void Execute(Interactor interactor);
    }

    public enum InteractionUsage {
        /// <summary>Offered while the player points at (or has tapped) the interactable.</summary>
        WhenTargeted,
        /// <summary>Offered while the player holds the interactable, wherever they point.</summary>
        WhenHeld,
        /// <summary>Offered in both cases.</summary>
        Always,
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
        [SerializeField] InteractionUsage _usage = InteractionUsage.WhenTargeted;

        // Caches. NonSerialized: entering play mode restores private fields, a null string as "",
        // which would read as already cached.
        [System.NonSerialized] string _defaultName;
        [System.NonSerialized] Interactable _interactable;

        public virtual string DisplayName => string.IsNullOrEmpty(_displayName)
            ? _defaultName ??= ToWords(GetType().Name)
            : _displayName;

        public InteractionUsage Usage => _usage;

        /// <summary>The interactable this interaction belongs to.</summary>
        public Interactable Interactable => _interactable != null ? _interactable : _interactable = GetComponent<Interactable>();

        public virtual bool IsAvailable(Interactor interactor) => true;
        public abstract void Execute(Interactor interactor);

        /// <summary>"PickUpItem" to "Pick up item".</summary>
        public static string ToWords(string name) {
            string spaced = Regex.Replace(name, "(?<=[a-z0-9])([A-Z])", " $1");
            return spaced.Length > 1 ? spaced[0] + spaced.Substring(1).ToLowerInvariant() : spaced;
        }
    }
}
