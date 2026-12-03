using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

// Fields that were strings are texts under their old names, and the old string is read into a
// hidden field through [FormerlySerializedAs] with that same name. The analyzer flags the shared
// name, which here is what moves the value over.
#pragma warning disable UAC1018

namespace Acurati.StarterKit {
    /// <summary>
    /// A pause and settings menu in UI Toolkit, generated from <see cref="SettingsRegistry"/>: a tab
    /// per category, a row per visible setting (a switch, a slider or a dropdown), a hint line for
    /// the hovered or focused setting, and Reset, Resume and Quit. Pages are built once and only
    /// shown or hidden, so switching tabs or changing a setting never rebuilds the menu. A choice
    /// lists only the options the device can use (<see cref="IChoiceSetting.IsOptionAvailable"/>),
    /// so the control mode cannot be switched to VR without a headset.
    /// <para>
    /// On flat screens it is a screen overlay over a dimmed game; mouse, touch, gamepad (shoulder
    /// buttons switch tabs) and keyboard work. In VR it renders into a texture on a
    /// <see cref="VrPanelSurface"/> in front of the player: a composition layer when the headset can
    /// draw one, an in-scene quad otherwise, over the world and over the HUD either way. XRI's
    /// controller rays press it, and draw a cursor dot on it.
    /// </para>
    /// Opens with Escape, the gamepad's Start, the left VR controller's menu button, or the Menu
    /// button shown in the corner in point-and-click mode. The look is
    /// <c>Resources/Acurati.StarterKit/Common.uss</c> and <c>SettingsMenu.uss</c>; restyle it with a
    /// <see cref="UiTheme"/>.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class SettingsMenu : MonoBehaviour, ISerializationCallbackReceiver {
        [SerializeField] LocalizedText _title = new("Settings");
        // The string before the kit was translated; moved into the title as it loads.
        [SerializeField, HideInInspector, UnityEngine.Serialization.FormerlySerializedAs("_title")] string _legacyTitle;
        [SerializeField, Tooltip("Skin for this menu. Empty follows UiTheme.Current.")]
        UiTheme _theme;
        [SerializeField] InputActionProperty _toggle = new(InputActionFactory.Button("Toggle Menu",
            "<Keyboard>/escape", "<Gamepad>/start", InputActionFactory.LeftHand + "/{MenuButton}"));
        [SerializeField] InputActionProperty _previousTab = new(InputActionFactory.Button("Previous Tab", "<Gamepad>/leftShoulder"));
        [SerializeField] InputActionProperty _nextTab = new(InputActionFactory.Button("Next Tab", "<Gamepad>/rightShoulder"));
        [SerializeField, Tooltip("Stop game time while the menu is open.")]
        bool _pauseWhileOpen = true;
        [SerializeField, Tooltip("Show the menu button in the corner in point-and-click mode.")]
        bool _showMenuButton = true;
        [SerializeField, Tooltip("Web builds: open when the browser frees the cursor (it eats the Escape key).")]
        bool _openWhenCursorFreed = true;
        [SerializeField] bool _showQuitButton = true;

        [Header("VR")]
        [SerializeField, Tooltip("Width of the menu in metres.")]
        float _vrWidth = 1.4f;
        [SerializeField, Tooltip("Distance from the eyes in metres.")]
        float _vrDistance = 1.6f;
        [SerializeField, Tooltip("Metres above (positive) or below eye level.")]
        float _vrHeight = -0.1f;
        [SerializeField, Tooltip("Pixel size of the texture the menu renders into in VR; 1.5 times the card's 1240x820 by default, for sharp text.")]
        Vector2Int _vrResolution = new(1860, 1230);

        const string Menu = "lsk-menu";
        // The card's size in panel pixels; in VR it is the whole panel.
        static readonly Vector2Int CardSize = new(1240, 820);
        static readonly Vector2Int ReferenceResolution = new(1920, 1080);

        sealed class Row {
            public Setting Setting;
            public VisualElement Root;
            public Action Refresh;
        }

        sealed class Page {
            public string Category;
            public Button Tab;
            public ScrollView View;
            public readonly List<Row> Rows = new();
        }

