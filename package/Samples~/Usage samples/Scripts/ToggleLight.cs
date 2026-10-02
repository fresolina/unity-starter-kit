using UnityEngine;

namespace Lotec.StarterKit.Samples {
    /// <summary>Switches a light on and off. The offered name follows the state.</summary>
    public class ToggleLight : Interaction {
        [SerializeField] Light _light;

        public override string DisplayName => _light != null && _light.enabled ? "Turn off" : "Turn on";

        void Awake() {
            if (_light == null) _light = GetComponentInChildren<Light>(true);
        }

        public override bool IsAvailable(Interactor interactor) => _light != null;

        public override void Execute(Interactor interactor) => _light.enabled = !_light.enabled;
    }
}
