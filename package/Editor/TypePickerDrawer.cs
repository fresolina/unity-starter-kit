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

            EditorGUI.BeginProperty(position, label, property);
            var header = new Rect(position.x, position.y, position.width, EditorGUIUtility.singleLineHeight);
            var button = new Rect(header.x + EditorGUIUtility.labelWidth + 2f, header.y,
                header.width - EditorGUIUtility.labelWidth - 2f, header.height);

            string current = property.managedReferenceValue == null
                ? "None (pick a type)"
                : DisplayName(property.managedReferenceValue.GetType());
            if (EditorGUI.DropdownButton(button, new GUIContent(current), FocusType.Keyboard)) {
                ShowMenu(property);
            }

            // The default drawing gives the foldout and the picked type's own fields.
            EditorGUI.PropertyField(position, property, label, includeChildren: true);
            EditorGUI.EndProperty();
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
            return part != null ? part.MenuName : ObjectNames.NicifyVariableName(type.Name);
        }

        /// <summary>The declared type of the field (or list element), from Unity's "Assembly Full.Type.Name".</summary>
        static Type FieldType(SerializedProperty property) {
            string[] parts = property.managedReferenceFieldTypename.Split(' ');
            return parts.Length == 2 ? Type.GetType($"{parts[1]}, {parts[0]}") : null;
        }
    }
}
