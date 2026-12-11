using Acurati.BakedGi;
using Acurati.StarterKit.Samples;
using UnityEngine;

namespace Acurati.Demo {
    /// <summary>Tells a doorway's Baked GI Switch how open its door is, so that the light follows the swing.</summary>
    [RequireComponent(typeof(BakedGiSwitch))]
    [DisallowMultipleComponent]
    public sealed class RoomDoorLight : MonoBehaviour {
        [SerializeField] Door _door;
        [Tooltip("How long the light takes to follow the door, in seconds: as long as the door takes to swing.")]
        [SerializeField, Min(0.01f)] float _seconds = 0.6f;

        BakedGiSwitch _switch;

        public Door Door { get => _door; set => _door = value; }

        void OnEnable() {
            _switch = GetComponent<BakedGiSwitch>();
            if (_door != null) _switch.Open = _door.IsOpen ? 1f : 0f;
        }

        void LateUpdate() {
            // No door, or one blown away: the doorway is open.
            float target = _door == null || !_door.gameObject.activeInHierarchy || _door.IsOpen ? 1f : 0f;
            _switch.Open = Mathf.MoveTowards(_switch.Open, target, Time.deltaTime / _seconds);
        }
    }
}
