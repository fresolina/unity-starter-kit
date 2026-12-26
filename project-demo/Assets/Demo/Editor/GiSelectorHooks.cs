using System.Collections.Generic;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Acurati.Demo.Editor {
    /// <summary>
    /// Shows each open scene's GI Selector choice, and keeps its materials out of the saved scene, which holds the choice and the
    /// original materials only: they are put back while it is saved, while Play mode starts or stops and while scripts
    /// reload, as Procedural Materials does with its generated ones (SaveHooks).
    /// </summary>
    [InitializeOnLoad]
    static class GiSelectorHooks {
        // Kept on entering Play mode, which reloads no scripts: it knows the copies' originals.
        [NoAutoStaticsCleanup] static readonly Dictionary<Scene, GiMaterials> s_shown = new Dictionary<Scene, GiMaterials>();

        static GiSelectorHooks() {
            EditorSceneManager.sceneOpened += (scene, _) => Show(scene);
            // Scenes put back all at once, as the Test Runner does after a run, are opened without a sceneOpened. Left with their original
            // materials they looked wrong, their bake looked out of date, and one made then was wrong.
            EditorSceneManager.sceneManagerSetupRestored += scenes => {
                foreach (Scene scene in scenes) {
                    Show(scene);
                }
            };
            EditorSceneManager.sceneSaving += (scene, _) => Hide(scene);
            EditorSceneManager.sceneSaved += Show;
            EditorSceneManager.sceneClosed += Forget;
            SceneManager.sceneUnloaded += Forget;
            // In Play mode.
            SceneManager.sceneLoaded += (scene, _) => Show(scene);
            AssemblyReloadEvents.beforeAssemblyReload += () => {
                foreach (Scene scene in s_shown.Keys.ToArray()) {
                    Hide(scene);
                    Forget(scene);
                }
            };
            // The scenes that were open when scripts were loaded.
            EditorApplication.delayCall += ShowAll;
            EditorApplication.playModeStateChanged += state => {
                if (state is PlayModeStateChange.ExitingEditMode or PlayModeStateChange.ExitingPlayMode) {
                    foreach (Scene scene in s_shown.Keys.ToArray()) {
                        Hide(scene);
                    }
                } else {
                    ShowAll();
                }
            };
            Undo.undoRedoPerformed += ShowAll;
        }

        static GiSelector SelectorIn(Scene scene) => scene.IsValid() && scene.isLoaded
            ? scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<GiSelector>(true)).FirstOrDefault() : null;

        static void ShowAll() {
            for (int i = 0; i < SceneManager.sceneCount; i++) {
                Show(SceneManager.GetSceneAt(i));
            }
        }

        /// <summary>Puts the materials of a scene's chosen solution on, if it has a selector.</summary>
        public static void Show(Scene scene) {
            GiSelector selector = SelectorIn(scene);
            if (selector == null) {
                return;
            }
            if (!s_shown.TryGetValue(scene, out GiMaterials materials)) {
                s_shown.Add(scene, materials = new GiMaterials());
            }
            materials.Show(selector.Selected, scene.GetRootGameObjects(), selector.PerPixelSurfaces);
        }

        static void Hide(Scene scene) {
            if (s_shown.TryGetValue(scene, out GiMaterials materials) && scene.IsValid() && scene.isLoaded) {
                materials.Hide(scene.GetRootGameObjects());
            }
        }

        static void Forget(Scene scene) {
            if (s_shown.Remove(scene, out GiMaterials materials)) {
                materials.Dispose();
            }
        }
    }
}
