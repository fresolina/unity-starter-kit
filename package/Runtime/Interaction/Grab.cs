namespace Lotec.StarterKit {
    /// <summary>Picks the interactable up into the player's <see cref="Grabber"/>.</summary>
    public class Grab : Interaction {
        public override string DisplayName => $"Pick up {Interactable.DisplayName}";

        public override bool IsAvailable(Interactor interactor) =>
            interactor.Grabber != null && !interactor.Grabber.IsHolding;

        public override void Execute(Interactor interactor) => interactor.Grabber.Grab(Interactable);
    }
}
