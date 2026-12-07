using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;

namespace Acurati.StarterKit {
    /// <summary>
    /// The VR player, built on Unity's XR Origin (the "XR Rig" of the XR Interaction Toolkit). The
    /// origin supplies the tracking space, the head camera and floor tracking; this class adds the
    /// kit's <see cref="PlayerRig"/> API on top, so game code never touches XR types.
    /// <para>
    /// Everything else is XRI's: each controller has an <see cref="XRRayInteractor"/> that points,
    /// presses world-space menus and grabs (grip) items the kit's <see cref="Grab"/> makes
    /// grabbable; the right controller has a second, projectile ray for teleporting; locomotion is
    /// XRI's providers, configured by <see cref="XrLocomotion"/>. The kit's <see cref="Interactor"/>
    /// targets objects near each hand and uses that hand's ray for conversations.
    /// </para>
    /// GameObject > Acurati Starter Kit > Player builds the hierarchy: XR Origin, Camera Offset, Main
    /// Camera and the two controllers with their interactors, a Locomotion child with the providers,
    /// and the Teleport Area.
    /// </summary>
    [RequireComponent(typeof(XROrigin))]
    public class XrPlayerRig : PlayerRig {
        [SerializeField, Tooltip("Tracked left controller, pointing forward. Optional.")]
        Transform _leftHand;
        [SerializeField, Tooltip("Tracked right controller, pointing forward. Optional.")]
        Transform _rightHand;
        [SerializeField, Tooltip("Parent of items the flat-screen Grab puts in hand. Defaults to the pointing hand. Items grabbed with the grip button follow XRI's grab instead.")]
        Transform _holdAnchor;
        [SerializeField, Tooltip("How far the controllers' rays reach for grabbing, in metres: enough for a standing player to take things off the floor. They reach further while a menu is open.")]
        float _grabDistance = 1.5f;
        [SerializeField, Tooltip("How far the rays reach while a menu is open, in metres.")]
        float _menuDistance = 5f;
        [SerializeField, Tooltip("How near a hand an object must be for the hand to act on it or grab it, in metres, measured to its surface.")]
        float _handReach = 0.15f;

        XROrigin _xrOrigin;
        Camera _camera;
        XRRayInteractor _leftPointer;
        XRRayInteractor _rightPointer;
        bool _onPanel;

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

        /// <summary>The pointing hand's XRI ray, if it has one.</summary>
        public XRRayInteractor Pointer {
            get {
                Transform hand = PointingHand;
                return hand == null ? null : hand == _leftHand ? _leftPointer : _rightPointer;
            }
        }

        /// <summary>Whether the pointing hand's ray is on a menu, so a trigger press is a click, not an interaction.</summary>
        public bool IsPointingAtUi => IsOnUi(Pointer);

        /// <summary>Whether <paramref name="hand"/>'s ray is on a menu, so its trigger clicks it rather than acting on what the hand is near.</summary>
        public bool IsPointingAtUiWith(Handedness hand) => IsOnUi(hand == Handedness.Left ? _leftPointer : _rightPointer);

        static bool IsOnUi(XRRayInteractor pointer) {
            if (pointer == null || !pointer.isActiveAndEnabled) return false;
            if (pointer.IsOverUIGameObject()) return true;
            // A VR panel shown as a composition layer or texture (the settings menu).
            return pointer.TryGetCurrent3DRaycastHit(out RaycastHit hit) && hit.collider != null
                && hit.collider.TryGetComponent(out VrPanelSurface surface) && surface.Interactive;
        }

        /// <summary>The tracked controller of <paramref name="hand"/>, or null.</summary>
        public Transform HandTransform(Handedness hand) => hand == Handedness.Left ? _leftHand : _rightHand;

        /// <summary>
        /// While a menu is shown the rays reach the menu distance, not just the grab
        /// distance; called by the <see cref="VrPanelSurface"/> that holds them.
        /// </summary>
        internal void SetRaysOnPanel(bool onPanel) {
            _onPanel = onPanel;
            SyncRayLength();
        }

