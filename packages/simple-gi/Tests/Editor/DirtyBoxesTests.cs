using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.SimpleGi.Tests {
    /// <summary>
    /// Dirty tracking on the CPU: which boxes a change marks, and how each frame's texels are handed out from the
    /// dirty boxes only.
    /// </summary>
    public class DirtyBoxesTests {
        readonly List<Vector2Int> _ranges = new List<Vector2Int>();

        // Four boxes of 10, 20, 30 and 40 texels, stored one after another.
        static DirtyBoxes FourBoxes() => new DirtyBoxes(new[] { 0, 10, 30, 60 }, new[] { 10, 20, 30, 40 });

        [Test]
        public void NothingIsHandedOutUntilABoxIsMarked() {
            DirtyBoxes dirty = FourBoxes();

            Assert.That(dirty.Next(1000, _ranges), Is.EqualTo(0));
            Assert.That(_ranges, Is.Empty);
        }

        [Test]
        public void OnlyTheMarkedBoxesTexelsAreUpdated() {
            DirtyBoxes dirty = FourBoxes();
            dirty.Mark(1, 1);
            dirty.Mark(3, 1);

            int texels = dirty.Next(1000, _ranges);

            Assert.That(texels, Is.EqualTo(60));
            Assert.That(_ranges, Is.EqualTo(new[] { new Vector2Int(10, 20), new Vector2Int(60, 40) }));
            Assert.That(dirty.DirtyCount, Is.EqualTo(0), "one pass each, then they rest");
            Assert.That(dirty.Next(1000, _ranges), Is.EqualTo(0));
        }

        [Test]
        public void EachBoxGetsAtMostOnePassAFrameUntilItsPassesAreDone() {
            DirtyBoxes dirty = FourBoxes();
            dirty.Mark(2, 3);

            for (int frame = 0; frame < 3; frame++) {
                Assert.That(dirty.Next(1000, _ranges), Is.EqualTo(30), $"frame {frame}");
                Assert.That(_ranges, Is.EqualTo(new[] { new Vector2Int(30, 30) }));
            }
            Assert.That(dirty.DirtyCount, Is.EqualTo(0));
        }

        [Test]
        public void ASmallBudgetCarriesOnWhereItStopped() {
            DirtyBoxes dirty = FourBoxes();
            dirty.MarkAll(1);

            Assert.That(dirty.Next(25, _ranges), Is.EqualTo(25));
            Assert.That(_ranges, Is.EqualTo(new[] { new Vector2Int(0, 10), new Vector2Int(10, 15) }));
            Assert.That(dirty.Next(25, _ranges), Is.EqualTo(25));
            Assert.That(_ranges, Is.EqualTo(new[] { new Vector2Int(25, 5), new Vector2Int(30, 20) }));
            Assert.That(dirty.PassesLeft(1), Is.EqualTo(0), "box 1's pass is complete");
            Assert.That(dirty.PassesLeft(2), Is.EqualTo(1), "box 2 is part way through its pass");
        }

        [Test]
        public void MarkingAgainKeepsTheLargerNumberOfPasses() {
            DirtyBoxes dirty = FourBoxes();
            dirty.Mark(0, 5);
            dirty.Mark(0, 2);

            Assert.That(dirty.PassesLeft(0), Is.EqualTo(5));
            Assert.That(dirty.DirtyCount, Is.EqualTo(1));
        }

        [Test]
        public void AChangeMarksOnlyTheBoxesWithinReachOfIt() {
            // A floor, a crate on it, and a wall 30 m away.
            GpuBox[] boxes = {
                Box(new Vector3(0f, -0.5f, 0f), new Vector3(20f, 0.5f, 20f)),
                Box(new Vector3(0f, 0.5f, 0f), Vector3.one * 0.5f),
                Box(new Vector3(30f, 2f, 0f), new Vector3(0.1f, 2f, 5f)),
            };
            var dirty = new DirtyBoxes(new[] { 0, 6, 12 }, new[] { 6, 6, 6 });

            // Something with a 1 m radius changed at (2, 1, 0), with a reach of 8 radii.
            dirty.MarkNear(boxes, new Vector3(2f, 1f, 0f), 8f, 4);

            Assert.That(dirty.PassesLeft(0), Is.EqualTo(4), "the floor, 1 m below it");
            Assert.That(dirty.PassesLeft(1), Is.EqualTo(4), "the crate, 1.5 m away");
            Assert.That(dirty.PassesLeft(2), Is.EqualTo(0), "the wall, 28 m away");
        }

        [Test]
        public void DistanceIsMeasuredToTheBoxSurfaceInItsOwnAxes() {
            // A 2 x 2 x 2 box turned 45 degrees about y: a point 2 m out along its own x axis is 1 m from its surface.
            Quaternion turn = Quaternion.Euler(0f, 45f, 0f);
            GpuBox box = GpuBox.FromAxes(Vector3.zero, turn * Vector3.right, Vector3.up, turn * Vector3.forward, Vector3.one);

            Assert.That(DirtyBoxes.Distance(box, turn * new Vector3(2f, 0f, 0f)), Is.EqualTo(1f).Within(1e-4f));
            Assert.That(DirtyBoxes.Distance(box, new Vector3(0.5f, 0.5f, 0f)), Is.EqualTo(0f), "inside");
        }

        [Explicit("Measures how much of a scene one moved box marks; run it by hand.")]
        [TestCase(256, 40f)]
        [TestCase(1024, 40f)]
        [TestCase(1024, 200f)]
        public void MeasureShareMarkedByOneMove(int boxCount, float extent) {
            // Random boxes 0.4-4 m across (as in FaceCachePerformanceTests) over an extent x extent area, 0.5 m texels.
            var random = new System.Random(42);
            var boxes = new GpuBox[boxCount];
            var first = new int[boxCount];
            var count = new int[boxCount];
            int texels = 0;
            for (int i = 0; i < boxCount; i++) {
                Quaternion rotation = Quaternion.Euler(0f, (float)random.NextDouble() * 360f, 0f);
                var center = new Vector3(Range(random, -extent / 2f, extent / 2f), Range(random, 0f, 10f), Range(random, -extent / 2f, extent / 2f));
                var halfSize = new Vector3(Range(random, 0.2f, 2f), Range(random, 0.2f, 2f), Range(random, 0.2f, 2f));
                boxes[i] = GpuBox.FromAxes(center, rotation * Vector3.right, rotation * Vector3.up, rotation * Vector3.forward, halfSize);
                first[i] = texels;
                count[i] = FaceTexels.CountInBox(FaceTexels.Counts(halfSize, 0.5f, 8));
                texels += count[i];
            }

            // Each box in turn moves (marked around where it is, with the default reach of 8 radii).
            double markedBoxes = 0;
            double markedTexels = 0;
            for (int moved = 0; moved < boxCount; moved++) {
                var dirty = new DirtyBoxes(first, count);
                dirty.MarkNear(boxes, boxes[moved].Center, 8f * ((Vector3)boxes[moved].HalfSize).magnitude, 1);
                markedBoxes += dirty.DirtyCount;
                markedTexels += dirty.Next(int.MaxValue, _ranges);
            }
            string report = $"Simple GI: {boxCount} boxes over {extent} m, {texels} texels: one moved box marks " +
                $"{markedBoxes / boxCount:F1} boxes ({100.0 * markedBoxes / boxCount / boxCount:F1} %), " +
                $"{markedTexels / boxCount:F0} texels ({100.0 * markedTexels / boxCount / texels:F1} %) on average";
            Debug.Log(report);
            TestContext.WriteLine(report);
        }

        static float Range(System.Random random, float min, float max) => min + (float)random.NextDouble() * (max - min);

        static GpuBox Box(Vector3 center, Vector3 halfSize) =>
            GpuBox.FromAxes(center, Vector3.right, Vector3.up, Vector3.forward, halfSize);
    }
}
