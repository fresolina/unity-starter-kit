using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.DynamicSky.Tests {
    /// <summary>The sky's pure maths: no graphics device needed.</summary>
    public class SkyMathTests {
        // The moon's age at a given day and hour is (age at year start + day + hour / 24) mod a month: the age at the year start that gives a wanted age then.
        static float AgeAtYearStartFor(float wantedAge, int day, float hour) =>
            Mathf.Repeat(wantedAge - day - hour / 24f, SkyCalendar.SynodicMonth);

        // ---- Calendar ----

        [Test]
        public void SunAtNoonOnTheEquinoxIsDueSouthAtNinetyMinusLatitude() {
            SkyBodies b = SkyCalendar.Compute(80, 12, 45f, 0f);
            Assert.AreEqual(45f, SkyCalendar.Elevation(b.SunDirection), 0.6f);
            Assert.AreEqual(180f, SkyCalendar.Azimuth(b.SunDirection), 1f);
        }

        [Test]
        public void SunAtNoonOnTheSolsticeIsHigherByTheObliquity() {
            SkyBodies b = SkyCalendar.Compute(172, 12, 55f, 0f);
            Assert.AreEqual(90f - 55f + 23.44f, SkyCalendar.Elevation(b.SunDirection), 0.6f);
        }

        [Test]
        public void SunAtMidnightOnTheSolsticeIsAsLowAsTheLatitudeAllows() {
            SkyBodies b = SkyCalendar.Compute(172, 0, 55f, 0f);
            Assert.AreEqual(55f + 23.44f - 90f, SkyCalendar.Elevation(b.SunDirection), 0.6f);
            Assert.Greater(b.SunDirection.z, 0.9f, "the midnight sun is in the north");
        }

        [Test]
        public void SunRisesInTheEastAtSixOnTheEquinoxAtTheEquator() {
            SkyBodies b = SkyCalendar.Compute(80, 6, 0f, 0f);
            Assert.AreEqual(0f, SkyCalendar.Elevation(b.SunDirection), 1.5f);
            Assert.AreEqual(90f, SkyCalendar.Azimuth(b.SunDirection), 2f);
        }

        [Test]
        public void SunSetsInTheWestAndRisesHigherInTheAfternoonOfAWinterDayLessThanInSummer() {
            SkyBodies evening = SkyCalendar.Compute(80, 18, 0f, 0f);
            Assert.AreEqual(270f, SkyCalendar.Azimuth(evening.SunDirection), 2f);
            float winter = SkyCalendar.Elevation(SkyCalendar.Compute(355, 12, 55f, 0f).SunDirection);
            float summer = SkyCalendar.Elevation(SkyCalendar.Compute(172, 12, 55f, 0f).SunDirection);
            Assert.Greater(summer, winter + 40f);
        }

        [Test]
        public void TheCelestialPoleStandsAtTheLatitudeInTheNorth() {
            foreach (float hour in new[] { 0f, 7f, 15f }) {
                SkyBodies b = SkyCalendar.Compute(120, hour, 55f, 0f);
                Vector3 pole = b.EquatorialToWorld.MultiplyVector(Vector3.forward);
                Assert.AreEqual(55f, SkyCalendar.Elevation(pole), 0.01f);
                Assert.AreEqual(0f, SkyCalendar.Azimuth(pole), 0.01f);
            }
        }

        [Test]
        public void TheStarsFrameIsARotation() {
            Matrix4x4 m = SkyCalendar.Compute(200, 3.3, -33f, 0f).EquatorialToWorld;
            for (int i = 0; i < 3; i++) {
                Assert.AreEqual(1f, ((Vector3)m.GetRow(i)).magnitude, 1e-4f);
            }
            Assert.AreEqual(0f, Vector3.Dot(m.GetRow(0), m.GetRow(1)), 1e-4f);
            Assert.AreEqual(0f, Vector3.Dot(m.GetRow(0), m.GetRow(2)), 1e-4f);
        }

        [Test]
        public void TheMoonIsNewFullAndHalfAtTheRightAges() {
            const int day = 100;
            const float hour = 12f;
            Assert.AreEqual(0f, SkyCalendar.Compute(day, hour, 55f, AgeAtYearStartFor(0f, day, hour)).MoonIllumination, 0.02f);
            Assert.AreEqual(1f, SkyCalendar.Compute(day, hour, 55f, AgeAtYearStartFor(SkyCalendar.SynodicMonth / 2f, day, hour)).MoonIllumination, 0.02f);
            Assert.AreEqual(0.5f, SkyCalendar.Compute(day, hour, 55f, AgeAtYearStartFor(SkyCalendar.SynodicMonth / 4f, day, hour)).MoonIllumination, 0.06f);
        }

        [Test]
        public void TheFullMoonIsOppositeTheSunAndTheNewMoonBesideIt() {
            const int day = 300;
            SkyBodies full = SkyCalendar.Compute(day, 0, 55f, AgeAtYearStartFor(SkyCalendar.SynodicMonth / 2f, day, 0f));
            Assert.Less(Vector3.Dot(full.SunDirection, full.MoonDirection), -0.99f);
            Assert.Greater(full.MoonDirection.y, 0.5f, "a full moon at midnight in winter is high");
            SkyBodies nw = SkyCalendar.Compute(day, 12, 55f, AgeAtYearStartFor(0f, day, 12f));
            Assert.Greater(Vector3.Dot(nw.SunDirection, nw.MoonDirection), 0.99f);
        }

        [Test]
        public void TheCalendarIsDeterministic() {
            SkyBodies a = SkyCalendar.Compute(222, 17.25, 40f, 3f);
            SkyBodies b = SkyCalendar.Compute(222, 17.25, 40f, 3f);
            Assert.AreEqual(a.SunDirection, b.SunDirection);
            Assert.AreEqual(a.MoonDirection, b.MoonDirection);
        }

        // ---- Random ----

        [Test]
        public void ARandomSequenceIsDeterministicPerSeed() {
            var a = new SkyRng(42);
            var b = new SkyRng(42);
            var c = new SkyRng(43);
            bool anyDifferent = false;
            for (int i = 0; i < 100; i++) {
                float x = a.Next();
                Assert.AreEqual(x, b.Next());
                anyDifferent |= x != c.Next();
            }
            Assert.IsTrue(anyDifferent);
        }

        [Test]
        public void RandomValuesAreUniformAndOnSphereDirectionsAreUnit() {
            var rng = new SkyRng(7);
            double sum = 0;
            for (int i = 0; i < 20000; i++) {
                float v = rng.Next();
                Assert.That(v, Is.InRange(0f, 0.99999994f));
                sum += v;
            }
            Assert.AreEqual(0.5, sum / 20000, 0.01);
            for (int i = 0; i < 100; i++) {
                Assert.AreEqual(1f, rng.OnSphere().magnitude, 1e-4f);
            }
        }

        // ---- Noise ----

        [Test]
        public void TheNoiseOfASeedIsTheSameEveryTimeAndDiffersBetweenSeeds() {
            SkyNoise a = SkyNoise.Get(5, 128);
            int hashA = a.ContentHash();
            SkyNoise again = SkyNoise.Get(5, 128);
            Assert.AreSame(a, again, "the cache holds the last seed");
            int generations = SkyNoise.Generations;
            SkyNoise b = SkyNoise.Get(6, 128);
            Assert.AreEqual(generations + 1, SkyNoise.Generations);
            Assert.AreNotEqual(hashA, b.ContentHash());
            SkyNoise a2 = SkyNoise.Get(5, 128);
            Assert.AreNotSame(a, a2);
            Assert.AreEqual(hashA, a2.ContentHash(), "regenerated bytes are identical");
        }

        [Test]
        public void TheNoiseTilesAndEachChannelHasAMeanOfAHalf() {
            SkyNoise n = SkyNoise.Get(11, 128);
            int size = n.Size;
            double edge = 0, inner = 0;
            var mean = new double[4];
            for (int y = 0; y < size; y++) {
                for (int x = 0; x < size; x++) {
                    Color32 c = n.Pixels[y * size + x];
                    mean[0] += c.r; mean[1] += c.g; mean[2] += c.b; mean[3] += c.a;
                    Color32 right = n.Pixels[y * size + (x + 1) % size];
                    double d = System.Math.Abs(c.r - right.r) + System.Math.Abs(c.g - right.g) + System.Math.Abs(c.b - right.b);
                    if (x == size - 1) edge += d; else inner += d / (size - 1) * 1.0;
                }
            }
            // The step across the wrap is no bigger than a typical step inside (summed over rows: the inner one is the mean of the others).
            Assert.Less(edge, inner * 1.6, "the noise is seamless across its edge");
            for (int c = 0; c < 4; c++) {
                Assert.AreEqual(0.5, mean[c] / (size * size) / 255.0, 0.04, "channel " + c);
            }
        }

        // ---- Weather ----

        [Test]
        public void TheWeatherIsAFunctionOfSeedAndTime() {
            SkyWeather a = SkyWeatherGenerator.At(9, 12345.6, 600f);
            SkyWeather b = SkyWeatherGenerator.At(9, 12345.6, 600f);
            Assert.AreEqual(a.CloudCoverage, b.CloudCoverage);
            Assert.AreEqual(a.Haze, b.Haze);
            bool differs = false;
            for (int slot = 0; slot < 8; slot++) {
                differs |= SkyWeatherGenerator.ForSlot(9, slot).CloudCoverage != SkyWeatherGenerator.ForSlot(10, slot).CloudCoverage;
            }
            Assert.IsTrue(differs, "another seed makes other weather");
        }

        [Test]
        public void TheWeatherChangesContinuouslyAndStaysInRange() {
            SkyWeather last = SkyWeatherGenerator.At(3, 0, 300f);
            for (double t = 0.5; t < 6000; t += 0.5) {
                SkyWeather w = SkyWeatherGenerator.At(3, t, 300f);
                Assert.That(w.CloudCoverage, Is.InRange(0f, 1f));
                Assert.That(w.CloudDensity, Is.InRange(0f, 1f));
                Assert.That(w.Cirrus, Is.InRange(0f, 1f));
                Assert.Less(Mathf.Abs(w.CloudCoverage - last.CloudCoverage), 0.02f, "at " + t);
                last = w;
            }
        }

        [Test]
        public void TheMadeUpWeatherVisitsClearAndOvercastSkies() {
            float min = 1f, max = 0f;
            for (int slot = 0; slot < 200; slot++) {
                float c = SkyWeatherGenerator.ForSlot(21, slot).CloudCoverage;
                min = Mathf.Min(min, c);
                max = Mathf.Max(max, c);
            }
            Assert.Less(min, 0.2f);
            Assert.Greater(max, 0.85f);
        }

        // ---- Clouds ----

        static SkyCloudState State(float coverage, float opacity) => new SkyCloudState {
            Coverage = coverage, Opacity = opacity, Altitude = 2.5f, TileKm = 10f, ZoneSize = 3f,
            CirrusCoverage = 0f, CirrusOpacity = 0.8f, CirrusAltitude = 8f, CirrusTileKm = 30f, EdgeFade = 0.2f,
        };

        [Test]
        public void NoCloudLetsAllTheLightThroughAndOvercastBlocksMost() {
            SkyNoise noise = SkyNoise.Get(1);
            Vector3 up = Vector3.up;
            Assert.AreEqual(1f, SkyClouds.Transmittance(noise, up, State(0f, 8f)), 0.02f);
            float overcast = 0f;
            for (int i = 0; i < 20; i++) {
                overcast += SkyClouds.Transmittance(noise, new Vector3(Mathf.Sin(i) * 0.5f, 1f, Mathf.Cos(i) * 0.5f).normalized, State(1f, 10f)) / 20f;
            }
            Assert.Less(overcast, 0.3f);
            Assert.AreEqual(1f, SkyClouds.Transmittance(noise, Vector3.down, State(1f, 10f)), 1e-6f);
        }


        // The share of a square of the cloud plane, in blocks of 4 km, that is cloud (density over 0.15), from the plane's
        // positions (km) at the layer's altitude.
        static float[] BlockCover(SkyNoise noise, SkyCloudState s, int blocksPerSide, out float overall) {
            var cover = new float[blocksPerSide * blocksPerSide];
            const float block = 4f;
            const int taps = 5;
            double total = 0;
            for (int by = 0; by < blocksPerSide; by++) {
                for (int bx = 0; bx < blocksPerSide; bx++) {
                    int hits = 0;
                    for (int ty = 0; ty < taps; ty++) {
                        for (int tx = 0; tx < taps; tx++) {
                            float x = (bx - blocksPerSide / 2f + (tx + 0.5f) / taps) * block;
                            float z = (by - blocksPerSide / 2f + (ty + 0.5f) / taps) * block;
                            var dir = new Vector3(x, s.Altitude, z).normalized;
                            if (SkyClouds.Cumulus(noise, dir, s) > 0.15f) hits++;
                        }
                    }
                    cover[by * blocksPerSide + bx] = hits / (float)(taps * taps);
                    total += cover[by * blocksPerSide + bx];
                }
            }
            overall = (float)(total / cover.Length);
            return cover;
        }

        [Test]
        public void CoverageGrowsTheShareOfSkyFromClearToOvercast() {
            SkyNoise noise = SkyNoise.Get(1);
            float low, mid, high;
            BlockCover(noise, State(0.15f, 8f), 10, out low);
            BlockCover(noise, State(0.5f, 8f), 10, out mid);
            BlockCover(noise, State(0.9f, 8f), 10, out high);
            Assert.Less(low, 0.35f, "a low coverage is mostly clear");
            Assert.Greater(high, 0.65f, "a high one is mostly cloud");
            Assert.Less(low, mid);
            Assert.Less(mid, high);
        }

        [Test]
        public void CloudsComeInMassesWithClearSkyBetweenThem() {
            // At a middling coverage some 4 km blocks are nearly clear and others nearly solid: big structures, not a
            // uniform scatter of small clouds.
            foreach (int seed in new[] { 1, 2, 3, 4 }) {
                SkyNoise noise = SkyNoise.Get(seed);
                float overall;
                float[] cover = BlockCover(noise, State(0.3f, 8f), 12, out overall);
                int clear = 0, solid = 0;
                foreach (float c in cover) {
                    if (c < 0.05f) clear++;
                    if (c > 0.6f) solid++;
                }
                Assert.Greater(clear, cover.Length / 6, "seed " + seed + " has clear stretches");
                Assert.Greater(solid, cover.Length / 40, "seed " + seed + " has solid cloud");
            }
        }

        [Test]
        public void ALowCoverageCanBeOneBigCloudAndAClearSky() {
            // Somewhere among seeds and places a low coverage leaves a single mass: a block that is solid cloud with a
            // clear surrounding.
            bool found = false;
            for (int seed = 1; seed <= 12 && !found; seed++) {
                float overall;
                float[] cover = BlockCover(SkyNoise.Get(seed), State(0.15f, 8f), 12, out overall);
                int solid = 0;
                foreach (float c in cover) if (c > 0.7f) solid++;
                found = overall < 0.2f && solid >= 1;
            }
            Assert.IsTrue(found);
        }
        [Test]
        public void CloudsDriftWithTheWind() {
            SkyNoise noise = SkyNoise.Get(1);
            SkyCloudState a = State(0.7f, 8f);
            SkyCloudState b = a;
            b.Offset = new Vector2(0.9f, 0.5f);
            b.ZoneOffset = b.Offset / b.ZoneSize;
            int differing = 0;
            for (int i = 0; i < 40; i++) {
                var d = new Vector3(Mathf.Sin(i * 0.7f) * 0.6f, 0.8f, Mathf.Cos(i * 0.7f) * 0.6f).normalized;
                if (Mathf.Abs(SkyClouds.Transmittance(noise, d, a) - SkyClouds.Transmittance(noise, d, b)) > 0.05f) {
                    differing++;
                }
            }
            Assert.Greater(differing, 5);
        }

        // ---- Ambient ----

        [Test]
        public void AUniformSkyGivesTheSameLightFromEveryNormal() {
            int n = SkyAmbient.Resolution;
            var map = new float[n * n * 4];
            for (int i = 0; i < n * n; i++) {
                map[i * 4] = 3000f; map[i * 4 + 1] = 4000f; map[i * 4 + 2] = 5000f; map[i * 4 + 3] = 1f;
            }
            SphericalHarmonicsL2 probe = SkyAmbient.Project(map);
            foreach (Vector3 normal in new[] { Vector3.up, Vector3.down, Vector3.right, new Vector3(1, 1, 1).normalized }) {
                Color c = SkyAmbient.Evaluate(probe, normal);
                Assert.AreEqual(3000f, c.r, 90f);
                Assert.AreEqual(4000f, c.g, 120f);
                Assert.AreEqual(5000f, c.b, 150f);
            }
        }

        [Test]
        public void ASkyAboveTheHorizonLightsUpwardSurfacesNotDownwardOnes() {
            int n = SkyAmbient.Resolution;
            var map = new float[n * n * 4];
            for (int y = 0; y < n; y++) {
                for (int x = 0; x < n; x++) {
                    int i = (y * n + x) * 4;
                    Vector3 d = SkyAmbient.OctDecode(new Vector2((x + 0.5f) / n, (y + 0.5f) / n));
                    map[i] = map[i + 1] = map[i + 2] = d.y > 0f ? 100f : 0f;
                }
            }
            SphericalHarmonicsL2 probe = SkyAmbient.Project(map);
            Assert.AreEqual(100f, SkyAmbient.Evaluate(probe, Vector3.up).r, 15f);
            Assert.Less(SkyAmbient.Evaluate(probe, Vector3.down).r, 15f);
            Assert.AreEqual(50f, SkyAmbient.Evaluate(probe, Vector3.right).r, 10f);
        }

        [Test]
        public void TheProjectionAddsUpEveryTexelAsALight() {
            int n = SkyAmbient.Resolution;
            var map = new float[n * n * 4];
            var lights = new SphericalHarmonicsL2();
            var rng = new System.Random(11);
            for (int y = 0; y < n; y++) {
                for (int x = 0; x < n; x++) {
                    int i = (y * n + x) * 4;
                    map[i] = (float)rng.NextDouble() * 900f;
                    map[i + 1] = (float)rng.NextDouble() * 900f;
                    map[i + 2] = (float)rng.NextDouble() * 900f;
                    lights.AddDirectionalLight(SkyAmbient.OctDecode(new Vector2((x + 0.5f) / n, (y + 0.5f) / n)), new Color(map[i], map[i + 1], map[i + 2]), 1f);
                }
            }
            SphericalHarmonicsL2 probe = SkyAmbient.Project(map);
            // One factor, the texels' solid angle and the calibration, for every coefficient of every colour.
            float factor = probe[0, 0] / lights[0, 0];
            for (int c = 0; c < 3; c++) {
                for (int k = 0; k < 9; k++) {
                    Assert.AreEqual(lights[c, k] * factor, probe[c, k], 1e-4f * Mathf.Abs(probe[0, 0]), $"colour {c}, coefficient {k}");
                }
            }
        }

        [Test]
        public void TheOctahedralMapRoundTrips() {
            var rng = new SkyRng(3);
            for (int i = 0; i < 200; i++) {
                Vector3 d = rng.OnSphere();
                Vector3 back = SkyAmbient.OctDecode(SkyAmbient.OctEncode(d));
                Assert.Less((d - back).magnitude, 1e-4f);
            }
        }

        // ---- Atmosphere ----

        [Test]
        public void TheSunIsWhiteOverheadAndRedAtTheHorizon() {
            SkyAtmosphere air = SkyAtmosphere.Default;
            Vector3 zenith = air.Transmittance(1f);
            Assert.That(zenith.x, Is.InRange(0.8f, 0.97f));
            Assert.Greater(zenith.x, zenith.z, "blue is scattered most");
            Vector3 low = air.Transmittance(Mathf.Sin(1f * Mathf.Deg2Rad));
            Assert.Greater(low.x / Mathf.Max(low.z, 1e-6f), 4f, "a low sun is red");
            Assert.AreEqual(Vector3.zero, air.Transmittance(-0.3f), "the planet is in the way");
        }

        [Test]
        public void MoreHazeMeansLessLightAndTheSignatureNotesIt() {
            SkyAtmosphere air = SkyAtmosphere.Default;
            Assert.Less(air.Transmittance(0.5f, 3f).x, air.Transmittance(0.5f, 1f).x);
            Assert.AreEqual(air.Signature(1f), air.Signature(1.004f), "a tiny haze change does not rebuild the tables");
            Assert.AreNotEqual(air.Signature(1f), air.Signature(1.5f));
        }
    }
}
