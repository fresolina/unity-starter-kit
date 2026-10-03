using UnityEngine;

namespace Lotec.StarterKit.Samples {
    /// <summary>
    /// Keeps something shut until it is unlocked. Knows nothing about doors: put it next to a
    /// <see cref="Door"/>, a chest or a gate, and let the interactions check <see cref="IsLocked"/>.
    /// </summary>
    public class Lock : MonoBehaviour {
        [SerializeField] bool _locked = true;
        [SerializeField, Tooltip("The key that fits. Empty: any key.")]
        Key _key;

        public bool IsLocked => _locked;

        public bool Fits(Key key) => key != null && (_key == null || _key == key);

        public void Unlock() => _locked = false;
        public void LockAgain() => _locked = true;
    }
}
