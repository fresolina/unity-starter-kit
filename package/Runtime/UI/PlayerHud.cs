using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

namespace Lotec.StarterKit {
    /// <summary>
    /// The in-game overlay: a crosshair on desktop, what the player can interact with and how, and
    /// <see cref="PlayerMessages"/>. Desktop and VR list each interaction with the button that
    /// triggers it; point and click shows them as buttons to tap. In VR it floats in front of the
    /// player and follows the head.
    /// </summary>
    [RequireComponent(typeof(ModeAwareCanvas))]
    public class PlayerHud : MonoBehaviour {
        [SerializeField] Interactor _interactor;
        [SerializeField, Tooltip("Supplies key labels. Optional.")]
        InteractorInput _input;
        [SerializeField, Tooltip("Optional; built-in look when empty.")]
        UiTheme _theme;
        [SerializeField] bool _showCrosshair = true;
        [SerializeField] bool _showDescription = true;

        readonly StringBuilder _text = new();
        readonly List<Button> _buttons = new();
        UiBuilder _ui;
        Image _crosshair;
        RectTransform _prompt;
        Text _targetName;
        Text _description;
        Text _actions;
        RectTransform _buttonRow;
        RectTransform _messagePanel;
        Text _message;
        float _messageUntil;
        float _nextLabelRefresh;

        void Awake() {
            if (_interactor == null) _interactor = FindAnyObjectByType<Interactor>();
            if (_input == null && _interactor != null) _input = _interactor.GetComponent<InteractorInput>();
            Build();
        }

        void OnEnable() {
            if (_interactor != null) _interactor.Changed += OnInteractorChanged;
            PlayerMessages.Shown += OnMessage;
            PlayerMessages.Cleared += HideMessage;
            GameplayInput.BlockedChanged += OnBlockedChanged;
            Refresh();
        }

        void OnDisable() {
            if (_interactor != null) _interactor.Changed -= OnInteractorChanged;
            PlayerMessages.Shown -= OnMessage;
            PlayerMessages.Cleared -= HideMessage;
            GameplayInput.BlockedChanged -= OnBlockedChanged;
        }

        void Update() {
            if (_messagePanel.gameObject.activeSelf && Time.unscaledTime >= _messageUntil) HideMessage();

            PlayerMode mode = CurrentMode();
            bool crosshair = _showCrosshair && mode == PlayerMode.Desktop && !GameplayInput.IsBlocked;
            if (_crosshair.gameObject.activeSelf != crosshair) _crosshair.gameObject.SetActive(crosshair);

            // Key labels follow the device used last, so refresh them now and then.
            if (Time.unscaledTime >= _nextLabelRefresh) {
                _nextLabelRefresh = Time.unscaledTime + 0.5f;
                Refresh();
            }
        }

        void OnInteractorChanged(Interactor _) => Refresh();

        void OnBlockedChanged(bool _) => Refresh();

        void OnMessage(PlayerMessages.Message message) {
            _message.text = message.Text;
            _messagePanel.gameObject.SetActive(true);
            _messageUntil = Time.unscaledTime + message.Duration;
        }

        void HideMessage() => _messagePanel.gameObject.SetActive(false);

        void Refresh() {
            if (_interactor == null || _prompt == null) return;
            IReadOnlyList<IInteraction> available = _interactor.Available;
            Interactable target = _interactor.Target;
            bool show = !GameplayInput.IsBlocked && (target != null || available.Count > 0);
            if (_prompt.gameObject.activeSelf != show) _prompt.gameObject.SetActive(show);
            if (!show) return;

            _targetName.text = target != null ? target.DisplayName : string.Empty;
            _targetName.gameObject.SetActive(target != null);
            string description = target != null && _showDescription ? target.Description : null;
            _description.text = description;
            _description.gameObject.SetActive(!string.IsNullOrEmpty(description));

            bool tapToInteract = CurrentMode() == PlayerMode.PointAndClick;
            _actions.gameObject.SetActive(!tapToInteract && available.Count > 0);
            _buttonRow.gameObject.SetActive(tapToInteract && available.Count > 0);
            if (tapToInteract) RefreshButtons(available);
            else RefreshActionText(available);
        }

        void RefreshActionText(IReadOnlyList<IInteraction> available) {
            _text.Clear();
            int keyCount = _input != null ? _input.ActionCount : 0;
            for (int i = 0; i < available.Count; i++) {
                if (_text.Length > 0) _text.Append('\n');
                string key = i < keyCount ? _input.GetBindingLabel(i) : string.Empty;
                if (!string.IsNullOrEmpty(key)) _text.Append('[').Append(key).Append("]  ");
                _text.Append(available[i].DisplayName);
            }
            _actions.text = _text.ToString();
        }

