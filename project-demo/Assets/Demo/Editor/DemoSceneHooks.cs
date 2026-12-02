using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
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
    /// Opening one of the demo's scenes in the Editor switches to the quality level it is lit for, so the Scene and Game
    /// views show it as the player does, without changing a pipeline asset's default renderer.
    /// </summary>
    [InitializeOnLoad]
    static class DemoSceneQuality {
        static DemoSceneQuality() {
            EditorSceneManager.activeSceneChangedInEditMode += (_, scene) => Apply(scene.path);
            EditorApplication.delayCall += () => Apply(SceneManager.GetActiveScene().path);
            // The current level is saved in QualitySettings.asset: leave it as it is committed.
            EditorApplication.quitting += () => {
                QualitySettings.SetQualityLevel(DemoQuality.LevelFor(gi: false, QualitySettings.GetQualityLevel()), applyExpensiveChanges: false);
                AssetDatabase.SaveAssets();
            };
        }

        static void Apply(string scenePath) {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            DemoScene demo = DemoCatalogAsset.Find(scenePath);
            if (demo == null) return;
            int level = DemoQuality.LevelFor(demo.GiQuality, QualitySettings.GetQualityLevel());
            if (level != QualitySettings.GetQualityLevel()) QualitySettings.SetQualityLevel(level, applyExpensiveChanges: true);
        }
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
