using System.Collections.Generic;
using System.Text;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.UIElements;

namespace Acurati.StarterKit {
    /// <summary>
    /// The in-game overlay, in UI Toolkit: a crosshair on desktop that opens into a ring over
    /// something interactive, a compact prompt with each action and the key
    /// that triggers it, and <see cref="PlayerMessages"/> as fading cards above the centre. Point and
    /// click shows the actions as buttons to tap. The virtual joystick has a crosshair, the stick of
    /// <see cref="VirtualJoystickInput"/>, jump and crouch buttons and an icon button for each action
    /// (<see cref="TouchActions"/>); its prompt names the actions, each with its button's icon. Actions that are offered but not yet possible are
    /// dimmed (<see cref="IExplainedInteraction"/>); what they need is shown as a message once tried.
    /// <para>
    /// The look is <c>Resources/Acurati.StarterKit/Common.uss</c> and <c>PlayerHud.uss</c>; restyle it
    /// with a <see cref="UiTheme"/> (assigned, or <see cref="UiTheme.Current"/>). In VR, where
    /// screen overlays are not drawn, the same panel renders into a texture on a panel that floats
    /// in front of the player, follows the head lazily and draws over walls it reaches into.
    /// </para>
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    [AutoStaticsCleanup]
    public partial class PlayerHud : MonoBehaviour {
        public const string ThemeResource = "Acurati.StarterKit/StarterKitTheme";

        [SerializeField, Tooltip("The right hand's interactor, the only one on flat screens. Defaults to the one in the scene.")]
        Interactor _interactor;
        [SerializeField, Tooltip("Supplies key labels. Optional.")]
        InteractorInput _input;
        [SerializeField, Tooltip("The left VR hand's interactor, shown in a prompt left of the right hand's. Defaults to the one beside the right hand's.")]
        Interactor _leftHand;
        [SerializeField, Tooltip("Skin for this HUD. Empty follows UiTheme.Current.")]
        UiTheme _theme;
        [SerializeField] bool _showCrosshair = true;
        [SerializeField] bool _showDescription = true;
        [SerializeField, Min(1), Tooltip("Messages on screen at once; the oldest leaves first.")]
        int _maxMessages = 3;

        [Header("VR")]
        [SerializeField, Tooltip("Width of the floating panel in metres.")]
        float _vrWidth = 1.0f;
        [SerializeField, Tooltip("Distance from the eyes in metres.")]
        float _vrDistance = 1.2f;
        [SerializeField, Tooltip("Metres above (positive) or below eye level.")]
        float _vrHeight = -0.15f;
        [SerializeField, Tooltip("Degrees the head can turn before the panel follows.")]
        float _vrFollowAngle = 25f;
        [SerializeField, Tooltip("How quickly the panel catches up.")]
        float _vrFollowSpeed = 4f;
        [SerializeField, Range(1f, 3f), Tooltip("How much larger than on a flat screen the HUD is drawn on the VR panel. Text must span about a degree to be read comfortably in a headset.")]
        float _vrUiScale = 1.6f;
        [SerializeField, Tooltip("Pixel size of the texture the panel renders into in VR.")]
        Vector2Int _vrResolution = new(1600, 900);

        const string Hud = "lsk-hud";
        const string Shown = "--shown";
        // Kept: an enum's values only change with the code.
        [NoAutoStaticsCleanup]
        static readonly TouchIcon[] s_icons = (TouchIcon[])System.Enum.GetValues(typeof(TouchIcon));
        static readonly Vector2Int ReferenceResolution = new(1920, 1080);

        sealed class ActionRow {
            public VisualElement Root;
            public VisualElement Icon;
            public VisualElement Mouse;
            public Label Key;
            public Label Label;
            public Button Button;
        }

        sealed class MessageView {
            public VisualElement Root;
            public string Text;
            public float Until;
        }

