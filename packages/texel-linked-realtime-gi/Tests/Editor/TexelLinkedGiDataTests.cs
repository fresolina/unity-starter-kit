using System;
using System.IO;
using System.Linq;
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
        public void OutdoorsProbesStandOnlyBeforeTheOpenings() {
            TexelLinkedGiOpening door = _scene.Hut(s_centre, _scene.Material(0.5f));
            TexelLinkedGiBaker.Result bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            var doorway = new TexelLinkedGiDoorway(door);
            Vector3[] outdoors = bake.Data.ProbePositions.Where(site => site.w == bake.Layout.Exterior).Select(site => (Vector3)site).ToArray();
            Assert.That(bake.Data.ProbePositions.Select(site => site.w), Is.Ordered, "the exterior's last");
            Assert.That(outdoors.Length, Is.EqualTo(3 * 3 * 2), "three rows, a metre apart, as wide as the door and a metre more, and two on top of each other");
            foreach (Vector3 site in outdoors) {
                Vector3 from = site - doorway.Middle;
                Assert.That(Vector3.Dot(from, doorway.Outward) - doorway.HalfDepth, Is.InRange(0.49f, 2.51f), $"{from}");
                Assert.That(Mathf.Abs(Vector3.Dot(from, doorway.Right)), Is.LessThan(1.01f), $"{from}");
            }
            Assert.That(outdoors.SelectMany((a, i) => outdoors.Skip(i + 1).Select(b => (a - b).magnitude)).Min(), Is.GreaterThan(0.99f), "none twice");
        }

        [Test]
        public void NoTwoProbesOutdoorsShareAPlace() {
            // A doorway and a window either side of it, the grids before them half in each other.
            _scene.Front(s_centre, _scene.Material(0.5f));
            TexelLinkedGiBaker.Result bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            Vector3[] outdoors = bake.Data.ProbePositions.Where(site => site.w == bake.Layout.Exterior).Select(site => (Vector3)site).ToArray();
            Assert.That(outdoors.Select(site => site.x - s_centre.x), Is.All.InRange(1.5f, 3.7f), "all of them outside, whichever way round an opening is");
            Assert.That(outdoors.Min(site => site.z) - s_centre.z, Is.LessThan(-2.5f), "before one window");
            Assert.That(outdoors.Max(site => site.z) - s_centre.z, Is.GreaterThan(2.5f), "and before the other");
            Assert.That(outdoors.SelectMany((a, i) => outdoors.Skip(i + 1).Select(b => (a - b).magnitude)).Min(), Is.GreaterThan(0.499f));
        }

        [Test]
        public void WhatAProbeSeesThroughAnOpeningIsARunOfItsLinks() {
            // In the middle one of three rooms what comes through its own two openings, and through one of them and a third, is all mixed as the rays find it.
            _scene.Row(s_centre, _scene.Material(0.5f));
            TexelLinkedGiBaker.Result bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            TexelLinkedGiData data = bake.Data;
            Assert.That(data.ProbeOpeningFirst.Length, Is.EqualTo(data.ProbeCount + 1));
            Assert.That(data.ProbeOpenings.Length, Is.EqualTo(data.ProbeOpeningFirst[data.ProbeCount] * TexelLinkedGiData.ProbeOpeningWords));
            int farther = 0;
            for (int site = 0; site < data.ProbeCount; site++) {
                int room = (int)data.ProbePositions[site].w;
                int[] openings = Enumerable.Range(0, bake.Layout.Portals.Length).Where(o => bake.Layout.Portals[o].Front == room || bake.Layout.Portals[o].Back == room).ToArray();
                uint[] entries = Enumerable.Range((int)data.ProbeOpeningFirst[site], (int)(data.ProbeOpeningFirst[site + 1] - data.ProbeOpeningFirst[site])).Select(entry => (uint)entry).ToArray();
                Assert.That(entries.Select(entry => (int)(data.ProbeOpenings[entry * TexelLinkedGiData.ProbeOpeningWords] & 0xFFu)), Is.EqualTo(openings), $"site {site} looks at its room's openings");
                foreach (uint entry in entries) {
                    uint at = entry * TexelLinkedGiData.ProbeOpeningWords, opening = data.ProbeOpenings[at] & 0xFFu, first = data.ProbeOpenings[at + 1], end = first + (data.ProbeOpenings[at] >> 8);
                    float through = 0f;
                    for (uint link = data.ProbeLinkRanges[site * 2]; link < data.ProbeLinkRanges[site * 2] + data.ProbeLinkRanges[site * 2 + 1]; link++) {
                        uint path = data.ProbeLinks[link * 3 + 1] >> 16;
                        bool crossed = (path & 0xFFu) == opening;
                        Assert.That(link >= first && link < end, Is.EqualTo(crossed), $"site {site}, opening {opening}, link {link}");
                        through += crossed ? (data.ProbeLinks[link * 3 + 1] & 0xFFFFu) / 65535f : 0f;
                        farther += crossed && path >> 8 != 0xFFu ? 1 : 0;
                    }
                    // Nothing stands before it, so as much of its view as rays found is what the opening fills; but outdoors, past the wall's end, rays escape beside it.
                    Assert.That(Mathf.HalfToFloat((ushort)(data.ProbeOpenings[at + 3] >> 16)), Is.EqualTo(through).Within(0.01f), $"site {site}, opening {opening}");
                }
            }
            Assert.That(farther, Is.GreaterThan(10), "some of it through a second one");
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
        public void ABakeThatCannotBeReadIsSaidToBe() {
            _scene.TwoRooms(s_centre, _scene.Material(0.5f));
            Assert.That(TexelLinkedGiBaker.ChangedRooms(_scene.Volume, out string refused), Is.Null, "never baked");
            Assert.That(refused, Is.Null);
            byte[] bytes = TexelLinkedGiBaker.Compute(_scene.Volume).Data.ToBytes();
            Assert.That(Changed(bytes, out refused), Is.Empty, "a current one");
            Assert.That(refused, Is.Null);
            // The version stands behind the magic number.
            BitConverter.GetBytes(BitConverter.ToInt32(bytes, 4) - 1).CopyTo(bytes, 4);
            Assert.That(Changed(bytes, out refused), Is.Null, "one of an older version");
            Assert.That(refused, Does.Contain("version").And.Contain("Bake again"));
        }

        // The materials on the renderers are those of the lighting that is on: they tell nothing of a volume that is off.
        [Test]
        public void AVolumeThatIsOffDoesNotJudgeItsBakeByTheMaterialsShown() {
            _scene.TwoRooms(s_centre, _scene.Material(0.5f));
            GameObject slab = _scene.Slab(s_centre + new Vector3(-1f, 0.3f, 0f), new Vector3(0.6f, 0.6f, 0.6f), _scene.Material(0.5f));
            byte[] bytes = TexelLinkedGiBaker.Compute(_scene.Volume).Data.ToBytes();
            slab.GetComponent<MeshRenderer>().sharedMaterial = _scene.Material(0.8f);
            Assert.That(Changed(bytes, out _), Is.Not.Empty, "while it is on");
            _scene.Volume.gameObject.SetActive(false);
            Assert.That(Changed(bytes, out _), Is.Empty, "while it is off");
            slab.transform.position += new Vector3(0.2f, 0f, 0f);
            Assert.That(Changed(bytes, out _), Is.Not.Empty, "geometry counts either way");
        }

        // What the check says of the scene with these bytes as its volume's bake.
        System.Collections.Generic.List<string> Changed(byte[] bytes, out string refused) {
            var asset = new TextAsset(new ReadOnlySpan<byte>(bytes));
            try {
                // Set without loading it: loading an older one is an error in the Console.
                var serialized = new UnityEditor.SerializedObject(_scene.Volume);
                serialized.FindProperty("_bakedData").objectReferenceValue = asset;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                return TexelLinkedGiBaker.ChangedRooms(_scene.Volume, out refused);
            } finally {
                UnityEngine.Object.DestroyImmediate(asset);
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
        public void WhatPlacesTheProbesAsksForANewBake() {
            // The depth of an opening, before which the probes outdoors stand, and a room's box.
            TexelLinkedGiOpening door = _scene.Hut(s_centre, _scene.Material(0.5f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            TestDelegate check = () => TexelLinkedGiBaker.CheckInputs(_scene.Volume, data);
            Assert.DoesNotThrow(check, "nothing changed");
            Vector2 size = door.Size;
            door.Set(Vector3.zero, Vector3.right, size, 0.6f);
            Assert.Throws<InvalidOperationException>(check, "a thicker wall");
            door.Set(Vector3.zero, Vector3.right, size, 0.1f);
            Assert.DoesNotThrow(check, "as before");
            _scene.Volume.gameObject.scene.GetRootGameObjects().First(root => root.name == "Hut").GetComponent<TexelLinkedGiRoom>().SetBox(Vector3.zero, new Vector3(2f, 1.9f, 2f));
            Assert.Throws<InvalidOperationException>(check, "a lower room");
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
