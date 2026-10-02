using System;
using System.Collections.Generic;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// Holds one item for the player, in the active rig's <see cref="PlayerRig.HoldAnchor"/>: in front
    /// of the camera on a flat screen, in the hand in VR. While holding, the item's
    /// <see cref="InteractionUsage.WhenHeld"/> interactions and "Drop" are offered by the
    /// <see cref="Interactor"/>. Other interactions can ask what is held, such as a fireplace that
    /// needs a lit candle.
    /// </summary>
    public class Grabber : MonoBehaviour {
        const int IgnoreRaycastLayer = 2;

        [SerializeField, Tooltip("Supplies the hold anchor. Defaults to the one in the scene.")]
        PlayerRigSwitcher _rigs;
        [SerializeField, Tooltip("Speed given to a dropped item along the view direction, in m/s.")]
        float _dropSpeed = 1f;

        readonly List<(Collider collider, int layer)> _heldLayers = new();
        Interactable _held;
        Rigidbody _heldBody;
        bool _bodyWasKinematic;
        Transform _heldParent;
        IInteraction _dropInteraction;

        public Interactable Held => _held;
        public bool IsHolding => _held != null;
        public IInteraction DropInteraction => _dropInteraction ??= new DropAction(this);

        /// <summary>Raised when the held item changed, with the new item or null.</summary>
        public event Action<Interactable> HeldChanged;

        void Awake() {
            if (_rigs == null) _rigs = GetComponentInParent<PlayerRigSwitcher>();
            if (_rigs == null) _rigs = FindAnyObjectByType<PlayerRigSwitcher>();
        }

        void OnEnable() {
            if (_rigs != null) _rigs.RigChanged += OnRigChanged;
        }

        void OnDisable() {
            if (_rigs != null) _rigs.RigChanged -= OnRigChanged;
        }

        public bool IsHoldingA<T>() => _held != null && _held.TryGetComponent<T>(out _);

        public bool TryGetHeld<T>(out T component) {
            if (_held != null && _held.TryGetComponent(out component)) return true;
            component = default;
            return false;
        }

        /// <summary>Takes <paramref name="item"/> into the hold anchor. Fails while already holding.</summary>
        public bool Grab(Interactable item) {
            if (item == null || _held != null) return false;
            Transform anchor = CurrentAnchor();
            if (anchor == null) return false;

            _held = item;
            _heldParent = item.transform.parent;
            _heldBody = item.GetComponent<Rigidbody>();
            if (_heldBody != null) {
                _bodyWasKinematic = _heldBody.isKinematic;
                _heldBody.isKinematic = true;
            }

            // The aim ray must see past what the player holds.
            _heldLayers.Clear();
            foreach (Collider collider in item.GetComponentsInChildren<Collider>()) {
                _heldLayers.Add((collider, collider.gameObject.layer));
                collider.gameObject.layer = IgnoreRaycastLayer;
            }

            AttachTo(anchor);
            HeldChanged?.Invoke(_held);
            return true;
        }

        /// <summary>Lets go of the held item where it is, giving it a little forward speed.</summary>
        public Interactable Drop() {
            if (_held == null) return null;
            Interactable item = _held;

            item.transform.SetParent(_heldParent, true);
            foreach ((Collider collider, int layer) in _heldLayers) {
                if (collider != null) collider.gameObject.layer = layer;
            }
            _heldLayers.Clear();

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

        void OnRigChanged(PlayerRig rig) {
            if (_held == null) return;
            Transform anchor = CurrentAnchor();
            if (anchor != null) AttachTo(anchor);
        }

        void AttachTo(Transform anchor) {
            _held.transform.SetParent(anchor, false);
            _held.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        }

        Transform CurrentAnchor() {
            PlayerRig rig = _rigs != null ? _rigs.ActiveRig : null;
            return rig != null ? rig.HoldAnchor : null;
        }

        sealed class DropAction : IInteraction {
            readonly Grabber _grabber;

            public DropAction(Grabber grabber) => _grabber = grabber;

            public string DisplayName => _grabber._held != null ? $"Drop {_grabber._held.DisplayName}" : "Drop";
            public InteractionUsage Usage => InteractionUsage.WhenHeld;
            public bool IsAvailable(Interactor interactor) => _grabber._held != null;
            public void Execute(Interactor interactor) => _grabber.Drop();
        }
    }
}
