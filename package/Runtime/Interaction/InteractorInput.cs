using UnityEngine;
using UnityEngine.InputSystem;

namespace Lotec.StarterKit {
    /// <summary>
    /// Buttons for the <see cref="Interactor"/>: the first action triggers the first available
    /// interaction, the second the second, and so on. The HUD shows each button's current binding
    /// next to the interaction it triggers, for whichever device was used last.
    /// Point and click needs none of these: the HUD's buttons are tapped instead.
    /// </summary>
    public class InteractorInput : MonoBehaviour {
        [SerializeField] Interactor _interactor;
        [SerializeField] InputActionProperty[] _actions = {
            new(InputActionFactory.Button("Interact 1", "<Keyboard>/e", "<Mouse>/leftButton", "<Gamepad>/buttonWest",
                InputActionFactory.RightHand + "/{TriggerButton}", InputActionFactory.LeftHand + "/{TriggerButton}")),
            new(InputActionFactory.Button("Interact 2", "<Keyboard>/q", "<Gamepad>/buttonNorth",
                InputActionFactory.RightHand + "/{PrimaryButton}")),
            new(InputActionFactory.Button("Interact 3", "<Keyboard>/r", "<Gamepad>/rightShoulder",
                InputActionFactory.RightHand + "/{SecondaryButton}")),
            new(InputActionFactory.Button("Interact 4", "<Keyboard>/f", "<Gamepad>/leftShoulder",
                InputActionFactory.LeftHand + "/{PrimaryButton}")),
        };

        InputDevice _lastDevice;

        public int ActionCount => _actions.Length;

        void Awake() {
            if (_interactor == null) _interactor = GetComponent<Interactor>();
        }

        void OnEnable() {
            InputActionFactory.Enable(_actions);
        }

        void OnDisable() {
            InputActionFactory.Disable(_actions);
        }

        void Update() {
            if (_interactor == null || GameplayInput.IsBlocked) return;
            PlayerRig rig = _interactor.Rig;
            if (rig == null || rig.Mode == PlayerMode.PointAndClick) return;

            for (int i = 0; i < _actions.Length; i++) {
                InputAction action = _actions[i].action;
                if (action == null || !action.WasPressedThisFrame()) continue;
                InputControl control = action.activeControl;
                // A click that frees or grabs a free cursor is not an interaction.
                if (control?.device is Mouse && Cursor.lockState != CursorLockMode.Locked) continue;
                if (control != null) _lastDevice = control.device;
                _interactor.Interact(i);
            }
        }

        /// <summary>
        /// The key or button that triggers interaction <paramref name="index"/>, on the device the
        /// player used last ("E", "X", "Trigger"). Empty when there is none.
        /// </summary>
        public string GetBindingLabel(int index) {
            if (index < 0 || index >= _actions.Length || _actions[index].action == null) return string.Empty;
            InputAction action = _actions[index].action;
            PlayerRig rig = _interactor != null ? _interactor.Rig : null;
            // In VR any controller binding; controllers differ, and no headset player uses the keyboard.
            bool vr = rig != null && rig.Mode == PlayerMode.VR;
            InputDevice device = vr ? null : PreferredDevice();
            for (int i = 0; i < action.bindings.Count; i++) {
                InputBinding binding = action.bindings[i];
                if (binding.isComposite || binding.isPartOfComposite) continue;
                if (vr ? !IsXrBinding(binding) : device != null && !BindsTo(binding, device)) continue;
                string label = vr ? XrButtonLabel(binding.effectivePath) : null;
                if (string.IsNullOrEmpty(label)) label = action.GetBindingDisplayString(i, InputBinding.DisplayStringOptions.DontIncludeInteractions);
                if (!string.IsNullOrEmpty(label)) return label;
            }
            return string.Empty;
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
            if (path.EndsWith("{TriggerButton}") || path.EndsWith("{Trigger}")) return "Trigger";
            if (path.EndsWith("{GripButton}") || path.EndsWith("{Grip}")) return "Grip";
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
