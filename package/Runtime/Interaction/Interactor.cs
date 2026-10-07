using System;
using System.Collections.Generic;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// The player's side of interacting. Finds the <see cref="Interactable"/> the active rig points
    /// at (screen centre on desktop, pointing hand in VR) or the one tapped in point and click, and
    /// lists what can be done right now: the aimed object's interactions plus those of the held item,
    /// each with the <see cref="InteractionButton"/> it goes on. <see cref="InteractorInput"/> runs
    /// them by button, the HUD's tap buttons by index.
    /// </summary>
    public class Interactor : MonoBehaviour {
        [SerializeField, Tooltip("Supplies the active rig. Defaults to the one in the scene.")]
        PlayerRigSwitcher _rigs;
        [SerializeField, Tooltip("Optional; held items add their interactions, and Drop.")]
        Grabber _grabber;
        [SerializeField, Tooltip("How far from the eyes the player can interact, in metres.")]
        float _reach = 3f;
        [SerializeField] LayerMask _layers = ~0;
        [SerializeField] QueryTriggerInteraction _triggers = QueryTriggerInteraction.Collide;

        readonly List<IInteraction> _available = new();
        readonly List<InteractionButton> _buttons = new();
        readonly List<IInteraction> _previous = new();
        readonly List<InteractionButton> _previousButtons = new();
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
        /// <summary>
        /// The button each interaction in <see cref="Available"/> goes on, at the same index: the one it
        /// asks for, or for <see cref="InteractionButton.Auto"/>, Interact on the aimed object and Use
        /// on the held item. Never Auto.
        /// </summary>
        public IReadOnlyList<InteractionButton> Buttons => _buttons;
        public Grabber Grabber => _grabber;
        public PlayerRig Rig => _rigs != null ? _rigs.ActiveRig : null;
        public float Reach { get => _reach; set => _reach = Mathf.Max(0f, value); }

        /// <summary>Raised when the aimed object or the list of available interactions changed.</summary>
        public event Action<Interactor> Changed;
        /// <summary>Raised after an interaction ran.</summary>
        public event Action<Interactor, IInteraction> Interacted;

        void Awake() {
            _playerRoot = PlayerPhysics.PlayerRoot(this);
            if (_rigs == null) _rigs = PlayerRigSwitcher.For(this);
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
            _previousButtons.Clear();
            _previousButtons.AddRange(_buttons);
            _available.Clear();
            _buttons.Clear();

            Interactable held = _grabber != null ? _grabber.Held : null;
            if (aimed != null && aimed != held) Collect(aimed, InteractionButton.Interact);
            if (held != null) Collect(held, InteractionButton.Use);
            if (_grabber != null && _grabber.DropInteraction.IsAvailable(this)) Add(_grabber.DropInteraction, InteractionButton.Drop);

            if (aimedChanged || !SameInteractions()) Changed?.Invoke(this);
        }

        /// <summary>Lists <paramref name="source"/>'s available interactions; those set to Auto go on <paramref name="auto"/>.</summary>
        void Collect(Interactable source, InteractionButton auto) {
            int start = _available.Count;
            source.GetAvailableInteractions(this, _available);
            for (int i = start; i < _available.Count; i++) _buttons.Add(ButtonOf(_available[i], auto));
        }

        void Add(IInteraction interaction, InteractionButton auto) {
            _available.Add(interaction);
            _buttons.Add(ButtonOf(interaction, auto));
        }

        static InteractionButton ButtonOf(IInteraction interaction, InteractionButton auto) =>
            interaction.Button == InteractionButton.Auto ? auto : interaction.Button;

        Interactable FindAimed() {
            PlayerRig rig = Rig;
            if (rig == null || !rig.ControlEnabled) return null;
            // On a VR menu the trigger clicks the menu, so nothing in the world is aimed at.
            if (rig is XrPlayerRig xr && xr.IsPointingAtUi) return null;

            if (rig.TryGetAimRay(out Ray ray)) {
                _selected = null;
                // A VR hand holds its item outside the player, right where the aim ray starts.
                Interactable held = _grabber != null ? _grabber.Held : null;
                if (PlayerPhysics.Raycast(ray, out RaycastHit hit, _reach, _layers, _triggers, _playerRoot, held != null ? held.transform : null)) {
                    _aimPoint = hit.point;
                    return hit.collider.GetComponentInParent<Interactable>();
                }
                return null;
            }

            if (_selected != null && (!_selected.isActiveAndEnabled || !IsInReach(_selected))) _selected = null;
            if (_selected != null) _aimPoint = _selected.transform.position;
            return _selected;
        }

        // The buttons too: an interaction may ask for another button while it stays listed.
        bool SameInteractions() {
            if (_previous.Count != _available.Count) return false;
            for (int i = 0; i < _available.Count; i++) {
                if (!ReferenceEquals(_previous[i], _available[i]) || _previousButtons[i] != _buttons[i]) return false;
            }
            return true;
        }

        // Measure to the nearest collider surface, so a big object is reachable from its side.
        static float DistanceTo(Interactable interactable, Vector3 point) =>
            PlayerPhysics.TryClosestPoint(interactable.gameObject, point, out Vector3 closest)
                ? Vector3.Distance(point, closest)
                : Vector3.Distance(point, interactable.transform.position);
    }
}
