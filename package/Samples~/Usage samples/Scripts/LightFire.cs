using UnityEngine;

namespace Lotec.StarterKit.Samples {
    /// <summary>
    /// Lights a fireplace, but only with a lit candle in hand: an interaction that depends on what
    /// the player holds. The same pattern as The Cabin's fireplace.
    /// </summary>
    [RequireComponent(typeof(Flame))]
    public class LightFire : Interaction {
        Flame _fire;

        Flame Fire => _fire != null ? _fire : _fire = GetComponent<Flame>();

        public override bool IsAvailable(Interactor interactor) =>
            !Fire.IsLit && (StarterKitSettings.ShowUnavailableActions.Value || HoldsLitFlame(interactor));

        public override void Execute(Interactor interactor) {
            if (!HoldsLitFlame(interactor)) {
                if (!SampleSettings.HardcoreMode.Value) PlayerMessages.Show("I need something burning to light it with.");
                return;
            }
            Fire.SetLit(true);
        }

        static bool HoldsLitFlame(Interactor interactor) =>
            interactor.Grabber != null && interactor.Grabber.TryGetHeld(out Flame held) && held.IsLit;
    }
}
