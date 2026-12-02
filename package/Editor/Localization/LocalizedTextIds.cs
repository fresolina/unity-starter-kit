using System.Text;
using UnityEditor;
using UnityEngine;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// Makes the ids of <see cref="LocalizedText"/>s: short and readable from where the text is,
    /// "goran.thanks.k3f9", the object's name, the field's, and four random letters so two texts
    /// never share one. They name voice files too, so they keep to lowercase ASCII.
    /// </summary>
    public static class LocalizedTextIds {
        const string Letters = "abcdefghijkmnpqrstuvwxyz23456789";

        /// <summary>A new id for the text at <paramref name="property"/>.</summary>
        public static string Create(SerializedProperty property) {
            Object target = property != null ? property.serializedObject.targetObject : null;
            string owner = target is Component component ? component.gameObject.name : target != null ? target.name : "text";
            return Create(owner, property != null ? FieldName(property.propertyPath) : "text");
        }

        public static string Create(string owner, string field) {
            var id = new StringBuilder();
            AppendSlug(id, owner, 16);
            id.Append('.');
            AppendSlug(id, field, 16);
            id.Append('.');
            for (int i = 0; i < 4; i++) id.Append(Letters[Random.Range(0, Letters.Length)]);
            return id.ToString();
        }

        /// <summary>The last named field on the path: "_arrival.Yell" to "Yell", "_questions.Array.data[2].Answer" to "Answer".</summary>
        internal static string FieldName(string path) {
            string[] parts = path.Split('.');
            for (int i = parts.Length - 1; i >= 0; i--) {
                string part = parts[i];
                if (part == "Array" || part.StartsWith("data[") || part == "_text" || part == "_id") continue;
                return part;
            }
            return "text";
        }

        /// <summary>Lowercase ASCII letters and digits; å, ä, ö and the like lose their marks, other characters end a word.</summary>
        public static void AppendSlug(StringBuilder into, string text, int maxLength) {
            int start = into.Length;
            bool dash = false;
            foreach (char raw in (text ?? string.Empty).Normalize(NormalizationForm.FormD)) {
                if (into.Length - start >= maxLength) break;
                char c = char.ToLowerInvariant(raw);
                if (c is >= 'a' and <= 'z' or >= '0' and <= '9') {
                    if (dash && into.Length > start) into.Append('-');
                    dash = false;
                    into.Append(c);
                } else if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark) {
                    dash = true;
                }
            }
            if (into.Length == start) into.Append('x');
        }
    }
}
