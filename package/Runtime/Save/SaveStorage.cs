using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>Where <see cref="SaveGame"/> keeps saved games, one text per slot.</summary>
    public interface ISaveStorage {
        bool Exists(string slot);
        /// <summary>The saved text, or null when the slot is empty.</summary>
        string Read(string slot);
        void Write(string slot, string data);
        void Delete(string slot);
    }

    /// <summary>
    /// A file per slot, <c>Saves/&lt;slot&gt;.json</c> under <see cref="Application.persistentDataPath"/>
    /// by default. A save is written to a temporary file first, so a crash cannot leave half of one.
    /// </summary>
    public class FileSaveStorage : ISaveStorage {
        public FileSaveStorage() : this(Path.Combine(Application.persistentDataPath, "Saves")) { }

        public FileSaveStorage(string folder) => Folder = folder ?? throw new ArgumentNullException(nameof(folder));

        public string Folder { get; }

        /// <summary>The file <paramref name="slot"/> is saved in.</summary>
        public string PathOf(string slot) => Path.Combine(Folder, FileName(slot) + ".json");

        public bool Exists(string slot) => File.Exists(PathOf(slot));

        public string Read(string slot) {
            string path = PathOf(slot);
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }

        public void Write(string slot, string data) {
            Directory.CreateDirectory(Folder);
            string path = PathOf(slot);
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, data);
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }

        public void Delete(string slot) {
            string path = PathOf(slot);
            if (File.Exists(path)) File.Delete(path);
        }

        static string FileName(string slot) {
            if (string.IsNullOrEmpty(slot)) throw new ArgumentException("A save slot needs a name.", nameof(slot));
            char[] invalid = Path.GetInvalidFileNameChars();
            char[] name = slot.ToCharArray();
            for (int i = 0; i < name.Length; i++) {
                if (Array.IndexOf(invalid, name[i]) >= 0) name[i] = '_';
            }
            return new string(name);
        }
    }

    /// <summary>
    /// Saves in <see cref="PlayerPrefs"/>, flushed at once. The default in WebGL builds, where
    /// PlayerPrefs is the browser's IndexedDB and files are not kept reliably.
    /// </summary>
    public class PlayerPrefsSaveStorage : ISaveStorage {
        const string KeyPrefix = "starterkit.save.";

        public bool Exists(string slot) => PlayerPrefs.HasKey(KeyPrefix + slot);

        public string Read(string slot) => Exists(slot) ? PlayerPrefs.GetString(KeyPrefix + slot) : null;

        public void Write(string slot, string data) {
            PlayerPrefs.SetString(KeyPrefix + slot, data);
            PlayerPrefs.Save();
        }

        public void Delete(string slot) {
            PlayerPrefs.DeleteKey(KeyPrefix + slot);
            PlayerPrefs.Save();
        }
    }

    /// <summary>Keeps saves in memory only. For tests, and for a game that stores them itself.</summary>
    public class MemorySaveStorage : ISaveStorage {
        readonly Dictionary<string, string> _slots = new();

        public bool Exists(string slot) => _slots.ContainsKey(slot);
        public string Read(string slot) => _slots.TryGetValue(slot, out string data) ? data : null;
        public void Write(string slot, string data) => _slots[slot] = data;
        public void Delete(string slot) => _slots.Remove(slot);
    }
}
