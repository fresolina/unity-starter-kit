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
            AddVector2Composite(action, "<Keyboard>/w", "<Keyboard>/s", "<Keyboard>/a", "<Keyboard>/d");
            AddVector2Composite(action, "<Keyboard>/upArrow", "<Keyboard>/downArrow", "<Keyboard>/leftArrow", "<Keyboard>/rightArrow");
            action.AddBinding("<Gamepad>/leftStick");
            return action;
        }

        /// <summary>
        /// Adds a 2D vector composite from four buttons. Built from plain bindings because
        /// <c>CompositeSyntax.With</c> reaches into the input system, which throws while Unity
        /// deserialises a component, where field initialisers run.
        /// </summary>
        public static void AddVector2Composite(InputAction action, string up, string down, string left, string right) {
            action.AddBinding(new InputBinding { name = "2DVector", path = "2DVector", isComposite = true });
            action.AddBinding(new InputBinding { name = "Up", path = up, isPartOfComposite = true });
            action.AddBinding(new InputBinding { name = "Down", path = down, isPartOfComposite = true });
            action.AddBinding(new InputBinding { name = "Left", path = left, isPartOfComposite = true });
            action.AddBinding(new InputBinding { name = "Right", path = right, isPartOfComposite = true });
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
