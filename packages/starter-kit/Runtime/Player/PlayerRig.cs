using System.Collections;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// One way of embodying the player: a flat-screen character or a VR rig. A
    /// <see cref="PlayerRigSwitcher"/> keeps exactly one rig active and moves the player between
    /// rigs when the <see cref="PlayerMode"/> changes.
    /// Game code should talk to the active rig through this class, never to a concrete rig, so that
    /// it works the same in every mode and survives replacing the VR rig with another SDK's.
    /// </summary>
    public abstract class PlayerRig : MonoBehaviour {
        bool _controlEnabled = true;

        /// <summary>The camera the player sees through.</summary>
        public abstract Camera Camera { get; }
        /// <summary>The eyes. Its forward is where the player looks.</summary>
        public abstract Transform Head { get; }
        /// <summary>Where picked-up items are held: in front of the camera, or in the VR hand.</summary>
        public abstract Transform HoldAnchor { get; }
        /// <summary>The point on the floor under the player's head.</summary>
        public abstract Vector3 FeetPosition { get; }

        /// <summary>The mode the rig was activated for.</summary>
        public PlayerMode Mode { get; private set; }

        /// <summary>
        /// Whether the player's input moves the rig. Turn it off for a cutscene: the game can then
        /// place the head with <see cref="PlaceHead"/> without the player fighting it. Turning it back
        /// on stands a flat body under the head.
        /// </summary>
        public bool ControlEnabled {
            get => _controlEnabled;
            set {
                if (_controlEnabled == value) return;
                _controlEnabled = value;
                OnControlEnabledChanged(value);
            }
        }

        public abstract bool Supports(PlayerMode mode);

        /// <summary>
        /// A ray from where the player is pointing: the screen centre on desktop, the pointing hand
        /// in VR. False in modes that select by tapping instead (point and click). The
        /// <see cref="Interactor"/> aims with it unless the rig <see cref="InteractsByReach"/>.
        /// </summary>
        public abstract bool TryGetAimRay(out Ray ray);

        /// <summary>
        /// Whether the player interacts with what is within reach rather than with what they aim
        /// at: VR, where hands do not act at a distance, and third person, where the camera is not
        /// where the character looks. Each hand's <see cref="Interactor"/> then takes the object
        /// nearest the point <see cref="TryGetReach"/> gives.
        /// </summary>
        public virtual bool InteractsByReach => false;

        /// <summary>
        /// Where <paramref name="hand"/> reaches, on a rig that <see cref="InteractsByReach"/>: a point
        /// and how far around it, to an object's surface, counts. False while that hand cannot reach
        /// (untracked, on a menu, or a hand the rig does not have).
        /// </summary>
        public virtual bool TryGetReach(Handedness hand, out Vector3 point, out float radius) {
            point = default;
            radius = 0f;
            return false;
        }

        /// <summary>Stands the player on <paramref name="feetPosition"/>, facing <paramref name="yaw"/> degrees.</summary>
        public abstract void Teleport(Vector3 feetPosition, float yaw);

        /// <summary>
        /// Puts the player's eyes at <paramref name="pose"/>, for cutscenes such as waking up in bed.
        /// A flat rig follows the whole pose while <see cref="ControlEnabled"/> is off; a VR rig can
        /// only follow position and heading, because the player's own head decides pitch and roll.
        /// </summary>
        public abstract void PlaceHead(Pose pose);

        /// <summary>Moves the eyes smoothly to <paramref name="target"/> with <see cref="PlaceHead"/>.</summary>
        public IEnumerator MoveHeadTo(Pose target, float duration) {
            Pose start = new(Head.position, Head.rotation);
            for (float elapsed = 0f; elapsed < duration; elapsed += Time.deltaTime) {
                float t = Mathf.SmoothStep(0f, 1f, elapsed / duration);
                PlaceHead(new Pose(Vector3.Lerp(start.position, target.position, t),
                    Quaternion.Slerp(start.rotation, target.rotation, t)));
                yield return null;
            }
            PlaceHead(target);
        }

        public IEnumerator MoveHeadTo(Transform target, float duration) =>
            MoveHeadTo(new Pose(target.position, target.rotation), duration);

        internal void Activate(PlayerMode mode) {
            Mode = mode;
            gameObject.SetActive(true);
            OnActivated(mode);
        }

        internal void Deactivate() {
            OnDeactivated();
            gameObject.SetActive(false);
        }

        protected virtual void OnActivated(PlayerMode mode) { }
        protected virtual void OnDeactivated() { }
        protected virtual void OnControlEnabledChanged(bool enabled) { }

        /// <summary>Heading of a rotation, in degrees around world up.</summary>
        public static float YawOf(Quaternion rotation) {
            Vector3 forward = rotation * Vector3.forward;
            forward.y = 0f;
            return forward.sqrMagnitude < 1e-6f
                ? rotation.eulerAngles.y // Looking straight up or down: fall back to Euler.
                : Quaternion.LookRotation(forward).eulerAngles.y;
        }
    }
}