        readonly List<(LocalizedText label, Action action)> _extraButtons = new();
        Label _titleLabel;
        bool _relabel;
        readonly List<Page> _pages = new();
        readonly Dictionary<Setting, Row> _rows = new();
        readonly List<string> _choiceLabels = new();

        UIDocument _document;
        PanelSettings _panelSettings;
        IPanel _styledPanel;
        VisualElement _pinnedRoot;
        PlayerRigSwitcher _rigs;
        VrPanelSurface _vrSurface;
        VisualElement _menu;
        VisualElement _tabBar;
        VisualElement _pageHost;
        VisualElement _footer;
        Label _hint;
        Button _menuButton;
        Page _current;
        int _builtSettingCount = -1;
        bool _vr;
        float _timeScaleBeforeOpen = 1f;
        int _focusFrames;

        public bool IsOpen { get; private set; }

        public event Action Opened;
        public event Action Closed;

        void Awake() {
            _document = GetComponent<UIDocument>();
            StarterKitSettings.Initialize();
            UiEventSystem.Ensure();

            // The menu changes its panel per mode, so it works on a copy of any assigned settings asset.
            _panelSettings = _document.panelSettings != null ? Instantiate(_document.panelSettings) : CreatePanelSettings();
            _panelSettings.hideFlags = HideFlags.DontSave;
            LocalizationFonts.Apply(_panelSettings);
            _document.panelSettings = _panelSettings;
            Build();
        }

        void OnEnable() {
            InputActionFactory.Enable(_toggle, _previousTab, _nextTab);
            SettingsRegistry.SettingChanged += OnSettingChanged;
            Localization.Changed += OnLanguageChanged;
            DesktopInput.CursorLockLost += OnCursorLockLost;
            UiTheme.CurrentChanged += OnCurrentThemeChanged;
            PlayerRigSwitcher.InstanceChanged += BindRigs;
            BindRigs(PlayerRigSwitcher.Instance);
            Attach();
        }

        void OnDisable() {
            InputActionFactory.Disable(_toggle, _previousTab, _nextTab);
            SettingsRegistry.SettingChanged -= OnSettingChanged;
            Localization.Changed -= OnLanguageChanged;
            DesktopInput.CursorLockLost -= OnCursorLockLost;
            UiTheme.CurrentChanged -= OnCurrentThemeChanged;
            PlayerRigSwitcher.InstanceChanged -= BindRigs;
            BindRigs(null);
            if (IsOpen) Close();
        }

        void OnDestroy() {
            if (_vrSurface != null) {
                _vrSurface.Detach(_panelSettings);
                Destroy(_vrSurface.gameObject);
            }
            Destroy(_panelSettings);
        }

        void Update() {
            if (_relabel) Relabel();
            // While a choice offers Escape (DialogueRunner.Choose), Escape picks that option instead.
            if (_toggle.action != null && _toggle.action.WasPressedThisFrame() && !DialogueRunner.EscapePicksOffered) {
                if (IsOpen) Close();
                else Open();
            }
            if (IsOpen) {
                if (_previousTab.action != null && _previousTab.action.WasPressedThisFrame()) StepPage(-1);
                if (_nextTab.action != null && _nextTab.action.WasPressedThisFrame()) StepPage(1);
                KeepFocus();
            }
            Attach();
            UpdateMenuButton();
        }

        void LateUpdate() {
            // Keep portrait or landscape fitting right when the device rotates. In VR the texture
            // has the card's shape, so either fits.
            if (_vr) return;
            float match = ModeAwareCanvas.MatchForOrientation();
            if (!Mathf.Approximately(_panelSettings.match, match)) _panelSettings.match = match;
        }

        /// <summary>
        /// Adds a button to the footer, left of Resume, for game actions such as "Restart level".
        /// It closes the menu before running <paramref name="onClick"/>.
        /// </summary>
        public void AddButton(string label, Action onClick) => AddButton(new LocalizedText(label), onClick);

        /// <summary>Adds a footer button whose label is a text, translated with the rest of the menu.</summary>
        public void AddButton(LocalizedText label, Action onClick) {
            _extraButtons.Add((label, onClick));
            BuildFooter();
        }

