using System;
using System.IO;
using NUnit.Framework;
using Acurati.BakedGi.Editor;

namespace Acurati.BakedGi.Tests.Editor {
    public class BakedGiStorageTests {
        [Test]
        public void SolverFingerprintTracksSourcesAcrossPackageLayouts() {
            byte[] data = { 1, 2 };
            Assert.IsNotNull(BakedGiBakeCache.GlobalKey(data, 32));
            string temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try {
                ulong? previous = null;
                foreach (string layout in new[] { "packages/baked-gi", "Packages/com.acurati.baked-gi" }) {
                    string root = Path.Combine(temp, layout);
                    ulong? Key() => BakedGiBakeCache.GlobalKey(data, 32, root);
                    Assert.IsNull(Key());
                    foreach (string file in new[] { "Editor/Solve.compute", "Runtime/Packing.cs", "ShaderLibrary/Trace.hlsl" }) {
                        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, file)));
                        File.WriteAllText(Path.Combine(root, file), "a");
                    }
                    ulong key = Key().Value;
                    if (previous.HasValue) Assert.AreEqual(previous.Value, key);
                    previous = key;
                    var warm = new BakedGiBakeCache(key) { Engine = new BakedGiBakeCache.Setup {
                        Ao = Array.Empty<byte>(), RoomByCell = Array.Empty<int>(), PixelRooms = Array.Empty<int>(),
                    }}.ToBytes();
                    Assert.NotNull(BakedGiBakeCache.FromBytes(warm, Key().Value).Engine);
                    Assert.AreNotEqual(key, BakedGiBakeCache.GlobalKey(data, 64, root));
                    foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) {
                        File.WriteAllText(file, "b");
                        Assert.Null(BakedGiBakeCache.FromBytes(warm, Key().Value).Engine);
                        File.WriteAllText(file, "a");
                    }
                    File.Delete(Path.Combine(root, "ShaderLibrary/Trace.hlsl"));
                    Assert.IsNull(Key());
                }
            } finally {
                Directory.Delete(temp, true);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DeferredMaskTilesMatchEagerLoad(bool packed) {
            byte[] data = Sample();
            byte[] bytes = packed ? BakedGiBake.Pack(data) : data;
            var expected = BakedGiBake.FromBytes(bytes);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var bake = BakedGiBake.ReadForUpload(bytes, deferMaskTiles: true);
            double load = timer.Elapsed.TotalMilliseconds;
            int retained = bake.DeferredTileBytes;
            Assert.Greater(retained, 0);
            foreach (var mask in bake.MaskBlocks) {
                foreach (var tile in mask.Tiles) Assert.IsNull(tile);
            }
            timer.Restart();
            bake.RestoreMaskTiles();
            double enable = timer.Elapsed.TotalMilliseconds;
            Assert.Zero(bake.DeferredTileBytes);
            long payload = 0;
            for (int i = 0; i < bake.MaskBlocks.Length; i++) {
                var mask = bake.MaskBlocks[i];
                for (int v = 0; v < mask.Tiles.Length; v++) {
                    payload += mask.Tiles[v].Length;
                    Assert.IsTrue(mask.Tiles[v].AsSpan().SequenceEqual(expected.MaskBlocks[i].Tiles[v]));
                }
            }
            Assert.Greater(payload, retained);
            Assert.IsTrue(data.AsSpan().SequenceEqual(bake.ToBytes()));
            UnityEngine.Debug.Log($"Deferred masks packed={packed}, {payload} tile bytes, {retained} compressed bytes, load {load:F2} ms, restore {enable:F2} ms");
        }

        // A real bake of the Rooms sample as written before the container, or whatever it holds now.
        static byte[] Sample() {
            byte[] file = File.ReadAllBytes(Path.GetFullPath(
                "Packages/com.acurati.baked-gi/Samples~/Rooms/Rooms/Baked GI Volume Bake.bakedgi.bytes"));
            return BakedGiBake.FromBytes(file).ToBytes();
        }

        [Test]
        public void APackedBakeReadsBackByteForByte() {
            byte[] data = Sample();
            byte[] packed = BakedGiBake.Pack(data);
            Assert.That(packed.Length, Is.LessThan(data.Length / 2));
            CollectionAssert.AreEqual(data, BakedGiBake.FromBytes(packed).ToBytes());
            // The data without the container still reads.
            CollectionAssert.AreEqual(data, BakedGiBake.FromBytes(data).ToBytes());
        }

        [Test]
        public void ADamagedBakeIsRefused() {
            byte[] data = Sample();
            byte[] packed = BakedGiBake.Pack(data);
            void Refused(byte[] bytes, string what) =>
                Assert.Throws<InvalidDataException>(() => BakedGiBake.FromBytes(bytes), what);
            byte[] Copy(byte[] source, int length) {
                var copy = new byte[length];
                Array.Copy(source, copy, Math.Min(length, source.Length));
                return copy;
            }
            byte[] With(int at, int value) {
                byte[] copy = Copy(packed, packed.Length);
                BitConverter.TryWriteBytes(copy.AsSpan(at), value);
                return copy;
            }
            foreach (int length in new[] { 0, 3, 4, 19, 20, packed.Length / 2, packed.Length - 1 }) {
                Refused(Copy(packed, length), $"cut to {length}");
            }
            foreach (int length in new[] { data.Length / 2, data.Length - 1 }) {
                Refused(Copy(data, length), $"data cut to {length}");
            }
            Refused(Copy(packed, packed.Length + 1), "a byte too many");
            Refused(With(4, 2), "a later container");
            Refused(With(8, 9), "an unknown codec");
            Refused(With(12, int.MaxValue), "a length past what deflate can give");
            Refused(With(12, data.Length - 1), "a length too short");
            Refused(With(12, data.Length + 1), "a length too long");
        }
    }
}
