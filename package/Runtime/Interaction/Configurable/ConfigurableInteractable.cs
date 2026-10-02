using System.Collections.Generic;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// An <see cref="Interactable"/> whose interactions are a list of <see cref="InteractionEntry"/>
    /// set up in the Inspector, so most objects need no interaction code: the object's own
    /// behaviour lives in a plain component (a door, a lamp) and the entries say how the player,
    /// or a trigger or an NPC, may use it. Entries are offered in list order, before any
    /// <see cref="Interaction"/> components on the same object.
    /// </summary>
    public class ConfigurableInteractable : Interactable {
        [SerializeField] List<InteractionEntry> _entries = new();

        public IReadOnlyList<InteractionEntry> Entries => _entries;

        /// <summary>Adds an entry at run time (or from tests and tools).</summary>
        public InteractionEntry AddEntry(InteractionEntry entry) {
            _entries.Add(entry);
            RefreshInteractions();
            return entry;
        }

        /// <summary>The entry with this label, or null.</summary>
        public InteractionEntry FindEntry(string label) => _entries.Find(e => e != null && e.Label == label);

        /// <summary>
        /// Runs an entry for any actor, the way a trigger zone or an NPC would. Returns whether its
        /// actions ran.
        /// </summary>
        public bool Interact(int index, GameObject actor, Interactable held = null) {
            if (index < 0 || index >= _entries.Count || _entries[index] == null) return false;
            return _entries[index].TryRun(InteractionContext.ForActor(this, actor, held));
        }

        public bool Interact(string label, GameObject actor, Interactable held = null) {
            InteractionEntry entry = FindEntry(label);
            return entry != null && entry.TryRun(InteractionContext.ForActor(this, actor, held));
        }

        protected override void CollectInteractions(List<IInteraction> into) {
            foreach (InteractionEntry entry in _entries) {
                if (entry == null) continue;
                entry.Owner = this;
                into.Add(entry);
            }
            var components = new List<IInteraction>();
            GetComponents(components);
            into.AddRange(components);
        }

#if UNITY_EDITOR
        void OnValidate() {
            UnshareReferences();
            RefreshInteractions();
        }

        /// <summary>
        /// Duplicating a list element in the Inspector copies the entry but shares its conditions and
        /// actions with the original (verified on 6000.6), so editing one would change both. Give
        /// each duplicate its own copy.
        /// </summary>
        void UnshareReferences() {
            var seen = new List<object>();
            bool changed = false;
            foreach (InteractionEntry entry in _entries) {
                if (entry == null) continue;
                entry.UseAlternateLabelWhen = Unshare(entry.UseAlternateLabelWhen, seen, ref changed);
                UnshareList(entry.Conditions, seen, ref changed);
                UnshareList(entry.Requirements, seen, ref changed);
                UnshareList(entry.Actions, seen, ref changed);
            }
            if (changed) UnityEditor.EditorUtility.SetDirty(this);
        }

        static void UnshareList<T>(List<T> list, List<object> seen, ref bool changed) where T : class {
            for (int i = 0; i < list.Count; i++) list[i] = Unshare(list[i], seen, ref changed);
        }

        static T Unshare<T>(T value, List<object> seen, ref bool changed) where T : class {
            if (value == null) return null;
            if (!seen.Exists(s => ReferenceEquals(s, value))) {
                seen.Add(value);
                return value;
            }
            changed = true;
            var copy = (T)JsonUtility.FromJson(JsonUtility.ToJson(value), value.GetType());
            seen.Add(copy);
            return copy;
        }
#endif
    }
}