        void ISerializationCallbackReceiver.OnBeforeSerialize() { }
        void ISerializationCallbackReceiver.OnAfterDeserialize() => LocalizedText.Upgrade(ref _legacyTitle, ref _title);

        // A language picked in the menu changes it from inside a dropdown's callback, so the menu is
        // relabelled on the next frame rather than torn down under it.
        void OnLanguageChanged() => _relabel = true;

        /// <summary>Puts every text of the menu in the current language.</summary>
        void Relabel() {
            _relabel = false;
            _titleLabel.text = _title?.Text;
            _menuButton.text = Localization.Tr("Menu");
            BuildFooter();
            _builtSettingCount = -1;
            if (!IsOpen) return;
            BuildPages();
            RefreshAll();
            UpdateVisibility();
            ShowPage(_current != null ? _current : FirstVisiblePage());
            _focusFrames = 10;
        }

        public void Open() {
            if (IsOpen) return;
            IsOpen = true;
            GameplayInput.Block(this);
            if (_pauseWhileOpen) {
                _timeScaleBeforeOpen = Time.timeScale;
                Time.timeScale = 0f;
            }
            if (_vr) {
                _vrSurface.gameObject.SetActive(true);
                PlaceInVr();
            }
            Attach();
            if (_builtSettingCount != SettingsRegistry.All.Count) BuildPages();
            RefreshAll();
            UpdateVisibility();
            ShowPage(_current != null && _current.Tab.style.display != DisplayStyle.None ? _current : FirstVisiblePage());
            _menu.style.display = DisplayStyle.Flex;
            _focusFrames = 10;
            UpdateMenuButton();
            Opened?.Invoke();
        }

        public void Close() {
            if (!IsOpen) return;
            IsOpen = false;
            SettingsRegistry.Save();
            if (_pauseWhileOpen) Time.timeScale = _timeScaleBeforeOpen;
            _menu.style.display = DisplayStyle.None;
            _menu.panel?.focusController?.focusedElement?.Blur();
            // Its collider would catch the rays while closed.
            if (_vrSurface != null) _vrSurface.gameObject.SetActive(false);
            GameplayInput.Unblock(this);
            UpdateMenuButton();
            Closed?.Invoke();
        }

        void OnCursorLockLost() {
            if (_openWhenCursorFreed && Application.platform == RuntimePlatform.WebGLPlayer && !DialogueRunner.EscapePicksOffered) Open();
        }

        void OnCurrentThemeChanged(UiTheme _) => _styledPanel = null;

        void OnSettingChanged(Setting setting) {
            if (!IsOpen) return;
            if (_rows.TryGetValue(setting, out Row row)) row.Refresh();
            // A change can show or hide other settings (turn style shows snap angle or turn speed).
            UpdateVisibility();
        }

        // Mode

        void BindRigs(PlayerRigSwitcher rigs) {
            if (_rigs != null) _rigs.RigChanged -= ApplyRig;
            _rigs = rigs;
            if (_rigs == null) return;
            _rigs.RigChanged += ApplyRig;
            ApplyRig(_rigs.ActiveRig);
        }

        void ApplyRig(PlayerRig rig) {
            bool vr = rig != null && rig.Mode == PlayerMode.VR;
            if (vr != _vr) {
                _vr = vr;
                _menu.EnableInClassList(Menu + "--world", vr);
                if (vr) {
                    // Over the HUD (draw order 0) and the dialogue (1), as a layer and as a quad.
                    if (_vrSurface == null) {
                        _vrSurface = VrPanelSurface.Create("Settings Menu Surface (VR)", transform, _vrResolution, _vrWidth, drawOrder: 2, interactive: true);
                        _vrSurface.SetPanelLookup(() => _menu.panel);
                    }
                    _vrSurface.Attach(_panelSettings);
                    // The card fills the texture.
                    _panelSettings.referenceResolution = CardSize;
                    _vrSurface.gameObject.SetActive(IsOpen);
                } else {
                    if (_vrSurface != null) {
                        _vrSurface.Detach(_panelSettings);
                        _vrSurface.gameObject.SetActive(false);
                    }
                    _panelSettings.referenceResolution = ReferenceResolution;
                }
            }
            if (IsOpen) {
                if (vr) PlaceInVr();
                RefreshAll();
                UpdateVisibility();
            }
            UpdateMenuButton();
        }

