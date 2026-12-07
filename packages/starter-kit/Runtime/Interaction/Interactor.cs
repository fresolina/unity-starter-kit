using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// One of the player's hands at interacting. Finds its target: on a flat screen the
    /// <see cref="Interactable"/> at the screen centre, or the one tapped in point and click; where the
    /// rig <see cref="PlayerRig.InteractsByReach"/>, the one nearest what reaches: the hand in VR,
    /// with a pointing fallback for conversations, or in third person what is in front of the body. Then lists what can be done
    /// right now: the target's interactions plus those of the item in this hand, each with the
    /// <see cref="InteractionButton"/> it goes on. <see cref="InteractorInput"/> runs them by button,
    /// the HUD's tap buttons by index.
    /// <para>
    /// The player has one per VR hand. Flat screens use the right hand's, and it holds the
    /// flat screen's held item.
    /// </para>
    /// </summary>
    public class Interactor : MonoBehaviour {
        [SerializeField, Tooltip("Supplies the active rig. Defaults to the one in the scene.")]
        PlayerRigSwitcher _rigs;
        [SerializeField, Tooltip("Optional; held items add their interactions, and Drop. Defaults to the player's.")]
        Grabber _grabber;
        [SerializeField, Tooltip("The VR hand this is. Flat screens use the right hand's.")]
        Handedness _hand = Handedness.Right;
        [SerializeField, Tooltip("How far from the eyes the player can interact, in metres.")]
        float _reach = 3f;
        [SerializeField] LayerMask _layers = ~0;
        [SerializeField] QueryTriggerInteraction _triggers = QueryTriggerInteraction.Collide;

        // Kept: a scratch buffer, filled anew by each query.
        [NoAutoStaticsCleanup]
        static readonly Collider[] s_nearby = new Collider[32];
        readonly List<IInteraction> _available = new();
        readonly List<InteractionButton> _buttons = new();
        readonly List<IInteraction> _previous = new();
        readonly List<InteractionButton> _previousButtons = new();
        Interactable _aimed;
        Interactable _selected;
        Vector3 _aimPoint;
        Transform _playerRoot;

        /// <summary>What this hand targets: what the player points at, selected, or (VR) reaches; null when nothing.</summary>
        public Interactable Aimed => _aimed;
        /// <summary>Where on the target: the aim ray's hit, or the point of its surface nearest the reaching hand.</summary>
        public Vector3 AimPoint => _aimPoint;
        public Handedness Hand => _hand;
        /// <summary>The item in this hand, whose interactions this interactor offers.</summary>
        public Interactable Held => _grabber != null ? _grabber.HeldIn(_hand) : null;
        /// <summary>
        /// What can be done now: the aimed object first, then the held item. On flat screens the
        /// actions combining the two that are on Interact come before both.
        /// </summary>
        public IReadOnlyList<IInteraction> Available => _available;
        /// <summary>
        /// The button each interaction in <see cref="Available"/> goes on, at the same index: the one it
        /// asks for, or for <see cref="InteractionButton.Auto"/>, Interact on the aimed object and Use
        /// on the held item. On flat screens an Auto action that combines the two
        /// (<see cref="ICombiningInteraction"/>) goes on Interact. Never Auto.
        /// </summary>
        public IReadOnlyList<InteractionButton> Buttons => _buttons;
        public Grabber Grabber => _grabber;
        /// <summary>
        /// Set by a game that runs one interaction on the left mouse button: gives the index in
        /// <see cref="Available"/> a click runs now, or -1. The HUD marks that action with a mouse icon.
        /// </summary>
        public Func<int> MouseClickIndex { get; set; }
        public PlayerRig Rig => _rigs != null ? _rigs.ActiveRig : null;
        public float Reach { get => _reach; set => _reach = Mathf.Max(0f, value); }

        /// <summary>Whether the item in this hand has a <typeparamref name="T"/>, such as a lit flame.</summary>
        public bool TryGetHeld<T>(out T component) {
            Interactable held = Held;
            if (held != null && held.TryGetComponent(out component)) return true;
            component = default;
            return false;
        }

        /// <summary>Raised when the aimed object or the list of available interactions changed.</summary>
        public event Action<Interactor> Changed;
        /// <summary>Raised after an interaction ran.</summary>
        public event Action<Interactor, IInteraction> Interacted;

        void Awake() {
            _playerRoot = PlayerPhysics.PlayerRoot(this);
            if (_rigs == null) _rigs = PlayerRigSwitcher.For(this);
            if (_grabber == null) _grabber = GetComponentInParent<Grabber>();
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

        /// <summary>
        /// Runs <paramref name="interaction"/>. One that is offered but still misses something
        /// (<see cref="IExplainedInteraction"/>) does not run; the player is shown what it needs.
        /// </summary>
        public bool Interact(IInteraction interaction) {
            if (interaction == null || !interaction.IsAvailable(this)) return false;
            if (interaction is IExplainedInteraction explained) {
                string missing = explained.GetMissing(this);
                if (missing != null) {
                    PlayerMessages.Show(missing);
                    return false;
                }
            }
            interaction.Execute(this);
            Interacted?.Invoke(this, interaction);
            Refresh();
            return true;
        }

        /// <summary>Re-evaluates the aimed object and the available interactions now.</summary>
        public void Refresh() {
            Interactable aimed = FindAimed();
            Interactable previousAim = _aimed;
            // Set before asking: a held item's interactions read Aimed as what they are used on.
            _aimed = aimed;
            _previous.Clear();
            _previous.AddRange(_available);
            _previousButtons.Clear();
            _previousButtons.AddRange(_buttons);
            _available.Clear();
            _buttons.Clear();

            Interactable held = Held;
            if (aimed != null && aimed != held) Collect(aimed, InteractionButton.Interact);
            if (held != null) Collect(held, InteractionButton.Use);
            if (aimed == null && held == null && Rig is XrPlayerRig xr)
                FindPointedConversation(xr);
            // In VR the hands bring things together themselves, mostly by touch.
            if (held != null && aimed != null && Rig.Mode != PlayerMode.VR) PutCombinedOnInteract(this, _available, _buttons);
            if (_grabber != null && _grabber.DropInteraction.IsAvailable(this)) Add(_grabber.DropInteraction, InteractionButton.Drop);

            if (previousAim != _aimed || !SameInteractions()) Changed?.Invoke(this);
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

        /// <summary>
        /// Interact does the obvious thing with what the player aims at, using what is in hand: puts
        /// the actions that combine the two (<see cref="ICombiningInteraction"/>) on Interact, unless
        /// they ask for another button, and lists those on Interact first, so that they take its key
        /// before the target's own actions.
        /// </summary>
        internal static void PutCombinedOnInteract(Interactor interactor, List<IInteraction> available, List<InteractionButton> buttons) {
            int first = 0;
            for (int i = 0; i < available.Count; i++) {
                IInteraction interaction = available[i];
                if (interaction is not ICombiningInteraction combining || !combining.Combines(interactor)) continue;
                if (interaction.Button == InteractionButton.Auto) buttons[i] = InteractionButton.Interact;
                if (buttons[i] != InteractionButton.Interact) continue;
                available.RemoveAt(i);
                buttons.RemoveAt(i);
                available.Insert(first, interaction);
                buttons.Insert(first++, InteractionButton.Interact);
            }
        }

        Interactable FindAimed() {
            PlayerRig rig = Rig;
            if (rig == null || !rig.ControlEnabled) return null;
            if (rig.InteractsByReach) {
                _selected = null;
                return rig.TryGetReach(_hand, out Vector3 point, out float radius) ? Nearest(point, radius) : null;
            }
            // Flat screens aim and select with one hand.
            if (_hand != Handedness.Right) return null;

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

        void FindPointedConversation(XrPlayerRig rig) {
            if (!rig.TryGetConversationRay(_hand, out Ray ray)
                || !PlayerPhysics.Raycast(ray, out RaycastHit hit, _reach, _layers,
                    QueryTriggerInteraction.Ignore, _playerRoot))
                return;

            Interactable target = hit.collider.GetComponentInParent<Interactable>();
            if (target == null || !target.isActiveAndEnabled || (_grabber != null && _grabber.Holds(target)))
                return;

            _aimed = target;
            foreach (IInteraction interaction in target.Interactions) {
                if (interaction is Talk talk && talk != null && talk.isActiveAndEnabled && talk.IsAvailable(this))
                    Add(talk, InteractionButton.Interact);
            }
            if (_available.Count == 0) _aimed = null;
            else _aimPoint = hit.point;
        }

        /// <summary>The interactable whose surface is nearest <paramref name="hand"/>, within <paramref name="radius"/>; not the player, nor an item in either hand.</summary>
        Interactable Nearest(Vector3 hand, float radius) {
            int count = Physics.OverlapSphereNonAlloc(hand, radius, s_nearby, _layers & Physics.DefaultRaycastLayers, _triggers);
            Interactable best = null;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < count; i++) {
                Collider collider = s_nearby[i];
                if (_playerRoot != null && collider.transform.IsChildOf(_playerRoot)) continue;
                Interactable interactable = collider.GetComponentInParent<Interactable>();
                if (interactable == null || (_grabber != null && _grabber.Holds(interactable))) continue;
                Vector3 closest = collider is MeshCollider { convex: false }
                    ? collider.ClosestPointOnBounds(hand)
                    : collider.ClosestPoint(hand);
                float distance = (closest - hand).sqrMagnitude;
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                best = interactable;
                _aimPoint = closest;
            }
            return best;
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
