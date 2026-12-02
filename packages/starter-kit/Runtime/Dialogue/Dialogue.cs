using System;
using System.Collections;
using System.Collections.Generic;

namespace Acurati.StarterKit {
    /// <summary>
    /// Speaks lines from code: <c>yield return Dialogue.Say(line);</c> in a cutscene. Goes through the
    /// scene's <see cref="DialogueRunner"/>, made on first use.
    /// </summary>
    public static class Dialogue {
        /// <summary>
        /// Speaks <paramref name="line"/> and waits until it has been heard or read, or skipped. A line
        /// without a speaker is said by <paramref name="actor"/>. An empty line is skipped.
        /// </summary>
        public static IEnumerator Say(SpokenLine line, DialogueActor actor = null) => DialogueRunner.Instance.Say(line, actor);

        /// <summary>Speaks <paramref name="line"/> without waiting for it; the next line cuts it off.</summary>
        public static void Bark(SpokenLine line, DialogueActor actor = null) => DialogueRunner.Instance.Bark(line, actor);

        /// <summary>
        /// Shows <paramref name="options"/> and waits until the player picks one; <paramref name="chosen"/>
        /// gets its index.
        /// </summary>
        public static IEnumerator Choose(IReadOnlyList<LocalizedText> options, Action<int> chosen) =>
            DialogueRunner.Instance.Choose(() => {
                var views = new List<DialogueChoiceView>(options.Count);
                foreach (LocalizedText option in options) views.Add(new DialogueChoiceView(SpeechTags.Strip(option?.Text), false));
                return views;
            }, chosen);

        /// <summary>Whether a line is being spoken or the player is choosing.</summary>
        public static bool IsBusy => DialogueRunner.Instance.IsSpeaking || DialogueRunner.Instance.IsChoosing;
    }
}
