using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Lotec.StarterKit.Editor {
    /// <summary>
    /// Draws a <c>[SerializeReference, TypePicker]</c> field with a button that lists every concrete
    /// type assignable to it, so conditions and actions can be added without code.
    /// </summary>
    [CustomPropertyDrawer(typeof(TypePickerAttribute))]
    public class TypePickerDrawer : PropertyDrawer {
        static readonly Dictionary<Type, Type[]> s_candidates = new();

        public override VisualElement CreatePropertyGUI(SerializedProperty property) {
            if (property.propertyType != SerializedPropertyType.ManagedReference) {
                return new HelpBox($"{preferredLabel}: TypePicker needs [SerializeReference].", HelpBoxMessageType.Error);
            }

            var root = new VisualElement();
            string typeName = property.managedReferenceFullTypename;
            Build(root, property);
            // Picking a type (or undoing one) gives the field other settings, so the tree is rebuilt;
            // a change to one of those settings keeps it.
            root.TrackPropertyValue(property, changed => {
                if (changed.managedReferenceFullTypename == typeName) return;
                typeName = changed.managedReferenceFullTypename;
                Build(root, changed);
                root.Bind(changed.serializedObject);
            });
            return root;
        }

        void Build(VisualElement root, SerializedProperty property) {
            root.Clear();
            property = property.Copy();
            object value = property.managedReferenceValue;
            bool listElement = IsListElement(property);

            // The type button lies over the right of the header row, so the label and foldout keep
            // the whole row and the button takes the clicks on its part of it.
            TypeButton button;
            string label;
            if (listElement) {
                // Unity would label the element with its first string field (a whole message for Show
                // message). Label it with the part instead, and keep the type button small at the right.
                label = value == null ? "None" : ElementName(value.GetType());
                button = new TypeButton(null, value == null ? "Pick type" : "") {
                    tooltip = "Change the type",
                };
                button.style.width = value == null ? 80f : 22f;
                button.InputElement.style.minWidth = 0f;
                button.style.right = 0f;
            } else {
                label = preferredLabel;
                // A blank label keeps the button in the value column, aligned with the fields below;
                // the real label is the header's, under the blank one.
                button = new TypeButton(" ", value == null ? "None (pick a type)" : DisplayName(value.GetType()));
                button.style.left = 0f;
                button.style.right = 0f;
                button.pickingMode = PickingMode.Ignore;
                button.labelElement.pickingMode = PickingMode.Ignore;
            }
            button.style.position = Position.Absolute;
            button.style.top = 0f;
            button.Clicked += () => ShowMenu(property, button);

            if (property.hasVisibleChildren) {
                var foldout = new Foldout { text = label, value = property.isExpanded };
                // The fields' own foldouts send their changes up through this one.
                foldout.RegisterValueChangedCallback(evt => {
                    if (evt.target == foldout) property.isExpanded = evt.newValue;
                });
                if (listElement) foldout.Q<Toggle>().style.marginRight = button.style.width.value.value + 2f;
                AddFields(foldout, property);
                root.Add(foldout);
            } else {
                // A field row, so a part without settings is as tall as one with them.
                var header = new VisualElement();
                header.AddToClassList(BaseField<string>.ussClassName);
                var text = new Label(label) { style = { textOverflow = TextOverflow.Ellipsis } };
                text.AddToClassList(BaseField<string>.labelUssClassName);
                header.Add(text);
                if (listElement) header.style.marginRight = button.style.width.value.value + 2f;
                root.Add(header);
            }
            root.Add(button);
        }

        /// <summary>The picked type's own fields, in the foldout.</summary>
        static void AddFields(Foldout foldout, SerializedProperty property) {
            SerializedProperty end = property.GetEndProperty();
            SerializedProperty field = property.Copy();
            for (bool enter = true; field.NextVisible(enter) && !SerializedProperty.EqualContents(field, end); enter = false) {
                foldout.Add(new PropertyField(field.Copy()));
            }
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

        static void ShowMenu(SerializedProperty property, TypeButton button) {
            Type baseType = FieldType(property);
            var menu = new GenericMenu();
            SerializedObject serializedObject = property.serializedObject;
            string path = property.propertyPath;
            Type current = property.managedReferenceValue?.GetType();

            menu.AddItem(new GUIContent("None"), current == null, () => Assign(serializedObject, path, null));
            menu.AddSeparator("");
            foreach (Type type in Candidates(baseType)) {
                Type picked = type;
                menu.AddItem(new GUIContent(DisplayName(type)), current == type, () => Assign(serializedObject, path, picked));
            }
            menu.DropDown(button.InputElement.worldBound);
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

        /// <summary>
        /// A dropdown button styled like Unity's popup fields, with an optional label aligned like the
        /// Inspector's other fields. It opens our own menu, as a popup field's menu is flat.
        /// </summary>
        class TypeButton : BaseField<string> {
            public event Action Clicked;
            public VisualElement InputElement { get; }

            public TypeButton(string label, string text) : this(label, text, new VisualElement()) { }

            TypeButton(string label, string text, VisualElement input) : base(label, input) {
                InputElement = input;
                AddToClassList(BasePopupField<string, string>.ussClassName);
                AddToClassList(alignedFieldUssClassName);
                labelElement.AddToClassList(BasePopupField<string, string>.labelUssClassName);
                input.AddToClassList(BasePopupField<string, string>.inputUssClassName);

                var textElement = new TextElement { text = text, pickingMode = PickingMode.Ignore };
                textElement.AddToClassList(BasePopupField<string, string>.textUssClassName);
                input.Add(textElement);
                var arrow = new VisualElement { pickingMode = PickingMode.Ignore };
                arrow.AddToClassList(BasePopupField<string, string>.arrowUssClassName);
                input.Add(arrow);

                input.focusable = true;
                input.RegisterCallback<PointerDownEvent>(evt => {
                    if (evt.button != 0) return;
                    Clicked?.Invoke();
                    evt.StopPropagation();
                });
                input.RegisterCallback<NavigationSubmitEvent>(evt => {
                    Clicked?.Invoke();
                    evt.StopPropagation();
                });
            }
        }
    }
}
