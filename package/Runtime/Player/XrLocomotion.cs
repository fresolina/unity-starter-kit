using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;

namespace Lotec.StarterKit {
    /// <summary>
    /// Thumbstick locomotion for an <see cref="XrPlayerRig"/> without any XR interaction SDK:
    /// teleport or smooth walking, and snap or smooth turning, as picked in the VR settings.
    /// Disable this component when the rig brings its own locomotion (XRI's locomotion providers,
    /// Meta's teleport building blocks).
    /// </summary>
    [RequireComponent(typeof(XrPlayerRig))]
    public class XrLocomotion : MonoBehaviour {
        [SerializeField] InputActionProperty _move = new(InputActionFactory.Value("Move", "Vector2",
            InputActionFactory.LeftHand + "/{Primary2DAxis}"));
        [SerializeField] InputActionProperty _turn = new(InputActionFactory.Value("Turn", "Vector2",
            InputActionFactory.RightHand + "/{Primary2DAxis}"));

        [Header("Teleport")]
        [SerializeField, Tooltip("Push the turn stick forward this far to aim a teleport.")]
        float _aimThreshold = 0.7f;
        [SerializeField] float _arcVelocity = 8f;
        [SerializeField] LayerMask _teleportLayers = Physics.DefaultRaycastLayers;
        [SerializeField, Range(0f, 90f)] float _maxSlope = 30f;
        [SerializeField, Tooltip("Only allow landing on the NavMesh, when one is baked.")]
        bool _requireNavMesh;
        [SerializeField, Tooltip("Draws the arc. Created at run time when empty.")]
        LineRenderer _arc;
        [SerializeField] Color _validColor = new(0.3f, 0.8f, 1f);
        [SerializeField] Color _invalidColor = new(1f, 0.3f, 0.3f);
        [SerializeField, Tooltip("Blink to black around a teleport, when a ScreenFader is in the scene. Easier on the stomach.")]
        bool _blinkOnTeleport = true;

        [Header("Snap turn")]
        [SerializeField, Tooltip("Stick deflection that triggers a snap turn.")]
        float _snapThreshold = 0.7f;

        const int ArcSegments = 30;
        const float ArcTimeStep = 0.05f;

        readonly List<Vector3> _arcPoints = new();
        XrPlayerRig _rig;
        bool _aiming;
        bool _snapArmed = true;
        bool _hasTarget;
        Vector3 _target;
        float _verticalVelocity;
        Transform _playerRoot;

        void Awake() {
            _playerRoot = PlayerPhysics.PlayerRoot(this);
            _rig = GetComponent<XrPlayerRig>();
        }

        void OnEnable() {
            InputActionFactory.Enable(_move, _turn);
        }

        void OnDisable() {
            InputActionFactory.Disable(_move, _turn);
            SetArcVisible(false);
            _aiming = false;
        }

        void Update() {
            if (_rig.Head == null) return;
            if (GameplayInput.IsBlocked || !_rig.ControlEnabled) {
                SetArcVisible(false);
                _aiming = false;
                return;
            }

            Vector2 turn = _turn.action.ReadValue<Vector2>();
            bool teleport = StarterKitSettings.Locomotion.Value == VrLocomotion.Teleport;

            if (teleport) UpdateTeleport(turn);
            if (!_aiming) UpdateTurn(turn.x);
            if (!teleport) UpdateSmoothMove(_move.action.ReadValue<Vector2>());
            UpdateBody();
        }

        void UpdateTurn(float x) {
            if (StarterKitSettings.TurnStyle.Value == VrTurnStyle.Smooth) {
                if (Mathf.Abs(x) > 0.15f) _rig.TurnBy(x * StarterKitSettings.SmoothTurnSpeed.Value * Time.deltaTime);
                return;
            }
            if (Mathf.Abs(x) < _snapThreshold * 0.5f) {
                _snapArmed = true;
            } else if (_snapArmed && Mathf.Abs(x) >= _snapThreshold) {
                _snapArmed = false;
                _rig.TurnBy(Mathf.Sign(x) * StarterKitSettings.SnapTurnAngle.Value);
            }
        }

        void UpdateSmoothMove(Vector2 input) {
            Vector3 forward = _rig.Head.forward;
            forward.y = 0f;
            forward.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            Vector3 direction = Vector3.ClampMagnitude(forward * input.y + right * input.x, 1f);
            Vector3 motion = direction * (StarterKitSettings.VrMoveSpeed.Value * Time.deltaTime);

            CharacterController body = _rig.Body;
            if (body != null && body.enabled) {
                _verticalVelocity = body.isGrounded ? -1f : _verticalVelocity + Physics.gravity.y * Time.deltaTime;
                body.Move(motion + Vector3.up * (_verticalVelocity * Time.deltaTime));
            } else if (motion != Vector3.zero) {
                _rig.MoveOrigin(motion);
            }
        }

