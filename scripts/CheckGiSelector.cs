// Run in a saved Playground2 with unity command "script run" --file <absolute path> --entry CheckGiSelector.Run
using System;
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
        try {
            foreach (Solution choice in Enum.GetValues(typeof(Solution))) {
                GiSelectorEditor.Switch(selector, choice);
                var active = selector.transform.Cast<Transform>().Count(t => t.gameObject.activeSelf);
                if (active != (choice == Solution.Urp ? 0 : 1) || selector.Selected != choice)
                    throw new Exception($"Wrong active volume count for {choice}");
                if (surfaces.Any(s => s.BakedGi != (choice == Solution.BakedGi)
                    || s.Radiosity != (choice == Solution.PrecomputedRadiosity)
                    || (s.Template != null) != (choice is Solution.SimpleGi or Solution.TracedSurfaceGi or Solution.TexelLinkedGi)))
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
                if (selector.Variants.Any(v => !v.Source || !v.Copy || v.Source == v.Copy || v.Copy.shader.name != lit))
                    throw new Exception($"Invalid material mapping for {choice}");
                if (choice == Solution.PrecomputedRadiosity && !selector.GetComponentInChildren<RadiosityVolume>().IsRunning)
                    throw new Exception("Radiosity data did not load");
                if (choice == Solution.TracedSurfaceGi && !selector.GetComponentInChildren<TracedGiVolume>().IsRunning)
                    throw new Exception("Traced GI geometry is missing");
                if (choice == Solution.TexelLinkedGi && !selector.GetComponentInChildren<TexelLinkedGiVolume>().IsRunning)
                    throw new Exception("Texel Linked GI data did not load");
                if (choice == Solution.BakedGi && (!bake || selector.GetComponentInChildren<BakedGiVolume>().Bake != bake))
                    throw new Exception("Original bake lost");
                summary += $"{choice} {materials.Count(m => m.shader.name == lit)} Lit slots, {selector.Variants.Length} copies\n";
            }
            GiSelectorEditor.Switch(selector, Solution.TracedSurfaceGi);
            GiSelectorEditor.Switch(selector, Solution.SimpleGi);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            if (selector.Selected != Solution.TracedSurfaceGi || surfaces.Any(s => !s.Template || s.Template.shader.name != "Traced Surface GI/Lit"))
                throw new Exception("Undo lost a Traced GI template");
            Undo.PerformRedo();
            if (selector.Selected != Solution.SimpleGi || surfaces.Any(s => !s.Template || s.Template.shader.name != "Simple GI/Lit"))
                throw new Exception("Redo lost a Simple GI template");
            GiSelectorEditor.Switch(selector, original);
            return summary;
        } finally {
            EditorSceneManager.OpenScene(scene.path);
        }
    }
}
