using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Acurati.StarterKit {
    /// <summary>
    /// Buttons for the <see cref="Interactor"/>. Each binding presses one <see cref="InteractionButton"/>
    /// and runs the interaction on it: Interact (E) acts on what the player aims at, with the held
    /// item if the two go together, Use (R) uses the held item, Drop (Q) lets go of it, and Other (F)
    /// takes the rest, such as an object's second action. A key therefore means the same thing
    /// wherever the player is. The HUD shows each
    /// binding's key next to the interaction it runs, for whichever device was used last.
    /// Point and click and the virtual joystick need none of these: the HUD's buttons are tapped instead.
    /// </summary>
    public class InteractorInput : MonoBehaviour {
        /// <summary>An input action and the interaction button it presses.</summary>
        [Serializable]
        public class Binding {
            [SerializeField] InteractionButton _button;
            [SerializeField] InputActionProperty _input;

            public Binding() { }

            public Binding(InteractionButton button, InputAction input) {
                _button = button;
                _input = new InputActionProperty(input);
            }

            public InteractionButton Button => _button;
            public InputActionProperty Input => _input;
        }

        [SerializeField] Interactor _interactor;
        [SerializeField, Tooltip("Each input and the button it presses. A second binding for the same button takes that button's second action. The HUD lists actions in this order.")]
        Binding[] _bindings = {
            new(InteractionButton.Interact, InputActionFactory.Button("Interact", "<Keyboard>/e", "<Mouse>/leftButton", "<Gamepad>/buttonWest",
                InputActionFactory.RightHand + "/{TriggerButton}", InputActionFactory.LeftHand + "/{TriggerButton}")),
            new(InteractionButton.Other, InputActionFactory.Button("Other", "<Keyboard>/f", "<Gamepad>/leftShoulder",
                InputActionFactory.RightHand + "/{SecondaryButton}", InputActionFactory.LeftHand + "/{SecondaryButton}")),
            new(InteractionButton.Use, InputActionFactory.Button("Use", "<Keyboard>/r", "<Gamepad>/rightShoulder",
                InputActionFactory.RightHand + "/{PrimaryButton}", InputActionFactory.LeftHand + "/{PrimaryButton}")),
            // VR has none: the grip lets go.
            new(InteractionButton.Drop, InputActionFactory.Button("Drop", "<Keyboard>/q", "<Gamepad>/buttonNorth")),
        };

        readonly List<InteractionButton> _bindingButtons = new();
        // Per binding, the index in the interactor's Available list of what it runs, or -1.
        int[] _assigned = Array.Empty<int>();
        InputDevice _lastDevice;

        public IReadOnlyList<Binding> Bindings => _bindings;

        void Awake() {
            if (_interactor == null) _interactor = GetComponent<Interactor>();
            KeepOwnHand();
        }

        /// <summary>
        /// Switches off, on the embedded actions, the bindings that belong to the other hand's
        /// interactor: the other VR controller's, and on the left hand's also the keyboard, mouse and
        /// gamepad, which drive the right hand's (the flat screen's). Each hand's trigger then acts for
        /// that hand alone, and both can be pressed together. An action from the game's own asset is
        /// left as it is.
        /// </summary>
        internal void KeepOwnHand() {
            if (_interactor == null) return;
            bool left = _interactor.Hand == Handedness.Left;
            foreach (Binding binding in _bindings) {
                InputAction action = binding.Input.action;
                if (action == null || binding.Input.reference != null) continue;
                for (int i = 0; i < action.bindings.Count; i++) {
                    string path = action.bindings[i].path;
                    if (string.IsNullOrEmpty(path) || action.bindings[i].isComposite) continue;
                    // The right controller, keyboard, mouse and gamepad all belong to the right hand.
                    bool leftBinding = path.Contains("{LeftHand}");
                    if (leftBinding != left) action.ApplyBindingOverride(i, string.Empty);
                }
            }
        }

        void OnEnable() {
            foreach (Binding binding in _bindings) InputActionFactory.Enable(binding.Input);
        }

        void OnDisable() {
            foreach (Binding binding in _bindings) InputActionFactory.Disable(binding.Input);
        }

        void Update() {
            if (_interactor == null || GameplayInput.IsBlocked) return;
            PlayerRig rig = _interactor.Rig;
            if (rig == null || rig.Mode.TapsActions()) return;

            for (int i = 0; i < _bindings.Length; i++) {
                InputAction action = _bindings[i].Input.action;
                if (action == null || !action.WasPressedThisFrame()) continue;
                InputControl control = action.activeControl;
                // A click that frees or grabs a free cursor is not an interaction.
                if (control?.device is Mouse && Cursor.lockState != CursorLockMode.Locked) continue;
                if (control != null) _lastDevice = control.device;
                // Assigned afresh: an interaction run by an earlier binding this frame changes what is offered.
                Assign();
                if (_assigned[i] >= 0) _interactor.Interact(_assigned[i]);
            }
        }

        /// <summary>
        /// The binding that runs interaction <paramref name="index"/> of the interactor's
        /// <see cref="Interactor.Available"/> now, or -1 when none does.
        /// </summary>
        public int BindingOf(int index) {
            if (index < 0) return -1;
            Assign();
            return Array.IndexOf(_assigned, index);
        }

        void Assign() {
            if (_assigned.Length != _bindings.Length) _assigned = new int[_bindings.Length];
            _bindingButtons.Clear();
            foreach (Binding binding in _bindings) _bindingButtons.Add(binding.Button);
            Assign(_interactor != null ? _interactor.Buttons : Array.Empty<InteractionButton>(), _bindingButtons, _assigned);
        }

        /// <summary>
        /// Which action each binding runs. In order, every action takes the first free binding of its
        /// own button, and actions left without one take a free <see cref="InteractionButton.Other"/>
        /// binding. No other button takes an action that is not its own, so with empty hands Use and
        /// Drop stay free rather than taking a third action on the aimed object.
        /// </summary>
        /// <param name="actions">The button of each action on offer, in order (<see cref="Interactor.Buttons"/>).</param>
        /// <param name="bindings">The button of each binding.</param>
        /// <param name="result">Filled per binding with the index of the action it runs, or -1.</param>
        public static void Assign(IReadOnlyList<InteractionButton> actions, IReadOnlyList<InteractionButton> bindings, int[] result) {
            for (int b = 0; b < bindings.Count; b++) result[b] = -1;
            for (int a = 0; a < actions.Count; a++) Take(a, actions[a], bindings, result);
            for (int a = 0; a < actions.Count; a++) {
                if (Array.IndexOf(result, a, 0, bindings.Count) < 0) Take(a, InteractionButton.Other, bindings, result);
            }
        }

        static void Take(int action, InteractionButton button, IReadOnlyList<InteractionButton> bindings, int[] result) {
            for (int b = 0; b < bindings.Count; b++) {
                if (bindings[b] != button || result[b] >= 0) continue;
                result[b] = action;
                return;
            }
        }

        /// <summary>
        /// The key or button of binding <paramref name="binding"/> on the device the player used last
        /// ("E", "X", "Trigger"). Empty when there is none.
        /// </summary>
        public string GetBindingLabel(int binding) {
            if (binding < 0 || binding >= _bindings.Length || _bindings[binding].Input.action == null) return string.Empty;
            InputAction action = _bindings[binding].Input.action;
            PlayerRig rig = _interactor != null ? _interactor.Rig : null;
            // In VR any controller binding; controllers differ, and no headset player uses the keyboard.
            bool vr = rig != null && rig.Mode == PlayerMode.VR;
            InputDevice device = vr ? null : PreferredDevice();
            for (int i = 0; i < action.bindings.Count; i++) {
                InputBinding inputBinding = action.bindings[i];
                if (inputBinding.isComposite || inputBinding.isPartOfComposite) continue;
                if (vr ? !IsXrBinding(inputBinding) : device != null && !BindsTo(inputBinding, device)) continue;
                string label = vr ? XrButtonLabel(inputBinding.effectivePath) : null;
                if (string.IsNullOrEmpty(label)) label = action.GetBindingDisplayString(i, InputBinding.DisplayStringOptions.DontIncludeInteractions);
                if (!string.IsNullOrEmpty(label)) return label;
            }
            return string.Empty;
        }

        /// <summary>Whether the player is on keyboard and mouse now (not a gamepad or a headset).</summary>
        public bool UsesMouse {
            get {
                PlayerRig rig = _interactor != null ? _interactor.Rig : null;
                if (rig != null && rig.Mode == PlayerMode.VR) return false;
                return PreferredDevice() is Keyboard or Mouse;
            }
        }

        InputDevice PreferredDevice() {
            if (_lastDevice != null && _lastDevice.added) return _lastDevice;
            if (Gamepad.current != null && Gamepad.current.lastUpdateTime > (Keyboard.current?.lastUpdateTime ?? 0)) return Gamepad.current;
            return Keyboard.current;
        }

        /// <summary>
        /// A short name for an OpenXR usage binding: "Trigger", and the face buttons as most
        /// controllers print them (A and B on the right, X and Y on the left).
        /// </summary>
        static string XrButtonLabel(string path) {
            bool left = path.Contains("{LeftHand}");
            // Each hand has a trigger and a grip; the face buttons have letters of their own.
            if (path.EndsWith("{TriggerButton}") || path.EndsWith("{Trigger}")) return left ? "L Trigger" : "R Trigger";
            if (path.EndsWith("{GripButton}") || path.EndsWith("{Grip}")) return left ? "L Grip" : "R Grip";
            if (path.EndsWith("{PrimaryButton}")) return left ? "X" : "A";
            if (path.EndsWith("{SecondaryButton}")) return left ? "Y" : "B";
            return null;
        }

        static bool IsXrBinding(InputBinding binding) {
            string path = binding.effectivePath;
            return !string.IsNullOrEmpty(path) && path.StartsWith("<XR");
        }

        static bool BindsTo(InputBinding binding, InputDevice device) {
            string path = binding.effectivePath;
            if (string.IsNullOrEmpty(path)) return false;
            if (device is Keyboard) return path.StartsWith("<Keyboard>");
            if (device is Mouse) return path.StartsWith("<Mouse>") || path.StartsWith("<Keyboard>");
            if (device is Gamepad) return path.StartsWith("<Gamepad>");
            return InputControlPath.TryFindControl(device, path) != null;
        }
    }
}
