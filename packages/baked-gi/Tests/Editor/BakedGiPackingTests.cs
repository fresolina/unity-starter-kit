using NUnit.Framework;
using Acurati.BakedGi.Editor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace Acurati.BakedGi.Tests.Editor {
    public sealed class BakedGiPackingTests {
        [TestCase(0f, 0f, 0f)]
        [TestCase(1f, 1f, 1f)]
        [TestCase(0.25f, 3.5f, 100f)]
        [TestCase(0.0003f, 0.01f, 12000f)]
        public void RoundTripStaysWithinTheFormatsPrecision(float r, float g, float b) {
            Vector3 back = BakedGiPacking.Unpack(BakedGiPacking.Pack(new Vector3(r, g, b)));
            // 6 mantissa bits for red and green, 5 for blue: a relative error of at most 2^-7 and 2^-6, and a denormal step.
            Assert.AreEqual(r, back.x, r / 128f + 1e-5f);
            Assert.AreEqual(g, back.y, g / 128f + 1e-5f);
            Assert.AreEqual(b, back.z, b / 64f + 1e-5f);
        }

        [Test]
        public void NegativeAndNotANumberPackAsZero() {
            Assert.AreEqual(0u, BakedGiPacking.Pack(new Vector3(-1f, float.NaN, -0f)));
        }

        [Test]
        public void EveryChannelValueUnpacksAsTheFormatDefinesIt() {
            for (uint e = 0; e < 31; e++) {
                for (uint f = 0; f < 64; f++) {
                    uint blue = f >> 1;
                    Vector3 value = BakedGiPacking.Unpack(((e << 6) | f) | (((e << 6) | f) << 11) | (((e << 5) | blue) << 22));
                    float power = Mathf.Pow(2f, e == 0 ? -14 : (int)e - 15), lead = e == 0 ? 0f : 1f;
                    Assert.AreEqual((lead + f / 64f) * power, value.x);
                    Assert.AreEqual(value.x, value.y);
                    Assert.AreEqual((lead + blue / 32f) * power, value.z);
                }
            }
        }

        // The bake reads the light texture's words as they are. Read as floats instead, the values below 2^-14 come back
        // wrong on some machines, so the words are what is compared.
        [Test]
        public void TheLightTextureReadsBackAsItsOwnWords() {
            const int Side = 64;
            var words = new uint[Side * Side];
            var random = new System.Random(1);
            for (int i = 0; i < words.Length; i++) {
                uint red = (uint)random.Next(31 << 6), green = (uint)random.Next(31 << 6), blue = (uint)random.Next(31 << 5);
                words[i] = red | (green << 11) | (blue << 22);
            }
            // Written as the engine writes it, from floats: values the format holds exactly.
            var source = new Texture2D(Side, Side, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point };
            var target = new RenderTexture(Side, Side, 0, GraphicsFormat.B10G11R11_UFloatPack32) { enableRandomWrite = true };
            try {
                source.SetPixels(System.Array.ConvertAll(words, w => (Color)(Vector4)BakedGiPacking.Unpack(w)));
                source.Apply(false);
                target.Create();
                Graphics.Blit(source, target);
                CollectionAssert.AreEqual(words, BakedGiBaker.ReadLight(target, new BakedGiBakeTimes()));
            } finally {
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(target);
            }
        }

        [Test]
        public void LargeValuesSaturate() {
            Vector3 back = BakedGiPacking.Unpack(BakedGiPacking.Pack(new Vector3(1e9f, 1e9f, 1e9f)));
            Assert.AreEqual(65024f, back.x, 1f);
            Assert.AreEqual(65024f, back.y, 1f);
            Assert.AreEqual(64512f, back.z, 1f);
        }
    }
}
