using System.Collections.Generic;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// A spot on an object where touching it with a held item counts: a fireplace's fire bed, a
    /// keyhole. When an item the player holds enters it, the entries ticked
    /// <see cref="InteractionEntry.RunOnTouch"/> run without a button, as if the player had aimed at
    /// this object and pressed it: this object's own ("Light fire", needing a lit flame in hand) and
    /// the held item's ("Unlock door", on the lock it is aimed at). A touch explains nothing, so a
    /// cold candle brushing the hearth just does nothing.
    /// <para>
    /// Put it on a child of the interactable, with a trigger collider shaped like the spot; keep it
    /// small where an accidental touch would matter. It reacts in VR only unless told otherwise, as
    /// on flat screens the held item moves with the camera and would touch things in passing.
    /// </para>
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public class TouchArea : MonoBehaviour {
        [SerializeField, Tooltip("The object being touched. Defaults to the one this is under.")]
        ConfigurableInteractable _interactable;
        [SerializeField, Tooltip("Also react on flat screens, where the held item moves with the camera.")]
        bool _flatScreens;

        // How many colliders of each item are inside, so an item made of several touches once.
        readonly Dictionary<Interactable, int> _inside = new();
        readonly List<Interactable> _gone = new();

        public ConfigurableInteractable Interactable => _interactable;
        public bool FlatScreens { get => _flatScreens; set => _flatScreens = value; }

        void Awake() {
            if (_interactable == null) _interactable = GetComponentInParent<ConfigurableInteractable>();
        }

        void OnDisable() => _inside.Clear();

        void OnTriggerEnter(Collider other) {
            Interactable item = ItemOf(other);
            if (item == null || item == _interactable) return;
            ForgetDestroyed();
            _inside.TryGetValue(item, out int count);
            _inside[item] = count + 1;
            if (count > 0) return;

            Grabber grabber = Grabber.HolderOf(item);
            if (grabber == null) return;
            if (!_flatScreens && StarterKitSettings.CurrentMode != PlayerMode.VR) return;
            Touch(item, grabber);
        }

        void OnTriggerExit(Collider other) {
            Interactable item = ItemOf(other);
            if (item == null || !_inside.TryGetValue(item, out int count)) return;
            if (count > 1) _inside[item] = count - 1;
            else _inside.Remove(item);
        }

        /// <summary>
        /// Runs the touch entries for <paramref name="item"/>, held by <paramref name="grabber"/>,
        /// touching this spot: this object's, then the item's. Returns how many ran.
        /// </summary>
        public int Touch(Interactable item, Grabber grabber) {
            if (_interactable == null || item == null) return 0;
            Interactor interactor = grabber != null ? grabber.GetComponent<Interactor>() : null;
            GameObject actor = interactor != null ? interactor.gameObject : grabber != null ? grabber.gameObject : null;
            int ran = RunTouchEntries(_interactable, new InteractionContext(_interactable, actor, item, _interactable, interactor));
            if (item is ConfigurableInteractable tool) {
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
            foreach (Interactable item in _gone) _inside.Remove(item);
        }

#if UNITY_EDITOR
        void Reset() {
            GetComponent<Collider>().isTrigger = true;
        }
#endif
    }
}
