using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UIElements;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace Acurati.StarterKit {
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
            ConfigureUiToolkit(eventSystem.gameObject, vr);
        }

        /// <summary>
        /// World-space UI Toolkit panels (the VR settings menu) are pressed by XRI's rays: that needs
        /// XRI's UI Toolkit support switched on, and UI Toolkit not taking input through the event
        /// system at the same time. On flat screens UI Toolkit goes through the event system again,
        /// so tap-to-walk can tell a tap on the UI from a tap on the world.
        /// </summary>
        static void ConfigureUiToolkit(GameObject host, bool vr) {
            PanelInputConfiguration configuration = Object.FindAnyObjectByType<PanelInputConfiguration>();
            if (configuration == null) configuration = host.AddComponent<PanelInputConfiguration>();
            configuration.panelInputRedirection = vr
                ? PanelInputConfiguration.PanelInputRedirection.Never
                : PanelInputConfiguration.PanelInputRedirection.AutoSwitch;

            if (!host.TryGetComponent(out XRUIToolkitManager manager)) {
                if (!vr) return;
                manager = host.AddComponent<XRUIToolkitManager>();
            }
            manager.enabled = vr;
        }
    }
}
