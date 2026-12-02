using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;

namespace Acurati.StarterKit {
    /// <summary>
    /// A cursor at the end of an XRI pointer ray, like the Quest's own: a bright dot where the ray
    /// meets a menu (a world-space UI Toolkit panel) or something it can grab, so the player sees
    /// exactly what they point at. It lies on the surface, keeps the same size on screen at any
    /// distance, and hides with the ray's line (while a teleport is aimed, say).
    /// <para>
    /// XRI's line visual has a reticle of its own, but it only counts hits on XRI interactables and
    /// uGUI as valid, so it never shows on a UI Toolkit panel; this cursor covers both. On a
    /// <see cref="VrPanelSurface"/> (the kit's settings menu) it hides: the panel draws the dot
    /// itself. <see cref="XrPlayerRig"/> adds one to each pointer whose line visual has no reticle
    /// assigned.
    /// </para>
    /// </summary>
    [RequireComponent(typeof(XRRayInteractor))]
    public class XrPointerCursor : MonoBehaviour {
        [SerializeField] Color _color = new(1f, 1f, 1f, 0.95f);
        [SerializeField, Range(0.1f, 3f), Tooltip("Radius in degrees, the same at any distance.")]
        float _angularRadius = 0.45f;
        [SerializeField, Tooltip("The eyes, for the constant size. Defaults to the main camera.")]
        Transform _head;

        XRRayInteractor _ray;
        XRInteractorLineVisual _line;
        GameObject _cursor;
        float _tan;

        public void Init(Transform head) => _head = head;

        void Awake() {
            _ray = GetComponent<XRRayInteractor>();
            _line = GetComponent<XRInteractorLineVisual>();
            _tan = Mathf.Tan(_angularRadius * Mathf.Deg2Rad);
            _cursor = Reticle.CreatePointer("Pointer Cursor", transform, _color);
        }

        void OnEnable() => Application.onBeforeRender += Place;

        void OnDisable() {
            Application.onBeforeRender -= Place;
            if (_cursor != null) _cursor.SetActive(false);
        }

        void OnDestroy() {
            if (_cursor != null) Destroy(_cursor);
        }

        /// <summary>Just before rendering, after the controller's final pose, as XRI draws its line.</summary>
        void Place() {
            bool show = TryGetTarget(out Vector3 point, out Vector3 normal);
            if (_cursor.activeSelf != show) _cursor.SetActive(show);
            if (!show) return;

            Transform head = _head != null ? _head : Camera.main != null ? Camera.main.transform : null;
            float distance = head != null ? Vector3.Distance(head.position, point) : 1f;
            // The cursor's forward points into the surface, as XRI orients reticles.
            _cursor.transform.SetPositionAndRotation(point, Quaternion.LookRotation(-normal));
            _cursor.transform.localScale = Vector3.one * (distance * _tan);
        }

        bool TryGetTarget(out Vector3 point, out Vector3 normal) {
            point = default;
            normal = default;
            if (!_ray.isActiveAndEnabled) return false;
            if (_line != null && !_line.isActiveAndEnabled) return false;
            if (!_ray.TryGetHitInfo(out point, out normal, out _, out bool valid)) return false;
            bool hasHit = _ray.TryGetCurrent3DRaycastHit(out RaycastHit hit) && hit.collider != null;
            // A VR panel surface draws its own cursor inside the panel, over which nothing in the
            // scene shows when it is a composition layer.
            if (hasHit && hit.collider.TryGetComponent(out VrPanelSurface _)) return false;
            if (valid) return true;
            // A world-space UI Toolkit panel: its UIDocument owns the collider the ray hit.
            return hasHit && hit.collider.TryGetComponent(out UIDocument _);
        }
    }
}