        /// <summary>Keeps the collider capsule under the head as the player walks around the room.</summary>
        void UpdateBody() {
            CharacterController body = _rig.Body;
            if (body == null) return;
            Vector3 head = body.transform.InverseTransformPoint(_rig.Head.position);
            float height = Mathf.Clamp(head.y + 0.1f, body.radius * 2f, 2.5f);
            body.height = height;
            body.center = new Vector3(head.x, height * 0.5f + body.skinWidth, head.z);
        }

        void UpdateTeleport(Vector2 stick) {
            bool pushing = stick.y >= _aimThreshold && Mathf.Abs(stick.x) < stick.y;
            if (pushing) {
                _aiming = true;
                _hasTarget = ComputeArc(out _target);
                DrawArc(_hasTarget);
                return;
            }
            if (!_aiming) return;

            // Released: jump if the arc ended somewhere valid.
            _aiming = false;
            SetArcVisible(false);
            if (stick.magnitude < 0.3f && _hasTarget) {
                StartCoroutine(TeleportRoutine(_target, PlayerRigYaw()));
            }
            _hasTarget = false;
        }

        System.Collections.IEnumerator TeleportRoutine(Vector3 target, float yaw) {
            ScreenFader fader = _blinkOnTeleport ? ScreenFader.Instance : null;
            if (fader != null) yield return fader.FadeTo(1f, 0.08f);
            _rig.Teleport(target, yaw);
            if (fader != null) yield return fader.FadeTo(0f, 0.15f);
        }

        float PlayerRigYaw() {
            Vector3 forward = _rig.Head.forward;
            forward.y = 0f;
            return forward.sqrMagnitude < 1e-6f ? _rig.Head.eulerAngles.y : Quaternion.LookRotation(forward).eulerAngles.y;
        }

        bool ComputeArc(out Vector3 target) {
            _arcPoints.Clear();
            Transform hand = _rig.PointingHand != null ? _rig.PointingHand : _rig.Head;
            Vector3 position = hand.position;
            Vector3 velocity = hand.forward * _arcVelocity;
            _arcPoints.Add(position);

            for (int i = 0; i < ArcSegments; i++) {
                Vector3 next = position + velocity * ArcTimeStep;
                velocity += Physics.gravity * ArcTimeStep;
                Vector3 step = next - position;
                if (PlayerPhysics.Raycast(new Ray(position, step.normalized), out RaycastHit hit, step.magnitude, _teleportLayers, QueryTriggerInteraction.Ignore, _playerRoot)) {
                    _arcPoints.Add(hit.point);
                    target = hit.point;
                    return IsValidLanding(hit, ref target);
                }
                _arcPoints.Add(next);
                position = next;
            }
            target = default;
            return false;
        }

        bool IsValidLanding(RaycastHit hit, ref Vector3 target) {
            if (Vector3.Angle(hit.normal, Vector3.up) > _maxSlope) return false;
            if (!_requireNavMesh) return true;
            if (!NavMesh.SamplePosition(hit.point, out NavMeshHit navHit, 0.3f, NavMesh.AllAreas)) return false;
            target = navHit.position;
            return true;
        }

        void DrawArc(bool valid) {
            EnsureArc();
            if (_arc == null) return;
            SetArcVisible(true);
            _arc.positionCount = _arcPoints.Count;
            for (int i = 0; i < _arcPoints.Count; i++) _arc.SetPosition(i, _arcPoints[i]);
            Color color = valid ? _validColor : _invalidColor;
            _arc.startColor = color;
            _arc.endColor = color;
        }

        void SetArcVisible(bool visible) {
            if (_arc != null) _arc.enabled = visible;
        }

        void EnsureArc() {
            if (_arc != null) return;
            var go = new GameObject("Teleport Arc");
            go.transform.SetParent(transform, false);
            _arc = go.AddComponent<LineRenderer>();
            _arc.useWorldSpace = true;
            _arc.widthMultiplier = 0.015f;
            _arc.numCapVertices = 4;
            _arc.material = UiTheme.CreateLineMaterial();
            _arc.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _arc.receiveShadows = false;
        }
    }
}
