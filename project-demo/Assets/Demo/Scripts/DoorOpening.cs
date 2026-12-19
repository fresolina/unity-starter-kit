using Acurati.StarterKit.Samples;
using Acurati.TexelLinkedGi;
using UnityEngine;

namespace Acurati.Demo {
    /// <summary>
    /// Tells a doorway's Texel Linked GI Opening how far its door stands open, so that the light through it follows the swing, as
    /// <see cref="RoomDoorLight"/> tells a Baked GI Switch.
    /// </summary>
    [RequireComponent(typeof(TexelLinkedGiOpening))]
    [DisallowMultipleComponent]
    public sealed class DoorOpening : MonoBehaviour {
        [SerializeField] Door _door;
        [Tooltip("How long the light takes to follow the door, in seconds: as long as the door takes to swing.")]
        [SerializeField, Min(0.01f)] float _seconds = 0.6f;

        TexelLinkedGiOpening _opening;

        public Door Door { get => _door; set => _door = value; }

        // No door, or one blown away: the doorway is open.
        float Target => _door == null || !_door.gameObject.activeInHierarchy || _door.IsOpen ? 1f : 0f;

        void OnEnable() {
            _opening = GetComponent<TexelLinkedGiOpening>();
            _opening.Open = Target;
        }

        void LateUpdate() => _opening.Open = Mathf.MoveTowards(_opening.Open, Target, Time.deltaTime / _seconds);
    }
}
