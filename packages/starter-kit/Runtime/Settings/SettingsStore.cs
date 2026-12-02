using System.Collections.Generic;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>Key-value storage behind <see cref="SettingsRegistry"/>.</summary>
    public interface ISettingsStore {
        bool HasKey(string key);
        int GetInt(string key, int fallback);
        float GetFloat(string key, float fallback);
        string GetString(string key, string fallback);
        void SetInt(string key, int value);
        void SetFloat(string key, float value);
        void SetString(string key, string value);
        void Delete(string key);
        void Flush();
    }

    /// <summary>Stores settings in <see cref="PlayerPrefs"/>.</summary>
    public class PlayerPrefsSettingsStore : ISettingsStore {
        public bool HasKey(string key) => PlayerPrefs.HasKey(key);
        public int GetInt(string key, int fallback) => PlayerPrefs.GetInt(key, fallback);
        public float GetFloat(string key, float fallback) => PlayerPrefs.GetFloat(key, fallback);
        public string GetString(string key, string fallback) => PlayerPrefs.GetString(key, fallback);
        public void SetInt(string key, int value) => PlayerPrefs.SetInt(key, value);
        public void SetFloat(string key, float value) => PlayerPrefs.SetFloat(key, value);
        public void SetString(string key, string value) => PlayerPrefs.SetString(key, value);
        public void Delete(string key) => PlayerPrefs.DeleteKey(key);
        public void Flush() => PlayerPrefs.Save();
    }

    /// <summary>Keeps settings in memory only. For tests, and for a game that persists them itself.</summary>
    public class MemorySettingsStore : ISettingsStore {
        readonly Dictionary<string, object> _values = new();

        public int FlushCount { get; private set; }

        public bool HasKey(string key) => _values.ContainsKey(key);
        public int GetInt(string key, int fallback) => _values.TryGetValue(key, out object v) && v is int i ? i : fallback;
        public float GetFloat(string key, float fallback) => _values.TryGetValue(key, out object v) && v is float f ? f : fallback;
        public string GetString(string key, string fallback) => _values.TryGetValue(key, out object v) && v is string s ? s : fallback;
        public void SetInt(string key, int value) => _values[key] = value;
        public void SetFloat(string key, float value) => _values[key] = value;
        public void SetString(string key, string value) => _values[key] = value;
        public void Delete(string key) => _values.Remove(key);
        public void Flush() => FlushCount++;
    }
}
