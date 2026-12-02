using UnityEngine;

namespace Acurati.StarterKit.Samples {
    /// <summary>The flame of a candle or a fireplace. It is lit while its model is active, so the
    /// model's active state in the scene is the flame's starting state.</summary>
    public class Flame : MonoBehaviour {
        [SerializeField] GameObject _model;

        public bool IsLit => _model.activeSelf;

        public void SetLit(bool lit) => _model.SetActive(lit);
    }
}
