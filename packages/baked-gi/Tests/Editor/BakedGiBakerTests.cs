using Acurati.BakedGi.Editor;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.BakedGi.Tests.Editor {
    public sealed class BakedGiBakerTests {
        static uint[] Image(float value, int pixels = 16) {
            var image = new uint[pixels];
            for (int i = 0; i < pixels; i++) {
                image[i] = BakedGiPacking.Pack(new Vector3(value, value, value));
            }
            return image;
        }

        [Test]
        public void ALayerThatNoSwitchChangesDependsOnNone() {
            uint mask = BakedGiBaker.DependsOn(new[] { Image(1f), Image(1f), Image(1f), Image(1f) }, 2, out float worst);
            Assert.AreEqual(0u, mask);
            Assert.AreEqual(0f, worst, 1e-4f);
        }

        [Test]
        public void ALayerFollowsTheSwitchThatChangesIt() {
            // Variant bit 0 is switch 0 open, bit 1 switch 1: only switch 1 changes the light.
            uint mask = BakedGiBaker.DependsOn(new[] { Image(1f), Image(1f), Image(0.2f), Image(0.2f) }, 2, out float worst);
            Assert.AreEqual(2u, mask);
            Assert.Greater(worst, 0.5f);
        }

        [Test]
        public void ASwitchClosedPutsASlabInTheOpening() {
            var go = new GameObject("switch");
            try {
                var door = go.AddComponent<BakedGiSwitch>();
                Bounds slab = door.ClosedSlab();
                Assert.Greater(slab.size.y, 0.5f);
                Assert.Greater(slab.size.x * slab.size.z, 0f);
            } finally {
                Object.DestroyImmediate(go);
            }
        }
    }
}
