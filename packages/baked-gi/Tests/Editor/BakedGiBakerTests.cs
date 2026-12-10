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

        static Vector4[] Probe(float value) => new[] { new Vector4(0f, 0f, 0f, value) };

        [Test]
        public void ARoomWhoseLightADoorLeavesAloneDoesNotFollowIt() {
            Assert.IsFalse(BakedGiBaker.Differs(Image(1f), Image(1f), Probe(1f), Probe(1f)));
            Assert.IsFalse(BakedGiBaker.Differs(Image(0f), Image(0f), Probe(0f), Probe(0f)));
        }

        [Test]
        public void ARoomFollowsADoorThatChangesItsSurfacesOrItsProbe() {
            Assert.IsTrue(BakedGiBaker.Differs(Image(1f), Image(0.2f), Probe(1f), Probe(1f)));
            Assert.IsTrue(BakedGiBaker.Differs(Image(1f), Image(1f), Probe(1f), Probe(0.2f)));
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
