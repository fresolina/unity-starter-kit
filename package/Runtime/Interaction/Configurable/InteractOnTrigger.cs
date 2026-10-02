using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// Runs an entry of a <see cref="ConfigurableInteractable"/> when something enters this trigger:
    /// a pressure plate that opens a door, a doorway that switches on a light. The entry's
    /// conditions and requirements apply as they do for the player.
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public class InteractOnTrigger : MonoBehaviour {
        [SerializeField] ConfigurableInteractable _target;
        [SerializeField, Tooltip("Label of the entry to run.")]
        string _entry;
        [SerializeField, Tooltip("Only react to objects with this tag. Empty reacts to anything.")]
        string _tag = "";
        [SerializeField] bool _onEnter = true;
        [SerializeField] bool _onExit;

        void OnTriggerEnter(Collider other) {
            if (_onEnter) Run(other);
        }

        void OnTriggerExit(Collider other) {
            if (_onExit) Run(other);
        }

        void Run(Collider other) {
            if (_target == null) return;
            if (!string.IsNullOrEmpty(_tag) && !other.CompareTag(_tag)) return;
            GameObject actor = other.attachedRigidbody != null ? other.attachedRigidbody.gameObject : other.gameObject;
            _target.Interact(_entry, actor);
        }

#if UNITY_EDITOR
        void Reset() {
            GetComponent<Collider>().isTrigger = true;
        }
#endif
    }
}
