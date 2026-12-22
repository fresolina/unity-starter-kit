using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Utilities;

namespace Acurati.StarterKit {
    /// <summary>
    /// Builds the default actions the kit's components embed in their
    /// <see cref="InputActionProperty"/> fields, and enables or disables a set of them. Embedded
    /// actions keep components working without an input actions asset; switch a field to "Use
    /// Reference" in the Inspector to drive it from the game's own asset instead.
    /// <para>
    /// Embedded actions listen to every device: two gamepads both drive them. For local multiplayer,
    /// <see cref="RestrictToDevices"/> gives a component's actions to one player's devices.
    /// </para>
    /// </summary>
    public static class InputActionFactory {
        // OpenXR names the controller's buttons through these usages, for every vendor's controller.
        public const string LeftHand = "<XRController>{LeftHand}";
        public const string RightHand = "<XRController>{RightHand}";

        public static InputAction Button(string name, params string[] bindings) =>
            Create(name, InputActionType.Button, null, bindings);

        public static InputAction Value(string name, string controlType, params string[] bindings) =>
            Create(name, InputActionType.Value, controlType, bindings);

        public static InputAction PassThrough(string name, string controlType, params string[] bindings) =>
            Create(name, InputActionType.PassThrough, controlType, bindings);

        static InputAction Create(string name, InputActionType type, string controlType, string[] bindings) {
            var action = new InputAction(name, type, expectedControlType: controlType);
            foreach (string path in bindings) action.AddBinding(path);
            return Finished(action);
        }

        /// <summary>
        /// The action as a component's field initialiser must hand it over. Adding bindings makes the
        /// input system keep a list of them beside the one that is serialized, and Unity, which fills
        /// in a component after its initialisers ran, replaces the serialized list only: the action
        /// would go on listening to the default keys, whatever the Inspector says. A clone has no
        /// second list yet, and makes it from the serialized one when it is first used.
        /// </summary>
        static InputAction Finished(InputAction action) => action.Clone();

        /// <summary>WASD, arrow keys and the left gamepad stick.</summary>
        public static InputAction Move() {
            var action = new InputAction("Move", InputActionType.Value, expectedControlType: "Vector2");
            AddVector2Composite(action, "<Keyboard>/w", "<Keyboard>/s", "<Keyboard>/a", "<Keyboard>/d");
            AddVector2Composite(action, "<Keyboard>/upArrow", "<Keyboard>/downArrow", "<Keyboard>/leftArrow", "<Keyboard>/rightArrow");
            action.AddBinding("<Gamepad>/leftStick");
            return Finished(action);
        }

