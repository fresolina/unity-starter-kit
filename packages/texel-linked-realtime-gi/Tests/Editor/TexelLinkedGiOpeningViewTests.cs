using NUnit.Framework;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// What an opening fills of the view from a point (Docs/texel-linked-realtime-gi/design.md, Moving objects): as much of all round it, and of the view of a
    /// surface there however it faces, as rays from the point find.
    /// </summary>
    public class TexelLinkedGiOpeningViewTests {
        static readonly Vector3 s_bottom = new Vector3(40f, 1f, -25f);
        const float Width = 1f, Height = 2.1f;
        const int Directions = 20000;

        TestScene _scene;

        [SetUp]
        public void SetUp() {
            _scene = new TestScene();
        }

        [TearDown]
        public void TearDown() {
            _scene.Dispose();
        }

        [Test]
        public void AnOpeningIsSeenAsRaysDo([Values(-3f, -1f, -0.3f, -0.05f, 0.05f, 0.3f, 1f)] float outward, [Values(0f, 0.4f, 1.2f)] float across, [Values(-0.3f, 0.9f)] float up) {
            TexelLinkedGiDoorway doorway = Doorway(Width);
            Vector3 point = doorway.Middle + doorway.Outward * outward + doorway.Right * across + doorway.Up * up;
            var view = new TexelLinkedGiOpeningView(point, doorway, outward <= 0f);
            Vector3 towards = doorway.Outward * -Mathf.Sign(outward);
            (float share, _, Vector3 mean) = Rays(point, towards, doorway);
            Assert.That(view.Share, Is.EqualTo(share).Within(0.005f), "of all round");
            Assert.That(view.Fills, Is.EqualTo(4f * mean.magnitude).Within(0.01f), "of the view of a surface facing it");
            float worst = 0f;
            foreach (Vector3 normal in new[] { towards, -towards, doorway.Up, -doorway.Up, doorway.Right, -doorway.Right, (towards + doorway.Up).normalized, (towards - doorway.Right).normalized, (doorway.Up - towards).normalized }) {
                worst = Mathf.Max(worst, Mathf.Abs(Fills(view, normal) - Rays(point, normal, doorway).fills));
            }
            TestContext.WriteLine($"{share:P1} of all round, {view.Fills:P1} of the view of a surface facing it, at most {worst:P1} off for one that does not");
            // A doorway is twice as high as wide, and is taken for a round opening.
            Assert.That(worst, Is.LessThan(0.11f));
        }

        [Test]
        public void InAnOpeningEachSideOfAPointSeesItsRoom([Values(-0.45f, 0f, 0.3f)] float across, [Values(-1f, 0.5f)] float up) {
            TexelLinkedGiDoorway doorway = Doorway(Width);
            Vector3 point = doorway.Middle + doorway.Right * across + doorway.Up * up;
            foreach (bool fromFront in new[] { true, false }) {
                var view = new TexelLinkedGiOpeningView(point, doorway, fromFront);
                Assert.That(view.Share, Is.EqualTo(0.5f).Within(0.01f), "half of all round");
                Vector3 beyond = fromFront ? doorway.Outward : -doorway.Outward;
                Assert.That(Fills(view, beyond), Is.EqualTo(1f).Within(0.01f));
                Assert.That(Fills(view, -beyond), Is.EqualTo(0f).Within(0.01f));
                Assert.That(Fills(view, doorway.Up), Is.EqualTo(0.5f).Within(0.01f), "half of what lies along it");
            }
        }

        [Test]
        public void OnTheLineBetweenTwoOpeningsBothAreSeen() {
            // An edge that goes through the point is seen from neither side in the plane itself.
            TexelLinkedGiDoorway left = Doorway(Width, -Width * 0.5f), right = Doorway(Width, Width * 0.5f);
            Vector3 point = left.Middle + left.Right * (Width * 0.5f);
            TexelLinkedGiOpeningView one = new TexelLinkedGiOpeningView(point, left, true), other = new TexelLinkedGiOpeningView(point, right, true);
            Assert.That(one.Share, Is.EqualTo(0.25f).Within(0.01f));
            Assert.That(other.Share, Is.EqualTo(0.25f).Within(0.01f));
            Assert.That(Fills(one + other, left.Outward), Is.EqualTo(1f).Within(0.01f));
            Assert.That(Fills(one + other, left.Up), Is.EqualTo(0.5f).Within(0.01f));
        }

        [Test]
        public void InItsPlaneBesideItAnOpeningIsNotSeen() {
            TexelLinkedGiDoorway doorway = Doorway(Width);
            var view = new TexelLinkedGiOpeningView(doorway.Middle + doorway.Right * Width, doorway, true);
            Assert.That(view.Share, Is.EqualTo(0f).Within(1e-3f));
            Assert.That(view.Fills, Is.EqualTo(0f).Within(1e-3f));
        }

        [Test]
        public void FromAfarAnOpeningIsAsGoodAsAPoint([Values(-1f, 1f)] float side, [Values(0f, 0.6f, 0.95f)] float aslant) {
            TexelLinkedGiDoorway doorway = Doorway(Width);
            // From where it fills half a hundredth of the view of what faces it, which is where it is taken for one.
            float away = 2f * Mathf.Sqrt(doorway.Half.x * doorway.Half.y * Mathf.Sqrt(1f - aslant * aslant) / (Mathf.PI * TexelLinkedGiOpeningView.Least));
            Vector3 point = doorway.Middle + away * (side * Mathf.Sqrt(1f - aslant * aslant) * doorway.Outward + aslant * (0.8f * doorway.Right + 0.6f * doorway.Up));
            var exact = new TexelLinkedGiOpeningView(point, doorway, side < 0f);
            TexelLinkedGiOpeningView afar = TexelLinkedGiOpeningView.FromAfar(point, doorway);
            TestContext.WriteLine($"{away:F1} m away it fills {exact.Fills:P2} of the view, {afar.Fills:P2} as a point");
            Assert.That(afar.Share, Is.EqualTo(exact.Share).Within(0.03f * exact.Share));
            Assert.That((afar.Towards - exact.Towards).magnitude, Is.LessThan(0.03f * exact.Towards.magnitude));
        }

        [Test]
        public void TwoSideBySideAreSeenAsOneWideOne([Values(-0.1f, -0.8f, 0.5f)] float outward) {
            TexelLinkedGiDoorway left = Doorway(Width, -Width * 0.5f), right = Doorway(Width, Width * 0.5f), wide = Doorway(2f * Width);
            Vector3 point = wide.Middle + wide.Outward * outward + wide.Right * 0.2f;
            bool fromFront = outward <= 0f;
            TexelLinkedGiOpeningView both = new TexelLinkedGiOpeningView(point, left, fromFront) + new TexelLinkedGiOpeningView(point, right, fromFront), one = new TexelLinkedGiOpeningView(point, wide, fromFront);
            Assert.That(both.Share, Is.EqualTo(one.Share).Within(1e-4f));
            Assert.That(both.Fills, Is.EqualTo(one.Fills).Within(1e-4f));
            Assert.That((both.ByFacing - one.ByFacing).magnitude, Is.LessThan(1e-3f));
        }

        TexelLinkedGiDoorway Doorway(float width, float along = 0f) =>
            new TexelLinkedGiDoorway(_scene.Opening(s_bottom + new Vector3(along, 0f, 0f), Vector3.forward, new Vector2(width, Height), 0.2f));

        static float Fills(TexelLinkedGiOpeningView view, Vector3 normal) => Mathf.Max(Vector3.Dot(view.ByFacing, normal) + view.ByFacing.w, 0f);

        /// <summary>
        /// Of the directions all round a point, how many go through openings, how much of the view of a surface that faces one way these fill, by the cosine, and
        /// their sum, over all of them.
        /// </summary>
        internal static (float share, float fills, Vector3 mean) Rays(Vector3 point, Vector3 normal, params TexelLinkedGiDoorway[] openings) {
            int through = 0;
            float cosines = 0f;
            Vector3 sum = Vector3.zero;
            for (int i = 0; i < Directions; i++) {
                // Evenly spread, on a spiral from pole to pole.
                float y = 1f - (2f * i + 1f) / Directions, ring = Mathf.Sqrt(1f - y * y), turn = i * 2.39996323f;
                var direction = new Vector3(ring * Mathf.Cos(turn), y, ring * Mathf.Sin(turn));
                foreach (TexelLinkedGiDoorway opening in openings) {
                    float away = Vector3.Dot(opening.Middle - point, opening.Outward), towards = Vector3.Dot(direction, opening.Outward);
                    // In its plane it is seen by the way it goes: out to the room behind.
                    Vector3 hit = away == 0f ? point - opening.Middle : point + direction * (away / towards) - opening.Middle;
                    if ((away == 0f ? towards : away * towards) <= 0f || Mathf.Abs(Vector3.Dot(hit, opening.Right)) > opening.Half.x || Mathf.Abs(Vector3.Dot(hit, opening.Up)) > opening.Half.y) {
                        continue;
                    }
                    through++;
                    cosines += Mathf.Max(Vector3.Dot(direction, normal), 0f);
                    sum += direction;
                    break;
                }
            }
            return (through / (float)Directions, 4f * cosines / Directions, sum / Directions);
        }
    }
}
