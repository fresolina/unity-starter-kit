using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Lotec.StarterKit {
    /// <summary>
    /// Builds plain uGUI widgets in code, styled by a <see cref="UiTheme"/>. Code-built UI needs no
    /// prefabs, sprites or font assets, which keeps the kit's menus working in any project.
    /// </summary>
    public class UiBuilder {
        public UiBuilder(UiTheme theme) {
            Theme = theme != null ? theme : UiTheme.Default;
            Font = Theme.ResolveFont();
        }

        public UiTheme Theme { get; }
        public Font Font { get; }

        public static RectTransform CreateRect(string name, Transform parent) {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent != null ? parent.gameObject.layer : LayerMask.NameToLayer("UI");
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            return rect;
        }

        public static void Stretch(RectTransform rect, float inset = 0f) {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(inset, inset);
            rect.offsetMax = new Vector2(-inset, -inset);
        }

        public Image Panel(string name, Transform parent, Color color) {
            RectTransform rect = CreateRect(name, parent);
            var image = AddGraphic<Image>(rect);
            image.color = color;
            return image;
        }

        public Text Label(string name, Transform parent, string text, int size = 0, TextAnchor anchor = TextAnchor.MiddleLeft, Color? color = null) {
            RectTransform rect = CreateRect(name, parent);
            var label = AddGraphic<Text>(rect);
            label.font = Font;
            label.fontSize = size > 0 ? size : Theme.FontSize;
            label.color = color ?? Theme.Text;
            label.alignment = anchor;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.raycastTarget = false;
            label.text = text;
            return label;
        }

        public Button Button(string name, Transform parent, string text, UnityAction onClick, float minWidth = 160f) {
            Image background = Panel(name, parent, Color.white);
            var button = background.gameObject.AddComponent<Button>();
            button.colors = ControlColors();
            button.targetGraphic = background;
            if (onClick != null) button.onClick.AddListener(onClick);
            Text label = Label("Label", background.transform, text, anchor: TextAnchor.MiddleCenter);
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            Stretch(label.rectTransform, 8f);
            AddLayout(background.gameObject, minWidth, Theme.FontSize * 2f);
            return button;
        }

        public Toggle Toggle(string name, Transform parent, bool isOn, UnityAction<bool> onChanged) {
            Image box = Panel(name, parent, Color.white);
            var toggle = box.gameObject.AddComponent<Toggle>();
            toggle.colors = ControlColors();
            toggle.targetGraphic = box;
            Image check = Panel("Checkmark", box.transform, Theme.Accent);
            Stretch(check.rectTransform, 8f);
            check.raycastTarget = false;
            toggle.graphic = check;
            toggle.isOn = isOn;
            if (onChanged != null) toggle.onValueChanged.AddListener(onChanged);
            float side = Theme.FontSize * 1.6f;
            AddLayout(box.gameObject, side, side, flexibleWidth: 0f);
            return toggle;
        }

        public Slider Slider(string name, Transform parent, float min, float max, float value, UnityAction<float> onChanged) {
            RectTransform root = CreateRect(name, parent);
            var slider = root.gameObject.AddComponent<Slider>();

            Image track = Panel("Track", root, Theme.Control);
            track.rectTransform.anchorMin = new Vector2(0f, 0.4f);
            track.rectTransform.anchorMax = new Vector2(1f, 0.6f);
            track.rectTransform.offsetMin = track.rectTransform.offsetMax = Vector2.zero;

            RectTransform fillArea = CreateRect("Fill Area", root);
            fillArea.anchorMin = new Vector2(0f, 0.4f);
            fillArea.anchorMax = new Vector2(1f, 0.6f);
            fillArea.offsetMin = fillArea.offsetMax = Vector2.zero;
            Image fill = Panel("Fill", fillArea, Theme.Accent);
            fill.raycastTarget = false;
            fill.rectTransform.offsetMin = fill.rectTransform.offsetMax = Vector2.zero;

            RectTransform handleArea = CreateRect("Handle Area", root);
            Stretch(handleArea);
            float handleWidth = Theme.FontSize * 0.8f;
            handleArea.offsetMin = new Vector2(handleWidth * 0.5f, 0f);
            handleArea.offsetMax = new Vector2(-handleWidth * 0.5f, 0f);
            Image handle = Panel("Handle", handleArea, Color.white);
            handle.rectTransform.sizeDelta = new Vector2(handleWidth, 0f);

            slider.fillRect = fill.rectTransform;
            slider.handleRect = handle.rectTransform;
            slider.targetGraphic = handle;
            slider.colors = ControlColors(Theme.Text, Color.white, Theme.DimText);
            slider.direction = UnityEngine.UI.Slider.Direction.LeftToRight;
            slider.minValue = min;
            slider.maxValue = max;
            slider.SetValueWithoutNotify(value);
            if (onChanged != null) slider.onValueChanged.AddListener(onChanged);
            AddLayout(root.gameObject, 200f, Theme.FontSize * 1.6f, flexibleWidth: 1f);
            return slider;
        }

        public HorizontalLayoutGroup Row(string name, Transform parent, float height, Color? background = null) {
            RectTransform rect = CreateRect(name, parent);
            if (background.HasValue) {
                var image = AddGraphic<Image>(rect);
                image.color = background.Value;
                image.raycastTarget = false;
            }
            var layout = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = Theme.FontSize * 0.5f;
            layout.padding = new RectOffset(16, 16, 4, 4);
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;
            AddLayout(rect.gameObject, 0f, height, flexibleWidth: 1f);
            return layout;
        }

        public VerticalLayoutGroup Column(RectTransform rect, float spacing, RectOffset padding = null) {
            var layout = rect.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = spacing;
            layout.padding = padding ?? new RectOffset(0, 0, 0, 0);
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            return layout;
        }

        /// <summary>A vertical scrolling list; returns the content to add rows to.</summary>
        public RectTransform ScrollList(string name, Transform parent, out ScrollRect scroll) {
            RectTransform root = CreateRect(name, parent);
            scroll = root.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 30f;

            RectTransform viewport = CreateRect("Viewport", root);
            Stretch(viewport);
            viewport.gameObject.AddComponent<RectMask2D>();
            // An invisible graphic lets drags anywhere in the list scroll it.
            var hit = AddGraphic<Image>(viewport);
            hit.color = Color.clear;

            RectTransform content = CreateRect("Content", viewport);
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.offsetMin = content.offsetMax = Vector2.zero;
            Column(content, 6f);
            var fitter = content.gameObject.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            scroll.viewport = viewport;
            scroll.content = content;
            return content;
        }

        /// <summary>
        /// Adds a graphic with the material its canvas needs, so a panel built while a VR menu is open
        /// draws on top like the rest of it.
        /// </summary>
        static T AddGraphic<T>(RectTransform rect) where T : Graphic {
            var graphic = rect.gameObject.AddComponent<T>();
            Material material = ModeAwareCanvas.MaterialFor(rect);
            if (material != null) graphic.material = material;
            return graphic;
        }

        /// <summary>Makes <paramref name="rect"/> as big as its layout content in both directions.</summary>
        public static ContentSizeFitter FitToContent(RectTransform rect) {
            var fitter = rect.gameObject.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            return fitter;
        }

        public static LayoutElement AddLayout(GameObject go, float minWidth, float minHeight, float flexibleWidth = -1f) {
            if (!go.TryGetComponent(out LayoutElement element)) element = go.AddComponent<LayoutElement>();
            element.minWidth = minWidth;
            element.preferredWidth = minWidth;
            element.minHeight = minHeight;
            element.preferredHeight = minHeight;
            element.flexibleWidth = flexibleWidth;
            return element;
        }

        ColorBlock ControlColors() => ControlColors(Theme.Control, Theme.ControlHighlight, Theme.ControlPressed);

        ColorBlock ControlColors(Color normal, Color highlight, Color pressed) {
            ColorBlock colors = ColorBlock.defaultColorBlock;
            colors.normalColor = normal;
            colors.highlightedColor = highlight;
            // Gamepad and VR navigation show the selection; make it as visible as a hover.
            colors.selectedColor = highlight;
            colors.pressedColor = pressed;
            colors.disabledColor = new Color(normal.r, normal.g, normal.b, 0.4f);
            colors.fadeDuration = 0.05f;
            return colors;
        }

        /// <summary>Destroys every child of <paramref name="parent"/>.</summary>
        public static void Clear(Transform parent) {
            for (int i = parent.childCount - 1; i >= 0; i--) {
                GameObject child = parent.GetChild(i).gameObject;
                child.SetActive(false);
                UnityEngine.Object.Destroy(child);
            }
        }
    }
}
