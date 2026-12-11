using Acurati.BakedGi;
using Acurati.StarterKit.Samples;
using UnityEngine;

namespace Acurati.Demo {
    /// <summary>
    /// Tells a doorway's Baked GI Switch how open its door is, so that the light follows the swing, and opens its occlusion
    /// portal, if it has one, once the door is not shut.
    /// </summary>
    [RequireComponent(typeof(BakedGiSwitch))]
    [DisallowMultipleComponent]
    public sealed class RoomDoorLight : MonoBehaviour {
        [SerializeField] Door _door;
        [Tooltip("How long the light takes to follow the door, in seconds: as long as the door takes to swing.")]
        [SerializeField, Min(0.01f)] float _seconds = 0.6f;
        [Tooltip("The doorway's Occlusion Portal: open unless the door is shut. Empty: none.")]
        [SerializeField] OcclusionPortal _portal;

        BakedGiSwitch _switch;

        public Door Door { get => _door; set => _door = value; }
        public OcclusionPortal Portal { get => _portal; set => _portal = value; }

        void OnEnable() {
            _switch = GetComponent<BakedGiSwitch>();
            if (_door != null) _switch.Open = _door.IsOpen ? 1f : 0f;
            ShowPortal();
        }

        void LateUpdate() {
            // No door, or one blown away: the doorway is open.
            float target = _door == null || !_door.gameObject.activeInHierarchy || _door.IsOpen ? 1f : 0f;
            _switch.Open = Mathf.MoveTowards(_switch.Open, target, Time.deltaTime / _seconds);
            ShowPortal();
        }

        void ShowPortal() {
            if (_portal != null) {
                bool open = _switch.Open > 0f;
                if (_portal.open != open) _portal.open = open;
            }
        }
    }
}
