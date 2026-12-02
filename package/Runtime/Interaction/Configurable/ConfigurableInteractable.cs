using System.Collections.Generic;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// An <see cref="Interactable"/> whose interactions are a list of <see cref="InteractionEntry"/>,
    /// each composed from small condition and action classes. The object's behaviour lives in a
    /// plain component (a door, a flame); the entries say how it may be used. Entries are offered
    /// in list order, before any <see cref="Interaction"/> components on the same object.
    /// </summary>
    public class ConfigurableInteractable : Interactable {
        [SerializeField] List<InteractionEntry> _entries = new();

        public IReadOnlyList<InteractionEntry> Entries => _entries;

        /// <summary>Adds an entry, from code or an Editor script.</summary>
        public InteractionEntry AddEntry(InteractionEntry entry) {
            _entries.Add(entry);
            RefreshInteractions();
            return entry;
        }

        /// <summary>Runs an entry for any actor, the way an NPC would. Returns whether its actions ran.</summary>
        public bool Interact(int index, GameObject actor, Interactable held = null) {
            if (index < 0 || index >= _entries.Count || _entries[index] == null) return false;
            return _entries[index].TryRun(InteractionContext.ForActor(this, actor, held));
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
            var lists = new List<System.Collections.IList>();
            foreach (InteractionEntry entry in _entries) {
                if (entry == null) continue;
                lists.Add(entry.Conditions);
                lists.Add(entry.Requirements);
                lists.Add(entry.Actions);
            }
            if (InteractionParts.Unshare(lists.ToArray())) UnityEditor.EditorUtility.SetDirty(this);
            RefreshInteractions();
        }
#endif
    }
}
