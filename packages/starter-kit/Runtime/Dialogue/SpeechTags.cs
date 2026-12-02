using System.Text;

namespace Acurati.StarterKit {
    /// <summary>
    /// Directions for a voice inside a line: <c>[laughs]</c>, <c>[whispers]</c>, <c>[sighs]</c>. They
    /// stay in the text, so a text-to-speech generator reads them, and are left out wherever the text
    /// is shown. Write <c>\[</c> and <c>\]</c> for brackets that should be shown. A <c>[</c> with no
    /// <c>]</c> later on the same line is shown as it is.
    /// </summary>
    public static class SpeechTags {
        /// <summary>
        /// <paramref name="text"/> as it is shown: without its tags, with the spaces a tag leaves
        /// behind closed up, and with escaped brackets as plain brackets. Call it once per text, since
        /// a shown bracket would read as a tag again.
        /// </summary>
        public static string Strip(string text) {
            if (string.IsNullOrEmpty(text) || (text.IndexOf('[') < 0 && text.IndexOf('\\') < 0)) return text;
            var shown = new StringBuilder(text.Length);
            bool afterTag = false;
            for (int i = 0; i < text.Length; i++) {
                char c = text[i];
                if (c == '\\' && i + 1 < text.Length && text[i + 1] is '[' or ']') {
                    shown.Append(text[++i]);
                    afterTag = false;
                } else if (c == '[' && TagEnd(text, i) is int end and >= 0) {
                    i = end;
                    afterTag = true;
                } else if (afterTag && IsSpace(c) && (shown.Length == 0 || IsSpace(shown[shown.Length - 1]))) {
                    // The space after a tag, when there is already one before it or the line starts here.
                } else {
                    if (afterTag && (IsClosing(c) || c is '\n' or '\r')) TrimEndSpaces(shown);
                    shown.Append(c);
                    afterTag = false;
                }
            }
            if (afterTag) TrimEndSpaces(shown);
            return shown.ToString();
        }

        /// <summary>The index of the <c>]</c> closing the tag that opens at <paramref name="start"/>, or -1.</summary>
        static int TagEnd(string text, int start) {
            for (int i = start + 1; i < text.Length; i++) {
                if (text[i] == ']') return i;
                if (text[i] is '\n' or '\r' or '[') return -1;
            }
            return -1;
        }

        static bool IsSpace(char c) => c is ' ' or '\t';

        // Punctuation that hugs the word before it: "Ha [laughs]!" is shown as "Ha!". A line break
        // after a tag takes the space before the tag with it too.
        static bool IsClosing(char c) => c is '.' or ',' or '!' or '?' or ';' or ':' or '…' or '。' or '，' or '！' or '？';

        static void TrimEndSpaces(StringBuilder text) {
            while (text.Length > 0 && IsSpace(text[text.Length - 1])) text.Length--;
        }
    }
}
