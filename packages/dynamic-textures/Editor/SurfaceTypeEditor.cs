using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Acurati.DynamicTextures.Editor {
    /// <summary>The Generator dropdown, of every kind of surface there is, and the chosen one's settings.</summary>
    [CustomEditor(typeof(SurfaceType))]
    [CanEditMultipleObjects]
    class SurfaceTypeEditor : UnityEditor.Editor {
        public override void OnInspectorGUI() {
            serializedObject.Update();
            SerializedProperty generator = serializedObject.FindProperty("_generator");
            Type[] types = TypeCache.GetTypesDerivedFrom<SurfaceGenerator>().Where(t => !t.IsAbstract)
                .OrderBy(t => t.Name).ToArray();
            var current = generator.managedReferenceValue as SurfaceGenerator;
            int index = current != null ? Array.IndexOf(types, current.GetType()) : -1;
            EditorGUI.showMixedValue = generator.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            index = EditorGUILayout.Popup("Generator", index, types.Select(Label).ToArray());
            if (EditorGUI.EndChangeCheck()) {
                var made = (SurfaceGenerator)Activator.CreateInstance(types[index]);
                made.Seed = current?.Seed ?? made.Seed;
                generator.managedReferenceValue = made;
            }
            EditorGUI.showMixedValue = false;

            if (generator.managedReferenceValue != null && !generator.hasMultipleDifferentValues) {
                SerializedProperty end = generator.GetEndProperty();
                SerializedProperty field = generator.Copy();
                for (bool inside = true; field.NextVisible(inside) && !SerializedProperty.EqualContents(field, end); inside = false) {
                    EditorGUILayout.PropertyField(field, true);
                }
            }
            if (current?.PixelShaderResource != null) {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("_perPixel"));
            }
            serializedObject.ApplyModifiedProperties();

            if (current is BrickGenerator bricks && Mathf.Abs(bricks.Brick.x + bricks.Joint - 2f * (bricks.Brick.y + bricks.Joint)) > 0.001f) {
                EditorGUILayout.HelpBox("Length + joint is not twice depth + joint, so these bricks cannot interlock at corners.",
                    MessageType.Warning);
            }
        }

        static string Label(Type type) => ObjectNames.NicifyVariableName(type.Name.Replace("Generator", ""));
    }

    [CustomEditor(typeof(DynamicSurface))]
    [CanEditMultipleObjects]
    class DynamicSurfaceEditor : UnityEditor.Editor {
        public override void OnInspectorGUI() {
            DrawDefaultInspector();
            int unfitted = targets.Cast<DynamicSurface>().Sum(s => s.UnfittedFaces);
            if (unfitted > 0) {
                EditorGUILayout.HelpBox($"{unfitted} faces share vertices with other faces, as on rounded shapes, and keep " +
                    "their own UVs.", MessageType.Warning);
            }
        }
    }
}
