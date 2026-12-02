using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// Placement of a VR panel in front of the eyes: level with the horizon, and lazily following
    /// the head once it has turned away far enough. Shared by <see cref="ModeAwareCanvas"/> and the
    /// <see cref="PlayerHud"/>.
    /// </summary>
    static class HeadFollow {
        /// <summary>Where a panel <paramref name="distance"/> metres ahead and <paramref name="height"/> above eye level goes, facing away from the eyes.</summary>
        public static Pose Target(Transform head, float distance, float height) {
            Vector3 forward = Flat(head.forward);
            return new Pose(head.position + forward * distance + Vector3.up * height, Quaternion.LookRotation(forward, Vector3.up));
        }

        /// <summary>
        /// Moves <paramref name="panel"/> towards its target once the head has turned more than
        /// <paramref name="angle"/> degrees away from it, until it is back in front.
        /// </summary>
        public static void Step(Transform panel, Transform head, float distance, float height, float angle, float speed, ref bool following) {
            float off = Vector3.Angle(Flat(panel.position - head.position), Flat(head.forward));
            if (off > angle) following = true;
            if (!following) return;

            Pose target = Target(head, distance, height);
            float t = 1f - Mathf.Exp(-speed * Time.unscaledDeltaTime);
            panel.SetPositionAndRotation(
                Vector3.Lerp(panel.position, target.position, t),
                Quaternion.Slerp(panel.rotation, target.rotation, t));
            if (off < 2f) following = false;
        }

        static Vector3 Flat(Vector3 v) {
            v.y = 0f;
            return v.sqrMagnitude < 1e-6f ? Vector3.forward : v.normalized;
        }
    }
}
