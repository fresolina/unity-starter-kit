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
        // The rooms whose part of the bake no longer matches the scene: worked out when the inspector opens and on asking,
        // not every repaint, as it reads every mesh in the volume.
        System.Collections.Generic.List<string> _changed;
        bool _checked;
        bool _wasBaking;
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
            if (_wasBaking && !TexelLinkedGiBaker.IsBaking) {
                _checked = false;
            }
            _wasBaking = TexelLinkedGiBaker.IsBaking;
            if (!_checked && !TexelLinkedGiBaker.IsBaking) {
                _changed = TexelLinkedGiBaker.ChangedRooms(volume);
                _checked = true;
            }
            if (_changed != null && _changed.Count > 0) {
                EditorGUILayout.HelpBox("The scene no longer matches the bake in " + string.Join(", ", _changed) + ": bake again.", MessageType.Warning);
            }
            if (GUILayout.Button("Check the Bake Against the Scene")) {
                _checked = false;
            }
            TexelLinkedGiRuntime runtime = volume.Runtime;
            if (runtime != null) {
                EditorGUILayout.HelpBox($"{runtime.TexelCount:N0} texels and {runtime.NodeCount - runtime.TexelCount:N0} nodes above them, " +
                    $"{runtime.LinkSlots:N0} link slots; a {runtime.LightTexture.width} x {runtime.LightTexture.height} light texture.",
                    MessageType.None);
            } else if (volume.BakedData == null) {
                EditorGUILayout.HelpBox("Not baked: renderers in the box keep URP's ambient light.", MessageType.Warning);
            }
        }
    }
}
