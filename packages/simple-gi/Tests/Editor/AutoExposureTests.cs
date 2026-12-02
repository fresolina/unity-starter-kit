using NUnit.Framework;
using UnityEngine;

namespace Acurati.SimpleGi.Tests {
    /// <summary>
    /// The auto exposure's measurement and adaptation (SimpleGiExposure.compute) on uniform images, whose answers are
    /// exact: an image of luminance L is exposed to middle grey by 0.18 / L.
    /// </summary>
    public class AutoExposureTests {
        const float MiddleGrey = 0.18f;
        const int Side = 64; // the metering samples a 64 x 64 grid: one sample per pixel here
        ComputeShader _compute;
        GraphicsBuffer _exposure;

        [SetUp]
        public void SetUp() {
            if (!SystemInfo.supportsComputeShaders) {
                Assert.Ignore("This platform has no compute shaders.");
            }
            _compute = Resources.Load<ComputeShader>(SimpleAutoExposureFeature.ComputeResourcePath);
            Assert.That(_compute, Is.Not.Null, "the exposure compute shader is missing from Resources");
            _exposure = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, sizeof(float));
            _exposure.SetData(new float[2]);
        }

        [TearDown]
        public void TearDown() {
            _exposure?.Release();
        }

        [Test]
        public void TheFirstFrameJumpsToMiddleGrey() {
            Assert.That(Measure(0.5f, seconds: 0.016f), Is.EqualTo(MiddleGrey / 0.5f).Within(1e-3f));
        }

        [Test]
        public void ABrighterViewDarkensAtTheDarkeningSpeed() {
            Measure(0.5f, seconds: 0.016f);

            // Four times brighter wants 2 EV less; at 3 EV per second, 0.1 s moves 0.3 EV of it.
            float exposure = Measure(2f, seconds: 0.1f);

            Assert.That(exposure, Is.EqualTo(MiddleGrey / 0.5f * Mathf.Pow(2f, -0.3f)).Within(1e-3f));
        }

        [Test]
        public void BlackGapsDoNotBrightenTheExposure() {
            // A quarter of the image black (gaps, crevices; a band along its bottom edge) and the rest at 0.5: the
            // metering ignores the darkest 30 %, so the exposure is the one for the grey alone. A plain log-average
            // would have brightened it many times over.
            Assert.That(Measure(Band(0.25f, 0f, 0.5f), seconds: 0.016f), Is.EqualTo(MiddleGrey / 0.5f).Within(1e-3f));
        }

        [Test]
        public void TheCentreOfTheImageCountsMoreThanItsEdges() {
            // The same share of dark (0.05) and bright (2) light, once with the dark part a square in the middle and
            // once a band along the bottom edge: the metering weights the centre, so the dark middle brightens the
            // exposure and the dark edge barely moves it.
            float darkCentre = Measure(Square(0.5f, 0.05f, 2f), seconds: 0.016f);
            _exposure.SetData(new float[2]); // a fresh camera: the second image's first frame jumps to its own target
            float darkEdge = Measure(Band(0.25f, 0.05f, 2f), seconds: 0.016f);
            Assert.That(darkEdge, Is.EqualTo(MiddleGrey / 2f).Within(1e-3f), "a dark band along the edge");
            Assert.That(darkCentre, Is.GreaterThan(2f * darkEdge), "a dark square in the middle");
        }

        [Test]
        public void TheExposureStaysWithinItsLimits() {
            // A nearly black view would want 0.18 / 0.001 = 180, more than the 2^4 allowed here.
            Assert.That(Measure(0.001f, seconds: 0.016f, maxMultiplier: 16f), Is.EqualTo(16f).Within(1e-3f));
        }

        [Test]
        public void InVrTheLeftEyeSetsTheExposure() {
            // A layer per eye, as a camera's image is in single-pass VR.
            Assert.That(MeasureEyes(0.5f, 2f), Is.EqualTo(MiddleGrey / 0.5f).Within(1e-3f));
        }

        float MeasureEyes(float left, float right) {
            var image = new Texture2DArray(Side, Side, 2, TextureFormat.RGBAHalf, false, true);
            for (int eye = 0; eye < 2; eye++) {
                var pixels = new Color[Side * Side];
                float luminance = eye == 0 ? left : right;
                System.Array.Fill(pixels, new Color(luminance, luminance, luminance, 1f));
                image.SetPixels(pixels, eye);
            }
            image.Apply();
            try {
                return Dispatch("CSMeasureLeftEye", "_SgExposureSourceEyes", image, seconds: 0.016f, maxMultiplier: 256f);
            } finally {
                Object.DestroyImmediate(image);
            }
        }

        float Measure(float luminance, float seconds, float maxMultiplier = 256f) {
            var image = new float[Side * Side];
            System.Array.Fill(image, luminance);
            return Measure(image, seconds, maxMultiplier);
        }

        /// <summary>A grey image whose bottom rows, a share of its height, are another grey.</summary>
        static float[] Band(float share, float band, float rest) {
            var image = new float[Side * Side];
            for (int i = 0; i < image.Length; i++) {
                image[i] = i / Side < share * Side ? band : rest;
            }
            return image;
        }

        /// <summary>A grey image with a square of another grey in its middle, its side a share of the image's.</summary>
        static float[] Square(float side, float inside, float outside) {
            var image = new float[Side * Side];
            float half = 0.5f * side * Side;
            for (int i = 0; i < image.Length; i++) {
                float x = i % Side + 0.5f - 0.5f * Side, y = i / Side + 0.5f - 0.5f * Side;
                image[i] = Mathf.Abs(x) < half && Mathf.Abs(y) < half ? inside : outside;
            }
            return image;
        }

        /// <summary>Measures a grey image (luminance per pixel, rows from the bottom) as the feature's defaults do.</summary>
        float Measure(float[] luminance, float seconds, float maxMultiplier = 256f) {
            var image = new Texture2D(Side, Side, TextureFormat.RGBAHalf, false, true);
            var pixels = new Color[Side * Side];
            for (int i = 0; i < pixels.Length; i++) {
                pixels[i] = new Color(luminance[i], luminance[i], luminance[i], 1f);
            }
            image.SetPixels(pixels);
            image.Apply();
            try {
                return Dispatch("CSMeasure", "_SgExposureSource", image, seconds, maxMultiplier);
            } finally {
                Object.DestroyImmediate(image);
            }
        }

        float Dispatch(string kernelName, string source, Texture image, float seconds, float maxMultiplier) {
            int kernel = _compute.FindKernel(kernelName);
            _compute.SetTexture(kernel, source, image);
            _compute.SetBuffer(kernel, "_SgExposure", _exposure);
            _compute.SetVector("_SgExposureSize", new Vector4(Side, Side, 0f, 0f));
            _compute.SetVector("_SgExposureTarget", new Vector4(MiddleGrey, 1f / 256f, maxMultiplier, 1f));
            _compute.SetVector("_SgExposureSpeed", new Vector4(1.5f, 3f, seconds, 0f));
            _compute.SetVector("_SgExposureMetering", new Vector4(0.3f, 0.3f, 0f, 0f));
            _compute.Dispatch(kernel, 1, 1, 1);
            var result = new float[2];
            _exposure.GetData(result);
            return result[0];
        }
    }
}
