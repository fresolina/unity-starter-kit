using UnityEngine;

namespace Acurati.SimpleGi {
    /// <summary>
    /// The CPU version of the ray-box test in <c>ShaderLibrary/SimpleGiBoxes.hlsl</c>, written to give the
    /// same answers. Tests compare the GPU tracer against it.
    /// </summary>
    static class BoxRay {
        /// <summary>The face reported when the ray starts inside a box.</summary>
        public const int Inside = 6;

        /// <summary>
        /// A direction component this close to zero is nudged away from it, keeping its sign, so the slab test
        /// never divides by zero. Must match <c>SG_PARALLEL_EPSILON</c> in the HLSL.
        /// </summary>
        const float ParallelEpsilon = 1e-20f;

        /// <summary>
        /// Where the ray enters <paramref name="box"/>, if before <paramref name="tMax"/>. A ray that starts inside
        /// the box hits it at distance 0 on face <see cref="Inside"/>.
        /// </summary>
        public static bool Intersect(in GpuBox box, Vector3 origin, Vector3 direction, float tMax, out float t, out int face) {
            Vector3 localOrigin = box.ToBox(origin);
            Vector3 localDirection = box.DirectionToBox(direction);
            Vector3 half = box.HalfSize;

            Vector3 inverse = new Vector3(
                1f / Nudge(localDirection.x), 1f / Nudge(localDirection.y), 1f / Nudge(localDirection.z));
            Vector3 t0 = Vector3.Scale(-half - localOrigin, inverse);
            Vector3 t1 = Vector3.Scale(half - localOrigin, inverse);
            Vector3 tNear3 = Vector3.Min(t0, t1);
            Vector3 tFar3 = Vector3.Max(t0, t1);
            float tNear = Mathf.Max(Mathf.Max(tNear3.x, tNear3.y), tNear3.z);
            float tFar = Mathf.Min(Mathf.Min(tFar3.x, tFar3.y), tFar3.z);

            t = 0f;
            face = 0;
            if (tNear > tFar || tFar <= 0f || tNear >= tMax) {
                return false;
            }
            if (tNear <= 0f) {
                face = Inside;
                return true;
            }
            int axis = tNear == tNear3.x ? 0 : tNear == tNear3.y ? 1 : 2;
            // A ray travelling along +axis enters through the box's -axis face (odd index), and the reverse.
            face = axis * 2 + (localDirection[axis] > 0f ? 1 : 0);
            t = tNear;
            return true;
        }

        /// <summary>The nearest box the ray hits, among the first <paramref name="count"/> enabled boxes.</summary>
        public static bool Trace(GpuBox[] boxes, int count, Vector3 origin, Vector3 direction, float tMax,
            out float t, out int box, out int face) {
            t = tMax;
            box = -1;
            face = 0;
            for (int i = 0; i < count; i++) {
                if (!boxes[i].Enabled) {
                    continue;
                }
                if (Intersect(boxes[i], origin, direction, t, out float tHit, out int faceHit)) {
                    t = tHit;
                    box = i;
                    face = faceHit;
                }
            }
            return box >= 0;
        }

        static float Nudge(float value) => value + (value >= 0f ? ParallelEpsilon : -ParallelEpsilon);
    }
}
