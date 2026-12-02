using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// Finds every <see cref="LocalizedText"/> in a project, and moves translations between string
    /// tables and the CSV a translator works in. The Dialogue window is built on it.
    /// </summary>
    public static class DialogueTexts {
        /// <summary>One text where it is used.</summary>
        public sealed class Usage {
            public string Id;
            public string Source;
            /// <summary>Whether it is said aloud: a spoken line, or an option the player says.</summary>
            public bool Spoken;
            /// <summary>The speaker's name in the current language.</summary>
            public string Speaker;
            /// <summary>The speaker's asset name, the same in every language.</summary>
            public string SpeakerId;
            public string Gesture;
            /// <summary>The asset or scene it is in.</summary>
            public string Path;
            /// <summary>The object in it, and the field: "Göran/Patient._questions[2].Answer".</summary>
            public string Where;
            public string PropertyPath;
            public GlobalObjectId Object;
            public string Key => string.IsNullOrEmpty(Id) ? Source : Id;
        }

        /// <summary>Which places to look in.</summary>
        [Flags]
        public enum Scope {
            Assets = 1,
            Packages = 2,
            BuildScenes = 4,
        }

        /// <summary>
        /// Every text in <paramref name="scope"/>: prefabs and assets (ScriptableObjects), and the
        /// scenes in the build, opened for a moment when they are not open. In the order they appear,
        /// so a line's neighbours are its context.
        /// </summary>
        public static List<Usage> Collect(Scope scope) {
            var found = new List<Usage>();
            var folders = new List<string>();
            if ((scope & Scope.Assets) != 0) folders.Add("Assets");
            if ((scope & Scope.Packages) != 0) {
                foreach (UnityEditor.PackageManager.PackageInfo package in UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages()) {
                    // Only packages a game edits: embedded and local ones, the kit among them.
                    if (package.source is UnityEditor.PackageManager.PackageSource.Embedded or UnityEditor.PackageManager.PackageSource.Local) {
                        folders.Add(package.assetPath);
                    }
                }
            }
            if (folders.Count > 0) {
                string[] guids = AssetDatabase.FindAssets("t:Prefab t:ScriptableObject", folders.ToArray());
                foreach (string path in guids.Select(AssetDatabase.GUIDToAssetPath).Distinct().OrderBy(p => p, StringComparer.Ordinal)) {
                    if (path.EndsWith(".unity")) continue;
                    foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path)) {
                        if (asset is Component or ScriptableObject && asset is not LocalizationSettings) {
                            Scan(asset, path, found);
                        }
                    }
                }
            }
            if ((scope & Scope.BuildScenes) != 0) {
                foreach (EditorBuildSettingsScene buildScene in EditorBuildSettings.scenes) {
                    if (!buildScene.enabled || string.IsNullOrEmpty(buildScene.path)) continue;
                    ScanScene(buildScene.path, found);
                }
            }
            return found;
        }

        static void ScanScene(string path, List<Usage> found) {
            Scene scene = SceneManager.GetSceneByPath(path);
            bool opened = false;
            if (!scene.isLoaded) {
                scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                opened = true;
            }
            try {
                foreach (GameObject root in scene.GetRootGameObjects()) {
                    foreach (Component component in root.GetComponentsInChildren<Component>(true)) {
                        // Prefab instances are scanned for their overrides only; the prefab has the rest.
                        if (component == null) continue;
                        Scan(component, path, found, PrefabUtility.IsPartOfPrefabInstance(component));
                    }
                }
            } finally {
                if (opened) EditorSceneManager.CloseScene(scene, true);
            }
        }

        static void Scan(Object target, string path, List<Usage> found, bool overridesOnly = false) {
            if (target is Transform) return;
            var serializedObject = new SerializedObject(target);
            SerializedProperty property = serializedObject.GetIterator();
            while (property.Next(true)) {
                if (property.propertyType == SerializedPropertyType.String || property.type != nameof(LocalizedText)) continue;
                SerializedProperty text = property.FindPropertyRelative("_text");
                SerializedProperty id = property.FindPropertyRelative("_id");
                if (text == null || id == null || string.IsNullOrEmpty(text.stringValue)) continue;
                if (overridesOnly && !text.prefabOverride && !id.prefabOverride) continue;
                var usage = new Usage {
                    Id = id.stringValue,
                    Source = text.stringValue,
                    Path = path,
                    Where = Describe(target, property.propertyPath),
                    PropertyPath = property.propertyPath,
                    Object = GlobalObjectId.GetGlobalObjectIdSlow(target),
                };
                // A SpokenLine's text: its speaker and gesture are beside it.
                if (Sibling(serializedObject, property.propertyPath, "._text", "_speaker") is { } speaker) {
                    usage.Spoken = true;
                    // No speaker: whoever plays it, which is the character it is on when it is on one,
                    // as for a conversation's lines. A line played on someone else stays without.
                    SetSpeaker(usage, speaker.objectReferenceValue as Speaker
                        ?? (target as Component)?.GetComponentInParent<DialogueActor>(true)?.Speaker);
                    if (Sibling(serializedObject, property.propertyPath, "._text", "_gesture") is { } gesture) usage.Gesture = gesture.stringValue;
                }
                // An option's label, said by the conversation's player speaker unless it is only shown.
                else if (Sibling(serializedObject, property.propertyPath, "._label", "_playerSaysIt") is { } says && says.boolValue) {
                    usage.Spoken = true;
                    SetSpeaker(usage, serializedObject.FindProperty("_playerSpeaker")?.objectReferenceValue as Speaker);
                }
                found.Add(usage);
            }
        }

        /// <summary>The field <paramref name="name"/> beside the one at <paramref name="propertyPath"/>, which ends in <paramref name="field"/>; or null.</summary>
        static SerializedProperty Sibling(SerializedObject serializedObject, string propertyPath, string field, string name) {
            if (!propertyPath.EndsWith(field)) return null;
            return serializedObject.FindProperty(propertyPath.Substring(0, propertyPath.Length - field.Length) + "." + name);
        }

        static void SetSpeaker(Usage usage, Speaker speaker) {
            if (speaker == null) return;
            usage.Speaker = speaker.Name;
            usage.SpeakerId = speaker.name;
        }

        static string Describe(Object target, string propertyPath) {
            string owner = target is Component component ? HierarchyPath(component.transform) + "/" + component.GetType().Name : target.name;
            return owner + "." + propertyPath.Replace(".Array.data[", "[").Replace("managedReferences[", "ref[");
        }

        static string HierarchyPath(Transform transform) {
            string path = transform.name;
            for (Transform parent = transform.parent; parent != null; parent = parent.parent) path = parent.name + "/" + path;
            return path;
        }

        // Ids

        /// <summary>
        /// Gives every text in <paramref name="usages"/> without an id one, and every text sharing an
        /// id with a different English text (a copy edited since) its own. So does a line sharing an
        /// id with the same line said by another speaker, such as two prefab variants of one
        /// character, as each needs its own recording. A translation filed under the old key is
        /// copied to the new one in <paramref name="settings"/>' tables. Saves what it changed;
        /// returns how many texts changed.
        /// </summary>
        public static int GiveIds(List<Usage> usages, LocalizationSettings settings) {
            var firstSource = new Dictionary<string, string>();
            var firstSpeaker = new Dictionary<string, string>();
            int changed = 0;
            var scenes = new HashSet<Scene>();
            foreach (Usage usage in usages) {
                bool conflict = !string.IsNullOrEmpty(usage.Id)
                    && (firstSource.TryGetValue(usage.Id, out string first) && first != usage.Source
                        || SaidByAnother(firstSpeaker, usage));
                if (!string.IsNullOrEmpty(usage.Id) && !conflict) {
                    firstSource.TryAdd(usage.Id, usage.Source);
                    if (usage.Spoken && !string.IsNullOrEmpty(usage.SpeakerId)) firstSpeaker.TryAdd(usage.Id, usage.SpeakerId);
                    continue;
                }
                Object target = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(usage.Object);
                if (target == null) continue;
                var serializedObject = new SerializedObject(target);
                SerializedProperty id = serializedObject.FindProperty(usage.PropertyPath + "._id");
                if (id == null) continue;
                string oldKey = usage.Key;
                string owner = target is Component component ? component.gameObject.name : target.name;
                id.stringValue = LocalizedTextIds.Create(owner, LocalizedTextIds.FieldName(usage.PropertyPath));
                serializedObject.ApplyModifiedPropertiesWithoutUndo();
                usage.Id = id.stringValue;
                firstSource[usage.Id] = usage.Source;
                if (usage.Spoken && !string.IsNullOrEmpty(usage.SpeakerId)) firstSpeaker[usage.Id] = usage.SpeakerId;
                CopyTranslations(settings, oldKey, usage.Key, usage.Source);
                if (target is Component c && c.gameObject.scene.IsValid() && !EditorUtility.IsPersistent(c)) scenes.Add(c.gameObject.scene);
                else EditorUtility.SetDirty(target);
                changed++;
            }
            foreach (Scene scene in scenes) {
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
            }
            AssetDatabase.SaveAssets();
            return changed;
        }

        /// <summary>Whether <paramref name="usage"/> is a line whose id an earlier one with another speaker has.</summary>
        static bool SaidByAnother(Dictionary<string, string> firstSpeaker, Usage usage) =>
            usage.Spoken && !string.IsNullOrEmpty(usage.SpeakerId)
            && firstSpeaker.TryGetValue(usage.Id, out string speaker) && speaker != usage.SpeakerId;

        static void CopyTranslations(LocalizationSettings settings, string from, string to, string source) {
            if (settings == null || string.IsNullOrEmpty(from)) return;
            foreach (TextAsset file in settings.Tables) {
                StringTable table = StringTable.Of(file);
                if (table == null || !table.TryGet(from, out StringTable.Entry entry) || table.TryGet(to, out _)) continue;
                table.Set(to, string.IsNullOrEmpty(entry.Source) ? source : entry.Source, entry.Text);
                SaveTable(file, table);
            }
        }

        // CSV

        /// <summary>
        /// The texts as CSV for a translator: key, where it is used, speaker, English, then a column per
        /// language of <paramref name="settings"/> with its translation. Outdated translations are
        /// left in and marked by the Status column, so the translator can fix them. Entries of the
        /// tables that are used nowhere scanned (code strings) come last.
        /// </summary>
        public static string ExportCsv(List<Usage> usages, LocalizationSettings settings) {
            List<LanguageInfo> languages = Translated(settings);
            var header = new List<string> { "key", "where", "speaker", "status", Localization.SourceLanguage };
            header.AddRange(languages.Select(l => l.Code));
            var rows = new List<IReadOnlyList<string>> { header };
            var seen = new HashSet<string>();
            foreach (Usage usage in usages) {
                if (!seen.Add(usage.Key)) continue;
                rows.Add(Row(usage.Key, usage.Where, usage.Speaker, usage.Source));
            }
            foreach (TextAsset file in settings.Tables) {
                StringTable table = StringTable.Of(file);
                if (table == null) continue;
                foreach (StringTable.Entry entry in table.Entries) {
                    if (string.IsNullOrEmpty(entry.Key) || !seen.Add(entry.Key)) continue;
                    rows.Add(Row(entry.Key, "(code or unused)", null, entry.Source ?? entry.Key));
                }
            }
            return Csv.Write(rows);

            List<string> Row(string key, string where, string speaker, string source) {
                var row = new List<string> { key == source ? "" : key, where, speaker ?? "", Status(key, source), source };
                foreach (LanguageInfo language in languages) row.Add(Lookup(settings, language.Code, key)?.Text ?? "");
                return row;
            }

            string Status(string key, string source) {
                var missing = new List<string>();
                var outdated = new List<string>();
                foreach (LanguageInfo language in languages) {
                    StringTable.Entry entry = Lookup(settings, language.Code, key);
                    if (entry == null || string.IsNullOrEmpty(entry.Text)) missing.Add(language.Code);
                    else if (!string.IsNullOrEmpty(entry.Source) && entry.Source.Replace("\r\n", "\n").Trim() != source.Replace("\r\n", "\n").Trim()) outdated.Add(language.Code);
                }
                string status = outdated.Count > 0 ? "outdated " + string.Join(" ", outdated) : "";
                if (missing.Count > 0) status += (status.Length > 0 ? "; " : "") + "missing " + string.Join(" ", missing);
                return status;
            }
        }

        /// <summary>
        /// Reads a translator's CSV into <paramref name="settings"/>' tables: for every row, each
        /// language column that has text becomes that language's translation of the row's key, made
        /// from the row's English. A language without a table gets one beside the settings. Returns
        /// how many translations it wrote.
        /// </summary>
        public static int ImportCsv(string csv, LocalizationSettings settings) {
            List<List<string>> rows = Csv.Read(csv);
            if (rows.Count == 0) return 0;
            List<string> header = rows[0];
            int keyColumn = header.FindIndex(h => h.Trim().Equals("key", StringComparison.OrdinalIgnoreCase));
            int sourceColumn = header.FindIndex(h => Localization.IsSource(h.Trim()));
            if (sourceColumn < 0) throw new FormatException($"The CSV has no \"{Localization.SourceLanguage}\" column with the English text.");
            var columns = new List<(int Column, TextAsset File, StringTable Table)>();
            for (int c = 0; c < header.Count; c++) {
                string code = header[c].Trim();
                LanguageInfo language = settings.Languages.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));
                if (language == null || Localization.IsSource(language.Code)) continue;
                TextAsset file = TableFor(settings, language.Code);
                columns.Add((c, file, StringTable.Of(file)));
            }
            int written = 0;
            for (int r = 1; r < rows.Count; r++) {
                List<string> row = rows[r];
                string source = Cell(row, sourceColumn);
                if (string.IsNullOrEmpty(source)) continue;
                string key = Cell(row, keyColumn);
                if (string.IsNullOrEmpty(key)) key = source;
                foreach ((int column, TextAsset _, StringTable table) in columns) {
                    string text = Cell(row, column);
                    if (string.IsNullOrEmpty(text)) continue;
                    if (table.TryGet(key, out StringTable.Entry entry) && entry.Text == text && entry.Source == source) continue;
                    table.Set(key, source, text);
                    written++;
                }
            }
            foreach ((int _, TextAsset file, StringTable table) in columns) SaveTable(file, table);
            return written;
        }

        static string Cell(List<string> row, int column) => column >= 0 && column < row.Count ? row[column] : null;

        /// <summary>The languages <paramref name="settings"/> offers other than English.</summary>
        public static List<LanguageInfo> Translated(LocalizationSettings settings) =>
            settings.Languages.Where(l => l != null && !string.IsNullOrEmpty(l.Code) && !Localization.IsSource(l.Code)).ToList();

        /// <summary>The first entry for <paramref name="key"/> in the tables of <paramref name="language"/> in <paramref name="settings"/>.</summary>
        public static StringTable.Entry Lookup(LocalizationSettings settings, string language, string key) {
            StringTable.Entry entry = LookupIn(settings, language, key);
            if (entry != null) return entry;
            // The kit's tables are loaded under every game's, so its texts count as translated.
            LocalizationSettings kit = Resources.Load<LocalizationSettings>(LocalizationSettings.KitResource);
            return kit != null && kit != settings ? LookupIn(kit, language, key) : null;
        }

        static StringTable.Entry LookupIn(LocalizationSettings settings, string language, string key) {
            if (settings == null) return null;
            foreach (TextAsset file in settings.Tables) {
                StringTable table = StringTable.Of(file);
                if (table != null && string.Equals(table.Language, language, StringComparison.OrdinalIgnoreCase) && table.TryGet(key, out StringTable.Entry entry)) return entry;
            }
            return null;
        }

        /// <summary>
        /// The first table file of <paramref name="language"/> in <paramref name="settings"/>; when
        /// there is none, a new <c>&lt;settings&gt;.&lt;language&gt;.csv</c> beside the settings, listed in them.
        /// </summary>
        public static TextAsset TableFor(LocalizationSettings settings, string language) {
            TextAsset file = settings.Tables.FirstOrDefault(t => t != null && string.Equals(StringTable.Of(t).Language, language, StringComparison.OrdinalIgnoreCase));
            if (file != null) return file;
            string folder = Path.GetDirectoryName(AssetDatabase.GetAssetPath(settings))?.Replace('\\', '/');
            string path = AssetDatabase.GenerateUniqueAssetPath($"{folder}/{settings.name}.{language}.csv");
            WriteFile(path, new StringTable(language).ToCsv());
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            file = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
            settings.Tables.Add(file);
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssetIfDirty(settings);
            return file;
        }

        /// <summary>Writes <paramref name="table"/> back to its CSV <paramref name="file"/> and reimports it.</summary>
        public static void SaveTable(TextAsset file, StringTable table) {
            string path = AssetDatabase.GetAssetPath(file);
            if (string.IsNullOrEmpty(path)) throw new ArgumentException($"{file} is not a file in the project.", nameof(file));
            string csv = table.ToCsv();
            // A file that is already up to date is left alone, so it keeps its date and diffs.
            if (File.Exists(path) && File.ReadAllText(path) == csv) return;
            WriteFile(path, csv);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            Localization.NotifyTablesChanged();
        }

        // Voice

        /// <summary>
        /// A recording script for voice actors and text-to-speech: for each spoken line of
        /// <paramref name="speaker"/> (a speaker's asset name; every speaker when empty), its key,
        /// which the recording must be named after, the speaker's asset name (empty: whoever plays
        /// the line), the line in <paramref name="language"/> with its speech tags, and its gesture.
        /// </summary>
        public static string ExportRecordingScript(List<Usage> usages, string language, string speaker = null) {
            var rows = new List<IReadOnlyList<string>> { new[] { "key", "speaker", "line", "gesture" } };
            var seen = new HashSet<string>();
            foreach (Usage usage in usages) {
                if (usage.Spoken && (string.IsNullOrEmpty(speaker) || usage.SpeakerId == speaker) && seen.Add(usage.Key)) {
                    rows.Add(new[] { usage.Key, usage.SpeakerId ?? "", Localization.Get(usage.Id, usage.Source, language), usage.Gesture ?? "" });
                }
            }
            return Csv.Write(rows);
        }

        /// <summary>Fills every voice bank of <paramref name="settings"/> from its folder. Returns how many clips they hold.</summary>
        public static int FillVoiceBanks(LocalizationSettings settings) {
            int clips = 0;
            foreach (VoiceBank bank in settings.VoiceBanks) {
                if (bank != null) clips += FillFromFolder(bank);
            }
            AssetDatabase.SaveAssets();
            return clips;
        }

        /// <summary>Lists every audio clip in the bank's folder (and below) under its file name.</summary>
        public static int FillFromFolder(VoiceBank bank) {
            string folder = !string.IsNullOrEmpty(bank.Folder) ? bank.Folder : System.IO.Path.GetDirectoryName(AssetDatabase.GetAssetPath(bank))?.Replace('\\', '/');
            if (string.IsNullOrEmpty(folder) || !AssetDatabase.IsValidFolder(folder)) {
                Debug.LogWarning($"[Dialogue] {bank.name}: no folder '{folder}' to fill it from.", bank);
                return 0;
            }
            var entries = new List<VoiceBank.Entry>();
            foreach (string guid in AssetDatabase.FindAssets("t:AudioClip", new[] { folder })) {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
                if (clip != null) entries.Add(new VoiceBank.Entry(System.IO.Path.GetFileNameWithoutExtension(path), clip));
            }
            bank.SetAll(entries);
            EditorUtility.SetDirty(bank);
            return entries.Count;
        }

        /// <summary>Writes <paramref name="text"/> with a byte order mark, so spreadsheets read å and 中 right.</summary>
        public static void WriteFile(string path, string text) => File.WriteAllText(path, text, new System.Text.UTF8Encoding(true));
    }
}
