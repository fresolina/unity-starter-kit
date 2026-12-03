using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace Acurati.StarterKit {
    /// <summary>
    /// Makes the interactable something the player can pick up. On a flat screen it is an action,
    /// "Pick up key", that puts the item in the <see cref="Grabber"/>'s hold anchor. In VR it is
    /// physical, through the XR Interaction Toolkit: the item gets an <see cref="XRGrabInteractable"/>
    /// (unless it already has one to tune in the Inspector) and is picked up with a controller's grip
    /// button. Either way the player's <see cref="Grabber"/> reports it as held, so the held item's
    /// interactions ("Light candle", a key on a lock) work the same.
    /// The item needs a <see cref="Rigidbody"/> to be grabbed in VR.
    /// <para>
    /// A grab anchor (a child transform) sets how the item sits in the hand: the anchor is placed on
    /// the hold anchor on a flat screen, and on the controller's attach point in VR. Its forward axis
    /// points away from the hand and its up axis is up, so a candle's anchor sits low on the wax
    /// unrotated, and a key's sits at the bow, turned so the blade points forward. Without one the
    /// item is held at its origin on a flat screen, and where the hand took it in VR.
    /// </para>
    /// </summary>
    public class Grab : Interaction {
        [SerializeField, Tooltip("Optional. The point and orientation the item is held by, in VR and on a flat screen. Forward points away from the hand, up is up.")]
        Transform _grabAnchor;

        XRGrabInteractable _xrGrab;

        /// <summary>The XRI component that grabs the item in VR, or null when the item has no Rigidbody.</summary>
        public XRGrabInteractable XrGrab => _xrGrab;

        /// <summary>
        /// Raised just before the item is taken, into the hold anchor or a VR hand, and before the
        /// hold notes where the item was so it can put it back when let go. An item stuck to
        /// something (a charge on a door) comes loose here. In VR only with the kit's own
        /// <see cref="GrabInteractable"/>, which Grab adds unless the item has an XRI grab already.
        /// </summary>
        public event System.Action<Grab> Taking;

        internal void NotifyTaking() => Taking?.Invoke(this);

        /// <summary>Where the item is held by, or null to hold it at its origin (flat) or where the hand took it (VR).</summary>
        public Transform GrabAnchor {
            get => _grabAnchor;
            set {
                _grabAnchor = value;
                ApplyAnchorToXrGrab();
            }
        }

        /// <summary>
        /// The item's pose in the space of the hand holding it, such that its grab anchor lands on the
        /// hand: identity without a grab anchor. Distances are in world units, so the hand should be unscaled.
        /// </summary>
        public Pose PoseInHand {
            get {
                if (_grabAnchor == null) return Pose.identity;
                Quaternion toAnchor = Quaternion.Inverse(_grabAnchor.rotation);
                return new Pose(toAnchor * (transform.position - _grabAnchor.position), toAnchor * transform.rotation);
            }
        }

        // Kept: a constant.
        [NoAutoStaticsCleanup]
        static readonly LocalizedText s_pickUp = new("Pick up {0}");
        // Kept: a constant.
        [NoAutoStaticsCleanup]
        static readonly LocalizedText s_drop = new("Drop {0}");

        /// <summary>"Pick up key", in the player's language; a Display Name set in the Inspector may hold {0} for the item's name.</summary>
        public override string DisplayName => HasDisplayName
            ? Localization.Format(base.DisplayName, Interactable.DisplayName)
            : s_pickUp.Format(Interactable.DisplayName);

        /// <summary>The name of the Drop action offered while this item is held.</summary>
        public virtual string DropDisplayName => s_drop.Format(Interactable.DisplayName);

        public override bool IsAvailable(Interactor interactor) =>
            interactor.Grabber != null && !interactor.Grabber.IsHolding
            && (interactor.Rig == null || interactor.Rig.Mode != PlayerMode.VR);

        public override void Execute(Interactor interactor) => interactor.Grabber.Grab(Interactable);

        void Awake() {
            if (!TryGetComponent(out _xrGrab)) {
                if (!TryGetComponent(out Rigidbody _)) {
                    Debug.LogWarning($"{name} has no Rigidbody, so it cannot be grabbed in VR.", this);
                    return;
                }
                _xrGrab = gameObject.AddComponent<GrabInteractable>();
                // Held where the hand took it, not snapped to the item's origin.
                _xrGrab.useDynamicAttach = true;
            }
            if (_xrGrab is GrabInteractable own) own.Owner = this;
            ApplyAnchorToXrGrab();
            _xrGrab.selectEntered.AddListener(OnGrabbed);
            _xrGrab.selectExited.AddListener(OnReleased);
        }

        void ApplyAnchorToXrGrab() {
            if (_xrGrab == null || _grabAnchor == null) return;
            // The anchor goes in the hand, wherever on the item the hand took it.
            _xrGrab.attachTransform = _grabAnchor;
            _xrGrab.useDynamicAttach = false;
        }

        void OnEnable() {
            if (_xrGrab != null) _xrGrab.enabled = true;
        }

        void OnDisable() {
            // A disabled Grab (an armed charge) must not be grabbed in VR either.
            if (_xrGrab != null) _xrGrab.enabled = false;
        }

        void OnDestroy() {
            if (_xrGrab == null) return;
            _xrGrab.selectEntered.RemoveListener(OnGrabbed);
            _xrGrab.selectExited.RemoveListener(OnReleased);
        }

        void OnGrabbed(SelectEnterEventArgs args) {
            Grabber grabber = GrabberOf(args.interactorObject);
            if (grabber != null) grabber.HoldInHand(Interactable, _xrGrab, grabber.HandOf(args.interactorObject.transform));
        }

        void OnReleased(SelectExitEventArgs args) {
            Grabber grabber = GrabberOf(args.interactorObject);
            if (grabber != null) grabber.ReleaseFromHand(Interactable);
        }

        static Grabber GrabberOf(UnityEngine.XR.Interaction.Toolkit.Interactors.IXRSelectInteractor interactor) =>
            interactor != null ? interactor.transform.GetComponentInParent<Grabber>() : null;
    }
}
