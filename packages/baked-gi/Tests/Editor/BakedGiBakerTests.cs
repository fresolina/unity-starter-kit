using Acurati.BakedGi.Editor;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.BakedGi.Tests.Editor {
    public sealed class BakedGiBakerTests {
        [Test]
        public void PreviewCacheChecksGeometryVersionAndPayload() {
            var uv = new[] { Vector2.zero, Vector2.right, Vector2.up };
            var bake = new BakedGiBake { BuildHash = 42, ReceiverUv = new[] { uv, System.Array.Empty<Vector2>() } };
            var cut = new BakedGiRenderMesh {
                Receiver = 1, SourceCount = 3,
                Attributes = new[] { new UnityEngine.Rendering.VertexAttributeDescriptor(UnityEngine.Rendering.VertexAttribute.Position) },
                Vertices = new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 },
                Submeshes = new[] { new[] { 0, 1, 2 } },
            };
            var data = new BakedGiData { ReceiverUv = new[] { uv, uv }, RenderMeshes = new[] { cut } };
            var bytes = BakedGiPreviewCache.Encode(data, bake);
            var cached = BakedGiPreviewCache.Decode(bytes, bake);
            Assert.IsNull(cached.ReceiverUv[0], "Ordinary UVs already live in the lighting bake.");
            CollectionAssert.AreEqual(uv, cached.ReceiverUv[1]);
            CollectionAssert.AreEqual(cut.Vertices, cached.RenderMeshes[0].Vertices);
            CollectionAssert.AreEqual(cut.Submeshes[0], cached.RenderMeshes[0].Submeshes[0]);
            bake.BuildHash++;
            Assert.IsNull(BakedGiPreviewCache.Decode(bytes, bake));
            bake.BuildHash--;
            bytes[0] ^= 1;
            Assert.IsNull(BakedGiPreviewCache.Decode(bytes, bake));
            bytes[0] ^= 1;
            bytes[bytes.Length / 2] ^= 1;
            Assert.Throws<System.IO.InvalidDataException>(() => BakedGiPreviewCache.Decode(bytes, bake));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void PreviewRestoresMeshStreamAndShaderValue(bool cut) {
            var model = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var filter = model.GetComponent<MeshFilter>();
            var renderer = model.GetComponent<MeshRenderer>();
            var source = filter.sharedMesh;
            var authored = Object.Instantiate(source);
            var preview = Object.Instantiate(source);
            try {
                renderer.additionalVertexStreams = authored;
                renderer.SetShaderUserValue(57u);
                var binding = new BakedGiVolume.PreviewBinding(renderer, cut ? filter : null, preview);
                binding.Bind();
                Assert.AreSame(cut ? preview : source, filter.sharedMesh);
                Assert.AreSame(cut ? null : preview, renderer.additionalVertexStreams);
                Assert.AreEqual(1u, renderer.GetShaderUserValue());
                binding.Restore();
                Assert.AreSame(source, filter.sharedMesh);
                Assert.AreSame(authored, renderer.additionalVertexStreams);
                Assert.AreEqual(57u, renderer.GetShaderUserValue());
                binding.Bind();
                renderer.additionalVertexStreams = null;
                renderer.SetShaderUserValue(21u);
                binding.Restore();
                Assert.AreEqual(21u, renderer.GetShaderUserValue());
                if (!cut) Assert.IsNull(renderer.additionalVertexStreams);
            } finally {
                Object.DestroyImmediate(model);
                Object.DestroyImmediate(preview);
                Object.DestroyImmediate(authored);
            }
        }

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
