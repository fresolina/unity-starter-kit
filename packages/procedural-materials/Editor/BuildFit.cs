using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Acurati.ProceduralMaterials.Editor {
    /// <summary>
    /// Fits a scene's surfaces as it is built, and as it is loaded for Play mode, while any mesh can still be read. Static
    /// batching has merged the meshes by then, whatever this callback's order, so surfaced objects must not be Batching
    /// Static: the Procedural Surface's Inspector says which are.
    /// </summary>
    class BuildFit : IProcessSceneWithReport {
        public int callbackOrder => 0;

        public void OnProcessScene(Scene scene, BuildReport report) {
            // One for the scene: its surfaces share the meshes that come out the same.
            var meshes = new FittedMeshes(HideFlags.None);
            foreach (GameObject root in scene.GetRootGameObjects()) {
                foreach (ProceduralSurface surface in root.GetComponentsInChildren<ProceduralSurface>(true)) {
                    if (surface.enabled) {
                        surface.BakeFit(meshes);
                    }
                }
            }
        }
    }
}
