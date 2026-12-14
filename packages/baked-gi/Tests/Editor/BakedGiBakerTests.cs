using Acurati.BakedGi.Editor;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.BakedGi.Tests.Editor {
    public sealed class BakedGiBakerTests {
        [Test]
        public void InspectionReadsTheChosenSourceDoorAndMaskChannel() {
            var data = new BakedGiData { TexelCount = 2, TexelPixels = new uint[] { BakedGiData.RefinedTexel | 8, 0 } };
            var bake = new BakedGiBake {
                Width = 16, Height = 8,
                Parts = new[] {
                    new BakedGiBake.Part {
                        Layer = 3, Blocks = new[] { 1 }, Switches = new[] { 2 },
                        Pixels = new[] { Image(0.25f, 64), Image(1f, 64) },
                    },
                },
                MaskBlocks = new[] {
                    new BakedGiBake.MaskBlock { Block = 1, Lamps = new ushort[] { 2, 1, 0, 0 }, Constant = 0xff00 },
                },
            };
            float[] Read(BakedGiInspection.View mode, int choice, bool open = true) =>
                BakedGiInspection.Values(data, bake, mode, choice, open);
            CollectionAssert.AreEqual(new[] { 1f, 0f }, Read(BakedGiInspection.View.Source, 3));
            Assert.AreEqual(0.25f, Read(BakedGiInspection.View.Source, 3, false)[0]);
            Assert.AreEqual(0f, Read(BakedGiInspection.View.Source, 1)[0]);
            Assert.AreEqual(1f, Read(BakedGiInspection.View.Door, 2)[0]);
            Assert.AreEqual(0f, Read(BakedGiInspection.View.Door, 1)[0]);
            Assert.AreEqual(1f, Read(BakedGiInspection.View.ShadowMask, 0)[0]);
            Assert.AreEqual(0f, Read(BakedGiInspection.View.ShadowMask, 1)[0]);
            Assert.AreEqual(2f, Read(BakedGiInspection.View.StoredVariants, 0)[0]);
        }

        [Test]
        public void InspectionSeparatesChartSharingFromActualCrossRoomBlending() {
            var data = new BakedGiData {
                TexelCount = 4, Charts = new BakedGiData.Chart[2], RecordChart = new[] { 0, 0, 1, 1 },
                CellNames = new[] { "Kitchen", "Hall" }, ProbeCell = new[] { 0 },
                TexelCell = new[] { -1, -1, 0, 1 },
                RoomSurfaceIds = new ushort[] { 1, BakedGiData.RoomExterior, 1, 2 },
                Refined = new uint[] {
                    0, 0, 1, uint.MaxValue, uint.MaxValue, 255,
                    1, 2, 3, 0, uint.MaxValue, 127 | (128 << 8),
                },
            };
            var report = new BakedGiInspection(data);
            Assert.AreEqual(2, report.SharedCount);
            Assert.AreEqual(1, report.MixedPixels);
            CollectionAssert.AreEqual(new[] { false, false, true, true }, report.MixedDonor);
            CollectionAssert.AreEqual(new[] { false, false, false, true }, report.Unresolved);
        }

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
