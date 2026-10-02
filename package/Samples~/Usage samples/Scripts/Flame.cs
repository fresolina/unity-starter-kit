using UnityEngine;

namespace Lotec.StarterKit.Samples {
    /// <summary>Something that burns: a candle or a fireplace. Shows its flame object while lit.</summary>
    public class Flame : MonoBehaviour {
        [SerializeField] GameObject _flame;
        [SerializeField] bool _lit;

        public bool IsLit => _lit;

        void Awake() => Apply();

        public void Toggle() => SetLit(!_lit);

        public void SetLit(bool lit) {
            _lit = lit;
            Apply();
        }

        void Apply() {
            if (_flame != null) _flame.SetActive(_lit);
        }
    }
}
