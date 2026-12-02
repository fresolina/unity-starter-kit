using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// Finishes moving a project onto <see cref="LocalizedText"/> after fields that were strings
    /// became texts (the kit's names, descriptions, labels and hints, or a game's own fields).
    /// The values themselves move as they load; what does not are a prefab instance's overrides of
    /// such a field, which still name the string (<c>_displayName</c>) and would be dropped on the
    /// next save. This points each at the text (<c>_displayName._text</c>), then saves every prefab,
    /// scene and asset, so the files hold the new form: Tools > Acurati Starter Kit > Upgrade Texts.
    /// </summary>
    public static class LocalizedTextUpgrade {
        [MenuItem("Tools/Acurati Starter Kit/Upgrade Texts")]
        static void RunFromMenu() {
            if (!EditorUtility.DisplayDialog("Upgrade Texts",
                "Rewrites every prefab, scene and asset under Assets (and in local packages) so fields that became texts keep their values and overrides. Commit or back up first.",
                "Upgrade", "Cancel")) return;
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            Debug.Log("[Texts] " + Run(new[] { "Assets" }));
        }

        /// <summary>Upgrades the prefabs, scenes and assets in <paramref name="folders"/> that hold texts. Returns a summary.</summary>
        public static string Run(string[] folders) {
            string active = SceneManager.GetActiveScene().path;
            int overrides = 0;
            int prefabCount = 0;
            foreach (string path in Find("t:Prefab", folders)) {
                GameObject root = PrefabUtility.LoadPrefabContents(path);
                try {
                    GameObject[] objects = root.GetComponentsInChildren<Transform>(true).Select(t => t.gameObject).ToArray();
                    int upgraded = UpgradeInstances(objects);
                    if (upgraded == 0 && !HoldsTexts(objects.SelectMany(o => o.GetComponents<Component>()))) continue;
                    overrides += upgraded;
                    PrefabUtility.SaveAsPrefabAsset(root, path);
                    prefabCount++;
                } finally {
                    PrefabUtility.UnloadPrefabContents(root);
                }
            }
            int sceneCount = 0;
            foreach (string path in Find("t:Scene", folders)) {
                Scene scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                var objects = new List<GameObject>();
                foreach (GameObject root in scene.GetRootGameObjects()) objects.AddRange(root.GetComponentsInChildren<Transform>(true).Select(t => t.gameObject));
                int upgraded = UpgradeInstances(objects);
                if (upgraded == 0 && !HoldsTexts(objects.SelectMany(o => o.GetComponents<Component>()))) continue;
                overrides += upgraded;
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                sceneCount++;
            }
            string[] assets = Find("t:ScriptableObject", folders).Where(p => HoldsTexts(AssetDatabase.LoadAllAssetsAtPath(p))).ToArray();
            if (assets.Length > 0) AssetDatabase.ForceReserializeAssets(assets);
            if (!string.IsNullOrEmpty(active) && SceneManager.GetActiveScene().path != active) EditorSceneManager.OpenScene(active, OpenSceneMode.Single);
            return $"Upgraded {prefabCount} prefabs, {sceneCount} scenes and {assets.Length} assets that hold texts; pointed {overrides} overrides at their texts.";
        }

        /// <summary>Whether any of <paramref name="objects"/> has a text among its serialized fields.</summary>
        static bool HoldsTexts(IEnumerable<Object> objects) {
            foreach (Object o in objects) {
                if (o == null || o is Transform) continue;
                SerializedProperty property = new SerializedObject(o).GetIterator();
                while (property.Next(true)) {
                    if (property.propertyType == SerializedPropertyType.Generic && property.type == nameof(LocalizedText)) return true;
                }
            }
            return false;
        }

        static string[] Find(string filter, string[] folders) =>
            AssetDatabase.FindAssets(filter, folders).Select(AssetDatabase.GUIDToAssetPath).Distinct()
                .Where(p => filter != "t:ScriptableObject" || p.EndsWith(".asset")).OrderBy(p => p).ToArray();

        /// <summary>Points the overrides of the outermost prefab instances among <paramref name="objects"/> at their texts.</summary>
        static int UpgradeInstances(IEnumerable<GameObject> objects) {
            int changed = 0;
            foreach (GameObject go in objects) {
                if (!PrefabUtility.IsOutermostPrefabInstanceRoot(go)) continue;
                PropertyModification[] modifications = PrefabUtility.GetPropertyModifications(go);
                if (modifications == null) continue;
                // An override of the text itself, set since the change, is newer than the old one.
                var current = new HashSet<(Object, string)>(modifications.Select(m => (m.target, m.propertyPath)));
                var kept = new List<PropertyModification>(modifications.Length);
                int before = changed;
                foreach (PropertyModification modification in modifications) {
                    if (IsOldText(modification)) {
                        changed++;
                        string path = modification.propertyPath + "._text";
                        if (current.Contains((modification.target, path))) continue;
                        modification.propertyPath = path;
                    }
                    kept.Add(modification);
                }
                if (changed != before) PrefabUtility.SetPropertyModifications(go, kept.ToArray());
            }
            return changed;
        }

        /// <summary>An override of a whole text, which was a string; it now overrides the text's English.</summary>
        internal static bool IsOldText(PropertyModification modification) {
            if (modification.target == null || string.IsNullOrEmpty(modification.propertyPath)) return false;
            if (modification.objectReference != null) return false;
            var serializedObject = new SerializedObject(modification.target);
            SerializedProperty property = serializedObject.FindProperty(modification.propertyPath);
            return property != null && property.propertyType == SerializedPropertyType.Generic && property.type == nameof(LocalizedText);
        }
    }
}
