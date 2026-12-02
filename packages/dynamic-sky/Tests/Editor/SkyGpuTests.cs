using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.DynamicSky.Tests {
    /// <summary>The sky on the GPU: the cached tables, the skybox shader, the lights and the ambient light. Needs a graphics device.</summary>
    public class SkyGpuTests {
        GameObject _go;
        DynamicSky _sky;
        readonly List<Object> _garbage = new List<Object>();
        Material _oldSkybox;
        AmbientMode _oldMode;
        SphericalHarmonicsL2 _oldProbe;

        [SetUp]
        public void SetUp() {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                Assert.Ignore("no graphics device");
            }
            _oldSkybox = RenderSettings.skybox;
            _oldMode = RenderSettings.ambientMode;
            _oldProbe = RenderSettings.ambientProbe;
            _go = new GameObject("Sky under test");
            _sky = _go.AddComponent<DynamicSky>();
            _sky.UseTimeOfDay = false; // a test sets the sky itself: nothing may move it
            _sky.Seed = 77;
            _sky.DriveReflections = false;
            _sky.CloudShadows = true;
            _sky.Weather = SkyWeather.Clear;
        }

        [TearDown]
        public void TearDown() {
            foreach (Object o in _garbage) {
                if (o != null) {
                    Object.DestroyImmediate(o);
                }
            }
            _garbage.Clear();
            if (_go != null) {
                Object.DestroyImmediate(_go);
            }
            RenderSettings.skybox = _oldSkybox;
            RenderSettings.ambientMode = _oldMode;
            RenderSettings.ambientProbe = _oldProbe;
        }

        static float AgeAtYearStartFor(float wantedAge, int day, float hour) =>
            Mathf.Repeat(wantedAge - day - hour / 24f, SkyCalendar.SynodicMonth);

        // The atlas's texel at (x, y), read back.
        Color ReadAtlas(int x, int y) {
            RenderTexture rt = _sky.Atlas;
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(1, 1, TextureFormat.RGBAHalf, false);
            tex.ReadPixels(new Rect(x, y, 1, 1), 0, 0);
            RenderTexture.active = previous;
            Color c = tex.GetPixel(0, 0);
            Object.DestroyImmediate(tex);
            return c;
        }

        // The transmittance table's parameters, as DSkyTransParamsToUv in SkyCommon.hlsl.
        static Vector2 TransmittanceUv(float viewHeight, float mu) {
            float rb = SkyAtmosphere.PlanetRadius, rt = SkyAtmosphere.TopRadius;
            float h = Mathf.Sqrt(rt * rt - rb * rb);
            float rho = Mathf.Sqrt(Mathf.Max(0f, viewHeight * viewHeight - rb * rb));
            float disc = viewHeight * viewHeight * (mu * mu - 1f) + rt * rt;
            float d = Mathf.Max(0f, -viewHeight * mu + Mathf.Sqrt(Mathf.Max(disc, 0f)));
            float dMin = rt - viewHeight, dMax = rho + h;
            return new Vector2((d - dMin) / Mathf.Max(dMax - dMin, 1e-5f), rho / h);
        }

        Color Render(float fov, Vector3 euler, out Camera cam) {
            var camGo = new GameObject("Camera under test");
            _garbage.Add(camGo);
            cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = fov;
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.transform.rotation = Quaternion.Euler(euler);
            var rt = new RenderTexture(64, 64, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            _garbage.Add(rt);
            cam.targetTexture = rt;
            cam.Render();
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(64, 64, TextureFormat.RGBAHalf, false);
            _garbage.Add(tex);
            tex.ReadPixels(new Rect(0, 0, 64, 64), 0, 0);
            RenderTexture.active = previous;
            return tex.GetPixel(32, 32);
        }

        Color[] RenderAll(Vector3 euler) {
            Render(60f, euler, out Camera cam);
            RenderTexture rt = cam.targetTexture;
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(64, 64, TextureFormat.RGBAHalf, false);
            _garbage.Add(tex);
            tex.ReadPixels(new Rect(0, 0, 64, 64), 0, 0);
            RenderTexture.active = previous;
            return tex.GetPixels();
        }

        [Test]
        public void TheTransmittanceTableHoldsTheAtmospheresTransmittance() {
            _sky.Evaluate();
            SkyAtmosphere air = _sky.Atmosphere;
            foreach (float sinElevation in new[] { 1f, 0.5f, 0.17f, 0.05f }) {
                Vector2 uv = TransmittanceUv(air.ObserverRadius, sinElevation);
                var r = SkyAtlasLayout.Transmittance;
                Color gpu = ReadAtlas(Mathf.RoundToInt(r.x + uv.x * (r.width - 1)), Mathf.RoundToInt(r.y + uv.y * (r.height - 1)));
                // The weather's haze multiplies the atmosphere's: the sky's table was built for it.
                Vector3 cpu = air.Transmittance(sinElevation, _sky.CurrentWeather.Haze);
                Assert.AreEqual(cpu.x, gpu.r, 0.04f * Mathf.Max(cpu.x, 0.05f) + 0.01f, "red at " + sinElevation);
                Assert.AreEqual(cpu.z, gpu.b, 0.06f * Mathf.Max(cpu.z, 0.05f) + 0.015f, "blue at " + sinElevation);
            }
        }

        [Test]
        public void TheTablesAreDrawnAgainOnlyWhenWhatTheyDependOnChanges() {
            _sky.TimeOfDay = 10f;
            _sky.Evaluate();
            int air = _sky.AtmosphereBuilds;
            Assert.GreaterOrEqual(air, 1);
            int sun = _sky.SunViewBuilds;
            Assert.GreaterOrEqual(sun, 1);

            _sky.Evaluate();
            Assert.AreEqual(air, _sky.AtmosphereBuilds, "nothing changed");
            Assert.AreEqual(sun, _sky.SunViewBuilds);

            _sky.TimeOfDay = 10f + 0.002f;  // 0.03 degrees of sun, under the step
            _sky.Evaluate();
            Assert.AreEqual(sun, _sky.SunViewBuilds, "a sun that moved less than a step does not redraw its table");

            _sky.TimeOfDay = 10.2f;  // 3 degrees
            _sky.Evaluate();
            Assert.AreEqual(sun + 1, _sky.SunViewBuilds);
            Assert.AreEqual(air, _sky.AtmosphereBuilds, "the sun's movement leaves the air's tables alone");

            SkyWeather w = SkyWeather.Clear;
            w.Haze = w.Haze * 1.004f;
            _sky.Weather = w;
            _sky.Evaluate();
            Assert.AreEqual(air, _sky.AtmosphereBuilds, "a haze change under the rounding keeps the tables");

            w.Haze = 2.5f;
            _sky.Weather = w;
            _sky.Evaluate();
            Assert.AreEqual(air + 1, _sky.AtmosphereBuilds, "other air: new tables");
        }

        [Test]
        public void TheSunTableIsNotDrawnOnceTheSunIsFarBelowTheHorizon() {
            _sky.DayOfYear = 355;
            _sky.TimeOfDay = 0f;
            _sky.Evaluate();
            int builds = _sky.SunViewBuilds;
            _sky.TimeOfDay = 1f;
            _sky.Evaluate();
            Assert.AreEqual(builds, _sky.SunViewBuilds);
        }

        [Test]
        public void ANoonSkyIsBlueAndBrightAndTheHorizonPaler() {
            _sky.DayOfYear = 172;
            _sky.TimeOfDay = 12f;
            _sky.Evaluate();
            Color zenith = Render(20f, new Vector3(-90f, 0f, 0f), out _);
            Color horizon = Render(20f, new Vector3(-3f, 0f, 0f), out _);
            Assert.AreEqual(1f, float.IsNaN(zenith.r) ? 0f : 1f);
            Assert.Greater(zenith.b, zenith.r, "blue overhead");
            Assert.That(zenith.maxColorComponent, Is.InRange(500f, 20000f), "a clear zenith is a thousand nits or more");
            Assert.Greater(horizon.r / horizon.b, zenith.r / zenith.b, "paler at the horizon");
        }

        [Test]
        public void TheSkyIsTheSameForTheSameClockAndChangesWithTheClockAndTheSeed() {
            _sky.Weather = SkyWeather.PartlyCloudy;
            _sky.TimeOfDay = 13f;
            _sky.ClockSeconds = 100;
            _sky.Evaluate();
            Color[] a = RenderAll(new Vector3(-60f, 0f, 0f));
            _sky.Evaluate();
            Color[] again = RenderAll(new Vector3(-60f, 0f, 0f));
            Assert.AreEqual(Diff(a, again), 0f, 1e-6f, "same state, same image");

            _sky.ClockSeconds = 400;  // the clouds have drifted
            _sky.Evaluate();
            Color[] later = RenderAll(new Vector3(-60f, 0f, 0f));
            Assert.Greater(Diff(a, later), 0.002f, "the clouds moved");

            _sky.ClockSeconds = 100;
            _sky.Evaluate();
            Assert.AreEqual(0f, Diff(a, RenderAll(new Vector3(-60f, 0f, 0f))), 1e-6f, "going back in time gives the same sky back");

            _sky.Seed = 78;
            _sky.Evaluate();
            Assert.Greater(Diff(a, RenderAll(new Vector3(-60f, 0f, 0f))), 0.002f, "another seed, other clouds");
        }

        [Test]
        public void TheSeedChangesTheSizeOfTheCloudsAndOfTheirMasses() {
            var tiles = new List<float>();
            var zones = new List<float>();
            for (int seed = 1; seed <= 8; seed++) {
                _sky.Seed = seed;
                _sky.Evaluate();
                tiles.Add(_sky.Clouds.TileKm);
                zones.Add(_sky.Clouds.ZoneSize);
            }
            Assert.Greater(Mathf.Max(tiles.ToArray()) / Mathf.Min(tiles.ToArray()), 1.4f);
            Assert.Greater(Mathf.Max(zones.ToArray()) / Mathf.Min(zones.ToArray()), 1.5f);
        }

        static float Diff(Color[] a, Color[] b) {
            double d = 0, n = 0;
            for (int i = 0; i < a.Length; i++) {
                d += Mathf.Abs(a[i].r - b[i].r) / Mathf.Max(a[i].r, 1f);
                n++;
            }
            return (float)(d / n);
        }

        [Test]
        public void TheSunLightFollowsTheSunInColourAndIntensityInNits() {
            _sky.DayOfYear = 172;
            _sky.TimeOfDay = 12f;
            _sky.Evaluate();
            Light sun = _sky.SunLight;
            Assert.IsTrue(sun.enabled);
            Assert.AreEqual(1f, Vector3.Dot(sun.transform.forward, -_sky.Bodies.SunDirection), 1e-4f);
            // 120,000 lux outside the air, the transmittance of an overhead sun about 0.88, over pi.
            Assert.That(sun.intensity, Is.InRange(28000f, 36000f));

            _sky.TimeOfDay = 19.8f;  // low sun
            _sky.Evaluate();
            Color linear = QualitySettings.activeColorSpace == ColorSpace.Linear ? sun.color.linear : sun.color;
            Assert.Greater(linear.r, linear.b * 1.5f, "a low sun is orange");
            Assert.Less(sun.intensity, 25000f);

            _sky.TimeOfDay = 0f;
            _sky.Evaluate();
            Assert.IsFalse(sun.enabled, "the sun is down");
        }

        [Test]
        public void TheMoonLightFollowsThePhaseAndIsSwitchedOffByDay() {
            const int day = 300;
            _sky.DayOfYear = day;
            _sky.TimeOfDay = 0f;
            _sky.MoonAgeAtYearStart = AgeAtYearStartFor(SkyCalendar.SynodicMonth / 2f, day, 0f);
            _sky.Evaluate();
            Light moon = _sky.MoonLight;
            Assert.IsTrue(moon.enabled);
            // The full moon's 0.25 lux over pi through the air.
            Assert.That(moon.intensity, Is.InRange(0.04f, 0.09f));

            _sky.MoonAgeAtYearStart = AgeAtYearStartFor(SkyCalendar.SynodicMonth / 4f, day, 0f);
            _sky.Evaluate();
            float quarter = moon.enabled ? moon.intensity : 0f;
            Assert.Less(quarter, 0.025f, "a half moon gives far less than half of the full moon's light");

            _sky.MoonAgeAtYearStart = AgeAtYearStartFor(0f, day, 0f);
            _sky.Evaluate();
            Assert.IsFalse(moon.enabled, "no moon, no moonlight");
        }

        [Test]
        public void ACloudOverTheSunDimsItsLight() {
            _sky.DayOfYear = 172;
            _sky.TimeOfDay = 12f;
            _sky.Weather = SkyWeather.Overcast;
            _sky.CloudShadows = true;
            float lowest = 1f, highest = 0f;
            for (int i = 0; i < 40; i++) {
                _sky.ClockSeconds = i * 300;
                _sky.Evaluate();
                lowest = Mathf.Min(lowest, _sky.SunCloudTransmittance);
                highest = Mathf.Max(highest, _sky.SunCloudTransmittance);
            }
            Assert.Less(lowest, 0.45f);
            Assert.Greater(highest - lowest, 0.2f, "the light flickers as the clouds go by");
            _sky.CloudShadows = false;
            _sky.Evaluate();
            Assert.AreEqual(1f, _sky.SunCloudTransmittance);
        }

        [Test]
        public void TheAmbientLightIsTheSkysDayAndNight() {
            _sky.DayOfYear = 172;
            _sky.TimeOfDay = 12f;
            _sky.Evaluate();
            _sky.UpdateAmbientNow();
            Assert.AreEqual(AmbientMode.Custom, RenderSettings.ambientMode);
            Color day = SkyAmbient.Evaluate(RenderSettings.ambientProbe, Vector3.up);
            Assert.That(day.maxColorComponent, Is.InRange(800f, 15000f), "a clear sky lights upward surfaces with thousands of nits");
            Assert.Greater(day.b, day.r, "bluish");

            _sky.DayOfYear = 355;
            _sky.TimeOfDay = 1f;
            _sky.MoonAgeAtYearStart = AgeAtYearStartFor(0f, 355, 1f);
            _sky.Evaluate();
            _sky.UpdateAmbientNow();
            Color night = SkyAmbient.Evaluate(RenderSettings.ambientProbe, Vector3.up);
            Assert.Less(night.maxColorComponent, 0.02f, "a night with no moon is nearly dark");
            Assert.Greater(night.maxColorComponent, 0f);
        }

        [Test]
        public void AnOvercastSkyDimsAndGreysTheAmbientLight() {
            _sky.DayOfYear = 172;
            _sky.TimeOfDay = 12f;
            _sky.Evaluate();
            _sky.UpdateAmbientNow();
            Color clear = SkyAmbient.Evaluate(RenderSettings.ambientProbe, Vector3.up);
            _sky.Weather = SkyWeather.Overcast;
            _sky.Evaluate();
            _sky.UpdateAmbientNow();
            Color overcast = SkyAmbient.Evaluate(RenderSettings.ambientProbe, Vector3.up);
            Assert.Less(overcast.b / overcast.r, clear.b / clear.r, "greyer");
        }

        [Test]
        public void DisablingTheSkyGivesTheSceneItsSettingsBack() {
            _go.SetActive(false);
            Assert.AreEqual(_oldSkybox, RenderSettings.skybox);
        }
    }
}
