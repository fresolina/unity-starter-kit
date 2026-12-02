using System.Text;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// A <see cref="LocalizedText"/> in the Inspector: the English text, as a plain text field, and
    /// under it the text's id and how far each language is translated. The first edit of a text
    /// without an id gives it one, so translations and voice stay attached when it is edited later.
    /// So does the first edit of a text a prefab instance or variant inherits with its id: it then
    /// says something else than the prefab, in its own words and its own speaker's voice.
    /// </summary>
    [CustomPropertyDrawer(typeof(LocalizedText))]
    public class LocalizedTextDrawer : PropertyDrawer {
        const string StyleClass = "lsk-localized-text";

        public override VisualElement CreatePropertyGUI(SerializedProperty property) {
            SerializedProperty text = property.FindPropertyRelative("_text");
            SerializedProperty id = property.FindPropertyRelative("_id");
            bool multiline = fieldInfo != null && fieldInfo.IsDefined(typeof(LongTextAttribute), true);

            var root = new VisualElement();
            root.AddToClassList(StyleClass);
            var field = new TextField(preferredLabel) {
                bindingPath = text.propertyPath,
                multiline = true,
                tooltip = (fieldInfo != null ? (TooltipAttribute)System.Attribute.GetCustomAttribute(fieldInfo, typeof(TooltipAttribute)) : null)?.tooltip,
            };
            field.AddToClassList(TextField.alignedFieldUssClassName);
            field.style.whiteSpace = WhiteSpace.Normal;
            if (multiline) field.Q(TextField.textInputUssName).style.minHeight = 36f;
            root.Add(field);

            var status = new Label { pickingMode = PickingMode.Position };
            status.style.fontSize = 10f;
            status.style.color = new Color(0.6f, 0.6f, 0.6f);
            status.style.marginLeft = 3f;
            status.style.whiteSpace = WhiteSpace.Normal;
            var statusRow = new VisualElement();
            statusRow.AddToClassList(BaseField<string>.alignedFieldUssClassName);
            statusRow.style.flexDirection = FlexDirection.Row;
            var spacer = new VisualElement();
            spacer.AddToClassList(BaseField<string>.labelUssClassName);
            spacer.AddToClassList(BaseField<string>.ussClassName + "__label");
            spacer.style.minWidth = 0f;
            statusRow.Add(spacer);
            statusRow.Add(status);
            root.Add(statusRow);

            SerializedObject serializedObject = property.serializedObject;
            string idPath = id.propertyPath;
            string textPath = text.propertyPath;
            void Refresh() {
                SerializedProperty idNow = serializedObject.FindProperty(idPath);
                SerializedProperty textNow = serializedObject.FindProperty(textPath);
                if (idNow == null || textNow == null) return;
                (status.text, status.tooltip) = Describe(idNow.stringValue, textNow.stringValue);
                spacer.style.display = field.labelElement.style.display;
            }

            field.RegisterValueChangedCallback(e => {
                // The binding fills the field too, whenever the Inspector shows it and on undo; only
                // typing in it is an edit. Without this, merely looking at a prefab variant gave
                // every text it inherits a new id.
                if (string.IsNullOrEmpty(e.newValue) || !IsTypedIn(field)) return;
                serializedObject.Update();
                SerializedProperty idNow = serializedObject.FindProperty(idPath);
                if (idNow != null && NeedsOwnId(idNow)) {
                    idNow.stringValue = LocalizedTextIds.Create(serializedObject.FindProperty(property.propertyPath));
                    serializedObject.ApplyModifiedProperties();
                }
            });
            root.TrackPropertyValue(property, _ => Refresh());
            root.RegisterCallback<AttachToPanelEvent>(_ => {
                Refresh();
                Localization.Changed += Refresh;
            });
            root.RegisterCallback<DetachFromPanelEvent>(_ => Localization.Changed -= Refresh);
            return root;
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label) {
            SerializedProperty text = property.FindPropertyRelative("_text");
            SerializedProperty id = property.FindPropertyRelative("_id");
            Rect line = new(position.x, position.y, position.width, position.height - EditorGUIUtility.singleLineHeight);
            EditorGUI.BeginChangeCheck();
            string value = EditorGUI.TextField(line, label, text.stringValue);
            if (EditorGUI.EndChangeCheck()) {
                text.stringValue = value;
                if (!string.IsNullOrEmpty(value) && NeedsOwnId(id)) id.stringValue = LocalizedTextIds.Create(property);
            }
            Rect statusLine = EditorGUI.IndentedRect(new Rect(position.x + EditorGUIUtility.labelWidth, line.yMax, position.width - EditorGUIUtility.labelWidth, EditorGUIUtility.singleLineHeight));
            (string status, string tip) = Describe(id.stringValue, text.stringValue);
            EditorGUI.LabelField(statusLine, new GUIContent(status, tip), EditorStyles.miniLabel);
        }

        /// <summary>Whether <paramref name="field"/>, or its text input inside it, has the keyboard focus.</summary>
        static bool IsTypedIn(TextField field) =>
            field.panel?.focusController?.focusedElement is VisualElement focused && (focused == field || field.Contains(focused));

        /// <summary>
        /// Whether a text just edited needs a new id: it has none, or it is in a prefab instance or
        /// variant and its id is the same as the prefab's. Edited there, it is no longer the prefab's
        /// text, so it gets a translation and a recording of its own instead of sharing the prefab's.
        /// An id of its own, set in the instance or variant before, is kept.
        /// </summary>
        internal static bool NeedsOwnId(SerializedProperty id) {
            if (string.IsNullOrEmpty(id.stringValue)) return true;
            Object target = id.serializedObject.targetObject;
            Object source = target != null ? PrefabUtility.GetCorrespondingObjectFromSource(target) : null;
            if (source == null) return false;
            // The prefab's own id at the same place; a text the prefab does not have shares nothing.
            SerializedProperty sourceId = new SerializedObject(source).FindProperty(id.propertyPath);
            return sourceId != null && sourceId.propertyType == SerializedPropertyType.String && sourceId.stringValue == id.stringValue;
        }

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label) => EditorGUIUtility.singleLineHeight * 2f + 2f;

        /// <summary>"id · sv ✓ · zh-Hans missing", and the translations as a tooltip.</summary>
        internal static (string status, string tooltip) Describe(string id, string source) {
            var status = new StringBuilder();
            var tip = new StringBuilder();
            status.Append(string.IsNullOrEmpty(id) ? "no id" : id);
            if (string.IsNullOrEmpty(source)) return (status.ToString(), null);
            foreach (LanguageInfo language in Localization.Languages) {
                if (Localization.IsSource(language.Code)) continue;
                TranslationState state = Localization.GetState(id, source, language.Code);
                status.Append("   ").Append(language.Code).Append(' ').Append(Mark(state));
                if (Localization.GetVoice(string.IsNullOrEmpty(id) ? source : id, language.Code) != null) status.Append(" ♪");
                string key = string.IsNullOrEmpty(id) ? source : id;
                if (Localization.TryGetEntry(key, language.Code, out StringTable.Entry entry) && !string.IsNullOrEmpty(entry.Text)) {
                    tip.Append(language.DisplayName).Append(state == TranslationState.Outdated ? " (outdated)" : "").Append(": ").AppendLine(entry.Text);
                }
            }
            if (Localization.GetVoice(string.IsNullOrEmpty(id) ? source : id, Localization.SourceLanguage) != null) status.Append("   en ♪");
            return (status.ToString(), tip.Length > 0 ? tip.ToString().TrimEnd() : "Not translated yet. Window > Acurati Starter Kit > Dialogue exports the texts for translation.");
        }

        static string Mark(TranslationState state) => state switch {
            TranslationState.Translated => "✓",
            TranslationState.Outdated => "outdated",
            _ => "missing",
        };
    }
}
