using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// Raycasts that ignore the player's own colliders. The eyes sit inside the body capsule, so a
    /// ray looking steeply down can report the player's own body as the first hit.
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class PlayerPhysics {
        static readonly RaycastHit[] s_hits = new RaycastHit[32];
        static readonly System.Collections.Generic.List<Collider> s_colliders = new();

        /// <summary>
        /// The point on <paramref name="root"/>'s enabled, solid colliders (itself and children) nearest
        /// <paramref name="from"/>; false when it has none. Concave mesh colliders use their bounds,
        /// as <c>ClosestPoint</c> does not support them. Allocates nothing.
        /// </summary>
        public static bool TryClosestPoint(GameObject root, Vector3 from, out Vector3 point) {
            point = default;
            float best = float.MaxValue;
            root.GetComponentsInChildren(s_colliders);
            foreach (Collider collider in s_colliders) {
                if (!collider.enabled || collider.isTrigger) continue;
                Vector3 closest = collider is MeshCollider { convex: false }
                    ? collider.ClosestPointOnBounds(from)
                    : collider.ClosestPoint(from);
                float distance = (closest - from).sqrMagnitude;
                if (distance < best) {
                    best = distance;
                    point = closest;
                }
            }
            s_colliders.Clear();
            return best < float.MaxValue;
        }

        /// <summary>
        /// The nearest hit along <paramref name="ray"/> that is not part of <paramref name="ignore"/>
        /// (typically the player's root) or <paramref name="alsoIgnore"/> (an item held outside it), or
        /// their children. The Ignore Raycast layer is always left out,
        /// so a mask field can default to Everything: a mask of Everything but Ignore Raycast also has
        /// bits for unnamed layers, which Unity's layer-mask field rewrites to the named layers as soon
        /// as it is drawn, leaving an override in every scene that shows the component.
        /// </summary>
        public static bool Raycast(Ray ray, out RaycastHit hit, float maxDistance, int layerMask,
            QueryTriggerInteraction triggers, Transform ignore, Transform alsoIgnore = null) {
            layerMask &= Physics.DefaultRaycastLayers;
            int count = Physics.RaycastNonAlloc(ray, s_hits, maxDistance, layerMask, triggers);
            hit = default;
            float best = float.MaxValue;
            for (int i = 0; i < count; i++) {
                RaycastHit candidate = s_hits[i];
                if (candidate.distance >= best) continue;
                Transform target = candidate.collider.transform;
                if (ignore != null && target.IsChildOf(ignore)) continue;
                if (alsoIgnore != null && target.IsChildOf(alsoIgnore)) continue;
                best = candidate.distance;
                hit = candidate;
            }
            return best < float.MaxValue;
        }

        /// <summary>
        /// How far a sphere of <paramref name="radius"/> travels along <paramref name="ray"/>, up to
        /// <paramref name="maxDistance"/>, before it meets a solid collider that is not part of
        /// <paramref name="ignore"/>: for a camera that must not end up inside a wall.
        /// </summary>
        public static float SphereCastDistance(Ray ray, float radius, float maxDistance, Transform ignore) =>
            SphereCastDistance(ray, radius, maxDistance, Physics.DefaultRaycastLayers, ignore);

        /// <summary>
        /// The same against the layers of <paramref name="layerMask"/> only. The Ignore Raycast layer
        /// is always left out, so a mask field can default to Everything (see <see cref="Raycast"/>).
        /// </summary>
        public static float SphereCastDistance(Ray ray, float radius, float maxDistance, int layerMask, Transform ignore) {
            layerMask &= Physics.DefaultRaycastLayers;
            int count = Physics.SphereCastNonAlloc(ray, radius, s_hits, maxDistance, layerMask, QueryTriggerInteraction.Ignore);
            float best = maxDistance;
            for (int i = 0; i < count; i++) {
                RaycastHit hit = s_hits[i];
                if (ignore != null && hit.collider.transform.IsChildOf(ignore)) continue;
                // A sphere that starts inside a collider reports distance 0: the camera stays at the start.
                if (hit.distance < best) best = hit.distance;
            }
            return best;
        }

        /// <summary>The player's root for <paramref name="component"/>: the rig switcher above it, or its own root.</summary>
        public static Transform PlayerRoot(Component component) {
            if (component == null) return null;
            PlayerRigSwitcher switcher = component.GetComponentInParent<PlayerRigSwitcher>(true);
            return switcher != null ? switcher.transform : component.transform.root;
        }
    }
}
