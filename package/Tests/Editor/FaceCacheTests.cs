using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.SimpleGi.Tests {
    /// <summary>
    /// Runs the GPU face update on boxes placed by hand, under a sky and sun whose answer can be worked out on
    /// paper. Light values are in Unity's units: what Lit multiplies by albedo.
    /// </summary>
    public class FaceCacheTests {
        const int PlusX = 0;
        const int PlusY = 2;
        const int MinusY = 3;
        const int Updates = 40;
        const float Tolerance = 0.02f;

        static readonly FaceCache.Settings s_settings = new FaceCache.Settings {
            RayGroupsPerUpdate = 4,
            FacesPerUpdate = 65535,
            HistoryLength = 8,
            HistoryAfterChange = 0,
            RayOffset = 0.002f,
            MaxRayDistance = 10000f,
        };

        ComputeShader _compute;
        FaceCache _cache;
        CommandBuffer _commands;

        [SetUp]
        public void SetUp() {
            if (!SystemInfo.supportsComputeShaders) {
                Assert.Ignore("This platform has no compute shaders.");
            }
            _compute = Resources.Load<ComputeShader>(FaceCache.ComputeResourcePath);
            Assert.That(_compute, Is.Not.Null, "the compute shader is missing from Resources");
            _commands = new CommandBuffer();
        }

        [TearDown]
        public void TearDown() {
            _cache?.Dispose();
            _cache = null;
            _commands?.Release();
            _commands = null;
        }

        [Test]
        public void ABoxAloneUnderAUniformSkySeesTheSkyOnEveryFace() {
            Create(new[] { Box(Vector3.zero, Vector3.one * 0.5f) }, new[] { 0.5f });

            PackedHalf4[] faces = Run(Lighting(sky: 1f), Updates, s_settings);

            for (int face = 0; face < 6; face++) {
                Assert.That(Light(faces, 0, face), Is.EqualTo(1f).Within(0.002f), $"face {face}");
            }
        }

        [Test]
        public void ABoxAboveAFloorSeesTheSkyAboveAndTheFloorBelow() {
            CreateFloorAndBox(boxHeight: 1.5f);

            PackedHalf4[] faces = Run(Lighting(sky: 1f), Updates, s_settings);

            // The floor sees almost only sky; the box's top sees only sky.
            Assert.That(Light(faces, 0, PlusY), Is.EqualTo(1f).Within(Tolerance));
            Assert.That(Light(faces, 1, PlusY), Is.EqualTo(1f).Within(Tolerance));
            // The box's bottom sees only floor, which sends back half the sky's light.
            Assert.That(Light(faces, 1, MinusY), Is.EqualTo(0.5f).Within(Tolerance));
            // A side sees sky in its upper half and floor in its lower half.
            Assert.That(Light(faces, 1, PlusX), Is.EqualTo(0.75f).Within(Tolerance));
        }

        [Test]
        public void SunlightBouncesOffTheFloorButIsNotStoredAsIndirectLight() {
            // In a black sky, with the sun straight overhead and the box 10 m up so its shadow is small.
            CreateFloorAndBox(boxHeight: 10.5f);

            PackedHalf4[] faces = Run(Lighting(sky: 0f, sun: 1f), Updates, s_settings);

            // The floor's sunlight is direct light, which Lit adds itself: its cached indirect light stays black.
            Assert.That(Light(faces, 0, PlusY), Is.EqualTo(0f).Within(0.001f));
            // The box's bottom sees the sunlit floor: albedo 0.5 times sunlight 1, less the box's own small shadow.
            Assert.That(Light(faces, 1, MinusY), Is.EqualTo(0.5f).Within(Tolerance));
            // A side sees black sky above and sunlit floor below.
            Assert.That(Light(faces, 1, PlusX), Is.EqualTo(0.25f).Within(Tolerance));
        }

        [TestCase(0)]
        [TestCase(3)]
        public void AMovedBoxKeepsOnlyTheShortenedHistory(int historyAfterChange) {
            GpuBox[] boxes = CreateFloorAndBox(boxHeight: 1.5f);
            float before = Light(Run(Lighting(sky: 1f), Updates, s_settings), 1, MinusY);

            // Off the floor, the box's bottom sees only sky, so every new estimate is exactly 1.
            boxes[1] = Box(new Vector3(1000f, 1.5f, 0f), Vector3.one * 0.5f);
            _cache.SetBoxes(boxes, 1, 1);
            _cache.MarkChanged(new List<int> { 1 });
            FaceCache.Settings settings = s_settings;
            settings.HistoryAfterChange = historyAfterChange;
            float after = Light(Run(Lighting(sky: 1f), 1, settings), 1, MinusY);

            // The old value keeps the weight of the shortened history; the new estimate gets the rest.
            float expected = before + (1f - before) / (historyAfterChange + 1);
            Assert.That(before, Is.EqualTo(0.5f).Within(Tolerance));
            Assert.That(after, Is.EqualTo(expected).Within(0.002f));
        }

        /// <summary>A huge grey floor (albedo 0.5) with its top at y = 0, and a black unit box above it.</summary>
        GpuBox[] CreateFloorAndBox(float boxHeight) {
            var boxes = new[] {
                Box(new Vector3(0f, -0.5f, 0f), new Vector3(200f, 0.5f, 200f)),
                Box(new Vector3(0f, boxHeight, 0f), Vector3.one * 0.5f),
            };
            Create(boxes, new[] { 0.5f, 0f });
            return boxes;
        }

        void Create(GpuBox[] boxes, float[] albedo) {
            _cache = new FaceCache(_compute, boxes.Length);
            var surfaces = new PackedHalf4[boxes.Length];
            for (int i = 0; i < boxes.Length; i++) {
                surfaces[i] = PackedHalf4.From(new Vector4(albedo[i], albedo[i], albedo[i], 1f));
            }
            _cache.SetBoxes(boxes, 0, boxes.Length);
            _cache.SetSurfaces(surfaces, 0, boxes.Length);
        }

        PackedHalf4[] Run(FaceCache.Lighting lighting, int updates, FaceCache.Settings settings) {
            for (int i = 0; i < updates; i++) {
                _commands.Clear();
                _cache.Update(_commands, settings, lighting);
                Graphics.ExecuteCommandBuffer(_commands);
            }
            return _cache.Read();
        }

        static GpuBox Box(Vector3 center, Vector3 halfSize) =>
            GpuBox.FromAxes(center, Vector3.right, Vector3.up, Vector3.forward, halfSize);

        /// <summary>A uniform grey sky of the given radiance, and optionally a white sun straight overhead.</summary>
        static FaceCache.Lighting Lighting(float sky, float sun = 0f) => new FaceCache.Lighting {
            SunDirection = Vector3.up,
            SunColor = new Color(sun, sun, sun),
            Sky = new SHCoefficients {
                SHAr = new Vector4(0f, 0f, 0f, sky),
                SHAg = new Vector4(0f, 0f, 0f, sky),
                SHAb = new Vector4(0f, 0f, 0f, sky),
            },
        };

        /// <summary>The red channel of a face's cached light (every test here is grey).</summary>
        static float Light(PackedHalf4[] faces, int box, int face) => faces[box * GpuBox.FacesPerBox + face].ToVector4().x;
    }
}
