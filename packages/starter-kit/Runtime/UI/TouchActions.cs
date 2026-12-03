using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;

namespace Acurati.StarterKit {
    /// <summary>The picture on a virtual joystick's action button, and beside its action in the card.</summary>
    enum TouchIcon {
        PickUp,
        Interact,
        Use,
        Drop,
        Other,
    }

    /// <summary>One of the virtual joystick's action buttons: the action on it and its picture.</summary>
    readonly struct TouchAction {
        public static readonly TouchAction Empty = new(-1, TouchIcon.Use);

        /// <summary>The index into <see cref="Interactor.Available"/>, -1 for an empty place.</summary>
        public readonly int Index;
        public readonly TouchIcon Icon;
        /// <summary>Tells buttons with the same picture apart: 2 on the second "other" one, 0 for none.</summary>
        public readonly int Number;

        public TouchAction(int index, TouchIcon icon, int number = 0) {
            Index = index;
            Icon = icon;
            Number = number;
        }
    }

    /// <summary>
    /// The virtual joystick's action buttons stand for the same buttons as a controller's: each
    /// action goes where <see cref="InteractorInput"/> puts it (<see cref="InteractionButton"/>).
    /// </summary>
    static class TouchActions {
        // From the thumb outwards. Kept readonly arrays, never written.
        static readonly InteractionButton[] s_emptyHanded = { InteractionButton.Interact, InteractionButton.Other, InteractionButton.Use, InteractionButton.Drop };
        static readonly InteractionButton[] s_carrying = { InteractionButton.Use, InteractionButton.Drop, InteractionButton.Interact, InteractionButton.Other };

        /// <summary>The bindings assumed for a player without an <see cref="InteractorInput"/>: its defaults.</summary>
        // Kept: a view of the readonly array above.
        [NoAutoStaticsCleanup]
        public static readonly IReadOnlyList<InteractionButton> DefaultBindings = s_emptyHanded;

        /// <summary>
        /// Fills <paramref name="places"/>, the buttons from the one by the thumb outwards: Interact
        /// there with empty hands; with an item in hand Use there and Drop beside it, Use's place kept
        /// even when it has nothing. An action no binding takes gets an "other" button of its own, so
        /// every action has one.
        /// <para>
        /// While an action brings the held item and the target together
        /// (<see cref="ICombiningInteraction"/>), only those and Drop get buttons: the first by the
        /// thumb.
        /// </para>
        /// </summary>
        /// <param name="available">The actions on offer.</param>
        /// <param name="buttons">The button of each (<see cref="Interactor.Buttons"/>).</param>
        /// <param name="bindings">The button of each binding (<see cref="InteractorInput.Bindings"/>).</param>
        /// <param name="carrying">Whether an item is in the hand.</param>
        /// <param name="interactor">Asked which actions combine.</param>
        /// <returns>Whether some action combines, so that the card lists only the places other than Drop.</returns>
        public static bool Place(IReadOnlyList<IInteraction> available, IReadOnlyList<InteractionButton> buttons,
            IReadOnlyList<InteractionButton> bindings, bool carrying, Interactor interactor, List<TouchAction> places) {
            places.Clear();
            if (carrying && PlaceCombining(available, buttons, interactor, places)) return true;
            var assigned = new int[bindings.Count];
            InteractorInput.Assign(buttons, bindings, assigned);
            int others = 0;
            foreach (InteractionButton button in carrying ? s_carrying : s_emptyHanded) {
                bool found = false;
                for (int b = 0; b < bindings.Count; b++) {
                    if (bindings[b] != button || assigned[b] < 0) continue;
                    Add(assigned[b], button);
                    found = true;
                }
                if (!found && carrying && button == InteractionButton.Use) places.Add(TouchAction.Empty);
            }
            for (int i = 0; i < available.Count; i++) {
                if (System.Array.IndexOf(assigned, i) < 0) Add(i, InteractionButton.Other);
            }
            return false;

            void Add(int index, InteractionButton button) {
                TouchIcon icon = available[index] is Grab ? TouchIcon.PickUp : button switch {
                    InteractionButton.Interact => TouchIcon.Interact,
                    InteractionButton.Use => TouchIcon.Use,
                    InteractionButton.Drop => TouchIcon.Drop,
                    _ => TouchIcon.Other,
                };
                int number = icon == TouchIcon.Other && ++others > 1 ? others : 0;
                places.Add(new TouchAction(index, icon, number));
            }
        }

        static bool PlaceCombining(IReadOnlyList<IInteraction> available, IReadOnlyList<InteractionButton> buttons,
            Interactor interactor, List<TouchAction> places) {
            int drop = -1, others = 0;
            for (int i = 0; i < available.Count; i++) {
                if (buttons[i] == InteractionButton.Drop) {
                    drop = i;
                } else if (available[i] is ICombiningInteraction combining && combining.Combines(interactor)) {
                    if (places.Count == 0) places.Add(new TouchAction(i, buttons[i] == InteractionButton.Use ? TouchIcon.Use : TouchIcon.Interact));
                    else places.Add(new TouchAction(i, TouchIcon.Other, ++others > 1 ? others : 0));
                }
            }
            if (places.Count == 0) return false;
            if (drop >= 0) places.Insert(1, new TouchAction(drop, TouchIcon.Drop));
            return true;
        }

        /// <summary>Whether the action is offered but still misses something.</summary>
        public static bool IsBlocked(IInteraction interaction, Interactor interactor) =>
            interaction is IExplainedInteraction explained && explained.GetMissing(interactor) != null;

        /// <summary>The style class of a picture: "lsk-hud__icon--pick-up".</summary>
        public static string ClassOf(TouchIcon icon) => icon switch {
            TouchIcon.PickUp => "lsk-hud__icon--pick-up",
            TouchIcon.Interact => "lsk-hud__icon--interact",
            TouchIcon.Use => "lsk-hud__icon--use",
            TouchIcon.Drop => "lsk-hud__icon--drop",
            _ => "lsk-hud__icon--other",
        };
    }
}
