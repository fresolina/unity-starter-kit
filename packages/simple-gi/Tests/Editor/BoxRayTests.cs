using NUnit.Framework;
using UnityEngine;

namespace Acurati.SimpleGi.Tests {
    public class BoxRayTests {
        const float Tolerance = 1e-5f;

        static GpuBox UnitBoxAt(Vector3 center) =>
            GpuBox.FromAxes(center, Vector3.right, Vector3.up, Vector3.forward, Vector3.one * 0.5f);

        [TestCase(1f, 0f, 0f, 1)]
        [TestCase(-1f, 0f, 0f, 0)]
        [TestCase(0f, 1f, 0f, 3)]
        [TestCase(0f, -1f, 0f, 2)]
        [TestCase(0f, 0f, 1f, 5)]
        [TestCase(0f, 0f, -1f, 4)]
        public void ARayEntersThroughTheFaceItMeetsFirst(float x, float y, float z, int expectedFace) {
            GpuBox box = UnitBoxAt(Vector3.zero);
            var direction = new Vector3(x, y, z);

            bool hit = BoxRay.Intersect(box, -direction * 3f, direction, 100f, out float t, out int face);

            Assert.That(hit, Is.True);
            Assert.That(t, Is.EqualTo(2.5f).Within(Tolerance));
            Assert.That(face, Is.EqualTo(expectedFace));
        }

        [Test]
        public void ARayThatPassesBesideTheBoxMisses() {
            GpuBox box = UnitBoxAt(Vector3.zero);

            Assert.That(BoxRay.Intersect(box, new Vector3(-3f, 0.6f, 0f), Vector3.right, 100f, out _, out _), Is.False);
        }

        [Test]
        public void ABoxBehindTheRayIsNotHit() {
            GpuBox box = UnitBoxAt(Vector3.zero);

            Assert.That(BoxRay.Intersect(box, new Vector3(3f, 0f, 0f), Vector3.right, 100f, out _, out _), Is.False);
        }

        [Test]
        public void ABoxBeyondTheMaximumDistanceIsNotHit() {
            GpuBox box = UnitBoxAt(Vector3.zero);

            Assert.That(BoxRay.Intersect(box, new Vector3(-3f, 0f, 0f), Vector3.right, 2f, out _, out _), Is.False);
        }

        [Test]
        public void ARayStartingInsideHitsAtZeroOnTheInsideFace() {
            GpuBox box = UnitBoxAt(Vector3.zero);

            bool hit = BoxRay.Intersect(box, new Vector3(0.1f, 0f, 0f), Vector3.up, 100f, out float t, out int face);

            Assert.That(hit, Is.True);
            Assert.That(t, Is.EqualTo(0f));
            Assert.That(face, Is.EqualTo(BoxRay.Inside));
        }

        [Test]
        public void AnAxisParallelRayOnAFacePlaneGivesAFiniteAnswer() {
            GpuBox box = UnitBoxAt(Vector3.zero);

            // Unguarded, the Y slab divides 0 by 0 here, and the NaN makes every comparison false.
            bool hit = BoxRay.Intersect(box, new Vector3(-3f, -0.5f, 0f), Vector3.right, 100f, out float t, out int face);

            Assert.That(hit, Is.True);
            Assert.That(t, Is.EqualTo(2.5f).Within(Tolerance));
            Assert.That(face, Is.EqualTo(1));
        }

        [Test]
        public void ARotatedBoxIsHitInItsOwnAxes() {
            Quaternion rotation = Quaternion.Euler(0f, 45f, 0f);
            GpuBox box = GpuBox.FromAxes(Vector3.zero, rotation * Vector3.right, rotation * Vector3.up,
                rotation * Vector3.forward, Vector3.one * 0.5f);

            bool hit = BoxRay.Intersect(box, new Vector3(-3f, 0f, 0f), Vector3.right, 100f, out float t, out _);

            // The box's corner points along -X, half a diagonal (0.5 * sqrt 2) from the centre.
            Assert.That(hit, Is.True);
            Assert.That(t, Is.EqualTo(3f - 0.5f * Mathf.Sqrt(2f)).Within(Tolerance));
        }

        [Test]
        public void TraceReturnsTheNearestEnabledBox() {
            GpuBox near = UnitBoxAt(new Vector3(2f, 0f, 0f));
            GpuBox far = UnitBoxAt(new Vector3(5f, 0f, 0f));
            GpuBox[] boxes = { far, near };

            Assert.That(BoxRay.Trace(boxes, 2, Vector3.zero, Vector3.right, 100f, out float t, out int box, out int face), Is.True);
            Assert.That(box, Is.EqualTo(1));
            Assert.That(t, Is.EqualTo(1.5f).Within(Tolerance));
            Assert.That(face, Is.EqualTo(1));

            boxes[1].HalfSize.w = 0f;
            Assert.That(BoxRay.Trace(boxes, 2, Vector3.zero, Vector3.right, 100f, out t, out box, out _), Is.True);
            Assert.That(box, Is.EqualTo(0), "a switched-off box is skipped");
            Assert.That(t, Is.EqualTo(4.5f).Within(Tolerance));
        }

        [Test]
        public void HalfPackingRoundTrips() {
            var value = new Vector4(0.25f, 1.5f, 1000f, 0f);

            Vector4 back = PackedHalf4.From(value).ToVector4();

            Assert.That(Vector4.Distance(back, value), Is.LessThan(1e-3f));
        }
    }
}
