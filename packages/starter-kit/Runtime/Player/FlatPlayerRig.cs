using UnityEngine;

namespace Acurati.StarterKit {
    public enum FlatCameraView {
        /// <summary>The camera in the eyes; the player acts on what is at the screen centre.</summary>
        FirstPerson,
        /// <summary>The camera behind the body, which shows; the player acts on what is in front of the body.</summary>
        ThirdPerson,
    }

    /// <summary>
    /// The flat-screen player: a <see cref="CharacterMotor"/> body with a camera at eye height,
    /// driven by <see cref="DesktopInput"/> in <see cref="PlayerMode.Desktop"/> and by
    /// <see cref="PointAndClickInput"/> in <see cref="PlayerMode.PointAndClick"/>.
    /// <para>
    /// In <see cref="FlatCameraView.ThirdPerson"/> the camera sits behind and above the eyes, turning
    /// with them, and comes in when a wall is in the way; the body model shows. On the desktop the
    /// player then acts on what is within reach in front of the body
    /// (<see cref="PlayerRig.InteractsByReach"/>), as the screen centre is no longer where the
    /// character looks. Point and click keeps tapping. Cutscenes, which place the eyes, are seen
    /// from the eyes.
    /// </para>
    /// </summary>
    [RequireComponent(typeof(CharacterMotor))]
    public class FlatPlayerRig : PlayerRig {
        [SerializeField] Camera _camera;
        [SerializeField, Tooltip("Parent of held items; a point in front of the camera.")]
        Transform _holdAnchor;
        [SerializeField] DesktopInput _desktopInput;
        [SerializeField] PointAndClickInput _pointAndClickInput;
        [SerializeField, Tooltip("Apply the field of view setting to the camera.")]
        bool _useFieldOfViewSetting = true;

        [Header("View")]
        [SerializeField, Tooltip("First person: the camera in the eyes. Third person: behind the body, which shows, and the player acts on what is in front of the body.")]
        FlatCameraView _view;
        [SerializeField, Tooltip("The body's model, shown in third person only. Optional.")]
        GameObject _body;
        [SerializeField, Tooltip("Third person: where the camera sits from the eyes, in metres, turning with them: right, up, back (negative).")]
        Vector3 _thirdPersonOffset = new(0.45f, 0.3f, -2.4f);
        [SerializeField, Tooltip("Third person: how far the camera keeps from walls, in metres.")]
        float _cameraRadius = 0.2f;
        [SerializeField, Tooltip("Third person: how far in front of the body the player reaches things, in metres.")]
        float _thirdPersonReach = 0.9f;

        CharacterMotor _motor;
        bool _headDetached;
        Transform _playerRoot;

        public override Camera Camera => _camera;
        public override Transform Head => _motor.Head;
        public override Transform HoldAnchor => _holdAnchor != null ? _holdAnchor : Head;
        public override Vector3 FeetPosition => _headDetached
            ? Head.position - Vector3.up * _motor.StandingEyeHeight
            : transform.position;
        public CharacterMotor Motor => _motor;

        /// <summary>First or third person; can change at any time.</summary>
        public FlatCameraView View {
            get => _view;
            set {
                _view = value;
                ApplyView();
            }
        }

        public override bool InteractsByReach => _view == FlatCameraView.ThirdPerson && Mode == PlayerMode.Desktop;

        /// <summary>Third person on the desktop: a point in front of the body, at chest height. One reach, the right hand's.</summary>
        public override bool TryGetReach(Handedness hand, out Vector3 point, out float radius) {
            Transform body = transform;
            point = body.position + Vector3.up * (_motor.StandingEyeHeight * 0.6f) + body.forward * (_thirdPersonReach * 0.7f);
            radius = _thirdPersonReach;
            return InteractsByReach && ControlEnabled && hand == Handedness.Right;
        }

        void Awake() {
            _motor = GetComponent<CharacterMotor>();
            if (_camera == null) _camera = GetComponentInChildren<Camera>(true);
            if (_desktopInput == null) _desktopInput = GetComponent<DesktopInput>();
            if (_pointAndClickInput == null) _pointAndClickInput = GetComponent<PointAndClickInput>();
            _playerRoot = PlayerPhysics.PlayerRoot(this);
            StarterKitSettings.Initialize();
            ApplyView();
        }

