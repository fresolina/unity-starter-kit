using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// When a sun is drawn, and which way (Docs/texel-linked-realtime-gi/design.md, Slow changes): a few times an hour, ahead of its way, so that
    /// the mix of its drawings is always of where it is; and at once where it is when the time is set.
    /// </summary>
    public class TexelLinkedGiTurningTests {
        // The two drawings a light's is mixed of, as the runtime keeps them.
        sealed class Light {
            TexelLinkedGiTurning _turning;
            Vector3 _direct, _ahead;

            public int Here, Ahead;

            public Light(Vector3 forward) {
                _turning.Hold(forward);
                _direct = forward;
            }

            public bool OnItsWay => _turning.OnItsWay;
            public float Mix => _turning.Mix;

            /// <summary>Turns the light, and gives where its mixed light comes from.</summary>
            public Vector3 Turn(Vector3 now) {
                switch (_turning.Turn(now, out Vector3 ahead, out bool arrived)) {
                    case TexelLinkedGiTurning.Drawing.Here:
                        _direct = now;
                        Here++;
                        break;
                    case TexelLinkedGiTurning.Drawing.Ahead:
                        if (arrived) {
                            _direct = _ahead;
                        }
                        _ahead = ahead;
                        Ahead++;
                        break;
                }
                Assert.That(_turning.Mix, Is.InRange(0f, 1f));
                return Shown;
            }

            public Vector3 Shown => _turning.OnItsWay ? Vector3.Slerp(_direct, _ahead, _turning.Mix) : _direct;
        }

        // The sun's direction at an hour angle in degrees, at 55 degrees north, so many degrees off the equator.
        static Vector3 Sun(double hourAngle, double declination = 23.0) {
            double h = hourAngle * System.Math.PI / 180.0, d = declination * System.Math.PI / 180.0, latitude = 55.0 * System.Math.PI / 180.0;
            double up = System.Math.Sin(latitude) * System.Math.Sin(d) + System.Math.Cos(latitude) * System.Math.Cos(d) * System.Math.Cos(h);
            double north = System.Math.Cos(latitude) * System.Math.Sin(d) - System.Math.Sin(latitude) * System.Math.Cos(d) * System.Math.Cos(h);
            return -new Vector3((float)(-System.Math.Cos(d) * System.Math.Sin(h)), (float)up, (float)north).normalized;
        }

        [Test]
        public void TheLightIsThatOfWhereTheSunIs([Values(0.0001, 0.004, 0.02, 0.3, 1.7)] double aFrame, [Values(23.0, -10.0)] double declination) {
            // At 40 frames a second from a day of its real length, over days of 40 and 8 minutes and one of 30 seconds, to one of 5 seconds.
            double from = 20.0, to = aFrame < 0.001 ? 25.0 : 80.0;
            var light = new Light(Sun(from, declination));
            float most = 0f, step = 0f;
            Vector3 before = Sun(from, declination);
            for (double at = from; at < to; at += aFrame) {
                Vector3 now = Sun(at, declination), shown = light.Turn(now);
                most = Mathf.Max(most, Vector3.Angle(now, shown));
                step = Mathf.Max(step, Vector3.Angle(before, shown));
                before = shown;
            }
            float turned = Vector3.Angle(Sun(from, declination), Sun(to, declination));
            TestContext.WriteLine($"{light.Ahead} drawings in {turned:F0} degrees; at most {most:F3} degrees off, {step:F3} in a frame");
            Assert.That(light.Here, Is.Zero);
            Assert.That(light.Ahead, Is.InRange(1, (int)(1.3f * turned / TexelLinkedGiTurning.Step) + 2));
            // A quarter of a degree before it is known to turn, and one frame's turn in a day that is over in seconds.
            Assert.That(most, Is.LessThan(0.3f + 0.1f * (float)aFrame));
            Assert.That(step, Is.LessThan(0.3f + 1.2f * (float)aFrame));
        }

        [Test]
        public void ItStandsStillWithTheSun() {
            var light = new Light(Sun(30.0));
            for (double at = 30.0; at < 37.3; at += 0.01) {
                light.Turn(Sun(at));
            }
            int drawings = light.Ahead;
            Vector3 now = Sun(37.3), shown = light.Turn(now);
            Assert.That(Vector3.Angle(now, shown), Is.LessThan(0.05f));
            for (int i = 0; i < 1000; i++) {
                Assert.That(light.Turn(now), Is.EqualTo(shown));
            }
            Assert.That(light.Ahead, Is.EqualTo(drawings), "nothing is drawn meanwhile");
        }

        [Test]
        public void ItTurnsBackWithTheSun() {
            var light = new Light(Sun(30.0));
            var degrees = new List<double>();
            for (double at = 30.0; at < 40.0; at += 0.05) degrees.Add(at);
            for (double at = 40.0; at > 25.0; at -= 0.05) degrees.Add(at);
            foreach (double at in degrees) {
                Assert.That(Vector3.Angle(Sun(at), light.Turn(Sun(at))), Is.LessThan(0.3f), $"at {at}");
            }
            Assert.That(light.Here, Is.Zero);
            Assert.That(light.Ahead, Is.LessThan(20));
        }

        [Test]
        public void ASetTimeIsShownAtOnce() {
            var light = new Light(Sun(-60.0));
            for (double at = -60.0; at < -50.0; at += 0.05) {
                light.Turn(Sun(at));
            }
            Assert.That(light.OnItsWay, Is.True);
            Vector3 later = Sun(45.0);
            Assert.That(light.Turn(later), Is.EqualTo(later));
            Assert.That(light.Here, Is.EqualTo(1));
            Assert.That(light.OnItsWay, Is.False);
            // And on from there.
            for (double at = 45.0; at < 60.0; at += 0.05) {
                Assert.That(Vector3.Angle(Sun(at), light.Turn(Sun(at))), Is.LessThan(0.3f), $"at {at}");
            }
            Assert.That(light.Here, Is.EqualTo(1));
        }

        [Test]
        public void ASetTimeIsToldFromTheSunsWayWhereverItIsOnThat([Values(0, 1, 2, 3, 4, 5, 6, 7, 8, 9)] int tenths, [Values(-1.0, 1.0)] double sign) {
            // Six degrees at once: more than it goes by itself, though less from the drawing it has just passed or is about to reach.
            var light = new Light(Sun(20.0));
            double at = 20.0;
            for (int drawings = 0; drawings < 4 || light.Mix < 0.1f * tenths; at += 0.02) {
                int before = light.Ahead;
                light.Turn(Sun(at));
                drawings += light.Ahead - before;
            }
            Vector3 set = Sun(at + sign * 6.0 / Mathf.Cos(23f * Mathf.Deg2Rad));
            Assert.That(light.Turn(set), Is.EqualTo(set));
            Assert.That(light.Here, Is.EqualTo(1));
        }

        [Test]
        public void ALightThatWandersIsFollowed() {
            // Not a sun: a lamp swung by hand, whose way nobody knows.
            var random = new System.Random(3);
            Vector3 now = Vector3.down, towards = Vector3.right;
            var light = new Light(now);
            for (int i = 0; i < 4000; i++) {
                var push = new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f);
                towards = Vector3.ProjectOnPlane(towards + push * 0.3f, now).normalized;
                now = Quaternion.AngleAxis(0.1f, Vector3.Cross(now, towards)) * now;
                Assert.That(Vector3.Angle(now, light.Turn(now)), Is.LessThan(0.8f), $"step {i}");
            }
        }
    }
}
