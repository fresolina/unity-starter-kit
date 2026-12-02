using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// One language's translations: for each text's key, the English it was translated from and the
    /// translation. Kept as a CSV file, which a spreadsheet or any text editor opens: a header row
    /// <c>key,en,sv</c> whose third column names the language, then a row per text. List the file in
    /// a <see cref="LocalizationSettings"/>. Fill it from the Dialogue window (Window > Acurati Starter
    /// Kit > Dialogue) by importing a translator's CSV, or edit the file itself.
    /// </summary>
    public class StringTable {
        public class Entry {
            /// <summary>The text's id, or its English text when it has none.</summary>
            public string Key;
            /// <summary>The English this was translated from. When the English changes, the translation is outdated and English is shown instead.</summary>
            public string Source;
            public string Text;

            public Entry() { }

            public Entry(string key, string source, string text) {
                Key = key;
                Source = source;
                Text = text;
            }
        }

        const string KeyColumn = "key";

        // Parsed once per file; cleared when a table file changes (Localization.NotifyTablesChanged).
        static readonly Dictionary<TextAsset, StringTable> s_parsed = new();

        readonly List<Entry> _entries = new();
        readonly Dictionary<string, Entry> _byKey = new();

        public StringTable(string language) => Language = language;

        /// <summary>The language code, such as sv or zh-Hans, as in the Localization Settings.</summary>
        public string Language { get; set; }

        public IReadOnlyList<Entry> Entries => _entries;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_parsed.Clear();

        /// <summary>The table in <paramref name="file"/>, read once and kept until a table file changes.</summary>
        public static StringTable Of(TextAsset file) {
            if (file == null) return null;
            if (!s_parsed.TryGetValue(file, out StringTable table)) {
                table = Parse(file.text, file.name);
                s_parsed[file] = table;
            }
            return table;
        }

        internal static void ClearCache() => s_parsed.Clear();

        /// <summary>
        /// Reads a table from CSV text: a header naming the columns <c>key</c>, <c>en</c> and the
        /// language, then a row per text. <paramref name="name"/> is only for the warnings.
        /// </summary>
        public static StringTable Parse(string csv, string name = "table") {
            List<List<string>> rows = Csv.Read(csv);
            if (rows.Count == 0) {
                Debug.LogWarning($"[Localization] The string table {name} is empty; it needs a header row such as key,en,sv.");
                return new StringTable(null);
            }
            List<string> header = rows[0];
            int keyColumn = -1, sourceColumn = -1, textColumn = -1;
            for (int c = 0; c < header.Count; c++) {
                string column = header[c].Trim();
                if (column.Length == 0) continue;
                if (column.Equals(KeyColumn, StringComparison.OrdinalIgnoreCase)) keyColumn = c;
                else if (Localization.IsSource(column)) sourceColumn = c;
                else if (textColumn < 0) textColumn = c;
            }
            if (keyColumn < 0 || textColumn < 0) {
                Debug.LogWarning($"[Localization] The string table {name} needs a header row with a key column and a language column, such as key,en,sv.");
                return new StringTable(null);
            }
            var table = new StringTable(header[textColumn].Trim());
            for (int r = 1; r < rows.Count; r++) {
                List<string> row = rows[r];
                string key = Cell(row, keyColumn);
                if (string.IsNullOrEmpty(key)) continue;
                table.Set(key, Cell(row, sourceColumn), Cell(row, textColumn));
            }
            return table;
        }

        /// <summary>The table as CSV, sorted by key so it diffs well, with a header naming its language.</summary>
        public string ToCsv() {
            Sort();
            var rows = new List<IReadOnlyList<string>>(_entries.Count + 1) { new[] { KeyColumn, Localization.SourceLanguage, Language } };
            foreach (Entry entry in _entries) rows.Add(new[] { entry.Key, entry.Source ?? "", entry.Text ?? "" });
            return Csv.Write(rows);
        }

        static string Cell(List<string> row, int column) => column >= 0 && column < row.Count ? row[column] : null;

        public bool TryGet(string key, out Entry entry) {
            entry = null;
            return !string.IsNullOrEmpty(key) && _byKey.TryGetValue(key, out entry);
        }

        /// <summary>Adds or replaces the translation of <paramref name="key"/>, made from <paramref name="source"/>.</summary>
        public void Set(string key, string source, string text) {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("A translation needs a key.", nameof(key));
            if (TryGet(key, out Entry entry)) {
                entry.Source = source;
                entry.Text = text;
            } else {
                entry = new Entry(key, source, text);
                _entries.Add(entry);
                _byKey[key] = entry;
            }
        }

        public bool Remove(string key) {
            if (!TryGet(key, out Entry entry)) return false;
            _entries.Remove(entry);
            _byKey.Remove(key);
            return true;
        }

        /// <summary>Sorts the entries by key.</summary>
        public void Sort() => _entries.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
    }
}
