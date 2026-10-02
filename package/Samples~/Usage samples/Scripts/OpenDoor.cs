using System.Collections;
using UnityEngine;

namespace Lotec.StarterKit.Samples {
    /// <summary>Swings a door around its hinge: "Open" when closed, "Close" when open.</summary>
    public class OpenDoor : Interaction {
        [SerializeField, Tooltip("Rotates around its own up axis; defaults to this transform.")]
        Transform _hinge;
        [SerializeField] float _openAngle = 100f;
        [SerializeField] float _duration = 0.6f;

        bool _open;
        bool _moving;
        Quaternion _closedRotation;

        public override string DisplayName => _open ? "Close" : "Open";

        void Awake() {
            if (_hinge == null) _hinge = transform;
            _closedRotation = _hinge.localRotation;
        }

        public override bool IsAvailable(Interactor interactor) => !_moving;

        public override void Execute(Interactor interactor) {
            _open = !_open;
            StartCoroutine(Swing(_open ? _closedRotation * Quaternion.Euler(0f, _openAngle, 0f) : _closedRotation));
        }

        IEnumerator Swing(Quaternion target) {
            _moving = true;
            Quaternion start = _hinge.localRotation;
            for (float t = 0f; t < _duration; t += Time.deltaTime) {
                _hinge.localRotation = Quaternion.Slerp(start, target, Mathf.SmoothStep(0f, 1f, t / _duration));
                yield return null;
            }
            _hinge.localRotation = target;
            _moving = false;
        }
    }
}
