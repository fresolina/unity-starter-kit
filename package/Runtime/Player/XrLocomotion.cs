using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Locomotion;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Movement;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Teleportation;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Turning;

namespace Lotec.StarterKit {
    /// <summary>
    /// Drives the XR Interaction Toolkit's locomotion providers from the kit's VR settings: teleport
    /// or smooth walking, snap or smooth turning, speeds and angles. Providers that are switched
    /// off in the settings, or while a menu or cutscene holds the player, are disabled.
    /// <para>
    /// Teleporting needs no teleportation areas in the scene: the right stick pushed forward aims a
    /// parabolic arc at any walkable surface, and releasing it hands the destination to XRI's
    /// <see cref="TeleportationProvider"/>.
    /// </para>
    /// Providers left without input get the kit's default bindings (left stick moves, right stick
    /// turns), so they work without XRI's Starter Assets input actions.
    /// </summary>
    [RequireComponent(typeof(XrPlayerRig))]
    public class XrLocomotion : MonoBehaviour {
        [SerializeField, Tooltip("Defaults to the one under the rig.")]
        ContinuousMoveProvider _move;
        [SerializeField, Tooltip("Defaults to the one under the rig.")]
        SnapTurnProvider _snapTurn;
        [SerializeField, Tooltip("Defaults to the one under the rig.")]
        ContinuousTurnProvider _smoothTurn;
        [SerializeField, Tooltip("Defaults to the one under the rig.")]
        TeleportationProvider _teleport;

        [Header("Teleport")]
        [SerializeField] InputActionProperty _teleportAim = new(InputActionFactory.Value("Teleport Aim", "Vector2",
            InputActionFactory.RightHand + "/{Primary2DAxis}"));
        [SerializeField, Tooltip("Push the stick forward this far to aim a teleport.")]
        float _aimThreshold = 0.7f;
        [SerializeField, Tooltip("The stick counts as let go, and the teleport happens, once it is back within this distance of the centre.")]
        float _releaseThreshold = 0.25f;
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

        const int ArcSegments = 30;
        const float ArcTimeStep = 0.05f;

        readonly List<Vector3> _arcPoints = new();
        XrPlayerRig _rig;
        Transform _playerRoot;
        bool _aiming;
        bool _teleporting;
        bool _hasTarget;
        Vector3 _target;

        void Awake() {
            _playerRoot = PlayerPhysics.PlayerRoot(this);
            _rig = GetComponent<XrPlayerRig>();
            if (_move == null) _move = GetComponentInChildren<ContinuousMoveProvider>(true);
            if (_snapTurn == null) _snapTurn = GetComponentInChildren<SnapTurnProvider>(true);
            if (_smoothTurn == null) _smoothTurn = GetComponentInChildren<ContinuousTurnProvider>(true);
            if (_teleport == null) _teleport = GetComponentInChildren<TeleportationProvider>(true);

            if (_move != null) {
                EnsureInput(_move.leftHandMoveInput, "Move", InputActionFactory.LeftHand + "/{Primary2DAxis}");
                if (_move.forwardSource == null) _move.forwardSource = _rig.Head;
            }
            if (_snapTurn != null) EnsureInput(_snapTurn.rightHandTurnInput, "Snap Turn", InputActionFactory.RightHand + "/{Primary2DAxis}");
            if (_smoothTurn != null) EnsureInput(_smoothTurn.rightHandTurnInput, "Smooth Turn", InputActionFactory.RightHand + "/{Primary2DAxis}");
        }

        void OnEnable() {
            InputActionFactory.Enable(_teleportAim);
            StarterKitSettings.Locomotion.Changed += OnSettingChanged;
            StarterKitSettings.VrMoveSpeed.Changed += OnSettingChanged;
            StarterKitSettings.TurnStyle.Changed += OnSettingChanged;
            StarterKitSettings.SnapTurnAngle.Changed += OnSettingChanged;
            StarterKitSettings.SmoothTurnSpeed.Changed += OnSettingChanged;
            ApplySettings();
        }

        void OnDisable() {
            InputActionFactory.Disable(_teleportAim);
            StarterKitSettings.Locomotion.Changed -= OnSettingChanged;
            StarterKitSettings.VrMoveSpeed.Changed -= OnSettingChanged;
            StarterKitSettings.TurnStyle.Changed -= OnSettingChanged;
            StarterKitSettings.SnapTurnAngle.Changed -= OnSettingChanged;
            StarterKitSettings.SmoothTurnSpeed.Changed -= OnSettingChanged;
            SetArcVisible(false);
            _aiming = false;
        }

