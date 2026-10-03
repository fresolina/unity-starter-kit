using UnityEngine;

namespace Lotec.StarterKit.Samples {
    /// <summary>
    /// Something that can be broken: swaps its intact model for its broken one. With the model's
    /// collider on the intact model, a broken door no longer blocks the way.
    /// </summary>
    public class Destructible : MonoBehaviour {
        [SerializeField, Tooltip("Shown until broken; usually the Model child.")]
        GameObject _intact;
        [SerializeField, Tooltip("Shown once broken: rubble, splinters. Optional.")]
        GameObject _broken;
        [SerializeField, Tooltip("Where a charge is stuck when not placed by aiming; forward points into the object. Optional.")]
        Transform _chargePoint;

        public bool IsBroken { get; private set; }

        /// <summary>
        /// Where a charge goes when placed from <paramref name="from"/>: the charge point if set, or
        /// else the nearest point on the intact model, a little out from the surface.
        /// </summary>
        public Pose ChargePose(Vector3 from) {
            if (_chargePoint != null) return new Pose(_chargePoint.position, _chargePoint.rotation);

            Vector3 best = transform.position;
            float bestDistance = float.MaxValue;
            GameObject source = _intact != null ? _intact : gameObject;
            foreach (Collider collider in source.GetComponentsInChildren<Collider>()) {
                if (!collider.enabled || collider.isTrigger) continue;
                Vector3 point = collider.ClosestPoint(from);
                float distance = (point - from).sqrMagnitude;
                if (distance < bestDistance) {
                    bestDistance = distance;
                    best = point;
                }
            }
            Vector3 outward = from - best;
            outward = outward.sqrMagnitude > 1e-6f ? outward.normalized : -transform.forward;
            return new Pose(best + outward * 0.08f, Quaternion.LookRotation(-outward));
        }

        void Awake() {
            if (_broken != null) _broken.SetActive(false);
        }

        public void Break() {
            if (IsBroken) return;
            IsBroken = true;
            if (_intact != null) _intact.SetActive(false);
            if (_broken != null) _broken.SetActive(true);
        }
    }
}
