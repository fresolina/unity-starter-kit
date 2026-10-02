using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// Draws a short laser from the VR pointing hand to what it points at: an object in the world
    /// or a world-space menu. Shows the player what the trigger will act on.
    /// </summary>
    public class XrPointerRay : MonoBehaviour {
        [SerializeField] XrPlayerRig _rig;
        [SerializeField] float _maxLength = 5f;
        [SerializeField, Tooltip("Length drawn when the ray hits nothing.")]
        float _idleLength = 0.4f;
        [SerializeField] LayerMask _layers = Physics.DefaultRaycastLayers;
        [SerializeField] Color _color = new(1f, 1f, 1f, 0.6f);
        [SerializeField] Color _targetColor = new(0.3f, 0.8f, 1f, 0.9f);
        [SerializeField, Tooltip("Created at run time when empty.")]
        LineRenderer _line;
        Transform _playerRoot;

        void Awake() {
            _playerRoot = PlayerPhysics.PlayerRoot(this);
            if (_rig == null) _rig = GetComponent<XrPlayerRig>();
        }

        void OnDisable() {
            if (_line != null) _line.enabled = false;
        }

        void LateUpdate() {
            Transform hand = _rig != null ? _rig.PointingHand : null;
            if (hand == null || !_rig.ControlEnabled) {
                if (_line != null) _line.enabled = false;
                return;
            }
            EnsureLine();

            Vector3 origin = hand.position;
            Vector3 direction = hand.forward;
            float length = _idleLength;
            bool onTarget = false;
            bool hitSomething = false;

            if (PlayerPhysics.Raycast(new Ray(origin, direction), out RaycastHit hit, _maxLength, _layers, QueryTriggerInteraction.Ignore, _playerRoot)) {
                length = hit.distance;
                hitSomething = true;
                onTarget = hit.collider.GetComponentInParent<Interactable>() != null;
            }
            if (ModeAwareCanvas.RaycastInteractive(new Ray(origin, direction), _maxLength, out float canvasDistance)
                && (!hitSomething || canvasDistance < length)) {
                length = canvasDistance;
                onTarget = true;
            }

            _line.enabled = true;
            _line.positionCount = 2;
            _line.SetPosition(0, origin);
            _line.SetPosition(1, origin + direction * length);
            Color color = onTarget ? _targetColor : _color;
            _line.startColor = color;
            _line.endColor = new Color(color.r, color.g, color.b, onTarget ? color.a : 0f);
        }

        void EnsureLine() {
            if (_line != null) return;
            var go = new GameObject("Pointer Ray");
            go.transform.SetParent(transform, false);
            _line = go.AddComponent<LineRenderer>();
            _line.useWorldSpace = true;
            _line.widthMultiplier = 0.005f;
            _line.material = UiTheme.CreateLineMaterial();
            _line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _line.receiveShadows = false;
        }
    }
}
