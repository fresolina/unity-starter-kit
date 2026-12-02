using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.SimpleGi.Tests {
    /// <summary>
    /// A box's albedo from textured materials: base colour times the texture's average colour, added on the GPU to the
    /// untextured part, then clamped below 1. The textures are linear, so the expected averages are exact.
    /// </summary>
    public class SurfaceAlbedoTests {
        ComputeShader _albedo;
        FaceCache _cache;
        readonly List<Object> _textures = new List<Object>();

        [SetUp]
        public void SetUp() {
            if (!SystemInfo.supportsComputeShaders) {
                Assert.Ignore("This platform has no compute shaders.");
            }
            _albedo = Resources.Load<ComputeShader>(SurfaceAlbedo.ComputeResourcePath);
            Assert.That(_albedo, Is.Not.Null, "the albedo compute shader is missing from Resources");
            _cache = new FaceCache(Resources.Load<ComputeShader>(FaceCache.ComputeResourcePath), 3);
        }

        [TearDown]
        public void TearDown() {
            _cache?.Dispose();
            foreach (Object texture in _textures) {
                Object.DestroyImmediate(texture);
            }
            _textures.Clear();
        }

        [Test]
        public void ATexturedMaterialAddsItsBaseColourTimesTheTexturesAverage() {
            // Box 0 has an untextured material worth 0.2 and a textured one: half red, half blue texels, at base 0.5.
            Texture2D redAndBlue = Texture(16, true, (x, y) => x < 8 ? Color.red : Color.blue);
            Vector4[] albedo = Apply(
                new[] { Grey(0.2f), Grey(0f), Grey(0f) },
                Surface(redAndBlue, 0, 0.5f));

            Assert.That(albedo[0].x, Is.EqualTo(0.2f + 0.25f).Within(2e-3f));
            Assert.That(albedo[0].y, Is.EqualTo(0.2f).Within(2e-3f));
            Assert.That(albedo[0].z, Is.EqualTo(0.2f + 0.25f).Within(2e-3f));
        }

        [Test]
        public void ATextureWithoutMipsIsStillAveragedExactly() {
            // A ramp across 16 texels: its average is the mean of (x + 0.5) / 16, which is 0.5.
            Texture2D ramp = Texture(16, false, (x, y) => new Color((x + 0.5f) / 16f, 0f, 0f));
            Vector4[] albedo = Apply(new[] { Grey(0f), Grey(0f), Grey(0f) }, Surface(ramp, 1, 1f));

            Assert.That(albedo[1].x, Is.EqualTo(0.5f).Within(2e-3f));
            Assert.That(albedo[0].x, Is.EqualTo(0f), "boxes without the texture are untouched");
        }

        [Test]
        public void TwoMaterialsSharingATextureOnOneBoxBothCount() {
            Texture2D white = Texture(4, true, (x, y) => Color.white);
            Vector4[] albedo = Apply(new[] { Grey(0f), Grey(0f), Grey(0f) },
                Surface(white, 2, 0.25f), Surface(white, 2, 0.25f));

            Assert.That(albedo[2].x, Is.EqualTo(0.5f).Within(2e-3f));
        }

        [Test]
        public void TheSumIsClampedBelowOne() {
            Texture2D white = Texture(4, true, (x, y) => Color.white);
            Vector4[] albedo = Apply(new[] { Grey(0.5f), Grey(0f), Grey(0f) }, Surface(white, 0, 1f));

            Assert.That(albedo[0].x, Is.EqualTo(SurfaceAlbedo.MaxAlbedo).Within(2e-3f));
        }

        Vector4[] Apply(PackedHalf4[] untextured, params SurfaceAlbedo.TexturedSurface[] textured) {
            _cache.SetSurfaces(untextured, 0, untextured.Length);
            SurfaceAlbedo.Apply(_albedo, _cache, new List<SurfaceAlbedo.TexturedSurface>(textured));
            var packed = new PackedHalf4[untextured.Length];
            _cache.SurfaceBuffer.GetData(packed);
            var result = new Vector4[packed.Length];
            for (int i = 0; i < packed.Length; i++) {
                result[i] = packed[i].ToVector4();
            }
            return result;
        }

        Texture2D Texture(int size, bool mips, System.Func<int, int, Color> pixel) {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, mips, true) { filterMode = FilterMode.Bilinear };
            for (int y = 0; y < size; y++) {
                for (int x = 0; x < size; x++) {
                    texture.SetPixel(x, y, pixel(x, y));
                }
            }
            texture.Apply(mips);
            _textures.Add(texture);
            return texture;
        }

        static SurfaceAlbedo.TexturedSurface Surface(Texture texture, int box, float baseColor) =>
            new SurfaceAlbedo.TexturedSurface { Texture = texture, Box = box, Color = Vector3.one * baseColor };

        static PackedHalf4 Grey(float value) => PackedHalf4.From(new Vector4(value, value, value, 1f));
    }
}