        /// <summary>One hand's action prompt and its bottom hints.</summary>
        sealed class Prompt {
            public Interactor Interactor;
            public InteractorInput Input;
            public VisualElement Root;
            public VisualElement Footer;
            public Label Name;
            public Label Description;
            public VisualElement Actions;
            public VisualElement ButtonRow;
            public VisualElement DropRow;
            public readonly List<ActionRow> Rows = new();
            // Per row: the binding that runs its action (int.MaxValue for none) and the action's index.
            public readonly List<(int Binding, int Index)> Order = new();
            public readonly List<ActionRow> Buttons = new();
        }

        readonly List<Prompt> _prompts = new();
        readonly List<MessageView> _messages = new();
        readonly StringBuilder _classes = new();
        UIDocument _document;
        PanelSettings _panelSettings;
        PlayerRigSwitcher _rigs;
        float _nextLabelRefresh;

        VisualElement _root;
        VisualElement _crosshair;
        VisualElement _messageStack;
        TouchControlsView _touch;
        readonly List<TouchAction> _touchActions = new();
        readonly List<InteractionButton> _touchBindings = new();

        // VR: the panel renders into a texture shown in front of the player.
        VrPanelSurface _vrSurface;
        bool _vrFollowing;

        void Awake() {
            if (_interactor == null) _interactor = FindHand(null, Handedness.Right);
            if (_input == null && _interactor != null) _input = _interactor.GetComponent<InteractorInput>();
            if (_leftHand == null && _interactor != null) _leftHand = FindHand(PlayerPhysics.PlayerRoot(_interactor), Handedness.Left);
            _document = GetComponent<UIDocument>();
            // The HUD changes its panel per mode, so it works on a copy of any assigned settings asset.
            _panelSettings = _document.panelSettings != null ? Instantiate(_document.panelSettings) : CreatePanelSettings();
            _panelSettings.hideFlags = HideFlags.DontSave;
            LocalizationFonts.Apply(_panelSettings);
            _document.panelSettings = _panelSettings;
            Build();
        }

        /// <summary>The interactor of <paramref name="hand"/>, under <paramref name="player"/> or anywhere.</summary>
        static Interactor FindHand(Transform player, Handedness hand) {
            Interactor[] found = player != null ? player.GetComponentsInChildren<Interactor>(true) : FindObjectsByType<Interactor>();
            foreach (Interactor interactor in found) {
                if (interactor.Hand == hand) return interactor;
            }
            return null;
        }

        void OnEnable() {
            foreach (Prompt prompt in _prompts) prompt.Interactor.Changed += OnInteractorChanged;
            PlayerMessages.Shown += OnMessage;
            PlayerMessages.Cleared += ClearMessages;
            GameplayInput.BlockedChanged += OnBlockedChanged;
            PlayerRigSwitcher.InstanceChanged += BindRigs;
            UiTheme.CurrentChanged += OnCurrentThemeChanged;
            ApplyTheme();
            BindRigs(PlayerRigSwitcher.Instance);
            Attach();
            Refresh();
        }

        void OnDisable() {
            foreach (Prompt prompt in _prompts) prompt.Interactor.Changed -= OnInteractorChanged;
            PlayerMessages.Shown -= OnMessage;
            PlayerMessages.Cleared -= ClearMessages;
            GameplayInput.BlockedChanged -= OnBlockedChanged;
            PlayerRigSwitcher.InstanceChanged -= BindRigs;
            UiTheme.CurrentChanged -= OnCurrentThemeChanged;
            BindRigs(null);
            if (_vrSurface != null) _vrSurface.gameObject.SetActive(false);
        }

        void OnDestroy() {
            if (_vrSurface != null) _vrSurface.Detach(_panelSettings);
            Destroy(_panelSettings);
        }

        void BindRigs(PlayerRigSwitcher rigs) {
            if (_rigs != null) _rigs.RigChanged -= ApplyRig;
            _rigs = rigs;
            if (_rigs == null) return;
            _rigs.RigChanged += ApplyRig;
            ApplyRig(_rigs.ActiveRig);
        }

