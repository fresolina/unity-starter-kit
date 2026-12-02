using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;
using UnityEngine.XR.Interaction.Toolkit.Locomotion;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Movement;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Teleportation;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Turning;

namespace Acurati.StarterKit {
    /// <summary>
    /// Drives the XR Interaction Toolkit's locomotion from the kit's VR settings: teleport or smooth
    /// walking, snap or smooth turning, speeds and angles. Providers that are switched off in the
    /// settings, or while a menu or cutscene holds the player, are disabled.
    /// <para>
    /// Teleporting is XRI's: a projectile <see cref="XRRayInteractor"/> on the interaction layer
    /// <see cref="TeleportLayer"/> aims at a <c>TeleportationArea</c> (filled with the scene's walkable
    /// colliders by <see cref="XrTeleportSurfaces"/>), which hands the destination to the
    /// <see cref="TeleportationProvider"/> when its selection ends. This component only turns the
    /// stick into that selection: pushed forward shows the ray and holds select, let go releases it
    /// (teleport), pulled back cancels it (no teleport).
    /// </para>
    /// Providers left without input get the kit's default bindings (left stick moves, right stick
    /// turns), so they work without XRI's Starter Assets input actions.
    /// </summary>
    [RequireComponent(typeof(XrPlayerRig))]
    public class XrLocomotion : MonoBehaviour {
        /// <summary>The interaction layer teleport rays and areas use (the one XRI's Starter Assets name "Teleport").</summary>
        public const int TeleportLayer = 31;
        public static readonly int TeleportLayerMask = 1 << TeleportLayer;

        [SerializeField, Tooltip("Defaults to the one under the rig.")]
        ContinuousMoveProvider _move;
        [SerializeField, Tooltip("Defaults to the one under the rig.")]
        SnapTurnProvider _snapTurn;
        [SerializeField, Tooltip("Defaults to the one under the rig.")]
        ContinuousTurnProvider _smoothTurn;
        [SerializeField, Tooltip("Defaults to the one under the rig.")]
        TeleportationProvider _teleport;

        [Header("Teleport")]
        [SerializeField, Tooltip("The projectile ray that aims teleports. Defaults to the ray interactor under the rig on the Teleport interaction layer.")]
        XRRayInteractor _teleportRay;
        [SerializeField] InputActionProperty _teleportAim = new(InputActionFactory.Value("Teleport Aim", "Vector2",
            InputActionFactory.RightHand + "/{Primary2DAxis}"));
        [SerializeField, Tooltip("Push the stick forward this far to aim a teleport.")]
        float _aimThreshold = 0.7f;
        [SerializeField, Tooltip("The stick counts as let go, and the teleport happens, once it is back within this distance of the centre.")]
        float _releaseThreshold = 0.25f;
        [SerializeField, Tooltip("Blink to black around a teleport, when a ScreenFader is in the scene. Easier on the stomach. Uses the provider's Delay Time to fade out.")]
        bool _blinkOnTeleport = true;
        [SerializeField, Tooltip("Colour of the marker where the teleport lands. Used when the teleport ray's line visual has no reticle of its own.")]
        Color _reticleColor = new(0.3f, 0.8f, 1f, 0.9f);
        [SerializeField, Min(0.05f), Tooltip("Radius of the landing marker in metres.")]
        float _reticleRadius = 0.25f;

        XrPlayerRig _rig;
        XRInteractorLineVisual _pointerLine;
        bool _aiming;
        readonly AimSelect _select = new();

        /// <summary>Whether <paramref name="interactor"/> is a teleport ray: it interacts on <see cref="TeleportLayer"/> only.</summary>
        public static bool IsTeleportInteractor(XRBaseInteractor interactor) =>
            interactor != null && interactor.interactionLayers.value == TeleportLayerMask;

        void Awake() {
            _rig = GetComponent<XrPlayerRig>();
            if (_move == null) _move = GetComponentInChildren<ContinuousMoveProvider>(true);
            if (_snapTurn == null) _snapTurn = GetComponentInChildren<SnapTurnProvider>(true);
            if (_smoothTurn == null) _smoothTurn = GetComponentInChildren<ContinuousTurnProvider>(true);
            if (_teleport == null) _teleport = GetComponentInChildren<TeleportationProvider>(true);
            if (_teleportRay == null) {
                foreach (XRRayInteractor ray in GetComponentsInChildren<XRRayInteractor>(true)) {
                    if (IsTeleportInteractor(ray)) _teleportRay = ray;
                }
            }

            if (_move != null) {
                EnsureInput(_move.leftHandMoveInput, "Move", InputActionFactory.LeftHand + "/{Primary2DAxis}");
                if (_move.forwardSource == null) _move.forwardSource = _rig.Head;
            }
            if (_snapTurn != null) EnsureInput(_snapTurn.rightHandTurnInput, "Snap Turn", InputActionFactory.RightHand + "/{Primary2DAxis}");
            if (_smoothTurn != null) EnsureInput(_smoothTurn.rightHandTurnInput, "Smooth Turn", InputActionFactory.RightHand + "/{Primary2DAxis}");
            if (_teleportRay != null) {
                // The stick, not a button, selects with the teleport ray.
                _teleportRay.selectInput.bypass = _select;
                // Select while held and on a target: the ray appears with the press, so it only
                // hovers the floor a frame later, after a press-triggered select would have passed.
                _teleportRay.selectActionTrigger = XRBaseInputInteractor.InputTriggerType.State;
                // A landing marker, unless one was assigned on the line visual.
                if (_teleportRay.TryGetComponent(out XRInteractorLineVisual visual) && visual.reticle == null) {
                    visual.AttachCustomReticle(Reticle.CreateTeleport("Teleport Reticle", _teleportRay.transform, _reticleColor, _reticleRadius));
                }
                _teleportRay.gameObject.SetActive(false);
                _pointerLine = PointerLineOf(_teleportRay);
            }
        }

