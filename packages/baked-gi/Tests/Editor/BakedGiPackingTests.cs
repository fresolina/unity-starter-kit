using NUnit.Framework;
using UnityEngine;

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
        public void LargeValuesSaturate() {
            Vector3 back = BakedGiPacking.Unpack(BakedGiPacking.Pack(new Vector3(1e9f, 1e9f, 1e9f)));
            Assert.AreEqual(65024f, back.x, 1f);
            Assert.AreEqual(65024f, back.y, 1f);
            Assert.AreEqual(64512f, back.z, 1f);
        }
    }
}