        void OnSettingChanged(Setting _) => ApplySettings();

        void ApplySettings() {
            if (_move != null) _move.moveSpeed = StarterKitSettings.VrMoveSpeed.Value;
            if (_snapTurn != null) _snapTurn.turnAmount = StarterKitSettings.SnapTurnAngle.Value;
            if (_smoothTurn != null) _smoothTurn.turnSpeed = StarterKitSettings.SmoothTurnSpeed.Value;
            UpdateProviders();
        }

        void Update() {
            bool control = !GameplayInput.IsBlocked && _rig.ControlEnabled && _rig.Head != null;
            if (control && Teleporting) UpdateTeleport(_teleportAim.action.ReadValue<Vector2>());
            else if (_aiming) CancelAim();
            UpdateProviders();
        }

        bool Teleporting => StarterKitSettings.Locomotion.Value == VrLocomotion.Teleport && _teleport != null;

        /// <summary>Enables the providers the settings ask for, while the player has control.</summary>
        void UpdateProviders() {
            bool control = !GameplayInput.IsBlocked && _rig != null && _rig.ControlEnabled;
            bool smoothTurn = StarterKitSettings.TurnStyle.Value == VrTurnStyle.Smooth;
            // Turning is held while a teleport is aimed: the same stick points the arc.
            bool turn = control && !_aiming;
            SetEnabled(_move, control && !Teleporting);
            SetEnabled(_snapTurn, turn && !smoothTurn);
            SetEnabled(_smoothTurn, turn && smoothTurn);
        }

        static void SetEnabled(Behaviour behaviour, bool value) {
            if (behaviour != null && behaviour.enabled != value) behaviour.enabled = value;
        }

        /// <summary>Gives a provider's input reader a default binding when none was set up in the Inspector.</summary>
        static void EnsureInput(XRInputValueReader<Vector2> reader, string name, string binding) {
            if (reader == null) return;
            bool hasInput = reader.inputSourceMode switch {
                XRInputValueReader.InputSourceMode.InputActionReference => reader.inputActionReference != null,
                XRInputValueReader.InputSourceMode.InputAction => reader.inputAction != null && reader.inputAction.bindings.Count > 0,
                _ => true,
            };
            if (hasInput) return;
            reader.inputSourceMode = XRInputValueReader.InputSourceMode.InputAction;
            reader.inputAction = InputActionFactory.Value(name, "Vector2", binding);
            // The provider may already be enabled, and enables its direct action only then.
            reader.EnableDirectActionIfModeUsed();
        }

        void UpdateTeleport(Vector2 stick) {
            bool pushing = stick.y >= _aimThreshold && Mathf.Abs(stick.x) < stick.y;
            if (!pushing && !_aiming) return;

            // Pulling the stick back cancels the aim.
            if (_aiming && stick.y <= -_aimThreshold) {
                CancelAim();
                return;
            }

            // Keep aiming while the stick springs back: it passes through every value on the way to
            // the centre over a few frames, and only the centre means "let go".
            if (stick.magnitude >= _releaseThreshold) {
                _aiming = true;
                _hasTarget = ComputeArc(out _target);
                DrawArc(_hasTarget);
                return;
            }

            // Released: jump if the arc ended somewhere valid.
            bool jump = _hasTarget;
            CancelAim();
            if (jump && !_teleporting) StartCoroutine(TeleportRoutine(_target));
        }

        void CancelAim() {
            _aiming = false;
            _hasTarget = false;
            SetArcVisible(false);
        }

        IEnumerator TeleportRoutine(Vector3 target) {
            _teleporting = true;
            ScreenFader fader = _blinkOnTeleport ? ScreenFader.Instance : null;
            if (fader != null) yield return fader.FadeTo(1f, 0.08f);
            _teleport.QueueTeleportRequest(new TeleportRequest {
                destinationPosition = target,
                destinationRotation = Quaternion.identity,
                matchOrientation = MatchOrientation.WorldSpaceUp,
                requestTime = Time.time,
            });
            // The provider applies the request on a later frame, after its delay.
            float giveUp = Time.unscaledTime + 1f;
            do yield return null;
            while (_teleport.isLocomotionActive && Time.unscaledTime < giveUp);
            if (fader != null) yield return fader.FadeTo(0f, 0.15f);
            _teleporting = false;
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
            if (_arc == null) _arc = UiTheme.CreateLine("Teleport Arc", transform, 0.015f);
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
    }
}
