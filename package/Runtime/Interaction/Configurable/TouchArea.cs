using System.Collections.Generic;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// A spot on an object where touching it with an item counts: a fireplace's fire bed, a
    /// keyhole. When an item the player holds enters it, the entries ticked
    /// <see cref="InteractionEntry.RunOnTouch"/> run without a button, as if the player had aimed at
    /// this object and pressed it: this object's own ("Light fire", needing a lit flame in hand) and
    /// the held item's ("Unlock door", on the lock it is aimed at). A touch explains nothing, so a
    /// cold candle brushing the hearth just does nothing.
    /// <para>
    /// With <see cref="LooseItems"/>, an item nobody holds counts too: a burning candle thrown or
    /// dropped into the fire. It is then the held item for this object's entries, and its own
    /// entries, which are about using it in hand, do not run.
    /// </para>
    /// <para>
    /// Put it on a child of the interactable, with a trigger collider shaped like the spot; keep it
    /// small where an accidental touch would matter. Held items count in VR only unless told
    /// otherwise, as on flat screens the held item moves with the camera and would touch things in
    /// passing.
    /// </para>
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public class TouchArea : MonoBehaviour {
        [SerializeField, Tooltip("The object being touched. Defaults to the one this is under.")]
        ConfigurableInteractable _interactable;
        [SerializeField, Tooltip("Items nobody holds count too: thrown, dropped or knocked in. For a fire, not for a keyhole.")]
        bool _looseItems;
        [SerializeField, Tooltip("Held items count on flat screens too, where they move with the camera.")]
        bool _flatScreens;

        // How long an item must have been out before coming in again counts as a new touch. Physics
        // reports an item leaving and coming back when its body changes (taken, let go, stuck)
        // without it moving: a charge pulled off a door must not stick again at once.
        const float RejoinSeconds = 0.25f;

        // How many colliders of each item are inside, so an item made of several touches once.
        readonly Dictionary<Interactable, int> _inside = new();
        readonly Dictionary<Interactable, float> _leftAt = new();
        readonly List<Interactable> _gone = new();

        public ConfigurableInteractable Interactable => _interactable;
        public bool LooseItems { get => _looseItems; set => _looseItems = value; }
        public bool FlatScreens { get => _flatScreens; set => _flatScreens = value; }

        void Awake() {
            if (_interactable == null) _interactable = GetComponentInParent<ConfigurableInteractable>();
        }

        void OnDisable() {
            _inside.Clear();
            _leftAt.Clear();
        }

        void OnTriggerEnter(Collider other) {
            Interactable item = ItemOf(other);
            if (item == null || item == _interactable) return;
            ForgetDestroyed();
            _inside.TryGetValue(item, out int count);
            _inside[item] = count + 1;
            if (count > 0) return;
            bool rejoined = _leftAt.TryGetValue(item, out float left) && Time.time - left < RejoinSeconds;
            _leftAt.Remove(item);
            if (rejoined) return;

            Grabber grabber = Grabber.HolderOf(item);
            bool counts = grabber != null
                ? _flatScreens || StarterKitSettings.CurrentMode == PlayerMode.VR
                : _looseItems;
            if (counts) Touch(item, grabber);
        }

        void OnTriggerExit(Collider other) {
            Interactable item = ItemOf(other);
            if (item == null || !_inside.TryGetValue(item, out int count)) return;
            if (count > 1) {
                _inside[item] = count - 1;
            } else {
                _inside.Remove(item);
                _leftAt[item] = Time.time;
            }
        }

        /// <summary>
        /// Runs the touch entries for <paramref name="item"/> touching this spot: this object's, then,
        /// when <paramref name="grabber"/> holds it, the item's own. Null for a loose item. Returns
        /// how many ran.
        /// </summary>
        public int Touch(Interactable item, Grabber grabber) {
            if (_interactable == null || item == null) return 0;
            Interactor interactor = grabber != null ? grabber.InteractorHolding(item) : null;
            GameObject actor = interactor != null ? interactor.gameObject : grabber != null ? grabber.gameObject : null;
            int ran = RunTouchEntries(_interactable, new InteractionContext(_interactable, actor, item, _interactable, interactor));
            if (grabber != null && item is ConfigurableInteractable tool) {
                ran += RunTouchEntries(tool, new InteractionContext(tool, actor, item, _interactable, interactor));
            }
            return ran;
        }

        static int RunTouchEntries(ConfigurableInteractable owner, in InteractionContext context) {
            int ran = 0;
            foreach (InteractionEntry entry in owner.Entries) {
                if (entry != null && entry.RunOnTouch && entry.TryRun(context, explain: false)) ran++;
            }
            return ran;
        }

        static Interactable ItemOf(Collider other) {
            Rigidbody body = other.attachedRigidbody;
            return body != null ? body.GetComponent<Interactable>() : other.GetComponentInParent<Interactable>();
        }

        // An item used up inside (a key left in the lock) never leaves.
        void ForgetDestroyed() {
            _gone.Clear();
            foreach (Interactable item in _inside.Keys) {
                if (item == null) _gone.Add(item);
            }
            foreach (Interactable item in _leftAt.Keys) {
                if (item == null) _gone.Add(item);
            }
            foreach (Interactable item in _gone) {
                _inside.Remove(item);
                _leftAt.Remove(item);
            }
        }

#if UNITY_EDITOR
        void Reset() {
            GetComponent<Collider>().isTrigger = true;
        }
#endif
    }
}
