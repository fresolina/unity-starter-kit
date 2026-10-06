using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Lotec.StarterKit {
    /// <summary>
    /// Saves and loads the game: the state of every <see cref="Saveable"/> in the open scenes, kept in
    /// a slot of <see cref="Storage"/> (a file, or PlayerPrefs in WebGL builds).
    /// <para>
    /// Loading starts the level the player is in over, and puts the saved state in before anything
    /// in it starts: nothing from before the load carries over, and objects destroyed since the save
    /// come back. Other open scenes with saved state (a bootstrap scene's) get it where they are; a
    /// saved level that is not open gets its state when it loads. Saving keeps what the last save or
    /// load held for levels that are not open.
    /// </para>
    /// </summary>
    /// <example>
    /// <code>
    /// SaveGame.Save();
    /// if (SaveGame.HasSave()) SaveGame.Load();
    /// </code>
    /// </example>
    public static class SaveGame {
        public const string DefaultSlot = "save";
        const int FormatVersion = 1;

        // The Saveables of each open scene as it loaded, by scene handle.
        static readonly Dictionary<int, SceneSaveables> s_scenes = new();
        // What the last save or load held, by scene name: kept for scenes that are not open.
        static readonly Dictionary<string, SceneState> s_known = new();
        // Loaded, waiting for their scene to load.
        static readonly Dictionary<string, SceneState> s_pending = new();
        static ISaveStorage s_storage;
        static string s_loadingSlot;

        /// <summary>
        /// Where saves are kept: <see cref="FileSaveStorage"/>, or <see cref="PlayerPrefsSaveStorage"/>
        /// in WebGL builds. Assign another, such as a cloud store, before saving or loading.
        /// </summary>
        public static ISaveStorage Storage {
            get => s_storage ??= Application.platform == RuntimePlatform.WebGLPlayer
                ? new PlayerPrefsSaveStorage()
                : new FileSaveStorage();
            set => s_storage = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>Whether a load is reloading the level. Saving waits for it.</summary>
        public static bool IsLoading => s_loadingSlot != null;

        /// <summary>Raised after a slot was saved.</summary>
        public static event Action<string> Saved;
        /// <summary>Raised when a load starts, before the level reloads.</summary>
        public static event Action<string> Loading;
        /// <summary>Raised when a load has put the saved state into the open scenes.</summary>
        public static event Action<string> Loaded;

        public static bool HasSave(string slot = DefaultSlot) => Storage.Exists(slot);

        public static void Delete(string slot = DefaultSlot) {
            try {
                Storage.Delete(slot);
            } catch (Exception e) {
                Debug.LogException(e);
            }
        }

        /// <summary>Saves the open scenes in <paramref name="slot"/>. False when nothing could be saved.</summary>
        public static bool Save(string slot = DefaultSlot) {
            if (IsLoading) {
                Debug.LogWarning("[Save] Not saved: a saved game is loading.");
                return false;
            }
            var file = new SaveFile {
                version = FormatVersion,
                savedAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                activeScene = SceneManager.GetActiveScene().name,
            };
            var open = new HashSet<string>();
            for (int i = 0; i < SceneManager.sceneCount; i++) {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || !open.Add(scene.name)) continue;
                SceneSaveables saveables = Register(scene);
                if (saveables.Count > 0) file.scenes.Add(saveables.Capture());
            }
            // A level that is not open keeps what the last save or load held for it.
            foreach (SceneState known in s_known.Values) {
                if (!open.Contains(known.name)) file.scenes.Add(known);
            }

            try {
                Storage.Write(slot, JsonUtility.ToJson(file));
            } catch (Exception e) {
                Debug.LogException(e);
                return false;
            }
            Remember(file);
            Debug.Log($"[Save] Saved '{slot}'.");
            Raise(Saved, slot);
            return true;
        }

        /// <summary>
        /// Loads <paramref name="slot"/>: reloads the active scene if the save holds state for it and
        /// puts the saved state in. Returns false, and changes nothing, when the slot is empty or
        /// unreadable; <see cref="Loaded"/> follows when it is done.
        /// </summary>
        public static bool Load(string slot = DefaultSlot) {
            if (IsLoading) {
                Debug.LogWarning("[Save] A saved game is loading already.");
                return false;
            }
            SaveFile file;
            try {
                string json = Storage.Read(slot);
                if (string.IsNullOrEmpty(json)) {
                    Debug.LogWarning($"[Save] Nothing is saved in '{slot}'.");
                    return false;
                }
                file = JsonUtility.FromJson<SaveFile>(json);
            } catch (Exception e) {
                Debug.LogException(e);
                return false;
            }
            if (file == null || file.version < 1 || file.version > FormatVersion) {
                Debug.LogError($"[Save] '{slot}' is not a saved game this version can read.");
                return false;
            }

            s_loadingSlot = slot;
            Raise(Loading, slot);
            Remember(file);
            s_pending.Clear();
            foreach (SceneState scene in file.scenes) {
                if (scene != null && !string.IsNullOrEmpty(scene.name)) s_pending[scene.name] = scene;
            }

            Scene active = SceneManager.GetActiveScene();
            if (active.IsValid() && s_pending.ContainsKey(active.name)) Reload(active);
            else FinishLoading();
            return true;
        }

        /// <summary>
        /// Forgets what the last save or load held for levels that are not open, and any saved state
        /// still waiting for its level. Call it when the player starts a new game, so its saves do not
        /// carry levels over from the game loaded before.
        /// </summary>
        public static void Forget() {
            s_known.Clear();
            s_pending.Clear();
        }

        /// <summary>The Saveable saved as <paramref name="id"/> in the open scene <paramref name="sceneName"/>, or null.</summary>
        public static Saveable Find(string sceneName, string id) {
            foreach (SceneSaveables scene in s_scenes.Values) {
                if (scene.SceneName != sceneName) continue;
                Saveable found = scene.Find(id);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>From <see cref="Saveable"/>'s Awake: one made after its scene loaded is not saved, so say so.</summary>
        internal static void CheckRegistered(Saveable saveable) {
            if (saveable.IsRegistered) return;
            Scene scene = saveable.gameObject.scene;
            if (scene.IsValid() && s_scenes.ContainsKey(scene.handle)) {
                Debug.LogWarning($"[Save] {saveable.name} was created after {scene.name} loaded, so it is not saved: only objects that are in a scene when it loads are.", saveable);
            }
        }

        // Scenes

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Initialize() {
            // Static state outlives play mode when domain reload is disabled.
            s_scenes.Clear();
            s_known.Clear();
            s_pending.Clear();
            s_loadingSlot = null;
            Saved = null;
            Loading = null;
            Loaded = null;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
        }

        // After every Awake and OnEnable of the scene, before any Start.
        static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => ApplyPending(scene);

        static void OnSceneUnloaded(Scene scene) => s_scenes.Remove(scene.handle);

        /// <summary>Lists the scene's Saveables, inactive ones too, the first time it is asked about.</summary>
        static SceneSaveables Register(Scene scene) {
            if (s_scenes.TryGetValue(scene.handle, out SceneSaveables saveables)) return saveables;
            saveables = new SceneSaveables(scene.name);
            foreach (GameObject root in scene.GetRootGameObjects()) saveables.Add(root);
            s_scenes[scene.handle] = saveables;
            return saveables;
        }

        static void ApplyPending(Scene scene) {
            SceneSaveables saveables = Register(scene);
            if (!s_pending.TryGetValue(scene.name, out SceneState state)) return;
            s_pending.Remove(scene.name);
            saveables.Apply(state);
        }

        // Loading

        /// <summary>Loads <paramref name="scene"/> again; <see cref="OnSceneLoaded"/> puts its saved state in.</summary>
        static void Reload(Scene scene) {
            string path = scene.path;
            if (SceneManager.sceneCount == 1) {
                Then(LoadScene(path, LoadSceneMode.Single), () => OnReloaded(path));
                return;
            }
            // Next to other scenes, such as a bootstrap scene: take it out, then load it again.
            Then(SceneManager.UnloadSceneAsync(scene), () => Then(LoadScene(path, LoadSceneMode.Additive), () => OnReloaded(path)));
        }

        static AsyncOperation LoadScene(string path, LoadSceneMode mode) {
#if UNITY_EDITOR
            // A scene opened in the Editor need not be in the build profile.
            if (SceneUtility.GetBuildIndexByScenePath(path) < 0) {
                return UnityEditor.SceneManagement.EditorSceneManager.LoadSceneAsyncInPlayMode(path, new LoadSceneParameters(mode));
            }
#endif
            return SceneManager.LoadSceneAsync(path, mode);
        }

        static void Then(AsyncOperation operation, Action next) {
            if (operation == null) {
                // Unity has logged why. The saved state still goes in if the level loads later.
                Debug.LogError($"[Save] Could not reload the level to load '{s_loadingSlot}' into.");
                s_loadingSlot = null;
                return;
            }
            operation.completed += _ => next();
        }

        static void OnReloaded(string path) {
            Scene scene = SceneManager.GetSceneByPath(path);
            if (scene.IsValid() && scene.isLoaded) {
                // Normally done in sceneLoaded already.
                ApplyPending(scene);
                SceneManager.SetActiveScene(scene);
            }
            FinishLoading();
        }

        static void FinishLoading() {
            // Open scenes that were not reloaded get their state where they are.
            for (int i = 0; i < SceneManager.sceneCount; i++) {
                Scene scene = SceneManager.GetSceneAt(i);
                if (scene.isLoaded) ApplyPending(scene);
            }
            string slot = s_loadingSlot;
            s_loadingSlot = null;
            Debug.Log($"[Save] Loaded '{slot}'.");
            Raise(Loaded, slot);
        }

        static void Remember(SaveFile file) {
            s_known.Clear();
            foreach (SceneState scene in file.scenes) {
                if (scene != null && !string.IsNullOrEmpty(scene.name)) s_known[scene.name] = scene;
            }
        }

        static void Raise(Action<string> handlers, string slot) {
            try {
                handlers?.Invoke(slot);
            } catch (Exception e) {
                Debug.LogException(e);
            }
        }
    }

    /// <summary>A scene's Saveables as they were when it loaded, with the ids they are saved under.</summary>
    sealed class SceneSaveables {
        readonly List<Saveable> _saveables = new();
        readonly List<string> _ids = new();
        readonly Dictionary<string, int> _indexById = new();

        public SceneSaveables(string sceneName) => SceneName = sceneName;

        public string SceneName { get; }
        public int Count => _saveables.Count;

        /// <summary>
        /// Lists the Saveables under <paramref name="root"/>, inactive ones too, parents before
        /// children. An id that is taken already gets a number, with a warning.
        /// </summary>
        public void Add(GameObject root) {
            foreach (Saveable saveable in root.GetComponentsInChildren<Saveable>(true)) {
                string id = saveable.Id;
                if (_indexById.ContainsKey(id)) {
                    string unique;
                    int number = 2;
                    do unique = id + "#" + number++; while (_indexById.ContainsKey(unique));
                    Debug.LogWarning($"[Save] Two objects in {SceneName} are saved as '{id}'; this one is saved as '{unique}' instead. Rename one or give it an Id, as the numbering follows the order in the hierarchy.", saveable);
                    id = unique;
                }
                saveable.Register(id, SceneName);
                _indexById[id] = _saveables.Count;
                _saveables.Add(saveable);
                _ids.Add(id);
            }
        }

        /// <summary>The Saveable saved as <paramref name="id"/>, or null when there is none or it was destroyed.</summary>
        public Saveable Find(string id) =>
            id != null && _indexById.TryGetValue(id, out int index) && _saveables[index] != null ? _saveables[index] : null;

        public SceneState Capture() {
            var state = new SceneState { name = SceneName };
            for (int i = 0; i < _saveables.Count; i++) {
                Saveable saveable = _saveables[i];
                if (saveable == null) state.objects.Add(new ObjectState { id = _ids[i], destroyed = true });
                else if (saveable.enabled) state.objects.Add(saveable.Capture());
            }
            return state;
        }

        public void Apply(SceneState state) {
            var saved = new Dictionary<string, ObjectState>();
            foreach (ObjectState o in state.objects) {
                if (o != null && !string.IsNullOrEmpty(o.id)) saved[o.id] = o;
            }
            // In list order, so parents are placed before their children.
            for (int i = 0; i < _saveables.Count; i++) {
                if (!saved.TryGetValue(_ids[i], out ObjectState o)) continue;
                Saveable saveable = _saveables[i];
                if (saveable == null) {
                    if (!o.destroyed) Debug.LogWarning($"[Save] {_ids[i]} in {SceneName} was destroyed after the save was made, so it stays gone until the level reloads.");
                    continue;
                }
                if (!saveable.enabled) continue;
                try {
                    saveable.Restore(o, Resolve);
                } catch (Exception e) {
                    Debug.LogException(e, saveable);
                }
            }
        }

        Saveable Resolve(string sceneName, string id) => sceneName == SceneName ? Find(id) : SaveGame.Find(sceneName, id);
    }
}
