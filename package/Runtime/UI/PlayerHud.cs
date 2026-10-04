using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UIElements;

namespace Lotec.StarterKit {
    /// <summary>
    /// The in-game overlay, in UI Toolkit: a crosshair on desktop that opens into a ring over
    /// something interactive, a card naming what the player aims at with each action and the key
    /// that triggers it, and <see cref="PlayerMessages"/> as fading cards above the centre. Point and
    /// click shows the actions as buttons to tap. Actions that are offered but not yet possible are
    /// dimmed (<see cref="IExplainedInteraction"/>); what they need is shown as a message once tried.
    /// <para>
    /// The look is <c>Resources/Lotec.StarterKit/Common.uss</c> and <c>PlayerHud.uss</c>; restyle it
    /// with a <see cref="UiTheme"/> (assigned, or <see cref="UiTheme.Current"/>). In VR, where
    /// screen overlays are not drawn, the same panel renders into a texture on a panel that floats
    /// in front of the player, follows the head lazily and draws over walls it reaches into.
    /// </para>
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class PlayerHud : MonoBehaviour {
        public const string ThemeResource = "Lotec.StarterKit/StarterKitTheme";

        [SerializeField] Interactor _interactor;
        [SerializeField, Tooltip("Supplies key labels. Optional.")]
        InteractorInput _input;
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
        static readonly Vector2Int ReferenceResolution = new(1920, 1080);

        sealed class ActionRow {
            public VisualElement Root;
            public Label Key;
            public Label Label;
            public Button Button;
        }

        sealed class MessageView {
            public VisualElement Root;
            public string Text;
            public float Until;
        }

        readonly List<ActionRow> _rows = new();
        readonly List<ActionRow> _buttons = new();
        readonly List<MessageView> _messages = new();
        readonly StringBuilder _classes = new();
        UIDocument _document;
        PanelSettings _panelSettings;
        PlayerRigSwitcher _rigs;
        float _nextLabelRefresh;

        VisualElement _root;
        VisualElement _crosshair;
        VisualElement _prompt;
        Label _targetName;
        Label _description;
        VisualElement _actions;
        VisualElement _buttonRow;
        VisualElement _messageStack;

        // VR: the panel renders into a texture shown on a quad in front of the player.
        RenderTexture _vrTexture;
        GameObject _vrSurface;
        Material _vrMaterial;
        Mesh _vrMesh;
        MeshRenderer _vrQuad;
        GameObject _vrLayer;
        bool _warnedLayerCamera;
        bool _vrFollowing;

        void Awake() {
            if (_interactor == null) _interactor = FindAnyObjectByType<Interactor>();
            if (_input == null && _interactor != null) _input = _interactor.GetComponent<InteractorInput>();
            _document = GetComponent<UIDocument>();
            // The HUD changes its panel per mode, so it works on a copy of any assigned settings asset.
            _panelSettings = _document.panelSettings != null ? Instantiate(_document.panelSettings) : CreatePanelSettings();
            _panelSettings.hideFlags = HideFlags.DontSave;
            _document.panelSettings = _panelSettings;
            Build();
        }

        void OnEnable() {
            if (_interactor != null) _interactor.Changed += OnInteractorChanged;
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
            if (_interactor != null) _interactor.Changed -= OnInteractorChanged;
            PlayerMessages.Shown -= OnMessage;
            PlayerMessages.Cleared -= ClearMessages;
            GameplayInput.BlockedChanged -= OnBlockedChanged;
            PlayerRigSwitcher.InstanceChanged -= BindRigs;
            UiTheme.CurrentChanged -= OnCurrentThemeChanged;
            BindRigs(null);
            if (_vrSurface != null) _vrSurface.SetActive(false);
        }

        void OnDestroy() {
            if (_panelSettings != null) _panelSettings.targetTexture = null;
            Destroy(_panelSettings);
            if (_vrTexture != null) {
                _vrTexture.Release();
                Destroy(_vrTexture);
            }
            if (_vrMaterial != null) Destroy(_vrMaterial);
            if (_vrMesh != null) Destroy(_vrMesh);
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

            bool crosshair = _showCrosshair && StarterKitSettings.CurrentMode == PlayerMode.Desktop && !GameplayInput.IsBlocked;
            SetDisplayed(_crosshair, crosshair);

            // Key labels follow the device used last, so refresh them now and then.
            if (Time.unscaledTime >= _nextLabelRefresh) {
                _nextLabelRefresh = Time.unscaledTime + 0.5f;
                Refresh();
            }
        }

        void LateUpdate() {
            if (_vrSurface != null && _vrSurface.activeSelf) {
                if (TryGetHead(out Transform head)) {
                    HeadFollow.Step(_vrSurface.transform, head, _vrDistance, _vrHeight, _vrFollowAngle, _vrFollowSpeed, ref _vrFollowing);
                }
                UpdateVrPresentation();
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
            if (vr) {
                EnsureVrSurface();
                _panelSettings.targetTexture = _vrTexture;
                _panelSettings.clearColor = true;
                _panelSettings.colorClearValue = Color.clear;
                _panelSettings.match = 1f;
                _panelSettings.referenceResolution = Vector2Int.RoundToInt((Vector2)ReferenceResolution / _vrUiScale);
                _vrSurface.SetActive(true);
                Recenter();
            } else {
                _panelSettings.targetTexture = null;
                _panelSettings.clearColor = false;
                _panelSettings.referenceResolution = ReferenceResolution;
                if (_vrSurface != null) _vrSurface.SetActive(false);
            }
            Refresh();
        }

        /// <summary>In VR, brings the HUD back in front of the player's eyes. Does nothing on flat screens.</summary>
        public void Recenter() {
            if (_vrSurface == null || !_vrSurface.activeSelf || !TryGetHead(out Transform head)) return;
            Pose pose = HeadFollow.Target(head, _vrDistance, _vrHeight);
            _vrSurface.transform.SetPositionAndRotation(pose.position, pose.rotation);
            _vrFollowing = false;
        }

        bool TryGetHead(out Transform head) {
            PlayerRig rig = _rigs != null ? _rigs.ActiveRig : null;
            head = rig != null ? rig.Head : null;
            return head != null;
        }

        void EnsureVrSurface() {
            if (_vrSurface != null) return;
            _vrTexture = new RenderTexture(_vrResolution.x, _vrResolution.y, 0, RenderTextureFormat.ARGB32) {
                name = "Player HUD (VR)",
                hideFlags = HideFlags.DontSave,
            };
            _vrMaterial = ModeAwareCanvas.CreateOnTopMaterial("Player HUD (VR)");
            _vrMaterial.mainTexture = _vrTexture;

            float width = _vrWidth;
            float height = width * _vrResolution.y / _vrResolution.x;
            _vrMesh = CreateQuad(width, height);

            _vrSurface = new GameObject("HUD Surface (VR)") { layer = gameObject.layer };
            _vrSurface.transform.SetParent(transform, false);
            _vrSurface.AddComponent<MeshFilter>().sharedMesh = _vrMesh;
            var surfaceRenderer = _vrSurface.AddComponent<MeshRenderer>();
            surfaceRenderer.sharedMaterial = _vrMaterial;
            surfaceRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            surfaceRenderer.receiveShadows = false;
            surfaceRenderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            surfaceRenderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            _vrQuad = surfaceRenderer;
#if STARTERKIT_COMPOSITION_LAYERS
            _vrLayer = HudCompositionLayer.Create(_vrSurface.transform, _vrTexture, width, height);
#endif
            _vrSurface.SetActive(false);
        }

        /// <summary>
        /// Shows the HUD texture as a compositor overlay layer when one can be drawn (sharper, and
        /// smooth at the headset's refresh rate), and on the in-scene quad otherwise.
        /// </summary>
        void UpdateVrPresentation() {
            bool layer = false;
#if STARTERKIT_COMPOSITION_LAYERS
            layer = _vrLayer != null && HudCompositionLayer.IsAvailable;
            if (layer) {
                PlayerRig rig = _rigs != null ? _rigs.ActiveRig : null;
                if (!HudCompositionLayer.PlacesRelativeTo(rig != null ? rig.Camera : null)) {
                    layer = false;
                    if (!_warnedLayerCamera) {
                        _warnedLayerCamera = true;
                        Debug.LogWarning("[StarterKit] The VR HUD is drawn in the scene, not as a composition layer: XR Composition Layers cached the flat rig's camera before VR started, and would misplace the layer.", this);
                    }
                }
            }
            if (_vrLayer != null && _vrLayer.activeSelf != layer) _vrLayer.SetActive(layer);
#endif
            if (_vrQuad.enabled == layer) _vrQuad.enabled = !layer;
        }

        /// <summary>A quad facing along +Z, with white vertex colours for UI/Default to multiply by.</summary>
        static Mesh CreateQuad(float width, float height) {
            float x = width * 0.5f, y = height * 0.5f;
            var mesh = new Mesh { name = "Player HUD Quad", hideFlags = HideFlags.DontSave };
            mesh.SetVertices(new[] { new Vector3(-x, -y), new Vector3(x, -y), new Vector3(-x, y), new Vector3(x, y) });
            mesh.SetUVs(0, new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) });
            mesh.SetColors(new[] { Color.white, Color.white, Color.white, Color.white });
            mesh.SetTriangles(new[] { 0, 2, 1, 2, 3, 1 }, 0);
            mesh.RecalculateBounds();
            return mesh;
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
            if (_interactor == null || _root == null) return;
            IReadOnlyList<IInteraction> available = _interactor.Available;
            Interactable target = _interactor.Aimed;
            _crosshair.EnableInClassList(Hud + "__crosshair--target", target != null && available.Count > 0);

            bool show = !GameplayInput.IsBlocked && (target != null || available.Count > 0);
            ShowPrompt(show);
            if (!show) return;

            _targetName.text = target != null ? target.DisplayName : string.Empty;
            SetDisplayed(_targetName, target != null);
            string description = target != null && _showDescription ? target.Description : null;
            _description.text = description;
            SetDisplayed(_description, !string.IsNullOrEmpty(description));

            bool tapToInteract = StarterKitSettings.CurrentMode == PlayerMode.PointAndClick;
            SetDisplayed(_actions, !tapToInteract && available.Count > 0);
            SetDisplayed(_buttonRow, tapToInteract && available.Count > 0);
            _actions.EnableInClassList(Hud + "__actions--below-title", target != null);
            if (tapToInteract) RefreshButtons(available);
            else RefreshRows(available);
        }

