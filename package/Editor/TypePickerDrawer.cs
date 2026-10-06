using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Lotec.StarterKit.Editor {
    /// <summary>
    /// Draws a <c>[SerializeReference, TypePicker]</c> field with a button that lists every concrete
    /// type assignable to it, so conditions and actions can be added without code.
    /// </summary>
    [CustomPropertyDrawer(typeof(TypePickerAttribute))]
    public class TypePickerDrawer : PropertyDrawer {
        static readonly Dictionary<Type, Type[]> s_candidates = new();

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label) =>
            EditorGUI.GetPropertyHeight(property, label, includeChildren: true);

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label) {
            if (property.propertyType != SerializedPropertyType.ManagedReference) {
                EditorGUI.LabelField(position, label.text, "TypePicker needs [SerializeReference].");
                return;
            }

            object value = property.managedReferenceValue;
            var header = new Rect(position.x, position.y, position.width, EditorGUIUtility.singleLineHeight);
            Rect button;
            GUIContent buttonContent;

            if (IsListElement(property)) {
                // Unity would label the element with its first string field (a whole message for Show
                // message), which runs under the button. Label it with the part instead, and keep the
                // type button small at the right edge.
                label = new GUIContent(value == null ? "None" : ElementName(value.GetType()), label.tooltip);
                float width = value == null ? 80f : 22f;
                button = new Rect(header.xMax - width, header.y, width, header.height);
                buttonContent = new GUIContent(value == null ? "Pick type" : "", "Change the type");
            } else {
                button = new Rect(header.x + EditorGUIUtility.labelWidth + 2f, header.y,
                    header.width - EditorGUIUtility.labelWidth - 2f, header.height);
                buttonContent = new GUIContent(value == null ? "None (pick a type)" : DisplayName(value.GetType()));
            }

            EditorGUI.BeginProperty(position, label, property);
            if (EditorGUI.DropdownButton(button, buttonContent, FocusType.Keyboard)) {
                ShowMenu(property);
            }
            // The label runs up to the type button, not under it (Unity's foldout takes the whole row)
            // or short of it (Unity cuts a label without a foldout at the label column).
            var labelRect = new Rect(header.x, header.y, Mathf.Max(0f, button.x - header.x - 2f), header.height);
            if (property.hasVisibleChildren) {
                // The foldout draws only the arrow, as its own label is cut at the label column or runs
                // under the button; the name is a plain label like a part without settings.
                property.isExpanded = EditorGUI.Foldout(labelRect, property.isExpanded, GUIContent.none, true);
                EditorGUI.LabelField(labelRect, label);
                if (property.isExpanded) DrawFields(position, header, property);
            } else {
                EditorGUI.LabelField(labelRect, label);
            }
            EditorGUI.EndProperty();
        }

        /// <summary>The picked type's own fields, below the header and indented, as Unity lays them out.</summary>
        static void DrawFields(Rect position, Rect header, SerializedProperty property) {
            SerializedProperty end = property.GetEndProperty();
            SerializedProperty field = property.Copy();
            float y = header.yMax + EditorGUIUtility.standardVerticalSpacing;
            EditorGUI.indentLevel++;
            for (bool enter = true; field.NextVisible(enter) && !SerializedProperty.EqualContents(field, end); enter = false) {
                float height = EditorGUI.GetPropertyHeight(field, includeChildren: true);
                EditorGUI.PropertyField(new Rect(position.x, y, position.width, height), field, includeChildren: true);
                y += height + EditorGUIUtility.standardVerticalSpacing;
            }
            EditorGUI.indentLevel--;
        }

        static bool IsListElement(SerializedProperty property) => property.propertyPath.EndsWith("]");

        /// <summary>
        /// A list element's label. A save part keeps its whole menu name, "Interactable/Description",
        /// as the Saveable's parts each save from a different component; an interaction part shows
        /// the last part, as its fields name the target.
        /// </summary>
        static string ElementName(Type type) {
            var savePart = type.GetCustomAttribute<SavePartAttribute>();
            return savePart != null ? savePart.MenuName : ShortName(type);
        }

        /// <summary>The last part of the menu name: "Feedback/Show message" to "Show message".</summary>
        static string ShortName(Type type) {
            string name = DisplayName(type);
            int slash = name.LastIndexOf('/');
            return slash >= 0 ? name.Substring(slash + 1) : name;
        }

        static void ShowMenu(SerializedProperty property) {
            Type baseType = FieldType(property);
            var menu = new GenericMenu();
            SerializedObject serializedObject = property.serializedObject;
            string path = property.propertyPath;

            menu.AddItem(new GUIContent("None"), property.managedReferenceValue == null, () => Assign(serializedObject, path, null));
            menu.AddSeparator("");
            foreach (Type type in Candidates(baseType)) {
                Type picked = type;
                bool selected = property.managedReferenceValue?.GetType() == type;
                menu.AddItem(new GUIContent(DisplayName(type)), selected, () => Assign(serializedObject, path, picked));
            }
            menu.ShowAsContext();
        }

        static void Assign(SerializedObject serializedObject, string path, Type type) {
            serializedObject.Update();
            SerializedProperty property = serializedObject.FindProperty(path);
            property.managedReferenceValue = type == null ? null : Activator.CreateInstance(type);
            property.isExpanded = true;
            serializedObject.ApplyModifiedProperties();
        }

        static IEnumerable<Type> Candidates(Type baseType) {
            if (baseType == null) return Array.Empty<Type>();
            if (!s_candidates.TryGetValue(baseType, out Type[] types)) {
                types = TypeCache.GetTypesDerivedFrom(baseType)
                    .Where(t => !t.IsAbstract && !t.IsGenericType && !typeof(UnityEngine.Object).IsAssignableFrom(t)
                        && t.IsDefined(typeof(SerializableAttribute), false) && t.GetConstructor(Type.EmptyTypes) != null)
                    .OrderBy(DisplayName)
                    .ToArray();
                s_candidates[baseType] = types;
            }
            return types;
        }

        static string DisplayName(Type type) {
            var part = type.GetCustomAttribute<InteractionPartAttribute>();
            if (part != null) return part.MenuName;
            var savePart = type.GetCustomAttribute<SavePartAttribute>();
            return savePart != null ? savePart.MenuName : ObjectNames.NicifyVariableName(type.Name);
        }

        /// <summary>The declared type of the field (or list element), from Unity's "Assembly Full.Type.Name".</summary>
        static Type FieldType(SerializedProperty property) {
            string[] parts = property.managedReferenceFieldTypename.Split(' ');
            return parts.Length == 2 ? Type.GetType($"{parts[1]}, {parts[0]}") : null;
        }
    }
}
