using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// A dot on what a VR hand reaches: the point of the target's surface nearest the hand, the same
    /// size on screen at any distance. Hands act on what they are near rather than what a ray points
    /// at, so this is what shows the player which object the trigger will act on.
    /// <see cref="XrPlayerRig"/> adds one to each controller that has an <see cref="Interactor"/>.
    /// </summary>
    public class XrReachCursor : MonoBehaviour {
        [SerializeField] Color _color = new(1f, 0.85f, 0.4f, 0.95f);
        [SerializeField, Range(0.1f, 3f), Tooltip("Radius in degrees, the same at any distance.")]
        float _angularRadius = 0.6f;

        Interactor _interactor;
        Transform _head;
        GameObject _cursor;
        float _tan;

        public void Init(Interactor interactor, Transform head) {
            _interactor = interactor;
            _head = head;
        }

        void Awake() {
            _tan = Mathf.Tan(_angularRadius * Mathf.Deg2Rad);
            _cursor = Reticle.CreatePointer("Reach Cursor", transform, _color);
            _cursor.SetActive(false);
        }

        void OnEnable() => Application.onBeforeRender += Place;

        void OnDisable() {
            Application.onBeforeRender -= Place;
            if (_cursor != null) _cursor.SetActive(false);
        }

        void OnDestroy() {
            if (_cursor != null) Destroy(_cursor);
        }

        void Place() {
            bool show = _interactor != null && _interactor.Aimed != null && !GameplayInput.IsBlocked;
            if (_cursor.activeSelf != show) _cursor.SetActive(show);
            if (!show) return;

            Vector3 point = _interactor.AimPoint;
            Transform head = _head != null ? _head : Camera.main != null ? Camera.main.transform : null;
            Vector3 eyes = head != null ? head.position : point - transform.forward;
            // Facing the eyes, a little off the surface towards them so it is not hidden in it.
            Vector3 toEyes = eyes - point;
            float distance = toEyes.magnitude;
            Vector3 back = distance > 1e-4f ? toEyes / distance : -transform.forward;
            _cursor.transform.SetPositionAndRotation(point + back * 0.005f, Quaternion.LookRotation(-back));
            _cursor.transform.localScale = Vector3.one * (distance * _tan);
        }
    }
}
