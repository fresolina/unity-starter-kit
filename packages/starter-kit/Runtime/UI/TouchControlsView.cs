using UnityEngine;
using UnityEngine.UIElements;

namespace Acurati.StarterKit {
    /// <summary>
    /// The <see cref="PlayerHud"/>'s drawing of a <see cref="VirtualJoystickInput"/>: the stick,
    /// resting bottom left until a thumb comes down, and the jump and crouch buttons bottom right.
    /// Placed and sized from the screen and its safe area, so they sit under the thumbs in portrait
    /// and landscape alike and clear of notches.
    /// </summary>
    class TouchControlsView {
        const string Hud = "lsk-hud";

        readonly VisualElement _root;
        readonly VisualElement _stick;
        readonly VisualElement _knob;
        readonly Label _jump;
        readonly Label _crouch;

        /// <summary>The input to draw; null hides the controls.</summary>
        public VirtualJoystickInput Input { get; set; }

        public TouchControlsView(VisualElement parent) {
            _root = new VisualElement { pickingMode = PickingMode.Ignore };
            _root.AddToClassList(Hud + "__touch");
            parent.Add(_root);

            _stick = Element(Hud + "__stick", _root);
            _knob = Element(Hud + "__knob", _stick);
            _jump = CreateButton(() => Input?.Jump());
            _crouch = CreateButton(() => Input?.ToggleCrouch());
            _root.style.display = DisplayStyle.None;
            Relabel();
        }

        /// <summary>Puts the buttons' texts in the current language.</summary>
        public void Relabel() {
            _jump.text = Localization.Tr("Jump");
            _crouch.text = Localization.Tr("Crouch");
        }

        public void Update() {
            // The input is disabled while the player has no control, such as in a cutscene.
            bool show = Input != null && Input.isActiveAndEnabled && !GameplayInput.IsBlocked && _root.panel != null;
            _root.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            if (!show) return;

            float radius = Input.StickRadius;
            Rect safe = Screen.safeArea;
            Vector2 rest = safe.min + Vector2.one * (radius * 1.7f);
            Vector2 center = Input.IsStickHeld ? Input.StickOrigin : rest;
            float panelRadius = Place(_stick, center, radius);
            Vector2 knob = Input.Knob * panelRadius;
            float knobRadius = panelRadius * 0.45f;
            // Inside the ring's border, so measured from the ring's inner corner.
            float border = _stick.resolvedStyle.borderLeftWidth;
            Size(_knob, new Vector2(panelRadius + knob.x - border, panelRadius - knob.y - border), knobRadius);
            _stick.EnableInClassList(Hud + "__stick--held", Input.IsStickHeld);
            _stick.EnableInClassList(Hud + "__stick--sprint", Input.IsSprinting);

            // Jump under the right thumb, crouch beside it towards the middle.
            var corner = new Vector2(safe.xMax, safe.yMin);
            bool canJump = Input.Motor != null && Input.Motor.CanJump;
            _jump.style.display = canJump ? DisplayStyle.Flex : DisplayStyle.None;
            if (canJump) Place(_jump, corner + new Vector2(-radius * 1.2f, radius * 1.9f), radius * 0.65f);
            Place(_crouch, corner + new Vector2(canJump ? -radius * 2.7f : -radius * 1.2f, radius * 0.95f), radius * 0.55f);
            _crouch.EnableInClassList(Hud + "__touch-button--on", Input.Motor != null && Input.Motor.IsCrouching);
        }

        /// <summary>Centres a round element on a screen position; returns its radius in panel units.</summary>
        float Place(VisualElement element, Vector2 screenCenter, float screenRadius) {
            // Screen positions count up from the bottom, panel positions down from the top.
            Vector2 center = RuntimePanelUtils.ScreenToPanel(_root.panel, new Vector2(screenCenter.x, Screen.height - screenCenter.y));
            float radius = RuntimePanelUtils.ScreenToPanel(_root.panel, new Vector2(screenRadius, 0f)).x
                - RuntimePanelUtils.ScreenToPanel(_root.panel, Vector2.zero).x;
            Size(element, center, radius);
            return radius;
        }

        static void Size(VisualElement element, Vector2 center, float radius) {
            IStyle style = element.style;
            style.left = center.x - radius;
            style.top = center.y - radius;
            style.width = style.height = radius * 2f;
            style.borderTopLeftRadius = style.borderTopRightRadius = radius;
            style.borderBottomLeftRadius = style.borderBottomRightRadius = radius;
        }

        // Pressed as the finger lands, not as it lifts, and by any finger while another holds the stick.
        Label CreateButton(System.Action press) {
            var button = new Label();
            button.AddToClassList(Hud + "__touch-button");
            button.RegisterCallback<PointerDownEvent>(_ => press());
            _root.Add(button);
            return button;
        }

        static VisualElement Element(string className, VisualElement parent) {
            var element = new VisualElement { pickingMode = PickingMode.Ignore };
            element.AddToClassList(className);
            parent.Add(element);
            return element;
        }
    }
}
