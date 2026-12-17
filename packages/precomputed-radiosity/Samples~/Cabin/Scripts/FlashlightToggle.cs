using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Acurati.Radiosity.Samples {
    /// <summary>
    /// Switches a flashlight with F, and the room's other lights with L so that its bounce light stands out. It switches the
    /// Light components, not their GameObjects: the radiosity then notices in the same frame.
    /// </summary>
    public sealed class FlashlightToggle : MonoBehaviour {
        [Tooltip("The flashlight, switched with F.")]
        [SerializeField] Light _flashlight;

        [Tooltip("The room's other lights, switched together with L.")]
        [SerializeField] Light[] _others;

        void Update() {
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
    }
}