        /// <summary>Puts the menu in front of the player's eyes, level with the horizon.</summary>
        void PlaceInVr() {
            PlayerRig rig = _rigs != null ? _rigs.ActiveRig : null;
            Transform head = rig != null ? rig.Head : null;
            if (head == null || _vrSurface == null) return;
            Pose pose = HeadFollow.Target(head, _vrDistance, _vrHeight);
            _vrSurface.Place(pose);
        }

        /// <summary>Recentres the open VR menu in front of the player. Does nothing on flat screens.</summary>
        public void Recenter() {
            if (_vr && IsOpen) PlaceInVr();
        }

        // Panel

        static PanelSettings CreatePanelSettings() {
            var settings = ScriptableObject.CreateInstance<PanelSettings>();
            settings.name = "Settings Menu Panel";
            settings.hideFlags = HideFlags.DontSave;
            settings.themeStyleSheet = Resources.Load<ThemeStyleSheet>(PlayerHud.ThemeResource);
            settings.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            settings.referenceResolution = ReferenceResolution;
            settings.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            settings.match = ModeAwareCanvas.MatchForOrientation();
            // Over the HUD (sorting order 10).
            settings.sortingOrder = 100;
            return settings;
        }

        /// <summary>
        /// UIDocument rebuilds its root when enabled or given other panel settings: put the menu back
        /// under it, and style the panel's root, where dropdown lists open, with the kit's sheets.
        /// </summary>
        void Attach() {
            VisualElement documentRoot = _document.rootVisualElement;
            if (documentRoot == null) return;
            if (_menu.parent != documentRoot) {
                documentRoot.Add(_menuButton);
                documentRoot.Add(_menu);
            }
            if (documentRoot != _pinnedRoot) {
                PinToPanel(documentRoot);
                _pinnedRoot = documentRoot;
            }
            IPanel panel = documentRoot.panel;
            if (panel != null && panel != _styledPanel) {
                _styledPanel = panel;
                UiTheme.Apply(panel.visualTree, _theme != null ? _theme : UiTheme.Current, "Common", "SettingsMenu");
            }
        }

        /// <summary>
        /// The document root is only as tall as its content, and the menu layer has none (it is
        /// absolutely positioned), so the root is pinned to the panel's edges.
        /// </summary>
        static void PinToPanel(VisualElement root) {
            root.style.position = Position.Absolute;
            root.style.left = 0f;
            root.style.top = 0f;
            root.style.right = 0f;
            root.style.bottom = 0f;
        }

        // Building

        void Build() {
            _menuButton = new Button(Open) { text = Localization.Tr("Menu") };
            _menuButton.AddToClassList("lsk-menu-open");
            _menuButton.style.display = DisplayStyle.None;

            _menu = new VisualElement { name = "Settings Menu" };
            _menu.AddToClassList(Menu);
            _menu.style.display = DisplayStyle.None;

            var card = Add(new VisualElement(), Menu + "__card", _menu);
            _titleLabel = Add(new Label(_title?.Text), Menu + "__title", card);
            _tabBar = Add(new VisualElement(), Menu + "__tabs", card);
            _pageHost = Add(new VisualElement(), Menu + "__pages", card);
            _hint = Add(new Label(), Menu + "__hint", card);
            _footer = Add(new VisualElement(), Menu + "__footer", card);
            BuildFooter();
        }

