using UnityEngine;
using UnityEngine.UIElements;

namespace Acurati.StarterKit {
    /// <summary>
    /// The <see cref="PlayerHud"/>'s drawing of a <see cref="VirtualJoystickInput"/>: the stick,
    /// resting bottom left until a thumb comes down, the jump and crouch buttons bottom right, and
    /// above them icon buttons to pick up, or to use and drop what is carried, with the name of what
    /// Use does at the bottom centre (also a button). Placed and sized from the screen and its safe area, so they sit under the thumbs in portrait
    /// and landscape alike and clear of notches.
    /// </summary>
    class TouchControlsView {
        const string Hud = "lsk-hud";

        readonly VisualElement _root;
        readonly VisualElement _stick;
        readonly VisualElement _knob;
        readonly Label _jump;
        readonly Label _crouch;
        readonly ActionButton _pickUp;
        readonly ActionButton _use;
        readonly ActionButton _drop;
        readonly ActionButton _useName;
        readonly VisualElement _useNameSlot;

        /// <summary>A button that runs whichever action it was last given.</summary>
        sealed class ActionButton {
            public Label Element;
            public Interactor Interactor;
            public IInteraction Action;

            public void Set(Interactor interactor, int index) {
                Interactor = interactor;
                Action = index >= 0 ? interactor.Available[index] : null;
                Element.style.display = Action != null ? DisplayStyle.Flex : DisplayStyle.None;
                if (Action != null) Element.EnableInClassList(Hud + "__touch-button--blocked", TouchActions.IsBlocked(Action, interactor));
            }
        }

        /// <summary>The input to draw; null hides the controls.</summary>
        public VirtualJoystickInput Input { get; set; }

        /// <summary>Whether the controls are there to be pressed: the joystick's input has control.</summary>
        public bool IsInUse => Input != null && Input.isActiveAndEnabled;

        public TouchControlsView(VisualElement parent) {
            _root = new VisualElement { pickingMode = PickingMode.Ignore };
            _root.AddToClassList(Hud + "__touch");
            parent.Add(_root);

            _stick = Element(Hud + "__stick", _root);
            _knob = Element(Hud + "__knob", _stick);
            _jump = CreateButton(() => Input?.Jump());
            _crouch = CreateButton(() => Input?.ToggleCrouch());
            _pickUp = CreateActionButton("pick-up");
            _use = CreateActionButton("use");
            _drop = CreateActionButton("drop");
            _useNameSlot = Element(Hud + "__use-slot", _root);
            _useName = CreateActionButton(null);
            _useNameSlot.Add(_useName.Element);
            _root.style.display = DisplayStyle.None;
            Relabel();
        }

        /// <summary>Puts the buttons' texts in the current language.</summary>
        public void Relabel() {
            _jump.text = Localization.Tr("Jump");
            _crouch.text = Localization.Tr("Crouch");
        }

        /// <summary>Gives the action buttons their actions; those without one are hidden.</summary>
        public void Show(Interactor interactor, TouchActions actions) {
            _pickUp.Set(interactor, actions.PickUp);
            _use.Set(interactor, actions.Use);
            _drop.Set(interactor, actions.Drop);
            _useName.Set(interactor, actions.Use);
            if (_useName.Action != null) _useName.Element.text = _useName.Action.DisplayName;
        }

        public void Update() {
            // The input is disabled while the player has no control, such as in a cutscene.
            bool show = IsInUse && !GameplayInput.IsBlocked && _root.panel != null;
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

            // Above jump: pick up with empty hands, use in the same place with full ones, drop beside it.
            Vector2 primary = corner + new Vector2(-radius * 1.2f, radius * 3.65f);
            Place(_pickUp.Element, primary, radius * 0.65f);
            Place(_use.Element, primary, radius * 0.65f);
            Place(_drop.Element, corner + new Vector2(-radius * 2.8f, radius * 2.75f), radius * 0.5f);
            PlaceUseName(safe, radius);
        }

        // Between the stick and the buttons; a portrait screen has no room there, so above them.
        void PlaceUseName(Rect safe, float radius) {
            bool portrait = safe.height > safe.width;
            float bottom = safe.yMin + radius * (portrait ? 4.6f : 0.45f);
            float width = portrait ? safe.width * 0.6f : safe.width - radius * 6.8f;
            Vector2 low = ToPanel(new Vector2(safe.center.x, bottom));
            float half = (ToPanel(new Vector2(width, 0f)).x - ToPanel(Vector2.zero).x) * 0.5f;
            IStyle style = _useNameSlot.style;
            style.left = low.x - half;
            style.width = half * 2f;
            style.bottom = _root.layout.height - low.y;
        }

        /// <summary>A screen position in panel units; screen positions count up from the bottom, panel positions down from the top.</summary>
        Vector2 ToPanel(Vector2 screen) => RuntimePanelUtils.ScreenToPanel(_root.panel, new Vector2(screen.x, Screen.height - screen.y));

        /// <summary>An icon button, or with no icon the pill that spells out the Use action.</summary>
        ActionButton CreateActionButton(string icon) {
            var button = new ActionButton();
            // The action is read as the finger lands: the buttons are given others as the player aims.
            button.Element = CreateButton(() => {
                if (button.Action != null) button.Interactor.Interact(button.Action);
            });
            button.Element.style.display = DisplayStyle.None;
            if (icon == null) {
                // The pill fills only as much of its slot as the text needs.
                button.Element.RemoveFromClassList(Hud + "__touch-button");
                button.Element.AddToClassList(Hud + "__use-name");
            } else {
                button.Element.AddToClassList(Hud + "__touch-button--" + icon);
                Element(Hud + "__icon", button.Element).AddToClassList(Hud + "__icon--" + icon);
            }
            return button;
        }

        /// <summary>Centres a round element on a screen position; returns its radius in panel units.</summary>
        float Place(VisualElement element, Vector2 screenCenter, float screenRadius) {
            Vector2 center = ToPanel(screenCenter);
            float radius = ToPanel(new Vector2(screenRadius, 0f)).x - ToPanel(Vector2.zero).x;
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
