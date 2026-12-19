using System.Linq;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// Filtering rays into links (Docs/texel-linked-realtime-gi/design.md, Filtering rays into links): far hits go higher in
    /// the pyramid, links out of a closed room are marked with its door, and merges keep the light.
    /// </summary>
    public class TexelLinkedGiLinkTests {
        static readonly Vector3 s_centre = new Vector3(-300f, 2f, 700f);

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
        public void FarHitsGoHigherInThePyramid() {
            var hit = new TexelLinkedGiLinks.Hit { Cos = 1f, HitCos = 1f, Sin = 0f, TexelsPerMetre = 4f };
            float previous = float.NegativeInfinity;
            foreach (float distance in new[] { 0.5f, 1f, 2f, 4f, 8f }) {
                hit.Distance = distance;
                float level = TexelLinkedGiLinks.Level(4096, 1f, hit);
                // Each doubling of the distance doubles the footprint's width: one level up.
                Assert.That(level - previous, Is.EqualTo(1f).Within(1e-3f).Or.GreaterThan(1e6f), $"at {distance} m");
                previous = level;
            }
            hit.Distance = 2f;
            Assert.That(TexelLinkedGiLinks.Level(4096, 2f, hit) - TexelLinkedGiLinks.Level(4096, 1f, hit), Is.EqualTo(1f).Within(1e-3f),
                "twice the smoothing, one level up");
            Assert.That(TexelLinkedGiLinks.Level(1024, 1f, hit) - TexelLinkedGiLinks.Level(4096, 1f, hit), Is.EqualTo(1f).Within(1e-3f),
                "a quarter of the rays, one level up");
            hit.HitCos = 0.25f;
            Assert.That(TexelLinkedGiLinks.Level(4096, 1f, hit) - TexelLinkedGiLinks.Level(4096, 1f, new TexelLinkedGiLinks.Hit {
                Cos = 1f, HitCos = 1f, Distance = 2f, TexelsPerMetre = 4f,
            }), Is.EqualTo(1f).Within(1e-3f), "a hit at a slant of a quarter spreads twice as wide");
        }

        [Test]
        public void NoLinkLeavesAClosedRoom() {
            TexelLinkedGiOpening door = _scene.TwoRooms(s_centre, _scene.Material(0.5f));
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_scene.Volume);
            TexelLinkedGiData data = result.Data;
            int doorIndex = System.Array.IndexOf(result.Layout.Openings, door);
            Assert.That(doorIndex, Is.GreaterThanOrEqualTo(0));
            uint west = (uint)result.Layout.RoomAt(s_centre + new Vector3(-1f, 1f, 0f));

            // The doorway's reveal, its lintel's underside, its jambs' sides and its threshold, lies across the opening's plane:
            // until the bake cuts triangles at that plane (Docs/texel-linked-realtime-gi/design.md, Rooms and openings), each of its texels
            // takes one room, is seen from both unmarked, and sees both. Those texels are not checked, and links to them are
            // allowed up to about the reveal's share of the view of a texel right in front of it, 2 to 3 %.
            Bounds reveal = door.Box();
            reveal.Expand(0.05f);
            bool[] elsewhere = new bool[data.NodeCount];
            bool[] inReveal = new bool[data.NodeCount];
            for (int t = 0; t < data.TexelCount; t++) {
                elsewhere[t] = data.TexelRooms[t] != west;
                inReveal[t] = reveal.Contains(result.SampleCentres[t]);
            }
            for (int node = data.TexelCount; node < data.NodeCount; node++) {
                for (int slot = 0; slot < TexelLinkedGiData.ChildSlots; slot++) {
                    bool has = data.Child(node, slot, out int child, out _);
                    elsewhere[node] |= has && elsewhere[child];
                    inReveal[node] |= has && inReveal[child];
                }
            }
            var openingSky = new float[data.TexelCount];
            for (int e = 0; e < data.OpeningSkyCount; e++) {
                openingSky[data.OpeningSky[e * 4]] += Mathf.HalfToFloat((ushort)(data.OpeningSky[e * 4 + 2] & 0xFFFF));
            }
            int inside = 0, marked = 0;
            for (int p = 0; p < data.TexelCount; p++) {
                if (data.TexelRooms[p] != west || inReveal[p]) {
                    continue;
                }
                inside++;
                float links = 0f, intoReveal = 0f;
                int worstReveal = -1;
                float worstWeight = 0f;
                foreach ((int node, float weight, int path) in data.LinksOf(p)) {
                    links += weight;
                    bool throughDoor = (path & 0xFF) == doorIndex || ((path >> 8) & 0xFF) == doorIndex;
                    if (!elsewhere[node]) {
                        continue;
                    }
                    if (throughDoor) {
                        marked++;
                    } else if (inReveal[node]) {
                        intoReveal += weight;
                        if (weight > worstWeight) {
                            worstWeight = weight;
                            worstReveal = node;
                        }
                    } else {
                        Assert.Fail($"texel {p} at {result.SampleCentres[p] - s_centre} links to node {node} " +
                            $"of level {result.Pyramid.NodeLevel[node]} in another room without the door's mark (path {path:X4}), " +
                            $"weight {weight}; the node's texels: {Describe(data, result, node)}");
                    }
                }
                Assert.That(intoReveal, Is.LessThan(0.05f), $"texel {p} at {result.SampleCentres[p] - s_centre} sees the other room's part of the reveal; " +
                    $"the most, {worstWeight}, through node {worstReveal}: {(worstReveal >= 0 ? Describe(data, result, worstReveal) : "")}; rays by fate {string.Join(", ", result.RayFates)}");
                float sky = Mathf.HalfToFloat((ushort)(data.TexelSky[p * 2] & 0xFFFF));
                // With the door shut, what the links and the sky through it reach turns into the door: all of the view.
                Assert.That(links + openingSky[p], Is.EqualTo(1f).Within(0.02f), $"texel {p} at {result.SampleCentres[p]}");
                Assert.That(sky - openingSky[p], Is.LessThan(0.005f), $"texel {p} at {result.SampleCentres[p]} sees the sky but through the door");
            }
            Assert.That(inside, Is.GreaterThan(100));
            Assert.That(marked, Is.GreaterThan(100), "texels in the west room see the east one through the door");
        }

        [Test]
        public void TheGpuFilterMatchesTheCpuFilter() {
            if (!SystemInfo.supportsComputeShaders) {
                Assert.Ignore("This machine cannot run compute shaders.");
            }
            // The two rooms, the east one with a glowing panel: the same bake filtered on the GPU and on the CPU. The GPU's
            // sines and logarithms are not the CPU's to the bit, so a ray grazing an edge, or a weight on a level's edge, may
            // go the other way: they must agree within rounding, not to the byte.
            _scene.TwoRooms(s_centre, _scene.Material(0.5f));
            _scene.Slab(s_centre + new Vector3(1.95f, 1f, 0f), new Vector3(0.02f, 1.6f, 1.6f), _scene.Material(0.5f, 1f));
            TexelLinkedGiBaker.Result gpu = TexelLinkedGiBaker.Compute(_scene.Volume, gpu: true);
            TexelLinkedGiBaker.Result cpu = TexelLinkedGiBaker.Compute(_scene.Volume, gpu: false);
            Assert.That(gpu.Data.TexelCount, Is.EqualTo(cpu.Data.TexelCount));
            Assert.That(gpu.Overflow, Is.EqualTo(0.0), "no texel's candidates overflowed its table");

            long rays = cpu.RayFates.Sum();
            Assert.That(gpu.RayFates.Sum(), Is.EqualTo(rays), $"rays by fate: GPU {string.Join(", ", gpu.RayFates)} of {gpu.GpuRaysTraced} traced, CPU {string.Join(", ", cpu.RayFates)}");
            for (int fate = 0; fate < cpu.RayFates.Length; fate++) {
                Assert.That(gpu.RayFates[fate], Is.EqualTo(cpu.RayFates[fate]).Within(rays / 500 + 10),
                    $"rays ending as {(TexelLinkedGiBaker.RayFate)fate}: GPU {string.Join(", ", gpu.RayFates)}, CPU {string.Join(", ", cpu.RayFates)}");
            }
            int differentCells = 0;
            for (int t = 0; t < cpu.Data.TexelCount; t++) {
                float gpuSky = Mathf.HalfToFloat((ushort)(gpu.Data.TexelSky[t * 2] & 0xFFFF));
                float cpuSky = Mathf.HalfToFloat((ushort)(cpu.Data.TexelSky[t * 2] & 0xFFFF));
                Assert.That(gpuSky, Is.EqualTo(cpuSky).Within(0.01f), $"texel {t}'s sky");
                for (int w = 0; w < TexelLinkedGiData.VisibilityWordsPerTexel; w++) {
                    uint a = gpu.Data.Visibility[t * TexelLinkedGiData.VisibilityWordsPerTexel + w];
                    uint b = cpu.Data.Visibility[t * TexelLinkedGiData.VisibilityWordsPerTexel + w];
                    for (int half = 0; half < 2; half++) {
                        int distanceA = (int)((a >> (16 * half)) & 0xFFu), distanceB = (int)((b >> (16 * half)) & 0xFFu);
                        int skyA = (int)((a >> (16 * half + 8)) & 0xFFu), skyB = (int)((b >> (16 * half + 8)) & 0xFFu);
                        if (Mathf.Abs(distanceA - distanceB) > 1 || Mathf.Abs(skyA - skyB) > 8) {
                            differentCells++;
                        }
                    }
                }
            }
            Assert.That(differentCells, Is.LessThan(cpu.Data.TexelCount * TexelLinkedGiData.CellsPerTexel / 100), "visibility cells that differ");

            Vector3[] fromGpu = TexelLinkedGiCpuSolver.Run(gpu.Data, null, 8);
            Vector3[] fromCpu = TexelLinkedGiCpuSolver.Run(cpu.Data, null, 8);
            double difference = 0.0, sum = 0.0;
            for (int t = 0; t < fromCpu.Length; t++) {
                difference += Mathf.Abs(fromGpu[t].x - fromCpu[t].x);
                sum += fromCpu[t].x;
            }
            Assert.That(difference / sum, Is.LessThan(0.01), "the light gathered through the links differs by under 1 % on average");
        }

        [Test]
        public void TheReferenceWithoutLinksGathersWhatTheLinksDo() {
            if (!SystemInfo.supportsComputeShaders) {
                Assert.Ignore("This machine cannot run compute shaders.");
            }
            // What TexelLinkedGiLinkError measures links against: every texel sends 1, so that each receives the share of its rays
            // that ended on a texel, which its links' weights add up to.
            _scene.TwoRooms(s_centre, _scene.Material(0.5f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            using var job = new TexelLinkedGiBaker.Job(_scene.Volume) {
                ReferenceLight = Enumerable.Repeat(1f, data.TexelCount).ToArray(), ReferenceLightCount = 1,
            };
            job.RunToEnd();
            Assert.That(job.ReferenceIncoming.Length, Is.EqualTo(data.TexelCount));
            for (int t = 0; t < data.TexelCount; t++) {
                float weights = data.LinksOf(t).Sum(link => link.weight);
                Assert.That(job.ReferenceIncoming[t], Is.EqualTo(weights).Within(0.01f), $"texel {t}");
            }
        }

        // A node's texels: where each gathers, relative to the centre, its normal and its room.
        static string Describe(TexelLinkedGiData data, TexelLinkedGiBaker.Result result, int node) {
            var text = new System.Text.StringBuilder();
            void Walk(int n) {
                if (n < data.TexelCount) {
                    text.Append($"[{result.SampleCentres[n] - s_centre} n {(Vector3)data.TexelNormals[n]} room {data.TexelRooms[n]}] ");
                    return;
                }
                for (int slot = 0; slot < TexelLinkedGiData.ChildSlots; slot++) {
                    if (data.Child(n, slot, out int child, out _)) {
                        Walk(child);
                    }
                }
            }
            Walk(node);
            return text.ToString();
        }

        [Test]
        public void MergedLinksGiveTheLightOfTheirChildren() {
            // One chart of 16 x 16 texels of equal area, all joined. Candidates over every texel of two 8 x 8 blocks in
            // proportion to their areas, as a far wall's hits come in, and a few texels of their own: merged and held to 64
            // links, they must gather the light the candidates themselves gather, whatever the light, here a slope and a spot.
            var texels = new System.Collections.Generic.List<TexelLinkedGiPyramid.Texel>();
            for (int y = 0; y < 16; y++) {
                for (int x = 0; x < 16; x++) {
                    texels.Add(new TexelLinkedGiPyramid.Texel { X = x, Y = y, Area = 0.0625f, Neighbours = 0x1EF });
                }
            }
            var pyramid = new TexelLinkedGiPyramid(texels);
            var light = new double[pyramid.NodeCount];
            for (int t = 0; t < 256; t++) {
                light[t] = 1.0 + 0.1 * (t % 16) + (t == 37 ? 20.0 : 0.0);
            }
            for (int node = pyramid.TexelCount; node < pyramid.NodeCount; node++) {
                for (int slot = 0; slot < 4; slot++) {
                    int child = pyramid.NodeChildren[(node - pyramid.TexelCount) * 4 + slot];
                    if (child >= 0) {
                        light[node] += light[child] * pyramid.NodeArea[child] / pyramid.NodeArea[node];
                    }
                }
            }
            var candidates = new System.Collections.Generic.Dictionary<long, long>();
            for (int y = 0; y < 8; y++) {
                for (int x = 0; x < 8; x++) {
                    candidates[TexelLinkedGiLinks.Key(y * 16 + x, TexelLinkedGiLinks.NoPath)] = TexelLinkedGiLinks.One / 512;
                    candidates[TexelLinkedGiLinks.Key((y + 8) * 16 + x + 8, TexelLinkedGiLinks.NoPath)] = TexelLinkedGiLinks.One / 256;
                }
            }
            foreach (int t in new[] { 10, 27, 130, 197 }) {
                candidates[TexelLinkedGiLinks.Key(t, TexelLinkedGiLinks.NoPath)] = TexelLinkedGiLinks.One / 100;
            }
            double gathered = candidates.Sum(c => c.Value * light[(int)(uint)c.Key]);

            System.Collections.Generic.List<TexelLinkedGiLinks.Link> links = TexelLinkedGiLinks.Finish(pyramid, candidates, TexelLinkedGiBaker.MaxLinks);
            Assert.That(links.Count, Is.LessThanOrEqualTo(8), "the two blocks merge into two links");
            Assert.That(links.Sum(l => (double)l.Weight * light[l.Node]), Is.EqualTo(gathered).Within(gathered * 1e-4));
            Assert.That(links.Sum(l => l.Weight), Is.EqualTo(candidates.Values.Sum()), "the merges keep the whole view");
        }
    }
}
