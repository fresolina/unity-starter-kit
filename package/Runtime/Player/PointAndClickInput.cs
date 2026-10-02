using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace Lotec.StarterKit {
    /// <summary>
    /// Tap or click control of a <see cref="CharacterMotor"/>, for web and mobile: tap the floor to
    /// walk there, tap an <see cref="Interactable"/> to walk up to it and select it, drag to look.
    /// Paths follow a baked NavMesh when there is one and go straight otherwise.
    /// </summary>
    public class PointAndClickInput : MonoBehaviour {
        [SerializeField] CharacterMotor _motor;
        [SerializeField, Tooltip("Selects tapped interactables. Optional.")]
        Interactor _interactor;

        [SerializeField] InputActionProperty _point = new(InputActionFactory.PassThrough("Point", "Vector2", "<Pointer>/position"));
        [SerializeField] InputActionProperty _press = new(InputActionFactory.Button("Press", "<Pointer>/press"));

        [Header("Tapping")]
        [SerializeField, Tooltip("Movement in pixels, relative to a 1080 pixel high screen, that turns a tap into a drag.")]
        float _dragThreshold = 20f;
        [SerializeField, Tooltip("Longest press, in seconds, that still counts as a tap.")]
        float _maxTapDuration = 0.6f;
        [SerializeField] float _maxTapDistance = 50f;
        [SerializeField] LayerMask _tapLayers = Physics.DefaultRaycastLayers;
        [SerializeField, Range(0f, 90f), Tooltip("Steepest surface, in degrees, the player can be sent to.")]
        float _maxWalkableSlope = 45f;

        [Header("Walking")]
        [SerializeField, Tooltip("Within this distance the destination counts as reached.")]
        float _arrivalDistance = 0.15f;
        [SerializeField, Tooltip("How far a tap may land from the NavMesh and still be walked to.")]
        float _navMeshSnapDistance = 1f;
        [SerializeField, Tooltip("Shown at the destination while walking. Optional.")]
        GameObject _destinationMarker;

        readonly List<Vector3> _path = new();
        NavMeshPath _navPath;
        int _pathIndex;
        Vector2 _pressStart;
        Vector2 _lastPointer;
        float _pressTime;
        bool _pressing;
        bool _dragging;
        bool _pressStartedOverUi;
        Interactable _walkTarget;
        float _stuckTimer;
        Vector3 _lastPosition;
        Transform _playerRoot;

        public bool IsWalking => _pathIndex < _path.Count;
        public Vector3 Destination => _path.Count > 0 ? _path[^1] : transform.position;

        void Awake() {
            _playerRoot = PlayerPhysics.PlayerRoot(this);
            if (_motor == null) _motor = GetComponent<CharacterMotor>();
            // The marker stays where it was put, not on the walking player.
            if (_destinationMarker != null) {
                // A prefab asset is instantiated; a scene object is used as it is.
                if (!_destinationMarker.scene.IsValid()) _destinationMarker = Instantiate(_destinationMarker);
                _destinationMarker.transform.SetParent(null, true);
                _destinationMarker.SetActive(false);
            }
        }

        void OnDestroy() {
            if (_destinationMarker != null) Destroy(_destinationMarker);
        }

        void OnEnable() {
            InputActionFactory.Enable(_point, _press);
        }

        void OnDisable() {
            InputActionFactory.Disable(_point, _press);
            Stop();
            _pressing = false;
        }

        void Update() {
            if (_motor == null) return;
            if (GameplayInput.IsBlocked) {
                _pressing = false;
                return;
            }
            UpdatePointer();
            UpdateWalking();
        }

        void UpdatePointer() {
            Vector2 pointer = _point.action.ReadValue<Vector2>();
            InputAction press = _press.action;

            if (press.WasPressedThisFrame()) {
                _pressing = true;
                _dragging = false;
                _pressStart = _lastPointer = pointer;
                _pressTime = Time.unscaledTime;
                _pressStartedOverUi = IsPointerOverUi();
            }
            if (!_pressing) return;

            if (!_pressStartedOverUi) {
                float threshold = _dragThreshold * Screen.height / 1080f;
                if (!_dragging && (pointer - _pressStart).sqrMagnitude > threshold * threshold) _dragging = true;
                if (_dragging) Drag(pointer - _lastPointer);
            }
            _lastPointer = pointer;

            if (press.WasReleasedThisFrame() || !press.IsPressed()) {
                _pressing = false;
                bool tap = !_dragging && !_pressStartedOverUi && Time.unscaledTime - _pressTime <= _maxTapDuration;
                if (tap) Tap(pointer);
            }
        }

        void Drag(Vector2 delta) {
            // Dragging the world: moving right turns left, as on a touch map.
            float degreesPerPixel = StarterKitSettings.DragLookSpeed.Value / Mathf.Max(1, Screen.height);
            float pitch = -delta.y * degreesPerPixel;
            if (StarterKitSettings.InvertY.Value) pitch = -pitch;
            _motor.Look(-delta.x * degreesPerPixel, pitch);
        }

        /// <summary>Acts on a tap at a screen position, as if the player had tapped there.</summary>
        public void Tap(Vector2 screenPosition) {
            Camera camera = _motor.Head != null ? _motor.Head.GetComponentInChildren<Camera>() : Camera.main;
            if (camera == null) camera = Camera.main;
            if (camera == null) return;

            Ray ray = camera.ScreenPointToRay(screenPosition);
            if (!PlayerPhysics.Raycast(ray, out RaycastHit hit, _maxTapDistance, _tapLayers, QueryTriggerInteraction.Ignore, _playerRoot)) return;

            Interactable interactable = hit.collider.GetComponentInParent<Interactable>();
            if (interactable != null && _interactor != null) {
                if (_interactor.IsInReach(interactable)) {
                    Stop();
                    _interactor.Select(interactable);
                } else {
                    _interactor.Select(null);
                    _walkTarget = interactable;
                    WalkTo(hit.point);
                }
                return;
            }

            if (Vector3.Angle(hit.normal, Vector3.up) <= _maxWalkableSlope) {
                _walkTarget = null;
                _interactor?.Select(null);
                WalkTo(hit.point);
            }
        }

        /// <summary>Walks to a world position, along the NavMesh when one is baked there.</summary>
        public bool WalkTo(Vector3 destination) {
            _path.Clear();
            _pathIndex = 0;
            Vector3 start = transform.position;

            if (NavMesh.SamplePosition(destination, out NavMeshHit end, _navMeshSnapDistance, NavMesh.AllAreas)
                && NavMesh.SamplePosition(start, out NavMeshHit begin, _navMeshSnapDistance, NavMesh.AllAreas)) {
                _navPath ??= new NavMeshPath();
                NavMeshPath navPath = _navPath;
                if (NavMesh.CalculatePath(begin.position, end.position, NavMesh.AllAreas, navPath)
                    && navPath.status != NavMeshPathStatus.PathInvalid) {
                    Vector3[] corners = navPath.corners;
                    // The first corner is where the player already stands.
                    for (int i = 1; i < corners.Length; i++) _path.Add(corners[i]);
                }
            }
            if (_path.Count == 0) _path.Add(destination);

            _stuckTimer = 0f;
            _lastPosition = start;
            ShowMarker(true);
            return true;
        }

        public void Stop() {
            _path.Clear();
            _pathIndex = 0;
            _walkTarget = null;
            ShowMarker(false);
        }

        void UpdateWalking() {
            if (!IsWalking) return;

            if (_walkTarget != null && _interactor != null && _interactor.IsInReach(_walkTarget)) {
                Interactable target = _walkTarget;
                Stop();
                _interactor.Select(target);
                return;
            }

            Vector3 toCorner = _path[_pathIndex] - transform.position;
            toCorner.y = 0f;
            float distance = toCorner.magnitude;
            if (distance <= _arrivalDistance) {
                _pathIndex++;
                if (!IsWalking) {
                    ArriveAtEnd();
                }
                return;
            }

            // Slow down for the last corner instead of overshooting it.
            bool last = _pathIndex == _path.Count - 1;
            float scale = last ? Mathf.Clamp01(distance / 0.5f) : 1f;
            _motor.MoveWorld(toCorner / distance * Mathf.Max(scale, 0.3f));

            // Give up when blocked: nothing on the path moves the player for a second.
            if ((transform.position - _lastPosition).sqrMagnitude < 0.0001f) {
                _stuckTimer += Time.deltaTime;
                if (_stuckTimer > 1f) ArriveAtEnd();
            } else {
                _stuckTimer = 0f;
            }
            _lastPosition = transform.position;
        }

        void ArriveAtEnd() {
            Interactable target = _walkTarget;
            Stop();
            if (target != null && _interactor != null && _interactor.IsInReach(target)) _interactor.Select(target);
        }

        void ShowMarker(bool show) {
            if (_destinationMarker == null) return;
            _destinationMarker.SetActive(show);
            if (show) _destinationMarker.transform.position = Destination;
        }

        static bool IsPointerOverUi() {
            EventSystem eventSystem = EventSystem.current;
            return eventSystem != null && eventSystem.IsPointerOverGameObject();
        }
    }
}