        void ShowPrompt(bool show) {
            bool displayed = _prompt.style.display == DisplayStyle.Flex;
            if (show == displayed) return;
            SetDisplayed(_prompt, show);
            if (show) FadeIn(_prompt, Hud + "__prompt" + Shown);
            else _prompt.RemoveFromClassList(Hud + "__prompt" + Shown);
        }

        void RefreshRows(IReadOnlyList<IInteraction> available) {
            int keyCount = _input != null ? _input.ActionCount : 0;
            while (_rows.Count < available.Count) _rows.Add(CreateRow());
            for (int i = 0; i < _rows.Count; i++) {
                ActionRow row = _rows[i];
                bool used = i < available.Count;
                SetDisplayed(row.Root, used);
                if (!used) continue;

                string key = i < keyCount ? _input.GetBindingLabel(i) : string.Empty;
                row.Key.text = key;
                SetDisplayed(row.Key, !string.IsNullOrEmpty(key));
                row.Label.text = available[i].DisplayName;
                bool blocked = IsBlocked(available[i]);
                row.Root.EnableInClassList(Hud + "__action--blocked", blocked);
            }
        }

        void RefreshButtons(IReadOnlyList<IInteraction> available) {
            while (_buttons.Count < available.Count) _buttons.Add(CreateButton(_buttons.Count));
            for (int i = 0; i < _buttons.Count; i++) {
                ActionRow button = _buttons[i];
                bool used = i < available.Count;
                SetDisplayed(button.Root, used);
                if (!used) continue;
                button.Button.text = available[i].DisplayName;
                bool blocked = IsBlocked(available[i]);
                button.Button.EnableInClassList(Hud + "__button--blocked", blocked);
            }
        }

        // The hint itself is not shown here: it appears as a message once the player tries the action.
        bool IsBlocked(IInteraction interaction) =>
            interaction is IExplainedInteraction explained && explained.GetMissing(_interactor) != null;

        ActionRow CreateRow() {
            var row = new ActionRow { Root = Element(Hud + "__action", _actions) };
            row.Key = Text(Hud + "__key", row.Root);
            row.Label = Text(Hud + "__label", row.Root);
            return row;
        }

        ActionRow CreateButton(int index) {
            var button = new Button(() => _interactor.Interact(index));
            button.AddToClassList(Hud + "__button");
            _buttonRow.Add(button);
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

            VisualElement anchor = Element(Hud + "__prompt-anchor", _root);
            _prompt = Element(Hud + "__prompt", anchor);
            _targetName = Text(Hud + "__name", _prompt);
            _description = Text(Hud + "__description", _prompt);
            _actions = Element(Hud + "__actions", _prompt);
            _buttonRow = Element(Hud + "__buttons", _prompt);
            _buttonRow.pickingMode = PickingMode.Ignore;
            SetDisplayed(_prompt, false);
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
