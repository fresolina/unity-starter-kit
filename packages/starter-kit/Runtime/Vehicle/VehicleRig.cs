using System;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// The player embodied as something driven: a kart, a boat, a tank. The rig is the player's side
    /// of the vehicle and no more: a chase camera that follows a body, the vehicle, which the game
    /// moves with its own code. <see cref="VehicleInput"/> beside it reads the driving controls.
    /// <para>
    /// The camera sits behind and above the body, looks at a point ahead of it and stays level
    /// (world up). It swings round behind the body as the body turns, comes in when a wall would
    /// hide the body, and widens its field of view with speed. It is a child of the rig, not of the
    /// body, and is placed in <c>LateUpdate</c>, when the body's place this frame is known.
    /// </para>
    /// <para>
    /// Under a <see cref="PlayerRigSwitcher"/> it is a rig like any other, for every flat mode. It
    /// also runs with no switcher at all, as split-screen needs: one rig per local player, each with
    /// a camera whose viewport rect the game sets and the rig leaves alone.
    /// </para>
    /// </summary>
    public class VehicleRig : PlayerRig {
        [SerializeField, Tooltip("What the camera follows: the vehicle's root. A Rigidbody on it gives the speed and is what a teleport moves. Can be set at run time with Follow.")]
        Transform _body;
        [SerializeField, Tooltip("The chase camera, a child of this object. Defaults to the first camera below it.")]
        Camera _camera;
        [SerializeField, Tooltip("Parent of held items; a point in front of the camera.")]
        Transform _holdAnchor;

        [Header("Chase camera")]
        [SerializeField, Tooltip("How far behind the body the camera sits, in metres.")]
        float _distance = 6f;
        [SerializeField, Tooltip("How far above the body's origin the camera sits, in metres.")]
        float _height = 2.5f;
        [SerializeField, Tooltip("The camera looks at a point this far ahead of the body, in metres, so that the road ahead shows.")]
        float _lookAhead = 4f;
        [SerializeField, Tooltip("How far above the body's origin that point is, in metres. The camera's arm to the body starts at this height too.")]
        float _lookHeight = 1f;
        [SerializeField, Tooltip("How lazily the camera swings round behind the body when it turns, and follows it up and down: the seconds it takes to cover two thirds of the way. 0 follows rigidly.")]
        float _positionDamping = 0.2f;
        [SerializeField, Tooltip("How lazily the camera turns towards the point it looks at, in the same seconds. 0 turns at once.")]
        float _rotationDamping = 0.1f;

        [Header("Field of view")]
        [SerializeField, Tooltip("Vertical field of view at a standstill, in degrees.")]
        float _fieldOfView = 60f;
        [SerializeField, Tooltip("Vertical field of view at Full Speed and above, in degrees. Wider than at a standstill gives a sense of speed.")]
        float _fieldOfViewAtSpeed = 75f;
        [SerializeField, Tooltip("The speed, in metres per second, at which the field of view is widest.")]
        float _fullSpeed = 30f;
        [SerializeField, Tooltip("How lazily the field of view follows the speed, in seconds.")]
        float _fieldOfViewDamping = 0.3f;

        [Header("Walls")]
        [SerializeField, Tooltip("Layers that push the camera in towards the body, so that they do not hide it. Nothing switches this off. The body's own colliders never count.")]
        LayerMask _obstacles = ~0;
        [SerializeField, Tooltip("How far the camera keeps from those, in metres.")]
        float _cameraRadius = 0.3f;

        Rigidbody _rigidbody;
        Transform _rigidbodyOf;
        // The camera's place around the body: which way it sits from it, how far out, and how high in the world.
        float _yaw;
        float _armLength;
        float _cameraY;
        // How much of the arm from the body the camera is out on: 1, or less while a wall is in the way.
        float _reach = 1f;
        float _heading;
        float _speed;
        Vector3 _lastOrigin;
        bool _settled;
        bool _headPlaced;

        public override Camera Camera {
            get {
                if (_camera == null) _camera = GetComponentInChildren<Camera>(true);
                return _camera;
            }
        }

        public override Transform Head => Camera != null ? _camera.transform : transform;
        public override Transform HoldAnchor => _holdAnchor != null ? _holdAnchor : Head;
        /// <summary>The body's origin: where the vehicle stands.</summary>
        public override Vector3 FeetPosition => _body != null ? _body.position : transform.position;

        /// <summary>What the camera follows; see <see cref="Follow"/>.</summary>
        public Transform Body => _body;

        /// <summary>The body's speed in metres per second: its Rigidbody's, or what its movement since the last frame gives.</summary>
        public float Speed => _speed;

        /// <summary>
        /// Raised when <see cref="PlayerRig.ControlEnabled"/> changes, with the new value: the game's
        /// own driving code stops and starts on it. <see cref="VehicleInput"/> already reads neutral
        /// while it is off.
        /// </summary>
        public event Action<bool> ControlEnabledChanged;

        /// <summary>
        /// Raised by <see cref="Teleport"/> after the body was moved, with where it stands and its
        /// heading in degrees, and before the camera is placed behind it: the game's driving code
        /// forgets its own state here (speed, drift, a lap checkpoint), and may still move the body.
        /// </summary>
        public event Action<Vector3, float> Teleported;

        /// <summary>
        /// Follows <paramref name="body"/> from now on, with the camera placed behind it at once. A
        /// Rigidbody on it is used when it has one. Null stops following: the camera stays where it is.
        /// </summary>
        public void Follow(Transform body) {
            _body = body;
            // Looked up again, for a body that got its Rigidbody after it was first followed.
            _rigidbodyOf = null;
            Snap();
        }

        /// <summary>
        /// Puts the camera at once where it would come to rest behind the body. Call it after moving
        /// the body far in one step; <see cref="Teleport"/> and <see cref="Follow"/> do it themselves.
        /// </summary>
        public void Snap() {
            if (_body == null || Camera == null) return;
            _settled = true;
            _headPlaced = false;
            Vector3 origin = _body.position;
            _lastOrigin = origin;
            Rigidbody body = BodyRigidbody;
            _speed = body != null && !body.isKinematic ? body.linearVelocity.magnitude : 0f;
            _yaw = Heading();
            _armLength = _distance;
            _cameraY = origin.y + _height;
            _reach = 1f;
            Place(origin, 1f, 1f, 1f);
        }

        public override bool Supports(PlayerMode mode) => mode != PlayerMode.VR;

        /// <summary>Straight ahead of the camera.</summary>
        public override bool TryGetAimRay(out Ray ray) {
            Transform head = Head;
            ray = new Ray(head.position, head.forward);
            return _camera != null;
        }

        /// <summary>
        /// Moves the body to <paramref name="feetPosition"/> (its origin), level and facing
        /// <paramref name="yaw"/> degrees, at rest: through its Rigidbody when it has one, with the
        /// velocities zeroed. Raises <see cref="Teleported"/>, then places the camera behind it at once.
        /// </summary>
        public override void Teleport(Vector3 feetPosition, float yaw) {
            Quaternion rotation = Quaternion.Euler(0f, yaw, 0f);
            if (_body == null) {
                transform.SetPositionAndRotation(feetPosition, rotation);
            } else {
                // The transform for this frame's camera, the Rigidbody for the next physics step.
                _body.SetPositionAndRotation(feetPosition, rotation);
                Rigidbody body = BodyRigidbody;
                if (body != null) {
                    body.position = feetPosition;
                    body.rotation = rotation;
                    if (!body.isKinematic) {
                        body.linearVelocity = Vector3.zero;
                        body.angularVelocity = Vector3.zero;
                    }
                }
            }
            Teleported?.Invoke(feetPosition, yaw);
            Snap();
        }

        /// <summary>
        /// Puts the camera at <paramref name="pose"/>. With <see cref="PlayerRig.ControlEnabled"/> off
        /// it stays there, for a cutscene, until control comes back or the rig is teleported; under
        /// control the chase goes on from there, so the camera glides back behind the body.
        /// </summary>
        public override void PlaceHead(Pose pose) {
            Head.SetPositionAndRotation(pose.position, pose.rotation);
            if (ControlEnabled) ChaseFromHere();
            else _headPlaced = true;
        }

        protected override void OnActivated(PlayerMode mode) => _settled = false;

        protected override void OnControlEnabledChanged(bool enabled) {
            if (enabled && _headPlaced) ChaseFromHere();
            ControlEnabledChanged?.Invoke(enabled);
        }

        void OnEnable() => _settled = false;

        // After the body has moved this frame: physics, with its interpolation, and the game's Update.
        void LateUpdate() => Tick(Time.deltaTime);

        /// <summary>One frame of the chase camera, <paramref name="deltaTime"/> seconds after the last.</summary>
        internal void Tick(float deltaTime) {
            if (_body == null || _headPlaced || Camera == null) return;
            if (!_settled) {
                Snap();
                return;
            }
            Vector3 origin = _body.position;
            Rigidbody body = BodyRigidbody;
            if (body != null && !body.isKinematic) _speed = body.linearVelocity.magnitude;
            else if (deltaTime > 0f) _speed = (origin - _lastOrigin).magnitude / deltaTime;
            _lastOrigin = origin;

            float follow = Blend(_positionDamping, deltaTime);
            _yaw = Mathf.LerpAngle(_yaw, Heading(), follow);
            _armLength = Mathf.Lerp(_armLength, _distance, follow);
            _cameraY = Mathf.Lerp(_cameraY, origin.y + _height, follow);
            Place(origin, follow, Blend(_rotationDamping, deltaTime), Blend(_fieldOfViewDamping, deltaTime));
        }

        /// <summary>
        /// Puts the camera on its arm around <paramref name="origin"/>, turned and zoomed part of the
        /// way to where it should look and how wide: the parts are 0 (stay) to 1 (all the way).
        /// </summary>
        void Place(Vector3 origin, float follow, float turn, float zoom) {
            Transform camera = _camera.transform;
            Vector3 pivot = origin + Vector3.up * _lookHeight;
            Vector3 position = origin + Quaternion.Euler(0f, _yaw, 0f) * Vector3.back * _armLength;
            position.y = _cameraY;

            Vector3 arm = position - pivot;
            float length = arm.magnitude;
            if (length > 1e-4f) {
                float free = 1f;
                if (_cameraRadius > 0f && _obstacles.value != 0) {
                    free = PlayerPhysics.SphereCastDistance(new Ray(pivot, arm / length), _cameraRadius, length, _obstacles, _body) / length;
                }
                // In at once, so that a wall never hides the body; out again at the camera's own pace.
                _reach = free < _reach ? free : Mathf.Lerp(_reach, free, follow);
                position = pivot + arm * _reach;
            }

            Vector3 lookAt = pivot + Quaternion.Euler(0f, _heading, 0f) * Vector3.forward * _lookAhead;
            Vector3 forward = lookAt - position;
            Quaternion rotation = camera.rotation;
            if (forward.sqrMagnitude > 1e-6f) {
                rotation = Quaternion.Slerp(rotation, Quaternion.LookRotation(forward, Vector3.up), turn);
                // Level again: halfway between two level rotations is not quite level.
                rotation = Quaternion.LookRotation(rotation * Vector3.forward, Vector3.up);
            }
            camera.SetPositionAndRotation(position, rotation);

            float speed = _fullSpeed > 0f ? Mathf.Clamp01(_speed / _fullSpeed) : 0f;
            _camera.fieldOfView = Mathf.Lerp(_camera.fieldOfView, Mathf.Lerp(_fieldOfView, _fieldOfViewAtSpeed, speed), zoom);
        }

        /// <summary>Takes the camera's place as the chase's own, so that it goes on from there.</summary>
        void ChaseFromHere() {
            _headPlaced = false;
            if (_body == null) return;
            _settled = true;
            Vector3 origin = _body.position;
            Vector3 camera = Head.position;
            Vector3 flat = new(camera.x - origin.x, 0f, camera.z - origin.z);
            _armLength = flat.magnitude;
            _yaw = _armLength > 1e-4f ? Mathf.Atan2(-flat.x, -flat.z) * Mathf.Rad2Deg : Heading();
            _cameraY = camera.y;
            _reach = 1f;
            _lastOrigin = origin;
        }

        /// <summary>Which way the body faces, in degrees around world up. Standing on its nose or tail it keeps the heading it had.</summary>
        float Heading() {
            Vector3 forward = _body.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude > 1e-4f) _heading = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            return _heading;
        }

        /// <summary>The body's Rigidbody, looked up again when the body changes, in the Inspector too.</summary>
        Rigidbody BodyRigidbody {
            get {
                if (_rigidbodyOf != _body) {
                    _rigidbodyOf = _body;
                    _rigidbody = _body != null ? _body.GetComponent<Rigidbody>() : null;
                }
                return _rigidbody;
            }
        }

        /// <summary>
        /// How much of the way to its target a damped value covers in <paramref name="deltaTime"/>
        /// seconds. Exponential, so that the camera moves the same at any frame rate.
        /// </summary>
        static float Blend(float damping, float deltaTime) =>
            damping <= 0f ? 1f : 1f - Mathf.Exp(-deltaTime / damping);
    }
}
