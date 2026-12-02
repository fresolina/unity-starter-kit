using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// Adds the translations and voice of a <see cref="LocalizationSettings"/> while its scene is
    /// loaded, under the game's own: a level that brings its own lines, or the kit's sample. Works in
    /// the Editor too, so the Inspector and the Dialogue window see them.
    /// </summary>
    [ExecuteAlways]
    public class LocalizationSource : MonoBehaviour {
        [SerializeField] LocalizationSettings _settings;

        public LocalizationSettings Settings => _settings;

        void OnEnable() => Localization.Add(_settings);

        void OnDisable() => Localization.Remove(_settings);

        void OnValidate() {
            if (!isActiveAndEnabled) return;
            // The field may have changed: drop what was added and add what is set.
            for (int i = Localization.Added.Count - 1; i >= 0; i--) {
                LocalizationSettings added = Localization.Added[i];
                if (added != _settings && !IsUsedElsewhere(added)) Localization.Remove(added);
            }
            Localization.Add(_settings);
        }

        bool IsUsedElsewhere(LocalizationSettings settings) {
            foreach (LocalizationSource source in FindObjectsByType<LocalizationSource>()) {
                if (source != this && source.isActiveAndEnabled && source._settings == settings) return true;
            }
            return false;
        }
    }
}
