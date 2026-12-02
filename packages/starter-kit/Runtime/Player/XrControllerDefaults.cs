using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;

namespace Acurati.StarterKit {
    /// <summary>
    /// Fills in what XRI's interactors on a controller leave unset, so the rig works without XRI's
    /// Starter Assets: a near grab around the hand (an <see cref="XRDirectInteractor"/> that takes
    /// precedence over the ray, so an item the hand touches is grabbed even where the ray misses
    /// it), grip selects (grabs), trigger activates and presses UI, line visuals get a material,
    /// and pointer rays a cursor where they hit a menu or a grabbable item. Interactors, inputs,
    /// materials or reticles assigned in the Inspector are kept.
    /// </summary>
    static class XrControllerDefaults {
        public static void Apply(Transform hand, bool left, Transform head, float nearRadius) {
            if (hand == null) return;
            if (hand.GetComponentInChildren<XRDirectInteractor>(true) == null) AddNearGrab(hand, nearRadius);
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
                    line.sharedMaterial = KitMaterials.Line;
                }
                // A cursor where the pointer meets a menu or a grabbable item, like the Quest's own.
                // The teleport ray gets its landing marker from XrLocomotion.
                bool pointer = visual.TryGetComponent(out XRRayInteractor ray) && !XrLocomotion.IsTeleportInteractor(ray);
                if (pointer && visual.reticle == null && !visual.TryGetComponent(out XrPointerCursor _)) {
                    visual.gameObject.AddComponent<XrPointerCursor>().Init(head);
                }
            }
        }

        /// <summary>
        /// A sphere of <paramref name="radius"/> around the controller that grabs what it overlaps,
        /// grouped with the hand's pointer ray so the near grab wins when both have something.
        /// </summary>
        static void AddNearGrab(Transform hand, float radius) {
            XRRayInteractor ray = null;
            foreach (XRRayInteractor candidate in hand.GetComponentsInChildren<XRRayInteractor>(true)) {
                if (!XrLocomotion.IsTeleportInteractor(candidate)) ray = candidate;
            }
            // Built inactive: the sphere overlap mode must be chosen before XRI's Awake.
            var go = new GameObject("Near Grab");
            go.SetActive(false);
            go.transform.SetParent(hand, false);
            var sphere = go.AddComponent<SphereCollider>();
            sphere.isTrigger = true;
            sphere.radius = radius;
            var direct = go.AddComponent<XRDirectInteractor>();
            direct.improveAccuracyWithSphereCollider = true;
            if (ray != null) direct.interactionLayers = ray.interactionLayers;
            go.SetActive(true);

            if (ray == null || hand.TryGetComponent(out XRInteractionGroup _)) return;
            var group = hand.gameObject.AddComponent<XRInteractionGroup>();
            group.AddGroupMember(direct);
            group.AddGroupMember(ray);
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
