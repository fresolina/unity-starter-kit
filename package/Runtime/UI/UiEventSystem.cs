using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;

namespace Lotec.StarterKit {
    /// <summary>
    /// Makes sure uGUI receives input in every mode: mouse, touch, gamepad navigation, and tracked
    /// VR controllers, all through the Input System's UI module and its default actions.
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

        /// <summary>
        /// Points the UI module's tracked-device input at the rig's tracking origin. Controller
        /// poses are reported relative to it, so without this a moved or turned VR player would
        /// point at the UI from where the origin started.
        /// </summary>
        public static void Configure(PlayerRig rig) {
            EventSystem eventSystem = Ensure();
            if (eventSystem.TryGetComponent(out InputSystemUIInputModule module)) {
                module.xrTrackingOrigin = rig is XrPlayerRig xr ? xr.Origin : null;
            }
        }
    }
}
