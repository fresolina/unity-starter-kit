using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Lotec.StarterKit {
    /// <summary>
    /// A pause and settings menu generated from <see cref="SettingsRegistry"/>: a tab per category,
    /// a row per visible setting, and Reset, Resume and Quit. Works with mouse, touch, gamepad and
    /// VR controllers, as a screen overlay or a panel in front of the VR player.
    /// Opens with Escape, the gamepad's Start, the left VR controller's menu button, or the Menu
    /// button shown in the corner in point-and-click mode.
    /// </summary>
    [RequireComponent(typeof(ModeAwareCanvas))]
    public class SettingsMenu : MonoBehaviour {
        [SerializeField] string _title = "Settings";
        [SerializeField, Tooltip("Optional; built-in look when empty.")]
        UiTheme _theme;
        [SerializeField] InputActionProperty _toggle = new(InputActionFactory.Button("Toggle Menu",
            "<Keyboard>/escape", "<Gamepad>/start", InputActionFactory.LeftHand + "/{MenuButton}"));
        [SerializeField, Tooltip("Stop game time while the menu is open.")]
        bool _pauseWhileOpen = true;
        [SerializeField, Tooltip("Show the menu button in the corner in point-and-click mode.")]
        bool _showMenuButton = true;
        [SerializeField, Tooltip("Web builds: open when the browser frees the cursor (it eats the Escape key).")]
        bool _openWhenCursorFreed = true;
        [SerializeField] bool _showQuitButton = true;

        readonly List<(string label, Action action)> _extraButtons = new();
        readonly Dictionary<Setting, Action> _rowRefreshers = new();
        readonly List<Setting> _visibleScratch = new();
        readonly List<string> _categoryScratch = new();
        readonly List<Setting> _shownSettings = new();
        readonly List<Button> _tabButtons = new();

        ModeAwareCanvas _modeCanvas;
        UiBuilder _ui;
        RectTransform _panel;
        RectTransform _tabs;
        RectTransform _list;
        RectTransform _footer;
        Text _hint;
        Button _menuButton;
        string _category;
        float _timeScaleBeforeOpen = 1f;
        bool _built;

        public bool IsOpen { get; private set; }

        public event Action Opened;
        public event Action Closed;

        void Awake() {
            _modeCanvas = GetComponent<ModeAwareCanvas>();
            StarterKitSettings.Initialize();
            UiEventSystem.Ensure();
        }

        void OnEnable() {
            InputActionFactory.Enable(_toggle);
            SettingsRegistry.SettingChanged += OnSettingChanged;
            DesktopInput.CursorLockLost += OnCursorLockLost;
            if (PlayerRigSwitcher.Instance != null) PlayerRigSwitcher.Instance.RigChanged += OnRigChanged;
        }

        void OnDisable() {
            InputActionFactory.Disable(_toggle);
            SettingsRegistry.SettingChanged -= OnSettingChanged;
            DesktopInput.CursorLockLost -= OnCursorLockLost;
            if (PlayerRigSwitcher.Instance != null) PlayerRigSwitcher.Instance.RigChanged -= OnRigChanged;
            if (IsOpen) Close();
        }

        void Start() {
            Build();
            _panel.gameObject.SetActive(false);
            UpdateMenuButton();
        }

        void Update() {
            if (_toggle.action != null && _toggle.action.WasPressedThisFrame()) {
                if (IsOpen) Close();
                else Open();
            }
            UpdateMenuButton();
        }

        /// <summary>
        /// Adds a button to the footer, left of Resume, for game actions such as "Restart level".
        /// Call before the menu is first opened, or it rebuilds.
        /// </summary>
        public void AddButton(string label, Action onClick) {
            _extraButtons.Add((label, onClick));
            if (_built) BuildFooter();
        }

        public void Open() {
            if (IsOpen) return;
            if (!_built) Build();
            IsOpen = true;
            GameplayInput.Block(this);
            if (_pauseWhileOpen) {
                _timeScaleBeforeOpen = Time.timeScale;
                Time.timeScale = 0f;
            }
            _panel.gameObject.SetActive(true);
            _modeCanvas.Recenter();
            ShowCategory(_category);
            UpdateMenuButton();
            Opened?.Invoke();
        }

        public void Close() {
            if (!IsOpen) return;
            IsOpen = false;
            SettingsRegistry.Save();
            if (_pauseWhileOpen) Time.timeScale = _timeScaleBeforeOpen;
            _panel.gameObject.SetActive(false);
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
            GameplayInput.Unblock(this);
            UpdateMenuButton();
            Closed?.Invoke();
        }

        void OnCursorLockLost() {
            if (_openWhenCursorFreed && Application.platform == RuntimePlatform.WebGLPlayer) Open();
        }

        void OnRigChanged(PlayerRig rig) {
            UpdateMenuButton();
            if (IsOpen) ShowCategory(_category);
        }

        void OnSettingChanged(Setting setting) {
            if (!IsOpen) return;
            // A change can show or hide other settings (turn style shows snap angle or turn speed).
            if (!SameVisibleSettings()) ShowCategory(_category);
            else if (_rowRefreshers.TryGetValue(setting, out Action refresh)) refresh();
        }

        // Building

        void Build() {
            _built = true;
            _ui = new UiBuilder(_theme);
            var root = (RectTransform)transform;
            Vector2 size = _modeCanvas.ReferenceResolution;

            _panel = _ui.Panel("Menu Panel", root, _ui.Theme.Panel).rectTransform;
            _panel.anchorMin = _panel.anchorMax = new Vector2(0.5f, 0.5f);
            _panel.sizeDelta = new Vector2(Mathf.Min(1400f, size.x - 80f), Mathf.Min(920f, size.y - 60f));
            int pad = _ui.Theme.FontSize;
            _ui.Column(_panel, pad * 0.5f, new RectOffset(pad, pad, pad, pad));

            Text title = _ui.Label("Title", _panel, _title, _ui.Theme.TitleFontSize);
            UiBuilder.AddLayout(title.gameObject, 0f, _ui.Theme.TitleFontSize * 1.5f);

            HorizontalLayoutGroup tabs = _ui.Row("Tabs", _panel, _ui.Theme.FontSize * 2.2f);
            tabs.padding = new RectOffset(0, 0, 0, 0);
            _tabs = (RectTransform)tabs.transform;

            _list = _ui.ScrollList("Settings", _panel, out ScrollRect scroll);
            var listLayout = UiBuilder.AddLayout(scroll.gameObject, 0f, 200f, flexibleWidth: 1f);
            listLayout.flexibleHeight = 1f;

            _hint = _ui.Label("Hint", _panel, string.Empty, Mathf.RoundToInt(_ui.Theme.FontSize * 0.8f), color: _ui.Theme.DimText);
            UiBuilder.AddLayout(_hint.gameObject, 0f, _ui.Theme.FontSize * 2f);

            HorizontalLayoutGroup footer = _ui.Row("Footer", _panel, _ui.Theme.FontSize * 2.4f);
            footer.childAlignment = TextAnchor.MiddleRight;
            _footer = (RectTransform)footer.transform;
            BuildFooter();

            _menuButton = _ui.Button("Menu Button", root, "Menu", Open, 140f);
            var menuRect = (RectTransform)_menuButton.transform;
            menuRect.anchorMin = menuRect.anchorMax = menuRect.pivot = new Vector2(1f, 1f);
            menuRect.anchoredPosition = new Vector2(-24f, -24f);
            menuRect.sizeDelta = new Vector2(140f, _ui.Theme.FontSize * 2f);
        }

        void BuildFooter() {
            UiBuilder.Clear(_footer);
            _ui.Button("Reset", _footer, "Reset", () => SettingsRegistry.ResetToDefaults(_category));
            var spacer = UiBuilder.CreateRect("Spacer", _footer);
            UiBuilder.AddLayout(spacer.gameObject, 0f, 0f, flexibleWidth: 1f);
            foreach ((string label, Action action) in _extraButtons) {
                _ui.Button(label, _footer, label, () => {
                    Close();
                    action?.Invoke();
                });
            }
            if (_showQuitButton && CanQuit()) _ui.Button("Quit", _footer, "Quit", Quit);
            _ui.Button("Resume", _footer, "Resume", Close);
        }

        void ShowCategory(string category) {
            List<string> categories = SettingsRegistry.GetCategories();
            if (categories.Count == 0) {
                _category = null;
            } else if (category == null || !categories.Contains(category)) {
                _category = categories[0];
            } else {
                _category = category;
            }

            UiBuilder.Clear(_tabs);
            _tabButtons.Clear();
            foreach (string name in categories) {
                string tab = name;
                Button button = _ui.Button(tab, _tabs, tab, () => ShowCategory(tab), 180f);
                if (tab == _category) {
                    ColorBlock colors = button.colors;
                    colors.normalColor = _ui.Theme.Accent;
                    button.colors = colors;
                }
                _tabButtons.Add(button);
            }

            UiBuilder.Clear(_list);
            _rowRefreshers.Clear();
            _shownSettings.Clear();
            if (_category != null) _shownSettings.AddRange(SettingsRegistry.GetSettings(_category));
            foreach (Setting setting in _shownSettings) AddRow(setting);
            _hint.text = string.Empty;

            SelectFirst();
        }

        void AddRow(Setting setting) {
            HorizontalLayoutGroup row = _ui.Row(setting.Key, _list, _ui.Theme.FontSize * 2.2f, _ui.Theme.Row);
            Text label = _ui.Label("Label", row.transform, setting.Label);
            UiBuilder.AddLayout(label.gameObject, 200f, _ui.Theme.FontSize * 1.6f, flexibleWidth: 1f);

            RectTransform control = UiBuilder.CreateRect("Control", row.transform);
            UiBuilder.AddLayout(control.gameObject, 560f, _ui.Theme.FontSize * 1.8f, flexibleWidth: 0f);
            var controlLayout = control.gameObject.AddComponent<HorizontalLayoutGroup>();
            controlLayout.spacing = 12f;
            controlLayout.childAlignment = TextAnchor.MiddleRight;
            controlLayout.childControlWidth = controlLayout.childControlHeight = true;
            controlLayout.childForceExpandWidth = controlLayout.childForceExpandHeight = false;

            Selectable first = setting switch {
                BoolSetting b => AddToggle(b, control),
                FloatSetting f => AddSlider(f, control),
                IChoiceSetting c => AddChoice(setting, c, control),
                _ => null,
            };
            if (first == null) {
                Text value = _ui.Label("Value", control, setting.ValueText, anchor: TextAnchor.MiddleRight);
                _rowRefreshers[setting] = () => value.text = setting.ValueText;
            }

            foreach (Selectable selectable in control.GetComponentsInChildren<Selectable>()) {
                selectable.gameObject.AddComponent<HintTrigger>().Init(this, setting);
            }
        }

        Selectable AddToggle(BoolSetting setting, Transform parent) {
            Toggle toggle = _ui.Toggle("Toggle", parent, setting.Value, on => setting.Value = on);
            _rowRefreshers[setting] = () => toggle.SetIsOnWithoutNotify(setting.Value);
            return toggle;
        }

        Selectable AddSlider(FloatSetting setting, Transform parent) {
            Slider slider = _ui.Slider("Slider", parent, setting.Min, setting.Max, setting.Value, v => setting.Value = v);
            Text value = _ui.Label("Value", parent, setting.ValueText, anchor: TextAnchor.MiddleRight);
            UiBuilder.AddLayout(value.gameObject, 140f, _ui.Theme.FontSize * 1.6f, flexibleWidth: 0f);
            _rowRefreshers[setting] = () => {
                slider.SetValueWithoutNotify(setting.Value);
                value.text = setting.ValueText;
            };
            return slider;
        }

        Selectable AddChoice(Setting setting, IChoiceSetting choice, Transform parent) {
            Button previous = _ui.Button("Previous", parent, "<", () => Step(choice, -1), 64f);
            Text value = _ui.Label("Value", parent, setting.ValueText, anchor: TextAnchor.MiddleCenter);
            UiBuilder.AddLayout(value.gameObject, 340f, _ui.Theme.FontSize * 1.6f, flexibleWidth: 0f);
            _ui.Button("Next", parent, ">", () => Step(choice, 1), 64f);
            _rowRefreshers[setting] = () => value.text = setting.ValueText;
            return previous;
        }

        static void Step(IChoiceSetting choice, int direction) {
            int count = choice.Options.Length;
            if (count == 0) return;
            choice.Index = (choice.Index + direction + count) % count;
        }

        bool SameVisibleSettings() {
            // Runs on every change, so every frame while a slider is dragged: reuse the lists.
            _visibleScratch.Clear();
            if (_category != null) SettingsRegistry.GetSettings(_category, _visibleScratch);
            if (_visibleScratch.Count != _shownSettings.Count) return false;
            for (int i = 0; i < _visibleScratch.Count; i++) {
                if (_visibleScratch[i] != _shownSettings[i]) return false;
            }
            _categoryScratch.Clear();
            SettingsRegistry.GetCategories(_categoryScratch);
            return _categoryScratch.Count == _tabButtons.Count;
        }

        void SelectFirst() {
            // Gamepad and keyboard navigation need a starting point; a mouse or touch user never notices.
            EventSystem eventSystem = EventSystem.current;
            if (eventSystem == null) return;
            Selectable first = _list.GetComponentInChildren<Selectable>();
            if (first == null && _tabButtons.Count > 0) first = _tabButtons[0];
            if (first != null) eventSystem.SetSelectedGameObject(first.gameObject);
        }

        void UpdateMenuButton() {
            if (_menuButton == null) return;
            bool show = _showMenuButton && !IsOpen && StarterKitSettings.CurrentMode == PlayerMode.PointAndClick;
            if (_menuButton.gameObject.activeSelf != show) _menuButton.gameObject.SetActive(show);
        }

        internal void ShowHint(Setting setting) {
            if (_hint != null) _hint.text = setting.Tooltip ?? string.Empty;
        }

        static bool CanQuit() =>
            Application.platform is not (RuntimePlatform.WebGLPlayer or RuntimePlatform.IPhonePlayer);

        static void Quit() {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }
    }
}