        /// <summary>UIDocument rebuilds its root when it is re-enabled or changes panel; put the HUD back under it.</summary>
        void Attach() {
            VisualElement documentRoot = _document.rootVisualElement;
            if (documentRoot != null && _root.parent != documentRoot) documentRoot.Add(_root);
        }

        void Update() {
            Attach();
            ExpireMessages();

            // Only where the player aims: not in third person, which reaches in front of the body.
            PlayerRig rig = _rigs != null ? _rigs.ActiveRig : null;
            bool aims = rig == null || !rig.InteractsByReach;
            bool crosshair = _showCrosshair && aims && StarterKitSettings.CurrentMode.AimsWithScreenCentre() && !GameplayInput.IsBlocked;
            SetDisplayed(_crosshair, crosshair);
            _touch.Update();

            // Key labels follow the device used last, so refresh them now and then.
            if (Time.unscaledTime >= _nextLabelRefresh) {
                _nextLabelRefresh = Time.unscaledTime + 0.5f;
                Refresh();
            }
        }

        void LateUpdate() {
            if (_vrSurface != null && _vrSurface.gameObject.activeSelf) {
                if (TryGetHead(out Transform head)) {
                    HeadFollow.Step(_vrSurface.transform, head, _vrDistance, _vrHeight, _vrFollowAngle, _vrFollowSpeed, ref _vrFollowing);
                }
            } else {
                // Keep portrait or landscape fitting right when the device rotates.
                float match = ModeAwareCanvas.MatchForOrientation();
                if (!Mathf.Approximately(_panelSettings.match, match)) _panelSettings.match = match;
            }
        }

        void OnInteractorChanged(Interactor _) => Refresh();

        void OnBlockedChanged(bool _) => Refresh();

        // Mode

        void ApplyRig(PlayerRig rig) {
            bool vr = rig != null && rig.Mode == PlayerMode.VR;
            _root.EnableInClassList(Hud + "--vr", vr);
            _touch.Input = rig is FlatPlayerRig flat && rig.Mode == PlayerMode.VirtualJoystick ? flat.JoystickInput : null;
            if (vr) {
                // Under the dialogue (draw order 1) and the settings menu (2), which must cover it.
                if (_vrSurface == null) _vrSurface = VrPanelSurface.Create("HUD Surface (VR)", transform, _vrResolution, _vrWidth, drawOrder: 0, interactive: false);
                _vrSurface.Attach(_panelSettings);
                _panelSettings.match = 1f;
                _panelSettings.referenceResolution = Vector2Int.RoundToInt((Vector2)ReferenceResolution / _vrUiScale);
                _vrSurface.gameObject.SetActive(true);
                Recenter();
            } else {
                if (_vrSurface != null) {
                    _vrSurface.Detach(_panelSettings);
                    _vrSurface.gameObject.SetActive(false);
                }
                _panelSettings.referenceResolution = ReferenceResolution;
            }
            Refresh();
        }

        /// <summary>In VR, brings the HUD back in front of the player's eyes. Does nothing on flat screens.</summary>
        public void Recenter() {
            if (_vrSurface == null || !_vrSurface.gameObject.activeSelf || !TryGetHead(out Transform head)) return;
            Pose pose = HeadFollow.Target(head, _vrDistance, _vrHeight);
            _vrSurface.Place(pose);
            _vrFollowing = false;
        }

        bool TryGetHead(out Transform head) {
            PlayerRig rig = _rigs != null ? _rigs.ActiveRig : null;
            head = rig != null ? rig.Head : null;
            return head != null;
        }

        static PanelSettings CreatePanelSettings() {
            var settings = ScriptableObject.CreateInstance<PanelSettings>();
            settings.name = "Player HUD Panel";
            settings.hideFlags = HideFlags.DontSave;
            settings.themeStyleSheet = Resources.Load<ThemeStyleSheet>(ThemeResource);
            settings.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            settings.referenceResolution = ReferenceResolution;
            settings.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            settings.match = ModeAwareCanvas.MatchForOrientation();
            // Under the settings menu (sorting order 100).
            settings.sortingOrder = 10;
            return settings;
        }