        /// <summary>Steering from -1 (left) to 1 (right): A and D, the left and right arrows, and the left gamepad stick sideways.</summary>
        public static InputAction Steer() {
            var action = new InputAction("Steer", InputActionType.Value, expectedControlType: "Axis");
            AddAxisComposite(action, "<Keyboard>/a", "<Keyboard>/d");
            AddAxisComposite(action, "<Keyboard>/leftArrow", "<Keyboard>/rightArrow");
            action.AddBinding("<Gamepad>/leftStick/x");
            return Finished(action);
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

        /// <summary>
        /// Adds an axis composite from two buttons: <paramref name="negative"/> gives -1 and
        /// <paramref name="positive"/> 1, and both together 0. Built from plain bindings, as
        /// <see cref="AddVector2Composite"/> is.
        /// </summary>
        public static void AddAxisComposite(InputAction action, string negative, string positive) {
            action.AddBinding(new InputBinding { name = "1DAxis", path = "1DAxis", isComposite = true });
            action.AddBinding(new InputBinding { name = "Negative", path = negative, isPartOfComposite = true });
            action.AddBinding(new InputBinding { name = "Positive", path = positive, isPartOfComposite = true });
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

        /// <summary>
        /// Makes embedded actions listen to <paramref name="devices"/> alone: one local player's
        /// gamepad, or keyboard and mouse. Every binding is pointed at its control on the first of the
        /// devices that has it, and a binding none of them has is switched off, so an empty list
        /// silences the actions. Works on enabled actions; <see cref="LiftDeviceRestriction"/> undoes it.
        /// <para>
        /// It is done with binding overrides, the Input System's way for an action that is not in an
        /// action map (only a map or an asset has a device list). So it replaces the overrides the
        /// actions had. Where two of the devices have a binding's control (two gamepads for one
        /// player), the first one gets it. An action switched to "Use Reference" belongs to a shared
        /// asset and is left alone: restrict that asset with its own <c>devices</c>.
        /// </para>
        /// <para>
        /// An override can only name a device, and a name is a device's while it is connected: one
        /// that is removed counts as absent here, the next device to be added may take its name, and
        /// it may come back under another. So call this again, with the same devices, whenever
        /// <c>InputSystem.onDeviceChange</c> reports a device added or removed. That costs nothing for
        /// the bindings that stay as they are. <see cref="VehicleInput"/> and
        /// <see cref="DesktopInput"/> do it themselves.
        /// </para>
        /// </summary>
        public static void RestrictToDevices(IReadOnlyList<InputDevice> devices, params InputActionProperty[] actions) {
            if (devices == null) throw new ArgumentNullException(nameof(devices));
            foreach (InputActionProperty property in actions) {
                InputAction action = property.action;
                if (action == null || property.reference != null) continue;
                ReadOnlyArray<InputBinding> bindings = action.bindings;
                for (int i = 0; i < bindings.Count; i++) {
                    InputBinding binding = bindings[i];
                    // A composite's own entry names its kind, not a control; its parts are bindings like any other.
                    if (binding.isComposite || string.IsNullOrEmpty(binding.path)) continue;
                    string path = PathOn(devices, binding.path);
                    // Every override resolves the action's bindings anew, which one that changes nothing need not.
                    if (binding.overridePath != path) action.ApplyBindingOverride(i, path);
                }
            }
        }

        /// <summary>
        /// Makes embedded actions listen to every device again, after <see cref="RestrictToDevices"/>.
        /// It removes every binding override on them.
        /// </summary>
        public static void LiftDeviceRestriction(params InputActionProperty[] actions) {
            foreach (InputActionProperty property in actions) {
                if (property.reference == null) property.action?.RemoveAllBindingOverrides();
            }
        }

        /// <summary>The path of the control <paramref name="path"/> binds on the first connected device that has it; empty, which binds nothing, when none has.</summary>
        static string PathOn(IReadOnlyList<InputDevice> devices, string path) {
            for (int i = 0; i < devices.Count; i++) {
                InputDevice device = devices[i];
                // A removed device's name may by now be another device's.
                if (device == null || !device.added) continue;
                InputControl control = InputControlPath.TryFindControl(device, path);
                if (control != null) return PathOf(control);
            }
            return string.Empty;
        }

        /// <summary>
        /// The control's own path, with a backslash before whatever in its device's name a path would
        /// read as syntax: a device can be named anything ("Pad 1/2"), and would otherwise not be found.
        /// </summary>
        static string PathOf(InputControl control) {
            InputDevice device = control.device;
            string name = device.name;
            StringBuilder escaped = null;
            for (int i = 0; i < name.Length; i++) {
                char c = name[i];
                bool syntax = c is '\\' or '/' or '*' or '<' or '{' or '#';
                if (syntax && escaped == null) escaped = new StringBuilder("/").Append(name, 0, i);
                if (escaped == null) continue;
                if (syntax) escaped.Append('\\');
                escaped.Append(c);
            }
            if (escaped == null) return control.path;
            // The rest, from the device down, is made of the layout's own control names.
            int rest = device.path.Length;
            return escaped.Append(control.path, rest, control.path.Length - rest).ToString();
        }
    }
}
