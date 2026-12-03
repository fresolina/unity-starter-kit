using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace Acurati.StarterKit {
    /// <summary>
    /// What the player holds. On a flat screen one item at a time sits in the active rig's
    /// <see cref="PlayerRig.HoldAnchor"/> in front of the camera, put there by <see cref="Grab"/> and
    /// let go with "Drop"; an item whose Grab has a grab anchor is held by that anchor. It counts as
    /// in the right hand, the flat screen's <see cref="Interactor"/>. In VR each hand holds its own
    /// item through the XR Interaction Toolkit (grip on an item with <see cref="Grab"/>), and each
    /// hand's interactor offers that item's interactions; an item held on a flat screen is let go
    /// when the player switches to VR. Other interactions can ask what is held, such as a fireplace
    /// that needs a lit candle.
    /// </summary>
    [AutoStaticsCleanup]
    public partial class Grabber : MonoBehaviour {
        [SerializeField, Tooltip("Supplies the hold anchor. Defaults to the one in the scene.")]
        PlayerRigSwitcher _rigs;
        [SerializeField, Tooltip("Speed given to a dropped item along the view direction, in m/s.")]
        float _dropSpeed = 1f;

        Interactable _held;
        Rigidbody _heldBody;
        bool _bodyWasKinematic;
        Transform _heldParent;
        IInteraction _dropInteraction;
        readonly List<(Interactable Item, XRGrabInteractable Grab, Handedness Hand)> _inHands = new();
        static readonly List<Grabber> s_active = new();

        /// <summary>
        /// The item in the hold anchor, or else the item taken last by a VR hand. With two hands,
        /// ask <see cref="HeldIn"/> or the interactor of the hand instead.
        /// </summary>
        public Interactable Held => _held != null ? _held : _inHands.Count > 0 ? _inHands[^1].Item : null;

        /// <summary>What <paramref name="hand"/> holds: on a flat screen the item in the hold anchor counts as in the right hand.</summary>
        public Interactable HeldIn(Handedness hand) {
            if (_held != null && hand == Handedness.Right) return _held;
            for (int i = _inHands.Count - 1; i >= 0; i--) {
                if (_inHands[i].Hand == hand) return _inHands[i].Item;
            }
            return null;
        }
        public bool IsHolding => Held != null;
        public IInteraction DropInteraction => _dropInteraction ??= new DropAction(this);

        /// <summary>Raised when the held item changed, with the new item or null.</summary>
        public event Action<Interactable> HeldChanged;

        void Awake() {
            if (_rigs == null) _rigs = PlayerRigSwitcher.For(this);
        }

        void OnEnable() {
            s_active.Add(this);
            if (_rigs != null) _rigs.RigChanged += OnRigChanged;
        }

        void OnDisable() {
            s_active.Remove(this);
            if (_rigs != null) _rigs.RigChanged -= OnRigChanged;
        }

        public bool TryGetHeld<T>(out T component) {
            Interactable held = Held;
            if (held != null && held.TryGetComponent(out component)) return true;
            component = default;
            return false;
        }

        /// <summary>Takes <paramref name="item"/> into the hold anchor. Fails while already holding.</summary>
        public bool Grab(Interactable item) {
            if (item == null || IsHolding) return false;
            Transform anchor = CurrentAnchor();
            if (anchor == null) return false;

            // Before noting where it was: an item stuck to something comes loose first.
            if (item.TryGetComponent(out Grab grab)) grab.NotifyTaking();
            _held = item;
            _heldParent = item.transform.parent;
            _heldBody = item.GetComponent<Rigidbody>();
            if (_heldBody != null) {
                _bodyWasKinematic = _heldBody.isKinematic;
                _heldBody.isKinematic = true;
            }

            AttachTo(anchor);
            HeldChanged?.Invoke(_held);
            return true;
        }

        /// <summary>
        /// Lets go of the held item where it is, giving it a little forward speed. An item held by a
        /// VR hand is released from that hand, as if the player opened it.
        /// </summary>
        public Interactable Drop() {
            if (_held == null) return ReleaseLastFromHand();
            Interactable item = _held;

            item.transform.SetParent(_heldParent, true);

            if (_heldBody != null) {
                _heldBody.isKinematic = _bodyWasKinematic;
                if (!_bodyWasKinematic) {
                    Transform head = _rigs != null && _rigs.ActiveRig != null ? _rigs.ActiveRig.Head : null;
                    _heldBody.linearVelocity = head != null ? head.forward * _dropSpeed : Vector3.zero;
                    _heldBody.angularVelocity = Vector3.zero;
                }
            }

            _held = null;
            _heldBody = null;
            _heldParent = null;
            HeldChanged?.Invoke(null);
            return item;
        }

        /// <summary>Lets go of everything, in the hold anchor and in both hands.</summary>
        public void DropAll() {
            if (_held != null) Drop();
            while (_inHands.Count > 0) ReleaseLastFromHand();
        }

        /// <summary>A VR hand took <paramref name="item"/>; called by <see cref="Grab"/>.</summary>
        internal void HoldInHand(Interactable item, XRGrabInteractable grab, Handedness hand) {
            if (item == null) return;
            _inHands.RemoveAll(entry => entry.Item == item);
            _inHands.Add((item, grab, hand));
            HeldChanged?.Invoke(Held);
        }

        /// <summary>Which hand of the active VR rig <paramref name="part"/> (an XRI interactor) belongs to; right when it cannot tell.</summary>
        internal Handedness HandOf(Transform part) {
            var rig = _rigs != null ? _rigs.ActiveRig as XrPlayerRig : null;
            return rig != null && rig.LeftHand != null && part != null && part.IsChildOf(rig.LeftHand)
                ? Handedness.Left
                : Handedness.Right;
        }

        /// <summary>A VR hand let go of <paramref name="item"/>; called by <see cref="Grab"/>.</summary>
        internal void ReleaseFromHand(Interactable item) {
            if (_inHands.RemoveAll(entry => entry.Item == item) > 0) HeldChanged?.Invoke(Held);
        }

        /// <summary>
        /// Lets go of <paramref name="item"/> if this grabber holds it, in the hold anchor or in a VR
        /// hand, and returns it; null otherwise. With two hands full, this is the way to let go of
        /// the one that is not <see cref="Held"/>.
        /// </summary>
        public Interactable Drop(Interactable item) {
            if (item == null) return null;
            if (item == _held) return Drop();
            int index = _inHands.FindIndex(entry => entry.Item == item);
            return index >= 0 ? ReleaseFromHandAt(index) : null;
        }

        /// <summary>The interactor of the hand holding <paramref name="item"/>, or null when this grabber does not hold it.</summary>
        public Interactor InteractorHolding(Interactable item) {
            if (!Holds(item)) return null;
            Handedness hand = item == _held ? Handedness.Right : _inHands.Find(entry => entry.Item == item).Hand;
            foreach (Interactor interactor in GetComponentsInChildren<Interactor>()) {
                if (interactor.Hand == hand) return interactor;
            }
            return null;
        }

        /// <summary>Whether <paramref name="item"/> is in the hold anchor or in either VR hand.</summary>
        public bool Holds(Interactable item) =>
            item != null && (item == _held || _inHands.Exists(entry => entry.Item == item));

        /// <summary>The active grabber holding <paramref name="item"/>, or null when nobody does.</summary>
        public static Grabber HolderOf(Interactable item) {
            foreach (Grabber grabber in s_active) {
                if (grabber.Holds(item)) return grabber;
            }
            return null;
        }

        Interactable ReleaseLastFromHand() => _inHands.Count > 0 ? ReleaseFromHandAt(_inHands.Count - 1) : null;

        Interactable ReleaseFromHandAt(int index) {
            (Interactable item, XRGrabInteractable grab, _) = _inHands[index];
            // Ending the selection raises XRI's select-exit, which calls ReleaseFromHand.
            if (grab != null && grab.interactionManager != null && grab.isSelected) {
                grab.interactionManager.CancelInteractableSelection((IXRSelectInteractable)grab);
            }
            ReleaseFromHand(item);
            return item;
        }

        void OnRigChanged(PlayerRig rig) {
            if (_held == null) return;
            // VR hands hold through XRI, so an item from the flat screen's hold anchor is let go.
            Transform anchor = CurrentAnchor();
            if ((rig != null && rig.Mode == PlayerMode.VR) || anchor == null) Drop();
            else AttachTo(anchor);
        }

        void AttachTo(Transform anchor) {
            // With a grab anchor, the item sits so that its anchor lands on the hold anchor.
            Pose pose = _held.TryGetComponent(out Grab grab) ? grab.PoseInHand : Pose.identity;
            _held.transform.SetParent(anchor, false);
            _held.transform.SetLocalPositionAndRotation(pose.position, pose.rotation);
        }

        Transform CurrentAnchor() {
            PlayerRig rig = _rigs != null ? _rigs.ActiveRig : null;
            return rig != null ? rig.HoldAnchor : null;
        }

        sealed class DropAction : IInteraction {
            readonly Grabber _grabber;

            public DropAction(Grabber grabber) => _grabber = grabber;

            public string DisplayName {
                get {
                    Interactable held = _grabber._held;
                    if (held == null) return Localization.Tr("Drop");
                    return held.TryGetComponent(out Grab grab) ? grab.DropDisplayName : Localization.Tr("Drop {0}", held.DisplayName);
                }
            }
            public InteractionButton Button => InteractionButton.Drop;
            public bool IsAvailable(Interactor interactor) => _grabber._held != null && interactor.Held == _grabber._held;
            public void Execute(Interactor interactor) => _grabber.Drop();
        }
    }
}
