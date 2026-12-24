using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.DynamicSky.Tests {
    /// <summary>
    /// When the sky's ambient light is drawn anew, and how it goes from one drawing to the next (Docs/dynamic-sky/design.md, Ambient light): often
    /// where the light changes fast, and at an even rate at any speed of the clock, with no rest between.
    /// </summary>
    public class SkyAmbientStepsTests {
        const float Interval = 0.25f;
        // Frames from asking for a drawing to having it, as a readback from the GPU takes.
        const int Latency = 3;

        // The clear sky's mean light by the sine of the sun's height, in nits, as measured on 2026-12-24.
        static readonly (float sine, float nits)[] s_light = {
            (-0.6f, 0.005f), (-0.222f, 0.005f), (-0.192f, 0.0263f), (-0.161f, 0.13f), (-0.13f, 0.834f), (-0.099f, 3.88f), (-0.067f, 24.1f), (-0.036f, 83.3f), (-0.004f, 268f),
            (0.027f, 576f), (0.06f, 954f), (0.091f, 1290f), (0.122f, 1626f), (0.186f, 2206f), (0.252f, 2753f), (0.319f, 3240f), (0.386f, 3612f), (0.514f, 4335f), (0.81f, 6333f),
        };

        static float Stops(float sine) {
            for (int i = 1; i < s_light.Length; i++) {
                if (sine <= s_light[i].sine) {
                    float t = Mathf.InverseLerp(s_light[i - 1].sine, s_light[i].sine, sine);
                    return Mathf.Lerp(Mathf.Log(s_light[i - 1].nits, 2f), Mathf.Log(s_light[i].nits, 2f), t);
                }
            }
            return Mathf.Log(s_light[^1].nits, 2f);
        }

        // Where the sun is at 55 degrees north on a summer's day, by the hours since noon: west is x, up y and south z.
        static Vector3 Sun(double hours) {
            const double latitude = 55.0 * Math.PI / 180.0, declination = 20.0 * Math.PI / 180.0;
            double h = hours * Math.PI / 12.0, cos = Math.Cos(declination), sin = Math.Sin(declination);
            return new Vector3((float)(cos * Math.Sin(h)), (float)(Math.Sin(latitude) * sin + Math.Cos(latitude) * cos * Math.Cos(h)),
                (float)(Math.Sin(latitude) * cos * Math.Cos(h) - Math.Cos(latitude) * sin));
        }

        static float SunSin(double hours) => Sun(hours).y;

        static SkyAmbientSteps.Sky At(double hours) => new SkyAmbientSteps.Sky { Sun = Sun(hours) };

        // A sun by the sine of its height alone.
        static Vector3 High(float sine) => new Vector3(Mathf.Sqrt(1f - sine * sine), sine, 0f);

        // Runs the sky as DynamicSky does, a light drawn being that of the sky it was drawn for: what is shown each frame, in stops.
        sealed class Run {
            SkyAmbientSteps _steps;
            float _shown, _from, _to, _share = 1f, _asked = -100f, _arrived, _pendingLight;
            int _pending = -1;
            bool _has;

            public int Drawings;
            public float Shown => Mathf.Log(_shown, 2f);

            public void Frame(SkyAmbientSteps.Sky sky, float time, float light) {
                if (_pending >= 0 && --_pending < 0) {
                    if (_has) {
                        _from = _shown;
                        _to = _pendingLight;
                        _share = 0f;
                        _steps.Arrive(sky, time - _arrived, Interval, time);
                    } else {
                        _shown = _to = _pendingLight;
                        _has = true;
                    }
                    _arrived = time;
                }
                bool jumping = _steps.AfterJump && _share < 1f;
                if (_steps.Due(sky) && _pending < 0 && (time - _asked >= Interval || !_steps.Any) && (!jumping || _steps.Jumped)) {
                    _steps.Draw(sky);
                    _asked = time;
                    _pending = Latency;
                    _pendingLight = light;
                    Drawings++;
                }
                if (_share < 1f) {
                    _share = _steps.Share(sky, time);
                    _shown = Mathf.Lerp(_from, _to, _share);
                }
            }
        }

        [Test]
        public void TheLightGoesOnEvenlyFromDayToNight([Values(5f, 20f, 60f)] float minutesADay) {
            var run = new Run();
            const float frame = 1f / 60f;
            double hoursAFrame = 24.0 / (minutesADay * 60.0) * frame;
            var shown = new List<float>();
            var sky = new List<float>();
            // From two hours before the sun sets until the sky is as dark as it gets.
            double hours = 6.0;
            float time = 0f;
            for (; SunSin(hours) > -0.21f; hours += hoursAFrame, time += frame) {
                float light = Mathf.Pow(2f, Stops(SunSin(hours)));
                run.Frame(At(hours), time, light);
                shown.Add(run.Shown);
                sky.Add(Mathf.Log(light, 2f));
            }
            // Over each fifth of a step's time or so, against how fast the sky itself goes there: never at rest, never in a burst.
            int window = Mathf.Max(4, (int)(0.0015 / Math.Abs(SunSin(8.5 + hoursAFrame) - SunSin(8.5)))), begin = shown.Count / 4;
            float slowest = float.MaxValue, fastest = 0f, behind = 0f;
            for (int i = begin; i + window < shown.Count; i++) {
                // The rate a step ago is what is shown now: the fastest and slowest near by.
                float least = float.MaxValue, most = 0f;
                for (int j = Mathf.Max(i - 8 * window, 0); j <= i; j += window) {
                    float rate = sky[j] - sky[j + window];
                    least = Mathf.Min(least, rate);
                    most = Mathf.Max(most, rate);
                }
                float went = shown[i] - shown[i + window];
                slowest = Mathf.Min(slowest, went / Mathf.Max(least, 1e-6f));
                fastest = Mathf.Max(fastest, went / most);
                behind = Mathf.Max(behind, shown[i] - sky[i]);
            }
            TestContext.WriteLine($"{run.Drawings} drawings; the light goes {slowest:F2} to {fastest:F2} times as fast as the sky's; at most {behind:F2} stops behind it");
            Assert.That(run.Drawings, Is.InRange(25, 50));
            Assert.That(slowest, Is.GreaterThan(0.4f));
            Assert.That(fastest, Is.LessThan(1.8f));
            Assert.That(behind, Is.LessThan(1.3f), "it had been held for 3 to 5 stops");
        }

        [Test]
        public void MostOfADaysDrawingsAreInItsTwilights() {
            int Drawings(double from, double to) {
                SkyAmbientSteps steps = default;
                int count = 0;
                for (double hours = from; hours < to; hours += 0.001) {
                    SkyAmbientSteps.Sky sky = At(hours);
                    if (steps.Due(sky)) {
                        steps.Draw(sky);
                        count++;
                    }
                }
                return count;
            }
            Assert.That(Drawings(0.0, 24.0), Is.InRange(80, 125), "in a day");
            Assert.That(Drawings(0.0, 4.0), Is.InRange(1, 2), "with a high sun");
            Assert.That(Drawings(7.3, 11.0), Is.InRange(25, 50), "in a twilight");
        }

        [Test]
        public void ASetTimeIsShownWithinASecond([Values(0, 1, 2)] int framesAfterADrawing) {
            // In a day of its real length, where a step takes minutes; also when the time is set while a drawing is on its way.
            var run = new Run();
            const float frame = 1f / 60f;
            float time = 0f;
            double hours = 8.4;
            void Frames(int count) {
                for (int i = 0; i < count; i++, time += frame, hours += frame / 3600.0) {
                    run.Frame(At(hours), time, Mathf.Pow(2f, Stops(SunSin(hours))));
                }
            }
            int drawings = 0;
            while (drawings < 3) {
                Frames(1);
                drawings = run.Drawings;
            }
            Frames(framesAfterADrawing);
            float before = run.Shown;
            hours = 4.0;
            Frames(2);
            Assert.That(run.Shown, Is.EqualTo(before).Within(0.5f), "not at once");
            Frames(90);
            Assert.That(run.Shown, Is.EqualTo(Stops(SunSin(hours))).Within(0.01f));
        }

        [Test]
        public void ASetTimeIsShownWithinASecondThoughTheClockRunsFast([Values(3f, 5f, 20f)] float minutesADay, [Values(0.0, 15.0)] double fromHours) {
            // Set to a twilight, in which the next steps are due while the light is still on its way there: it goes there first, and then on with the sky.
            var run = new Run();
            const float frame = 1f / 60f;
            float time = 0f;
            double hours = fromHours, perFrame = 24.0 / (minutesADay * 60.0) * frame;
            void Frames(int count) {
                for (int i = 0; i < count; i++, time += frame, hours += perFrame) {
                    run.Frame(At(hours), time, Mathf.Pow(2f, Stops(SunSin(hours))));
                }
            }
            Frames(240);
            hours = 8.8;
            Frames(75);
            for (int i = 0; i < 300; i++) {
                Frames(1);
                Assert.That(run.Shown, Is.EqualTo(Stops(SunSin(hours))).Within(5f / minutesADay + 0.8f), $"{1.25f + i * frame:F2} s after it was set");
            }
        }

        [Test]
        public void ASunAsHighOnTheOtherSideIsAnotherSky() {
            // Slept from evening to morning: the height is the same, and the bright side of the sky is not.
            SkyAmbientSteps steps = default;
            steps.Draw(At(7.8));
            Assert.That(SkyAmbientSteps.Between(At(7.8), At(-7.8)), Is.LessThan(0.01f), "as high");
            Assert.That(steps.Due(At(7.8001)), Is.False);
            Assert.That(steps.Due(At(-7.8)), Is.True);
            Assert.That(steps.Jumped, Is.True);
            steps.Draw(At(-7.8));
            Assert.That(steps.AfterJump, Is.True);
            Assert.That(steps.Due(At(-7.7999)), Is.False);
        }

        [Test]
        public void AStoppedClockLetsTheLastDrawingShow() {
            var run = new Run();
            const float frame = 1f / 60f;
            float time = 0f;
            double hours = 8.0;
            int drawings = 0;
            float drawn = 0f;
            void Frames(int count, double speed) {
                for (int i = 0; i < count; i++, time += frame, hours += speed * frame) {
                    float light = Stops(SunSin(hours));
                    run.Frame(At(hours), time, Mathf.Pow(2f, light));
                    drawn = run.Drawings != drawings ? light : drawn;
                    drawings = run.Drawings;
                }
            }
            // Until a third of the way after a drawing.
            Frames(600, 0.02);
            int now = drawings;
            while (drawings == now) Frames(1, 0.02);
            Frames(20, 0.02);
            Assert.That(Mathf.Abs(run.Shown - drawn), Is.GreaterThan(0.1f), "on its way");
            Frames(25, 0.0);
            Assert.That(Mathf.Abs(run.Shown - drawn), Is.GreaterThan(0.1f), "and stopped there");
            Frames(90, 0.0);
            Assert.That(run.Shown, Is.EqualTo(drawn).Within(1e-3f));
        }

        [Test]
        public void TheMoonCountsOnlyWhereTheSunDoesNot() {
            SkyAmbientSteps.Sky Moon(float sun, float height) => new SkyAmbientSteps.Sky { Sun = High(sun), MoonSin = height, MoonLit = 1f };
            Assert.That(SkyAmbientSteps.Between(Moon(0.4f, 0f), Moon(0.4f, 0.8f)), Is.Zero, "by day");
            Assert.That(SkyAmbientSteps.Between(Moon(-0.4f, 0f), Moon(-0.4f, 0.8f)), Is.InRange(4f, 12f), "by night");
            Assert.That(SkyAmbientSteps.Between(Moon(-0.4f, -0.8f), Moon(-0.4f, 0f)), Is.Zero, "below the horizon");
        }

        [Test]
        public void HazeAndAnotherSkyCountToo() {
            var sky = new SkyAmbientSteps.Sky { Sun = High(0.7f), Haze = 0.1f, Kind = 1 };
            SkyAmbientSteps steps = default;
            Assert.That(steps.Due(sky), Is.True, "the first");
            steps.Draw(sky);
            Assert.That(steps.Due(sky), Is.False);
            for (float height = 0.7f; height > 0.55f; height -= 0.01f) {
                sky.Sun = High(height);
                Assert.That(steps.Due(sky), Is.False, "the height of a high sun does not");
            }
            sky.Haze = 0.21f;
            Assert.That(steps.Due(sky), Is.True);
            steps.Draw(sky);
            sky.Kind = 2;
            Assert.That(steps.Due(sky), Is.True);
            steps.Draw(sky);
            steps.Reset();
            Assert.That(steps.Due(sky), Is.True, "after a reset");
        }
    }
}
