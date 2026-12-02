using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Acurati.StarterKit.Editor {
    /// <summary>A <see cref="ChoiceOption"/> as a foldout named after its label, so a list of options reads like the menu it makes.</summary>
    [CustomPropertyDrawer(typeof(ChoiceOption))]
    public class ChoiceOptionDrawer : PropertyDrawer {
        public override VisualElement CreatePropertyGUI(SerializedProperty property) {
            var foldout = new Foldout { bindingPath = property.propertyPath, text = Title(property) };
            SerializedProperty end = property.GetEndProperty();
            SerializedProperty field = property.Copy();
            for (bool enter = true; field.NextVisible(enter) && !SerializedProperty.EqualContents(field, end); enter = false) {
                foldout.Add(new PropertyField(field.Copy()));
            }
            string labelPath = property.FindPropertyRelative("_label._text").propertyPath;
            SerializedObject serializedObject = property.serializedObject;
            foldout.TrackPropertyValue(property.FindPropertyRelative("_label._text"), _ => {
                SerializedProperty label = serializedObject.FindProperty(labelPath);
                if (label != null) foldout.text = Title(label.stringValue);
            });
            return foldout;
        }

        static string Title(SerializedProperty option) => Title(option.FindPropertyRelative("_label._text").stringValue);

        static string Title(string label) => string.IsNullOrEmpty(label) ? "Option" : label.Replace('\n', ' ');
    }
}