        void BuildFooter() {
            if (_footer == null) return;
            _footer.Clear();
            AddButton(Localization.Tr("Reset"), () => {
                if (_current == null) return;
                SettingsRegistry.ResetToDefaults(_current.Category);
                RefreshAll();
                UpdateVisibility();
            }, Menu + "__button--secondary");
            Add(new VisualElement(), Menu + "__spacer", _footer);
            foreach ((LocalizedText label, Action action) in _extraButtons) {
                AddButton(label?.Text, () => {
                    Close();
                    action?.Invoke();
                });
            }
            if (_showQuitButton && CanQuit()) AddButton(Localization.Tr("Quit"), Quit);
            AddButton(Localization.Tr("Resume"), Close, Menu + "__button--primary");

            void AddButton(string text, Action onClick, string extraClass = null) {
                Button button = Add(new Button(onClick) { text = text }, Menu + "__button", _footer);
                if (extraClass != null) button.AddToClassList(extraClass);
            }
        }

        /// <summary>A tab and a page per category, with a row for every setting, visible or not.</summary>
        void BuildPages() {
            string current = _current?.Category;
            _tabBar.Clear();
            _pageHost.Clear();
            _pages.Clear();
            _rows.Clear();
            _current = null;
            _builtSettingCount = SettingsRegistry.All.Count;

            foreach (string category in SettingsRegistry.GetCategories(visibleOnly: false)) {
                var page = new Page { Category = category };
                page.Tab = Add(new Button(() => ShowPage(page)) { text = Localization.Tr(category) }, Menu + "__tab", _tabBar);
                page.View = Add(new ScrollView(ScrollViewMode.Vertical), Menu + "__page", _pageHost);
                page.View.style.display = DisplayStyle.None;
                foreach (Setting setting in SettingsRegistry.GetSettings(category, visibleOnly: false)) {
                    Row row = CreateRow(setting);
                    page.View.Add(row.Root);
                    page.Rows.Add(row);
                    _rows[setting] = row;
                }
                _pages.Add(page);
                if (category == current) _current = page;
            }
        }

        Row CreateRow(Setting setting) {
            var row = new Row { Setting = setting, Root = new VisualElement() };
            row.Root.AddToClassList(Menu + "__row");
            Add(new Label(Localization.Tr(setting.Label)), Menu + "__label", row.Root);
            VisualElement control = Add(new VisualElement(), Menu + "__control", row.Root);

            switch (setting) {
                case BoolSetting boolSetting: {
                    var toggle = Add(new Toggle(), Menu + "__switch", control);
                    Add(new VisualElement(), Menu + "__knob", toggle.Q(className: Toggle.checkmarkUssClassName));
                    toggle.RegisterValueChangedCallback(e => boolSetting.Value = e.newValue);
                    row.Refresh = () => toggle.SetValueWithoutNotify(boolSetting.Value);
                    break;
                }
                case FloatSetting floatSetting: {
                    var slider = Add(new Slider(floatSetting.Min, floatSetting.Max), Menu + "__slider", control);
                    Label value = Add(new Label(), Menu + "__value", control);
                    slider.RegisterValueChangedCallback(e => floatSetting.Value = Snap(e.newValue, floatSetting));
                    row.Refresh = () => {
                        slider.SetValueWithoutNotify(floatSetting.Value);
                        value.text = floatSetting.ValueText;
                    };
                    break;
                }
                case IChoiceSetting choice: {
                    var dropdown = Add(new DropdownField(), Menu + "__dropdown", control);
                    var indices = new List<int>();
                    dropdown.RegisterValueChangedCallback(e => {
                        int picked = dropdown.index;
                        if (picked >= 0 && picked < indices.Count) choice.Index = indices[picked];
                    });
                    row.Refresh = () => RefreshChoice(dropdown, choice, indices);
                    break;
                }
                default: {
                    Label value = Add(new Label(), Menu + "__value", control);
                    row.Refresh = () => value.text = setting.ValueText;
                    break;
                }
            }

            row.Root.RegisterCallback<PointerEnterEvent>(_ => ShowHint(setting));
            row.Root.RegisterCallback<FocusInEvent>(_ => ShowHint(setting));
            return row;
        }

