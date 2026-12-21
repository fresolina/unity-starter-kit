using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// The project settings that stock shaders need to read the light as a lightmap in a build (Docs/texel-linked-realtime-gi/design.md,
    /// Unity's lightmap slot): lightmap encoding High, as the light texture holds light as it is and a lower encoding decodes it; and
    /// lightmap variants kept, as Automatic stripping leaves them out of a build whose scenes have no baked lightmaps of Unity's.
    /// </summary>
    static class TexelLinkedGiBuildSettings {
        // Unity's LightmapEncodingQuality.High. The encoding is reached through PlayerSettings' internal methods, as no public one
        // exists (Unity 6.7); where they are gone, nothing is said.
        const int High = 2;
        const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>What is not set as the light needs, one sentence each; empty when all is.</summary>
        public static List<string> Problems() {
            var problems = new List<string>();
            foreach (BuildTarget target in Targets()) {
                int? encoding = Encoding(target);
                if (encoding.HasValue && encoding.Value != High) {
                    problems.Add($"Lightmap encoding for {target} is not High, so URP and Shader Graph materials would read the light decoded wrongly there.");
                }
            }
            SerializedObject graphics = Graphics();
            if (graphics.FindProperty("m_LightmapStripping").intValue == 0 || !graphics.FindProperty("m_LightmapKeepPlain").boolValue) {
                problems.Add("Lightmap Modes do not keep Baked Non-Directional, so builds may leave out the variants that URP and Shader Graph materials read the light with.");
            }
            return problems;
        }

        /// <summary>Sets them: High encoding for the build targets checked, and lightmap variants kept.</summary>
        public static void Fix() {
            MethodInfo set = typeof(PlayerSettings).GetMethods(Any).FirstOrDefault(m => m.Name == "SetLightmapEncodingQualityForPlatform"
                && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(BuildTarget));
            if (set != null) {
                foreach (BuildTarget target in Targets()) {
                    if (Encoding(target) is int encoding && encoding != High) {
                        set.Invoke(null, new[] { target, Enum.ToObject(set.GetParameters()[1].ParameterType, High) });
                    }
                }
            }
            SerializedObject graphics = Graphics();
            // Custom keeps every mode ticked, and all are until a project chooses: leaving Automatic, keep the plain one only, which is
            // all the light needs (TexelLinkedGiLightmaps reads it non-directionally); each mode kept multiplies the lit shaders' variants.
            if (graphics.FindProperty("m_LightmapStripping").intValue == 0) {
                foreach (string mode in new[] { "DirCombined", "DynamicPlain", "DynamicDirCombined", "ShadowMask", "Subtractive" }) {
                    graphics.FindProperty("m_LightmapKeep" + mode).boolValue = false;
                }
            }
            graphics.FindProperty("m_LightmapStripping").intValue = 1;
            graphics.FindProperty("m_LightmapKeepPlain").boolValue = true;
            graphics.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();
        }

        // The active build target, and the others the project has an encoding set for.
        static IEnumerable<BuildTarget> Targets() {
            var targets = new List<BuildTarget> { EditorUserBuildSettings.activeBuildTarget };
            SerializedProperty set = new SerializedObject(Unsupported.GetSerializedAssetInterfaceSingleton("PlayerSettings"))
                .FindProperty("m_BuildTargetGroupLightmapEncodingQuality");
            for (int i = 0; set != null && i < set.arraySize; i++) {
                string group = set.GetArrayElementAtIndex(i).FindPropertyRelative("m_BuildTarget").stringValue;
                if (Enum.TryParse(group, out BuildTargetGroup parsed)) {
                    BuildTarget target = parsed switch {
                        BuildTargetGroup.Android => BuildTarget.Android,
                        BuildTargetGroup.WebGL => BuildTarget.WebGL,
                        BuildTargetGroup.iOS => BuildTarget.iOS,
                        BuildTargetGroup.Standalone => BuildTarget.StandaloneWindows64,
                        _ => BuildTarget.NoTarget,
                    };
                    if (target != BuildTarget.NoTarget && !targets.Contains(target)) {
                        targets.Add(target);
                    }
                }
            }
            return targets;
        }

        static int? Encoding(BuildTarget target) {
            MethodInfo get = typeof(PlayerSettings).GetMethods(Any).FirstOrDefault(m => m.Name == "GetLightmapEncodingQualityForPlatform"
                && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(BuildTarget));
            return get == null ? null : Convert.ToInt32(get.Invoke(null, new object[] { target }));
        }

        static SerializedObject Graphics() => new SerializedObject(GraphicsSettings.GetGraphicsSettings());
    }
}
