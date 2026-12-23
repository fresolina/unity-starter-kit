using NUnit.Framework;
using UnityEngine;

namespace Acurati.DynamicSky.Tests {
    /// <summary>What the eye adapts to in a view: the room, and a bright window or flame, or a dark doorway, only by how much of the view it fills.</summary>
    public class SkyLightMeterTests {
        // Luminances in nits as Playground has them: a dim room by day, the landscape outside its window, a room lit by a candle, its flame.
        const float Room = 5f, Outside = 6000f, CandleLit = 0.01f, Flame = 2000f;
        // The component's default.
        const float Limit = 3f;

        // log2 of what a view is adapted to, of which `share` is `other` and the rest `rest`, with some spread as real rooms have. An `other` of 0 is black.
        static float Adapted(float rest, float other, float share) {
            var meter = new SkyLightMeter();
            const int pixels = 4096;
            int others = Mathf.RoundToInt(pixels * share);
            for (int i = 0; i < pixels; i++) {
                // Two stops of spread, the same for either part.
                float spread = Mathf.Repeat(i * 0.618034f, 1f) * 2f - 1f, nits = i < others ? other : rest;
                meter.Add(nits > 0f ? Stops(nits) + spread : Stops(SkyLightMeter.Darkest), 1f);
            }
            return meter.Adapted(Limit);
        }

        static float Stops(float nits) => Mathf.Log(nits, 2f);

        [Test]
        public void AnEvenViewIsAdaptedToItsLight() {
            var meter = new SkyLightMeter();
            for (int i = 0; i < 100; i++) {
                meter.Add(Stops(37f), 1f);
            }
            Assert.AreEqual(Stops(37f), meter.Adapted(Limit), 1e-3f);
        }

        [Test]
        public void NothingMeteredIsNotANumber() {
            var meter = new SkyLightMeter();
            Assert.IsNaN(meter.Adapted(Limit));
            meter.Add(3f, 1f);
            meter.Clear();
            Assert.IsNaN(meter.Adapted(Limit));
        }

        // The fault this meter is made against: 2 % of the view in a window closed the exposure by six stops, a flame by up to fourteen.
        [TestCase(Room, Outside, 0.02f, 0.2f, TestName = "AWindowAtTheEdgeHardlyDarkensTheRoom")]
        [TestCase(Room, Outside, 0.1f, 1f, TestName = "AWindowInViewDarkensTheRoomALittle")]
        [TestCase(CandleLit, Flame, 0.02f, 0.2f, TestName = "AFlameHardlyDarkensWhatItLights")]
        [TestCase(CandleLit, Flame, 0.15f, 1.5f, TestName = "AFireUpCloseDarkensTheRoomALittle")]
        public void ABrightPartOfTheView(float rest, float bright, float share, float most) {
            float change = Adapted(rest, bright, share) - Adapted(rest, bright, 0f);
            Assert.That(change, Is.InRange(0f, most));
        }

        [Test]
        public void AWindowThatFillsTheViewIsAdaptedTo() {
            Assert.AreEqual(Stops(Outside), Adapted(Room, Outside, 0.95f), 0.5f);
        }

        [Test]
        public void TheMoreOfTheViewIsBrightTheMoreItIsAdaptedToWithoutASuddenStep() {
            float before = Adapted(Room, Outside, 0f);
            for (float share = 0.01f; share <= 1f; share += 0.01f) {
                float now = Adapted(Room, Outside, share);
                Assert.GreaterOrEqual(now, before - 1e-3f, "share " + share);
                Assert.Less(now - before, 1f, "share " + share);
                before = now;
            }
        }

        [Test]
        public void HowMuchBrighterTheBrightPartIsMakesNoDifferenceBeyondTheLimit() {
            Assert.AreEqual(Adapted(Room, 1000f, 0.1f), Adapted(Room, 100000f, 0.1f), 1e-2f);
        }

        // Black stays black at any exposure: counted as dark, half a view of it opened the exposure to its limit and whitened the other half.
        [Test]
        public void WhatIsBlackDoesNotCount([Values(Outside, Room, CandleLit)] float lit, [Values(0.1f, 0.35f, 0.5f, 0.7f, 0.85f)] float share) {
            Assert.AreEqual(Adapted(lit, 0f, 0f), Adapted(lit, 0f, share), 0.5f);
        }

        [Test]
        public void ButWhereThereIsHardlyAnythingElseItIsDark() {
            Assert.AreEqual(Stops(SkyLightMeter.Darkest), Adapted(Room, 0f, 1f), 1e-2f);
            Assert.Less(Adapted(Room, 0f, 0.98f), Adapted(Room, 0f, 0f) - 8f, "a lamp far away in the dark");
        }

        [Test]
        public void ADarkRoomSeenFromOutdoorsHardlyBrightensThem() {
            Assert.That(Adapted(Outside, 0.1f, 0.35f) - Adapted(Outside, 0.1f, 0f), Is.InRange(-1f, 0f));
            Assert.That(Adapted(Outside, 0.1f, 0.45f) - Adapted(Outside, 0.1f, 0f), Is.InRange(-2.5f, 0f));
            Assert.AreEqual(Stops(0.1f), Adapted(Outside, 0.1f, 0.95f), 1f, "from its doorway it is adapted to");
        }

        [Test]
        public void APixelCountsByItsWeight() {
            var meter = new SkyLightMeter();
            for (int i = 0; i < 1000; i++) {
                meter.Add(2f, 3f);
                meter.Add(4f, 1f);
            }
            // Of 4000, the darkest 1200 do not count: 1800 at 2 and 1000 at 4.
            Assert.AreEqual((1800f * 2f + 1000f * 4f) / 2800f, meter.Adapted(Limit), 1e-2f);
        }

        // The definition, gone round until it stands still, against the meter's way of finding it.
        [Test]
        public void ItIsTheAverageWithTheLimitsAppliedToItself() {
            var random = new System.Random(5);
            for (int view = 0; view < 20; view++) {
                var meter = new SkyLightMeter();
                var stops = new float[2000];
                float split = (float)random.NextDouble(), gap = (float)random.NextDouble() * 20f;
                for (int i = 0; i < stops.Length; i++) {
                    stops[i] = -5f + (float)(random.NextDouble() + random.NextDouble()) * 2f + (random.NextDouble() < split ? gap : 0f);
                    meter.Add(stops[i], 1f);
                }
                System.Array.Sort(stops);
                int first = stops.Length * 3 / 10;
                float expected = stops[first];
                for (int round = 0; round < 2000; round++) {
                    double sum = 0;
                    for (int i = first; i < stops.Length; i++) {
                        // Three stops up; five down, and a quarter of the rest.
                        float off = Mathf.Min(stops[i] - expected, Limit);
                        sum += expected + (off < -5f ? -5f + (off + 5f) * 0.25f : off);
                    }
                    expected = (float)(sum / (stops.Length - first));
                }
                // The bins are an eighth of a stop.
                Assert.AreEqual(expected, meter.Adapted(Limit), 0.13f, $"view {view}, {split:P0} of it {gap:F1} stops brighter");
            }
        }
    }
}
