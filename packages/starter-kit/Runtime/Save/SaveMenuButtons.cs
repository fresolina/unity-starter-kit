using UnityEngine;
using UnityEngine.Serialization;

// Fields that were strings are texts under their old names, and the old string is read into a
// hidden field through [FormerlySerializedAs] with that same name. The analyzer flags the shared
// name, which here is what moves the value over.
#pragma warning disable UAC1018

namespace Acurati.StarterKit {
    /// <summary>
    /// Adds Save and Load buttons to the <see cref="SettingsMenu"/> on the same object, and tells the
    /// player how it went. Load starts the level over with the saved state in it, so its message comes
    /// from the reloaded level's menu.
    /// </summary>
    [RequireComponent(typeof(SettingsMenu))]
    public class SaveMenuButtons : MonoBehaviour, ISerializationCallbackReceiver {
        [SerializeField, Tooltip("The save slot both buttons use.")]
        string _slot = SaveGame.DefaultSlot;
        [SerializeField] LocalizedText _saveLabel = new("Save");
        [SerializeField] LocalizedText _loadLabel = new("Load");

        [Header("Messages")]
        [SerializeField] LocalizedText _saved = new("Game saved.");
        [SerializeField] LocalizedText _loaded = new("Game loaded.");
        [SerializeField] LocalizedText _nothingToLoad = new("There is no saved game yet.");
        [SerializeField] LocalizedText _saveFailed = new("The game could not be saved.");
        [SerializeField] LocalizedText _loadFailed = new("The saved game could not be loaded.");

        // Strings before the kit was translated; moved into the texts above as they load.
        [SerializeField, HideInInspector, FormerlySerializedAs("_saveLabel")] string _legacySaveLabel;
        [SerializeField, HideInInspector, FormerlySerializedAs("_loadLabel")] string _legacyLoadLabel;
        [SerializeField, HideInInspector, FormerlySerializedAs("_saved")] string _legacySaved;
        [SerializeField, HideInInspector, FormerlySerializedAs("_loaded")] string _legacyLoaded;
        [SerializeField, HideInInspector, FormerlySerializedAs("_nothingToLoad")] string _legacyNothingToLoad;
        [SerializeField, HideInInspector, FormerlySerializedAs("_saveFailed")] string _legacySaveFailed;
        [SerializeField, HideInInspector, FormerlySerializedAs("_loadFailed")] string _legacyLoadFailed;

        void Awake() {
            var menu = GetComponent<SettingsMenu>();
            menu.AddButton(_saveLabel, Save);
            menu.AddButton(_loadLabel, Load);
        }

        void OnEnable() => SaveGame.Loaded += OnLoaded;
        void OnDisable() => SaveGame.Loaded -= OnLoaded;

        void Save() => PlayerMessages.Show((SaveGame.Save(_slot) ? _saved : _saveFailed).Text);

        void Load() {
            if (!SaveGame.HasSave(_slot)) PlayerMessages.Show(_nothingToLoad.Text);
            else if (!SaveGame.Load(_slot)) PlayerMessages.Show(_loadFailed.Text);
        }

        void OnLoaded(string slot) {
            if (slot == _slot) PlayerMessages.Show(_loaded.Text);
        }

        void ISerializationCallbackReceiver.OnBeforeSerialize() { }

        void ISerializationCallbackReceiver.OnAfterDeserialize() {
            LocalizedText.Upgrade(ref _legacySaveLabel, ref _saveLabel);
            LocalizedText.Upgrade(ref _legacyLoadLabel, ref _loadLabel);
            LocalizedText.Upgrade(ref _legacySaved, ref _saved);
            LocalizedText.Upgrade(ref _legacyLoaded, ref _loaded);
            LocalizedText.Upgrade(ref _legacyNothingToLoad, ref _nothingToLoad);
            LocalizedText.Upgrade(ref _legacySaveFailed, ref _saveFailed);
            LocalizedText.Upgrade(ref _legacyLoadFailed, ref _loadFailed);
        }
    }
}
