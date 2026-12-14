using UnityEngine;

namespace Acurati.Demo {
    /// <summary>
    /// Shows the full or the low detail version of a prop's parts, by enabling one set of renderers and disabling the
    /// other: the low one on the quality level for a device that cannot afford the full one, or as chosen here. The
    /// renderers should not Contribute Global Illumination, or a bake would hold whichever set was on when it was made.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class DetailSwitch : MonoBehaviour {
        public enum Choice { ByQuality, Full, Low }

        [Tooltip("By Quality: low on the quality level named below. Full and Low: that version on every level.")]
        [SerializeField] Choice _detail;
        [Tooltip("The quality level that shows the simpler parts.")]
        [SerializeField] string _lowQuality = "Mobile";
        [SerializeField] Renderer[] _full = new Renderer[0];
        [SerializeField] Renderer[] _low = new Renderer[0];

        public Choice Detail {
            get => _detail;
            set {
                _detail = value;
                Apply();
            }
        }

        /// <summary>Whether the simpler parts are the ones to show.</summary>
        public bool IsLow => _detail == Choice.Low
            || _detail == Choice.ByQuality && QualitySettings.names[QualitySettings.GetQualityLevel()] == _lowQuality;

        void OnEnable() {
            QualitySettings.activeQualityLevelChanged += QualityChanged;
            Apply();
        }

        void OnDisable() => QualitySettings.activeQualityLevelChanged -= QualityChanged;

        void OnValidate() => Apply();

        void QualityChanged(int from, int to) => Apply();

        void Apply() {
            bool low = IsLow;
            foreach (Renderer renderer in _full) {
                if (renderer != null) renderer.enabled = !low;
            }
            foreach (Renderer renderer in _low) {
                if (renderer != null) renderer.enabled = low;
            }
        }
    }
}
