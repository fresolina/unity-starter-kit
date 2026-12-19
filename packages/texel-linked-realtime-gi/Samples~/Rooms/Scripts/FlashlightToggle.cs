using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Acurati.TexelLinkedGi.Samples {
    /// <summary>
    /// Switches a flashlight with F, and the room's other lights with L so that its bounce light stands out. It switches the
    /// Light components, not their GameObjects: the GI then notices in the same frame. The flashlight is held by the main
    /// camera: when another takes over, such as a player's added in play, it moves there.
    /// </summary>
    public sealed class FlashlightToggle : MonoBehaviour {
        [Tooltip("The flashlight, switched with F.")]
        [SerializeField] Light _flashlight;

        [Tooltip("The room's other lights, switched together with L.")]
        [SerializeField] Light[] _others;

        void Update() {
            Hold();
#if ENABLE_INPUT_SYSTEM
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null) {
                return;
            }
            if (keyboard.fKey.wasPressedThisFrame && _flashlight != null) {
                _flashlight.enabled = !_flashlight.enabled;
            }
            if (keyboard.lKey.wasPressedThisFrame) {
                foreach (Light other in _others) {
                    other.enabled = !other.enabled;
                }
            }
#endif
        }

        // Hangs the flashlight under the main camera, where it hung under the last one. As its child it follows every move,
        // also one made after this update, such as a headset's.
        void Hold() {
            Camera view = Camera.main;
            if (view != null && _flashlight != null && _flashlight.transform.parent != view.transform) {
                _flashlight.transform.SetParent(view.transform, false);
            }
        }
    }
}
