using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.UIElements;

namespace Acurati.StarterKit {
    /// <summary>
    /// The <see cref="PlayerHud"/>'s drawing of a <see cref="VirtualJoystickInput"/>: the stick,
    /// resting bottom left until a thumb comes down, the jump and crouch buttons bottom right, and
    /// above them an icon button for each action on offer (<see cref="TouchActions"/>), whose names
    /// are in the HUD's card. Placed and sized from the screen and its safe area, so they sit under the thumbs in portrait
    /// and landscape alike and clear of notches.
    /// </summary>
    [AutoStaticsCleanup]
    partial class TouchControlsView {
        const string Hud = "lsk-hud";

        readonly VisualElement _root;
        readonly VisualElement _stick;
        readonly VisualElement _knob;
        readonly Label _jump;
        readonly Label _crouch;
        readonly List<ActionButton> _actions = new();

        /// <summary>A button that runs whichever action it was last given.</summary>
        sealed class ActionButton {
            public Label Element;
            public VisualElement Icon;
            public Label Number;
            public Interactor Interactor;
            public IInteraction Action;

            public void Set(Interactor interactor, TouchAction action) {
                Interactor = interactor;
                Action = action.Index >= 0 ? interactor.Available[action.Index] : null;
                Element.style.display = Action != null ? DisplayStyle.Flex : DisplayStyle.None;
                if (Action == null) return;
                foreach (TouchIcon icon in s_icons) {
                    Icon.EnableInClassList(TouchActions.ClassOf(icon), icon == action.Icon);
                }
                Element.EnableInClassList(Hud + "__touch-button--main", action.Icon is TouchIcon.PickUp or TouchIcon.Interact or TouchIcon.Use);
                Number.text = action.Number > 0 ? action.Number.ToString() : string.Empty;
                Element.EnableInClassList(Hud + "__touch-button--blocked", TouchActions.IsBlocked(Action, interactor));
            }
        }

        // Kept: an enum's values only change with the code.
        [NoAutoStaticsCleanup]
        static readonly TouchIcon[] s_icons = (TouchIcon[])System.Enum.GetValues(typeof(TouchIcon));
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

            _root.style.display = DisplayStyle.None;
            Relabel();
        }

        /// <summary>Puts the buttons' texts in the current language.</summary>
        public void Relabel() {
            _jump.text = Localization.Tr("Jump");
            _crouch.text = Localization.Tr("Crouch");
        }

        /// <summary>Gives the action buttons their actions, from the one by the thumb outwards; those without one are hidden.</summary>
        public void Show(Interactor interactor, IReadOnlyList<TouchAction> actions) {
            while (_actions.Count < actions.Count) _actions.Add(CreateActionButton());
            for (int i = 0; i < _actions.Count; i++) {
                _actions[i].Set(interactor, i < actions.Count ? actions[i] : TouchAction.Empty);
            }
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

            // Above jump, zigzagging upwards: the first by the thumb, the second towards the middle.
            for (int i = 0; i < _actions.Count; i++) {
                bool inner = i % 2 == 1;
                float height = 3.65f + i / 2 * 1.6f - (inner ? 0.9f : 0f);
                Place(_actions[i].Element, corner + new Vector2(radius * (inner ? -2.8f : -1.2f), radius * height), radius * (i == 0 ? 0.65f : 0.5f));
            }
        }
        /// <summary>A screen position in panel units; screen positions count up from the bottom, panel positions down from the top.</summary>
        Vector2 ToPanel(Vector2 screen) => RuntimePanelUtils.ScreenToPanel(_root.panel, new Vector2(screen.x, Screen.height - screen.y));

        ActionButton CreateActionButton() {
            var button = new ActionButton();
            // The action is read as the finger lands: the buttons are given others as the player aims.
            button.Element = CreateButton(() => {
                if (button.Action != null) button.Interactor.Interact(button.Action);
            });
            button.Element.style.display = DisplayStyle.None;
            button.Icon = Element(Hud + "__icon", button.Element);
            button.Number = new Label { pickingMode = PickingMode.Ignore };
            button.Number.AddToClassList(Hud + "__touch-number");
            button.Element.Add(button.Number);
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
