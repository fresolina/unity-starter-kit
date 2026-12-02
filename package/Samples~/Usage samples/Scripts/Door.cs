using System.Collections;
using UnityEngine;

namespace Acurati.StarterKit.Samples {
    /// <summary>
    /// A door's behaviour and nothing else: it knows whether it is open and how to swing. Who opens
    /// it — the player through a <see cref="ConfigurableInteractable"/> entry, a pressure plate, a
    /// cutscene, a save game being loaded — is not its concern. Under a <see cref="Saveable"/> it
    /// saves whether it is open, and a load puts it there without swinging.
    /// </summary>
    public class Door : MonoBehaviour, ISaveCallbacks {
        [SerializeField, Tooltip("Rotates around its own up axis; defaults to this transform.")]
        Transform _hinge;
        [SerializeField] float _openAngle = 100f;
        [SerializeField] float _duration = 0.6f;

        Quaternion _closedRotation;
        Coroutine _swing;

        [field: Saved] public bool IsOpen { get; private set; }
        public bool IsMoving => _swing != null;

        void Awake() {
            if (_hinge == null) _hinge = transform;
            _closedRotation = _hinge.localRotation;
        }

        public void Open() => SetOpen(true);
        public void Close() => SetOpen(false);
        public void Toggle() => SetOpen(!IsOpen);

        public void SetOpen(bool open) {
            if (open == IsOpen && !IsMoving) return;
            IsOpen = open;
            if (_swing != null) StopCoroutine(_swing);
            _swing = StartCoroutine(Swing(RotationFor(open)));
        }

        /// <summary>Jumps to a state without animating, for loading a saved game.</summary>
        public void SetOpenImmediately(bool open) {
            if (_swing != null) StopCoroutine(_swing);
            _swing = null;
            IsOpen = open;
            _hinge.localRotation = RotationFor(open);
        }

        void ISaveCallbacks.OnBeforeSave() { }

        void ISaveCallbacks.OnAfterLoad() => SetOpenImmediately(IsOpen);

        Quaternion RotationFor(bool open) => open ? _closedRotation * Quaternion.Euler(0f, _openAngle, 0f) : _closedRotation;

        IEnumerator Swing(Quaternion target) {
            Quaternion start = _hinge.localRotation;
            for (float t = 0f; t < _duration; t += Time.deltaTime) {
                _hinge.localRotation = Quaternion.Slerp(start, target, Mathf.SmoothStep(0f, 1f, t / _duration));
                yield return null;
            }
            _hinge.localRotation = target;
            _swing = null;
        }
    }
}
