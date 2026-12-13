using UnityEngine;

namespace Acurati.StarterKit.Samples {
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
        /// player aimed or held it), on the face towards <paramref name="from"/> (the player): lying
        /// flat on it, a little out, facing into it and upright.
        /// </summary>
        public Pose SurfacePose(Vector3 at, Vector3 from) {
            GameObject source = _intact != null ? _intact : gameObject;
            if (!PlayerPhysics.TryClosestPoint(source, at, out Vector3 best)) best = transform.position;
            Vector3 towards = from - best;
            towards = towards.sqrMagnitude > 1e-6f ? towards.normalized : -transform.forward;
            Vector3 normal = FaceNormal(source, best, towards);
            // Upright on a wall; on a floor or ceiling, along the target's forward.
            Vector3 up = Mathf.Abs(Vector3.Dot(normal, Vector3.up)) < 0.95f ? Vector3.up : transform.forward;
            return new Pose(best + normal * 0.08f, Quaternion.LookRotation(-normal, up));
        }

        /// <summary>The normal of the face of <paramref name="source"/>'s colliders at <paramref name="point"/> seen from <paramref name="towards"/>; that direction itself when no face is found.</summary>
        static Vector3 FaceNormal(GameObject source, Vector3 point, Vector3 towards) {
            var ray = new Ray(point + towards * 0.3f, -towards);
            float nearest = float.MaxValue;
            Vector3 normal = towards;
            foreach (Collider collider in source.GetComponentsInChildren<Collider>()) {
                if (!collider.enabled || collider.isTrigger || !collider.Raycast(ray, out RaycastHit hit, 0.6f)) continue;
                if (hit.distance >= nearest) continue;
                nearest = hit.distance;
                normal = hit.normal;
            }
            return normal;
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
            // A Touch Area is a trigger the aim ray hits too: left on, it keeps the broken door's
            // interactions (an invisible "Open") pointable.
            foreach (TouchArea area in GetComponentsInChildren<TouchArea>(true)) {
                if (_broken != null && area.transform.IsChildOf(_broken.transform)) continue;
                foreach (Collider collider in area.GetComponents<Collider>()) collider.enabled = !IsBroken;
            }
        }
    }
}
