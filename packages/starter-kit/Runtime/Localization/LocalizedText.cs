using System;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// A text the player sees, written in English and shown in the player's language: a line, a
    /// name, a hint. Put one where a <c>string</c> would go and read <see cref="Text"/>.
    /// <para>
    /// Translations are looked up by <see cref="Key"/>: the id when there is one (the Inspector gives
    /// every text it edits one), otherwise the English text itself, which is how code strings such as
    /// <c>new LocalizedText("Talk to {0}")</c> are translated. The id never changes when the text is
    /// edited, so translations and voice files stay attached to the line; a translation made from
    /// different English counts as outdated (<see cref="Localization.GetState"/>).
    /// </para>
    /// </summary>
    [Serializable]
    public class LocalizedText : IEquatable<LocalizedText> {
        [SerializeField] string _id;
        [SerializeField, TextArea] string _text;

        public LocalizedText() { }

        /// <summary>A text with no id, translated by its English text.</summary>
        public LocalizedText(string text) => _text = text;

        public LocalizedText(string id, string text) {
            _id = id;
            _text = text;
        }

        /// <summary>The id translations and voice are filed under. Empty: the English text is the key.</summary>
        public string Id {
            get => _id;
            set => _id = value;
        }

        /// <summary>The English text.</summary>
        public string Source {
            get => _text;
            set => _text = value;
        }

        /// <summary>What translations are looked up by: the id, or the English text when there is no id.</summary>
        public string Key => string.IsNullOrEmpty(_id) ? _text : _id;

        /// <summary>Whether there is no text at all.</summary>
        public bool IsEmpty => string.IsNullOrEmpty(_text);

        /// <summary>The text in the current language, or English when it has no translation there.</summary>
        public string Text => Localization.Get(_id, _text);

        /// <summary>The text in <paramref name="language"/>, or English when it has no translation there.</summary>
        public string In(string language) => Localization.Get(_id, _text, language);

        /// <summary><see cref="Text"/> with <c>{0}</c>, <c>{1}</c>... filled in, as <see cref="string.Format(string, object[])"/>.</summary>
        public string Format(params object[] args) => Localization.Format(Text, args);

        public override string ToString() => Text;

        public bool Equals(LocalizedText other) => other != null && (_id ?? "") == (other._id ?? "") && (_text ?? "") == (other._text ?? "");
        public override bool Equals(object obj) => Equals(obj as LocalizedText);
        public override int GetHashCode() => HashCode.Combine(_id ?? "", _text ?? "");

        /// <summary>
        /// Moves a string field's value into a text that replaces it, for a field that was a
        /// <c>string</c> before. Call from <c>OnAfterDeserialize</c> with the old field, kept hidden;
        /// it is cleared, so the next save writes only the new field.
        /// </summary>
        public static void Upgrade(ref string legacy, ref LocalizedText text) {
            if (string.IsNullOrEmpty(legacy)) return;
            // An old string only survives in a file saved before the change, where the text holds nothing
            // saved, only its default ("Use"), so the string wins.
            text = new LocalizedText(legacy);
            legacy = null;
        }
    }

    /// <summary>
    /// Gives a <see cref="LocalizedText"/> field a taller text box in the Inspector, as
    /// <c>[TextArea]</c> does for a string. Not <c>[TextArea]</c> itself: Unity then draws the field
    /// with its own string-only drawer, which shows "Use TextAreaDrawer with a string." instead.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class LongTextAttribute : Attribute { }
}