        // After the motor and the look input have turned the head this frame.
        void LateUpdate() {
            if (_camera == null) return;
            Transform camera = _camera.transform;
            if (_view != FlatCameraView.ThirdPerson || _headDetached || !ControlEnabled) {
                if (camera.localPosition != Vector3.zero) camera.localPosition = Vector3.zero;
                return;
            }
            // Out from the eyes to the offset, stopping short of anything in the way.
            Vector3 eyes = Head.position;
            Vector3 wanted = Head.TransformPoint(_thirdPersonOffset);
            Vector3 toCamera = wanted - eyes;
            float length = toCamera.magnitude;
            if (length < 1e-4f) return;
            var ray = new Ray(eyes, toCamera / length);
            float distance = PlayerPhysics.SphereCastDistance(ray, _cameraRadius, length, _playerRoot);
            camera.position = ray.GetPoint(distance);
        }

        void ApplyView() {
            if (_body != null) _body.SetActive(_view == FlatCameraView.ThirdPerson);
            if (_camera != null && _view == FlatCameraView.FirstPerson) _camera.transform.localPosition = Vector3.zero;
        }

        void OnEnable() {
            StarterKitSettings.FieldOfView.Changed += ApplyFieldOfView;
            ApplyFieldOfView(null);
        }

        void OnDisable() {
            StarterKitSettings.FieldOfView.Changed -= ApplyFieldOfView;
        }

        public override bool Supports(PlayerMode mode) => mode is PlayerMode.Desktop or PlayerMode.PointAndClick;

        public override bool TryGetAimRay(out Ray ray) {
            if (Mode == PlayerMode.Desktop && ControlEnabled) {
                ray = new Ray(Head.position, Head.forward);
                return true;
            }
            ray = default;
            return false;
        }

        public override void Teleport(Vector3 feetPosition, float yaw) {
            AttachHead();
            _motor.Teleport(feetPosition, yaw);
        }

        public override void PlaceHead(Pose pose) {
            if (ControlEnabled) {
                // Under control the body carries the head: stand below it, look the same way.
                PlaceBodyUnder(pose);
                return;
            }
            // In a cutscene the head goes anywhere, lying in bed included; the body catches up when
            // control comes back.
            _headDetached = true;
            Head.SetPositionAndRotation(pose.position, pose.rotation);
        }

        protected override void OnActivated(PlayerMode mode) => UpdateInputs();

        protected override void OnControlEnabledChanged(bool enabled) {
            _motor.Frozen = !enabled;
            if (enabled) AttachHead();
            UpdateInputs();
        }

        void UpdateInputs() {
            if (_desktopInput != null) {
                // Left enabled without control, so the cursor stays locked through a cutscene.
                _desktopInput.enabled = Mode == PlayerMode.Desktop;
                _desktopInput.DrivesMotor = ControlEnabled;
            }
            if (_pointAndClickInput != null) _pointAndClickInput.enabled = ControlEnabled && Mode == PlayerMode.PointAndClick;
        }

        void AttachHead() {
            if (!_headDetached) return;
            _headDetached = false;
            Pose head = new(Head.position, Head.rotation);
            // Restore the head's local pose first so the body lands exactly below the eyes.
            Head.localPosition = new Vector3(0f, _motor.EyeHeight, 0f);
            Head.localRotation = Quaternion.identity;
            PlaceBodyUnder(head);
        }

        /// <summary>Stands the body below the eyes at <paramref name="pose"/>, facing and looking the same way.</summary>
        void PlaceBodyUnder(Pose pose) {
            _motor.Teleport(pose.position - Vector3.up * _motor.EyeHeight, YawOf(pose.rotation));
            Vector3 forward = pose.rotation * Vector3.forward;
            _motor.SetPitch(Mathf.Asin(Mathf.Clamp(forward.y, -1f, 1f)) * Mathf.Rad2Deg);
        }

        void ApplyFieldOfView(Setting _) {
            if (_useFieldOfViewSetting && _camera != null) _camera.fieldOfView = StarterKitSettings.FieldOfView.Value;
        }
    }
}
