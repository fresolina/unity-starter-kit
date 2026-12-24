using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Acurati.DynamicSky.Tests {
    /// <summary>How light far brighter or far darker than the scene is shown: the curves, and what URP's colour grading really draws with them.</summary>
    public class SkyEyeResponseTests {
        const float Brightest = 12000f, Grey = 0.18f;
        // The brightest there is outdoors, in nits.
        const float Noon = 12000f, Dusk = 700f, Night = 0.03f;
        readonly List<Object> _garbage = new List<Object>();
        readonly List<ScriptableRendererFeature> _switchedOff = new List<ScriptableRendererFeature>();
        UniversalRenderPipelineAsset _pipeline;
        ColorGradingMode _oldGrading;
        AmbientMode _oldMode;
        SphericalHarmonicsL2 _oldAmbient;
        Light _oldSun;

        [SetUp]
        public void SetUp() {
            _pipeline = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
            _oldGrading = _pipeline.colorGradingMode;
            _oldMode = RenderSettings.ambientMode;
            _oldAmbient = RenderSettings.ambientProbe;
            _oldSun = RenderSettings.sun;
            Outdoors(3000f, true);
            // The component looks at what the last camera was drawn with. That was another test's.
            VolumeManager.instance.ResetMainStack();
            VolumeManager.instance.Update(null, 1);
            // A project's own renderer features have no place in what is measured here.
            foreach (ScriptableRendererData renderer in _pipeline.rendererDataList) {
                foreach (ScriptableRendererFeature feature in renderer != null ? renderer.rendererFeatures : new List<ScriptableRendererFeature>()) {
                    if (feature != null && feature.isActive) {
                        feature.SetActive(false);
                        _switchedOff.Add(feature);
                    }
                }
            }
        }

        [TearDown]
        public void TearDown() {
            _pipeline.colorGradingMode = _oldGrading;
            RenderSettings.ambientMode = _oldMode;
            RenderSettings.ambientProbe = _oldAmbient;
            RenderSettings.sun = _oldSun;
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
        }

        // The scene as Dynamic Sky leaves it: a sky that gives a white surface so many nits, and a sun whose light, switched off by night, keeps the intensity it had.
        void Outdoors(float skyNits, bool sunIsUp) {
            var go = new GameObject("Sun under test");
            _garbage.Add(go);
            Light sun = go.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 32000f;
            sun.enabled = sunIsUp;
            RenderSettings.sun = sun;
            RenderSettings.ambientMode = AmbientMode.Custom;
            RenderSettings.ambientProbe = SkyAmbient.Uniform(Color.white * skyNits);
        }

        // Stops over middle grey, of light so many stops over middle grey.
        static float Shown(float stops, float ev, float outdoors = Noon) =>
            Mathf.Log(SkyEyeResponse.Highlight(Grey * Mathf.Pow(2f, stops), ev, Brightest, outdoors) / Grey, 2f);

        [Test]
        public void TheRoomItselfIsShownAsItIs([Values(-2.5f, 2f, 7f, 14f)] float ev, [Values(Noon, Dusk, Night)] float outdoors) {
            for (float stops = -8f; stops <= 1f; stops += 0.5f) {
                Assert.AreEqual(stops, Shown(stops, ev, outdoors), 1e-3f);
            }
        }

        [Test]
        public void OutdoorsByDayNothingChanges() {
            for (float stops = -8f; stops <= 3f; stops += 0.5f) {
                Assert.AreEqual(stops, Shown(stops, 14f), 1e-3f);
            }
        }

        // A flame dazzles by night, however light it makes the room, and by day in a cellar.
        [TestCase(6f, Night)]
        [TestCase(2f, Night)]
        [TestCase(-2.5f, Night)]
        [TestCase(2.5f, Noon)]
        [TestCase(0f, Noon)]
        public void WhereNoDaylightIsSeenNothingChanges(float ev, float outdoors) {
            for (float stops = -8f; stops <= 9f; stops += 0.5f) {
                Assert.AreEqual(stops, Shown(stops, ev, outdoors), 1e-3f);
            }
        }

        [TestCase(14f, Noon)]
        [TestCase(11f, Noon)]
        [TestCase(7f, Noon)]
        [TestCase(3.6f, Noon)]
        [TestCase(4f, Dusk)]
        // An unlit cabin at half past eight, with an evening sky in its window.
        [TestCase(1.5f, Dusk)]
        public void WhatIsOutsideIsBrighterButNeverWhite(float ev, float outdoors) {
            // As far as URP's table of colours goes.
            float before = float.MinValue, brightest = Mathf.Min(Mathf.Log(outdoors / Grey, 2f) - ev, 9.3f);
            for (float stops = -2f; stops <= brightest; stops += 0.25f) {
                float shown = Shown(stops, ev, outdoors);
                Assert.Greater(shown, before, "stops " + stops);
                // AgX shows 5 stops over middle grey at 0.95 of the display's range, and clips at 6.5.
                Assert.LessOrEqual(shown, 4.01f, "stops " + stops);
                before = shown;
            }
        }

        [Test]
        public void ItNeedsHdrGradingAndLeavesLdrGradingAlone() {
            _pipeline.colorGradingMode = ColorGradingMode.HighDynamicRange;
            (ColorAdjustments adjustments, ColorCurves curves) = Grading(Exposure(7f, true));
            Assert.IsTrue(adjustments.active && curves.master.overrideState);
            // What the table is looked up darker by, it is brightened by inside.
            Assert.AreEqual(1f, Mathf.Pow(2f, adjustments.postExposure.value) * adjustments.colorFilter.value.linear.g, 1e-3f);

            _pipeline.colorGradingMode = ColorGradingMode.LowDynamicRange;
            (adjustments, curves) = Grading(Exposure(7f, true));
            Assert.IsFalse(adjustments.active);
            Assert.IsFalse(curves.master.overrideState);
        }

        // As it comes out of URP: light of the room, and of what lies outside its window, against the curve and AgX worked out here.
        [Test]
        public void UrpShowsWhatIsOutsideTheWindow() {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                Assert.Ignore("no graphics device");
            }
            _pipeline.colorGradingMode = ColorGradingMode.HighDynamicRange;
            const float ev = 7f;
            Exposure(ev, true);
            foreach (float nits in new[] { 2f, 10f, 23f, 60f, 300f, 1500f, 3000f, 6000f, 10000f }) {
                float light = nits * Mathf.Pow(2f, -ev);
                float expected = Mathf.LinearToGammaSpace(AgX(SkyEyeResponse.Highlight(light, ev, Brightest, Noon)));
                // Within three steps of 255 for the room; the table has only a few cells for the brightest.
                Assert.AreEqual(expected, Render(light), light < 1f ? 0.01f : 0.03f, nits + " nits");
            }
            float ground = Render(1500f * Mathf.Pow(2f, -ev)), sky = Render(6000f * Mathf.Pow(2f, -ev));
            Assert.Greater(sky - ground, 0.05f, "the ground and the sky outside differ");
            Assert.Less(sky, 0.95f, "the sky is not white");
        }

        [Test]
        public void BrightPartsGetColourBackOnlyWhereTheirContrastIsReduced() {
            _pipeline.colorGradingMode = ColorGradingMode.HighDynamicRange;
            float Colour(float ev, float light) => Grading(Exposure(ev, true)).Item2.lumVsSat.value.Evaluate(light) * 2f;
            Assert.AreEqual(1f, Colour(14f, 1f), 0.02f, "outdoors by day");
            Assert.AreEqual(1f, Colour(0f, 1f), 0.02f, "in the dark");
            Assert.That(Colour(6f, 1f), Is.InRange(1.3f, 1.5f), "the view from a dim room");
            Assert.AreEqual(1f, Colour(6f, 0.3f), 0.02f, "the room");
        }

        // By a fire a room is as light as a dim one by day. Told from it by the exposure alone, its flame was flat and yellow.
        [Test]
        public void DayAndNightAreToldByTheScenesSunAndSky() {
            _pipeline.colorGradingMode = ColorGradingMode.HighDynamicRange;
            Outdoors(0.007f, false);
            Assert.AreEqual(8f, Flame(Exposure(6f, true)), 0.3f, "by night");
            Outdoors(3000f, false);
            Assert.Less(Flame(Exposure(6f, true)), 2f, "by day under clouds");
            Outdoors(0f, true);
            Assert.Less(Flame(Exposure(6f, true)), 2f, "by the sun alone");
        }

        // What a flame's light, 8 at any exposure, is made of before the tonemapper.
        static float Flame(SkyAutoExposure exposure) {
            float at = Grading(exposure).Item2.master.value.Evaluate(8f / 9f);
            return at / (1f - at);
        }

        // At dusk the daylight goes while the exposure of a fire-lit room stands still.
        [Test]
        public void TheCurvesAreMadeAgainWhenOnlyTheDaylightChanges() {
            _pipeline.colorGradingMode = ColorGradingMode.HighDynamicRange;
            SkyAutoExposure exposure = Exposure(6f, true);
            Assert.Less(Flame(exposure), 2f, "by day");
            Outdoors(0.007f, false);
            exposure.SendMessage("Update");
            Assert.AreEqual(8f, Flame(exposure), 0.3f, "by night");
        }

        // The sky's ambient light falls in steps at dusk. Followed at once, a flame changed its look within a second.
        [Test]
        public void TheDaylightIsFollowedSlowlyButAfterANightsSleepAtOnce() {
            Assert.AreEqual(13f, SkyAutoExposure.Followed(float.NaN, 13f, 0.01f), "the first time");
            Assert.AreEqual(9.5f, SkyAutoExposure.Followed(10f, 7f, 1f), 1e-4f, "a step at dusk");
            Assert.AreEqual(9.5f, SkyAutoExposure.Followed(10f, 9.5f, 5f), 1e-4f, "no further than it is");
            Assert.AreEqual(-5f, SkyAutoExposure.Followed(13f, -5f, 0.01f), "from noon to midnight");
        }

        [Test]
        public void ASceneWithoutADirectionalLightIsTakenForOneByDay() {
            var switchedOff = new List<Light>();
            foreach (Light light in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude)) {
                if (light.type == LightType.Directional && light.enabled) {
                    light.enabled = false;
                    switchedOff.Add(light);
                }
            }
            try {
                RenderSettings.sun = null;
                RenderSettings.ambientProbe = default;
                Assume.That(RenderSettings.sun == null);
                _pipeline.colorGradingMode = ColorGradingMode.HighDynamicRange;
                Assert.IsTrue(Grading(Exposure(6f, true)).Item2.master.value.Evaluate(8f / 9f) < 0.7f);
            } finally {
                foreach (Light light in switchedOff) {
                    light.enabled = true;
                }
            }
        }

        // URP's table cuts each channel off by itself, which turned a bright sky green, then grey.
        [Test]
        public void TheSkyOutsideADimRoomIsBlue([Values(5.5f, 7f)] float ev) {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                Assert.Ignore("no graphics device");
            }
            _pipeline.colorGradingMode = ColorGradingMode.HighDynamicRange;
            Exposure(ev, true);
            Color sky = Render(new Color(0.6f, 0.95f, 1.6f) * (6000f * Mathf.Pow(2f, -ev)));
            Assert.Greater(sky.b, sky.g + 0.03f);
            Assert.Greater(sky.g, sky.r + 0.05f);
        }

        // By day the rods see nothing, in the darkest corner either: dark brown came out green.
        [Test]
        public void ByDayRodVisionChangesNothing([Values(6f, 14f)] float ev) {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                Assert.Ignore("no graphics device");
            }
            _pipeline.colorGradingMode = ColorGradingMode.HighDynamicRange;
            foreach (Color light in new[] { new Color(0.012f, 0.008f, 0.005f), new Color(0.03f, 0.004f, 0.004f), new Color(0.002f, 0.003f, 0.006f) }) {
                SkyAutoExposure exposure = Exposure(ev, true);
                Color without = Render(light);
                Object.DestroyImmediate(exposure.gameObject);
                exposure = Exposure(ev, true, 0.01f);
                Color with = Render(light);
                Object.DestroyImmediate(exposure.gameObject);
                // Three steps of 255.
                Assert.AreEqual(without.r, with.r, 0.012f, light + " red");
                Assert.AreEqual(without.g, with.g, 0.012f, light + " green");
                Assert.AreEqual(without.b, with.b, 0.012f, light + " blue");
            }
        }

        [Test]
        public void ByMoonlightBrownIsBluishGrey() {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                Assert.Ignore("no graphics device");
            }
            _pipeline.colorGradingMode = ColorGradingMode.HighDynamicRange;
            var brown = new Color(0.04f, 0.024f, 0.012f);
            Color shown = Render(brown);
            Assert.Greater(shown.r, shown.b + 0.05f, "it is brown");
            Exposure(-2.5f, true, 0.04f);
            shown = Render(brown);
            Assert.GreaterOrEqual(shown.b, shown.r);
            Assert.AreEqual(shown.r, shown.g, 0.03f);
        }

        // A scene's own Contrast is applied to what this component has darkened for the table, and cut the darks off to black.
        [Test]
        public void ItLeavesTheDarksToAScenesOwnContrast() {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                Assert.Ignore("no graphics device");
            }
            _pipeline.colorGradingMode = ColorGradingMode.HighDynamicRange;
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            _garbage.Add(profile);
            ColorAdjustments scene = profile.Add<ColorAdjustments>();
            _garbage.Add(scene);
            scene.contrast.Override(20f);
            var go = new GameObject("The scene's volume");
            _garbage.Add(go);
            go.AddComponent<Volume>().sharedProfile = profile;

            SkyAutoExposure exposure = Exposure(6f, false);
            float left = Render(0.02f);
            Object.DestroyImmediate(exposure.gameObject);
            Assert.Greater(left, 0.1f);

            exposure = Exposure(6f, true);
            Render(0.02f);
            // It finds the contrast in what a camera has drawn with, and acts on it the frame after.
            exposure.enabled = false;
            exposure.enabled = true;
            Assert.AreEqual(left, Render(0.02f), 0.01f);
        }

        [Test]
        public void WithoutItWhatIsOutsideTheWindowIsWhite() {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                Assert.Ignore("no graphics device");
            }
            _pipeline.colorGradingMode = ColorGradingMode.HighDynamicRange;
            Exposure(7f, false);
            Assert.Greater(Render(3000f * Mathf.Pow(2f, -7f)), 0.99f);
        }

        // The component, exposing at `ev` as it does until its first measurement, with rod vision at `rodNits`, or off.
        SkyAutoExposure Exposure(float ev, bool keepHighlights, float rodNits = 0f) {
            var go = new GameObject("Auto Exposure under test");
            _garbage.Add(go);
            go.SetActive(false);
            var exposure = go.AddComponent<SkyAutoExposure>();
            var serialized = new SerializedObject(exposure);
            serialized.FindProperty("_startEv").floatValue = ev;
            serialized.FindProperty("_keepHighlights").boolValue = keepHighlights;
            serialized.FindProperty("_brightestNits").floatValue = Brightest;
            serialized.FindProperty("_rodVision").boolValue = rodNits > 0f;
            serialized.FindProperty("_rodLuminance").floatValue = rodNits;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            go.SetActive(true);
            return exposure;
        }

        static (ColorAdjustments, ColorCurves) Grading(SkyAutoExposure exposure) {
            VolumeProfile profile = exposure.GetComponent<Volume>().sharedProfile;
            Assert.IsTrue(profile.TryGet(out ColorAdjustments adjustments) & profile.TryGet(out ColorCurves curves));
            return (adjustments, curves);
        }

        float Render(float light) => Render(new Color(light, light, light)).g;

        // An unlit surface filling the view, of the pre-exposed light `light`, through post-processing with AgX; as sRGB shows it.
        Color Render(Color light) {
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            _garbage.Add(profile);
            Tonemapping tonemapping = profile.Add<Tonemapping>(true);
            _garbage.Add(tonemapping);
            tonemapping.mode.Override(TonemappingMode.AgX);
            tonemapping.agxContrast.Override(0.9f);
            tonemapping.agxMidGrey.Override(Grey);
            var volumeGo = new GameObject("Tonemapper under test");
            _garbage.Add(volumeGo);
            Volume volume = volumeGo.AddComponent<Volume>();
            volume.priority = 500f;
            volume.sharedProfile = profile;

            GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            _garbage.Add(quad);
            quad.transform.position = new Vector3(0f, 5000f, 1f);
            quad.transform.localScale = Vector3.one * 10f;
            var material = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            _garbage.Add(material);
            // The colour is not marked as HDR, so it is taken for sRGB, over 1 too.
            material.SetColor("_BaseColor", new Color(Mathf.LinearToGammaSpace(light.r), Mathf.LinearToGammaSpace(light.g), Mathf.LinearToGammaSpace(light.b)));
            quad.GetComponent<MeshRenderer>().sharedMaterial = material;

            var cameraGo = new GameObject("Camera under test");
            _garbage.Add(cameraGo);
            cameraGo.transform.position = new Vector3(0f, 5000f, 0f);
            Camera camera = cameraGo.AddComponent<Camera>();
            cameraGo.AddComponent<UniversalAdditionalCameraData>().renderPostProcessing = true;
            var target = new RenderTexture(16, 16, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            _garbage.Add(target);
            camera.targetTexture = target;
            camera.Render();
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = target;
            var picture = new Texture2D(16, 16, TextureFormat.RGBAHalf, false, true);
            _garbage.Add(picture);
            picture.ReadPixels(new Rect(0, 0, 16, 16), 0, 0);
            RenderTexture.active = previous;
            Color pixel = picture.GetPixel(8, 8);
            var shown = new Color(Mathf.LinearToGammaSpace(pixel.r), Mathf.LinearToGammaSpace(pixel.g), Mathf.LinearToGammaSpace(pixel.b));
            Object.DestroyImmediate(volumeGo);
            Object.DestroyImmediate(quad);
            return shown;
        }

        // URP's AgX for greys at contrast 0.9 (core's Color.hlsl, AgxAdjustableCurve).
        static float AgX(float x) {
            const float contrast = 0.9f, white = 16.29f;
            float p = Mathf.Pow(Grey, contrast), toe = p * (1f - Grey) / Grey;
            if (x < Grey) {
                float t = Mathf.Pow(x, contrast);
                return t / (t + toe);
            }
            float slope = contrast * Mathf.Pow(Grey, contrast - 1f) * toe / ((p + toe) * (p + toe)), shoulder = 1f - Grey;
            float w = (white - Grey) * (white - Grey) / shoulder * slope, s = Mathf.Min(x, white) - Grey;
            return slope * s * (1f + s / w) / (1f + slope * s / shoulder) + Grey;
        }
    }
}
