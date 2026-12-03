using System.Collections.Generic;

namespace Acurati.StarterKit {
    /// <summary>
    /// Which of the actions on offer get a button of their own beside the virtual joystick, as
    /// indices into <see cref="Interactor.Available"/>, -1 for none.
    /// </summary>
    readonly struct TouchActions {
        public static readonly TouchActions None = new(-1, -1, -1);

        public readonly int PickUp;
        public readonly int Use;
        public readonly int Drop;

        TouchActions(int pickUp, int use, int drop) {
            PickUp = pickUp;
            Use = use;
            Drop = drop;
        }

        public bool Has(int index) => index >= 0 && (index == PickUp || index == Use || index == Drop);

        /// <summary>
        /// Pick up is the first <see cref="Grab"/>, Drop the first action on the drop button. With an
        /// item in hand, Use is the first of the rest that can run now, else the first of the rest:
        /// what the aimed object offers comes first in the list, so "Light stove" at the stove and
        /// "Blow out candle" away from it.
        /// </summary>
        /// <param name="available">The actions on offer, the aimed object's before the held item's.</param>
        /// <param name="buttons">The button of each (<see cref="Interactor.Buttons"/>).</param>
        /// <param name="carrying">Whether an item is in the hand.</param>
        /// <param name="interactor">Asked what each action still misses.</param>
        public static TouchActions Pick(IReadOnlyList<IInteraction> available, IReadOnlyList<InteractionButton> buttons,
            bool carrying, Interactor interactor) {
            int pickUp = -1, drop = -1, ready = -1, blocked = -1;
            for (int i = 0; i < available.Count; i++) {
                if (available[i] is Grab) {
                    if (pickUp < 0) pickUp = i;
                } else if (buttons[i] == InteractionButton.Drop) {
                    if (drop < 0) drop = i;
                } else if (carrying) {
                    if (IsBlocked(available[i], interactor)) {
                        if (blocked < 0) blocked = i;
                    } else if (ready < 0) {
                        ready = i;
                    }
                }
            }
            return new TouchActions(pickUp, ready >= 0 ? ready : blocked, drop);
        }

        /// <summary>Whether the action is offered but still misses something.</summary>
        public static bool IsBlocked(IInteraction interaction, Interactor interactor) =>
            interaction is IExplainedInteraction explained && explained.GetMissing(interactor) != null;
    }
}
