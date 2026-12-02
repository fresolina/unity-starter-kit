using UnityEditor;
using UnityEngine;

namespace Acurati.SimpleGi.Editor {
    /// <summary>The Visual Check Set inspector: its fields, a button that adds the Scene view's pose, and Render.</summary>
    [CustomEditor(typeof(VisualCheckSet))]
    sealed class VisualCheckSetEditor : UnityEditor.Editor {
        public override void OnInspectorGUI() {
            DrawDefaultInspector();
            var set = (VisualCheckSet)target;
            EditorGUILayout.Space();

            SceneView sceneView = SceneView.lastActiveSceneView;
            using (new EditorGUI.DisabledScope(sceneView == null)) {
                if (GUILayout.Button(new GUIContent("Add Scene View Pose", "Adds a view from where the Scene view looks."))) {
                    Transform pose = sceneView.camera.transform;
                    Undo.RecordObject(set, "Add Scene View Pose");
                    set.Views.Add(new VisualCheckSet.View {
                        Name = $"View {set.Views.Count + 1}",
                        Position = pose.position,
                        Rotation = pose.rotation.eulerAngles,
                    });
                    EditorUtility.SetDirty(set);
                }
            }

            if (GUILayout.Button(new GUIContent("Render", "Renders every view under each sun and shows the contact sheet."))) {
                string sheet = VisualChecks.Render(set);
                EditorUtility.RevealInFinder(sheet);
                GUIUtility.ExitGUI();
            }
            EditorGUILayout.HelpBox($"Images go to {VisualChecks.FolderOf(set)}", MessageType.None);
        }
    }
}
