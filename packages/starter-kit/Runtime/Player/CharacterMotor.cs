using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// First-person body on a <see cref="CharacterController"/>: walks, sprints, crouches, jumps,
    /// falls, and turns. Yaw turns this transform; pitch tilts <see cref="Head"/>.
    /// Input components drive it (<see cref="DesktopInput"/>, <see cref="PointAndClickInput"/>,
    /// <see cref="VirtualJoystickInput"/>), so
    /// the same body serves every flat-screen control scheme, and an AI or network driver can too.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    public class CharacterMotor : MonoBehaviour {
        [SerializeField, Tooltip("Pitch pivot at eye height; usually holds the camera.")]
        Transform _head;

        [Header("Movement")]
        [SerializeField, Min(0f)] float _walkSpeed = 3.5f;
        [SerializeField, Min(1f)] float _sprintMultiplier = 1.7f;
        [SerializeField, Min(0f), Tooltip("Speed change per second; lower feels heavier.")]
        float _acceleration = 25f;
        [SerializeField, Min(0f), Tooltip("0 disables jumping.")]
        float _jumpHeight = 1f;

        [Header("Height")]
        [SerializeField, Min(0.5f)] float _standingHeight = 1.8f;
        [SerializeField, Min(0.5f)] float _crouchingHeight = 1.1f;
        [SerializeField, Min(0f), Tooltip("Eyes sit this far below the top of the capsule.")]
        float _eyeOffset = 0.1f;
        [SerializeField, Min(0.1f), Tooltip("Metres per second the capsule grows or shrinks.")]
        float _crouchSpeed = 4f;

        [Header("Look")]
        [SerializeField, Range(0f, 90f)] float _maxPitch = 85f;

        CharacterController _controller;
        Vector3 _desiredVelocity;
        Vector3 _planarVelocity;
        float _verticalVelocity;
        float _pitch;
        float _height;
        bool _jumpRequested;
        bool _frozen;

        public Transform Head => _head;
        public CharacterController Controller => _controller;
        public bool IsGrounded => _controller.isGrounded;
        public bool IsCrouching { get; set; }
        public bool CanJump => _jumpHeight > 0f;
        public float WalkSpeed { get => _walkSpeed; set => _walkSpeed = Mathf.Max(0f, value); }
        public float Pitch => _pitch;
        public float Yaw => transform.eulerAngles.y;
        public Vector3 Velocity => _planarVelocity + Vector3.up * _verticalVelocity;
        public float EyeHeight => _height - _eyeOffset;
        public float StandingEyeHeight => _standingHeight - _eyeOffset;

        /// <summary>
        /// Stops movement and gravity, for cutscenes and menus. Turning still works so that the
        /// view can be set while frozen.
        /// </summary>
        public bool Frozen {
            get => _frozen;
            set {
                _frozen = value;
                if (!value) return;
                _desiredVelocity = Vector3.zero;
                _planarVelocity = Vector3.zero;
                _verticalVelocity = 0f;
            }
        }

        void Awake() {
            _controller = GetComponent<CharacterController>();
            _height = _standingHeight;
            ApplyHeight();
        }

        /// <summary>
        /// Moves relative to the body's heading this frame. <paramref name="input"/> is x = strafe,
        /// y = forward, each -1..1.
        /// </summary>
        public void Move(Vector2 input, bool sprint = false) {
            input = Vector2.ClampMagnitude(input, 1f);
            Vector3 local = new(input.x, 0f, input.y);
            MoveWorld(transform.TransformDirection(local), sprint);
        }

        /// <summary>Moves along a world direction this frame; its length (0..1) scales the speed.</summary>
        public void MoveWorld(Vector3 direction, bool sprint = false) {
            direction.y = 0f;
            direction = Vector3.ClampMagnitude(direction, 1f);
            float speed = _walkSpeed * (sprint && !IsCrouching ? _sprintMultiplier : 1f);
            _desiredVelocity = direction * speed;
        }

        /// <summary>Turns by degrees: yaw turns the body, pitch tilts the head (positive looks up).</summary>
        public void Look(float yawDegrees, float pitchDegrees) {
            if (yawDegrees != 0f) transform.Rotate(0f, yawDegrees, 0f, Space.World);
            SetPitch(_pitch + pitchDegrees);
        }

        public void SetPitch(float pitch) {
            _pitch = Mathf.Clamp(pitch, -_maxPitch, _maxPitch);
            if (_head != null) _head.localRotation = Quaternion.Euler(-_pitch, 0f, 0f);
        }

        public void Jump() {
            if (CanJump) _jumpRequested = true;
        }

        /// <summary>Places the body with its feet on <paramref name="feetPosition"/>.</summary>
        public void Teleport(Vector3 feetPosition, float yaw) {
            // A CharacterController overrides transform changes until it is re-enabled.
            bool wasEnabled = _controller.enabled;
            _controller.enabled = false;
            transform.SetPositionAndRotation(feetPosition, Quaternion.Euler(0f, yaw, 0f));
            _controller.enabled = wasEnabled;
            _planarVelocity = Vector3.zero;
            _verticalVelocity = 0f;
        }

        void Update() {
            if (_controller == null || !_controller.enabled) return;

            UpdateHeight();
            if (_frozen) {
                _desiredVelocity = Vector3.zero;
                return;
            }

            float dt = Time.deltaTime;
            _planarVelocity = Vector3.MoveTowards(_planarVelocity, _desiredVelocity, _acceleration * dt);
            _desiredVelocity = Vector3.zero;

            if (_controller.isGrounded) {
                // A small downward push keeps isGrounded true on slopes and steps.
                if (_verticalVelocity < 0f) _verticalVelocity = -2f;
                if (_jumpRequested && !IsCrouching) {
                    _verticalVelocity = Mathf.Sqrt(2f * _jumpHeight * -Physics.gravity.y);
                }
            }
            _jumpRequested = false;
            _verticalVelocity += Physics.gravity.y * dt;

            _controller.Move((_planarVelocity + Vector3.up * _verticalVelocity) * dt);
        }

        void UpdateHeight() {
            float target = IsCrouching ? _crouchingHeight : _standingHeight;
            if (!IsCrouching && _height < target && IsHeadBlocked(target)) target = _height;
            if (Mathf.Approximately(_height, target)) return;
            _height = Mathf.MoveTowards(_height, target, _crouchSpeed * Time.deltaTime);
            ApplyHeight();
        }

        bool IsHeadBlocked(float targetHeight) {
            float radius = _controller.radius * 0.95f;
            Vector3 bottom = transform.position + Vector3.up * (_height - radius);
            float distance = targetHeight - _height;
            return Physics.SphereCast(bottom, radius, Vector3.up, out _, distance,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        }

        void ApplyHeight() {
            _controller.height = _height;
            _controller.center = new Vector3(0f, _height * 0.5f, 0f);
            if (_head != null) _head.localPosition = new Vector3(0f, EyeHeight, 0f);
        }

#if UNITY_EDITOR
        void Reset() {
            var controller = GetComponent<CharacterController>();
            controller.height = _standingHeight;
            controller.center = new Vector3(0f, _standingHeight * 0.5f, 0f);
            controller.radius = 0.3f;
            if (_head == null && transform.childCount > 0) _head = transform.GetChild(0);
        }
#endif
    }
}
