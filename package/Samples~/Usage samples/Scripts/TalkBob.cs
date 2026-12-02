using UnityEngine;

namespace Acurati.StarterKit.Samples {
    /// <summary>
    /// A talk animation for a character without an animated model: its model bobs while it speaks,
    /// and hops on a "Yell" gesture. Put it next to the <see cref="DialogueActor"/>; a rigged character
    /// would play its talk clips here instead.
    /// </summary>
    public class TalkBob : MonoBehaviour, ITalkAnimator {
        [SerializeField, Tooltip("What bobs: the Model child.")]
        Transform _model;
        [SerializeField, Tooltip("Metres up and down.")]
        float _height = 0.03f;
        [SerializeField, Tooltip("Bobs per second.")]
        float _speed = 7f;

        Vector3 _rest;
        bool _talking;
        float _amplitude;

        void Awake() {
            if (_model == null && transform.childCount > 0) _model = transform.GetChild(0);
            if (_model != null) _rest = _model.localPosition;
        }

        public void BeginTalking(string gesture) {
            _talking = true;
            _amplitude = gesture == "Yell" ? _height * 4f : _height;
        }

        public void EndTalking() {
            _talking = false;
            if (_model != null) _model.localPosition = _rest;
        }

        void Update() {
            if (!_talking || _model == null) return;
            _model.localPosition = _rest + Vector3.up * (Mathf.Abs(Mathf.Sin(Time.time * _speed)) * _amplitude);
        }
    }
}
