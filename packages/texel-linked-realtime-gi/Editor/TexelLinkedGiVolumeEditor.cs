using System;
using UnityEditor;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// The volume's inspector: its settings, Bake (which runs in the Editor's updates, with Unity's progress bar, and can be
    /// cancelled), and what the bake produced.
    /// </summary>
    [CustomEditor(typeof(TexelLinkedGiVolume))]
    sealed class TexelLinkedGiVolumeEditor : UnityEditor.Editor {
        public override void OnInspectorGUI() {
            DrawDefaultInspector();
            var volume = (TexelLinkedGiVolume)target;
            EditorGUILayout.Space();
            if (TexelLinkedGiBaker.IsBaking) {
                EditorGUILayout.HelpBox(TexelLinkedGiBaker.BakeStatus, MessageType.Info);
                if (GUILayout.Button("Cancel Bake")) {
                    TexelLinkedGiBaker.CancelBake();
                }
                Repaint();
            } else {
                if (GUILayout.Button("Bake")) {
                    try {
                        TexelLinkedGiBaker.StartBake(volume);
                    } catch (InvalidOperationException e) {
                        Debug.LogError(e.Message, volume);
                    }
                }
                EditorGUILayout.HelpBox(TexelLinkedGiBaker.BakeStatus, MessageType.None);
            }
            TexelLinkedGiRuntime runtime = volume.Runtime;
            if (runtime != null) {
                EditorGUILayout.HelpBox($"{runtime.TexelCount:N0} texels and {runtime.NodeCount - runtime.TexelCount:N0} nodes above them, " +
                    $"{runtime.LinksPerTexel} link slots each; a {runtime.LightTexture.width} x {runtime.LightTexture.height} light texture.",
                    MessageType.None);
            } else if (volume.BakedData == null) {
                EditorGUILayout.HelpBox("Not baked: renderers in the box keep URP's ambient light.", MessageType.Warning);
            }
        }
    }
}
