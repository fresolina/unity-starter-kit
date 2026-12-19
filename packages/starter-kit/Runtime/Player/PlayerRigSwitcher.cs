using System;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// Owns the player's rigs and keeps the one for the current <see cref="PlayerMode"/> active:
    /// VR while a headset is running, point and click on touch devices, desktop otherwise, unless
    /// the control mode setting says differently. Switching carries the player's position over,
    /// so putting a headset on mid-game continues where the flat player stood.
    /// <para>
    /// A game can also name the rig itself with <see cref="Use"/>, whatever the mode: that is how
    /// the player gets into a vehicle (a <see cref="VehicleRig"/>) and back out.
    /// </para>
    /// </summary>
    [AutoStaticsCleanup]
    [DefaultExecutionOrder(-100)]
    public partial class PlayerRigSwitcher : MonoBehaviour {
        [SerializeField, Tooltip("The rigs to choose from. Defaults to every PlayerRig below this object.")]
        PlayerRig[] _rigs;
        [SerializeField, Tooltip("Seconds between checks for a headset being connected or removed.")]
        float _xrPollInterval = 0.5f;
        [SerializeField, Tooltip("At start, seconds to wait for a headset that is still starting before choosing a rig. Starting flat and switching to VR a moment later would show the flat view first, and some packages cache the camera they see first (XR Composition Layers).")]
        float _xrStartWait = 3f;

        PlayerRig _activeRig;
        PlayerRig _explicitRig;
        PlayerMode? _forcedMode;
        float _nextPoll;
        bool _lastXrRunning;
        float _waitForXrUntil = -1f;

        /// <summary>The switcher in the scene; the player is expected to be unique.</summary>
        public static PlayerRigSwitcher Instance { get; private set; }

        /// <summary>
        /// Raised when <see cref="Instance"/> is set (after the first rig is active) or cleared, so a
        /// component that outlives the player, or loads before it, can bind without polling.
        /// </summary>
        public static event Action<PlayerRigSwitcher> InstanceChanged;

        /// <summary>The switcher <paramref name="component"/> belongs to: its parent if it is part of the player, else <see cref="Instance"/>.</summary>
        public static PlayerRigSwitcher For(Component component) {
            PlayerRigSwitcher parent = component != null ? component.GetComponentInParent<PlayerRigSwitcher>(true) : null;
            return parent != null ? parent : Instance;
        }

        public PlayerRig ActiveRig => _activeRig;
        /// <summary>The rig the game named with <see cref="Use"/>, or null while the mode chooses.</summary>
        public PlayerRig ExplicitRig => _explicitRig;
        public PlayerMode Mode { get; private set; }

        /// <summary>Raised after a different rig or mode became active.</summary>
        public event Action<PlayerRig> RigChanged;

        void Awake() {
            if (Instance != null && Instance != this) {
                Debug.LogError($"A second {nameof(PlayerRigSwitcher)} on {name}; the player must be unique.", this);
                enabled = false;
                return;
            }
            Instance = this;
            StarterKitSettings.Initialize();
            if (_rigs == null || _rigs.Length == 0) _rigs = GetComponentsInChildren<PlayerRig>(true);
            foreach (PlayerRig rig in _rigs) {
                if (rig != null) rig.gameObject.SetActive(false);
            }
            _lastXrRunning = PlayerModeDetection.IsXrDisplayRunning();
            if (!_lastXrRunning && _xrStartWait > 0f && PlayerModeDetection.IsXrDisplayStarting()) {
                // No rig until the headset is up (or the wait runs out); see Update.
                // Real time: unscaled time jumps between Awake and the first frames of play mode.
                _waitForXrUntil = Time.realtimeSinceStartup + _xrStartWait;
                Debug.Log("[Player] Waiting for the XR display to start.");
            } else {
                Refresh();
            }
            InstanceChanged?.Invoke(this);
        }

        void OnEnable() {
            StarterKitSettings.ControlMode.Changed += OnControlModeChanged;
        }

        void OnDisable() {
            StarterKitSettings.ControlMode.Changed -= OnControlModeChanged;
        }

        void OnDestroy() {
            if (Instance != this) return;
            Instance = null;
            InstanceChanged?.Invoke(null);
        }

        void Update() {
            if (_waitForXrUntil >= 0f) {
                _lastXrRunning = PlayerModeDetection.IsXrDisplayRunning();
                if (!_lastXrRunning && Time.realtimeSinceStartup < _waitForXrUntil) return;
                Debug.Log(_lastXrRunning ? "[Player] XR display started." : "[Player] The XR display did not start; going on without it.");
                Refresh();
                return;
            }
            LeaveDestroyedRig();
            if (Time.unscaledTime < _nextPoll) return;
            _nextPoll = Time.unscaledTime + _xrPollInterval;
            bool running = PlayerModeDetection.IsXrDisplayRunning();
            if (running == _lastXrRunning) return;
            _lastXrRunning = running;
            Debug.Log($"[Player] XR display {(running ? "started" : "stopped")}.");
            Refresh();
        }

        void OnControlModeChanged(Setting _) => Refresh();

        /// <summary>
        /// Uses <paramref name="mode"/> regardless of hardware and settings, or goes back to automatic
        /// with null. For debugging, such as trying the VR rig without a headset.
        /// </summary>
        public void ForceMode(PlayerMode? mode) {
            _forcedMode = mode;
            Refresh();
        }

        /// <summary>
        /// Makes <paramref name="rig"/> the active rig whatever the mode, until told otherwise: the
        /// player gets into a vehicle. The rig need not be one of the switcher's own, nor support the
        /// mode. Null goes back to the rig the mode chooses: the player gets out.
        /// <para>
        /// The rig is left where it is unless <paramref name="carryPlace"/> is set, which stands it
        /// where the previous rig stood, facing the same way. Leave it off when getting in, as the
        /// vehicle is where it is, and set it when getting out, to stand the player by the vehicle.
        /// </para>
        /// </summary>
        public void Use(PlayerRig rig, bool carryPlace = false) {
            _explicitRig = rig;
            Refresh(carryPlace);
        }

        /// <summary>
        /// Goes back to the mode's rig when the rig named with <see cref="Use"/> was destroyed, with
        /// its vehicle or its scene, and the game did not say so first: the player would be left with
        /// no rig and no camera. Checked every frame.
        /// </summary>
        internal void LeaveDestroyedRig() {
            if (_explicitRig is not null && _explicitRig == null) Use(null);
        }

        /// <summary>Re-evaluates the mode and switches rig if it changed.</summary>
        public void Refresh() => Refresh(true);

        void Refresh(bool carryPlace) {
            // Choosing a rig ends any start-up wait for the headset.
            _waitForXrUntil = -1f;
            PlayerMode mode = _forcedMode ?? PlayerModeDetection.Resolve(StarterKitSettings.ControlMode.Value,
                _lastXrRunning, PlayerModeDetection.IsTouchPrimary());
            SetMode(mode, carryPlace);
        }

        void SetMode(PlayerMode mode, bool carryPlace) {
            // A named rig that was destroyed, with its vehicle, no longer counts.
            PlayerRig next = _explicitRig != null ? _explicitRig : FindRig(mode);
            if (next == null) {
                Debug.LogError($"[Player] No rig supports {mode}.", this);
                return;
            }
            if (next == _activeRig && mode == Mode) return;

            PlayerRig previous = _activeRig;
            Vector3 feet = previous != null ? previous.FeetPosition : next.transform.position;
            float yaw = PlayerRig.YawOf(previous != null ? previous.Head.rotation : next.transform.rotation);
            bool control = previous == null || previous.ControlEnabled;

            if (previous != null && previous != next) previous.Deactivate();
            Mode = mode;
            _activeRig = next;
            // Before activating: XRI checks the UI modules as soon as the VR rig's rays are enabled.
            UiEventSystem.Configure(mode);
            next.Activate(mode);
            next.ControlEnabled = control;
            if (previous != null && previous != next && carryPlace) next.Teleport(feet, yaw);

            Debug.Log($"[Player] {mode} mode, rig '{next.name}'.");
            RigChanged?.Invoke(next);
        }

        PlayerRig FindRig(PlayerMode mode) {
            if (_rigs == null) return null;
            foreach (PlayerRig rig in _rigs) {
                if (rig != null && rig.Supports(mode)) return rig;
            }
            return null;
        }
    }
}
