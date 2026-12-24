using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.TestTools;

namespace Acurati.DynamicSky.Tests {
    /// <summary>The sky on the GPU: the cached tables, the skybox shader, the lights and the ambient light. Needs a graphics device.</summary>
    public class SkyGpuTests {
        GameObject _go;
        DynamicSky _sky;
        readonly List<Object> _garbage = new List<Object>();
        readonly List<ScriptableRendererFeature> _switchedOff = new List<ScriptableRendererFeature>();
        Material _oldSkybox;
        AmbientMode _oldMode;
        SphericalHarmonicsL2 _oldProbe;

        [SetUp]
        public void SetUp() {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                Assert.Ignore("no graphics device");
            }
            SwitchOffRendererFeatures();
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

        // The sky is tested without what a project adds to URP's renderers: an auto exposure there
        // brings the picture to middle grey, whatever the exposure under test is.
        void SwitchOffRendererFeatures() {
            var pipeline = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
            foreach (ScriptableRendererData renderer in pipeline.rendererDataList) {
                if (renderer == null) {
                    continue; // an empty slot in the pipeline asset's list
                }
                foreach (ScriptableRendererFeature feature in renderer.rendererFeatures) {
                    if (feature != null && feature.isActive) {
                        feature.SetActive(false);
                        _switchedOff.Add(feature);
                    }
                }
            }
        }

