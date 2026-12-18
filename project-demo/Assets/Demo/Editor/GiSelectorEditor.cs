using System;
using System.Linq;
using Acurati.BakedGi;
using Acurati.Radiosity;
using Acurati.SimpleGi;
using Acurati.TexelLinkedGi;
using Acurati.TracedGi;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Solution = Acurati.Demo.GiSelector.Solution;

namespace Acurati.Demo.Editor {
    [CustomEditor(typeof(GiSelector))]
    public sealed class GiSelectorEditor : UnityEditor.Editor {
        public override void OnInspectorGUI() {
            var selector = (GiSelector)target;
            using var disabled = new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode ||
                EditorUtility.IsPersistent(selector) || PrefabStageUtility.GetCurrentPrefabStage() != null);
            var choice = (Solution)EditorGUILayout.Popup("Solution", (int)selector.Selected,
                new[] { "URP (no custom GI)", "Simple GI", "Precomputed Radiosity", "Traced Surface GI", "Baked GI", "Texel Linked GI" });
            bool refresh = GUILayout.Button("Refresh materials");
            if (choice != selector.Selected || refresh) Switch(selector, choice);
            var active = Volume(selector, selector.Selected);
            if (active is RadiosityVolume r && !r.BakedData)
                EditorGUILayout.HelpBox("Select the volume and press Bake to compute visibility.", MessageType.Info);
            if (active is TracedGiVolume t && !t.BuiltData)
                EditorGUILayout.HelpBox("Select the volume and press Build Geometry before using Traced Surface GI.", MessageType.Info);
            if (active is BakedGiVolume b && !b.Bake)
                EditorGUILayout.HelpBox("Select the volume, build geometry and bake the lighting.", MessageType.Info);
            if (active is TexelLinkedGiVolume l && !l.BakedData)
                EditorGUILayout.HelpBox("Select the volume and press Bake to compute how the surfaces see each other.", MessageType.Info);
            if (active is SimpleGiSystem or TracedGiVolume or TexelLinkedGiVolume)
                EditorGUILayout.HelpBox("Procedural surfaces use generated textures with this solution's Lit shader.", MessageType.Info);
            if (active && GUILayout.Button("Select " + active.name)) Selection.activeGameObject = active.gameObject;
        }

        static Behaviour Volume(GiSelector selector, Solution choice) => choice switch {
            Solution.Urp => null,
            Solution.SimpleGi => selector.GetComponentInChildren<SimpleGiSystem>(true),
            Solution.PrecomputedRadiosity => selector.GetComponentInChildren<RadiosityVolume>(true),
            Solution.TracedSurfaceGi => selector.GetComponentInChildren<TracedGiVolume>(true),
            Solution.BakedGi => selector.GetComponentInChildren<BakedGiVolume>(true),
            Solution.TexelLinkedGi => selector.GetComponentInChildren<TexelLinkedGiVolume>(true),
            _ => throw new ArgumentOutOfRangeException(nameof(choice))
        };

        [MenuItem("Demo/Add GI Selector", true)]
        static bool CanInstall() => !EditorApplication.isPlayingOrWillChangePlaymode && PrefabStageUtility.GetCurrentPrefabStage() == null;

        [MenuItem("Demo/Add GI Selector")]
        public static void Install() {
            var scene = SceneManager.GetActiveScene();
            var roots = scene.GetRootGameObjects();
            var existing = roots.SelectMany(r => r.GetComponentsInChildren<GiSelector>(true)).SingleOrDefault();
            if (existing) {
                AddMissing(existing);
                Selection.activeGameObject = existing.gameObject;
                return;
            }
            var systems = roots.SelectMany(r => r.GetComponentsInChildren<Behaviour>(true))
                .Where(b => b is BakedGiVolume or TracedGiVolume or SimpleGiSystem or RadiosityVolume or TexelLinkedGiVolume).ToArray();
            if (systems.Length > 1 || systems.Any(b => b.transform.parent || PrefabUtility.IsPartOfPrefabInstance(b))) {
                Debug.LogError("Start with an empty GI setup or one standalone GI volume at the scene root.");
                return;
            }
            var current = systems.SingleOrDefault();
            var root = new GameObject("Global Illumination");
            Undo.RegisterCreatedObjectUndo(root, "Add GI Selector");
            var selector = Undo.AddComponent<GiSelector>(root);
            if (current) {
                root.transform.position = current.transform.position;
                Undo.SetTransformParent(current.transform, root.transform, "Keep GI volume");
                if (current.isActiveAndEnabled)
                    selector.Selected = current switch {
                        BakedGiVolume => Solution.BakedGi,
                        TracedGiVolume => Solution.TracedSurfaceGi,
                        RadiosityVolume => Solution.PrecomputedRadiosity,
                        TexelLinkedGiVolume => Solution.TexelLinkedGi,
                        _ => Solution.SimpleGi
                    };
            }
            AddMissing(selector);
            Selection.activeGameObject = root;
        }

