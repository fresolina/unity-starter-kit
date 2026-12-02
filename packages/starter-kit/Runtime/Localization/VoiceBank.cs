using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// One language's recorded voice: a clip per line, by the line's key (its id). Keep the clips in
    /// a folder beside the bank, named after their lines (<c>goran.thanks.wav</c>), and press
    /// <i>Fill from folder</i>, or let the Dialogue window do it for every bank. List the bank in a
    /// <see cref="LocalizationSettings"/>.
    /// Create one with Assets > Create > Acurati Starter Kit > Localization > Voice Bank.
    /// </summary>
    [CreateAssetMenu(menuName = "Acurati Starter Kit/Localization/Voice Bank", fileName = "VoiceBank")]
    public class VoiceBank : ScriptableObject {
        [Serializable]
        public class Entry {
            public string Key;
            public AudioClip Clip;

            public Entry() { }

            public Entry(string key, AudioClip clip) {
                Key = key;
                Clip = clip;
            }
        }

        [SerializeField, Tooltip("The language code of the voices, such as sv, as in the Localization Settings.")]
        string _language;
        [SerializeField, Tooltip("The folder whose clips Fill from folder lists, relative to the project. Empty: the bank's own folder.")]
        string _folder;
        [SerializeField] List<Entry> _entries = new();

        [NonSerialized] Dictionary<string, AudioClip> _byKey;

        public string Language {
            get => _language;
            set => _language = value;
        }

        public string Folder {
            get => _folder;
            set => _folder = value;
        }

        public IReadOnlyList<Entry> Entries => _entries;

        public bool TryGet(string key, out AudioClip clip) {
            clip = null;
            if (string.IsNullOrEmpty(key)) return false;
            if (_byKey == null) {
                _byKey = new Dictionary<string, AudioClip>(_entries.Count);
                foreach (Entry entry in _entries) {
                    if (!string.IsNullOrEmpty(entry.Key) && entry.Clip != null) _byKey[entry.Key] = entry.Clip;
                }
            }
            return _byKey.TryGetValue(key, out clip);
        }

        /// <summary>Adds or replaces the clip of <paramref name="key"/>; a null clip removes it.</summary>
        public void Set(string key, AudioClip clip) {
            _entries.RemoveAll(e => e.Key == key);
            if (clip != null) _entries.Add(new Entry(key, clip));
            _entries.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            _byKey = null;
        }

        /// <summary>Replaces every entry, as filling from the folder does.</summary>
        public void SetAll(IEnumerable<Entry> entries) {
            _entries.Clear();
            _entries.AddRange(entries);
            _entries.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            _byKey = null;
        }

        void OnValidate() => _byKey = null;
    }
}
