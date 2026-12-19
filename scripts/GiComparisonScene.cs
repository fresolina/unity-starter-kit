// A copy of Playground 2 lit by Baked GI or Traced Surface GI, with a bake of its own, for measuring it beside the scene as it is in one build
// (scripts/quest-texel-linked-gi-bench.ps1 -Scene Playground2 -Gi Baked, or -Gi Traced). In the open Editor, with nothing unsaved, from project-demo:
//   unity command "script run" --file C:/path/to/scripts/GiComparisonScene.cs --entry GiComparisonScene.Create
// (CreateTraced for Traced Surface GI)
// then Bake and Save in the same way, each once the one before is done (Status says), and Remove after measuring. None of it
// is to be committed: the copy, its baked data, the Demo Catalog's entry and the build's scene list.
using System;
using System.Linq;
using Acurati.BakedGi;
using Acurati.BakedGi.Editor;
using Acurati.Demo;
using Acurati.Demo.Editor;
using Acurati.TracedGi;
using Acurati.TracedGi.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class GiComparisonScene {
    const string Original = "Assets/Playground2/Playground2.unity";
    const string Copy = "Assets/Playground2/Playground2 Comparison.unity";
    const string Catalog = "Assets/Demo/Demo Catalog.asset";
    const string Label = "Playground 2 comparison";

    static T Find<T>() where T : Component {
        Scene scene = SceneManager.GetActiveScene();
        if (scene.path != Copy) throw new InvalidOperationException($"{Copy} is not open: run Create first.");
        return scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<T>(true)).Single();
    }

    static BakedGiVolume Volume() => Find<BakedGiVolume>();

    static bool Traced => Find<GiSelector>().Selected == GiSelector.Solution.TracedSurfaceGi;

    /// <summary>Copies the scene, chooses Baked GI in the copy and starts building its geometry.</summary>
    public static string Create() => Create(GiSelector.Solution.BakedGi);

    /// <summary>The same with Traced Surface GI.</summary>
    public static string CreateTraced() => Create(GiSelector.Solution.TracedSurfaceGi);

    static string Create(GiSelector.Solution solution) {
        if (EditorApplication.isPlaying || SceneManager.GetActiveScene().isDirty) throw new InvalidOperationException("Leave Play mode and save the open scene first.");
        if (!AssetDatabase.CopyAsset(Original, Copy)) throw new InvalidOperationException($"Could not copy {Original}.");
        Scene scene = EditorSceneManager.OpenScene(Copy);
        GiSelector selector = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<GiSelector>(true)).Single();
        GiSelectorEditor.Switch(selector, solution);
        if (Traced) {
            // A build and a bake are written next to the scene as it is saved.
            EditorSceneManager.SaveScene(scene);
            TracedGiBuildJob.Start(Find<TracedGiVolume>());
        } else {
            BakedGiBuildJob.Start(Volume());
        }
        return "Building the geometry.";
    }

    public static string Bake() {
        if (Traced) {
            TracedGiVolume traced = Find<TracedGiVolume>();
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
            TracedGiBaker.Start(traced);
            return $"Baking {TracedGiBaker.StaticLights().Length} lights, {traced.BakeRaysPerTexel} rays a texel.";
        }
        BakedGiVolume volume = Volume();
        BakedGiBaker.Start(volume);
        return $"Baking {volume.Receivers.Count} receivers, {volume.BakeRaysPerTexel} rays a texel.";
    }

    public static string Status() => TracedGiBuildJob.Building ? $"building {TracedGiBuildJob.Progress:P0}" : TracedGiBaker.Baking ? $"baking {TracedGiBaker.Progress:P0}"
        : Traced ? $"idle; {TracedGiBuildJob.LastSummary(Find<TracedGiVolume>())}; stale: {string.Join(", ", TracedGiBaker.StaleReasons(Find<TracedGiVolume>()))}; {Find<TracedGiVolume>().BakeStatus}"
        : BakedGiBuildJob.Building ? $"building {BakedGiBuildJob.Progress:P0}" : BakedGiBaker.Baking ? $"baking {BakedGiBaker.Progress:P0}"
        : $"idle; {BakedGiBuildJob.LastSummary(Volume())}; stale: {string.Join(", ", BakedGiBaker.StaleReasons(Volume()))}";

    /// <summary>Saves the copy and puts it in the Demo Catalog and the build's scene list.</summary>
    public static string Save() {
        UnityEngine.Object bake = Traced ? Find<TracedGiVolume>().Bake : Volume().Bake;
        if (bake == null || !AssetDatabase.GetAssetPath(bake).Contains("Comparison")) throw new InvalidOperationException("The copy has no bake of its own.");
        EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        var catalog = new SerializedObject(AssetDatabase.LoadAssetAtPath<DemoCatalog>(Catalog));
        SerializedProperty scenes = catalog.FindProperty("_scenes");
        if (!Enumerable.Range(0, scenes.arraySize).Any(i => scenes.GetArrayElementAtIndex(i).FindPropertyRelative("Scene").stringValue == Copy)) {
            int from = Enumerable.Range(0, scenes.arraySize).First(i => scenes.GetArrayElementAtIndex(i).FindPropertyRelative("Scene").stringValue == Original);
            scenes.InsertArrayElementAtIndex(from);
            SerializedProperty added = scenes.GetArrayElementAtIndex(from + 1);
            added.FindPropertyRelative("Scene").stringValue = Copy;
            added.FindPropertyRelative("Label").stringValue = Label;
            catalog.ApplyModifiedPropertiesWithoutUndo();
        }
        AssetDatabase.SaveAssets();
        EditorApplication.ExecuteMenuItem("Demo/Write Build Scene List");
        return "Saved: " + string.Join(", ", EditorBuildSettings.scenes.Select(s => s.path));
    }

    /// <summary>For the PC: enters Play mode in a scene; then <see cref="Measure"/>, which writes its lines to the Editor's log until "Done".</summary>
    public static string Play(string scene) {
        if (EditorApplication.isPlaying || SceneManager.GetActiveScene().isDirty) throw new InvalidOperationException("Leave Play mode and save the open scene first.");
        EditorSceneManager.OpenScene(scene);
        EditorApplication.EnterPlaymode();
        return scene;
    }

    public static string Measure() {
        if (!EditorApplication.isPlaying) throw new InvalidOperationException("Run Play first.");
        Application.runInBackground = true;
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;
        Type bench = typeof(GiSelector).Assembly.GetType("Acurati.Demo.TexelLinkedGiBench", true);
        new GameObject("Texel Linked GI Benchmark").AddComponent(bench);
        return "Measuring " + SceneManager.GetActiveScene().path;
    }

    /// <summary>Opens the original scene and deletes the copy with its data.</summary>
    public static string Remove() {
        EditorSceneManager.OpenScene(Original);
        var catalog = new SerializedObject(AssetDatabase.LoadAssetAtPath<DemoCatalog>(Catalog));
        SerializedProperty scenes = catalog.FindProperty("_scenes");
        for (int i = scenes.arraySize - 1; i >= 0; i--) {
            if (scenes.GetArrayElementAtIndex(i).FindPropertyRelative("Scene").stringValue == Copy) scenes.DeleteArrayElementAtIndex(i);
        }
        catalog.ApplyModifiedPropertiesWithoutUndo();
        AssetDatabase.SaveAssets();
        EditorApplication.ExecuteMenuItem("Demo/Write Build Scene List");
        return $"Deleted the scene: {AssetDatabase.DeleteAsset(Copy)}, its data: {AssetDatabase.DeleteAsset(Copy.Substring(0, Copy.Length - ".unity".Length))}";
    }
}
