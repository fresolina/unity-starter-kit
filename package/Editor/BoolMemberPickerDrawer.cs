using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Lotec.StarterKit.Editor {
    /// <summary>
    /// Draws a "Component.Member" string with a menu of the bool members of the components on the
    /// object the condition looks at. For a held item the object is not known in the Editor, so
    /// the text is typed instead.
    /// </summary>
    [CustomPropertyDrawer(typeof(BoolMemberPickerAttribute))]
    public class BoolMemberPickerDrawer : PropertyDrawer {
        const float ButtonWidth = 22f;

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label) {
            var field = new Rect(position.x, position.y, position.width - ButtonWidth - 2f, position.height);
            var button = new Rect(position.xMax - ButtonWidth, position.y, ButtonWidth, position.height);
            EditorGUI.PropertyField(field, property, label);

            GameObject subject = SubjectInEditor(property);
            using (new EditorGUI.DisabledScope(subject == null)) {
                var content = new GUIContent("…", subject == null ? "Pick from a known object: Target, or Specific with an object set." : $"Pick a bool on {subject.name}");
                if (GUI.Button(button, content, EditorStyles.miniButton)) ShowMenu(property, subject);
            }
        }

        static void ShowMenu(SerializedProperty property, GameObject subject) {
            var menu = new GenericMenu();
            SerializedObject serializedObject = property.serializedObject;
            string path = property.propertyPath;
            var seen = new HashSet<string>();
            foreach (Component component in subject.GetComponents<Component>()) {
                if (component == null) continue;
                string typeName = component.GetType().Name;
                foreach (string member in BoolMemberReader.ListMembers(component.GetType())) {
                    string value = $"{typeName}.{member}";
                    if (!seen.Add(value)) continue;
                    menu.AddItem(new GUIContent($"{typeName}/{member}"), property.stringValue == value, () => {
                        serializedObject.Update();
                        serializedObject.FindProperty(path).stringValue = value;
                        serializedObject.ApplyModifiedProperties();
                    });
                }
            }
            menu.ShowAsContext();
        }

        /// <summary>The object the sibling "_subject" field points at, when it is known in the Editor.</summary>
        static GameObject SubjectInEditor(SerializedProperty property) {
            string parent = property.propertyPath.Substring(0, property.propertyPath.LastIndexOf('.') + 1);
            SerializedProperty subject = property.serializedObject.FindProperty(parent + "_subject");
            if (subject == null) return null;
            switch ((InteractionSubject)subject.enumValueIndex) {
                case InteractionSubject.Target:
                    return (property.serializedObject.targetObject as Component)?.gameObject;
                case InteractionSubject.Specific:
                    return property.serializedObject.FindProperty(parent + "_object")?.objectReferenceValue as GameObject;
                default:
                    return null;
            }
        }
    }
}