        // Interaction prompt

        void Refresh() {
            if (_root == null) return;
            _touch.Relabel();
            foreach (Prompt prompt in _prompts) Refresh(prompt);
            if (_interactor != null) {
                _crosshair.EnableInClassList(Hud + "__crosshair--target", _interactor.Aimed != null && _interactor.Available.Count > 0);
            }
        }

        void Refresh(Prompt prompt) {
            IReadOnlyList<IInteraction> available = prompt.Interactor.Available;
            Interactable target = prompt.Interactor.Aimed;
            // With the virtual joystick every action has a button beside the stick, and the prompt
            // names them. Flat screens act with the right hand.
            bool touch = prompt.Interactor == _interactor && _touch.IsInUse;
            bool combining = false;
            if (prompt.Interactor == _interactor) {
                _touchActions.Clear();
                if (touch) combining = TouchActions.Place(available, prompt.Interactor.Buttons, TouchBindings(), prompt.Interactor.Held != null, _interactor, _touchActions);
                _touch.Show(_interactor, _touchActions);
            }
            bool show = !GameplayInput.IsBlocked && (target != null || available.Count > 0);
            ShowPrompt(prompt.Root, show);
            SetDisplayed(prompt.Footer, show);
            if (!show) return;
            prompt.Name.text = target != null ? target.DisplayName : string.Empty;
            SetDisplayed(prompt.Name, target != null);
            string description = target != null && _showDescription ? target.Description : null;
            prompt.Description.text = description;
            SetDisplayed(prompt.Description, !string.IsNullOrEmpty(description));

            bool tapToInteract = StarterKitSettings.CurrentMode == PlayerMode.PointAndClick;
            SetDisplayed(prompt.Actions, !tapToInteract && available.Count > 0);
            SetDisplayed(prompt.ButtonRow, tapToInteract && available.Count > 0);
            if (tapToInteract) {
                foreach (ActionRow row in prompt.Rows) SetDisplayed(row.Root, false);
                RefreshButtons(prompt, available);
            } else {
                foreach (ActionRow button in prompt.Buttons) SetDisplayed(button.Root, false);
                RefreshRows(prompt, available, touch ? _touchActions : null, combining);
            }
        }

        /// <summary>The buttons the keys and controller buttons stand for, which the virtual joystick's mirror.</summary>
        IReadOnlyList<InteractionButton> TouchBindings() {
            if (_input == null) return TouchActions.DefaultBindings;
            _touchBindings.Clear();
            foreach (InteractorInput.Binding binding in _input.Bindings) _touchBindings.Add(binding.Button);
            return _touchBindings;
        }

        static void ShowPrompt(VisualElement prompt, bool show) {
            bool displayed = prompt.style.display == DisplayStyle.Flex;
            if (show == displayed) return;
            SetDisplayed(prompt, show);
            if (show) FadeIn(prompt, Hud + "__prompt" + Shown);
            else prompt.RemoveFromClassList(Hud + "__prompt" + Shown);
        }