        [TearDown]
        public void TearDown() {
            foreach (ScriptableRendererFeature feature in _switchedOff) {
                feature.SetActive(true);
            }
            _switchedOff.Clear();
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

        Color Render(float fov, Vector3 euler, out Camera cam, bool postProcessing = false) {
            var camGo = new GameObject("Camera under test");
            _garbage.Add(camGo);
            cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = fov;
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.transform.rotation = Quaternion.Euler(euler);
            var rt = new RenderTexture(64, 64, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            _garbage.Add(rt);
            cam.targetTexture = rt;
            if (postProcessing) {
                camGo.AddComponent<UniversalAdditionalCameraData>().renderPostProcessing = true;
                // A new camera's first frames are exposed before its exposure is known.
                cam.Render();
                cam.Render();
            }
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
        public void TheSunsLightFadesAsItSetsAndIsNotCutOff() {
            _sky.DayOfYear = 172;
            float before = 0f, highest = 0f, largest = 0f;
            int lit = 0;
            for (float hour = 19.5f; hour < 22f; hour += 0.01f) {
                _sky.TimeOfDay = hour;
                _sky.Evaluate();
                float height = _sky.Bodies.SunDirection.y;
                if (height > 0.01f) {
                    continue;
                }
                Light sun = _sky.SunLight;
                float light = sun.enabled ? sun.intensity : 0f;
                highest = Mathf.Max(highest, light);
                largest = Mathf.Max(largest, before - light);
                before = light;
                if (height < 0f && sun.enabled) {
                    lit++;
                    // It turns by a sixth of a degree at a time.
                    Assert.That(sun.transform.forward.y, Is.EqualTo(0f).Within(3e-3f), "from the horizon, not from below the ground");
                }
            }
            Assert.That(highest, Is.GreaterThan(100f), "it starts from the last of its light");
            Assert.That(lit, Is.GreaterThan(5), "it goes on fading below the horizon");
            Assert.That(largest, Is.LessThan(0.15f * highest), "at no time much at once");
            Assert.That(before, Is.Zero);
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

            // A first quarter moon in the afternoon is up beside the sun, which outshines it.
            _sky.MoonAgeAtYearStart = AgeAtYearStartFor(SkyCalendar.SynodicMonth / 4f, day, 15f);
            _sky.TimeOfDay = 15f;
            _sky.Evaluate();
            Assert.Greater(_sky.Bodies.MoonDirection.y, 0.05f, "the moon is up");
            Assert.IsTrue(_sky.SunLight.enabled);
            Assert.IsFalse(moon.enabled, "no moonlight by day");
        }

        [Test]
        public void TheAirMapHoldsTheAirOfTheSkyViews() {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/com.acurati.dynamic-sky/Tests/Editor/SkyAirTest.shader");
            var material = new Material(shader);
            _garbage.Add(material);
            var rt = new RenderTexture(256, 64, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            _garbage.Add(rt);
            foreach ((int day, float hour, SkyWeather weather, bool moon) in new[] {
                (172, 12f, SkyWeather.Clear, false), (172, 19.9f, SkyWeather.Clear, false), (172, 12f, SkyWeather.Storm, false), (300, 0f, SkyWeather.Clear, true),
            }) {
                _sky.DayOfYear = day;
                _sky.TimeOfDay = hour;
                _sky.Weather = weather;
                _sky.MoonAgeAtYearStart = AgeAtYearStartFor(moon ? SkyCalendar.SynodicMonth / 2f : 0f, day, hour);
                _sky.Evaluate();
                Color[] map = Air(material, rt, 0);
                Color[] views = Air(material, rt, 1);
                var errors = new List<float>();
                double sum = 0, total = 0;
                for (int i = 0; i < views.Length; i++) {
                    float truth = views[i].r + views[i].g + views[i].b;
                    float difference = Mathf.Abs(views[i].r - map[i].r) + Mathf.Abs(views[i].g - map[i].g) + Mathf.Abs(views[i].b - map[i].b);
                    sum += difference;
                    total += truth;
                    errors.Add(difference / Mathf.Max(truth, 1e-6f));
                    Assert.Less(map[i].maxColorComponent, 64999f, "the air fits in the half floats it is kept in");
                }
                errors.Sort();
                string when = $"day {day}, {hour} h, haze {weather.Haze}";
                Assert.Less(sum / total, 0.005, when);
                Assert.Less(errors[errors.Count * 99 / 100], 0.025f, when);
            }
        }

        Color[] Air(Material material, RenderTexture rt, int pass) {
            var commands = new CommandBuffer();
            commands.SetGlobalVector("_DSky_PassSize", new Vector4(rt.width, rt.height, 0f, 0f));
            commands.SetRenderTarget(rt);
            commands.DrawProcedural(Matrix4x4.identity, material, pass, MeshTopology.Triangles, 3);
            Graphics.ExecuteCommandBuffer(commands);
            commands.Release();
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBAFloat, false, true);
            _garbage.Add(tex);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            RenderTexture.active = previous;
            return tex.GetPixels();
        }

        [Test]
        public void TheAirMapIsDrawnAgainOnlyWhenTheSunMovesOrTheAirChanges() {
            _sky.TimeOfDay = 10f;
            _sky.Evaluate();
            int builds = _sky.AirMapBuilds;
            Assert.GreaterOrEqual(builds, 1);

            _sky.Evaluate();
            _sky.ClockSeconds = 500; // clouds do not touch the air
            _sky.Evaluate();
            _sky.TimeOfDay = 10.001f; // under a tenth of a degree
            _sky.Evaluate();
            Assert.AreEqual(builds, _sky.AirMapBuilds);

            _sky.TimeOfDay = 10.02f; // 0.3 degrees round
            _sky.Evaluate();
            Assert.AreEqual(builds + 1, _sky.AirMapBuilds, "the sun has moved");

            SkyWeather hazy = SkyWeather.Clear;
            hazy.Haze = 2.5f;
            _sky.Weather = hazy;
            _sky.Evaluate();
            Assert.AreEqual(builds + 2, _sky.AirMapBuilds, "other air, drawn once");
        }

        [Test]
        public void TheSuperCheapSkyIsTheSameAirWithOnlyCumulus() {
            _sky.DayOfYear = 172;
            _sky.TimeOfDay = 13f;
            SkyWeather none = SkyWeather.Clear;
            none.CloudCoverage = 0f;
            none.Cirrus = 0f;
            _sky.Weather = none;
            _sky.Evaluate();
            Color[] full = RenderAll(new Vector3(-60f, 0f, 0f));
            _sky.Quality = SkyQuality.SuperCheap;
            _sky.Evaluate();
            Assert.AreEqual(_sky.SkyMaterial, RenderSettings.skybox);
            Assert.AreEqual("Acurati/Dynamic Skybox Cheap", RenderSettings.skybox.shader.name);
            Color[] cheap = RenderAll(new Vector3(-60f, 0f, 0f));
            Assert.Less(Diff(full, cheap), 0.01f, "without clouds the two draw the same air");

            _sky.Weather = SkyWeather.Overcast;
            _sky.Evaluate();
            Assert.IsTrue(_sky.Clouds.CirrusOff, "no cirrus, for the light either");
            Color[] clouded = RenderAll(new Vector3(-60f, 0f, 0f));
            Assert.Greater(Diff(cheap, clouded), 0.05f, "the cumulus is there");
            _sky.Quality = SkyQuality.Full;
            _sky.Evaluate();
            Color[] fullClouded = RenderAll(new Vector3(-60f, 0f, 0f));
            double a = 0, b = 0;
            for (int i = 0; i < clouded.Length; i++) {
                a += fullClouded[i].g;
                b += clouded[i].g;
            }
            Assert.AreEqual(1.0, b / a, 0.35, "about as bright as the full sky's clouds");
            Assert.AreEqual("Acurati/Dynamic Skybox", RenderSettings.skybox.shader.name);
        }

        [Test]
        public void EitherCloudLayerCanBeLeftOut() {
            _sky.DayOfYear = 172;
            _sky.TimeOfDay = 13f;
            _sky.ClockSeconds = 100;
            _sky.Weather = SkyWeather.Overcast;
            _sky.Evaluate();
            Color[] both = RenderAll(new Vector3(-60f, 0f, 0f));
            _sky.CloudLayers = SkyCloudLayers.CumulusOnly;
            _sky.Evaluate();
            Color[] cumulus = RenderAll(new Vector3(-60f, 0f, 0f));
            _sky.CloudLayers = SkyCloudLayers.CirrusOnly;
            _sky.Evaluate();
            Color[] cirrus = RenderAll(new Vector3(-60f, 0f, 0f));
            Assert.Greater(Diff(both, cumulus), 0.002f, "without the cirrus");
            Assert.Greater(Diff(both, cirrus), 0.02f, "without the cumulus");

            // The cumulus alone, against a sky of no clouds: it is there.
            SkyWeather clear = SkyWeather.Overcast;
            clear.CloudCoverage = 0f;
            clear.Cirrus = 0f;
            _sky.Weather = clear;
            _sky.CloudLayers = SkyCloudLayers.CirrusOnly;
            _sky.Evaluate();
            Color[] none = RenderAll(new Vector3(-60f, 0f, 0f));
            _sky.Weather = SkyWeather.Overcast;
            _sky.CloudLayers = SkyCloudLayers.CumulusOnly;
            _sky.Evaluate();
            Assert.Greater(Diff(none, RenderAll(new Vector3(-60f, 0f, 0f))), 0.02f);
            _sky.CloudLayers = SkyCloudLayers.Both;
            _sky.Evaluate();
            Assert.AreEqual(0f, Diff(both, RenderAll(new Vector3(-60f, 0f, 0f))), 1e-6f, "both back, the same sky");
        }

        [Test]
        public void TheSmallerProgramsDrawTheSameSky() {
            const int day = 172;
            _sky.DayOfYear = day;
            _sky.TimeOfDay = 12f;
            _sky.MoonAgeAtYearStart = AgeAtYearStartFor(SkyCalendar.SynodicMonth / 2f, day, 12f); // a full moon, down at noon
            SkyWeather none = SkyWeather.Clear;
            none.CloudCoverage = 0f;
            none.Cirrus = 0f;
            _sky.Weather = none;
            _sky.Evaluate();
            Material sky = _sky.SkyMaterial;
            Assert.IsTrue(sky.IsKeywordEnabled("DSKY_NO_CLOUDS"));
            Assert.IsTrue(sky.IsKeywordEnabled("DSKY_NO_MOON"));
            Vector3 towardsTheSun = Quaternion.LookRotation(_sky.Bodies.SunDirection).eulerAngles;
            Color[] small = RenderAll(towardsTheSun);
            sky.DisableKeyword("DSKY_NO_CLOUDS");
            sky.DisableKeyword("DSKY_NO_MOON");
            Assert.Less(Diff(small, RenderAll(towardsTheSun)), 1e-4f, "the whole program, told by the flags to skip the same");

            _sky.Quality = SkyQuality.SuperCheap;
            _sky.Evaluate();
            Material cheap = _sky.SkyMaterial;
            Assert.IsTrue(cheap.IsKeywordEnabled("DSKY_NO_CLOUDS"), "the super cheap sky has a smaller program too");
            small = RenderAll(towardsTheSun);
            cheap.DisableKeyword("DSKY_NO_CLOUDS");
            Assert.Less(Diff(small, RenderAll(towardsTheSun)), 1e-4f);
            _sky.Quality = SkyQuality.Full;

            _sky.Weather = SkyWeather.Overcast;
            _sky.TimeOfDay = 0f;
            _sky.Evaluate();
            Assert.IsFalse(sky.IsKeywordEnabled("DSKY_NO_CLOUDS"), "the clouds are back");
            Assert.IsFalse(sky.IsKeywordEnabled("DSKY_NO_MOON"), "and the moon");
        }

        [Test]
        public void ASmallStepOfTheHazeIsDrawnATableAFrame() {
            _sky.TimeOfDay = 10f;
            SkyWeather weather = SkyWeather.Clear;
            _sky.Weather = weather;
            _sky.Evaluate();
            int air = _sky.AtmosphereBuilds, sun = _sky.SunViewBuilds;
            _sky.CachesByHand = true; // a frame's share at a time, as in play mode

            weather.Haze += 0.06f;
            _sky.Weather = weather;
            _sky.Evaluate();
            Assert.AreEqual(air, _sky.AtmosphereBuilds, "first the transmittance");
            Assert.AreEqual(sun, _sky.SunViewBuilds);
            _sky.Evaluate();
            Assert.AreEqual(air + 1, _sky.AtmosphereBuilds, "then the multiple scattering");
            Assert.AreEqual(sun, _sky.SunViewBuilds);
            _sky.Evaluate();
            Assert.AreEqual(sun + 1, _sky.SunViewBuilds, "then the sun's view");
            _sky.Evaluate();
            _sky.Evaluate();
            Assert.AreEqual(air + 1, _sky.AtmosphereBuilds, "and no more");
            Assert.AreEqual(sun + 1, _sky.SunViewBuilds);

            Color overFrames = ReadAtlas(SkyAtlasLayout.SkyViewSun.x + 40, SkyAtlasLayout.SkyViewSun.y + 20);
            _sky.CachesByHand = false;
            _sky.enabled = false; // another start: every table drawn at once
            _sky.enabled = true;
            _sky.Evaluate();
            Color atOnce = ReadAtlas(SkyAtlasLayout.SkyViewSun.x + 40, SkyAtlasLayout.SkyViewSun.y + 20);
            Assert.AreEqual(atOnce.b, overFrames.b, atOnce.b * 0.002f, "the same tables");

            _sky.CachesByHand = true;
            air = _sky.AtmosphereBuilds;
            weather.Haze += 1.5f;
            _sky.Weather = weather;
            _sky.Evaluate();
            Assert.AreEqual(air + 1, _sky.AtmosphereBuilds, "a jump is drawn at once");
        }

        [Test]
        public void InATwilightTheSkyViewKeepsItsPrecision() {
            _sky.DayOfYear = 80;
            _sky.Latitude = 0f;
            _sky.TimeOfDay = 18.7f; // the sun some ten degrees down
            _sky.Evaluate();
            Assert.That(SkyCalendar.Elevation(_sky.Bodies.SunDirection), Is.InRange(-12f, -8f));
            // The zenith, a quarter of the way round from the sun: every colour among the half floats with all their
            // digits, not the few steps below the smallest of those.
            Color zenith = ReadAtlas(SkyAtlasLayout.SkyViewSun.x + 40, SkyAtlasLayout.SkyViewSun.y + SkyAtlasLayout.SkyViewSun.height - 1);
            Assert.Greater(Mathf.Min(zenith.r, Mathf.Min(zenith.g, zenith.b)), 6.1e-5f, zenith.ToString("G3"));
        }

        [Test]
        public void TheStarsShowThroughAClearSkyOnly() {
            _sky.DayOfYear = 355;
            _sky.TimeOfDay = 1f;
            _sky.MoonAgeAtYearStart = AgeAtYearStartFor(0f, 355, 1f);
            SkyWeather none = SkyWeather.Clear;
            none.CloudCoverage = 0f;
            none.Cirrus = 0f;
            _sky.Weather = none;
            var up = new Vector3(-60f, 0f, 0f);
            float clear = StarLight(up);
            Assert.Greater(clear, 0f, "stars on a clear night");

            _sky.Weather = SkyWeather.Overcast;
            Assert.Less(StarLight(up), clear * 0.5f, "the clouds hide them");

            _sky.Weather = none;
            _sky.TimeOfDay = 12f;
            Assert.AreEqual(0f, StarLight(up), 1e-6f, "none by day");

            _sky.TimeOfDay = 1f;
            _sky.Quality = SkyQuality.SuperCheap;
            Assert.AreEqual(0f, StarLight(up), 1e-6f, "the super cheap sky has none");
        }

        [Test]
        public void TheStarsStandStillAsTheHoursPass() {
            _sky.DayOfYear = 355;
            _sky.MoonAgeAtYearStart = AgeAtYearStartFor(0f, 355, 1f);
            SkyWeather none = SkyWeather.Clear;
            none.CloudCoverage = 0f;
            none.Cirrus = 0f;
            _sky.Weather = none;
            var up = new Vector3(-60f, 0f, 0f);
            _sky.TimeOfDay = 0f;
            Color[] early = Stars(up);
            _sky.TimeOfDay = 2f; // the earth has turned 30 degrees
            Color[] late = Stars(up);
            int lit = 0, moved = 0;
            for (int i = 0; i < early.Length; i++) {
                bool a = early[i].g > 0.02f, b = late[i].g > 0.02f;
                lit += a ? 1 : 0;
                moved += a != b ? 1 : 0;
            }
            Assert.Greater(lit, 3, "stars in view");
            Assert.LessOrEqual(moved, lit / 3, "in the same pixels; a twinkle may take a faint edge pixel across the limit");
        }

        // What the stars alone add to a view, a pixel each.
        Color[] Stars(Vector3 euler) {
            var serialized = new SerializedObject(_sky);
            serialized.FindProperty("_twinkle").floatValue = 0f;
            serialized.FindProperty("_starBrightness").floatValue = 2.5f;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            _sky.Evaluate();
            Color[] with = RenderAll(euler);
            serialized.Update();
            serialized.FindProperty("_starBrightness").floatValue = 0f;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            _sky.Evaluate();
            Color[] without = RenderAll(euler);
            for (int i = 0; i < with.Length; i++) {
                with[i] -= without[i];
            }
            return with;
        }

        // The light the stars add to what a camera sees: with them, less without.
        float StarLight(Vector3 euler) {
            return Sum(2.5f) - Sum(0f);

            float Sum(float brightness) {
                var serialized = new SerializedObject(_sky);
                serialized.FindProperty("_starBrightness").floatValue = brightness;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                _sky.Evaluate();
                float sum = 0f;
                foreach (Color c in RenderAll(euler)) {
                    sum += c.g;
                }
                return sum;
            }
        }

        [Test]
        public void TheSunsDiscIsDrawnOverBothSkiesAndHiddenByClouds() {
            _sky.DayOfYear = 172;
            _sky.TimeOfDay = 12f;
            SkyWeather none = SkyWeather.Clear;
            none.CloudCoverage = 0f;
            none.Cirrus = 0f;
            SkyWeather overcast = SkyWeather.Overcast;
            overcast.CloudCoverage = 1f;
            overcast.CloudDensity = 1f;
            foreach (SkyQuality quality in new[] { SkyQuality.Full, SkyQuality.SuperCheap }) {
                _sky.Quality = quality;
                _sky.Weather = none;
                float clear = DiscLight();
                // The project's own exposure scales what a camera shows, so well under the cap.
                Assert.Greater(clear, 5000f, quality + ": the disc is there");

                _sky.Weather = overcast;
                // The clouds drift: somewhere in an hour one is thick in front of the sun.
                float least = float.MaxValue;
                for (int i = 0; i < 12; i++) {
                    _sky.ClockSeconds = i * 300;
                    least = Mathf.Min(least, DiscLight());
                }
                Assert.Less(least, clear * 0.2f, quality + ": a cloud covers it");
            }
        }

        [Test]
        public void TheSunsDiscIsExposedAsTheSkyIs() {
            _sky.DayOfYear = 172;
            _sky.TimeOfDay = 12f;
            SkyWeather none = SkyWeather.Clear;
            none.CloudCoverage = 0f;
            none.Cirrus = 0f;
            _sky.Weather = none;
            float bright = DiscUnder(16f), dim = DiscUnder(17f);
            Assert.Greater(dim, 0f, "bright " + bright);
            // Roughly, as the project's own post-processing volumes are on top: a disc that is not exposed does not change at all.
            Assert.That(bright / dim, Is.InRange(1.6f, 3f), "a stop more of exposure about halves it");
        }

        // What the sun's disc adds in the middle of a view towards it, exposed at a fixed EV.
        float DiscUnder(float ev) {
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            _garbage.Add(profile);
            var exposure = profile.Add<ExposureVolume>(true);
            _garbage.Add(exposure);
            exposure.mode.Override(ExposureVolume.Mode.Fixed);
            exposure.fixedExposure.Override(ev);
            Tonemapping tonemapping = profile.Add<Tonemapping>();
            _garbage.Add(tonemapping);
            tonemapping.mode.Override(TonemappingMode.None);
            var go = new GameObject("Exposure under test");
            _garbage.Add(go);
            Volume volume = go.AddComponent<Volume>();
            volume.priority = 1000f;
            volume.sharedProfile = profile;
            float with = Middle(30000f), without = Middle(0f);
            Object.DestroyImmediate(go);
            // Post-processing with LDR colour grading clips at white, the HDR target notwithstanding: a clipped picture
            // says nothing of what the disc adds.
            Assert.Less(with, 0.9f, "the sky and the disc fit under white at EV " + ev);
            return with - without;

            float Middle(float cap) {
                var serialized = new SerializedObject(_sky);
                serialized.FindProperty("_sunDiscMaxRadiance").floatValue = cap;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                _sky.Evaluate();
                return Render(1f, Quaternion.LookRotation(_sky.Bodies.SunDirection).eulerAngles, out _, true).g;
            }
        }

        // What the sun's disc adds in the middle of a view towards it: with it, less without. The disc is capped low
        // enough to fit the target, so that what a cloud takes from it shows.
        float DiscLight() {
            return Middle(30000f) - Middle(0f);

            float Middle(float cap) {
                var serialized = new SerializedObject(_sky);
                serialized.FindProperty("_sunDiscMaxRadiance").floatValue = cap;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                _sky.Evaluate();
                return Render(1f, Quaternion.LookRotation(_sky.Bodies.SunDirection).eulerAngles, out _).g;
            }
        }

        [Test]
        public void ALayerLeftOutDimsNoLight() {
            _sky.DayOfYear = 172;
            _sky.TimeOfDay = 12f;
            _sky.Weather = SkyWeather.Overcast;
            float both = 0f, cirrus = 0f;
            for (int i = 0; i < 20; i++) {
                _sky.ClockSeconds = i * 300;
                _sky.CloudLayers = SkyCloudLayers.Both;
                _sky.Evaluate();
                both += _sky.SunCloudTransmittance;
                _sky.CloudLayers = SkyCloudLayers.CirrusOnly;
                _sky.Evaluate();
                cirrus += _sky.SunCloudTransmittance;
            }
            Assert.Greater(cirrus, both * 1.5f, "the thin cirrus alone lets far more of the sun through");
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

        [UnityTest]
        public IEnumerator AfterAJumpTheAmbientLightIsTheNewSkysFromBelowToo() {
            // The ground's light in the drawing of the night is not the day's, though the clock stands still after it.
            _sky.DayOfYear = 172;
            _sky.TimeOfDay = 12f;
            _sky.Evaluate();
            _sky.UpdateAmbientNow();
            Assert.Greater(SkyAmbient.Evaluate(RenderSettings.ambientProbe, Vector3.down).g, 100f, "the ground by day");
            _sky.DayOfYear = 355;
            _sky.TimeOfDay = 1f;
            _sky.MoonAgeAtYearStart = AgeAtYearStartFor(0f, 355, 1f);
            _sky.Evaluate();
            int renders = _sky.AmbientRenders;
            for (float end = Time.realtimeSinceStartup + 1f; Time.realtimeSinceStartup < end;) {
                AsyncGPUReadback.WaitAllRequests();
                yield return null;
                _go.SendMessage("Update");
            }
            Assert.That(_sky.AmbientRenders - renders, Is.LessThanOrEqualTo(2), "and is not drawn on and on");
            Color up = SkyAmbient.Evaluate(RenderSettings.ambientProbe, Vector3.up), down = SkyAmbient.Evaluate(RenderSettings.ambientProbe, Vector3.down);
            _sky.UpdateAmbientNow();
            Color expectedUp = SkyAmbient.Evaluate(RenderSettings.ambientProbe, Vector3.up), expectedDown = SkyAmbient.Evaluate(RenderSettings.ambientProbe, Vector3.down);
            TestContext.WriteLine($"up {up.g:G3} and down {down.g:G3} nits, drawn while waited for {expectedUp.g:G3} and {expectedDown.g:G3}");
            Assert.That(up.g, Is.EqualTo(expectedUp.g).Within(0.02f * expectedUp.g));
            Assert.That(down.g, Is.EqualTo(expectedDown.g).Within(0.02f * expectedUp.g));
            Assert.That(down.g, Is.LessThan(0.5f * up.g), "the ground throws back some of the light from above");
        }

        // Frames as in play mode, for so many seconds, and what the ambient light is in each.
        IEnumerator Play(float seconds, List<(float time, float up, float down)> light) {
            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup < start + seconds) {
                AsyncGPUReadback.WaitAllRequests();
                yield return null;
                _go.SendMessage("Update");
                SphericalHarmonicsL2 probe = RenderSettings.ambientProbe;
                light.Add((Time.realtimeSinceStartup - start, SkyAmbient.Evaluate(probe, Vector3.up).g, SkyAmbient.Evaluate(probe, Vector3.down).g));
            }
        }

        // A sky that has just begun, as when a scene loads in a build.
        void Begin(float hour) {
            Object.DestroyImmediate(_go);
            var dark = new SphericalHarmonicsL2();
            RenderSettings.ambientProbe = dark;
            _go = new GameObject("Sky under test");
            _go.SetActive(false);
            _sky = _go.AddComponent<DynamicSky>();
            _sky.UseTimeOfDay = false;
            _sky.DriveReflections = false;
            _sky.Weather = SkyWeather.Clear;
            _sky.CachesByHand = true;
            _sky.DayOfYear = 172;
            _sky.TimeOfDay = hour;
            _go.SetActive(true);
        }

        [UnityTest]
        public IEnumerator ASceneBeginsInTheSkysLight() {
            Begin(12f);
            var light = new List<(float time, float up, float down)>();
            yield return Play(1.5f, light);
            float noon = light[^1].up;
            Assert.That(noon, Is.GreaterThan(1000f));
            int first = light.FindIndex(l => l.up > 0f);
            Assert.That(first, Is.InRange(0, 10), "after a few frames");
            for (int i = first; i < light.Count; i++) {
                Assert.That(light[i].up, Is.EqualTo(noon).Within(0.02f * noon), $"{light[i].time:F2} s on: neither black in between nor coming slowly");
            }
        }

        [UnityTest]
        public IEnumerator AnHourSetAsTheSceneBeginsShowsNoneOfTheScenesOwn() {
            // As a saved game does, after the sky has asked for its first light.
            Begin(12f);
            _sky.DayOfYear = 355;
            _sky.TimeOfDay = 1f;
            _sky.MoonAgeAtYearStart = AgeAtYearStartFor(0f, 355, 1f);
            var light = new List<(float time, float up, float down)>();
            yield return Play(1.5f, light);
            foreach ((float time, float up, float down) in light) {
                Assert.That(Mathf.Max(up, down), Is.LessThan(0.01f), $"{time:F2} s on");
            }
            Assert.That(light[^1].up, Is.GreaterThan(0f));
        }

        [UnityTest]
        public IEnumerator TheGroundInTheAmbientLightIsUnderTheCloudsThatAreThere() {
            // From a night, which no cloud darkens, to an overcast noon: the sun's light goes slowly, but the ambient light is drawn at once.
            Begin(0f);
            _sky.CloudShadows = true;
            _sky.Weather = SkyWeather.Overcast;
            var light = new List<(float time, float up, float down)>();
            yield return Play(0.5f, light);
            _sky.TimeOfDay = 12f;
            yield return Play(1.6f, light);
            float shown = light[^1].down;
            _sky.CachesByHand = false;
            _sky.Evaluate();
            _sky.UpdateAmbientNow();
            float expected = SkyAmbient.Evaluate(RenderSettings.ambientProbe, Vector3.down).g;
            Assert.That(_sky.SunCloudTransmittance, Is.LessThan(0.5f), "a cloud is before the sun");
            Assert.That(shown, Is.EqualTo(expected).Within(0.05f * expected));
        }

        [UnityTest]
        public IEnumerator ACloudTakesTheSunsLightAwayOverAWhileInPlayMode() {
            _sky.Weather = new SkyWeather { CloudCoverage = 0.45f, CloudDensity = 1f, Cirrus = 0f };
            // From a moment in which the sun is clear to one in which it is behind a cloud, the clock at a rest between them.
            double clear = -1.0, cloudy = -1.0;
            for (int i = 0; i < 200 && (clear < 0.0 || cloudy < 0.0); i++) {
                _sky.ClockSeconds = i * 60;
                _sky.Evaluate();
                clear = _sky.SunCloudTransmittance > 0.95f ? i * 60 : clear;
                cloudy = _sky.SunCloudTransmittance < 0.2f ? i * 60 : cloudy;
            }
            Assert.That(clear >= 0.0 && cloudy >= 0.0, Is.True, "the sun is clear and covered in turn");
            _sky.ClockSeconds = clear;
            _sky.Evaluate();
            _sky.CachesByHand = true; // as in play mode
            _sky.ClockSeconds = cloudy;
            float start = Time.realtimeSinceStartup, before = _sky.SunCloudTransmittance, beforeAt = start, fastest = 0f, half = -1f;
            Assert.Greater(before, 0.95f);
            while (Time.realtimeSinceStartup < start + 3f) {
                yield return null;
                _go.SendMessage("Update");
                float now = Time.realtimeSinceStartup, light = _sky.SunCloudTransmittance;
                Assert.LessOrEqual(light, before + 1e-4f, "it only falls");
                fastest = now > beforeAt + 0.004f ? Mathf.Max(fastest, (before - light) / (now - beforeAt)) : fastest;
                half = half < 0f && light < 0.5f ? now - start : half;
                (before, beforeAt) = (light, now);
            }
            _sky.CachesByHand = false;
            float left = _sky.SunCloudTransmittance;
            _sky.Evaluate();
            Assert.That(left, Is.EqualTo(_sky.SunCloudTransmittance).Within(0.03f), "all of it, though the clock stands still");
            Assert.That(half, Is.InRange(0.5f, 1.6f));
            Assert.That(fastest, Is.LessThan(1f), "at most a tenth within a tenth of a second");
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
            _sky.UpdateAmbientNow();
            _go.SetActive(false);
            Assert.AreEqual(_oldSkybox, RenderSettings.skybox);
            Assert.AreEqual(_oldMode, RenderSettings.ambientMode);
            Assert.AreEqual(_oldProbe, RenderSettings.ambientProbe);
        }

        [Test]
        public void CloudsDoNotReachTheAmbientLight() {
            SkyWeather cloudy = SkyWeather.Overcast;
            SkyWeather clear = cloudy;
            clear.CloudCoverage = 0f;
            clear.Cirrus = 0f;
            Color Up(SkyWeather weather) {
                _sky.Weather = weather;
                _sky.Evaluate();
                _sky.UpdateAmbientNow();
                return _sky.AmbientUp;
            }
            Color with = Up(cloudy), without = Up(clear);
            // Not exact: the ground's light, which the sun's cloud cover dims, is in the lower half of the probe and reaches a little up.
            Assert.AreEqual(without.g, with.g, without.g * 0.03f);
        }

        [Test]
        public void AmbientOwnershipRestoresTheProbeFromEachAcquisition() {
            _sky.DriveAmbient = false;
            RenderSettings.ambientMode = AmbientMode.Custom;
            var otherProbe = new SphericalHarmonicsL2();
            otherProbe.AddAmbientLight(Color.magenta);
            RenderSettings.ambientProbe = otherProbe;

            _sky.DriveAmbient = true;
            _sky.Evaluate();
            _sky.UpdateAmbientNow();
            Assert.AreNotEqual(otherProbe, RenderSettings.ambientProbe);

            _sky.DriveAmbient = false;
            Assert.AreEqual(AmbientMode.Custom, RenderSettings.ambientMode);
            Assert.AreEqual(otherProbe, RenderSettings.ambientProbe);

            RenderSettings.ambientMode = AmbientMode.Flat;
            _go.SetActive(false);
            Assert.AreEqual(AmbientMode.Flat, RenderSettings.ambientMode);
        }

        [Test]
        public void APausedClockOnlyEvaluatesWhenTheSkyNeedsIt() {
            _sky.UseTimeOfDay = true;
            _sky.ClockSpeed = 0f;
            var skyState = new SerializedObject(_sky);
            skyState.FindProperty("_animateInEditMode").boolValue = true;
            skyState.ApplyModifiedPropertiesWithoutUndo();
            _sky.Evaluate();

            int noiseId = Shader.PropertyToID("_DSky_Noise");
            Texture noise = Shader.GetGlobalTexture(noiseId);
            try {
                Shader.SetGlobalTexture(noiseId, Texture2D.whiteTexture);
                _go.SendMessage("Update");
                Assert.AreEqual(Texture2D.whiteTexture, Shader.GetGlobalTexture(noiseId));

                _sky.TimeOfDay = 18f;
                _go.SendMessage("Update");
                Assert.AreEqual(noise, Shader.GetGlobalTexture(noiseId));
                Assert.AreEqual(18f, _sky.TimeOfDay);
            } finally {
                Shader.SetGlobalTexture(noiseId, noise);
            }
        }

        [Test]
        public void APausedSkyRebindsItsAtlasWithoutRedrawingTheTables() {
            _sky.ClockSpeed = 0f;
            _sky.DriveAmbient = false;
            _sky.Evaluate();
            int atlasId = Shader.PropertyToID("_DSky_Atlas");
            int builds = _sky.AtmosphereBuilds;
            try {
                Shader.SetGlobalTexture(atlasId, Texture2D.whiteTexture);
                _go.SendMessage("Update");
                Assert.AreEqual(_sky.Atlas, Shader.GetGlobalTexture(atlasId));
                Assert.AreEqual(builds, _sky.AtmosphereBuilds);
            } finally {
                Shader.SetGlobalTexture(atlasId, _sky.Atlas);
            }
        }
    }
}
