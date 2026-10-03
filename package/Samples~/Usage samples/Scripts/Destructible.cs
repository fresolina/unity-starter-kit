using UnityEngine;

namespace Lotec.StarterKit.Samples {
    /// <summary>
    /// Something that can be broken: swaps its intact model for its broken one. With the model's
    /// collider on the intact model, a broken door no longer blocks the way.
    /// </summary>
    public class Destructible : MonoBehaviour {
        [SerializeField, Tooltip("Shown until broken; usually the Model child.")]
        GameObject _intact;
        [SerializeField, Tooltip("Shown once broken: rubble, splinters. Optional.")]
        GameObject _broken;

        public bool IsBroken { get; private set; }

        void Awake() {
            if (_broken != null) _broken.SetActive(false);
        }

        public void Break() {
            if (IsBroken) return;
            IsBroken = true;
            if (_intact != null) _intact.SetActive(false);
            if (_broken != null) _broken.SetActive(true);
        }
    }
}
