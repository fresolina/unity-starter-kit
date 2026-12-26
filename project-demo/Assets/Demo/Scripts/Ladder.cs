using System.Collections;
using Acurati.StarterKit;
using Acurati.StarterKit.Samples;
using UnityEngine;

namespace Acurati.Demo {
    /// <summary>
    /// A ladder between two floors, climbed as a small cutscene: on a flat screen the player's eyes go up or down along it, in
    /// VR the view fades and the player stands at the other end, as gliding is uncomfortable there and gravity stays on.
    /// Offered as climbing down from above the middle and as climbing up from below it. The player's control, and so the
    /// usual walking, stops for the time it takes.
    /// </summary>
    public sealed class Ladder : Interaction {
        [SerializeField, Tooltip("Where the player stands above; forward is where they face after climbing up.")]
        Transform _top;
        [SerializeField, Tooltip("Where the player stands below; forward is where they face after climbing down.")]
        Transform _bottom;
        [SerializeField, Tooltip("The player's feet on the ladder, at its upper end; forward faces the ladder.")]
        Transform _climbTop;
        [SerializeField, Tooltip("The player's feet on the ladder, at its lower end; forward faces the ladder.")]
        Transform _climbBottom;
        [SerializeField, Tooltip("The hatch it leads through, which must be open. Empty: none.")]
        Door _hatch;
        [SerializeField, Tooltip("A trigger over the opening, in use while the hatch is open, so that aiming at the hole is aiming at the ladder.")]
        Collider _opening;
        [SerializeField, Min(0.1f), Tooltip("Metres a second along the ladder.")]
        float _speed = 1.3f;
        [SerializeField, Min(0.05f), Tooltip("Metres between two rungs: the view dips a little at each.")]
        float _rungs = 0.28f;
        [SerializeField] LocalizedText _down = new("Climb down");
        [SerializeField] LocalizedText _up = new("Climb up");

        const float StepSeconds = 0.6f, FadeSeconds = 0.35f, Dip = 0.02f, OnFloor = 0.15f;

        Interactor _climber;
        bool _goesDown;

        /// <summary>Whether someone is on it now.</summary>
        public bool IsClimbing => _climber != null;

        bool Passable => _hatch == null || _hatch.IsOpen && !_hatch.IsMoving;

        // Asked for right after IsAvailable, for the same player.
        public override string DisplayName => (_goesDown ? _down : _up).Text;

        public override bool IsAvailable(Interactor interactor) {
            if (IsClimbing || !Passable || interactor == null || interactor.Rig == null) return false;
            _goesDown = IsAbove(interactor.Rig);
            return true;
        }

        public override void Execute(Interactor interactor) => StartCoroutine(Climb(interactor));

        void OnEnable() => SaveGame.Loaded += StepOff;

        void Update() {
            if (_opening != null) _opening.enabled = Passable;
        }

        void OnDisable() {
            SaveGame.Loaded -= StepOff;
            // The coroutine ends with the ladder: do not leave the player without control.
            if (_climber != null && _climber.Rig != null) _climber.Rig.ControlEnabled = true;
            _climber = null;
        }

        bool IsAbove(PlayerRig rig) => rig.FeetPosition.y > (_top.position.y + _bottom.position.y) * 0.5f;

        // A game saved on the way, from the pause menu, has the player between the floors, or in one of them.
        void StepOff(string slot) {
            PlayerRigSwitcher player = PlayerRigSwitcher.Instance;
            PlayerRig rig = player != null ? player.ActiveRig : null;
            if (rig == null) return;
            Vector3 feet = rig.FeetPosition;
            float low = _bottom.position.y, high = _top.position.y;
            bool onFloor = Mathf.Abs(feet.y - low) < OnFloor || feet.y > high - OnFloor;
            if (onFloor || feet.y < low - 1f) return;
            var way = new Bounds(_top.position, Vector3.zero);
            foreach (Transform place in new[] { _climbTop, _climbBottom, _bottom }) way.Encapsulate(place.position);
            way.Expand(new Vector3(0.6f, 4f, 0.6f));
            if (!way.Contains(feet)) return;
            Transform end = IsAbove(rig) ? _top : _bottom;
            rig.Teleport(end.position, end.eulerAngles.y);
        }

        IEnumerator Climb(Interactor climber) {
            _climber = climber;
            PlayerRig rig = climber.Rig;
            bool down = IsAbove(rig);
            Transform end = down ? _bottom : _top;
            if (rig.Mode == PlayerMode.VR) {
                ScreenFader fader = ScreenFader.Instance;
                if (fader != null) yield return fader.FadeOut(FadeSeconds);
                Arrive(rig, end);
                if (fader != null) yield return fader.FadeIn(FadeSeconds);
                yield break;
            }
            // Before control goes: crouched, the eyes are lower.
            Vector3 eyes = Vector3.up * (rig.Head.position.y - rig.FeetPosition.y);
            Transform from = down ? _climbTop : _climbBottom, to = down ? _climbBottom : _climbTop;
            rig.ControlEnabled = false;
            yield return rig.MoveHeadTo(new Pose(from.position + eyes, from.rotation), StepSeconds);
            float length = Vector3.Distance(from.position, to.position), seconds = length / _speed;
            // Putting on a headset changes the rig, which has then no use for the rest of the way.
            for (float t = 0f; t < seconds && climber.Rig == rig; t += Time.deltaTime) {
                float share = Mathf.SmoothStep(0f, 1f, t / seconds);
                float dip = Dip * Mathf.Abs(Mathf.Sin(share * length / _rungs * Mathf.PI));
                rig.PlaceHead(new Pose(Vector3.Lerp(from.position, to.position, share) + eyes + Vector3.down * dip,
                    Quaternion.Slerp(from.rotation, to.rotation, share)));
                yield return null;
            }
            if (climber.Rig == rig) yield return rig.MoveHeadTo(new Pose(end.position + eyes, end.rotation), StepSeconds);
            Arrive(rig, end);
        }

        // The feet are put where they belong, not under the eyes: the player may have stood up or crouched as the climb began.
        void Arrive(PlayerRig rig, Transform end) {
            PlayerRig now = _climber != null && _climber.Rig != null ? _climber.Rig : rig;
            now.Teleport(end.position, end.eulerAngles.y);
            now.ControlEnabled = true;
            rig.ControlEnabled = true;
            _climber = null;
        }

        void OnDrawGizmosSelected() {
            if (_top == null || _bottom == null || _climbTop == null || _climbBottom == null) return;
            Gizmos.color = Color.yellow;
            Gizmos.DrawLine(_top.position, _climbTop.position);
            Gizmos.DrawLine(_climbTop.position, _climbBottom.position);
            Gizmos.DrawLine(_climbBottom.position, _bottom.position);
        }
    }
}
