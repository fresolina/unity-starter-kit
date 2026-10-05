using UnityEngine;
using UnityEngine.InputSystem;

namespace Lotec.StarterKit {
    /// <summary>
    /// Mouse and keyboard or gamepad control of a <see cref="CharacterMotor"/>: move, look, sprint,
    /// crouch and jump. Locks the cursor while playing and frees it while
    /// <see cref="GameplayInput.IsBlocked"/> (a menu is open).
    /// Every action comes with default bindings and can be pointed at an input actions asset instead.
    /// </summary>
    public class DesktopInput : MonoBehaviour {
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

        public CharacterMotor Motor => _motor;

        void Awake() {
            if (_motor == null) _motor = GetComponent<CharacterMotor>();
        }

        void OnEnable() {
            InputActionFactory.Enable(_move, _look, _lookStick, _sprint, _crouch, _jump);
            GameplayInput.BlockedChanged += OnBlockedChanged;
            OnBlockedChanged(GameplayInput.IsBlocked);
        }

        void OnDisable() {
            InputActionFactory.Disable(_move, _look, _lookStick, _sprint, _crouch, _jump);
            GameplayInput.BlockedChanged -= OnBlockedChanged;
            if (_lockCursor) SetCursorLocked(false);
        }

        void OnBlockedChanged(bool blocked) {
            if (_lockCursor) SetCursorLocked(!blocked);
        }

        void Update() {
            if (_motor == null || GameplayInput.IsBlocked) return;

            UpdateCursorLock();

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
                locked = true;
            }
            if (_cursorWasLocked && !locked) CursorLockLost?.Invoke();
            _cursorWasLocked = locked;
        }

        void SetCursorLocked(bool locked) {
            Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !locked;
            _cursorWasLocked = locked;
        }

        /// <summary>
        /// Raised when the cursor was freed by something other than the game, such as the browser
        /// on Escape. The <see cref="SettingsMenu"/> opens on it in web builds.
        /// </summary>
        public static event System.Action CursorLockLost;
    }
}
