using System.Collections.Generic;
using Acurati.ProceduralMaterials;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Acurati.ProceduralMaterials.Editor {
    /// <summary>
    /// Keeps generated meshes and materials out of saved scenes and prefabs: the originals are put back while saving, and
    /// while Play mode starts or stops.
    /// </summary>
    [InitializeOnLoad]
    static class SaveHooks {
        static SaveHooks() {
            EditorSceneManager.sceneSaving += (scene, _) => Suspend(In(scene));
            EditorSceneManager.sceneSaved += scene => Resume(In(scene));
            PrefabStage.prefabSaving += root => Suspend(root.GetComponentsInChildren<ProceduralSurface>(true));
            PrefabStage.prefabSaved += root => Resume(root.GetComponentsInChildren<ProceduralSurface>(true));
            EditorApplication.playModeStateChanged += state => {
                bool leaving = state == PlayModeStateChange.ExitingEditMode || state == PlayModeStateChange.ExitingPlayMode;
                var surfaces = Object.FindObjectsByType<ProceduralSurface>();
                if (leaving) {
                    Suspend(surfaces);
                } else {
                    Resume(surfaces);
                }
            };
        }

        static IEnumerable<ProceduralSurface> In(Scene scene) {
            foreach (GameObject root in scene.GetRootGameObjects()) {
                foreach (ProceduralSurface surface in root.GetComponentsInChildren<ProceduralSurface>(true)) {
                    yield return surface;
                }
            }
        }

        static void Suspend(IEnumerable<ProceduralSurface> surfaces) {
            foreach (ProceduralSurface surface in surfaces) {
                surface.Suspend();
            }
        }

        static void Resume(IEnumerable<ProceduralSurface> surfaces) {
            foreach (ProceduralSurface surface in surfaces) {
                surface.Resume();
            }
        }
    }
}
