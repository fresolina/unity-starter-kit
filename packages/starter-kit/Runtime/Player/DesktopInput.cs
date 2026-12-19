using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Acurati.StarterKit {
    /// <summary>
    /// Mouse and keyboard or gamepad control of a <see cref="CharacterMotor"/>: move, look, sprint,
    /// crouch and jump. Locks the cursor while playing, and while input is blocked by something
    /// that does not need the pointer (a cutscene); frees it while
    /// <see cref="GameplayInput.NeedsCursor"/> (a menu is open).
    /// Every action comes with default bindings and can be pointed at an input actions asset instead.
    /// </summary>
    [AutoStaticsCleanup]
    public partial class DesktopInput : MonoBehaviour {
        [SerializeField] CharacterMotor _motor;

        [SerializeField] InputActionProperty _move = new(InputActionFactory.Move());
        [SerializeField, Tooltip("Pointer delta in pixels; scaled by the mouse sensitivity setting.")]
        InputActionProperty _look = new(InputActionFactory.Value("Look", "Vector2", "<Mouse>/delta"));
        [SerializeField, Tooltip("Stick deflection; scaled by the gamepad look speed setting.")]
        InputActionProperty _lookStick = new(InputActionFactory.Value("Look Stick", "Vector2", "<Gamepad>/rightStick"));
        [SerializeField] InputActionProperty _sprint = new(InputActionFactory.Button("Sprint", "<Keyboard>/leftShift", "<Gamepad>/leftStickPress"));
        [SerializeField] InputActionProperty _crouch = new(InputActionFactory.Button("Crouch", "<Keyboard>/c", "<Keyboard>/leftCtrl", "<Gamepad>/buttonEast"));
        [SerializeField] InputActionProperty _jump = new(InputActionFactory.Button("Jump", "<Keyboard>/space", "<Gamepad>/buttonSouth"));

        [SerializeField, Tooltip("Crouch toggles on each press instead of only while held.")]
        bool _toggleCrouch = true;
        [SerializeField, Tooltip("Lock and hide the cursor while playing.")]
        bool _lockCursor = true;

        bool _cursorWasLocked;
        InputDevice[] _devices;
        bool _restricted;

        public CharacterMotor Motor => _motor;

        /// <summary>
        /// Whether the input moves and turns the motor. The rig turns it off for a cutscene; the
        /// component stays enabled so it keeps the cursor locked meanwhile.
        /// </summary>
        public bool DrivesMotor { get; set; } = true;

        /// <summary>
        /// The devices this input listens to: one local player's gamepad, or keyboard and mouse. Null,
        /// as at start, is every device. Embedded actions only; see
        /// <see cref="InputActionFactory.RestrictToDevices"/> for the rules. A device that is
        /// disconnected is silent, and is the player's again when it comes back. The cursor lock is the
        /// whole screen's and stays as it is: switch Lock Cursor off for a player on a gamepad.
        /// </summary>
        public IReadOnlyList<InputDevice> Devices {
            get => _devices;
            set {
                _devices = value != null ? new List<InputDevice>(value).ToArray() : null;
                ApplyDevices();
            }
        }

        void Awake() {
            if (_motor == null) _motor = GetComponent<CharacterMotor>();
        }

        void OnEnable() {
            // Again each time: devices may have come and gone while this was off.
            ApplyDevices();
            InputSystem.onDeviceChange += OnDeviceChange;
            InputActionFactory.Enable(_move, _look, _lookStick, _sprint, _crouch, _jump);
            GameplayInput.NeedsCursorChanged += OnNeedsCursorChanged;
            OnNeedsCursorChanged(GameplayInput.NeedsCursor);
        }

        void OnDisable() {
            InputSystem.onDeviceChange -= OnDeviceChange;
            InputActionFactory.Disable(_move, _look, _lookStick, _sprint, _crouch, _jump);
            GameplayInput.NeedsCursorChanged -= OnNeedsCursorChanged;
            if (_lockCursor) SetCursorLocked(false);
        }

        void ApplyDevices() {
            if (_devices != null) {
                InputActionFactory.RestrictToDevices(_devices, _move, _look, _lookStick, _sprint, _crouch, _jump);
                _restricted = true;
            } else if (_restricted) {
                InputActionFactory.LiftDeviceRestriction(_move, _look, _lookStick, _sprint, _crouch, _jump);
                _restricted = false;
            }
        }

        // The restriction names devices, and a name changes hands as devices come and go.
        void OnDeviceChange(InputDevice device, InputDeviceChange change) {
            if (_devices != null && change is InputDeviceChange.Added or InputDeviceChange.Removed) ApplyDevices();
        }

        void OnNeedsCursorChanged(bool needsCursor) {
            if (_lockCursor) SetCursorLocked(!needsCursor);
        }

        void Update() {
            if (_motor == null) return;
            // Also while a cutscene blocks input, so a pointer the browser freed is still noticed.
            if (!GameplayInput.NeedsCursor) UpdateCursorLock();
            if (!DrivesMotor || GameplayInput.IsBlocked) return;

            bool sprint = _sprint.action.IsPressed();
            _motor.Move(_move.action.ReadValue<Vector2>(), sprint);

            if (_crouch.action.WasPressedThisFrame()) {
                _motor.IsCrouching = !_toggleCrouch || !_motor.IsCrouching;
            } else if (!_toggleCrouch && _crouch.action.WasReleasedThisFrame()) {
                _motor.IsCrouching = false;
            }
            if (_jump.action.WasPressedThisFrame()) _motor.Jump();

            Vector2 look = Vector2.zero;
            // A free cursor moving over the window is not looking around.
            if (!_lockCursor || Cursor.lockState == CursorLockMode.Locked) {
                look += _look.action.ReadValue<Vector2>() * StarterKitSettings.MouseSensitivity.Value;
            }
            look += _lookStick.action.ReadValue<Vector2>() * (StarterKitSettings.GamepadLookSpeed.Value * Time.deltaTime);
            if (StarterKitSettings.InvertY.Value) look.y = -look.y;
            _motor.Look(look.x, look.y);
        }

        void UpdateCursorLock() {
            if (!_lockCursor) return;
            bool locked = Cursor.lockState == CursorLockMode.Locked;
            // Browsers release the pointer lock on Escape (the game never sees the key) and only
            // grant it again from a click, so re-lock on the next click rather than every frame.
            if (!locked && Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame) {
                SetCursorLocked(true);
                locked = _cursorWasLocked;
            }
            if (_cursorWasLocked && !locked) CursorLockLost?.Invoke();
            _cursorWasLocked = locked;
        }

        void SetCursorLocked(bool locked) {
            // A browser refuses to lock the pointer while something else has the focus (its console or address bar,
            // another window), and Unity's loader shows the refusal as an error popup. The cursor stays free then, and
            // the next click, which also gives the page the focus, locks it (UpdateCursorLock).
            if (locked && !PageHasFocus) locked = false;
            Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !locked;
            _cursorWasLocked = locked;
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        // Not Application.isFocused: it follows focus events, and the page may never have had the focus.
        static bool PageHasFocus => StarterKitPage_HasFocus() != 0;

        [DllImport("__Internal")] static extern int StarterKitPage_HasFocus();
#else
        static bool PageHasFocus => true;
#endif

        /// <summary>
        /// Raised when the cursor was freed by something other than the game, such as the browser
        /// on Escape. The <see cref="SettingsMenu"/> opens on it in web builds.
        /// </summary>
        public static event System.Action CursorLockLost;
    }
}
