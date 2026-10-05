using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace Lotec.StarterKit {
    /// <summary>
    /// Makes the interactable something the player can pick up. On a flat screen it is an action,
    /// "Pick up key", that puts the item in the <see cref="Grabber"/>'s hold anchor. In VR it is
    /// physical, through the XR Interaction Toolkit: the item gets an <see cref="XRGrabInteractable"/>
    /// (unless it already has one to tune in the Inspector) and is picked up with a controller's grip
    /// button. Either way the player's <see cref="Grabber"/> reports it as held, so the held item's
    /// interactions ("Light candle", a key on a lock) work the same.
    /// The item needs a <see cref="Rigidbody"/> to be grabbed in VR.
    /// </summary>
    public class Grab : Interaction {
        XRGrabInteractable _xrGrab;

        /// <summary>The XRI component that grabs the item in VR, or null when the item has no Rigidbody.</summary>
        public XRGrabInteractable XrGrab => _xrGrab;

        public override string DisplayName => $"Pick up {Interactable.DisplayName}";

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
                _xrGrab = gameObject.AddComponent<XRGrabInteractable>();
                // Held where the hand took it, not snapped to the item's origin.
                _xrGrab.useDynamicAttach = true;
            }
            _xrGrab.selectEntered.AddListener(OnGrabbed);
            _xrGrab.selectExited.AddListener(OnReleased);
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
            if (grabber != null) grabber.HoldInHand(Interactable, _xrGrab);
        }

        void OnReleased(SelectExitEventArgs args) {
            Grabber grabber = GrabberOf(args.interactorObject);
            if (grabber != null) grabber.ReleaseFromHand(Interactable);
        }

        static Grabber GrabberOf(UnityEngine.XR.Interaction.Toolkit.Interactors.IXRSelectInteractor interactor) =>
            interactor != null ? interactor.transform.GetComponentInParent<Grabber>() : null;
    }
}
