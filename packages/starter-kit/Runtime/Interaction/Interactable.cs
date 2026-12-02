using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

// Fields that were strings are texts under their old names, and the old string is read into a
// hidden field through [FormerlySerializedAs] with that same name. The analyzer flags the shared
// name, which here is what moves the value over.
#pragma warning disable UAC1018

namespace Acurati.StarterKit {
    /// <summary>
    /// Marks an object the player can point at or tap, with a name and description for the HUD, both
    /// written in English and shown in the player's language. What can be done with it is defined by
    /// the <see cref="Interaction"/> components on the same object. It needs a collider on itself or
    /// a child for the aim ray to find it.
    /// </summary>
    [DisallowMultipleComponent]
    public class Interactable : MonoBehaviour, ISerializationCallbackReceiver {
        [SerializeField] LocalizedText _displayName = new();
        [SerializeField, LongText] LocalizedText _description = new();
        // Strings before the kit was translated; moved into the texts above as they load.
        [SerializeField, HideInInspector, FormerlySerializedAs("_displayName")] string _legacyDisplayName;
        [SerializeField, HideInInspector, FormerlySerializedAs("_description")] string _legacyDescription;

        readonly List<IInteraction> _interactions = new();
        // NonSerialized: entering play mode restores private fields, and a restored true with a fresh,
        // empty list would hide every interaction.
        [System.NonSerialized] bool _collected;

        /// <summary>The name on the HUD in the player's language; the object's name when it has none. Setting a string sets an English text.</summary>
        public virtual string DisplayName {
            get => _displayName == null || _displayName.IsEmpty ? name : _displayName.Text;
            set => _displayName = new LocalizedText(value);
        }

        /// <summary>The description on the HUD in the player's language. Setting a string sets an English text.</summary>
        public virtual string Description {
            get => _description?.Text;
            set => _description = new LocalizedText(value);
        }

        /// <summary>The name as a text, with its id, for saving or changing it with its translations.</summary>
        public LocalizedText DisplayNameText {
            get => _displayName;
            set => _displayName = value ?? new LocalizedText();
        }

        /// <summary>The description as a text, with its id, for saving or changing it with its translations.</summary>
        public LocalizedText DescriptionText {
            get => _description;
            set => _description = value ?? new LocalizedText();
        }

        void ISerializationCallbackReceiver.OnBeforeSerialize() { }

        void ISerializationCallbackReceiver.OnAfterDeserialize() {
            LocalizedText.Upgrade(ref _legacyDisplayName, ref _displayName);
            LocalizedText.Upgrade(ref _legacyDescription, ref _description);
        }

        /// <summary>Every interaction on this object, enabled or not, in the order they are offered.</summary>
        public IReadOnlyList<IInteraction> Interactions {
            get {
                if (!_collected) RefreshInteractions();
                return _interactions;
            }
        }

        /// <summary>Re-reads the interactions after components were added or removed at run time.</summary>
        public void RefreshInteractions() {
            _collected = true;
            _interactions.Clear();
            CollectInteractions(_interactions);
        }

        /// <summary>
        /// Adds this object's interactions to <paramref name="into"/>, in the order they are offered.
        /// The default is every component implementing <see cref="IInteraction"/>, in component order.
        /// </summary>
        protected virtual void CollectInteractions(List<IInteraction> into) => GetComponents(into);

        /// <summary>Adds the enabled interactions that are available to <paramref name="interactor"/> to <paramref name="result"/>.</summary>
        public void GetAvailableInteractions(Interactor interactor, List<IInteraction> result) {
            IReadOnlyList<IInteraction> interactions = Interactions;
            for (int i = 0; i < interactions.Count; i++) {
                IInteraction interaction = interactions[i];
                if (interaction is Behaviour behaviour && (behaviour == null || !behaviour.isActiveAndEnabled)) continue;
                if (interaction.IsAvailable(interactor)) result.Add(interaction);
            }
        }

#if UNITY_EDITOR
        void Reset() {
            _displayName = new LocalizedText(name);
        }
#endif
    }
}
