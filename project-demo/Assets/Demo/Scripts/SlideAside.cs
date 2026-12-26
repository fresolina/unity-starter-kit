using System.Collections;
using Acurati.StarterKit;
using UnityEngine;

namespace Acurati.Demo {
    /// <summary>
    /// Something flat that is pushed aside over the floor and back, such as a rug that hides a hatch. It knows whether it lies
    /// aside and how to slide; who may push it, and when, is said by the entries of a <see cref="ConfigurableInteractable"/>
    /// (<see cref="IsAside"/>, <see cref="SetAside"/>). Under a <see cref="Saveable"/> it saves where it lies.
    /// </summary>
    public sealed class SlideAside : MonoBehaviour, ISaveCallbacks {
        [SerializeField, Tooltip("From where it lies in the scene to where it is pushed, in metres, in its parent's directions.")]
        Vector3 _offset = Vector3.right;
        [SerializeField, Tooltip("How far it turns on the way, in degrees.")]
        float _turn = 5f;
        [SerializeField, Min(0.05f)] float _duration = 1.1f;
        [SerializeField, Tooltip("Its mesh, scaled as it slides. A rug modelled with its folds lies flat at a small Y scale, and rises into them.")]
        Transform _model;
        [SerializeField] Vector3 _scaleAside = Vector3.one;
        [SerializeField, Tooltip("Colliders of what lies under it, in use only while it is aside.")]
        Collider[] _uncovered = System.Array.Empty<Collider>();

        Vector3 _position, _scale;
        Quaternion _rotation;
        Coroutine _slide;
        float _share;

        [field: Saved] public bool Aside { get; private set; }
        public bool IsMoving => _slide != null;

        void Awake() {
            _position = transform.localPosition;
            _rotation = transform.localRotation;
            _scale = _model != null ? _model.localScale : Vector3.one;
            Place(0f);
        }

        // A coroutine ends with its object, and must not leave it moving for good.
        void OnDisable() {
            if (_slide != null) SetAsideImmediately(Aside);
        }

        public void SetAside(bool aside) {
            if (aside == Aside) return;
            Aside = aside;
            if (_slide != null) StopCoroutine(_slide);
            _slide = StartCoroutine(Slide(aside ? 1f : 0f));
        }

        /// <summary>Puts it there without sliding, for loading a saved game.</summary>
        public void SetAsideImmediately(bool aside) {
            if (_slide != null) StopCoroutine(_slide);
            _slide = null;
            Aside = aside;
            Place(aside ? 1f : 0f);
        }

        void ISaveCallbacks.OnBeforeSave() { }

        void ISaveCallbacks.OnAfterLoad() => SetAsideImmediately(Aside);

        IEnumerator Slide(float target) {
            float start = _share;
            for (float t = 0f; t < _duration; t += Time.deltaTime) {
                Place(Mathf.Lerp(start, target, Mathf.SmoothStep(0f, 1f, t / _duration)));
                yield return null;
            }
            Place(target);
            _slide = null;
        }

        void Place(float share) {
            _share = share;
            transform.localPosition = _position + _offset * share;
            transform.localRotation = _rotation * Quaternion.Euler(0f, _turn * share, 0f);
            if (_model != null) _model.localScale = Vector3.Lerp(_scale, _scaleAside, share);
            foreach (Collider collider in _uncovered) {
                if (collider != null) collider.enabled = share >= 1f;
            }
        }
    }
}