        void RefreshRows(Prompt prompt, IReadOnlyList<IInteraction> available, List<TouchAction> touch, bool combining) {
            // In the order of the bindings, so each key keeps its place in the list; an action no
            // binding runs comes last, without a key.
            // With the virtual joystick, in the order of its buttons, and without keys.
            InteractorInput input = touch == null ? prompt.Input : null;
            prompt.Order.Clear();
            for (int i = 0; i < available.Count; i++) {
                int binding = input != null ? input.BindingOf(i) : touch != null ? touch.FindIndex(a => a.Index == i) : -1;
                // During a touch combination, only list actions that have a touch button.
                if (combining && binding < 0) continue;
                prompt.Order.Add((binding >= 0 ? binding : int.MaxValue, i));
            }
            prompt.Order.Sort();
            int click = input != null && input.UsesMouse ? prompt.Interactor.MouseClickIndex?.Invoke() ?? -1 : -1;

            while (prompt.Rows.Count < available.Count) prompt.Rows.Add(CreateRow(prompt));
            for (int r = 0; r < prompt.Rows.Count; r++) {
                ActionRow row = prompt.Rows[r];
                bool used = r < prompt.Order.Count;
                SetDisplayed(row.Root, used);
                if (!used) continue;

                (int binding, int i) = prompt.Order[r];
                // Key names that are words ("Space", "R Trigger") are translated; letters stay as they are.
                MoveTo(row.Root, IsDrop(prompt, i) ? prompt.DropRow : prompt.Actions);
                TouchAction? button = touch != null && binding != int.MaxValue ? touch[binding] : null;
                SetDisplayed(row.Icon, button != null);
                foreach (TouchIcon icon in s_icons) row.Icon.EnableInClassList(TouchActions.ClassOf(icon), button?.Icon == icon);
                string key = input != null && binding != int.MaxValue ? Localization.Tr(input.GetBindingLabel(binding))
                    : button?.Number > 0 ? button.Value.Number.ToString() : string.Empty;
                row.Key.text = key;
                SetDisplayed(row.Key, !string.IsNullOrEmpty(key));
                SetDisplayed(row.Mouse, i == click);
                row.Label.text = available[i].DisplayName;
                bool blocked = IsBlocked(prompt, available[i]);
                row.Root.EnableInClassList(Hud + "__action--blocked", blocked);
            }
        }

        void RefreshButtons(Prompt prompt, IReadOnlyList<IInteraction> available) {
            while (prompt.Buttons.Count < available.Count) prompt.Buttons.Add(CreateButton(prompt, prompt.Buttons.Count));
            for (int i = 0; i < prompt.Buttons.Count; i++) {
                ActionRow button = prompt.Buttons[i];
                bool used = i < available.Count;
                SetDisplayed(button.Root, used);
                if (!used) continue;
                MoveTo(button.Root, IsDrop(prompt, i) ? prompt.DropRow : prompt.ButtonRow);
                button.Button.text = available[i].DisplayName;
                bool blocked = IsBlocked(prompt, available[i]);
                button.Button.EnableInClassList(Hud + "__button--blocked", blocked);
            }
        }

        static bool IsDrop(Prompt prompt, int index) => prompt.Interactor.Buttons[index] == InteractionButton.Drop;

        static void MoveTo(VisualElement element, VisualElement parent) {
            if (element.parent != parent) parent.Add(element);
        }

        // The hint itself is not shown here: it appears as a message once the player tries the action.
        static bool IsBlocked(Prompt prompt, IInteraction interaction) => TouchActions.IsBlocked(interaction, prompt.Interactor);

        static ActionRow CreateRow(Prompt prompt) {
            var row = new ActionRow { Root = Element(Hud + "__action", prompt.Actions) };
            // A mouse drawn from two boxes: the outline, and its left button filled.
            row.Mouse = Element(Hud + "__mouse", row.Root);
            Element(Hud + "__mouse-left", row.Mouse);
            SetDisplayed(row.Mouse, false);
            row.Icon = Element(Hud + "__row-icon", row.Root);
            SetDisplayed(row.Icon, false);
            row.Key = Text(Hud + "__key", row.Root);
            row.Label = Text(Hud + "__label", row.Root);
            return row;
        }

        static ActionRow CreateButton(Prompt prompt, int index) {
            var button = new Button(() => prompt.Interactor.Interact(index));
            button.AddToClassList(Hud + "__button");
            prompt.ButtonRow.Add(button);
            return new ActionRow { Root = button, Button = button };
        }

        // Messages

