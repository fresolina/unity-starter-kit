using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// Adds Save and Load buttons to the <see cref="SettingsMenu"/> on the same object, and tells the
    /// player how it went. Load starts the level over with the saved state in it, so its message comes
    /// from the reloaded level's menu.
    /// </summary>
    [RequireComponent(typeof(SettingsMenu))]
    public class SaveMenuButtons : MonoBehaviour {
        [SerializeField, Tooltip("The save slot both buttons use.")]
        string _slot = SaveGame.DefaultSlot;
        [SerializeField] string _saveLabel = "Save";
        [SerializeField] string _loadLabel = "Load";

        [Header("Messages")]
        [SerializeField] string _saved = "Game saved.";
        [SerializeField] string _loaded = "Game loaded.";
        [SerializeField] string _nothingToLoad = "There is no saved game yet.";
        [SerializeField] string _saveFailed = "The game could not be saved.";
        [SerializeField] string _loadFailed = "The saved game could not be loaded.";

        void Awake() {
            var menu = GetComponent<SettingsMenu>();
            menu.AddButton(_saveLabel, Save);
            menu.AddButton(_loadLabel, Load);
        }

        void OnEnable() => SaveGame.Loaded += OnLoaded;
        void OnDisable() => SaveGame.Loaded -= OnLoaded;

        void Save() => PlayerMessages.Show(SaveGame.Save(_slot) ? _saved : _saveFailed);

        void Load() {
            if (!SaveGame.HasSave(_slot)) PlayerMessages.Show(_nothingToLoad);
            else if (!SaveGame.Load(_slot)) PlayerMessages.Show(_loadFailed);
        }

        void OnLoaded(string slot) {
            if (slot == _slot) PlayerMessages.Show(_loaded);
        }
    }
}
