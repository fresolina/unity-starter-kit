using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// The flat-screen player: a <see cref="CharacterMotor"/> body with a camera at eye height,
    /// driven by <see cref="DesktopInput"/> in <see cref="PlayerMode.Desktop"/> and by
    /// <see cref="PointAndClickInput"/> in <see cref="PlayerMode.PointAndClick"/>.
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

        CharacterMotor _motor;
        bool _headDetached;

        public override Camera Camera => _camera;
        public override Transform Head => _motor.Head;
        public override Transform HoldAnchor => _holdAnchor != null ? _holdAnchor : Head;
        public override Vector3 FeetPosition => _headDetached
            ? Head.position - Vector3.up * _motor.StandingEyeHeight
            : transform.position;
        public CharacterMotor Motor => _motor;

        void Awake() {
            _motor = GetComponent<CharacterMotor>();
            if (_camera == null) _camera = GetComponentInChildren<Camera>(true);
            if (_desktopInput == null) _desktopInput = GetComponent<DesktopInput>();
            if (_pointAndClickInput == null) _pointAndClickInput = GetComponent<PointAndClickInput>();
            StarterKitSettings.Initialize();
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
                _motor.Teleport(pose.position - Vector3.up * _motor.EyeHeight, YawOf(pose.rotation));
                Vector3 forward = pose.rotation * Vector3.forward;
                _motor.SetPitch(Mathf.Asin(Mathf.Clamp(forward.y, -1f, 1f)) * Mathf.Rad2Deg);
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
            if (_desktopInput != null) _desktopInput.enabled = ControlEnabled && Mode == PlayerMode.Desktop;
            if (_pointAndClickInput != null) _pointAndClickInput.enabled = ControlEnabled && Mode == PlayerMode.PointAndClick;
        }

        void AttachHead() {
            if (!_headDetached) return;
            _headDetached = false;
            Pose head = new(Head.position, Head.rotation);
            // Restore the head's local pose first so the body lands exactly below the eyes.
            Head.localPosition = new Vector3(0f, _motor.EyeHeight, 0f);
            Head.localRotation = Quaternion.identity;
            Vector3 forward = head.rotation * Vector3.forward;
            _motor.Teleport(head.position - Vector3.up * _motor.EyeHeight, YawOf(head.rotation));
            _motor.SetPitch(Mathf.Asin(Mathf.Clamp(forward.y, -1f, 1f)) * Mathf.Rad2Deg);
        }

        void ApplyFieldOfView(Setting _) {
            if (_useFieldOfViewSetting && _camera != null) _camera.fieldOfView = StarterKitSettings.FieldOfView.Value;
        }
    }
}
