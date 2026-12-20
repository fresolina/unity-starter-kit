using System;
using System.IO;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// The baked data (Docs/texel-linked-realtime-gi/design.md, Baked data): it reads back as written, packed; a damaged file
    /// is refused; probes see their room; a failed write keeps the last bake; and a bake whose scene changed is not published.
    /// </summary>
    public class TexelLinkedGiDataTests {
        static readonly Vector3 s_centre = new Vector3(700f, -3f, -900f);

        TestScene _scene;

        [SetUp]
        public void SetUp() {
            _scene = new TestScene();
        }

        [TearDown]
        public void TearDown() {
            _scene.Dispose();
        }

        [Test]
        public void ADataFileReadsBackAsWritten() {
            _scene.TwoRooms(s_centre, _scene.Material(0.5f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            byte[] packed = data.Pack();
            Assert.That(packed.Length, Is.LessThan(data.ToBytes().Length), "packing makes it smaller");
            Assert.That(TexelLinkedGiData.FromBytes(packed).ToBytes(), Is.EqualTo(data.ToBytes()));
            Assert.That(TexelLinkedGiData.FromBytes(data.ToBytes()).ToBytes(), Is.EqualTo(data.ToBytes()), "unpacked too");
            Assert.That(data.ProbeCount, Is.GreaterThan(0));
            Assert.That(data.RoomHashes.Length, Is.EqualTo((data.RoomCount + 1) * 2));
        }

        [Test]
        public void ACutOffFileIsRefused() {
            _scene.TwoRooms(s_centre, _scene.Material(0.5f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            byte[] packed = data.Pack();
            Assert.Throws<InvalidDataException>(() => TexelLinkedGiData.FromBytes(packed.AsSpan(0, packed.Length - 10).ToArray()));
            byte[] raw = data.ToBytes();
            Assert.Throws<InvalidDataException>(() => TexelLinkedGiData.FromBytes(raw.AsSpan(0, raw.Length / 2).ToArray()));
            byte[] longer = new byte[raw.Length + 4];
            raw.CopyTo(longer, 0);
            Assert.Throws<InvalidDataException>(() => TexelLinkedGiData.FromBytes(longer), "a file running on past its end");
        }

        [Test]
        public void AWebPlayersInflateReadsABake() {
            _scene.TwoRooms(s_centre, _scene.Material(0.5f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            byte[] packed = data.Pack();
            // Behind the header: the version, the two lengths and the deflated data.
            using var inflate = new TexelLinkedGiInflate(packed, 16, packed.Length - 16);
            using var read = new MemoryStream();
            inflate.CopyTo(read);
            Assert.That(read.ToArray().AsSpan().SequenceEqual(data.ToBytes()), "the same bytes as were packed");
        }

        // NoCompression gives stored blocks, a few bytes fixed codes, the rest codes of the data's own (BakedGiStorageTests).
        [TestCase(System.IO.Compression.CompressionLevel.NoCompression)]
        [TestCase(System.IO.Compression.CompressionLevel.Fastest)]
        [TestCase(System.IO.Compression.CompressionLevel.Optimal)]
        public void AWebPlayersInflateReadsWhatDeflateWrites(System.IO.Compression.CompressionLevel level) {
            var random = new System.Random(7);
            foreach (int size in new[] { 1, 40, 70000, 1 << 20 }) {
                var data = new byte[size];
                for (int i = 0; i < size; i++) {
                    // Runs of noise, of few values, of copies from far back, and of one value.
                    int run = i >> 12 & 3;
                    data[i] = run == 0 ? (byte)random.Next(256) : run == 1 ? (byte)random.Next(4)
                        : run == 2 ? data[Math.Max(0, i - 30000)] : (byte)(i >> 9);
                }
                using var packed = new MemoryStream();
                using (var deflate = new System.IO.Compression.DeflateStream(packed, level, true)) {
                    deflate.Write(data, 0, data.Length);
                }
                byte[] bytes = packed.ToArray();
                using var inflate = new TexelLinkedGiInflate(bytes, 0, bytes.Length);
                using var read = new MemoryStream();
                inflate.CopyTo(read, 1 + random.Next(9000));
                Assert.That(read.ToArray().AsSpan().SequenceEqual(data), $"{size} bytes");
                if (size >= 40) {
                    using var cut = new TexelLinkedGiInflate(bytes, 0, bytes.Length / 2);
                    Assert.Catch<IOException>(() => cut.CopyTo(Stream.Null));
                }
            }
        }

        [Test]
        public void AProbeInAGlowingClosedRoomSeesOnlyTheRoom() {
            // A closed room 3 m inside glowing everywhere: every surface sends E / (1 - albedo), so a probe inside, whose links
            // cover the whole sphere, gathers that from every side: L0 the room's light, L1 about nothing.
            const float albedo = 0.5f, emission = 0.1f;
            Material glowing = _scene.Material(albedo, emission);
            _scene.Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(3.2f, 0.1f, 3.2f), glowing);
            _scene.Slab(s_centre + new Vector3(0f, 3.05f, 0f), new Vector3(3.2f, 0.1f, 3.2f), glowing);
            _scene.Slab(s_centre + new Vector3(-1.55f, 1.5f, 0f), new Vector3(0.1f, 3f, 3.2f), glowing);
            _scene.Slab(s_centre + new Vector3(1.55f, 1.5f, 0f), new Vector3(0.1f, 3f, 3.2f), glowing);
            _scene.Slab(s_centre + new Vector3(0f, 1.5f, -1.55f), new Vector3(3f, 3f, 0.1f), glowing);
            _scene.Slab(s_centre + new Vector3(0f, 1.5f, 1.55f), new Vector3(3f, 3f, 0.1f), glowing);
            _scene.Room("Room", s_centre + new Vector3(0f, 1.5f, 0f), new Vector3(3f, 3f, 3f));
            _scene.MakeVolume(s_centre + new Vector3(0f, 1.5f, 0f), new Vector3(5f, 5f, 5f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            Vector3[] senders = TexelLinkedGiCpuSolver.Senders(data, TexelLinkedGiCpuSolver.Run(data, null, 60));
            float expected = emission / (1f - albedo);
            Assert.That(data.ProbeCount, Is.EqualTo(27), "a site a metre apart in a 3 m room");
            for (int p = 0; p < data.ProbeCount; p++) {
                Vector3 l1 = Vector3.zero, shape = Vector3.zero;
                float darkest = float.MaxValue, brightest = 0f;
                float l0 = 0f, weights = 0f;
                for (int k = 0; k < (int)data.ProbeLinkRanges[p * 2 + 1]; k++) {
                    int at = ((int)data.ProbeLinkRanges[p * 2] + k) * 3;
                    float weight = (data.ProbeLinks[at + 1] & 0xFFFFu) / 65535f;
                    uint octahedral = data.ProbeLinks[at + 2];
                    Vector3 direction = TexelLinkedGiBaker.FromOctahedral(new Vector2((octahedral & 0xFFFu) / 4095f, ((octahedral >> 12) & 0xFFFu) / 4095f))
                        * ((octahedral >> 24) / 255f);
                    float light = senders[data.ProbeLinks[at]].x;
                    weights += weight;
                    l0 += weight * light;
                    l1 += weight * light * direction;
                    shape += weight * direction;
                    darkest = Mathf.Min(darkest, light);
                    brightest = Mathf.Max(brightest, light);
                }
                Assert.That(weights, Is.EqualTo(1f).Within(0.02f), $"probe {p} at {(Vector3)data.ProbePositions[p] - s_centre} sees all round");
                Assert.That(l0, Is.EqualTo(expected).Within(expected * 0.04f), $"probe {p}'s L0");
                Assert.That(l1.magnitude, Is.LessThan(expected * 0.05f), $"probe {p}'s L1 {l1}; its links' directions alone {shape}, light {darkest}-{brightest}, {data.ProbeLinkRanges[p * 2 + 1]} links");
                Assert.That(data.ProbeLinkRanges[p * 2 + 1], Is.LessThanOrEqualTo((uint)TexelLinkedGiBaker.MaxLinks));
            }
        }

        [Test]
        public void AFailedWriteKeepsTheLastBake() {
            _scene.TwoRooms(s_centre, _scene.Material(0.5f));
            byte[] good = TexelLinkedGiBaker.Compute(_scene.Volume).Data.Pack();
            string path = Path.Combine(Path.GetTempPath(), "TexelLinkedGiDataTests.texellinkedgi.bytes");
            try {
                TexelLinkedGiBaker.WriteChecked(path, good);
                byte[] broken = good.AsSpan(0, good.Length / 2).ToArray();
                Assert.Throws<InvalidDataException>(() => TexelLinkedGiBaker.WriteChecked(path, broken));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(good), "the last bake stays");
                Assert.That(File.Exists(path + ".new"), Is.False, "nothing is left aside");
            } finally {
                File.Delete(path);
            }
        }

        [Test]
        public void ChangedInputsAreNotPublished() {
            _scene.TwoRooms(s_centre, _scene.Material(0.5f));
            GameObject slab = _scene.Slab(s_centre + new Vector3(-1f, 0.3f, 0f), new Vector3(0.6f, 0.6f, 0.6f), _scene.Material(0.5f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            Assert.DoesNotThrow(() => TexelLinkedGiBaker.CheckInputs(_scene.Volume, data), "nothing changed");
            slab.transform.position += new Vector3(0.2f, 0f, 0f);
            Assert.Throws<InvalidOperationException>(() => TexelLinkedGiBaker.CheckInputs(_scene.Volume, data), "a block moved");
        }

        [Test]
        public void AColourChangesItsRoomsOnlyWhenItWouldShow() {
            // A texture's mean colour differs a little between build targets, which must not ask for a new bake.
            Material grey = _scene.Material(0.5f), glow = _scene.Material(0.5f, 0.4f);
            _scene.TwoRooms(s_centre, grey);
            _scene.Slab(s_centre + new Vector3(-1f, 0.3f, 0f), new Vector3(0.6f, 0.6f, 0.6f), glow);
            TexelLinkedGiData data = TexelLinkedGiData.FromBytes(TexelLinkedGiBaker.Compute(_scene.Volume).Data.Pack());
            void Check(string what, float albedo, float emission, bool changed) {
                grey.SetColor("_BaseColor", _scene.Material(albedo).GetColor("_BaseColor"));
                glow.SetColor("_EmissionColor", _scene.Material(0.5f, emission).GetColor("_EmissionColor"));
                TestDelegate check = () => TexelLinkedGiBaker.CheckInputs(_scene.Volume, data);
                if (changed) {
                    Assert.Throws<InvalidOperationException>(check, what);
                } else {
                    Assert.DoesNotThrow(check, what);
                }
            }
            Check("nothing changed", 0.5f, 0.4f, false);
            Check("another build target's colours", 0.503f, 0.402f, false);
            Check("a lighter paint", 0.54f, 0.4f, true);
            Check("a brighter glow", 0.5f, 0.45f, true);
            Check("as it was", 0.5f, 0.4f, false);
        }
    }
}
