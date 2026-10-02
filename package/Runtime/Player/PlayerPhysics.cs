using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// Raycasts that ignore the player's own colliders. The eyes sit inside the body capsule, so a
    /// ray looking steeply down can report the player's own body as the first hit.
    /// </summary>
    public static class PlayerPhysics {
        static readonly RaycastHit[] s_hits = new RaycastHit[32];

        /// <summary>
        /// The nearest hit along <paramref name="ray"/> that is not part of <paramref name="ignore"/>
        /// (typically the player's root) or its children.
        /// </summary>
        public static bool Raycast(Ray ray, out RaycastHit hit, float maxDistance, int layerMask,
            QueryTriggerInteraction triggers, Transform ignore) {
            int count = Physics.RaycastNonAlloc(ray, s_hits, maxDistance, layerMask, triggers);
            hit = default;
            float best = float.MaxValue;
            for (int i = 0; i < count; i++) {
                RaycastHit candidate = s_hits[i];
                if (candidate.distance >= best) continue;
                if (ignore != null && candidate.collider.transform.IsChildOf(ignore)) continue;
                best = candidate.distance;
                hit = candidate;
            }
            return best < float.MaxValue;
        }

        /// <summary>The player's root for <paramref name="component"/>: the rig switcher above it, or its own root.</summary>
        public static Transform PlayerRoot(Component component) {
            if (component == null) return null;
            PlayerRigSwitcher switcher = component.GetComponentInParent<PlayerRigSwitcher>(true);
            return switcher != null ? switcher.transform : component.transform.root;
        }
    }
}
