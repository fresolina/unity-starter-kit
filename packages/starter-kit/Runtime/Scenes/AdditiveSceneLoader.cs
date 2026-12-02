using UnityEngine;
using UnityEngine.SceneManagement;

namespace Acurati.StarterKit {
    /// <summary>
    /// Loads a level next to the scene this sits in, and makes it the active scene so that lighting
    /// and new objects belong to the level. Put it in a bootstrap scene holding what lives across
    /// levels (the player, the menu); pressing Play in the bootstrap scene then starts the game, and
    /// opening both scenes in the Editor works too.
    /// </summary>
    public class AdditiveSceneLoader : MonoBehaviour {
        [SerializeField, Tooltip("Path or name of the scene, as listed in the build profile.")]
        string _scene;
        [SerializeField, Tooltip("Skip loading when any other scene is already open, such as a level opened next to the bootstrap scene in the Editor.")]
        bool _skipIfOtherSceneOpen = true;

        public string Scene {
            get => _scene;
            set => _scene = value;
        }

        void Start() {
            if (string.IsNullOrEmpty(_scene)) {
                Debug.LogError($"{nameof(AdditiveSceneLoader)} on {name} has no scene to load.", this);
                return;
            }

            Scene existing = FindLoaded(_scene);
            if (existing.IsValid()) {
                SceneManager.SetActiveScene(existing);
                return;
            }
            if (_skipIfOtherSceneOpen && SceneManager.sceneCount > 1) {
                ActivateOtherScene();
                return;
            }

            AsyncOperation load = SceneManager.LoadSceneAsync(_scene, LoadSceneMode.Additive);
            if (load == null) {
                Debug.LogError($"Could not load '{_scene}'. Is it in the build profile's scene list?", this);
                return;
            }
            load.completed += _ => {
                Scene loaded = FindLoaded(_scene);
                if (loaded.IsValid()) SceneManager.SetActiveScene(loaded);
            };
        }

        void ActivateOtherScene() {
            for (int i = 0; i < SceneManager.sceneCount; i++) {
                Scene scene = SceneManager.GetSceneAt(i);
                if (scene != gameObject.scene && scene.isLoaded) {
                    SceneManager.SetActiveScene(scene);
                    return;
                }
            }
        }

        static Scene FindLoaded(string nameOrPath) {
            Scene scene = SceneManager.GetSceneByPath(nameOrPath);
            if (!scene.IsValid()) scene = SceneManager.GetSceneByName(nameOrPath);
            return scene.IsValid() && scene.isLoaded ? scene : default;
        }
    }
}
