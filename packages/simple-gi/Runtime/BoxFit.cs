using UnityEngine;

namespace Acurati.SimpleGi {
    /// <summary>Fits an oriented box to a mesh's local bounds under its transform.</summary>
    static class BoxFit {
        const float DegenerateScale = 1e-8f;

        /// <summary>
        /// The box around <paramref name="localBounds"/> as <paramref name="localToWorld"/> places it.
        /// Each half size is at least <paramref name="minHalfSize"/>, so a flat mesh (a plane, a quad) still
        /// has a thickness that rays cannot slip through. Shear is removed by making the axes orthogonal.
        /// </summary>
        /// <returns>False when the transform collapses an axis to zero scale.</returns>
        public static bool TryFit(Matrix4x4 localToWorld, Bounds localBounds, float minHalfSize, out GpuBox box) {
            Vector3 column0 = localToWorld.GetColumn(0);
            Vector3 column1 = localToWorld.GetColumn(1);
            Vector3 column2 = localToWorld.GetColumn(2);
            float scale0 = column0.magnitude;
            float scale1 = column1.magnitude;
            float scale2 = column2.magnitude;
            if (scale0 < DegenerateScale || scale1 < DegenerateScale || scale2 < DegenerateScale) {
                box = default;
                return false;
            }

            // Gram-Schmidt keeps each axis's direction as close to the transform's as possible and works for
            // mirrored transforms too: the box is symmetric, so the handedness of its axes does not matter.
            Vector3 axisX = column0 / scale0;
            Vector3 axisY = column1 - Vector3.Dot(column1, axisX) * axisX;
            float lengthY = axisY.magnitude;
            Vector3 axisZ = column2 - Vector3.Dot(column2, axisX) * axisX;
            if (lengthY < DegenerateScale) {
                box = default;
                return false;
            }
            axisY /= lengthY;
            axisZ -= Vector3.Dot(axisZ, axisY) * axisY;
            float lengthZ = axisZ.magnitude;
            if (lengthZ < DegenerateScale) {
                box = default;
                return false;
            }
            axisZ /= lengthZ;

            Vector3 extents = localBounds.extents;
            var halfSize = new Vector3(
                Mathf.Max(extents.x * scale0, minHalfSize),
                Mathf.Max(extents.y * scale1, minHalfSize),
                Mathf.Max(extents.z * scale2, minHalfSize));
            Vector3 center = localToWorld.MultiplyPoint3x4(localBounds.center);
            box = GpuBox.FromAxes(center, axisX, axisY, axisZ, halfSize);
            return true;
        }
    }
}