        /// <summary>The dropdown lists the options that can be picked now, plus the current one.</summary>
        void RefreshChoice(DropdownField dropdown, IChoiceSetting choice, List<int> indices) {
            string[] options = choice.Options;
            int current = choice.Index;
            _choiceLabels.Clear();
            indices.Clear();
            for (int i = 0; i < options.Length; i++) {
                if (i != current && !choice.IsOptionAvailable(i)) continue;
                _choiceLabels.Add(Localization.Tr(options[i]));
                indices.Add(i);
            }
            if (!SameChoices(dropdown.choices, _choiceLabels)) dropdown.choices = new List<string>(_choiceLabels);
            int shown = indices.IndexOf(current);
            dropdown.SetValueWithoutNotify(shown >= 0 ? _choiceLabels[shown] : string.Empty);
        }

        static bool SameChoices(List<string> a, List<string> b) {
            if (a == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        static float Snap(float value, FloatSetting setting) =>
            setting.Step > 0f ? setting.Min + Mathf.Round((value - setting.Min) / setting.Step) * setting.Step : value;

        static T Add<T>(T element, string className, VisualElement parent) where T : VisualElement {
            element.AddToClassList(className);
            parent.Add(element);
            return element;
        }

        // State

        void RefreshAll() {
            foreach (Page page in _pages) {
                foreach (Row row in page.Rows) row.Refresh();
            }
        }

        /// <summary>Shows the rows of visible settings and the tabs that have any; no rebuilding.</summary>
        void UpdateVisibility() {
            foreach (Page page in _pages) {
                bool any = false;
                foreach (Row row in page.Rows) {
                    bool visible = row.Setting.IsVisible();
                    SetDisplayed(row.Root, visible);
                    any |= visible;
                }
                SetDisplayed(page.Tab, any);
            }
            if (_current != null && _current.Tab.style.display == DisplayStyle.None) ShowPage(FirstVisiblePage());
        }

        Page FirstVisiblePage() {
            foreach (Page page in _pages) {
                if (page.Tab.style.display != DisplayStyle.None) return page;
            }
            return null;
        }

        void ShowPage(Page page) {
            _current = page;
            foreach (Page other in _pages) {
                bool shown = other == page;
                SetDisplayed(other.View, shown);
                other.Tab.EnableInClassList(Menu + "__tab--selected", shown);
            }
            _hint.text = string.Empty;
        }

        void StepPage(int direction) {
            if (_pages.Count == 0) return;
            int index = _current != null ? _pages.IndexOf(_current) : 0;
            for (int step = 0; step < _pages.Count; step++) {
                index = (index + direction + _pages.Count) % _pages.Count;
                if (_pages[index].Tab.style.display == DisplayStyle.None) continue;
                ShowPage(_pages[index]);
                _focusFrames = 10;
                _menu.panel?.focusController?.focusedElement?.Blur();
                return;
            }
        }

        /// <summary>
        /// Gamepad and keyboard navigation need something focused. Focus is refused while an element
        /// that was just shown has not been styled yet, so this retries for a few frames, and only
        /// while nothing else has focus.
        /// </summary>
        void KeepFocus() {
            if (_focusFrames <= 0) return;
            _focusFrames--;
            if (_menu.panel == null || _menu.panel.focusController.focusedElement != null || _current == null) return;
            VisualElement first = FirstFocusable(_current.View);
            if (first != null) first.Focus();
        }

        static VisualElement FirstFocusable(VisualElement root) {
            foreach (VisualElement child in root.Children()) {
                if (child.resolvedStyle.display == DisplayStyle.None) continue;
                if (child.focusable && child.canGrabFocus && child is not ScrollView) return child;
                VisualElement found = FirstFocusable(child);
                if (found != null) return found;
            }
            return null;
        }

        void UpdateMenuButton() {
            bool show = _showMenuButton && !IsOpen && StarterKitSettings.CurrentMode == PlayerMode.PointAndClick;
            SetDisplayed(_menuButton, show);
        }

        void ShowHint(Setting setting) => _hint.text = string.IsNullOrEmpty(setting.Tooltip) ? string.Empty : Localization.Tr(setting.Tooltip);

        static void SetDisplayed(VisualElement element, bool displayed) {
            DisplayStyle display = displayed ? DisplayStyle.Flex : DisplayStyle.None;
            if (element.style.display != display) element.style.display = display;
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