        void OnEnable() {
            InputActionFactory.Enable(_teleportAim);
            StarterKitSettings.Locomotion.Changed += OnSettingChanged;
            StarterKitSettings.VrMoveSpeed.Changed += OnSettingChanged;
            StarterKitSettings.TurnStyle.Changed += OnSettingChanged;
            StarterKitSettings.SnapTurnAngle.Changed += OnSettingChanged;
            StarterKitSettings.SmoothTurnSpeed.Changed += OnSettingChanged;
            if (_teleport != null) _teleport.locomotionStateChanged += OnTeleportStateChanged;
            ApplySettings();
        }

        void OnDisable() {
            InputActionFactory.Disable(_teleportAim);
            StarterKitSettings.Locomotion.Changed -= OnSettingChanged;
            StarterKitSettings.VrMoveSpeed.Changed -= OnSettingChanged;
            StarterKitSettings.TurnStyle.Changed -= OnSettingChanged;
            StarterKitSettings.SnapTurnAngle.Changed -= OnSettingChanged;
            StarterKitSettings.SmoothTurnSpeed.Changed -= OnSettingChanged;
            if (_teleport != null) _teleport.locomotionStateChanged -= OnTeleportStateChanged;
            CancelAim();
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
            else CancelAim();
            UpdateTeleportRay();
            UpdateProviders();
        }

        bool Teleporting => StarterKitSettings.Locomotion.Value == VrLocomotion.Teleport && _teleport != null && _teleportRay != null;

        /// <summary>Enables the providers the settings ask for, while the player has control.</summary>
        void UpdateProviders() {
            bool control = !GameplayInput.IsBlocked && _rig != null && _rig.ControlEnabled;
            bool smoothTurn = StarterKitSettings.TurnStyle.Value == VrTurnStyle.Smooth;
            // Turning is held while a teleport is aimed: the same stick points the ray.
            bool turn = control && !_aiming;
            SetEnabled(_move, control && !Teleporting);
            SetEnabled(_snapTurn, turn && !smoothTurn);
            SetEnabled(_smoothTurn, turn && smoothTurn);
        }

        static void SetEnabled(Behaviour behaviour, bool value) {
            if (behaviour != null && behaviour.enabled != value) behaviour.enabled = value;
        }

        void UpdateTeleport(Vector2 stick) {
            bool pushing = stick.y >= _aimThreshold && Mathf.Abs(stick.x) < stick.y;
            if (pushing) _aiming = true;
            if (!_aiming) return;

            // Pulling the stick back cancels the aim.
            if (stick.y <= -_aimThreshold) {
                CancelAim();
                return;
            }
            // Keep aiming while the stick springs back: it passes through every value on the way to
            // the centre over a few frames, and only the centre means "let go". Releasing the
            // selection is what makes the teleportation area teleport.
            if (stick.magnitude < _releaseThreshold) _aiming = false;
        }

        /// <summary>
        /// Shows the teleport ray while aiming, and keeps it until XRI has ended its selection, which
        /// is when the teleport is requested. Deactivating it earlier would cancel the selection.
        /// </summary>
        void UpdateTeleportRay() {
            _select.Performed = _aiming;
            if (_teleportRay == null) return;
            bool active = _aiming || _teleportRay.hasSelection;
            if (_teleportRay.gameObject.activeSelf != active) _teleportRay.gameObject.SetActive(active);
            // One ray at a time on that hand: the pointer's line hides while the arc shows.
            SetEnabled(_pointerLine, !active);
        }

        /// <summary>Hides the ray at once; a selection in progress is cancelled, so no teleport happens.</summary>
        void CancelAim() {
            _aiming = false;
            _select.Performed = false;
            if (_teleportRay != null && _teleportRay.gameObject.activeSelf) _teleportRay.gameObject.SetActive(false);
            SetEnabled(_pointerLine, true);
        }

        /// <summary>The line of the pointer ray on the same hand as <paramref name="teleportRay"/>, if any.</summary>
        static XRInteractorLineVisual PointerLineOf(XRRayInteractor teleportRay) {
            foreach (XRRayInteractor ray in teleportRay.GetComponentsInParent<XRRayInteractor>(true)) {
                if (!IsTeleportInteractor(ray)) return ray.GetComponent<XRInteractorLineVisual>();
            }
            return null;
        }

        void OnTeleportStateChanged(LocomotionProvider provider, LocomotionState state) {
            ScreenFader fader = _blinkOnTeleport ? ScreenFader.Instance : null;
            if (fader == null) return;
            if (state == LocomotionState.Preparing) StartCoroutine(fader.FadeTo(1f, Mathf.Max(0.01f, _teleport.delayTime)));
            else if (state == LocomotionState.Ended) StartCoroutine(fader.FadeTo(0f, 0.15f));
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

        /// <summary>The teleport ray's select button: held while the stick aims.</summary>
        sealed class AimSelect : IXRInputButtonReader {
            bool _performed;
            int _performedFrame = -1;
            int _completedFrame = -1;

            public bool Performed {
                set {
                    if (value == _performed) return;
                    _performed = value;
                    if (value) _performedFrame = Time.frameCount;
                    else _completedFrame = Time.frameCount;
                }
            }

            public bool ReadIsPerformed() => _performed;
            public bool ReadWasPerformedThisFrame() => _performedFrame == Time.frameCount;
            public bool ReadWasCompletedThisFrame() => _completedFrame == Time.frameCount;
            public float ReadValue() => _performed ? 1f : 0f;

            public bool TryReadValue(out float value) {
                value = ReadValue();
                return _performed;
            }
        }
    }
}
