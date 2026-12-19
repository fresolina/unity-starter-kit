using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// Keeps what a volume sets on the scene's own renderers while editing, the light probes of its doors' leaves, out of the saved scene.
    /// </summary>
    [InitializeOnLoad]
    static class TexelLinkedGiSaveHooks {
        static TexelLinkedGiSaveHooks() {
            EditorSceneManager.sceneSaving += (scene, _) => {
                foreach (GameObject root in scene.GetRootGameObjects()) {
                    foreach (TexelLinkedGiVolume volume in root.GetComponentsInChildren<TexelLinkedGiVolume>()) {
                        volume.ReleaseLeaves();
                    }
                }
            };
        }
    }
}
