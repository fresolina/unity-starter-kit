using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.DynamicSky.Tests {
    /// <summary>The sky cache and the reflections: that they show the sky, and when they draw. Needs a graphics device.</summary>
    public class SkyCacheTests {
        const int Size = 128;

        GameObject _go;
        DynamicSky _sky;
        readonly List<Object> _garbage = new List<Object>();
        Material _oldSkybox;
        AmbientMode _oldMode;
        SphericalHarmonicsL2 _oldProbe;
        DefaultReflectionMode _oldReflectionMode;
        Texture _oldReflection;

        [SetUp]
        public void SetUp() {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) {
                Assert.Ignore("no graphics device");
            }
            _oldSkybox = RenderSettings.skybox;
            _oldMode = RenderSettings.ambientMode;
            _oldProbe = RenderSettings.ambientProbe;
            _oldReflectionMode = RenderSettings.defaultReflectionMode;
            _oldReflection = RenderSettings.customReflectionTexture;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.customReflectionTexture = null;
            _go = new GameObject("Sky under test");
            _sky = _go.AddComponent<DynamicSky>();
            _sky.UseTimeOfDay = false;
            _sky.Seed = 77;
            _sky.DayOfYear = 172;
            _sky.TimeOfDay = 15f;
            _sky.ClockSeconds = 100;
            _sky.Weather = SkyWeather.PartlyCloudy;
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
            RenderSettings.defaultReflectionMode = _oldReflectionMode;
            RenderSettings.customReflectionTexture = _oldReflection;
        }

        // The skybox's radiance looking pitch degrees up.
        Color[] Look(float pitch, float yaw) {
            var camGo = new GameObject("Camera under test");
            _garbage.Add(camGo);
            Camera cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 60f;
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.transform.rotation = Quaternion.Euler(-pitch, yaw, 0f);
            var rt = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            _garbage.Add(rt);
            cam.targetTexture = rt;
            cam.Render();
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(Size, Size, TextureFormat.RGBAFloat, false, true);
            _garbage.Add(tex);
            tex.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
            RenderTexture.active = previous;
            cam.targetTexture = null;
            return tex.GetPixels();
        }

        // The mean difference, relative to the first picture's mean.
        static float Difference(Color[] a, Color[] b) {
            double difference = 0, total = 0;
            for (int i = 0; i < a.Length; i++) {
                difference += Mathf.Abs(a[i].r - b[i].r) + Mathf.Abs(a[i].g - b[i].g) + Mathf.Abs(a[i].b - b[i].b);
                total += a[i].r + a[i].g + a[i].b;
            }
            return (float)(difference / total);
        }

        [Test]
        public void TheCachedSkyLooksLikeTheLiveOne() {
            foreach ((float hour, float pitch) in new[] { (15f, 45f), (15f, 12f), (20.2f, 30f), (0f, 45f) }) {
                _sky.TimeOfDay = hour;
                _sky.UseSkyCache = false;
                _sky.Evaluate();
                Color[] live = Look(pitch, 70f);
                _sky.UseSkyCache = true;
                _sky.Evaluate();
                Color[] cached = Look(pitch, 70f);
                Assert.Less(Difference(live, cached), 0.04f, $"at {hour} h, {pitch} degrees up");
            }
        }

        [Test]
        public void TheCachedCloudsFollowTheWindUntilTheyAreDrawnAgain() {
            _sky.UseSkyCache = true;
            _sky.Evaluate();
            int builds = _sky.SkyCacheBuilds;
            _sky.CachesByHand = true;
            _sky.ClockSeconds = 108; // the cumulus move about two degrees overhead
            _sky.Evaluate();
            Assert.AreEqual(builds, _sky.SkyCacheBuilds, "a little wind does not redraw the cache at once");
            Color[] followed = Look(70f, 70f);
            _sky.UseSkyCache = false;
            _sky.Evaluate();
            Color[] live = Look(70f, 70f);
            _sky.ClockSeconds = 100;
            _sky.Evaluate();
            Color[] before = Look(70f, 70f);
            Assert.Less(Difference(live, followed), Difference(live, before) * 0.5f, "the shifted cache is much closer than the old picture");
        }

        [Test]
        public void TheCacheIsDrawnATileAFrameAndNotAtAllWhileTheSkyStands() {
            _sky.UseSkyCache = true;
            _sky.SkyCacheInterval = 0f;
            _sky.SkyCacheTiles = 3;
            _sky.Evaluate();
            _sky.CachesByHand = true;
            int builds = _sky.SkyCacheBuilds;
            for (int i = 0; i < 20; i++) {
                _sky.StepCaches();
            }
            Assert.AreEqual(builds, _sky.SkyCacheBuilds, "nothing changed");
            _sky.ClockSeconds = 101;
            _sky.Evaluate();
            for (int i = 0; i < 8; i++) {
                _sky.StepCaches();
            }
            Assert.AreEqual(builds, _sky.SkyCacheBuilds, "eight of nine tiles");
            _sky.StepCaches();
            Assert.AreEqual(builds + 1, _sky.SkyCacheBuilds);
            _sky.TimeOfDay = 18f;
            _sky.Evaluate();
            Assert.AreEqual(builds + 2, _sky.SkyCacheBuilds, "a jump in time is drawn at once");
        }

        [Test]
        public void TheReflectionsShowTheSkyOfTheMoment() {
            _sky.Weather = SkyWeather.Clear;
            _sky.Evaluate();
            _sky.UpdateAmbientNow();
            _sky.UpdateCachesNow();
            Assert.AreEqual(DefaultReflectionMode.Custom, RenderSettings.defaultReflectionMode);
            Assert.AreEqual(_sky.ReflectionTexture, RenderSettings.customReflectionTexture);
            Color day = Zenith(0);
            Color live = ZenithOfTheSkybox();
            Assert.AreEqual(live.b, day.b, 0.1f * live.b, "straight up, the reflection is the sky, in nits");
            // The roughest mip is an average over a wide part of the sky: of the same order.
            Assert.That(Zenith(6).b, Is.InRange(0.3f * day.b, 3f * day.b));

            _sky.TimeOfDay = 0f;
            _sky.Evaluate();
            Assert.Less(Zenith(0).b, 0.01f * day.b, "night follows");
        }

        // The skybox's radiance straight up, drawn without a camera: in nits, where a camera would expose it.
        Color ZenithOfTheSkybox() {
            var rt = new RenderTexture(9, 9, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            _garbage.Add(rt);
            var commands = new CommandBuffer();
            commands.SetRenderTarget(rt);
            commands.SetViewProjectionMatrices(Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * Matrix4x4.Rotate(Quaternion.Euler(90f, 0f, 0f)),
                Matrix4x4.Perspective(2f, 1f, 0.1f, 100f));
            commands.DrawMesh(Resources.GetBuiltinResource<Mesh>("Cube.fbx"), Matrix4x4.Scale(Vector3.one * 10f), _sky.SkyMaterial, 0, 0);
            Graphics.ExecuteCommandBuffer(commands);
            commands.Release();
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(rt, 0, 4, 1, 4, 1, 0, 1, TextureFormat.RGBAFloat);
            request.WaitForCompletion();
            Assert.IsFalse(request.hasError);
            return request.GetData<Color>()[0];
        }

        // The middle of the reflection cubemap's upper face at a mip.
        Color Zenith(int mip) {
            RenderTexture cube = _sky.ReflectionTexture;
            int size = cube.width >> mip;
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(cube, mip, size / 2, 1, size / 2, 1, (int)CubemapFace.PositiveY, 1, TextureFormat.RGBAFloat);
            request.WaitForCompletion();
            Assert.IsFalse(request.hasError);
            return request.GetData<Color>()[0];
        }

        [Test]
        public void TheReflectionsDrawnOverFramesAreThoseDrawnAtOnce() {
            _sky.Evaluate();
            _sky.UpdateAmbientNow();
            _sky.DriveAmbient = false;
            _sky.Evaluate();
            _sky.CachesByHand = true;
            _sky.TimeOfDay += 0.05f; // far enough for the next drawing to start at once, not so far as to be drawn whole
            _sky.Evaluate();
            int builds = _sky.ReflectionBuilds;
            int frames = 0;
            while (_sky.ReflectionBuilds == builds && frames < 60) {
                _sky.StepCaches();
                frames++;
            }
            Assert.AreEqual(18, frames, "6 faces, the sharpest mip, a face a frame of the next, then a mip a frame");
            Color[] stepped = ReflectionTexels();
            _sky.DriveReflections = false;
            _sky.CachesByHand = false;
            _sky.DriveReflections = true;
            _sky.Evaluate();
            Color[] whole = ReflectionTexels();
            for (int i = 0; i < whole.Length; i++) {
                Assert.AreEqual(whole[i].b, stepped[i].b, 1e-3f * whole[i].b + 1e-3f, $"texel {i}");
            }
        }

        // A texel off the middle of two faces, at every mip a rough surface reads.
        Color[] ReflectionTexels() {
            RenderTexture cube = _sky.ReflectionTexture;
            var texels = new List<Color>();
            foreach (CubemapFace face in new[] { CubemapFace.PositiveY, CubemapFace.PositiveX }) {
                for (int mip = 0; mip < cube.mipmapCount; mip++) {
                    int size = cube.width >> mip;
                    AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(cube, mip, size / 3, 1, size / 3, 1, (int)face, 1, TextureFormat.RGBAFloat);
                    request.WaitForCompletion();
                    Assert.IsFalse(request.hasError);
                    texels.Add(request.GetData<Color>()[0]);
                }
            }
            return texels.ToArray();
        }

        [Test]
        public void TheScenesReflectionSettingsComeBack() {
            _sky.Evaluate();
            _sky.DriveReflections = false;
            Assert.AreEqual(DefaultReflectionMode.Skybox, RenderSettings.defaultReflectionMode);
            Assert.IsTrue(RenderSettings.customReflectionTexture == null);

            var own = new Cubemap(4, TextureFormat.RGBAHalf, false);
            _garbage.Add(own);
            RenderSettings.customReflectionTexture = own;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
            _sky.DriveReflections = true;
            _sky.Evaluate();
            Assert.AreEqual(own, RenderSettings.customReflectionTexture, "a cubemap of the scene's own stays");
        }
    }
}
