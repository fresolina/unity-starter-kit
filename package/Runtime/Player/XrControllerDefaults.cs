using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;

namespace Lotec.StarterKit {
    /// <summary>
    /// Fills in what XRI's interactors on a controller leave unset, so the rig works without XRI's
    /// Starter Assets: grip selects (grabs), trigger activates and presses UI, and line visuals get a
    /// material. Inputs or materials assigned in the Inspector are kept.
    /// </summary>
    static class XrControllerDefaults {
        public static void Apply(Transform hand, bool left) {
            if (hand == null) return;
            string device = left ? InputActionFactory.LeftHand : InputActionFactory.RightHand;
            foreach (XRBaseInputInteractor interactor in hand.GetComponentsInChildren<XRBaseInputInteractor>(true)) {
                // The teleport ray selects from the stick; XrLocomotion drives it.
                if (!XrLocomotion.IsTeleportInteractor(interactor)) {
                    EnsureButton(interactor.selectInput, "Select", device + "/{GripButton}", device + "/{Grip}");
                }
                EnsureButton(interactor.activateInput, "Activate", device + "/{TriggerButton}", device + "/{Trigger}");
                if (interactor is XRRayInteractor ray) {
                    EnsureButton(ray.uiPressInput, "UI Press", device + "/{TriggerButton}", device + "/{Trigger}");
                }
            }
            foreach (XRInteractorLineVisual visual in hand.GetComponentsInChildren<XRInteractorLineVisual>(true)) {
                if (visual.TryGetComponent(out LineRenderer line) && line.sharedMaterial == null) {
                    line.sharedMaterial = UiTheme.LineMaterial;
                }
            }
        }

        static void EnsureButton(XRInputButtonReader reader, string name, string button, string value) {
            if (reader == null || HasInput(reader)) return;
            reader.inputSourceMode = XRInputButtonReader.InputSourceMode.InputAction;
            reader.inputActionPerformed = InputActionFactory.Button(name, button);
            reader.inputActionValue = InputActionFactory.Value(name + " Value", "Axis", value);
            // The interactor may already be enabled, and enables its direct actions only then.
            reader.EnableDirectActionIfModeUsed();
        }

        static bool HasInput(XRInputButtonReader reader) => reader.inputSourceMode switch {
            XRInputButtonReader.InputSourceMode.InputActionReference => reader.inputActionReferencePerformed != null,
            XRInputButtonReader.InputSourceMode.InputAction => reader.inputActionPerformed != null && reader.inputActionPerformed.bindings.Count > 0,
            _ => true,
        };
    }
}
