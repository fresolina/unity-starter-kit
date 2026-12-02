using System;
using UnityEditor;
using UnityEngine;

namespace Acurati.Radiosity.Editor {
    /// <summary>The volume's inspector: its settings, a Bake button, and what the bake produced.</summary>
    [CustomEditor(typeof(RadiosityVolume))]
    sealed class RadiosityVolumeEditor : UnityEditor.Editor {
        string _lastBake;

        public override void OnInspectorGUI() {
            DrawDefaultInspector();
            var volume = (RadiosityVolume)target;
            EditorGUILayout.Space();
            if (GUILayout.Button("Bake")) {
                try {
                    _lastBake = RadiosityBaker.Bake(volume);
                    Debug.Log(_lastBake, volume);
                } catch (Exception e) when (e is InvalidOperationException) {
                    _lastBake = e.Message;
                    Debug.LogError(e.Message, volume);
                }
            }
            if (!string.IsNullOrEmpty(_lastBake)) {
                EditorGUILayout.HelpBox(_lastBake, MessageType.Info);
            }
            RadiosityRuntime runtime = volume.Runtime;
            if (runtime != null) {
                EditorGUILayout.HelpBox($"{runtime.TexelCount:N0} texels in {runtime.ClusterCount:N0} clusters, {runtime.LinksPerTexel} links each; " +
                    $"a {runtime.LightTexture.width} x {runtime.LightTexture.height} light texture.", MessageType.None);
            } else if (volume.BakedData == null) {
                EditorGUILayout.HelpBox("Not baked: renderers in the box keep URP's ambient light.", MessageType.Warning);
            }
        }
    }
}
