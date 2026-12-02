using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>A line as a view shows it: who, in which colour, and what, in the current language.</summary>
    public readonly struct DialogueLineView {
        public DialogueLineView(Speaker speaker, string speakerName, Color nameColor, string text, bool waits, bool subtitled) {
            Speaker = speaker;
            SpeakerName = speakerName;
            NameColor = nameColor;
            Text = text;
            Waits = waits;
            Subtitled = subtitled;
        }

        /// <summary>Who speaks; null for a line with no speaker.</summary>
        public Speaker Speaker { get; }
        public string SpeakerName { get; }
        public Color NameColor { get; }
        public Sprite Portrait => Speaker != null ? Speaker.Portrait : null;
        public string Text { get; }
        /// <summary>Whether the game waits for the line: show that the player can skip on.</summary>
        public bool Waits { get; }
        /// <summary>Whether to show the text. Off for a voiced line while the player has subtitles off.</summary>
        public bool Subtitled { get; }
    }

    /// <summary>An option as a view shows it.</summary>
    public readonly struct DialogueChoiceView {
        public DialogueChoiceView(string text, bool dimmed) {
            Text = text;
            Dimmed = dimmed;
        }

        public string Text { get; }
        /// <summary>Chosen before: shown fainter, still pickable.</summary>
        public bool Dimmed { get; }
    }

    /// <summary>
    /// What draws dialogue: the subtitle and the choices. The kit's is <see cref="DialogueView"/>; a
    /// game draws its own (speech bubbles over heads) by putting a component implementing this on
    /// the <see cref="DialogueRunner"/>'s object.
    /// </summary>
    public interface IDialogueView {
        void ShowLine(in DialogueLineView line);
        void HideLine();
        /// <summary>Shows the options; the view calls <paramref name="pick"/> with the index the player taps or clicks.</summary>
        void ShowChoices(IReadOnlyList<DialogueChoiceView> choices, Action<int> pick);
        void HideChoices();
    }
}
