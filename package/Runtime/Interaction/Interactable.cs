using System.Collections.Generic;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// Marks an object the player can point at or tap, with a name and description for the HUD.
    /// What can be done with it is defined by the <see cref="Interaction"/> components on the same
    /// object. It needs a collider on itself or a child for the aim ray to find it. Under a
    /// <see cref="Saveable"/> the description is saved, as actions can change it.
    /// </summary>
    [DisallowMultipleComponent]
    public class Interactable : MonoBehaviour {
        [SerializeField] string _displayName;
        [SerializeField, TextArea, Saved] string _description;

        readonly List<IInteraction> _interactions = new();
        // NonSerialized: entering play mode restores private fields, and a restored true with a fresh,
        // empty list would hide every interaction.
        [System.NonSerialized] bool _collected;

        public virtual string DisplayName {
            get => string.IsNullOrEmpty(_displayName) ? name : _displayName;
            set => _displayName = value;
        }

        public virtual string Description {
            get => _description;
            set => _description = value;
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
            _displayName = name;
        }
#endif
    }
}
