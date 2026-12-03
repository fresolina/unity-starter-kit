using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Acurati.StarterKit {
    /// <summary>
    /// The kit's dialogue on screen, in UI Toolkit: the subtitle at the bottom (the speaker's name in
    /// their colour, their portrait, the line, and a mark while the game waits for it) and the
    /// options to choose from, numbered for the keyboard and tappable. The look is
    /// <c>Resources/Acurati.StarterKit/Common.uss</c> and <c>Dialogue.uss</c>; restyle it with a
    /// <see cref="UiTheme"/>. The player's <see cref="StarterKitSettings.SubtitleSize"/> scales it.
    /// <para>
    /// In VR it renders into a texture on a panel below the eyes that follows the head lazily, and
    /// while the player chooses, on one that XRI's rays press, as the settings menu is.
    /// </para>
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class DialogueView : MonoBehaviour, IDialogueView {
        [SerializeField, Tooltip("Skin for the dialogue. Empty follows UiTheme.Current.")]
        UiTheme _theme;

        [Header("VR")]
        [SerializeField, Tooltip("Width of the floating panel in metres.")]
        float _vrWidth = 1.1f;
        [SerializeField, Tooltip("Distance from the eyes in metres.")]
        float _vrDistance = 1.3f;
        [SerializeField, Tooltip("Metres above (positive) or below eye level.")]
        float _vrHeight = -0.3f;
        [SerializeField, Tooltip("Degrees the head can turn before the panel follows.")]
        float _vrFollowAngle = 30f;
        [SerializeField] float _vrFollowSpeed = 4f;
        [SerializeField, Range(1f, 3f), Tooltip("How much larger than on a flat screen the dialogue is drawn in VR.")]
        float _vrUiScale = 1.5f;
        [SerializeField] Vector2Int _vrResolution = new(1600, 900);

        const string Block = "lsk-dialogue";
        static readonly Vector2Int ReferenceResolution = new(1920, 1080);

        UIDocument _document;
        PanelSettings _panelSettings;
        PlayerRigSwitcher _rigs;
        VisualElement _root;
        VisualElement _subtitle;
        VisualElement _portrait;
        Label _name;
        Label _line;
        VisualElement _continue;
        VisualElement _choices;
        readonly List<Button> _buttons = new();
        Action<int> _pick;
        bool _lineShown;

        VrPanelSurface _vrSubtitles;
        VrPanelSurface _vrChoices;
        bool _vr;
        bool _vrFollowing;

        void Awake() => Initialize();

        void Initialize() {
            if (_document != null) return;
            _document = GetComponent<UIDocument>();
            _panelSettings = _document.panelSettings != null ? Instantiate(_document.panelSettings) : CreatePanelSettings();
            _panelSettings.hideFlags = HideFlags.DontSave;
            LocalizationFonts.Apply(_panelSettings);
            _document.panelSettings = _panelSettings;
            UiEventSystem.Ensure();
            Build();
        }

        void OnEnable() {
            Initialize();
            UiTheme.CurrentChanged += OnCurrentThemeChanged;
            PlayerRigSwitcher.InstanceChanged += BindRigs;
            StarterKitSettings.SubtitleSize.Changed += OnSizeChanged;
            BindRigs(PlayerRigSwitcher.Instance);
            ApplyTheme();
            ApplySize();
            Attach();
            UpdateSurfaces();
        }

        void OnDisable() {
            UiTheme.CurrentChanged -= OnCurrentThemeChanged;
            PlayerRigSwitcher.InstanceChanged -= BindRigs;
            StarterKitSettings.SubtitleSize.Changed -= OnSizeChanged;
            BindRigs(null);
            // The choices' surface is not a child, so nothing else hides it.
            if (_vrChoices != null) _vrChoices.gameObject.SetActive(false);
        }

        void OnDestroy() {
            foreach (VrPanelSurface surface in new[] { _vrSubtitles, _vrChoices }) {
                if (surface == null) continue;
                surface.Detach(_panelSettings);
                Destroy(surface.gameObject);
            }
            if (_panelSettings != null) Destroy(_panelSettings);
        }

        void Update() => Attach();

        void LateUpdate() {
            if (_vr) {
                VrPanelSurface surface = ActiveSurface();
                if (surface != null && surface.gameObject.activeSelf && TryGetHead(out Transform head)) {
                    HeadFollow.Step(surface.transform, head, _vrDistance, _vrHeight, _vrFollowAngle, _vrFollowSpeed, ref _vrFollowing);
                }
            } else if (_panelSettings != null) {
                float match = ModeAwareCanvas.MatchForOrientation();
                if (!Mathf.Approximately(_panelSettings.match, match)) _panelSettings.match = match;
            }
        }

        // IDialogueView

        public void ShowLine(in DialogueLineView line) {
            Initialize();
            bool show = line.Subtitled && !string.IsNullOrEmpty(line.Text);
            _lineShown = show;
            SetDisplayed(_subtitle, show);
            if (show) {
                _name.text = line.SpeakerName;
                _name.style.color = line.NameColor;
                SetDisplayed(_name, !string.IsNullOrEmpty(line.SpeakerName));
                _portrait.style.backgroundImage = line.Portrait != null ? new StyleBackground(line.Portrait) : new StyleBackground(StyleKeyword.None);
                SetDisplayed(_portrait, line.Portrait != null);
                _line.text = line.Text;
                SetDisplayed(_continue, line.Waits);
            }
            UpdateSurfaces();
        }

        public void HideLine() {
            Initialize();
            _lineShown = false;
            SetDisplayed(_subtitle, false);
            UpdateSurfaces();
        }

        public void ShowChoices(IReadOnlyList<DialogueChoiceView> choices, Action<int> pick) {
            Initialize();
            _pick = pick;
            _choices.Clear();
            _buttons.Clear();
            bool keys = StarterKitSettings.CurrentMode == PlayerMode.Desktop;
            for (int i = 0; i < choices.Count; i++) {
                int index = i;
                var button = new Button(() => _pick?.Invoke(index));
                button.AddToClassList(Block + "__choice");
                button.EnableInClassList(Block + "__choice--dimmed", choices[i].Dimmed);
                if (keys && i < 9) {
                    var key = new Label((i + 1).ToString()) { pickingMode = PickingMode.Ignore };
                    key.AddToClassList(Block + "__key");
                    button.Add(key);
                }
                var label = new Label(choices[i].Text) { pickingMode = PickingMode.Ignore };
                label.AddToClassList(Block + "__choice-text");
                button.Add(label);
                _choices.Add(button);
                _buttons.Add(button);
            }
            SetDisplayed(_choices, true);
            // A gamepad moves through the options from the first.
            if (_buttons.Count > 0) _buttons[0].schedule.Execute(() => _buttons[0].Focus()).StartingIn(0);
            UpdateSurfaces();
        }

        public void HideChoices() {
            Initialize();
            _pick = null;
            _choices.Clear();
            _buttons.Clear();
            SetDisplayed(_choices, false);
            _choices.panel?.focusController?.focusedElement?.Blur();
            UpdateSurfaces();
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
            if (vr == _vr) return;
            _vr = vr;
            _root.EnableInClassList(Block + "--vr", vr);
            if (vr) {
                _panelSettings.match = 1f;
                _panelSettings.referenceResolution = Vector2Int.RoundToInt((Vector2)ReferenceResolution / _vrUiScale);
            } else {
                DetachSurfaces();
                _panelSettings.referenceResolution = ReferenceResolution;
            }
            UpdateSurfaces();
        }

        /// <summary>
        /// In VR, the panel renders on the choice surface while choosing (rays press it), on the
        /// subtitle surface while a line shows, and nowhere otherwise.
        /// </summary>
        void UpdateSurfaces() {
            if (!_vr) return;
            bool choosing = _pick != null;
            VrPanelSurface wanted = choosing ? _vrChoices ??= CreateSurface("Dialogue Choices (VR)", true)
                : _lineShown ? _vrSubtitles ??= CreateSurface("Dialogue (VR)", false)
                : null;
            foreach (VrPanelSurface surface in new[] { _vrSubtitles, _vrChoices }) {
                if (surface == null || surface == wanted) continue;
                surface.Detach(_panelSettings);
                surface.gameObject.SetActive(false);
            }
            if (wanted == null || wanted.gameObject.activeSelf) return;
            wanted.Attach(_panelSettings);
            wanted.gameObject.SetActive(true);
            if (TryGetHead(out Transform head)) wanted.Place(HeadFollow.Target(head, _vrDistance, _vrHeight));
            _vrFollowing = false;
        }

        VrPanelSurface CreateSurface(string surfaceName, bool interactive) {
            // Over the HUD (0), under the settings menu (2).
            VrPanelSurface surface = VrPanelSurface.Create(surfaceName, transform, _vrResolution, _vrWidth, drawOrder: 1, interactive);
            if (interactive) surface.SetPanelLookup(() => _root.panel);
            return surface;
        }

        VrPanelSurface ActiveSurface() =>
            _vrChoices != null && _vrChoices.gameObject.activeSelf ? _vrChoices
            : _vrSubtitles != null && _vrSubtitles.gameObject.activeSelf ? _vrSubtitles : null;

        void DetachSurfaces() {
            foreach (VrPanelSurface surface in new[] { _vrSubtitles, _vrChoices }) {
                if (surface == null) continue;
                surface.Detach(_panelSettings);
                surface.gameObject.SetActive(false);
            }
        }

        bool TryGetHead(out Transform head) {
            PlayerRig rig = _rigs != null ? _rigs.ActiveRig : null;
            head = rig != null ? rig.Head : null;
            return head != null;
        }

        // Building

        static PanelSettings CreatePanelSettings() {
            var settings = ScriptableObject.CreateInstance<PanelSettings>();
            settings.name = "Dialogue Panel";
            settings.hideFlags = HideFlags.DontSave;
            settings.themeStyleSheet = Resources.Load<ThemeStyleSheet>(PlayerHud.ThemeResource);
            settings.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            settings.referenceResolution = ReferenceResolution;
            settings.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            settings.match = ModeAwareCanvas.MatchForOrientation();
            // Over the HUD (10), under the settings menu (100).
            settings.sortingOrder = 50;
            return settings;
        }

        void Attach() {
            VisualElement documentRoot = _document != null ? _document.rootVisualElement : null;
            if (documentRoot == null || _root.parent == documentRoot) return;
            documentRoot.Add(_root);
            documentRoot.pickingMode = PickingMode.Ignore;
            documentRoot.style.position = Position.Absolute;
            documentRoot.style.left = 0f;
            documentRoot.style.top = 0f;
            documentRoot.style.right = 0f;
            documentRoot.style.bottom = 0f;
        }

        void Build() {
            _root = new VisualElement { name = "Dialogue", pickingMode = PickingMode.Ignore };
            _root.AddToClassList(Block);

            _choices = Element(Block + "__choices", _root);
            _choices.pickingMode = PickingMode.Position;
            SetDisplayed(_choices, false);

            _subtitle = Element(Block + "__subtitle", _root);
            _portrait = Element(Block + "__portrait", _subtitle);
            VisualElement body = Element(Block + "__body", _subtitle);
            _name = Text(Block + "__name", body);
            _line = Text(Block + "__line", body);
            _continue = Element(Block + "__continue", _subtitle);
            SetDisplayed(_subtitle, false);
        }

        void OnCurrentThemeChanged(UiTheme _) => ApplyTheme();

        void ApplyTheme() {
            if (_root != null) UiTheme.Apply(_root, _theme != null ? _theme : UiTheme.Current, "Common", "Dialogue");
        }

        void OnSizeChanged(Setting _) => ApplySize();

        void ApplySize() {
            float size = StarterKitSettings.SubtitleSize.Value;
            _subtitle.style.scale = new Scale(new Vector3(size, size, 1f));
            _choices.style.scale = new Scale(new Vector3(size, size, 1f));
        }

        static VisualElement Element(string className, VisualElement parent) {
            var element = new VisualElement { pickingMode = PickingMode.Ignore };
            element.AddToClassList(className);
            parent.Add(element);
            return element;
        }

        static Label Text(string className, VisualElement parent) {
            var label = new Label { pickingMode = PickingMode.Ignore };
            label.AddToClassList(className);
            parent.Add(label);
            return label;
        }

        static void SetDisplayed(VisualElement element, bool displayed) {
            DisplayStyle display = displayed ? DisplayStyle.Flex : DisplayStyle.None;
            if (element.style.display != display) element.style.display = display;
        }
    }
}
