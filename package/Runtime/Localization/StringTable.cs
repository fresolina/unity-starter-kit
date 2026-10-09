using System;
using System.Collections.Generic;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// One language's translations: for each text's key, the English it was translated from and the
    /// translation. List it in a <see cref="LocalizationSettings"/>. Fill it from the Dialogue window
    /// (Window > Lotec Starter Kit > Dialogue) by importing a translator's CSV, or edit it here.
    /// Create one with Assets > Create > Lotec Starter Kit > Localization > String Table.
    /// </summary>
    [CreateAssetMenu(menuName = "Lotec Starter Kit/Localization/String Table", fileName = "StringTable")]
    public class StringTable : ScriptableObject {
        [Serializable]
        public class Entry {
            [Tooltip("The text's id, or its English text when it has none.")]
            public string Key;
            [Tooltip("The English this was translated from. When the English changes, the translation is outdated and English is shown instead.")]
            [TextArea] public string Source;
            [TextArea] public string Text;

            public Entry() { }

            public Entry(string key, string source, string text) {
                Key = key;
                Source = source;
                Text = text;
            }
        }

        [SerializeField, Tooltip("The language code, such as sv or zh-Hans, as in the Localization Settings.")]
        string _language;
        [SerializeField] List<Entry> _entries = new();

        [NonSerialized] Dictionary<string, Entry> _byKey;

        public string Language {
            get => _language;
            set => _language = value;
        }

        public IReadOnlyList<Entry> Entries => _entries;

        public bool TryGet(string key, out Entry entry) {
            entry = null;
            if (string.IsNullOrEmpty(key)) return false;
            if (_byKey == null) Index();
            return _byKey.TryGetValue(key, out entry);
        }

        /// <summary>Adds or replaces the translation of <paramref name="key"/>, made from <paramref name="source"/>.</summary>
        public void Set(string key, string source, string text) {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("A translation needs a key.", nameof(key));
            if (TryGet(key, out Entry entry)) {
                entry.Source = source;
                entry.Text = text;
            } else {
                entry = new Entry(key, source, text);
                _entries.Add(entry);
                _byKey[key] = entry;
            }
            Localization.NotifyTablesChanged();
        }

        public bool Remove(string key) {
            if (!TryGet(key, out Entry entry)) return false;
            _entries.Remove(entry);
            _byKey.Remove(key);
            Localization.NotifyTablesChanged();
            return true;
        }

        /// <summary>Sorts the entries by key, so the asset diffs well.</summary>
        public void Sort() => _entries.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));

        void Index() {
            _byKey = new Dictionary<string, Entry>(_entries.Count);
            foreach (Entry entry in _entries) {
                if (!string.IsNullOrEmpty(entry.Key)) _byKey[entry.Key] = entry;
            }
        }

        void OnValidate() {
            _byKey = null;
            Localization.NotifyTablesChanged();
        }
    }
}
