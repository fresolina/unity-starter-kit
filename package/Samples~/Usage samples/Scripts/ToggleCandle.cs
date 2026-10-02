using UnityEngine;

namespace Lotec.StarterKit.Samples {
    /// <summary>
    /// Lights or blows out a candle while it is held. Set its usage to When Held, so it is offered
    /// wherever the player looks rather than only when pointing at the candle.
    /// </summary>
    [RequireComponent(typeof(Flame))]
    public class ToggleCandle : Interaction {
        Flame _flame;

        public override string DisplayName => Flame.IsLit ? "Blow out candle" : "Light candle";

        Flame Flame => _flame != null ? _flame : _flame = GetComponent<Flame>();

        public override void Execute(Interactor interactor) => Flame.SetLit(!Flame.IsLit);
    }
}
