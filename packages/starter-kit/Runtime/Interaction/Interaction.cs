using UnityEngine;

// Fields that were strings are texts under their old names, and the old string is read into a
// hidden field through [FormerlySerializedAs] with that same name. The analyzer flags the shared
// name, which here is what moves the value over.
#pragma warning disable UAC1018

namespace Acurati.StarterKit {
    /// <summary>
    /// Which of the player's buttons runs an interaction. Each button stands for one kind of action,
    /// so a key keeps its meaning wherever the player is: <see cref="Interact"/> acts on what the
    /// player aims at, with the held item if the two go together, <see cref="Use"/> uses the held
    /// item, <see cref="Drop"/> lets go of it.
    /// <see cref="InteractorInput"/> binds them to keys, E, R, Q and F by default.
    /// </summary>
    /// <remarks>Saved by value; add new members at the end.</remarks>
    public enum InteractionButton {
        /// <summary>
        /// By where the action is offered from: <see cref="Interact"/> on the aimed object,
        /// <see cref="Use"/> on the held item. An entry on an item that works both lying down and
        /// in hand moves between the two. On flat screens an action that combines the held item and
        /// the aimed object (<see cref="ICombiningInteraction"/>) goes on <see cref="Interact"/>.
        /// </summary>
        Auto,
        /// <summary>Acts on what the player aims at: pick up, open, read, light the stove with the candle in hand.</summary>
        Interact,
        /// <summary>Uses the held item by itself: eat the food in hand.</summary>
        Use,
        /// <summary>Lets go of the held item.</summary>
        Drop,
        /// <summary>Anything else: an action that asks for it, or one whose own button is taken.</summary>
        Other,
    }

    /// <summary>
    /// Something the player can do: "Open door", "Light stove", "Drop". The interactor asks both
    /// the object pointed at and the held item, so whether an action makes sense held, lying in the
    /// world or both is up to <see cref="IsAvailable"/>.
    /// </summary>
    public interface IInteraction {
        string DisplayName { get; }
        /// <summary>
        /// The button that runs it; <see cref="InteractionButton.Auto"/> lets where it is offered from
        /// decide.
        /// </summary>
        InteractionButton Button { get; }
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
    /// An interaction that can tell whether it brings the held item and the aimed object together
    /// ("Light stove" with a lit candle). While one does on a flat screen, an
    /// <see cref="InteractionButton.Auto"/> one goes on <see cref="InteractionButton.Interact"/>,
    /// before the target's own actions, and the virtual joystick's HUD offers only such actions,
    /// and dropping.
    /// </summary>
    public interface ICombiningInteraction : IInteraction {
        /// <summary>Whether it can run now, and only because the player both holds the item and aims at the object.</summary>
        bool Combines(Interactor interactor);
    }

    /// <summary>
    /// Base for interactions: put a subclass next to an <see cref="Interactable"/> and implement
    /// <see cref="Execute"/>. The display name defaults to the class name in words, so a class
    /// <c>LightFire</c> is offered as "Light fire".
    /// </summary>
    [RequireComponent(typeof(Interactable))]
    public abstract class Interaction : MonoBehaviour, IInteraction, ISerializationCallbackReceiver {
        [SerializeField, Tooltip("Shown to the player. Empty uses the class name.")]
        LocalizedText _displayName = new();
        [SerializeField, Tooltip("The button that runs it. Auto: Interact on the object the player aims at or with the held item on it, Use on the held item.")]
        InteractionButton _button;
        // The string before the kit was translated; moved into the text above as it loads.
        [SerializeField, HideInInspector, UnityEngine.Serialization.FormerlySerializedAs("_displayName")] string _legacyDisplayName;

        // Caches. NonSerialized: entering play mode restores private fields, a null string as "",
        // which would read as already cached.
        [System.NonSerialized] string _defaultName;
        [System.NonSerialized] Interactable _interactable;

        /// <summary>The name in the player's language: the Inspector's, or the class name in words ("Light fire").</summary>
        public virtual string DisplayName => HasDisplayName
            ? _displayName.Text
            : Localization.Tr(_defaultName ??= ToWords(GetType().Name));

        /// <summary>Whether the Inspector names it, rather than its class.</summary>
        protected bool HasDisplayName => _displayName != null && !_displayName.IsEmpty;

        void ISerializationCallbackReceiver.OnBeforeSerialize() { }

        void ISerializationCallbackReceiver.OnAfterDeserialize() => LocalizedText.Upgrade(ref _legacyDisplayName, ref _displayName);

        public virtual InteractionButton Button => _button;

        /// <summary>The interactable this interaction belongs to.</summary>
        public Interactable Interactable => _interactable != null ? _interactable : _interactable = GetComponent<Interactable>();

        public virtual bool IsAvailable(Interactor interactor) => true;
        public abstract void Execute(Interactor interactor);

        /// <summary>
        /// Whether <paramref name="interactor"/> holds this interaction's object, for an action that only
        /// makes sense in one role ("Eat" in hand). The class counterpart of the
        /// <see cref="IsHeld"/> condition.
        /// </summary>
        protected bool IsHeld(Interactor interactor) =>
            interactor != null && interactor.Held == Interactable;

        /// <summary>"PickUpItem" to "Pick up item".</summary>
        public static string ToWords(string name) => SettingsText.Nicify(name);
    }
}
