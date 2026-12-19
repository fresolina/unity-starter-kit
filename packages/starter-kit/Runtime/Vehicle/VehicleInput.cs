using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Acurati.StarterKit {
    /// <summary>
    /// The driving controls: steering, throttle and brake as values to read, and two buttons, Use
    /// (a pickup, a horn) and Reset (back on the track), each as an event and as a press that is kept
    /// until the game takes it. It moves nothing: the game's own vehicle code reads it, in
    /// <c>FixedUpdate</c> if it likes, where a tap between two physics steps would otherwise be missed.
    /// <para>
    /// Everything reads neutral while <see cref="GameplayInput.IsBlocked"/> (a menu is open) and
    /// while its <see cref="VehicleRig"/> has control switched off (a cutscene, the countdown).
    /// Every action comes with default bindings and can be pointed at an input actions asset
    /// instead. For local multiplayer, <see cref="Devices"/> gives it to one player's gamepad.
    /// </para>
    /// </summary>
    public class VehicleInput : MonoBehaviour {
        [SerializeField, Tooltip("The rig whose control this input follows: it reads neutral while the rig's control is off. Defaults to the Vehicle Rig on this object or a parent; with none, only an open menu pauses it.")]
        VehicleRig _rig;

        [SerializeField, Tooltip("From -1, full left, to 1, full right.")]
        InputActionProperty _steer = new(InputActionFactory.Steer());
        [SerializeField, Tooltip("From 0 to 1.")]
        InputActionProperty _throttle = new(InputActionFactory.Value("Throttle", "Axis", "<Keyboard>/w", "<Keyboard>/upArrow", "<Gamepad>/rightTrigger"));
        [SerializeField, Tooltip("From 0 to 1. Whether braking at a standstill reverses is up to the game.")]
        InputActionProperty _brake = new(InputActionFactory.Value("Brake", "Axis", "<Keyboard>/s", "<Keyboard>/downArrow", "<Gamepad>/leftTrigger"));
        [SerializeField, Tooltip("A button for what the game gives it: firing a pickup, a horn.")]
        InputActionProperty _use = new(InputActionFactory.Button("Use", "<Keyboard>/space", "<Gamepad>/buttonWest"));
        [SerializeField, Tooltip("A button for putting the vehicle back on the track.")]
        InputActionProperty _reset = new(InputActionFactory.Button("Reset", "<Keyboard>/r", "<Gamepad>/buttonNorth"));

        InputDevice[] _devices;
        bool _restricted;
        bool _listening;
        bool _usePressed;
        bool _resetPressed;

        /// <summary>From -1, full left, to 1, full right.</summary>
        public float Steer => Read(_steer, -1f);
        /// <summary>From 0 to 1.</summary>
        public float Throttle => Read(_throttle, 0f);
        /// <summary>From 0 to 1.</summary>
        public float Brake => Read(_brake, 0f);

        /// <summary>
        /// Whether the input is paused: a menu or cutscene blocks gameplay input, or the rig's control
        /// is off. Everything reads neutral meanwhile, and presses are dropped rather than kept.
        /// </summary>
        public bool IsPaused => GameplayInput.IsBlocked || (_rig != null && !_rig.ControlEnabled);

        /// <summary>Raised when Use is pressed, as the input system takes it in (before <c>Update</c>).</summary>
        public event Action UsePressed;
        /// <summary>Raised when Reset is pressed, as the input system takes it in (before <c>Update</c>).</summary>
        public event Action ResetPressed;

        /// <summary>
        /// Whether Use was pressed since this was last asked. The press is kept until asked for, so
        /// code that asks in <c>FixedUpdate</c> gets every tap, once. Ask from one place only.
        /// </summary>
        public bool ConsumeUse() => Consume(ref _usePressed);

        /// <summary>Whether Reset was pressed since this was last asked; see <see cref="ConsumeUse"/>.</summary>
        public bool ConsumeReset() => Consume(ref _resetPressed);

        /// <summary>
        /// The devices this input listens to: one local player's gamepad, or keyboard. Null, as at
        /// start, is every device; an empty list is none. Embedded actions only; see
        /// <see cref="InputActionFactory.RestrictToDevices"/> for the rules. A device that is
        /// disconnected is silent, and is the player's again when it comes back; set this again when
        /// the player gets another device in its place.
        /// </summary>
        public IReadOnlyList<InputDevice> Devices {
            get => _devices;
            set {
                _devices = value != null ? new List<InputDevice>(value).ToArray() : null;
                ApplyDevices();
            }
        }

        void OnEnable() => Listen();
        void OnDisable() => StopListening();

        /// <summary>Enables the actions and takes their presses; what <c>OnEnable</c> does.</summary>
        internal void Listen() {
            if (_listening) return;
            _listening = true;
            if (_rig == null) _rig = GetComponentInParent<VehicleRig>(true);
            // Again each time: devices may have come and gone while this was off.
            ApplyDevices();
            InputSystem.onDeviceChange += OnDeviceChange;
            if (_use.action != null) _use.action.performed += OnUse;
            if (_reset.action != null) _reset.action.performed += OnReset;
            InputActionFactory.Enable(_steer, _throttle, _brake, _use, _reset);
        }

        internal void StopListening() {
            if (!_listening) return;
            _listening = false;
            InputSystem.onDeviceChange -= OnDeviceChange;
            if (_use.action != null) _use.action.performed -= OnUse;
            if (_reset.action != null) _reset.action.performed -= OnReset;
            InputActionFactory.Disable(_steer, _throttle, _brake, _use, _reset);
            _usePressed = false;
            _resetPressed = false;
        }

        void ApplyDevices() {
            if (_devices != null) {
                InputActionFactory.RestrictToDevices(_devices, _steer, _throttle, _brake, _use, _reset);
                _restricted = true;
            } else if (_restricted) {
                InputActionFactory.LiftDeviceRestriction(_steer, _throttle, _brake, _use, _reset);
                _restricted = false;
            }
        }

        // The restriction names devices, and a name changes hands as devices come and go.
        void OnDeviceChange(InputDevice device, InputDeviceChange change) {
            if (_devices != null && change is InputDeviceChange.Added or InputDeviceChange.Removed) ApplyDevices();
        }

        void OnUse(InputAction.CallbackContext _) {
            if (IsPaused) return;
            _usePressed = true;
            UsePressed?.Invoke();
        }

        void OnReset(InputAction.CallbackContext _) {
            if (IsPaused) return;
            _resetPressed = true;
            ResetPressed?.Invoke();
        }

        bool Consume(ref bool pressed) {
            bool was = pressed && !IsPaused;
            pressed = false;
            return was;
        }

        float Read(InputActionProperty property, float min) {
            InputAction action = property.action;
            if (action == null || IsPaused) return 0f;
            return Mathf.Clamp(action.ReadValue<float>(), min, 1f);
        }
    }
}
