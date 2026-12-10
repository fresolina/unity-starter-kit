using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace Acurati.StarterKit {
    /// <summary>
    /// Touch control of a <see cref="CharacterMotor"/> with a virtual joystick, for phones and
    /// tablets: a thumb put down on the left of the screen becomes a stick that walks, pushed well
    /// past its ring it sprints, and a finger dragged anywhere else looks around. The player aims
    /// with the screen centre. The <see cref="PlayerHud"/> draws the stick, the jump and crouch
    /// buttons and the actions to tap.
    /// </summary>
    public class VirtualJoystickInput : MonoBehaviour {
        [SerializeField] CharacterMotor _motor;

        [Header("Stick")]
        [SerializeField, Min(10f), Tooltip("Radius of the stick's ring in pixels, on a screen whose shorter side is 1080 pixels.")]
        float _stickRadius = 130f;
        [SerializeField, Range(0f, 0.9f), Tooltip("Part of the radius the thumb can move before the player walks.")]
        float _deadZone = 0.15f;
        [SerializeField, Tooltip("Pushed this many radii from where it started, the stick sprints. 0 never sprints.")]
        float _sprintDistance = 1.6f;
        [SerializeField, Range(0f, 1f), Tooltip("Part of the screen's width, from the left, where a touch becomes the stick.")]
        float _stickArea = 0.5f;

        const int None = -1;

        readonly Dictionary<int, Vector2> _lookTouches = new();
        readonly List<int> _lifted = new();
        readonly HashSet<int> _down = new();
        int _stickTouch = None;
        Vector2 _stickOrigin;
        Vector2 _stickPosition;

        public CharacterMotor Motor => _motor;
        /// <summary>Whether a thumb is on the stick.</summary>
        public bool IsStickHeld => _stickTouch != None;
        /// <summary>Where the stick was put down, in screen pixels. Only while <see cref="IsStickHeld"/>.</summary>
        public Vector2 StickOrigin => _stickOrigin;
        /// <summary>The ring's radius in screen pixels.</summary>
        public float StickRadius => _stickRadius * Mathf.Min(Screen.width, Screen.height) / 1080f;
        /// <summary>The thumb's offset from <see cref="StickOrigin"/> in radii, no longer than 1: where the knob is.</summary>
        public Vector2 Knob => IsStickHeld ? Vector2.ClampMagnitude(Offset, 1f) : Vector2.zero;

        /// <summary>What the stick asks for: x = strafe, y = forward, no longer than 1. Zero in the dead zone.</summary>
        public Vector2 Move {
            get {
                if (!IsStickHeld) return Vector2.zero;
                Vector2 offset = Offset;
                float length = offset.magnitude;
                if (length <= _deadZone) return Vector2.zero;
                return offset / length * Mathf.Clamp01((length - _deadZone) / (1f - _deadZone));
            }
        }

        public bool IsSprinting => IsStickHeld && _sprintDistance > 0f && Offset.magnitude >= _sprintDistance;

        Vector2 Offset => (_stickPosition - _stickOrigin) / Mathf.Max(1f, StickRadius);

        void Awake() {
            if (_motor == null) _motor = GetComponent<CharacterMotor>();
        }

        void OnDisable() => ReleaseAll();

        void Update() {
            if (_motor == null) return;
            if (GameplayInput.IsBlocked) {
                ReleaseAll();
                return;
            }
            ReadTouches();
            if (IsStickHeld) _motor.Move(Move, IsSprinting);
        }

        /// <summary>Jumps, as the jump button does.</summary>
        public void Jump() {
            if (_motor != null && !GameplayInput.IsBlocked) _motor.Jump();
        }

        /// <summary>Crouches or stands up, as the crouch button does.</summary>
        public void ToggleCrouch() {
            if (_motor != null && !GameplayInput.IsBlocked) _motor.IsCrouching = !_motor.IsCrouching;
        }

        void ReadTouches() {
            Touchscreen screen = Touchscreen.current;
            _down.Clear();
            if (screen != null) {
                foreach (TouchControl touch in screen.touches) {
                    if (!touch.press.isPressed) continue;
                    int id = touch.touchId.ReadValue();
                    Vector2 position = touch.position.ReadValue();
                    _down.Add(id);
                    if (IsTracked(id)) MoveTouch(id, position);
                    // A touch on a button, or one that began while input was blocked, stays out.
                    else if (touch.press.wasPressedThisFrame && !IsOverUi(id)) BeginTouch(id, position);
                }
            }
            _lifted.Clear();
            if (IsStickHeld && !_down.Contains(_stickTouch)) _lifted.Add(_stickTouch);
            foreach (int id in _lookTouches.Keys) {
                if (!_down.Contains(id)) _lifted.Add(id);
            }
            foreach (int id in _lifted) EndTouch(id);
        }

        bool IsTracked(int id) => id == _stickTouch || _lookTouches.ContainsKey(id);

        /// <summary>A finger put down on the world, at a position in screen pixels.</summary>
        internal void BeginTouch(int id, Vector2 position) {
            if (!IsStickHeld && position.x < Screen.width * _stickArea) {
                _stickTouch = id;
                _stickOrigin = _stickPosition = position;
            } else {
                _lookTouches[id] = position;
            }
        }

        internal void MoveTouch(int id, Vector2 position) {
            if (id == _stickTouch) {
                _stickPosition = position;
            } else if (_lookTouches.TryGetValue(id, out Vector2 last)) {
                _lookTouches[id] = position;
                Look(position - last);
            }
        }

        internal void EndTouch(int id) {
            if (id == _stickTouch) _stickTouch = None;
            else _lookTouches.Remove(id);
        }

        void ReleaseAll() {
            _stickTouch = None;
            _lookTouches.Clear();
        }

        void Look(Vector2 delta) {
            if (_motor == null) return;
            // As a stick, not as point and click's dragging of the world: moving right turns right, moving up looks up.
            float degreesPerPixel = StarterKitSettings.DragLookSpeed.Value / Mathf.Max(1, Screen.height);
            float pitch = delta.y * degreesPerPixel;
            if (StarterKitSettings.InvertY.Value) pitch = -pitch;
            _motor.Look(delta.x * degreesPerPixel, pitch);
        }

        static bool IsOverUi(int touchId) {
            EventSystem eventSystem = EventSystem.current;
            return eventSystem != null && eventSystem.IsPointerOverGameObject(touchId);
        }
    }
}
