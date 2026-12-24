using System;
using Acurati.StarterKit;
using UnityEngine;
using UnityEngine.UIElements;

namespace Acurati.Demo {
    /// <summary>
    /// A board in the world that says what the scene shows, a section per package, in the player's language. The board
    /// itself is a model of its own; this draws the text on a world-space panel at <b>Anchor</b>.
    /// </summary>
    [ExecuteAlways]
    public sealed class FeaturePlaque : MonoBehaviour {
        // Four UI pixels a centimetre, as the surface gallery's signs.
        const float PixelsPerMetre = 400f;

        [Serializable]
        struct Section {
            public string Package;
            public LocalizedText Text;
        }

        [SerializeField, Tooltip("A world-space panel. A copy is used, so the asset stays as it is.")]
        PanelSettings _panelSettings;
        [SerializeField, Tooltip("The middle of the text, facing the way its Z axis points away from.")]
        Transform _anchor;
        [SerializeField, Tooltip("Width and height of the text area in metres.")]
        Vector2 _size = new(2.6f, 2f);
        [SerializeField] LocalizedText _title;
        [SerializeField] Section[] _sections = Array.Empty<Section>();

        PanelSettings _panel;
        UIDocument _document;
        Label _titleLabel;
        Label[] _textLabels;

        void OnEnable() {
            if (_panelSettings == null || _anchor == null) return;
            _panel = Instantiate(_panelSettings);
            _panel.hideFlags = HideFlags.HideAndDontSave;
            LocalizationFonts.Apply(_panel);
            Build();
            Localization.Changed += Fill;
            Fill();
        }

        void OnDisable() {
            Localization.Changed -= Fill;
            if (_document != null) {
                _document.enabled = false;
                Release(_document.gameObject);
            }
            Release(_panel);
            _document = null;
            _panel = null;
        }

        void Build() {
            // On the UI layer, which auto exposure leaves out: a panel is drawn as bright at any exposure, so it is no light to meter.
            var host = new GameObject("Plaque panel") { hideFlags = HideFlags.HideAndDontSave, layer = LayerMask.NameToLayer("UI") };
            host.SetActive(false);
            host.transform.SetParent(_anchor, false);
            // A world-space panel is 100 pixels a unit at scale 1.
            host.transform.localScale = Vector3.one * (100f / PixelsPerMetre);
            _document = host.AddComponent<UIDocument>();
            _document.panelSettings = _panel;
            _document.worldSpaceSizeMode = WorldSpaceSizeMode.Fixed;
            _document.worldSpaceSize = _size * PixelsPerMetre;
            _document.pivot = Pivot.Center;
            host.SetActive(true);

            VisualElement root = _document.rootVisualElement;
            root.pickingMode = PickingMode.Ignore;
            root.style.flexShrink = 0f;
            root.style.justifyContent = Justify.Center;
            root.style.paddingLeft = root.style.paddingRight = 44f;
            root.style.backgroundColor = new Color(0.045f, 0.05f, 0.06f);

            _titleLabel = AddLabel(root, 68f, Color.white, 14f);
            _titleLabel.style.unityTextAlign = TextAnchor.MiddleCenter;
            _textLabels = new Label[_sections.Length];
            for (int i = 0; i < _sections.Length; i++) {
                Label package = AddLabel(root, 42f, new Color(0.91f, 0.77f, 0.42f), 2f);
                package.text = _sections[i].Package;
                package.style.marginTop = 22f;
                _textLabels[i] = AddLabel(root, 31f, new Color(0.88f, 0.89f, 0.9f), 0f);
            }
        }

        static Label AddLabel(VisualElement parent, float fontSize, Color color, float marginBottom) {
            var label = new Label { pickingMode = PickingMode.Ignore };
            label.style.whiteSpace = WhiteSpace.Normal;
            label.style.fontSize = fontSize;
            label.style.color = color;
            label.style.marginBottom = marginBottom;
            parent.Add(label);
            return label;
        }

        void Fill() {
            _titleLabel.text = _title?.Text;
            for (int i = 0; i < _textLabels.Length; i++) _textLabels[i].text = _sections[i].Text?.Text;
        }

        static void Release(UnityEngine.Object target) {
            if (target == null) return;
            if (Application.isPlaying) Destroy(target);
            else DestroyImmediate(target);
        }
    }
}
