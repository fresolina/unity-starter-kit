using System.Collections.Generic;
using Acurati.DynamicTextures;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Acurati.DynamicTextures.Editor {
    /// <summary>
    /// Keeps generated meshes and materials out of saved scenes and prefabs: the originals are put back while saving, and
    /// while Play mode starts or stops.
    /// </summary>
    [InitializeOnLoad]
    static class SaveHooks {
        static SaveHooks() {
            EditorSceneManager.sceneSaving += (scene, _) => Suspend(In(scene));
            EditorSceneManager.sceneSaved += scene => Resume(In(scene));
            PrefabStage.prefabSaving += root => Suspend(root.GetComponentsInChildren<DynamicSurface>(true));
            PrefabStage.prefabSaved += root => Resume(root.GetComponentsInChildren<DynamicSurface>(true));
            EditorApplication.playModeStateChanged += state => {
                bool leaving = state == PlayModeStateChange.ExitingEditMode || state == PlayModeStateChange.ExitingPlayMode;
                var surfaces = Object.FindObjectsByType<DynamicSurface>();
                if (leaving) {
                    Suspend(surfaces);
                } else {
                    Resume(surfaces);
                }
            };
        }

        static IEnumerable<DynamicSurface> In(Scene scene) {
            foreach (GameObject root in scene.GetRootGameObjects()) {
                foreach (DynamicSurface surface in root.GetComponentsInChildren<DynamicSurface>(true)) {
                    yield return surface;
                }
            }
        }

        static void Suspend(IEnumerable<DynamicSurface> surfaces) {
            foreach (DynamicSurface surface in surfaces) {
                surface.Suspend();
            }
        }

        static void Resume(IEnumerable<DynamicSurface> surfaces) {
            foreach (DynamicSurface surface in surfaces) {
                surface.Resume();
            }
        }
    }
}