        // A selector set up before a solution was added gets that solution's volume too.
        static void AddMissing(GiSelector selector) {
            var root = selector.gameObject;
            var baked = Volume(selector, Solution.BakedGi) as BakedGiVolume;
            bool added = false;
            void Add<T>(Solution solution, string name, BakedGiVolume reference = null) where T : Behaviour {
                if (Volume(selector, solution)) return;
                Create<T>(root, name, reference);
                added = true;
            }
            Add<SimpleGiSystem>(Solution.SimpleGi, "Simple GI");
            Add<RadiosityVolume>(Solution.PrecomputedRadiosity, "Radiosity Volume", baked);
            Add<TracedGiVolume>(Solution.TracedSurfaceGi, "Traced GI Volume", baked);
            Add<BakedGiVolume>(Solution.BakedGi, "Baked GI Volume");
            Add<TexelLinkedGiVolume>(Solution.TexelLinkedGi, "Texel Linked GI Volume", baked);
            if (added) EditorSceneManager.MarkSceneDirty(root.scene);
        }

        static void Create<T>(GameObject root, string name, BakedGiVolume reference = null) where T : Behaviour {
            var child = new GameObject(name);
            child.SetActive(false);
            child.transform.SetParent(root.transform, false);
            var component = child.AddComponent<T>();
            if (reference) {
                using var settings = new SerializedObject(component);
                settings.FindProperty("_size").vector3Value = reference.Bounds.size;
                // Texel Linked GI keeps its own finer texels: an object too small for two of them gets none, and takes the sky's light.
                if (component is RadiosityVolume) settings.FindProperty("_texelSize").floatValue = reference.TexelSize;
                settings.ApplyModifiedPropertiesWithoutUndo();
                if (component is TracedGiVolume traced)
                    traced.LevelCount = 1 + Mathf.RoundToInt(Mathf.Log(traced.CoarsestTexelSize / reference.TexelSize, 2f));
            }
            Undo.RegisterCreatedObjectUndo(child, "Add GI volume");
        }

        static void SetActive(GameObject go, bool active) {
            Undo.RecordObject(go, "Toggle GI volume");
            go.SetActive(active);
        }

        public static void Switch(GiSelector selector, Solution choice) {
            if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Switch GI in Edit mode.");
            var next = Volume(selector, choice);
            if (!next && choice != Solution.Urp) throw new InvalidOperationException($"Missing {choice} under GI Selector.");
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Switch GI solution");
            foreach (Solution option in Enum.GetValues(typeof(Solution))) {
                var volume = Volume(selector, option);
                if (volume && volume != next && volume.gameObject.activeSelf) SetActive(volume.gameObject, false);
            }
            Undo.RecordObject(selector, "Select GI");
            selector.Selected = choice;
            // The volume finds its receivers with its materials on.
            GiSelectorHooks.Show(selector.gameObject.scene);
            if (next) {
                if (!next.enabled) {
                    Undo.RecordObject(next, "Enable GI component");
                    next.enabled = true;
                }
                if (!next.gameObject.activeSelf) SetActive(next.gameObject, true);
            }
            EditorSceneManager.MarkSceneDirty(selector.gameObject.scene);
            Undo.CollapseUndoOperations(group);
        }
    }

    // Baked GI's build processor installs cut meshes even on inactive volumes. Remove unselected
    // solvers from the build copy before mesh fitting, leaving the authoring scene intact, and make the chosen solution's
    // materials a part of it.
    sealed class GiSelectorBuild : IProcessSceneWithReport {
        public int callbackOrder => -100;

        public void OnProcessScene(Scene scene, BuildReport report) {
            if (report == null && !BuildPipeline.isBuildingPlayer) return;
            Bake(scene);
        }

        /// <summary>Leaves a scene with the chosen solution only, its materials the scene's own.</summary>
        public static void Bake(Scene scene) {
            foreach (var selector in scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<GiSelector>(true)).ToArray()) {
                new GiMaterials(HideFlags.None).Keep(selector.Selected, scene.GetRootGameObjects());
                foreach (var volume in selector.GetComponentsInChildren<Behaviour>(true))
                    if (!volume.isActiveAndEnabled && volume is BakedGiVolume or TracedGiVolume or RadiosityVolume or SimpleGiSystem or TexelLinkedGiVolume)
                        UnityEngine.Object.DestroyImmediate(volume);
                UnityEngine.Object.DestroyImmediate(selector);
            }
        }
    }

    /// <summary>
    /// Stops a build that would lose materials: one that is not saved is missing in the player, which draws its surface magenta
    /// and says nothing. After everything that prepares a scene.
    /// </summary>
    sealed class LostMaterials : IProcessSceneWithReport {
        public int callbackOrder => 1000;

        public void OnProcessScene(Scene scene, BuildReport report) {
            if (!BuildPipeline.isBuildingPlayer) return;
            string[] lost = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Renderer>(true))
                .Where(r => r.sharedMaterials.Any(m => m != null && !EditorUtility.IsPersistent(m) && (m.hideFlags & HideFlags.DontSaveInBuild) != 0))
                .Select(r => r.name).ToArray();
            if (lost.Length > 0) {
                throw new BuildFailedException($"{scene.name}: {lost.Length} renderers have materials that would not be in the build: "
                    + string.Join(", ", lost.Take(5)) + ".");
            }
        }
    }
}
