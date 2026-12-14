using UnityEngine;

namespace Acurati.Demo {
    /// <summary>
    /// Shows the full or the low detail version of a prop's parts, by enabling one set of renderers and disabling the
    /// other: for a device that cannot afford the full one. The renderers should not Contribute Global Illumination, or a
    /// bake would hold whichever set was on when it was made.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class DetailSwitch : MonoBehaviour {
        [Tooltip("Show the simpler parts.")]
        [SerializeField] bool _lowDetail;
        [SerializeField] Renderer[] _full = new Renderer[0];
        [SerializeField] Renderer[] _low = new Renderer[0];

        public bool LowDetail {
            get => _lowDetail;
            set {
                _lowDetail = value;
                Apply();
            }
        }

        void OnEnable() => Apply();

        void OnValidate() => Apply();

        void Apply() {
            foreach (Renderer renderer in _full) {
                if (renderer != null) renderer.enabled = !_lowDetail;
            }
            foreach (Renderer renderer in _low) {
                if (renderer != null) renderer.enabled = _lowDetail;
            }
        }
    }
}
