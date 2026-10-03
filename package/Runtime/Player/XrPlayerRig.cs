using Unity.XR.CoreUtils;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// The VR player, built on Unity's XR Origin (the "XR Rig" of the XR Interaction Toolkit). The
    /// origin supplies the tracking space, the head camera and floor tracking; this class adds the
    /// kit's <see cref="PlayerRig"/> API on top, so game code never touches XR types. Locomotion is
    /// XRI's providers, configured by <see cref="XrLocomotion"/>.
    /// GameObject > Lotec Starter Kit > Player builds the hierarchy: XR Origin, Camera Offset, Main
    /// Camera and the two controllers, plus a Locomotion child with the providers.
    /// </summary>
    [RequireComponent(typeof(XROrigin))]
    public class XrPlayerRig : PlayerRig {
        [SerializeField, Tooltip("Tracked left controller, pointing forward. Optional.")]
        Transform _leftHand;
        [SerializeField, Tooltip("Tracked right controller, pointing forward. Optional.")]
        Transform _rightHand;
        [SerializeField, Tooltip("Parent of held items. Defaults to the pointing hand.")]
        Transform _holdAnchor;

        XROrigin _xrOrigin;
        Camera _camera;

        public XROrigin XrOrigin => _xrOrigin != null ? _xrOrigin : _xrOrigin = GetComponent<XROrigin>();
        public override Camera Camera => _camera != null ? _camera : _camera = XrOrigin.Camera;
        public override Transform Head => Camera != null ? Camera.transform : null;
        /// <summary>The tracking space root: what moves when the player teleports or turns.</summary>
        public Transform Origin => XrOrigin.Origin != null ? XrOrigin.Origin.transform : transform;
        public Transform LeftHand => _leftHand;
        public Transform RightHand => _rightHand;
        /// <summary>The collider body XRI's locomotion moves and keeps under the head, if the origin has one.</summary>
        public CharacterController Body => Origin.TryGetComponent(out CharacterController body) ? body : null;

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

        public override Transform HoldAnchor => _holdAnchor != null ? _holdAnchor : PointingHand != null ? PointingHand : Head;

        public override Vector3 FeetPosition {
            get {
                Vector3 head = Head.position;
                return new Vector3(head.x, Origin.position.y, head.z);
            }
        }

        void Awake() {
            if (XrOrigin.Camera == null) {
                Debug.LogError($"{nameof(XrPlayerRig)} on {name}: the XR Origin has no camera.", this);
                enabled = false;
                return;
            }
            StarterKitSettings.Initialize();
        }

        public override bool Supports(PlayerMode mode) => mode == PlayerMode.VR;

        /// <summary>From the pointing hand, or from the head (gaze) when no hand is tracked.</summary>
        public override bool TryGetAimRay(out Ray ray) {
            Transform source = PointingHand != null ? PointingHand : Head;
            ray = new Ray(source.position, source.forward);
            return ControlEnabled;
        }

        public override void Teleport(Vector3 feetPosition, float yaw) {
            TurnTo(yaw);
            MoveOrigin(feetPosition - FeetPosition);
        }

        public override void PlaceHead(Pose pose) {
            TurnTo(YawOf(pose.rotation));
            bool body = SuspendBody();
            XrOrigin.MoveCameraToWorldLocation(pose.position);
            ResumeBody(body);
        }

        /// <summary>Turns the origin around the head so the player faces <paramref name="yaw"/>.</summary>
        public void TurnTo(float yaw) => TurnBy(Mathf.DeltaAngle(YawOf(Head.rotation), yaw));

        /// <summary>Turns the origin around the head, so the player turns on the spot.</summary>
        public void TurnBy(float degrees) {
            if (Mathf.Approximately(degrees, 0f)) return;
            bool body = SuspendBody();
            XrOrigin.RotateAroundCameraUsingOriginUp(degrees);
            ResumeBody(body);
        }

        /// <summary>
        /// Moves the origin at once, without collision, for rig switches and cutscenes. Player
        /// locomotion goes through XRI's providers instead.
        /// </summary>
        public void MoveOrigin(Vector3 delta) {
            bool body = SuspendBody();
            Origin.position += delta;
            ResumeBody(body);
        }

        // A CharacterController overrides transform changes until it is re-enabled.
        bool SuspendBody() {
            CharacterController body = Body;
            bool wasEnabled = body != null && body.enabled;
            if (wasEnabled) body.enabled = false;
            return wasEnabled;
        }

        void ResumeBody(bool wasEnabled) {
            if (wasEnabled) Body.enabled = true;
        }

        static bool IsUsable(Transform hand) => hand != null && hand.gameObject.activeInHierarchy;
    }
}