        /// <summary>The left controller's pointing ray, if it has one.</summary>
        public XRRayInteractor LeftPointer => _leftPointer;
        /// <summary>The right controller's pointing ray, if it has one.</summary>
        public XRRayInteractor RightPointer => _rightPointer;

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
            XrControllerDefaults.Apply(_leftHand, left: true, Head, _handReach);
            XrControllerDefaults.Apply(_rightHand, left: false, Head, _handReach);
            _leftPointer = PointerOf(_leftHand);
            _rightPointer = PointerOf(_rightHand);
            AddReachCursors();
            SyncRayLength();
        }

        // The distances can change in the Inspector at run time.
        void Update() => SyncRayLength();

        /// <summary>
        /// Keeps the rays as long as the grab distance, so the line ends where grabbing ends; the
        /// rays only grab and press menus, as hands act on what they are near.
        /// </summary>
        void SyncRayLength() {
            float length = _onPanel ? _menuDistance : _grabDistance;
            if (_leftPointer != null && !Mathf.Approximately(_leftPointer.maxRaycastDistance, length)) _leftPointer.maxRaycastDistance = length;
            if (_rightPointer != null && !Mathf.Approximately(_rightPointer.maxRaycastDistance, length)) _rightPointer.maxRaycastDistance = length;
        }

        /// <summary>A marker on what each hand's <see cref="Interactor"/> reaches, as there is no ray to show it.</summary>
        void AddReachCursors() {
            Transform player = PlayerPhysics.PlayerRoot(this);
            if (player == null) return;
            foreach (Interactor interactor in player.GetComponentsInChildren<Interactor>(true)) {
                Transform hand = HandTransform(interactor.Hand);
                if (hand != null && !hand.TryGetComponent(out XrReachCursor _)) hand.gameObject.AddComponent<XrReachCursor>().Init(interactor, Head);
            }
        }

        public override bool Supports(PlayerMode mode) => mode == PlayerMode.VR;

        public override bool InteractsByReach => true;

        /// <summary>Around the hand's controller, unless it is untracked or its ray is on a menu.</summary>
        public override bool TryGetReach(Handedness hand, out Vector3 point, out float radius) {
            Transform controller = HandTransform(hand);
            point = controller != null ? controller.position : default;
            radius = _handReach;
            return ControlEnabled && IsUsable(controller) && !IsPointingAtUiWith(hand);
        }

        internal bool TryGetConversationRay(Handedness hand, out Ray ray) {
            ray = default;
            XRRayInteractor pointer = hand == Handedness.Left ? _leftPointer : _rightPointer;
            if (pointer == null || !pointer.isActiveAndEnabled || !TryGetReach(hand, out _, out _))
                return false;
            if (pointer.TryGetComponent(out XRInteractorLineVisual line) && !line.isActiveAndEnabled)
                return false;
            Transform source = pointer.rayOriginTransform != null ? pointer.rayOriginTransform : pointer.transform;
            ray = new Ray(source.position, source.forward);
            return true;
        }

        /// <summary>Along the pointing hand's ray, or from the head (gaze) when no hand is tracked.</summary>
        public override bool TryGetAimRay(out Ray ray) {
            XRRayInteractor pointer = Pointer;
            Transform source = pointer != null && pointer.rayOriginTransform != null ? pointer.rayOriginTransform
                : PointingHand != null ? PointingHand : Head;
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

        /// <summary>The hand's pointing ray: an XRI ray interactor that is not the teleport ray.</summary>
        static XRRayInteractor PointerOf(Transform hand) {
            if (hand == null) return null;
            foreach (XRRayInteractor ray in hand.GetComponentsInChildren<XRRayInteractor>(true)) {
                if (!XrLocomotion.IsTeleportInteractor(ray)) return ray;
            }
            return null;
        }
    }
}