        void OnMessage(PlayerMessages.Message message) {
            float until = Time.unscaledTime + message.Duration;
            // The same line again (a hint for a repeated press) stays up longer instead of stacking.
            foreach (MessageView existing in _messages) {
                if (existing.Text != message.Text) continue;
                existing.Until = until;
                return;
            }
            while (_messages.Count >= _maxMessages) Dismiss(_messages[0]);

            VisualElement card = Element(Hud + "__message", _messageStack);
            string tagClass = TagClass(message.Tag);
            if (tagClass != null) card.AddToClassList(tagClass);
            Text(Hud + "__message-text", card).text = message.Text;
            FadeIn(card, Hud + "__message" + Shown);
            _messages.Add(new MessageView { Root = card, Text = message.Text, Until = until });
        }

        void ExpireMessages() {
            for (int i = _messages.Count - 1; i >= 0; i--) {
                if (Time.unscaledTime >= _messages[i].Until) Dismiss(_messages[i]);
            }
        }

        void ClearMessages() {
            for (int i = _messages.Count - 1; i >= 0; i--) Dismiss(_messages[i]);
        }

        void Dismiss(MessageView message) {
            _messages.Remove(message);
            VisualElement card = message.Root;
            card.RemoveFromClassList(Hud + "__message" + Shown);
            // Let the fade-out transition play before removing the card.
            card.schedule.Execute(card.RemoveFromHierarchy).StartingIn(300);
        }

        /// <summary>"Thinking" becomes "lsk-hud__message--thinking"; null for no tag.</summary>
        string TagClass(string tag) {
            if (string.IsNullOrWhiteSpace(tag)) return null;
            _classes.Clear().Append(Hud).Append("__message--");
            foreach (char c in tag.Trim()) {
                if (char.IsLetterOrDigit(c)) _classes.Append(char.ToLowerInvariant(c));
                else if (_classes[^1] != '-') _classes.Append('-');
            }
            return _classes.ToString();
        }

        // Building

        void Build() {
            _root = new VisualElement { name = "Player HUD", pickingMode = PickingMode.Ignore };
            _root.AddToClassList(Hud);
            ApplyTheme();

            _messageStack = Element(Hud + "__messages", _root);
            _crosshair = Element(Hud + "__crosshair", _root);
            _touch = new TouchControlsView(_root);

            // In VR the left hand's prompts are on the left.
            VisualElement anchor = Element(Hud + "__prompt-anchor", _root);
            VisualElement footer = Element(Hud + "__footer", _root);
            if (_leftHand != null && _leftHand != _interactor) _prompts.Add(CreatePrompt(anchor, footer, _leftHand, _leftHand.GetComponent<InteractorInput>()));
            if (_interactor != null) _prompts.Add(CreatePrompt(anchor, footer, _interactor, _input));
        }

        static Prompt CreatePrompt(VisualElement anchor, VisualElement footer, Interactor interactor, InteractorInput input) {
            var prompt = new Prompt { Interactor = interactor, Input = input, Root = Element(Hud + "__prompt", anchor) };
            prompt.Footer = Element(Hud + "__details", footer);
            prompt.Name = Text(Hud + "__name", prompt.Footer);
            prompt.Description = Text(Hud + "__description", prompt.Footer);
            prompt.DropRow = Element(Hud + "__drop", prompt.Footer);
            prompt.Actions = Element(Hud + "__actions", prompt.Root);
            prompt.ButtonRow = Element(Hud + "__buttons", prompt.Root);
            prompt.ButtonRow.pickingMode = PickingMode.Ignore;
            SetDisplayed(prompt.Root, false);
            return prompt;
        }

        void OnCurrentThemeChanged(UiTheme _) => ApplyTheme();

        void ApplyTheme() {
            if (_root != null) UiTheme.Apply(_root, _theme != null ? _theme : UiTheme.Current, "Common", "PlayerHud");
        }

        /// <summary>A child that never takes pointer input, so the HUD does not swallow taps meant for the world.</summary>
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

        /// <summary>Adds <paramref name="shownClass"/> once the element has been laid out, so its transition plays.</summary>
        static void FadeIn(VisualElement element, string shownClass) {
            element.RegisterCallbackOnce<GeometryChangedEvent>(_ => element.AddToClassList(shownClass));
        }
    }
}
