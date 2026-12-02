using System;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// Short lines of text for the player: thoughts ("I need something to light it with"), hints,
    /// subtitles. The <see cref="PlayerHud"/> shows them in every mode; anything else can listen too,
    /// for example to play a voice line.
    /// </summary>
    public static class PlayerMessages {
        public readonly struct Message {
            public Message(string text, float duration, string tag) {
                Text = text;
                Duration = duration;
                Tag = tag;
            }

            public string Text { get; }
            /// <summary>Seconds on screen.</summary>
            public float Duration { get; }
            /// <summary>Optional kind of message, such as "Thinking", for styling or audio.</summary>
            public string Tag { get; }
        }

        public static event Action<Message> Shown;
        public static event Action Cleared;

        /// <summary>
        /// Shows <paramref name="text"/> for <paramref name="duration"/> seconds. Showing the same text
        /// again keeps its card up longer instead of stacking a copy. On the HUD, the
        /// <paramref name="tag"/> becomes a style class: "Thinking" adds <c>lsk-hud__message--thinking</c>.
        /// </summary>
        public static void Show(string text, float duration = 3f, string tag = null) {
            if (string.IsNullOrEmpty(text)) return;
            // A code string ("Good night.") is translated by its English; translated text is left as it is.
            text = Localization.Tr(text);
            Shown?.Invoke(new Message(text, duration, tag));
        }

        public static void Clear() => Cleared?.Invoke();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() {
            Shown = null;
            Cleared = null;
        }
    }
}
