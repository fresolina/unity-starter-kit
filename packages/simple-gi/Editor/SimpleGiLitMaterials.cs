using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Acurati.SimpleGi.Editor {
    /// <summary>
    /// Switches materials between URP Lit and Simple GI/Lit. The two shaders share every property and keyword, so a
    /// material keeps all of its settings; only where its ambient light comes from changes.
    /// </summary>
    static class SimpleGiLitMaterials {
        const string UrpLitShaderName = "Universal Render Pipeline/Lit";
        const string ToSimpleGiMenu = "Assets/Simple GI/Switch Materials to Simple GI Lit";
        const string ToUrpMenu = "Assets/Simple GI/Switch Materials back to URP Lit";

        [MenuItem(ToSimpleGiMenu)]
        static void SwitchToSimpleGi() => Switch(UrpLitShaderName, SimpleGiBuildCheck.LitShaderName);

        [MenuItem(ToSimpleGiMenu, true)]
        static bool CanSwitchToSimpleGi() => SelectedMaterials(UrpLitShaderName).Count > 0;

        [MenuItem(ToUrpMenu)]
        static void SwitchToUrp() => Switch(SimpleGiBuildCheck.LitShaderName, UrpLitShaderName);

        [MenuItem(ToUrpMenu, true)]
        static bool CanSwitchToUrp() => SelectedMaterials(SimpleGiBuildCheck.LitShaderName).Count > 0;

        static void Switch(string fromShaderName, string toShaderName) {
            Shader target = Shader.Find(toShaderName);
            if (target == null) {
                Debug.LogError($"Simple GI: the shader {toShaderName} was not found.");
                return;
            }
            List<Material> materials = SelectedMaterials(fromShaderName);
            Undo.RecordObjects(materials.ToArray(), "Switch Materials to " + toShaderName);
            foreach (Material material in materials) {
                // URP Lit's inspector, which Simple GI/Lit shares, sets up the rest when it validates the material.
                // It recognises only URP's own shaders, so it leaves Simple GI/Lit's MotionVectors pass on, where
                // URP Lit has it off; both give the same motion vectors.
                material.shader = target;
                EditorUtility.SetDirty(material);
            }
            Debug.Log($"Simple GI: switched {materials.Count} material(s) to {toShaderName}.");
        }

        /// <summary>The selected materials, and those in selected folders, that use the named shader.</summary>
        static List<Material> SelectedMaterials(string shaderName) {
            var materials = new List<Material>();
            foreach (Material material in Selection.GetFiltered<Material>(SelectionMode.DeepAssets)) {
                if (material.shader != null && material.shader.name == shaderName) {
                    materials.Add(material);
                }
            }
            return materials;
        }
    }
}
