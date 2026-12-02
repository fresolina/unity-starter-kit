using System.Collections.Generic;
using System.Text;

namespace Acurati.StarterKit {
    /// <summary>
    /// Comma-separated values as spreadsheets write them (RFC 4180): a field with a comma, a quote or
    /// a line break is quoted, and a quote inside one is doubled. For the translation tables a
    /// translator edits in a spreadsheet.
    /// </summary>
    public static class Csv {
        /// <summary>The rows of <paramref name="text"/>, each a list of fields. A byte order mark and blank lines are skipped.</summary>
        public static List<List<string>> Read(string text) {
            var rows = new List<List<string>>();
            if (string.IsNullOrEmpty(text)) return rows;
            var row = new List<string>();
            var field = new StringBuilder();
            bool quoted = false;
            bool fieldStarted = false;
            int i = text[0] == '﻿' ? 1 : 0;
            for (; i < text.Length; i++) {
                char c = text[i];
                if (quoted) {
                    if (c == '"') {
                        if (i + 1 < text.Length && text[i + 1] == '"') {
                            field.Append('"');
                            i++;
                        } else {
                            quoted = false;
                        }
                    } else {
                        field.Append(c);
                    }
                    continue;
                }
                switch (c) {
                    case '"' when field.Length == 0:
                        quoted = true;
                        fieldStarted = true;
                        break;
                    case ',':
                        row.Add(field.ToString());
                        field.Clear();
                        fieldStarted = true;
                        break;
                    case '\r':
                        break;
                    case '\n':
                        EndRow();
                        break;
                    default:
                        field.Append(c);
                        fieldStarted = true;
                        break;
                }
            }
            EndRow();
            return rows;

            void EndRow() {
                if (fieldStarted || field.Length > 0 || row.Count > 0) {
                    row.Add(field.ToString());
                    rows.Add(row);
                }
                row = new List<string>();
                field.Clear();
                fieldStarted = false;
            }
        }

        /// <summary><paramref name="rows"/> as CSV text, lines ending in CRLF as spreadsheets expect.</summary>
        public static string Write(IEnumerable<IReadOnlyList<string>> rows) {
            var builder = new StringBuilder();
            foreach (IReadOnlyList<string> row in rows) {
                for (int i = 0; i < row.Count; i++) {
                    if (i > 0) builder.Append(',');
                    AppendField(builder, row[i]);
                }
                builder.Append("\r\n");
            }
            return builder.ToString();
        }

        static void AppendField(StringBuilder builder, string value) {
            value ??= string.Empty;
            bool quote = value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 || value.StartsWith(" ") || value.EndsWith(" ");
            if (!quote) {
                builder.Append(value);
                return;
            }
            builder.Append('"').Append(value.Replace("\"", "\"\"")).Append('"');
        }
    }
}
