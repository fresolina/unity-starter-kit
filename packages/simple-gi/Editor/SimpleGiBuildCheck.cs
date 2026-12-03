using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.SimpleGi.Editor {
    /// <summary>
    /// Reports, at the end of a player build that contains Simple GI/Lit, how many of its variants read Simple GI's
    /// light, and warns when none survived stripping: Simple GI/Lit would then light everything with URP's ambient
    /// light only. Runs after every other shader preprocessor and only counts: it never removes or adds a variant.
    /// </summary>
    [AutoStaticsCleanup]
    sealed partial class SimpleGiBuildCheck : IPreprocessBuildWithReport, IPreprocessShaders, IPostprocessBuildWithReport {
        internal const string LitShaderName = "Simple GI/Lit";

        static int s_variants;
        static int s_variantsReadingSimpleGi;

        // After every other shader preprocessor, URP's stripping (order 0) included, so it sees what is kept.
        public int callbackOrder => int.MaxValue;

        public void OnPreprocessBuild(BuildReport report) {
            s_variants = 0;
            s_variantsReadingSimpleGi = 0;
        }

        public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data) {
            if (shader.name != LitShaderName) {
                return;
            }
            var keyword = new ShaderKeyword(shader, SimpleGiSystem.LitKeyword);
            foreach (ShaderCompilerData variant in data) {
                s_variants++;
                if (variant.shaderKeywordSet.IsEnabled(keyword)) {
                    s_variantsReadingSimpleGi++;
                }
            }
        }

        public void OnPostprocessBuild(BuildReport report) {
            if (s_variants == 0) {
                return;
            }
            if (s_variantsReadingSimpleGi == 0) {
                Debug.LogWarning($"Simple GI: every {LitShaderName} variant that reads Simple GI's light was stripped from " +
                    $"this build, so it uses URP's ambient light only ({s_variants} variants kept, none with " +
                    $"{SimpleGiSystem.LitKeyword}).");
            } else {
                Debug.Log($"Simple GI: {s_variantsReadingSimpleGi} of the {s_variants} {LitShaderName} variants in this " +
                    "build read Simple GI's light.");
            }
        }
    }
}
