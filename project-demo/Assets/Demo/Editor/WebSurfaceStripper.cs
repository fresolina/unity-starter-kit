using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Acurati.ProceduralMaterials;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Profile;
using UnityEditor.Build.Reporting;
using UnityEditor.Rendering;
using UnityEngine;

namespace Acurati.Demo.Editor {
    /// <summary>
    /// Leaves out of a web build the per pixel surface shaders that its scenes do not draw with. They are in Resources,
    /// so every one of them would be built, and together they are most of the data a visitor downloads. A surface type
    /// counts when a scene of the build depends on it, and a GI variant when a scene holds that GI's volume.
    /// </summary>
    class WebSurfaceStripper : IPreprocessBuildWithReport, IPreprocessShaders {
        // Null outside a web build, which strips nothing. Kept: each build sets it anew.
        [NoAutoStaticsCleanup] static HashSet<string> s_unused;

        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report) =>
            s_unused = report.summary.platform == BuildTarget.WebGL ? Unused() : null;

        public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data) {
            if (s_unused != null && s_unused.Contains(shader.name)) data.Clear();
        }

        static HashSet<string> Unused() {
            BuildProfile profile = BuildProfile.GetActiveBuildProfile();
            EditorBuildSettingsScene[] scenes = profile != null ? profile.GetScenesForBuild() : EditorBuildSettings.scenes;
            string[] paths = AssetDatabase.GetDependencies(scenes.Where(s => s.enabled).Select(s => s.path).ToArray(), true);

            // The suffixes a surface takes: none, or that of the GI lighting it.
            var suffixes = new List<string>();
            if (Holds(paths, "BakedGiVolume")) suffixes.Add(" Baked GI");
            // Texel Linked GI lights the plain ones, through Unity's lightmap slot, where a scene's GI Selector says so.
            if (suffixes.Count == 0 || scenes.Any(s => s.enabled && File.ReadAllText(s.path).Contains("\n  PerPixelSurfaces: 1"))) suffixes.Add("");

            var used = new HashSet<string>(paths.Select(AssetDatabase.LoadAssetAtPath<SurfaceType>)
                .Where(t => t != null && t.Generator?.PixelShaderResource != null)
                .SelectMany(t => suffixes.Select(s => t.Generator.PixelShaderResource + s)));

            var unused = new HashSet<string>();
            foreach (Type type in TypeCache.GetTypesDerivedFrom<SurfaceGenerator>().Where(t => !t.IsAbstract)) {
                string resource = ((SurfaceGenerator)Activator.CreateInstance(type)).PixelShaderResource;
                if (resource == null) continue;
                foreach (string suffix in new[] { "", " Baked GI" }) {
                    if (used.Contains(resource + suffix)) continue;
                    var shader = Resources.Load<Shader>(resource + suffix);
                    if (shader != null) unused.Add(shader.name);
                }
            }

            Debug.Log($"[DemoBuild] Surface shaders: {used.Count} used, {unused.Count} left out. Used: {string.Join(", ", used.OrderBy(u => u))}");
            return unused;
        }

        static bool Holds(string[] paths, string script) => paths.Any(p => p.EndsWith($"/{script}.cs", StringComparison.Ordinal));
    }
}
