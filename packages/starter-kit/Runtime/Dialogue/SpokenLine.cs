using System;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// A line someone says: who, what, and how. Put one where a cutscene or an action needs a line
    /// and play it with <see cref="Dialogue.Say"/>; its voice is found by its text's key in the voice
    /// language's <see cref="VoiceBank"/>s.
    /// </summary>
    [Serializable]
    public class SpokenLine {
        [SerializeField, Tooltip("Who says it. Empty: whoever plays the line, such as the character a conversation is on.")]
        Speaker _speaker;
        [SerializeField, LongText] LocalizedText _text = new();
        [SerializeField, Tooltip("Handed to the speaker's talk animation: Yell, Wave, Pain. Empty: plain talking.")]
        string _gesture;

        public SpokenLine() { }

        public SpokenLine(Speaker speaker, LocalizedText text, string gesture = null) {
            _speaker = speaker;
            _text = text ?? new LocalizedText();
            _gesture = gesture;
        }

        /// <summary>A line with no id, translated by its English text.</summary>
        public SpokenLine(Speaker speaker, string text, string gesture = null) : this(speaker, new LocalizedText(text), gesture) { }

        public Speaker Speaker {
            get => _speaker;
            set => _speaker = value;
        }

        public LocalizedText Text {
            get => _text;
            set => _text = value ?? new LocalizedText();
        }

        public string Gesture {
            get => _gesture;
            set => _gesture = value;
        }

        /// <summary>Whether there is nothing to say.</summary>
        public bool IsEmpty => _text == null || _text.IsEmpty;

        public override string ToString() => _speaker != null ? $"{_speaker.Name}: {_text}" : _text?.ToString();
    }
}
