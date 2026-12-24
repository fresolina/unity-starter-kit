using System;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// How much of the light on a side of a door's leaf comes from beyond its doorway (Docs/texel-linked-realtime-gi/design.md, Rooms and openings): none on a
    /// side turned away from it, and on the other as much as rays from it find.
    /// </summary>
    public class TexelLinkedGiDoorwayTests {
        static readonly Vector3 s_bottom = new Vector3(40f, 1f, -25f);
        static readonly TexelLinkedGiDoorway[] s_none = Array.Empty<TexelLinkedGiDoorway>();
        const float Width = 1f, Height = 2.1f, Thickness = 0.06f;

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
        public void EachSideOfAShutLeafTakesItsOwnRoomsLight([Values(-0.17f, -0.1f, -0.07f, 0f, 0.07f, 0.1f, 0.17f)] float hung) {
            // In the middle of a wall of 20 cm, flush with either face, and hung before one.
            TexelLinkedGiDoorway doorway = Doorway(0.2f);
            Vector3 middle = doorway.Middle + doorway.Outward * hung;
            Assert.That(FromBehind(doorway, middle, 0f, 1f, 0f), Is.EqualTo(1f), "the side the room behind sees");
            Assert.That(FromBehind(doorway, middle, 0f, -1f, 0f), Is.EqualTo(0f), "the side the room in front sees");
        }

        [Test]
        public void ASwungLeafSeesTheDoorwayAsRaysDo([Values(5f, 25f, 50f, 90f, 100f, 150f)] float angle, [Values(-1f, 1f)] float into) {
            // Hinged at one side of the doorway, swung into the room in front (-1) or behind (1).
            TexelLinkedGiDoorway doorway = Doorway(0.02f);
            Vector3 middle = Middle(doorway, angle, into);
            // The side that faced the other room when shut looks at the doorway, the other one away from it.
            float towards = FromBehind(doorway, middle, angle * into, -into, 1f), away = FromBehind(doorway, middle, angle * into, into, 1f);
            float beyond = Rays(doorway, middle, angle * into, -into, into);
            TestContext.WriteLine($"{beyond:P1} of its view, worked out as {(into < 0f ? towards : 1f - towards):P1}");
            Assert.That(into < 0f ? towards : 1f - towards, Is.EqualTo(beyond).Within(0.04f));
            Assert.That(away, Is.EqualTo(into < 0f ? 0f : 1f), "its other side has only the light of the room it stands in");
        }

        [Test]
        public void ALeafHungInItsMiddleSeesBothRoomsAsRaysDo([Values(10f, 30f, 60f, 89f, 91f, 100f)] float angle) {
            // As a revolving door: half of it in each room, so that each half of a side looks into its own.
            TexelLinkedGiDoorway doorway = Doorway(0.02f);
            foreach (float side in new[] { -1f, 1f }) {
                float seen = FromBehind(doorway, doorway.Middle, angle, side, 1f), rays = RaysFromTheMiddle(doorway, angle, side);
                TestContext.WriteLine($"{rays:P1} of its light from behind, worked out as {seen:P1}");
                Assert.That(seen, Is.EqualTo(rays).Within(0.06f));
            }
        }

        [Test]
        public void ALeafReachesIntoTheRoomItSwingsInto([Values(-1f, 1f)] float into) {
            TexelLinkedGiDoorway doorway = Doorway(0.2f);
            Vector2 Reach(Vector3 middle, float angle) => doorway.Reach(middle, Turned(doorway, angle) * (Width * 0.5f), doorway.Up * (Height * 0.5f));
            Assert.That(Reach(doorway.Middle, 0f).x, Is.Zero, "shut in its wall");
            float before = 0f;
            for (float angle = 0f; angle <= 110f; angle += 0.5f) {
                Vector2 now = Reach(Middle(doorway, angle, into), angle * into);
                Assert.That(now.x, Is.InRange(before, before + 0.25f), $"at {angle} degrees");
                Assert.That(now.y, Is.EqualTo(now.x > 0f && into > 0f ? 1f : 0f), $"at {angle} degrees");
                before = now.x;
            }
            Assert.That(before, Is.EqualTo(1f));
            Assert.That(Reach(doorway.Middle + doorway.Outward * (0.17f * into), 0f).x, Is.EqualTo(1f).Within(1e-3f), "one hung before the wall is in the room, shut or not");
            Vector2 both = Reach(doorway.Middle, 80f * into);
            Assert.That(both.x, Is.EqualTo(1f));
            Assert.That(both.y, Is.EqualTo(0.5f).Within(1e-3f), "one hung in its middle in both");
        }

        [Test]
        public void ASwingChangesItEvenly() {
            // From shut to wide open: never a jump, which would show as a flash on the leaf.
            TexelLinkedGiDoorway doorway = Doorway(0.2f);
            float before = 1f;
            for (float angle = 0f; angle <= 110f; angle += 1f) {
                Vector3 middle = Middle(doorway, angle, -1f);
                float open = Mathf.Clamp01(angle / 100f), now = FromBehind(doorway, middle, -angle, 1f, open);
                Assert.That(now, Is.LessThanOrEqualTo(before + 0.02f).And.GreaterThan(before - 0.06f), $"at {angle} degrees");
                Assert.That(FromBehind(doorway, middle, -angle, -1f, open), Is.LessThan(0.01f), $"its other side, at {angle} degrees");
                before = now;
            }
            Assert.That(before, Is.LessThan(0.3f));
        }

        [Test]
        public void AnOpenHalfOfAWideDoorwayIsSeenToo() {
            TexelLinkedGiDoorway doorway = Doorway(0.02f), other = Doorway(0.02f, Width), upstairs = Doorway(0.02f, 0f, 3f), acrossTheRoom = Doorway(0.02f, 0f, 0f, 4f);
            Assert.That(doorway.IsBeside(other), Is.True);
            Assert.That(doorway.IsBeside(acrossTheRoom), Is.False, "in another wall");
            Vector3 middle = Middle(doorway, 90f, -1f);
            float alone = FromBehind(doorway, middle, -90f, 1f, 1f), both = FromBehind(doorway, middle, -90f, 1f, 1f, other), wide = Rays(Doorway(0.02f, Width * 0.5f, 0f, 0f, 2f), middle, -90f, 1f, -1f);
            Assert.That(both, Is.EqualTo(wide).Within(0.04f));
            Assert.That(both, Is.GreaterThan(alone + 0.04f));
            Assert.That(FromBehind(doorway, middle, -90f, 1f, 1f, upstairs), Is.EqualTo(alone).Within(0.05f), "little of one far above");
        }

        // A doorway 1 x 2.1 m, moved along its wall, up and out of it, and that many times as wide.
        TexelLinkedGiDoorway Doorway(float depth, float along = 0f, float up = 0f, float outward = 0f, float wide = 1f) =>
            new TexelLinkedGiDoorway(_scene.Opening(s_bottom + new Vector3(along, up, outward), Vector3.forward, new Vector2(Width * wide, Height), depth, door: true));

        // The middle of a leaf hinged at the left side of the doorway, swung by an angle into the room behind (1) or in front (-1).
        static Vector3 Middle(TexelLinkedGiDoorway doorway, float angle, float into) =>
            doorway.Middle - doorway.Right * (Width * 0.5f) + Turned(doorway, angle * into) * (Width * 0.5f);

        // Along a leaf from its hinge, turned towards the room behind by an angle.
        static Vector3 Turned(TexelLinkedGiDoorway doorway, float angle) =>
            doorway.Right * Mathf.Cos(angle * Mathf.Deg2Rad) + doorway.Outward * Mathf.Sin(angle * Mathf.Deg2Rad);

        // The side of a leaf that faces the room behind (1), or the one in front (-1), when it is shut.
        static Vector3 Normal(TexelLinkedGiDoorway doorway, float angle, float side) =>
            (doorway.Outward * Mathf.Cos(angle * Mathf.Deg2Rad) - doorway.Right * Mathf.Sin(angle * Mathf.Deg2Rad)) * side;

        static float FromBehind(TexelLinkedGiDoorway doorway, Vector3 middle, float angle, float side, float open, params TexelLinkedGiDoorway[] beside) {
            Vector3 normal = Normal(doorway, angle, side);
            return doorway.FromBehind(middle + normal * (Thickness * 0.5f), Turned(doorway, angle) * (Width * 0.5f), doorway.Up * (Height * 0.5f), normal, open, beside);
        }

        // Of a leaf hung in the middle of the doorway, how much of the light on a side comes from the room behind: by the wall's plane, which rays from
        // either half of it cross through the doorway or not.
        static float RaysFromTheMiddle(TexelLinkedGiDoorway doorway, float angle, float side) {
            var random = new System.Random(9);
            float Next() => (float)random.NextDouble();
            Vector3 normal = Normal(doorway, angle, side), along = Turned(doorway, angle);
            int behind = 0, rays = 60000;
            for (int i = 0; i < rays; i++) {
                Vector3 from = normal * (Thickness * 0.5f) + along * ((Next() - 0.5f) * Width) + doorway.Up * ((Next() - 0.5f) * Height);
                float r = Mathf.Sqrt(Next()), turn = Next() * 2f * Mathf.PI;
                Vector3 direction = normal * Mathf.Sqrt(1f - r * r) + along * (r * Mathf.Cos(turn)) + doorway.Up * (r * Mathf.Sin(turn));
                float depth = Vector3.Dot(from, doorway.Outward), towards = Vector3.Dot(direction, doorway.Outward);
                bool ends = depth > 0f;
                if (depth * towards < 0f) {
                    Vector3 hit = from - direction * (depth / towards);
                    ends ^= Mathf.Abs(Vector3.Dot(hit, doorway.Right)) < doorway.Half.x && Mathf.Abs(Vector3.Dot(hit, doorway.Up)) < doorway.Half.y;
                }
                behind += ends ? 1 : 0;
            }
            return behind / (float)rays;
        }

        // The share of rays from all over a side of a leaf, cosine-weighted, that leave its room through the doorway. `into`: the room it stands in.
        static float Rays(TexelLinkedGiDoorway doorway, Vector3 middle, float angle, float side, float into) {
            var random = new System.Random(5);
            float Next() => (float)random.NextDouble();
            Vector3 normal = Normal(doorway, angle, side), along = Turned(doorway, angle);
            float face = into * doorway.HalfDepth;
            int through = 0, rays = 60000;
            for (int i = 0; i < rays; i++) {
                Vector3 from = middle + normal * (Thickness * 0.5f) + along * ((Next() - 0.5f) * Width) + doorway.Up * ((Next() - 0.5f) * Height);
                float r = Mathf.Sqrt(Next()), turn = Next() * 2f * Mathf.PI;
                Vector3 direction = normal * Mathf.Sqrt(1f - r * r) + along * (r * Mathf.Cos(turn)) + doorway.Up * (r * Mathf.Sin(turn));
                float depth = Vector3.Dot(from - doorway.Middle, doorway.Outward), towards = Vector3.Dot(direction, doorway.Outward);
                // Already in the opening or beyond it, near the hinge: it sees out by the way it goes.
                if (depth * into < doorway.HalfDepth) {
                    through += towards * into < 0f ? 1 : 0;
                    continue;
                }
                if (towards * into >= 0f) {
                    continue;
                }
                Vector3 hit = from + direction * ((face - depth) / towards) - doorway.Middle;
                through += Mathf.Abs(Vector3.Dot(hit, doorway.Right)) < doorway.Half.x && Mathf.Abs(Vector3.Dot(hit, doorway.Up)) < doorway.Half.y ? 1 : 0;
            }
            return through / (float)rays;
        }
    }
}
