using UnityEditor;
using UnityEngine;

namespace Acurati.DynamicTextures.Editor {
    /// <summary>
    /// A prefab made from a surfaced object is written while the object holds generated meshes and materials, which are
    /// not saved. This writes the originals into it as soon as it is imported.
    /// </summary>
    class PrefabRepair : AssetPostprocessor {
        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom) {
            foreach (string path in imported) {
                if (path.EndsWith(".prefab")) {
                    // Not from within the import.
                    EditorApplication.delayCall += () => {
                        Repair(path);
                        // After the repair, so that the fit is of the prefab's own meshes.
                        PrefabBake.Update(path);
                    };
                }
            }
        }

        internal static void Repair(string path) {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null) {
                return;
            }
            bool repaired = false;
            foreach (DynamicSurface surface in prefab.GetComponentsInChildren<DynamicSurface>(true)) {
                if (surface.RepairAsset()) {
                    repaired = true;
                }
            }
            if (repaired) {
                PrefabUtility.SavePrefabAsset(prefab);
            }
        }
    }
}