        void RefreshButtons(IReadOnlyList<IInteraction> available) {
            while (_buttons.Count < available.Count) {
                int index = _buttons.Count;
                _buttons.Add(_ui.Button($"Interaction {index}", _buttonRow, string.Empty, () => _interactor.Interact(index), 220f));
            }
            for (int i = 0; i < _buttons.Count; i++) {
                bool used = i < available.Count;
                _buttons[i].gameObject.SetActive(used);
                if (used) _buttons[i].GetComponentInChildren<Text>().text = available[i].DisplayName;
            }
        }

        PlayerMode CurrentMode() {
            PlayerRig rig = _interactor != null ? _interactor.Rig : null;
            return rig != null ? rig.Mode : StarterKitSettings.CurrentMode;
        }

        void Build() {
            _ui = new UiBuilder(_theme);
            var root = (RectTransform)transform;
            UiTheme theme = _ui.Theme;

            _crosshair = _ui.Panel("Crosshair", root, new Color(1f, 1f, 1f, 0.8f));
            _crosshair.raycastTarget = false;
            _crosshair.rectTransform.anchorMin = _crosshair.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
            _crosshair.rectTransform.sizeDelta = new Vector2(6f, 6f);

            // Interaction prompt, below the centre so it never covers what is aimed at.
            _prompt = _ui.Panel("Interaction Prompt", root, theme.HudPanel).rectTransform;
            _prompt.anchorMin = _prompt.anchorMax = _prompt.pivot = new Vector2(0.5f, 0f);
            _prompt.anchoredPosition = new Vector2(0f, 140f);
            int pad = theme.FontSize / 2;
            VerticalLayoutGroup column = _ui.Column(_prompt, 4f, new RectOffset(pad * 2, pad * 2, pad, pad));
            column.childAlignment = TextAnchor.UpperCenter;
            var fitter = _prompt.gameObject.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            _targetName = _ui.Label("Name", _prompt, string.Empty, Mathf.RoundToInt(theme.FontSize * 1.1f), TextAnchor.MiddleCenter);
            _targetName.horizontalOverflow = HorizontalWrapMode.Overflow;
            _description = _ui.Label("Description", _prompt, string.Empty, Mathf.RoundToInt(theme.FontSize * 0.8f), TextAnchor.MiddleCenter, theme.DimText);
            UiBuilder.AddLayout(_description.gameObject, 0f, 0f).preferredWidth = 700f;
            _description.GetComponent<LayoutElement>().preferredHeight = -1f;
            _actions = _ui.Label("Actions", _prompt, string.Empty, anchor: TextAnchor.MiddleCenter);
            _actions.horizontalOverflow = HorizontalWrapMode.Overflow;

            _buttonRow = UiBuilder.CreateRect("Interaction Buttons", _prompt);
            var buttons = _buttonRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            buttons.spacing = 12f;
            buttons.childControlWidth = buttons.childControlHeight = true;
            buttons.childForceExpandWidth = buttons.childForceExpandHeight = false;
            buttons.childAlignment = TextAnchor.MiddleCenter;

            // Messages, above the centre.
            _messagePanel = _ui.Panel("Message", root, theme.HudPanel).rectTransform;
            _messagePanel.anchorMin = _messagePanel.anchorMax = _messagePanel.pivot = new Vector2(0.5f, 1f);
            _messagePanel.anchoredPosition = new Vector2(0f, -160f);
            _ui.Column(_messagePanel, 0f, new RectOffset(pad * 2, pad * 2, pad, pad));
            var messageFitter = _messagePanel.gameObject.AddComponent<ContentSizeFitter>();
            messageFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            messageFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _message = _ui.Label("Text", _messagePanel, string.Empty, anchor: TextAnchor.MiddleCenter);
            _message.horizontalOverflow = HorizontalWrapMode.Overflow;
            _messagePanel.gameObject.SetActive(false);

            _prompt.gameObject.SetActive(false);
            // The HUD is information only; never let it swallow a tap meant for the world.
            foreach (Graphic graphic in GetComponentsInChildren<Graphic>(true)) {
                if (graphic.GetComponentInParent<Button>(true) == null) graphic.raycastTarget = false;
            }
        }
    }
}
