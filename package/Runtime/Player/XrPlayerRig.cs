using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace Lotec.StarterKit {
    /// <summary>
    /// The VR player, independent of any XR SDK: it only needs to know which transforms are the
    /// tracking origin, the head and the hands. That is true of Unity's XR Origin, Meta's
    /// OVRCameraRig, and the kit's own minimal rig alike, so swapping one for another is a matter
    /// of assigning different transforms here.
    /// <list type="table">
    /// <item><term>XR Origin (XRI)</term><description>Origin: XR Origin. Head: Main Camera. Hands: the controllers' aim (Near-Far Interactor) transforms.</description></item>
    /// <item><term>OVRCameraRig (Meta)</term><description>Origin: TrackingSpace. Head: CenterEyeAnchor. Hands: Left/RightControllerAnchor.</description></item>
    /// </list>
    /// </summary>
    public class XrPlayerRig : PlayerRig {
        [SerializeField, Tooltip("The tracking space root: what moves when the player teleports. Defaults to this transform.")]
        Transform _origin;
        [SerializeField, Tooltip("The tracked head; must be under the origin.")]
        Transform _head;
        [SerializeField, Tooltip("Tracked left controller, pointing forward. Optional.")]
        Transform _leftHand;
        [SerializeField, Tooltip("Tracked right controller, pointing forward. Optional.")]
        Transform _rightHand;
        [SerializeField, Tooltip("Parent of held items. Defaults to the pointing hand.")]
        Transform _holdAnchor;
        [SerializeField, Tooltip("Optional collider body that follows the head; see XrLocomotion.")]
        CharacterController _body;
        [SerializeField, Tooltip("Ask the XR runtime to track from the floor, so the head is at the player's real height above the origin. Turn off when the rig's SDK sets this itself (XR Origin, OVRManager).")]
        bool _requestFloorTracking = true;

        Camera _camera;

        public override Camera Camera => _camera;
        public override Transform Head => _head;
        public Transform Origin => _origin != null ? _origin : transform;
        public Transform LeftHand => _leftHand;
        public Transform RightHand => _rightHand;
        public CharacterController Body => _body;

        /// <summary>The hand the dominant-hand setting picks, or the other one if that is missing.</summary>
        public Transform PointingHand {
            get {
                bool left = StarterKitSettings.DominantHand.Value == Handedness.Left;
                Transform preferred = left ? _leftHand : _rightHand;
                Transform other = left ? _rightHand : _leftHand;
                if (IsUsable(preferred)) return preferred;
                return IsUsable(other) ? other : null;
            }
        }

        public override Transform HoldAnchor => _holdAnchor != null ? _holdAnchor : PointingHand != null ? PointingHand : _head;

        public override Vector3 FeetPosition {
            get {
                Vector3 head = _head.position;
                return new Vector3(head.x, Origin.position.y, head.z);
            }
        }

        void Awake() {
            if (_head == null) {
                Camera found = GetComponentInChildren<Camera>(true);
                if (found != null) _head = found.transform;
            }
            if (_head == null) {
                Debug.LogError($"{nameof(XrPlayerRig)} on {name} needs a head transform.", this);
                enabled = false;
                return;
            }
            _camera = _head.GetComponent<Camera>();
            if (_body == null) _body = Origin.GetComponent<CharacterController>();
            StarterKitSettings.Initialize();
        }

        public override bool Supports(PlayerMode mode) => mode == PlayerMode.VR;

        protected override void OnActivated(PlayerMode mode) {
            if (_requestFloorTracking) RequestFloorTracking();
        }

        static void RequestFloorTracking() {
            var inputs = new List<XRInputSubsystem>();
            SubsystemManager.GetSubsystems(inputs);
            foreach (XRInputSubsystem input in inputs) {
                if ((input.GetSupportedTrackingOriginModes() & TrackingOriginModeFlags.Floor) == 0) continue;
                if (!input.TrySetTrackingOriginMode(TrackingOriginModeFlags.Floor)) {
                    Debug.LogWarning("[Player] The XR runtime refused floor tracking; the head height may be off.");
                }
            }
        }

        /// <summary>From the pointing hand, or from the head (gaze) when no hand is tracked.</summary>
        public override bool TryGetAimRay(out Ray ray) {
            Transform source = PointingHand != null ? PointingHand : _head;
            ray = new Ray(source.position, source.forward);
            return ControlEnabled;
        }

        public override void Teleport(Vector3 feetPosition, float yaw) {
            TurnTo(yaw);
            Vector3 feet = FeetPosition;
            MoveOrigin(feetPosition - feet);
        }

        public override void PlaceHead(Pose pose) {
            TurnTo(YawOf(pose.rotation));
            MoveOrigin(pose.position - _head.position);
        }

        /// <summary>Turns the origin around the head so the player faces <paramref name="yaw"/>.</summary>
        public void TurnTo(float yaw) => TurnBy(Mathf.DeltaAngle(YawOf(_head.rotation), yaw));

        /// <summary>Turns the origin around the head, so the player turns on the spot.</summary>
        public void TurnBy(float degrees) {
            if (Mathf.Approximately(degrees, 0f)) return;
            bool body = SuspendBody();
            Origin.RotateAround(_head.position, Vector3.up, degrees);
            ResumeBody(body);
        }

        /// <summary>Moves the origin without collision, for teleports and cutscenes.</summary>
        public void MoveOrigin(Vector3 delta) {
            bool body = SuspendBody();
            Origin.position += delta;
            ResumeBody(body);
        }

        // A CharacterController overrides transform changes until it is re-enabled.
        bool SuspendBody() {
            bool wasEnabled = _body != null && _body.enabled;
            if (wasEnabled) _body.enabled = false;
            return wasEnabled;
        }

        void ResumeBody(bool wasEnabled) {
            if (wasEnabled) _body.enabled = true;
        }

        static bool IsUsable(Transform hand) => hand != null && hand.gameObject.activeInHierarchy;

#if UNITY_EDITOR
        void Reset() {
            _origin = transform;
            Camera found = GetComponentInChildren<Camera>(true);
            if (found != null) _head = found.transform;
        }
#endif
    }
}
