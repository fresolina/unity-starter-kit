using NUnit.Framework;
using UnityEngine;

namespace Acurati.DynamicSky.Tests {
    /// <summary>What the eye adapts to in a view: the room, and a bright window or flame, or a dark doorway, only by how much of the view it fills; and hardly to the dark.</summary>
    public class SkyLightMeterTests {
        // Luminances in nits as Playground has them: a dim room by day, the landscape outside its window, a flame, a room by a fire, one by a candle, and one with no light but what
        // the room next to it lets in. The last is what Dark EV comes to there.
        const float Room = 5f, Outside = 6000f, Flame = 2000f, FireLit = 0.5f, CandleLit = 0.02f, Unlit = 0.00015f, Dark = 0.0027f;
        const float Limit = 3f;

        // log2 of what a view is adapted to, of which `share` is `other` and the rest `rest`, with some spread as real rooms have. 0 is black.
        static float Adapted(float rest, float other, float share) {
            var meter = new SkyLightMeter();
            const int pixels = 4096;
            int others = Mathf.RoundToInt(pixels * share);
            for (int i = 0; i < pixels; i++) {
                // Two stops of spread, the same for either part.
                float spread = Mathf.Repeat(i * 0.618034f, 1f) * 2f - 1f;
                meter.Add(Stops(i < others ? other : rest) + spread, 1f);
            }
            return Adapted(meter);
        }

        static float Adapted(SkyLightMeter meter) => meter.Adapted(Limit, Stops(Dark));

        static float Stops(float nits) => nits > 0f ? Mathf.Log(nits, 2f) : float.NegativeInfinity;

        [Test]
        public void AnEvenViewIsAdaptedToItsLight() {
            var meter = new SkyLightMeter();
            for (int i = 0; i < 100; i++) {
                meter.Add(Stops(37f), 1f);
            }
            Assert.AreEqual(Stops(37f), Adapted(meter), 1e-2f);
        }

        [Test]
        public void ItCanBeReadTwice() {
            var meter = new SkyLightMeter();
            for (int i = 0; i < 100; i++) {
                meter.Add(Stops(i % 4 == 0 ? FireLit : Unlit), 1f);
            }
            Assert.AreEqual(Adapted(meter), Adapted(meter));
        }

        [Test]
        public void NothingMeteredIsNotANumber() {
            var meter = new SkyLightMeter();
            Assert.IsNaN(Adapted(meter));
            meter.Add(3f, 1f);
            meter.Clear();
            Assert.IsNaN(Adapted(meter));
        }

        // The fault this meter is made against: 2 % of the view in a window closed the exposure by six stops, a flame by up to fourteen.
        [TestCase(Room, Outside, 0.02f, 0.2f, TestName = "AWindowAtTheEdgeHardlyDarkensTheRoom")]
        [TestCase(Room, Outside, 0.1f, 1f, TestName = "AWindowInViewDarkensTheRoomALittle")]
        [TestCase(FireLit, Flame, 0.02f, 0.2f, TestName = "AFlameHardlyDarkensWhatItLights")]
        [TestCase(FireLit, Flame, 0.15f, 1.5f, TestName = "AFireUpCloseDarkensTheRoomALittle")]
        [TestCase(CandleLit, Flame, 0.02f, 0.3f, TestName = "ACandleHardlyDarkensWhatItLights")]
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

        // A shut cellar: nothing to see, or next to nothing. The exposure went to its limit, and whatever lit up next was blinding.
        [Test]
        public void WithNothingToSeeTheExposureRests([Values(0f, 1e-6f, 1e-5f)] float nits) {
            Assert.AreEqual(Stops(Dark), Adapted(nits, nits, 0f), 0.6f);
        }

        [Test]
        public void TheLessThereIsToSeeTheLessTheExposureOpensForIt() {
            Assert.AreEqual(1f, Adapted(1f, 0f, 0f) - Adapted(0.5f, 0f, 0f), 0.1f, "a stop darker, in a lit room");
            for (float nits = 1f; nits > 1e-7f; nits *= 0.5f) {
                // However dark it is, the exposure opens little further than where it rests.
                Assert.Greater(Adapted(nits, nits, 0f), Stops(Dark) - 2.5f, nits + " nits");
            }
        }

        [Test]
        public void AMoonlitNightIsStillAdaptedTo() {
            Assert.That(Adapted(0.003f, 0f, 0f) - Stops(0.003f), Is.InRange(-0.1f, 0.8f));
        }

        // From a dark room the exposure opened for the dark, and burnt the lit one behind the doorway out by eight stops.
        [TestCase(0.1f, 5f)]
        [TestCase(0.2f, 2.5f)]
        [TestCase(0.4f, 1.5f)]
        public void ALitRoomSeenFromADarkOneIsSeenAsItIs(float share, float most) {
            Assert.That(Stops(FireLit) - Adapted(Unlit, FireLit, share), Is.InRange(0f, most));
        }

        [Test]
        public void ACrackOfDaylightDoesNotSetTheExposureOfADarkRoom() {
            Assert.That(Adapted(0f, Outside, 0.01f) - Stops(Dark), Is.InRange(0f, 1f));
            Assert.That(Adapted(0f, Outside, 0.03f) - Stops(Dark), Is.InRange(0f, 3f));
        }

        // Black stays black at any exposure: counted as dark, half a view of it opened the exposure to its limit and whitened the other half.
        [TestCase(0.35f, 0.4f)]
        [TestCase(0.5f, 0.6f)]
        [TestCase(0.7f, 1f)]
        public void WhatIsBlackHardlyCounts(float share, float most) {
            foreach (float lit in new[] { Outside, Room, FireLit }) {
                Assert.AreEqual(Adapted(lit, 0f, 0f), Adapted(lit, 0f, share), most, lit + " nits");
            }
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
            Assert.AreEqual((1800f * 2f + 1000f * 4f) / 2800f, Adapted(meter), 1e-2f);
        }

        // The definition, gone round until it stands still, against the meter's way of finding it.
        [Test]
        public void ItIsTheAverageWithTheLimitsAppliedToItself() {
            var random = new System.Random(5);
            for (int view = 0; view < 20; view++) {
                var meter = new SkyLightMeter();
                var stops = new float[2000];
                float split = (float)random.NextDouble(), gap = (float)random.NextDouble() * 20f, dark = -10f + (float)random.NextDouble() * 6f;
                for (int i = 0; i < stops.Length; i++) {
                    stops[i] = dark + (float)(random.NextDouble() + random.NextDouble()) * 2f + (random.NextDouble() < split ? gap : 0f);
                    meter.Add(stops[i], 1f);
                }
                System.Array.Sort(stops);
                int first = stops.Length * 3 / 10;
                double expected = stops[first];
                for (int round = 0; round < 3000; round++) {
                    double sum = 0, weight = 0;
                    void Count(double at, double w) {
                        // Three stops up; five down, and a quarter of the rest.
                        double off = System.Math.Min(at - expected, Limit);
                        sum += w * (off < -5.0 ? -5.0 + (off + 5.0) * 0.25 : off);
                        weight += w;
                    }
                    for (int i = first; i < stops.Length; i++) {
                        double nits = System.Math.Pow(2.0, stops[i]), seen = nits / (nits + Dark);
                        Count(stops[i], seen);
                        Count(Stops(Dark), 0.05 * (1.0 - seen));
                    }
                    expected += sum / weight;
                }
                // The bins are an eighth of a stop.
                Assert.AreEqual(expected, Adapted(meter), 0.13f, $"view {view}, {split:P0} of it {gap:F1} stops brighter than 2^{dark:F1} nits");
            }
        }
    }
}
