using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Acurati.Demo.Editor {
    static class DemoCatalogAsset {
        const string CatalogPath = "Assets/Demo/Demo Catalog.asset";

        public static DemoCatalog Load() => AssetDatabase.LoadAssetAtPath<DemoCatalog>(CatalogPath);

        /// <summary>The catalogue's entry for a scene, or null for any other scene.</summary>
        public static DemoScene Find(string scenePath) {
            DemoCatalog catalog = Load();
            return catalog != null ? catalog.Find(scenePath) : null;
        }

        /// <summary>The build's scenes are the bootstrap scene and the catalogue's.</summary>
        [MenuItem("Demo/Write Build Scene List")]
        static void WriteBuildScenes() => EditorBuildSettings.scenes = Load().Scenes.Select(s => s.Scene)
            .Prepend("Assets/Scenes/Bootstrap.unity").Select(path => new EditorBuildSettingsScene(path, true)).ToArray();
    }

    /// <summary>
    /// The GI packages' scenes are made to be looked at and have no colliders. Those the starter kit's player walks in get one
    /// per mesh as they are built or played, so the scene files stay as they are.
    /// </summary>
    class DemoSceneColliders : IProcessSceneWithReport {
        public int callbackOrder => 0;

        public void OnProcessScene(Scene scene, BuildReport report) {
            DemoScene demo = DemoCatalogAsset.Find(scene.path);
            if (demo == null || demo.Player != DemoPlayer.StarterKit) return;
            foreach (MeshFilter filter in scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<MeshFilter>(true))) {
                if (filter.sharedMesh == null || !filter.TryGetComponent(out MeshRenderer _)) continue;
                if (filter.GetComponentInParent<Collider>(true) != null) continue;
                filter.gameObject.AddComponent<MeshCollider>().sharedMesh = filter.sharedMesh;
            }
        }
    }
}
