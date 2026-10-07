using UnityEngine;

namespace Lotec.StarterKit.Samples {
    /// <summary>
    /// Something that can be broken: swaps its intact model for its broken one. With the model's
    /// collider on the intact model, a broken door no longer blocks the way. Whether it is broken is
    /// saved, and a load shows the model that goes with it.
    /// </summary>
    public class Destructible : MonoBehaviour, ISaveCallbacks {
        [SerializeField, Tooltip("Shown until broken; usually the Model child.")]
        GameObject _intact;
        [SerializeField, Tooltip("Shown once broken: rubble, splinters. Optional.")]
        GameObject _broken;
        [SerializeField, Tooltip("Where a charge is stuck when not placed by aiming; forward points into the object. Optional.")]
        Transform _chargePoint;

        [field: Saved] public bool IsBroken { get; private set; }

        /// <summary>
        /// Where a charge goes when placed from <paramref name="from"/>: the charge point if set, or
        /// else the nearest point on the intact model, a little out from the surface.
        /// </summary>
        public Pose ChargePose(Vector3 from) =>
            _chargePoint != null ? new Pose(_chargePoint.position, _chargePoint.rotation) : SurfacePose(from, from);

        /// <summary>
        /// A charge on the intact model's solid surface nearest <paramref name="at"/> (where the
        /// player aimed or held it), a little out from it towards <paramref name="from"/> (the
        /// player) and facing into it.
        /// </summary>
        public Pose SurfacePose(Vector3 at, Vector3 from) {
            GameObject source = _intact != null ? _intact : gameObject;
            if (!PlayerPhysics.TryClosestPoint(source, at, out Vector3 best)) best = transform.position;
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
            ShowModel();
        }

        void ISaveCallbacks.OnBeforeSave() { }

        void ISaveCallbacks.OnAfterLoad() => ShowModel();

        void ShowModel() {
            if (_intact != null) _intact.SetActive(!IsBroken);
            if (_broken != null) _broken.SetActive(IsBroken);
        }
    }
}
