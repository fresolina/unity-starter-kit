// Run in a saved Playground2 with unity command "script run" --file <absolute path> --entry CheckGiSelector.Run
using System;
using System.IO;
using System.Linq;
using Acurati.BakedGi;
using Acurati.Demo;
using Acurati.Demo.Editor;
using Acurati.ProceduralMaterials;
using Acurati.Radiosity;
using Acurati.TexelLinkedGi;
using Acurati.TracedGi;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Solution = Acurati.Demo.GiSelector.Solution;

public static class CheckGiSelector {
    public static string Run() {
        var scene = SceneManager.GetActiveScene();
        if (scene.path != "Assets/Playground2/Playground2.unity" || scene.isDirty || EditorApplication.isPlaying)
            throw new InvalidOperationException("Open the saved Playground2 scene in Edit mode.");
        var roots = scene.GetRootGameObjects();
        var selector = roots.SelectMany(r => r.GetComponentsInChildren<GiSelector>()).Single();
        var surfaces = roots.SelectMany(r => r.GetComponentsInChildren<ProceduralSurface>(true)).ToArray();
        var renderers = roots.SelectMany(r => r.GetComponentsInChildren<MeshRenderer>(true)).ToArray();
        var original = selector.Selected;
        var bake = selector.GetComponentInChildren<BakedGiVolume>(true).Bake;
        var summary = "";
        string[] saved = File.ReadAllLines(scene.path);
        try {
            foreach (Solution choice in Enum.GetValues(typeof(Solution))) {
                GiSelectorEditor.Switch(selector, choice);
                var active = selector.transform.Cast<Transform>().Count(t => t.gameObject.activeSelf);
                if (active != (choice == Solution.Urp ? 0 : 1) || selector.Selected != choice)
                    throw new Exception($"Wrong active volume count for {choice}");
                if (surfaces.Any(s => s.ShownLighting == null || s.ShownLighting.BakedGi != (choice == Solution.BakedGi)
                    || s.ShownLighting.Radiosity != (choice == Solution.PrecomputedRadiosity)
                    || (s.ShownLighting.Template != null) != (choice is Solution.SimpleGi or Solution.TracedSurfaceGi or Solution.TexelLinkedGi)))
                    throw new Exception($"Wrong procedural flags for {choice}");
                string lit = choice switch {
                    Solution.SimpleGi => "Simple GI/Lit",
                    Solution.TracedSurfaceGi => "Traced Surface GI/Lit",
                    Solution.BakedGi => "Baked GI/Lit",
                    Solution.TexelLinkedGi => "Texel Linked GI/Lit",
                    Solution.PrecomputedRadiosity => "Precomputed Radiosity/Lit",
                    _ => "Universal Render Pipeline/Lit"
                };
                var materials = renderers.SelectMany(r => r.sharedMaterials).ToArray();
                if (materials.Any(m => !m || !m.shader || m.shader.name == "Hidden/InternalErrorShader"
                    || m.shader.name.EndsWith("/Lit") && m.shader.name != lit))
                    throw new Exception($"Wrong or missing Lit material for {choice}");
                int copies = materials.Where(m => (m.hideFlags & HideFlags.DontSaveInEditor) != 0 && m.name.EndsWith($"({choice})")).Distinct().Count();
                // What a save of this choice changes in the file: the number, and which volumes are on.
                string[] chosen = Saved(scene);
                int changed = saved.Zip(chosen, (a, b) => a == b ? 0 : 1).Sum();
                if (chosen.Length != saved.Length || changed > 3 || chosen.Any(line => line.StartsWith("--- !u!21 ")))
                    throw new Exception($"Saving {choice} changes the scene file: {saved.Length} lines to {chosen.Length}, {changed} changed");
                if (!materials.Select(m => m.name + m.shader.name).SequenceEqual(renderers.SelectMany(r => r.sharedMaterials).Select(m => m ? m.name + m.shader.name : "none")))
                    throw new Exception($"Saving {choice} left other materials on");
                if (choice == Solution.PrecomputedRadiosity && !selector.GetComponentInChildren<RadiosityVolume>().IsRunning)
                    throw new Exception("Radiosity data did not load");
                if (choice == Solution.TracedSurfaceGi && !selector.GetComponentInChildren<TracedGiVolume>().IsRunning)
                    throw new Exception("Traced GI geometry is missing");
                if (choice == Solution.TexelLinkedGi && !selector.GetComponentInChildren<TexelLinkedGiVolume>().IsRunning)
                    throw new Exception("Texel Linked GI data did not load");
                if (choice == Solution.BakedGi && (!bake || selector.GetComponentInChildren<BakedGiVolume>().Bake != bake))
                    throw new Exception("Original bake lost");
                summary += $"{choice} {materials.Count(m => m.shader.name == lit)} Lit slots, {copies} copies\n";
            }
            GiSelectorEditor.Switch(selector, Solution.TracedSurfaceGi);
            GiSelectorEditor.Switch(selector, Solution.SimpleGi);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            if (selector.Selected != Solution.TracedSurfaceGi || surfaces.Any(s => s.ShownLighting.Template.shader.name != "Traced Surface GI/Lit"))
                throw new Exception("Undo lost a Traced GI template");
            Undo.PerformRedo();
            if (selector.Selected != Solution.SimpleGi || surfaces.Any(s => s.ShownLighting.Template.shader.name != "Simple GI/Lit"))
                throw new Exception("Redo lost a Simple GI template");
            GiSelectorEditor.Switch(selector, original);
            return summary;
        } finally {
            EditorSceneManager.OpenScene(scene.path);
        }
    }

    // The scene as it would be saved now, without saving it.
    static string[] Saved(Scene scene) {
        const string path = "Assets/CheckGiSelector.unity";
        try {
            if (!EditorSceneManager.SaveScene(scene, path, true)) throw new Exception("The scene could not be saved as a copy");
            return File.ReadAllLines(path);
        } finally {
            AssetDatabase.DeleteAsset(path);
        }
    }
}
