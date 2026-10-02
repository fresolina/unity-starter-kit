using UnityEngine.InputSystem;

namespace Lotec.StarterKit {
    /// <summary>
    /// Builds the default actions the kit's components embed in their
    /// <see cref="InputActionProperty"/> fields, and enables or disables a set of them. Embedded
    /// actions keep components working without an input actions asset; switch a field to "Use
    /// Reference" in the Inspector to drive it from the game's own asset instead.
    /// </summary>
    public static class InputActionFactory {
        // OpenXR names the controller's buttons through these usages, for every vendor's controller.
        public const string LeftHand = "<XRController>{LeftHand}";
        public const string RightHand = "<XRController>{RightHand}";

        public static InputAction Button(string name, params string[] bindings) {
            var action = new InputAction(name, InputActionType.Button);
            foreach (string path in bindings) action.AddBinding(path);
            return action;
        }

        public static InputAction Value(string name, string controlType, params string[] bindings) {
            var action = new InputAction(name, InputActionType.Value, expectedControlType: controlType);
            foreach (string path in bindings) action.AddBinding(path);
            return action;
        }

        public static InputAction PassThrough(string name, string controlType, params string[] bindings) {
            var action = new InputAction(name, InputActionType.PassThrough, expectedControlType: controlType);
            foreach (string path in bindings) action.AddBinding(path);
            return action;
        }

        /// <summary>WASD, arrow keys and the left gamepad stick.</summary>
        public static InputAction Move() {
            var action = new InputAction("Move", InputActionType.Value, expectedControlType: "Vector2");
            action.AddCompositeBinding("2DVector")
                .With("Up", "<Keyboard>/w")
                .With("Down", "<Keyboard>/s")
                .With("Left", "<Keyboard>/a")
                .With("Right", "<Keyboard>/d");
            action.AddCompositeBinding("2DVector")
                .With("Up", "<Keyboard>/upArrow")
                .With("Down", "<Keyboard>/downArrow")
                .With("Left", "<Keyboard>/leftArrow")
                .With("Right", "<Keyboard>/rightArrow");
            action.AddBinding("<Gamepad>/leftStick");
            return action;
        }

        public static void Enable(params InputActionProperty[] actions) {
            foreach (InputActionProperty property in actions) property.action?.Enable();
        }

        /// <summary>
        /// Disables embedded actions only. An action from a shared asset may be in use elsewhere,
        /// so it is left as it is.
        /// </summary>
        public static void Disable(params InputActionProperty[] actions) {
            foreach (InputActionProperty property in actions) {
                if (property.reference == null) property.action?.Disable();
            }
        }
    }
}
