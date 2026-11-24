using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.SimpleGi.Tests {
    /// <summary>
    /// Runs the GPU face update on boxes placed by hand, under a sky and sun whose answer can be worked out on
    /// paper. Light values are in Unity's units: what Lit multiplies by albedo.
    /// </summary>
    public class FaceCacheTests {
        const int PlusX = 0;
        const int PlusY = 2;
        const int MinusY = 3;
        const int Updates = 40;
        const float Tolerance = 0.02f;

        static readonly FaceCache.Settings s_settings = new FaceCache.Settings {
            RaysPerUpdate = 256,
            TexelsPerUpdate = 65535,
            HistoryLength = 8,
            HistoryAfterChange = 0,
            RayOffset = 0.002f,
            MaxRayDistance = 10000f,
        };

        ComputeShader _compute;
        FaceCache _cache;
        CommandBuffer _commands;

        [SetUp]
        public void SetUp() {
            if (!SystemInfo.supportsComputeShaders) {
                Assert.Ignore("This platform has no compute shaders.");
            }
            _compute = Resources.Load<ComputeShader>(FaceCache.ComputeResourcePath);
            Assert.That(_compute, Is.Not.Null, "the compute shader is missing from Resources");
            _commands = new CommandBuffer();
        }

        [TearDown]
        public void TearDown() {
            _cache?.Dispose();
            _cache = null;
            _commands?.Release();
            _commands = null;
        }

        [Test]
        public void ABoxAloneUnderAUniformSkySeesTheSkyOnEveryFace() {
            Create(new[] { Box(Vector3.zero, Vector3.one * 0.5f) }, new[] { 0.5f });

            PackedHalf4[] faces = Run(Lighting(sky: 1f), Updates, s_settings);

            for (int face = 0; face < 6; face++) {
                Assert.That(Light(faces, 0, face), Is.EqualTo(1f).Within(0.002f), $"face {face}");
            }
        }

        [Test]
        public void ABoxAboveAFloorSeesTheSkyAboveAndTheFloorBelow() {
            CreateFloorAndBox(boxHeight: 1.5f);

            PackedHalf4[] faces = Run(Lighting(sky: 1f), Updates, s_settings);

            // The floor sees almost only sky; the box's top sees only sky.
            Assert.That(Light(faces, 0, PlusY), Is.EqualTo(1f).Within(Tolerance));
            Assert.That(Light(faces, 1, PlusY), Is.EqualTo(1f).Within(Tolerance));
            // The box's bottom sees only floor, which sends back half the sky's light.
            Assert.That(Light(faces, 1, MinusY), Is.EqualTo(0.5f).Within(Tolerance));
            // A side sees sky in its upper half and floor in its lower half.
            Assert.That(Light(faces, 1, PlusX), Is.EqualTo(0.75f).Within(Tolerance));
        }

        [Test]
        public void OneRayPerUpdateAveragedOver500UpdatesGivesTheSameLight() {
            // The same box over a floor, with one ray per texel per update (one GPU thread per texel) averaged over a
            // history of 500 updates instead of 4 x 64 rays over 40. A side's rays return 1 or 0.5 with equal
            // chance, so its light settles at 0.75 with the noise of about 1,000 rays (0.8 %), plus the
            // stochastic rounding of 500 small half-precision steps (about 0.5 %).
            CreateFloorAndBox(boxHeight: 1.5f);
            FaceCache.Settings settings = s_settings;
            settings.RaysPerUpdate = 1;
            settings.HistoryLength = 500;

            PackedHalf4[] faces = Run(Lighting(sky: 1f), 3000, settings);

            Assert.That(Light(faces, 1, PlusY), Is.EqualTo(1f).Within(0.005f));
            Assert.That(Light(faces, 1, MinusY), Is.EqualTo(0.5f).Within(0.005f));
            Assert.That(Light(faces, 1, PlusX), Is.EqualTo(0.75f).Within(0.03f));
        }

        [Test]
        public void ACacheOfReorderedAndNewBoxesTakesTheLightOfTheBoxesItKept() {
            CreateFloorAndBox(boxHeight: 1.5f);
            PackedHalf4[] before = Run(Lighting(sky: 1f), Updates, s_settings);
            FaceCache previous = _cache;
            var newPart = new TexelLayout.Box(new Vector3Int(2, 2, 2), false, BoxCoverage.AllCovered(1), 0, Vector3.one);

            // The box first, then a new box, then the floor.
            _cache = new FaceCache(_compute, new[] { previous.PartOf(1), newPart, previous.PartOf(0) });
            int copied = _cache.CopyLightFrom(previous, new[] { 1, -1, 0 });
            PackedHalf4[] after = _cache.Read();

            Assert.That(copied, Is.EqualTo(previous.TexelCount));
            AssertSameTexels(before, previous, 1, after, _cache, 0);
            AssertSameTexels(before, previous, 0, after, _cache, 2);
            for (int i = 0; i < _cache.TexelsInBox(1); i++) {
                Assert.That(after[_cache.FirstTexel(1, 0) + i].ToVector4(), Is.EqualTo(Vector4.zero), "the new box starts from nothing");
            }
            previous.Dispose();

            static void AssertSameTexels(PackedHalf4[] before, FaceCache from, int fromBox, PackedHalf4[] after, FaceCache to, int toBox) {
                Assert.That(to.TexelsInBox(toBox), Is.EqualTo(from.TexelsInBox(fromBox)));
                for (int i = 0; i < from.TexelsInBox(fromBox); i++) {
                    Assert.That(after[to.FirstTexel(toBox, 0) + i].ToVector4(),
                        Is.EqualTo(before[from.FirstTexel(fromBox, 0) + i].ToVector4()), $"box {fromBox} texel {i}");
                }
            }
        }

        [Test]
        public void AnUpdateOfChosenTexelRangesLeavesTheOtherTexelsAlone() {
            // The box's six texels, given as two ranges with a gap, are updated; the floor's are not.
            CreateFloorAndBox(boxHeight: 1.5f);
            int box = _cache.FirstTexel(1, 0);
            var ranges = new List<Vector2Int> { new Vector2Int(box, 2), new Vector2Int(box + 2, 4) };

            for (int i = 0; i < Updates; i++) {
                _commands.Clear();
                _cache.Update(_commands, s_settings, Lighting(sky: 1f), ranges);
                Graphics.ExecuteCommandBuffer(_commands);
            }
            PackedHalf4[] faces = _cache.Read();

            for (int face = 0; face < 6; face++) {
                Assert.That(Light(faces, 0, face), Is.EqualTo(0f), $"floor face {face} was never in a range");
            }
            Assert.That(Light(faces, 1, PlusY), Is.EqualTo(1f).Within(Tolerance));
            // The floor's cache is still dark, so the box's bottom sees nothing to bounce.
            Assert.That(Light(faces, 1, MinusY), Is.EqualTo(0f).Within(Tolerance));
        }

        [TestCase(false, 0f)]
        [TestCase(true, 1f)]
        public void AnOpenBoxCoveringNothingLetsTheSkyThrough(bool open, float expected) {
            // A grey crate inside a big black box. Closed, the big box encloses it in the dark; open with no cell
            // covered (as if its mesh were nothing but air), it is no obstacle and the crate sees the whole sky.
            CreateOpenOrClosed(
                new[] { Box(new Vector3(0f, -1f, 0f), Vector3.one * 0.5f), Box(Vector3.zero, Vector3.one * 2f) },
                new[] { 0.5f, 0f }, open, coveredAxes: 0);

            PackedHalf4[] faces = Run(Lighting(sky: 1f), Updates, s_settings);

            for (int face = 0; face < 6; face++) {
                Assert.That(Light(faces, 0, face), Is.EqualTo(expected).Within(0.002f), $"crate face {face}");
            }
        }

        [Test]
        public void ARingOfWallsLetsTheSkyInOnlyFromAbove() {
            // A black 4 m box open from above and below (its walls cover the x and z axes), and a crate at the bottom
            // of it. The crate's top sees the sky only through the 4 x 4 m opening 3.5 m up: a view factor of 0.29.
            CreateOpenOrClosed(
                new[] { Box(new Vector3(0f, -1.75f, 0f), new Vector3(0.25f, 0.25f, 0.25f)), Box(Vector3.zero, Vector3.one * 2f) },
                new[] { 0.5f, 0f }, open: true, coveredAxes: (1 << 0) | (1 << 2));
            FaceCache.Settings settings = s_settings;
            settings.RaysPerUpdate = 1024;

            PackedHalf4[] texels = Run(Lighting(sky: 1f), Updates, settings);

            Assert.That(Light(texels, 0, PlusY), Is.EqualTo(0.29f).Within(0.03f), "crate top: the sky through the opening");
            // The ring's outside sees nothing but sky; its inside sees the two openings and the other black walls.
            Assert.That(texels[_cache.FirstTexel(1, PlusX)].ToVector4().x, Is.EqualTo(1f).Within(0.002f), "wall outside");
            float inside = texels[_cache.FirstTexel(1, PlusX, inside: true)].ToVector4().x;
            Assert.That(inside, Is.InRange(0.1f, 0.9f), "wall inside: the openings, not the whole sky");
        }

        [Test]
        public void ALongAverageOfConstantLightDoesNotDrift() {
            // Every ray of a lone box under a uniform sky returns exactly 1. Plain rounding to half precision
            // truncated each tiny step of a long average and pulled the light down towards 0.5.
            Create(new[] { Box(Vector3.zero, Vector3.one * 0.5f) }, new[] { 0.5f });
            FaceCache.Settings settings = s_settings;
            settings.RaysPerUpdate = 1;
            settings.HistoryLength = 1000;

            PackedHalf4[] faces = Run(Lighting(sky: 0.7f), 2000, settings);

            for (int face = 0; face < 6; face++) {
                Assert.That(Light(faces, 0, face), Is.EqualTo(0.7f).Within(0.002f), $"face {face}");
            }
        }

        [Test]
        public void SunlightBouncesOffTheFloorButIsNotStoredAsIndirectLight() {
            // In a black sky, with the sun straight overhead and the box 10 m up so its shadow is small.
            CreateFloorAndBox(boxHeight: 10.5f);

            PackedHalf4[] faces = Run(Lighting(sky: 0f, sun: 1f), Updates, s_settings);

            // The floor's sunlight is direct light, which Lit adds itself: its cached indirect light stays black.
            Assert.That(Light(faces, 0, PlusY), Is.EqualTo(0f).Within(0.001f));
            // The box's bottom sees the sunlit floor: albedo 0.5 times sunlight 1, less the box's own small shadow.
            Assert.That(Light(faces, 1, MinusY), Is.EqualTo(0.5f).Within(Tolerance));
            // A side sees black sky above and sunlit floor below.
            Assert.That(Light(faces, 1, PlusX), Is.EqualTo(0.25f).Within(Tolerance));
        }

        [TestCase(0)]
        [TestCase(3)]
        public void AMovedBoxKeepsOnlyTheShortenedHistory(int historyAfterChange) {
            GpuBox[] boxes = CreateFloorAndBox(boxHeight: 1.5f);
            float before = Light(Run(Lighting(sky: 1f), Updates, s_settings), 1, MinusY);

            // Off the floor, the box's bottom sees only sky, so every new estimate is exactly 1.
            boxes[1] = Box(new Vector3(1000f, 1.5f, 0f), Vector3.one * 0.5f);
            _cache.SetBoxes(boxes, 1, 1);
            _cache.MarkChanged(new List<int> { 1 });
            FaceCache.Settings settings = s_settings;
            settings.HistoryAfterChange = historyAfterChange;
            float after = Light(Run(Lighting(sky: 1f), 1, settings), 1, MinusY);

            // The old value keeps the weight of the shortened history; the new estimate gets the rest.
            float expected = before + (1f - before) / (historyAfterChange + 1);
            Assert.That(before, Is.EqualTo(0.5f).Within(Tolerance));
            Assert.That(after, Is.EqualTo(expected).Within(0.002f));
        }

        [Test]
        public void AFloorTexelBesideAWallSeesLessSkyThanOneFarFromIt() {
            // A black 8 x 8 m floor in 1 m texels, and a black 10 m wall along its +X edge, under a uniform sky of 1.
            // A texel's light is the share of its cosine-weighted sky the wall leaves: for an infinite wall at
            // distance d, 1 - (1 - d / sqrt(d^2 + H^2)) / 2, so 0.52 at the near texel's centre (d = 0.5) and 0.8 at
            // the far one's (d = 7.5). The wall is 8 m long, not infinite, so both see a little more sky.
            var boxes = new[] {
                Box(new Vector3(0f, -0.5f, 0f), new Vector3(4f, 0.5f, 4f)),
                Box(new Vector3(4.5f, 5f, 0f), new Vector3(0.5f, 5f, 4f)),
            };
            var counts = new[] { FaceTexels.Counts(boxes[0].HalfSize, 1f, 8), Vector3Int.one };
            Create(boxes, new[] { 0f, 0f }, counts);
            FaceCache.Settings settings = s_settings;
            settings.RaysPerUpdate = 1024;
            settings.HistoryLength = 64;

            PackedHalf4[] texels = Run(Lighting(sky: 1f), 64, settings);

            // The floor's top face lies across z (u) and x (v): texels 3 and 4 along z are its middle.
            Vector2Int grid = FaceTexels.Grid(counts[0], PlusY);
            Assert.That(grid, Is.EqualTo(new Vector2Int(8, 8)));
            int top = _cache.FirstTexel(0, PlusY);
            float nearWall = (texels[top + 3 + 7 * grid.x].ToVector4().x + texels[top + 4 + 7 * grid.x].ToVector4().x) / 2f;
            float farFromWall = (texels[top + 3].ToVector4().x + texels[top + 4].ToVector4().x) / 2f;
            Assert.That(nearWall, Is.InRange(0.5f, 0.6f));
            Assert.That(farFromWall, Is.InRange(0.8f, 0.95f));
            Assert.That(farFromWall - nearWall, Is.GreaterThan(0.2f));
        }

        [Test]
        public void ATexelGathersLightOnlyOnItsOwnSurface() {
            // A black 4 m open box with one patch per face. Its top face sees a ledge at the top over z < 0 and a floor
            // at the bottom over z >= 0, and nothing on its other faces; a black slab hangs 1.9 m above the floor. The
            // patch has a texel for each surface: the ledge sees the whole sky, the floor only what passes under the
            // slab. One texel for the whole patch would have given both the average, about 0.75.
            var boxes = new[] {
                Box(Vector3.zero, Vector3.one * 2f),
                Box(new Vector3(0f, 0f, 1f), new Vector3(2f, 0.1f, 1f)),
            };
            uint[] coverage = BoxCoverage.AllCovered(boxes.Length);
            for (int face = 0; face < GpuBox.FacesPerBox; face++) {
                for (int v = 0; v < BoxCoverage.Cells; v++) {
                    for (int u = 0; u < BoxCoverage.Cells; u++) {
                        // The top face lies across z (u) and x (v).
                        byte depth = face != PlusY ? BoxCoverage.Empty : u < BoxCoverage.Cells / 2 ? (byte)0 : BoxCoverage.Deepest;
                        BoxCoverage.SetDepth(coverage, 0, face, u, v, depth);
                    }
                }
            }
            _cache = new FaceCache(_compute, new[] { Vector3Int.one, Vector3Int.one }, new[] { true, false }, coverage,
                new[] { (Vector3)boxes[0].HalfSize, (Vector3)boxes[1].HalfSize });
            _cache.SetBoxes(boxes, 0, boxes.Length);
            _cache.SetSurfaces(new PackedHalf4[boxes.Length], 0, boxes.Length);

            PackedHalf4[] texels = Run(Lighting(sky: 1f), Updates, s_settings);

            Assert.That(_cache.OutsideTexelsInFace(0, PlusY), Is.EqualTo(2), "a texel for the ledge and one for the floor");
            int top = _cache.FirstTexel(0, PlusY);
            float ledge = texels[top].ToVector4().x;
            float floor = texels[top + 1].ToVector4().x;
            Assert.That(ledge, Is.EqualTo(1f).Within(0.01f), "the ledge sees the whole sky");
            Assert.That(floor, Is.LessThan(0.7f), "the floor sees the sky only under the slab");
            Assert.That(floor, Is.GreaterThan(0.2f), "but some of it");
        }

        [Test]
        public void TexelCountsFollowTheBoxSizeUpToTheLimit() {
            // A 10 x 0.2 x 10 m floor in 0.5 m texels, at most 8 per side.
            Vector3Int counts = FaceTexels.Counts(new Vector3(5f, 0.1f, 5f), 0.5f, 8);

            Assert.That(counts, Is.EqualTo(new Vector3Int(8, 1, 8)));
            Assert.That(FaceTexels.Grid(counts, PlusY), Is.EqualTo(new Vector2Int(8, 8)));
            Assert.That(FaceTexels.Grid(counts, PlusX), Is.EqualTo(new Vector2Int(1, 8)));
            Assert.That(FaceTexels.CountInBox(counts), Is.EqualTo(2 * (8 + 64 + 8)));
            Assert.That(FaceTexels.FirstInFace(counts, PlusY), Is.EqualTo(2 * 8));
            Assert.That(FaceTexels.Counts(new Vector3(1f, 1f, 1f), 1f, 8), Is.EqualTo(new Vector3Int(2, 2, 2)), "exact fit");
        }

        /// <summary>A huge grey floor (albedo 0.5) with its top at y = 0, and a black unit box above it.</summary>
        GpuBox[] CreateFloorAndBox(float boxHeight) {
            var boxes = new[] {
                Box(new Vector3(0f, -0.5f, 0f), new Vector3(200f, 0.5f, 200f)),
                Box(new Vector3(0f, boxHeight, 0f), Vector3.one * 0.5f),
            };
            Create(boxes, new[] { 0.5f, 0f });
            return boxes;
        }

        /// <summary>
        /// Boxes with one texel per face; the last one open or closed. An open one is covered along the axes whose
        /// bit is set in <paramref name="coveredAxes"/> and open along the others.
        /// </summary>
        void CreateOpenOrClosed(GpuBox[] boxes, float[] albedo, bool open, int coveredAxes) {
            var counts = new Vector3Int[boxes.Length];
            var openBoxes = new bool[boxes.Length];
            for (int i = 0; i < boxes.Length; i++) {
                counts[i] = Vector3Int.one;
            }
            openBoxes[boxes.Length - 1] = open;
            // Covered faces have their surface right at the face (depth 0, as AllCovered gives); open ones have none.
            uint[] coverage = BoxCoverage.AllCovered(boxes.Length);
            if (open) {
                int last = boxes.Length - 1;
                for (int face = 0; face < GpuBox.FacesPerBox; face++) {
                    if ((coveredAxes & (1 << (face / 2))) != 0) {
                        continue;
                    }
                    for (int v = 0; v < BoxCoverage.Cells; v++) {
                        for (int u = 0; u < BoxCoverage.Cells; u++) {
                            BoxCoverage.SetDepth(coverage, last, face, u, v, BoxCoverage.Empty);
                        }
                    }
                }
            }
            _cache = new FaceCache(_compute, counts, openBoxes, coverage);
            var surfaces = new PackedHalf4[boxes.Length];
            for (int i = 0; i < boxes.Length; i++) {
                surfaces[i] = PackedHalf4.From(new Vector4(albedo[i], albedo[i], albedo[i], 1f));
            }
            _cache.SetBoxes(boxes, 0, boxes.Length);
            _cache.SetSurfaces(surfaces, 0, boxes.Length);
        }

        void Create(GpuBox[] boxes, float[] albedo, Vector3Int[] texelCounts = null) {
            _cache = texelCounts == null ? new FaceCache(_compute, boxes.Length) : new FaceCache(_compute, texelCounts);
            var surfaces = new PackedHalf4[boxes.Length];
            for (int i = 0; i < boxes.Length; i++) {
                surfaces[i] = PackedHalf4.From(new Vector4(albedo[i], albedo[i], albedo[i], 1f));
            }
            _cache.SetBoxes(boxes, 0, boxes.Length);
            _cache.SetSurfaces(surfaces, 0, boxes.Length);
        }

        PackedHalf4[] Run(FaceCache.Lighting lighting, int updates, FaceCache.Settings settings) {
            for (int i = 0; i < updates; i++) {
                _commands.Clear();
                _cache.Update(_commands, settings, lighting);
                Graphics.ExecuteCommandBuffer(_commands);
            }
            return _cache.Read();
        }

        static GpuBox Box(Vector3 center, Vector3 halfSize) =>
            GpuBox.FromAxes(center, Vector3.right, Vector3.up, Vector3.forward, halfSize);

        /// <summary>A uniform grey sky of the given radiance, and optionally a white sun straight overhead.</summary>
        static FaceCache.Lighting Lighting(float sky, float sun = 0f) => new FaceCache.Lighting {
            SunDirection = Vector3.up,
            SunColor = new Color(sun, sun, sun),
            Sky = new SHCoefficients {
                SHAr = new Vector4(0f, 0f, 0f, sky),
                SHAg = new Vector4(0f, 0f, 0f, sky),
                SHAb = new Vector4(0f, 0f, 0f, sky),
            },
        };

        /// <summary>The red channel of a face's cached light (every test here is grey).</summary>
        static float Light(PackedHalf4[] faces, int box, int face) => faces[box * GpuBox.FacesPerBox + face].ToVector4().x;
    }
}
