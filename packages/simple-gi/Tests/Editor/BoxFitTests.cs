using NUnit.Framework;
using UnityEngine;

namespace Acurati.SimpleGi.Tests {
    public class BoxFitTests {
        const float Tolerance = 1e-5f;

        static readonly Bounds UnitCube = new Bounds(Vector3.zero, Vector3.one);

        [Test]
        public void IdentityGivesTheBoundsAsTheBox() {
            var bounds = new Bounds(new Vector3(1f, 2f, 3f), new Vector3(2f, 4f, 6f));

            Assert.That(BoxFit.TryFit(Matrix4x4.identity, bounds, 0f, out GpuBox box), Is.True);

            AssertVector(box.Center, new Vector3(1f, 2f, 3f));
            AssertVector(box.HalfSize, new Vector3(1f, 2f, 3f));
            AssertVector(box.Axis(0), Vector3.right);
            AssertVector(box.Axis(1), Vector3.up);
            AssertVector(box.Axis(2), Vector3.forward);
            Assert.That(box.Enabled, Is.True);
        }

        [Test]
        public void RotationAndNonUniformScaleBecomeAxesAndHalfSizes() {
            Quaternion rotation = Quaternion.Euler(30f, 45f, 60f);
            Matrix4x4 matrix = Matrix4x4.TRS(new Vector3(5f, 0f, -2f), rotation, new Vector3(2f, 3f, 4f));

            Assert.That(BoxFit.TryFit(matrix, UnitCube, 0f, out GpuBox box), Is.True);

            AssertVector(box.Center, new Vector3(5f, 0f, -2f));
            AssertVector(box.HalfSize, new Vector3(1f, 1.5f, 2f));
            AssertVector(box.Axis(0), rotation * Vector3.right);
            AssertVector(box.Axis(1), rotation * Vector3.up);
            AssertVector(box.Axis(2), rotation * Vector3.forward);
        }

        [Test]
        public void MirroredScaleStillGivesAPositiveSizedBox() {
            Matrix4x4 matrix = Matrix4x4.Scale(new Vector3(-2f, 1f, 1f));

            Assert.That(BoxFit.TryFit(matrix, UnitCube, 0f, out GpuBox box), Is.True);

            AssertVector(box.HalfSize, new Vector3(1f, 0.5f, 0.5f));
            AssertVector(box.Axis(0), Vector3.left);
        }

        [Test]
        public void FlatBoundsAreInflatedToTheMinimumHalfSize() {
            var plane = new Bounds(Vector3.zero, new Vector3(10f, 0f, 10f));

            Assert.That(BoxFit.TryFit(Matrix4x4.identity, plane, 0.05f, out GpuBox box), Is.True);

            AssertVector(box.HalfSize, new Vector3(5f, 0.05f, 5f));
        }

        [Test]
        public void ZeroScaleIsRejected() {
            Matrix4x4 matrix = Matrix4x4.Scale(new Vector3(1f, 0f, 1f));

            Assert.That(BoxFit.TryFit(matrix, UnitCube, 0.05f, out _), Is.False);
        }

        [Test]
        public void WorldPointsMapIntoTheBox() {
            Matrix4x4 matrix = Matrix4x4.TRS(new Vector3(1f, 2f, 3f), Quaternion.Euler(0f, 90f, 0f), Vector3.one * 2f);
            BoxFit.TryFit(matrix, UnitCube, 0f, out GpuBox box);

            // The box's +X axis points along world -Z after a 90 degree turn about Y.
            AssertVector(box.ToBox(new Vector3(1f, 2f, 2f)), new Vector3(1f, 0f, 0f));
            AssertVector(box.FaceNormal(0), Vector3.back);
            AssertVector(box.FaceNormal(3), Vector3.down);
        }

        static void AssertVector(Vector3 actual, Vector3 expected) {
            Assert.That(Vector3.Distance(actual, expected), Is.LessThan(Tolerance), $"expected {expected:F5}, got {actual:F5}");
        }
    }
}
