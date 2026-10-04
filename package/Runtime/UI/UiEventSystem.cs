using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Lotec.StarterKit {
    /// <summary>
    /// Makes sure the UI receives input in every mode. On flat screens the Input System's UI module
    /// takes the mouse, touch and gamepad navigation; in VR the XR Interaction Toolkit's
    /// <see cref="XRUIInputModule"/> takes the controllers' ray interactors, which press world-space
    /// canvases (and UI Toolkit panels) directly. Only the module for the active rig is enabled.
    /// </summary>
    public static class UiEventSystem {
        /// <summary>The scene's event system, created with an Input System UI module if missing.</summary>
        public static EventSystem Ensure() {
            EventSystem eventSystem = EventSystem.current;
            if (eventSystem == null) eventSystem = Object.FindAnyObjectByType<EventSystem>();
            if (eventSystem == null) {
                var go = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
                eventSystem = go.GetComponent<EventSystem>();
            } else if (eventSystem.GetComponent<BaseInputModule>() == null) {
                eventSystem.gameObject.AddComponent<InputSystemUIInputModule>();
            }
            return eventSystem;
        }

        /// <summary>Enables the UI module that fits <paramref name="mode"/>: XRI's in VR, the Input System's otherwise.</summary>
        public static void Configure(PlayerMode mode) {
            EventSystem eventSystem = Ensure();
            bool vr = mode == PlayerMode.VR;

            if (!eventSystem.TryGetComponent(out XRUIInputModule xrModule) && vr) {
                xrModule = eventSystem.gameObject.AddComponent<XRUIInputModule>();
                // Controllers only; the Input System module handles the rest when VR is off.
                xrModule.enableXRInput = true;
                xrModule.enableMouseInput = false;
                xrModule.enableTouchInput = false;
                xrModule.enableGamepadInput = false;
                xrModule.enableJoystickInput = false;
            }
            eventSystem.TryGetComponent(out InputSystemUIInputModule inputSystemModule);
            // Off first, then on: XRI warns about any other module still enabled beside its own.
            BaseInputModule off = vr ? inputSystemModule : xrModule;
            BaseInputModule on = vr ? xrModule : inputSystemModule;
            if (off != null) off.enabled = false;
            if (on != null) on.enabled = true;
        }
    }
}
