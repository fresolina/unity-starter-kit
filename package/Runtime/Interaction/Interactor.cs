using System;
using System.Collections.Generic;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// The player's side of interacting. Finds the <see cref="Interactable"/> the active rig points
    /// at (screen centre on desktop, pointing hand in VR) or the one tapped in point and click, and
    /// lists what can be done right now: the aimed object's interactions plus those of the held item.
    /// <see cref="InteractorInput"/> and the HUD's buttons trigger them by index.
    /// </summary>
    public class Interactor : MonoBehaviour {
        [SerializeField, Tooltip("Supplies the active rig. Defaults to the one in the scene.")]
        PlayerRigSwitcher _rigs;
        [SerializeField, Tooltip("Optional; held items add their interactions, and Drop.")]
        Grabber _grabber;
        [SerializeField, Tooltip("How far from the eyes the player can interact, in metres.")]
        float _reach = 3f;
        [SerializeField] LayerMask _layers = Physics.DefaultRaycastLayers;
        [SerializeField] QueryTriggerInteraction _triggers = QueryTriggerInteraction.Collide;

        readonly List<IInteraction> _available = new();
        readonly List<IInteraction> _previous = new();
        Interactable _aimed;
        Interactable _selected;
        Vector3 _aimPoint;
        Transform _playerRoot;

        /// <summary>What the player points at or selected; null when nothing.</summary>
        public Interactable Aimed => _aimed;
        /// <summary>Where the aim ray hit the aimed object.</summary>
        public Vector3 AimPoint => _aimPoint;
        /// <summary>What can be done now: the aimed object first, then the held item.</summary>
        public IReadOnlyList<IInteraction> Available => _available;
        public Grabber Grabber => _grabber;
        public PlayerRig Rig => _rigs != null ? _rigs.ActiveRig : null;
        public float Reach { get => _reach; set => _reach = Mathf.Max(0f, value); }

        /// <summary>Raised when the aimed object or the list of available interactions changed.</summary>
        public event Action<Interactor> Changed;
        /// <summary>Raised after an interaction ran.</summary>
        public event Action<Interactor, IInteraction> Interacted;

        void Awake() {
            _playerRoot = PlayerPhysics.PlayerRoot(this);
            if (_rigs == null) _rigs = GetComponentInParent<PlayerRigSwitcher>();
            if (_rigs == null) _rigs = FindAnyObjectByType<PlayerRigSwitcher>();
            if (_grabber == null) _grabber = GetComponent<Grabber>();
        }

        void Update() => Refresh();

        /// <summary>
        /// Selects what is aimed at directly, for modes without an aim ray (point and click). Null clears
        /// it. The selection is dropped when the player moves out of reach.
        /// </summary>
        public void Select(Interactable interactable) {
            _selected = interactable;
            Refresh();
        }

        public bool IsInReach(Interactable interactable) {
            PlayerRig rig = Rig;
            if (interactable == null || rig == null || rig.Head == null) return false;
            Vector3 eyes = rig.Head.position;
            return DistanceTo(interactable, eyes) <= _reach;
        }

        /// <summary>Runs the interaction at <paramref name="index"/> in <see cref="Available"/>.</summary>
        public bool Interact(int index) {
            if (index < 0 || index >= _available.Count) return false;
            return Interact(_available[index]);
        }

        public bool Interact(IInteraction interaction) {
            if (interaction == null || !interaction.IsAvailable(this)) return false;
            interaction.Execute(this);
            Interacted?.Invoke(this, interaction);
            Refresh();
            return true;
        }

        /// <summary>Re-evaluates the aimed object and the available interactions now.</summary>
        public void Refresh() {
            Interactable aimed = FindAimed();
            bool aimedChanged = aimed != _aimed;
            // Set before asking: a held item's interactions read Aimed as what they are used on.
            _aimed = aimed;
            _previous.Clear();
            _previous.AddRange(_available);
            _available.Clear();

            Interactable held = _grabber != null ? _grabber.Held : null;
            if (aimed != null && aimed != held) aimed.GetAvailableInteractions(this, held: false, _available);
            if (held != null) held.GetAvailableInteractions(this, held: true, _available);
            if (_grabber != null && _grabber.DropInteraction.IsAvailable(this)) _available.Add(_grabber.DropInteraction);

            if (aimedChanged || !SameInteractions()) Changed?.Invoke(this);
        }

        Interactable FindAimed() {
            PlayerRig rig = Rig;
            if (rig == null || !rig.ControlEnabled) return null;

            if (rig.TryGetAimRay(out Ray ray)) {
                _selected = null;
                if (PlayerPhysics.Raycast(ray, out RaycastHit hit, _reach, _layers, _triggers, _playerRoot)) {
                    _aimPoint = hit.point;
                    return hit.collider.GetComponentInParent<Interactable>();
                }
                return null;
            }

            if (_selected != null && (!_selected.isActiveAndEnabled || !IsInReach(_selected))) _selected = null;
            if (_selected != null) _aimPoint = _selected.transform.position;
            return _selected;
        }

        bool SameInteractions() {
            if (_previous.Count != _available.Count) return false;
            for (int i = 0; i < _available.Count; i++) {
                if (!ReferenceEquals(_previous[i], _available[i])) return false;
            }
            return true;
        }

        static float DistanceTo(Interactable interactable, Vector3 point) {
            // Measure to the nearest collider surface, so a big object is reachable from its side.
            float best = float.MaxValue;
            Collider[] colliders = interactable.GetComponentsInChildren<Collider>();
            foreach (Collider collider in colliders) {
                if (!collider.enabled) continue;
                Vector3 closest = collider is MeshCollider { convex: false }
                    ? collider.ClosestPointOnBounds(point)
                    : collider.ClosestPoint(point);
                best = Mathf.Min(best, Vector3.Distance(point, closest));
            }
            return colliders.Length > 0 ? best : Vector3.Distance(point, interactable.transform.position);
        }
    }
}
