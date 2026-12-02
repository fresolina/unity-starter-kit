using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// Every text of the game in one table, with its translations and voice: Window > Acurati Starter
    /// Kit > Dialogue. Exports the texts as CSV for translators and imports their work into the
    /// string tables, exports recording scripts for voice actors, fills the voice banks from their
    /// folders, gives texts ids, and sets the language the Editor previews in.
    /// </summary>
    public class DialogueWindow : EditorWindow {
        enum Filter {
            All,
            Untranslated,
            Outdated,
            Unvoiced,
            [InspectorName("Without id")] WithoutId,
            [InspectorName("Shared id")] SharedId,
        }

        [SerializeField] LocalizationSettings _settings;
        [SerializeField] DialogueTexts.Scope _scope = DialogueTexts.Scope.Assets | DialogueTexts.Scope.BuildScenes;
        [SerializeField] Filter _filter;
        [SerializeField] string _search = "";

        List<DialogueTexts.Usage> _usages = new();
        readonly List<DialogueTexts.Usage> _shown = new();
        HashSet<string> _sharedIds = new();
        MultiColumnListView _list;
        Label _status;

        [MenuItem("Window/Acurati Starter Kit/Dialogue")]
        public static void Open() => GetWindow<DialogueWindow>("Dialogue");

        void OnEnable() {
            if (_settings == null) _settings = Localization.Settings;
            Localization.Changed += Refresh;
        }

        void OnDisable() => Localization.Changed -= Refresh;

        void CreateGUI() {
            VisualElement root = rootVisualElement;

            var toolbar = new Toolbar();
            var settings = new ObjectField { objectType = typeof(LocalizationSettings), value = _settings, tooltip = "The settings whose languages are shown and whose tables imports write to." };
            settings.style.minWidth = 220f;
            settings.RegisterValueChangedCallback(e => {
                _settings = e.newValue as LocalizationSettings;
                Rebuild();
            });
            toolbar.Add(settings);
            var scope = new EnumFlagsField(_scope) { tooltip = "Where to look for texts." };
            scope.RegisterValueChangedCallback(e => _scope = (DialogueTexts.Scope)e.newValue);
            toolbar.Add(scope);
            toolbar.Add(new ToolbarButton(Scan) { text = "Scan", tooltip = "Find every text. Build scenes that are not open are opened for a moment." });
            toolbar.Add(new ToolbarSpacer());
            var export = new ToolbarMenu { text = "Export" };
            export.menu.AppendAction("Texts for translation (CSV)…", _ => ExportTranslations());
            export.menu.AppendAction("Recording script (CSV)…", _ => ExportRecordingScript());
            toolbar.Add(export);
            toolbar.Add(new ToolbarButton(ImportTranslations) { text = "Import…", tooltip = "Read a translated CSV into the string tables." });
            var tools = new ToolbarMenu { text = "Tools" };
            tools.menu.AppendAction("Give ids to texts without one or sharing one", _ => GiveIds());
            tools.menu.AppendAction("Fill voice banks from their folders", _ => FillVoice());
            toolbar.Add(tools);
            toolbar.Add(new ToolbarSpacer { flex = true });
            toolbar.Add(new Label("Preview") { style = { unityTextAlign = TextAnchor.MiddleLeft, marginRight = 4f } });
            var preview = new ToolbarMenu { tooltip = "The language the Editor shows texts in outside play mode, and plays voice in." };
            void UpdatePreviewText() => preview.text = string.IsNullOrEmpty(Localization.EditorLanguage) ? "Player's" : Localization.EditorLanguage;
            preview.menu.AppendAction("Player's setting", _ => {
                Localization.EditorLanguage = null;
                UpdatePreviewText();
            }, _ => string.IsNullOrEmpty(Localization.EditorLanguage) ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            foreach (LanguageInfo language in Localization.Languages) {
                string code = language.Code;
                preview.menu.AppendAction($"{language.DisplayName} ({code})", _ => {
                    Localization.EditorLanguage = code;
                    UpdatePreviewText();
                }, _ => Localization.EditorLanguage == code ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
            UpdatePreviewText();
            toolbar.Add(preview);
            root.Add(toolbar);

            var filters = new Toolbar();
            var filter = new EnumField(_filter);
            filter.RegisterValueChangedCallback(e => {
                _filter = (Filter)e.newValue;
                Refresh();
            });
            filters.Add(filter);
            var search = new ToolbarSearchField { value = _search };
            search.style.flexGrow = 1f;
            search.RegisterValueChangedCallback(e => {
                _search = e.newValue;
                Refresh();
            });
            filters.Add(search);
            root.Add(filters);

            _list = new MultiColumnListView {
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly,
                virtualizationMethod = CollectionVirtualizationMethod.DynamicHeight,
                selectionType = SelectionType.Single,
                itemsSource = _shown,
            };
            _list.style.flexGrow = 1f;
            _list.selectionChanged += selection => {
                if (selection.FirstOrDefault() is DialogueTexts.Usage usage) Ping(usage);
            };
            root.Add(_list);
            _status = new Label { style = { paddingLeft = 4f, paddingTop = 2f, paddingBottom = 2f } };
            root.Add(_status);
            Rebuild();
        }

        void Rebuild() {
            if (_list == null) return;
            _list.columns.Clear();
            AddColumn("Key", 150f, u => u.Key == u.Source ? "(no id)" : u.Key);
            AddColumn("Where", 200f, u => u.Where);
            AddColumn("Speaker", 80f, u => u.Speaker);
            AddColumn("English", 240f, u => u.Source + Voice(u, Localization.SourceLanguage));
            if (_settings != null) {
                foreach (LanguageInfo language in DialogueTexts.Translated(_settings)) {
                    string code = language.Code;
                    AddColumn(language.DisplayName, 240f, u => Translation(u, code) + Voice(u, code));
                }
            }
            Refresh();
        }

        void AddColumn(string title, float width, Func<DialogueTexts.Usage, string> text) {
            _list.columns.Add(new Column {
                title = title,
                width = width,
                stretchable = true,
                makeCell = () => new Label { style = { whiteSpace = WhiteSpace.Normal, paddingLeft = 3f, paddingRight = 3f } },
                bindCell = (cell, i) => ((Label)cell).text = i < _shown.Count ? text(_shown[i]) : "",
            });
        }

        string Translation(DialogueTexts.Usage usage, string language) {
            StringTable.Entry entry = DialogueTexts.Lookup(_settings, language, usage.Key);
            if (entry == null || string.IsNullOrEmpty(entry.Text)) return "— missing";
            return Localization.GetState(usage.Id, usage.Source, language) == TranslationState.Outdated ? "(outdated) " + entry.Text : entry.Text;
        }

        static string Voice(DialogueTexts.Usage usage, string language) => Localization.GetVoice(usage.Key, language) != null ? "  ♪" : "";

        void Scan() {
            _usages = DialogueTexts.Collect(_scope);
            Refresh();
        }

        void Refresh() {
            if (_list == null) return;
            _sharedIds = new HashSet<string>(_usages.Where(u => !string.IsNullOrEmpty(u.Id))
                .GroupBy(u => u.Id).Where(g => g.Select(u => u.Source).Distinct().Count() > 1
                    || g.Where(u => u.Spoken && !string.IsNullOrEmpty(u.SpeakerId)).Select(u => u.SpeakerId).Distinct().Count() > 1).Select(g => g.Key));
            _shown.Clear();
            List<LanguageInfo> languages = _settings != null ? DialogueTexts.Translated(_settings) : new List<LanguageInfo>();
            foreach (DialogueTexts.Usage usage in _usages) {
                if (!string.IsNullOrEmpty(_search) && !Matches(usage, _search)) continue;
                bool keep = _filter switch {
                    Filter.Untranslated => languages.Any(l => Localization.GetState(usage.Id, usage.Source, l.Code) == TranslationState.Missing),
                    Filter.Outdated => languages.Any(l => Localization.GetState(usage.Id, usage.Source, l.Code) == TranslationState.Outdated),
                    Filter.Unvoiced => usage.Spoken && Localization.GetVoice(usage.Key, Localization.SourceLanguage) == null
                        && languages.All(l => Localization.GetVoice(usage.Key, l.Code) == null),
                    Filter.WithoutId => string.IsNullOrEmpty(usage.Id),
                    Filter.SharedId => _sharedIds.Contains(usage.Id ?? ""),
                    _ => true,
                };
                if (keep) _shown.Add(usage);
            }
            _list.RefreshItems();
            int untranslated = _usages.Count(u => languages.Any(l => Localization.GetState(u.Id, u.Source, l.Code) != TranslationState.Translated));
            _status.text = _usages.Count == 0 ? "Press Scan to find the texts." :
                $"{_usages.Count} texts, {_shown.Count} shown. {untranslated} not fully translated. {_sharedIds.Count} ids shared by different texts or speakers (Tools gives them their own).";
        }

        static bool Matches(DialogueTexts.Usage usage, string search) =>
            (usage.Source?.IndexOf(search, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0
            || (usage.Key?.IndexOf(search, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0
            || (usage.Where?.IndexOf(search, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0;

        static void Ping(DialogueTexts.Usage usage) {
            Object target = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(usage.Object);
            if (target == null) target = AssetDatabase.LoadMainAssetAtPath(usage.Path);
            if (target == null) return;
            EditorGUIUtility.PingObject(target);
            Selection.activeObject = target is Component component ? component.gameObject : target;
        }

        bool NeedsScan() {
            if (_usages.Count > 0) return false;
            Scan();
            return _usages.Count == 0 && !EditorUtility.DisplayDialog("Dialogue", "No texts were found. Go on anyway?", "Go on", "Cancel");
        }

        void ExportTranslations() {
            if (_settings == null || NeedsScan()) return;
            string path = EditorUtility.SaveFilePanel("Export texts for translation", "", $"{_settings.name}.csv", "csv");
            if (string.IsNullOrEmpty(path)) return;
            DialogueTexts.WriteFile(path, DialogueTexts.ExportCsv(_usages, _settings));
            Debug.Log($"[Dialogue] Exported the texts to {path}.");
        }

        const string RecordingScriptFolder = "Acurati.StarterKit.Dialogue.RecordingScriptFolder";

        void ExportRecordingScript() {
            if (NeedsScan()) return;
            string language = string.IsNullOrEmpty(Localization.EditorLanguage) ? Localization.SourceLanguage : Localization.EditorLanguage;
            // The folder of the last export, kept per project in UserSettings, so a re-export replaces it.
            string folder = EditorUserSettings.GetConfigValue(RecordingScriptFolder) ?? "";
            string path = EditorUtility.SaveFilePanel($"Export the recording script ({language})", folder, $"Recording-script.{language}.csv", "csv");
            if (string.IsNullOrEmpty(path)) return;
            EditorUserSettings.SetConfigValue(RecordingScriptFolder, System.IO.Path.GetDirectoryName(path));
            DialogueTexts.WriteFile(path, DialogueTexts.ExportRecordingScript(_usages, language));
            Debug.Log($"[Dialogue] Exported the {language} recording script to {path}. Name each recording after its key column.");
        }

        void ImportTranslations() {
            if (_settings == null) return;
            string path = EditorUtility.OpenFilePanel("Import translations", "", "csv");
            if (string.IsNullOrEmpty(path)) return;
            try {
                int written = DialogueTexts.ImportCsv(File.ReadAllText(path), _settings);
                Debug.Log($"[Dialogue] Imported {written} translations from {path}.");
            } catch (FormatException e) {
                EditorUtility.DisplayDialog("Import translations", e.Message, "OK");
            }
            Localization.NotifyTablesChanged();
            Refresh();
        }

        void GiveIds() {
            if (NeedsScan()) return;
            int changed = DialogueTexts.GiveIds(_usages, _settings);
            Debug.Log($"[Dialogue] Gave {changed} texts an id of their own.");
            Refresh();
        }

        void FillVoice() {
            if (_settings == null) return;
            int clips = DialogueTexts.FillVoiceBanks(_settings);
            Localization.NotifyTablesChanged();
            Debug.Log($"[Dialogue] The voice banks hold {clips} clips.");
            Refresh();
        }
    }

    /// <summary>A Fill from folder button on voice banks.</summary>
    [CustomEditor(typeof(VoiceBank))]
    public class VoiceBankEditor : UnityEditor.Editor {
        public override VisualElement CreateInspectorGUI() {
            var root = new VisualElement();
            InspectorElement.FillDefaultInspector(root, serializedObject, this);
            root.Add(new Button(() => {
                int clips = DialogueTexts.FillFromFolder((VoiceBank)target);
                AssetDatabase.SaveAssets();
                Localization.NotifyTablesChanged();
                Debug.Log($"[Dialogue] {target.name} holds {clips} clips.", target);
            }) { text = "Fill from folder", tooltip = "List every clip in the folder (and below), each under its file name: name a recording after its line's id." });
            return root;
        }
    }
}
