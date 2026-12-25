using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// The volume's inspector: its settings, Bake (which runs in the Editor's updates, with Unity's progress bar, and can be
    /// cancelled), what the bake produced, and Check Geometry: the surfaces that leak light between rooms or waste texels.
    /// </summary>
    [CustomEditor(typeof(TexelLinkedGiVolume))]
    sealed class TexelLinkedGiVolumeEditor : UnityEditor.Editor {
        // The rooms whose part of the bake no longer matches the scene: worked out when the inspector opens and on asking,
        // not every repaint, as it reads every mesh in the volume.
        System.Collections.Generic.List<string> _changed;
        // Why the bake cannot be read, found by the same check.
        string _refused;
        bool _checked;
        // The project settings that URP and Shader Graph materials need to read the light in a build: when the inspector opens and after a fix.
        System.Collections.Generic.List<string> _settings;
        bool _wasBaking;
        bool _showGeometry = true;
        // The finding whose texels the Scene view marks.
        TexelLinkedGiGeometryReport.Finding _marked;
        const int MostShown = 20;
        const int MostMarks = 2000;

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
                _changed = TexelLinkedGiBaker.ChangedRooms(volume, out _refused);
                _checked = true;
            }
            if (_refused != null) {
                EditorGUILayout.HelpBox(_refused + " Until then renderers in the box keep URP's ambient light.", MessageType.Error);
            }
            if (_changed != null && _changed.Count > 0) {
                EditorGUILayout.HelpBox("The scene no longer matches the bake in " + string.Join(", ", _changed) + ": bake again.", MessageType.Warning);
            }
            if (GUILayout.Button("Check the Bake Against the Scene")) {
                _checked = false;
            }
            _settings ??= TexelLinkedGiBuildSettings.Problems();
            if (_settings.Count > 0) {
                EditorGUILayout.HelpBox(string.Join("\n", _settings), MessageType.Warning);
                if (GUILayout.Button("Fix the Project Settings")) {
                    TexelLinkedGiBuildSettings.Fix();
                    _settings = null;
                }
            }
            Geometry(volume);
            TexelLinkedGiRuntime runtime = volume.Runtime;
            if (runtime != null) {
                EditorGUILayout.HelpBox($"{runtime.TexelCount:N0} texels and {runtime.NodeCount - runtime.TexelCount:N0} nodes above them, " +
                    $"{runtime.LinkSlots:N0} link slots; a {runtime.LightTexture.width} x {runtime.LightTexture.height} light texture.",
                    MessageType.None);
            } else if (volume.BakedData == null) {
                EditorGUILayout.HelpBox("Not baked: renderers in the box keep URP's ambient light.", MessageType.Warning);
            }
        }

        void Geometry(TexelLinkedGiVolume volume) {
            EditorGUILayout.Space();
            using (new EditorGUI.DisabledScope(TexelLinkedGiBaker.IsBaking || TexelLinkedGiBaker.IsCheckingGeometry)) {
                if (GUILayout.Button(new GUIContent(TexelLinkedGiBaker.IsCheckingGeometry ? "Checking Geometry..." : "Check Geometry",
                    "Looks for surfaces that leak light between rooms or waste texels. It changes nothing. A bake checks too."))) {
                    _marked = null;
                    TexelLinkedGiBaker.StartGeometryCheck(volume);
                }
            }
            TexelLinkedGiGeometryReport report = TexelLinkedGiBaker.GeometryOf(volume);
            if (report == null) {
                return;
            }
            TexelLinkedGiGeometryReport.Finding[] warnings = report.Warnings.Where(f => f.Renderer != null).ToArray();
            string split = report.SplitTexels > 0
                ? $" {report.SplitTexels:N0} texels lie partly under furniture or other objects, which is normal." : "";
            if (warnings.Length == 0) {
                EditorGUILayout.HelpBox("No surface leaks light between rooms or wastes many texels." + split, MessageType.Info);
                return;
            }
            _showGeometry = EditorGUILayout.Foldout(_showGeometry, $"{warnings.Length:N0} of the surfaces could be better", true);
            if (!_showGeometry) {
                return;
            }
            foreach (TexelLinkedGiGeometryReport.Finding finding in warnings.Take(MostShown)) {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox)) {
                    // Shown without selecting it, so that this list stays.
                    if (GUILayout.Button(new GUIContent(finding.Renderer.name, "Show it in the Scene view and the Hierarchy"), EditorStyles.linkLabel)) {
                        _marked = finding;
                        EditorGUIUtility.PingObject(finding.Renderer);
                        if (SceneView.lastActiveSceneView != null) {
                            SceneView.lastActiveSceneView.Frame(finding.Renderer.bounds, false);
                        }
                        SceneView.RepaintAll();
                    }
                    EditorGUILayout.LabelField(finding.Describe(), EditorStyles.wordWrappedMiniLabel);
                    using (new EditorGUI.DisabledScope(EditorApplication.isPlaying || TexelLinkedGiBaker.IsBaking || TexelLinkedGiBaker.IsCheckingGeometry)) {
                        if (TexelLinkedGiCutter.CutOf(finding.Renderer) == null && GUILayout.Button(new GUIContent("Cut At Rooms",
                            "Splits it into an object per room and one for the rest. Undo or Restore Uncut Surface takes it back."))) {
                            Debug.Log(TexelLinkedGiCutter.Cut(new[] { finding.Renderer }), finding.Renderer);
                            _marked = null;
                            _checked = false;
                            TexelLinkedGiBaker.StartGeometryCheck(volume);
                            GUIUtility.ExitGUI();
                        }
                    }
                }
            }
            if (warnings.Length > MostShown) {
                EditorGUILayout.LabelField($"and {warnings.Length - MostShown:N0} more with fewer texels", EditorStyles.miniLabel);
            }
            EditorGUILayout.HelpBox("Click a name to mark its texels in the Scene view. Each purple square is a texel that picks up light from another room " +
                "or from outdoors. It shows as a leak only where the two differ much in brightness.", MessageType.None);
            EditorGUILayout.HelpBox($"The last check laid out {report.Texels:N0} texels." + split, MessageType.None);
        }

        // Marks the texels that show another room's light, of the surface last clicked in the list.
        void OnSceneGUI() {
            if (_marked == null || Event.current.type != EventType.Repaint) {
                return;
            }
            using (new Handles.DrawingScope(Color.magenta)) {
                foreach (Vector3 place in _marked.Places.Take(MostMarks)) {
                    Handles.DotHandleCap(0, place, Quaternion.identity, HandleUtility.GetHandleSize(place) * 0.03f, EventType.Repaint);
                }
            }
        }
    }
}
