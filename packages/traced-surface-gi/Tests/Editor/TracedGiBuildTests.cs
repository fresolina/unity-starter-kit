using System.Collections.Generic;
using System.Linq;
using Acurati.TracedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TracedGi.Tests {
    /// <summary>
    /// The build's texel layout (Docs/traced-surface-gi/design.md, Data, Load and Atlas): chart grids at 25 cm, levels that stop at a
    /// chart's top, small charts sharing tiles without overlapping, islands that never span a wall standing on a floor,
    /// and an atlas that keeps charts apart however close they are in a mesh's own UV1. Built from Unity's cube, whose
    /// UV1 has a chart per face.
    /// </summary>
    sealed class TracedGiBuildTests : TracedGiTestScene {
        static IEnumerable<TracedGiData.Chart> ChartsOf(TracedGiBuilder.Result result, string renderer) {
            int index = System.Array.FindIndex(result.Receivers, r => r.name == renderer);
            Assert.That(index, Is.GreaterThanOrEqualTo(0), $"{renderer} is a receiver");
            return result.Data.Charts.Where(c => c.Receiver == index);
        }

        // Static batching would drop the receivers' UV1 streams: Batching Static goes off on the renderers the build takes,
        // and only on them.
        [Test]
        public void BatchingStaticGoesOffOnTheRenderersTheBuildTakes() {
            GameObject inside = Box("Inside", Vector3.zero, Vector3.one);
            GameObject outside = Box("Outside", new Vector3(20f, 0f, 0f), Vector3.one);
            foreach (GameObject go in new[] { inside, outside }) {
                GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.ContributeGI | StaticEditorFlags.BatchingStatic);
            }
            TracedGiVolume volume = Volume(new Vector3(4f, 4f, 4f));

            Assert.That(TracedGiBuilder.StaticallyBatched(volume).Select(r => r.name), Is.EqualTo(new[] { "Inside" }));
            Assert.That(TracedGiBuilder.StopStaticBatching(volume), Is.EqualTo(1));
            Assert.That(GameObjectUtility.GetStaticEditorFlags(inside), Is.EqualTo(StaticEditorFlags.ContributeGI));
            Assert.That(GameObjectUtility.AnyStaticEditorFlagsSet(outside, StaticEditorFlags.BatchingStatic), Is.True, "out of the box");
            Assert.That(TracedGiBuilder.StaticallyBatched(volume), Is.Empty);
        }

        [Test]
        public void ChartsGetGridsAtTheTexelSize() {
            Box("Slab", Vector3.zero, new Vector3(2f, 0.1f, 1f));
            TracedGiBuilder.Result result = TracedGiBuilder.Compute(Volume(new Vector3(10f, 10f, 10f)));

            List<(int, int)> grids = ChartsOf(result, "Slab").Select(c => (Mathf.Min(c.Width, c.Height), Mathf.Max(c.Width, c.Height))).ToList();
            Assert.That(grids.Count, Is.EqualTo(6), "a chart per face");
            Assert.That(grids.Count(g => g == (4, 8)), Is.EqualTo(2), "top and bottom: 2 m x 1 m is 8 x 4 texels");
            Assert.That(grids.Count(g => g == (1, 8)), Is.EqualTo(2), "the long sides");
            Assert.That(grids.Count(g => g == (1, 4)), Is.EqualTo(2), "the short sides");
            foreach (TracedGiData.Chart chart in ChartsOf(result, "Slab")) {
                // 8 x 4 and 1 x 8 are thin: their levels stop where their narrow side is one texel. 1 x 4 is small.
                int narrow = Mathf.Min(chart.Width, chart.Height), wide = Mathf.Max(chart.Width, chart.Height);
                Assert.That(chart.TopLevel, Is.EqualTo(wide <= 4 ? 2 : narrow == 4 ? 2 : 0), $"{chart.Width} x {chart.Height}");
            }
        }

        // Small and thin charts share tiles, each block at a place aligned to its chart's coarsest texel; no two charts
        // share a tile slot.
        [Test]
        public void SmallAndThinChartsShareTilesWithoutOverlapping() {
            Box("Slab", new Vector3(0f, -1f, 0f), new Vector3(3f, 0.1f, 2f));
            Box("Beam", new Vector3(0f, 2f, 0f), new Vector3(0.1f, 0.1f, 5f));
            for (int i = 0; i < 5; i++) {
                Box($"Small {i}", new Vector3(i - 2f, 1f, 0f), Vector3.one * (0.2f + 0.15f * i));
            }
            TracedGiBuilder.Result result = TracedGiBuilder.Compute(Volume(new Vector3(20f, 20f, 20f)));
            TracedGiData data = result.Data;

            var owner = new Dictionary<(int tile, int x, int y), int>();
            for (int c = 0; c < data.Charts.Length; c++) {
                TracedGiData.Chart chart = data.Charts[c];
                bool big = chart.Width > 4 && chart.Height > 4;
                int align = 1 << chart.TopLevel;
                for (int j = 0; j < chart.Height; j++) {
                    for (int i = 0; i < chart.Width; i++) {
                        int block = data.Blocks[chart.FirstBlock + (j / 8) * chart.BlocksX + i / 8];
                        if (big) {
                            Assert.That((TracedGiData.BlockX(block), TracedGiData.BlockY(block)), Is.EqualTo((0, 0)), "a big chart's block fills its tile");
                        } else {
                            Assert.That(TracedGiData.BlockX(block) % align, Is.Zero, "a shared block is aligned to its coarsest texel");
                            Assert.That(TracedGiData.BlockY(block) % align, Is.Zero);
                        }
                        var key = (TracedGiData.BlockTile(block), TracedGiData.BlockX(block) + i % 8, TracedGiData.BlockY(block) + j % 8);
                        Assert.That(key.Item2 < 8 && key.Item3 < 8, Is.True, "a block stays in its tile");
                        Assert.That(owner.TryGetValue(key, out int other), Is.False, $"charts {other} and {c} share tile slot {key}");
                        owner.Add(key, c);
                    }
                }
            }
            Assert.That(data.Charts.Count(c => c.Width <= 4 || c.Height <= 4), Is.GreaterThan(data.TileCount),
                "small and thin charts share tiles: fewer tiles than charts");
            // The beam's four long sides, 20 x 1 texels, would take three tiles each on their own: 12, plus the slab's 4.
            Assert.That(data.TileCount, Is.LessThan(16), "the thin sides share tiles");
        }

        [Test]
        public void LevelsStopAtEachChartsTop() {
            Box("Slab", Vector3.zero, new Vector3(3f, 0.1f, 2f));
            Box("Leg", new Vector3(0f, 0.5f, 0f), new Vector3(0.3f, 0.3f, 0.3f));
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(10f, 10f, 10f))).Data;

            for (int r = 0; r < data.RecordCount; r++) {
                uint place = data.RecordPlace[r];
                int level = TracedGiData.PlaceLevel(place);
                TracedGiData.Chart chart = data.Charts[data.RecordChart[r]];
                Assert.That(level, Is.LessThanOrEqualTo(chart.TopLevel));
                int parent = data.RecordParent[r];
                if (level == chart.TopLevel) {
                    Assert.That(parent, Is.EqualTo(TracedGiData.NoRecord), "a chart's top record has no parent");
                } else {
                    Assert.That(parent, Is.Not.EqualTo(TracedGiData.NoRecord));
                    Assert.That(TracedGiData.PlaceLevel(data.RecordPlace[parent]), Is.EqualTo(level + 1));
                    Assert.That(data.RecordChart[parent], Is.EqualTo(data.RecordChart[r]), "a parent is on its child's chart");
                    Assert.That(data.RecordTile[parent], Is.EqualTo(data.RecordTile[r]), "a parent is in its child's tile");
                    Assert.That(TracedGiData.PlaceX(data.RecordPlace[parent]), Is.EqualTo(TracedGiData.PlaceX(place) >> 1));
                    Assert.That(TracedGiData.PlaceY(data.RecordPlace[parent]), Is.EqualTo(TracedGiData.PlaceY(place) >> 1));
                }
            }
            for (int r = 0; r < data.TexelCount; r++) {
                Assert.That(TracedGiData.PlaceLevel(data.RecordPlace[r]), Is.Zero, "texels come first");
                int tile = data.RecordTile[r];
                uint place = data.RecordPlace[r];
                Assert.That(data.TileTexels[tile * 64 + TracedGiData.PlaceY(place) * 8 + TracedGiData.PlaceX(place)], Is.EqualTo(r));
            }
            // The 30 cm leg's faces are 2 x 2 texels: a 25 cm and a 50 cm level, no more.
            Assert.That(data.Charts.Count(c => c.Width == 2 && c.Height == 2 && c.TopLevel == 1), Is.EqualTo(6));
        }

        [Test]
        public void ThreeLevelsFromTwoMetresEndAtHalfAMetre() {
            Box("Floor", Vector3.zero, new Vector3(4f, 0.1f, 4f));
            TracedGiVolume volume = Volume(new Vector3(10f, 10f, 10f));
            Assert.That(volume.TexelSize, Is.EqualTo(0.25f), "four levels from 2 m by default");
            volume.LevelCount = 3;
            Assert.That(volume.TexelSize, Is.EqualTo(0.5f));
            TracedGiData data = TracedGiBuilder.Compute(volume).Data;

            Assert.That(data.TexelSize, Is.EqualTo(0.5f));
            Assert.That(data.RecordPlace.Take(data.RecordCount).Max(TracedGiData.PlaceLevel), Is.EqualTo(2));
            Assert.That(data.Charts.Max(c => c.TopLevel), Is.EqualTo(2), "the coarsest is still 2 m");
        }

        // A volume saved with the finest texel's size keeps it.
        [Test]
        public void ASavedTexelSizeBecomesTheCoarsestSize() {
            TracedGiVolume volume = Volume(new Vector3(4f, 4f, 4f));
            var serialized = new SerializedObject(volume);
            serialized.FindProperty("_texelSize").floatValue = 0.5f;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            Assert.That(volume.CoarsestTexelSize, Is.EqualTo(4f));
            Assert.That(volume.TexelSize, Is.EqualTo(0.5f));
        }

        // Two rooms on one floor slab, a wall standing on it between them, off the texel grid: no record at any level
        // holds texels from both sides of the wall, and the coarse texels the wall crosses split into two islands.
        [Test]
        public void IslandsNeverSpanAWallStandingOnTheFloor() {
            const float wallX = 0.37f, wallThickness = 0.1f;
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(6f, 0.1f, 4f));
            Box("Wall", new Vector3(wallX, 1f, 0f), new Vector3(wallThickness, 2f, 4f));
            TracedGiBuilder.Result result = TracedGiBuilder.Compute(Volume(new Vector3(10f, 10f, 10f)));
            TracedGiData data = result.Data;

            int floor = System.Array.FindIndex(result.Receivers, r => r.name == "Floor");
            int top = -1;
            for (int c = 0; c < data.Charts.Length; c++) {
                if (data.Charts[c].Receiver == floor && Mathf.Max(data.Charts[c].Width, data.Charts[c].Height) == 24
                    && Mathf.Min(data.Charts[c].Width, data.Charts[c].Height) == 16) {
                    // Of the two 6 m x 4 m charts, the top one: its sample points are at y = 0.
                    int texel = System.Array.FindIndex(data.RecordChart, rc => rc == c);
                    if (texel >= 0 && texel < data.TexelCount && data.SamplePositions[texel * 4].y > -0.05f) {
                        top = c;
                    }
                }
            }
            Assert.That(top, Is.GreaterThanOrEqualTo(0), "the floor's top chart");

            // Each texel's side: all its sample points on one side, or it would have kept one (KeepOneSide).
            var sideOf = new Dictionary<int, int>();
            int partial = 0;
            for (int t = 0; t < data.TexelCount; t++) {
                if (data.RecordChart[t] != top) {
                    continue;
                }
                var sides = new HashSet<int>();
                for (int s = 0; s < data.TexelSampleCount[t]; s++) {
                    float x = data.SamplePositions[t * 4 + s].x;
                    Assert.That(Mathf.Abs(x - wallX), Is.GreaterThanOrEqualTo(wallThickness / 2f - 0.01f), "no sample point is kept under the wall");
                    sides.Add(x < wallX ? 0 : 1);
                }
                Assert.That(sides.Count, Is.EqualTo(1), $"texel {t} keeps one side of the wall");
                sideOf[t] = sides.First();
                if ((TracedGiData.PlaceFlags(data.RecordPlace[t]) & TracedGiData.Partial) != 0) {
                    partial++;
                }
            }
            Assert.That(partial, Is.GreaterThan(0), "texels straddling the wall's foot lost sample points");

            // Every record's texels, through the chain of parents, lie on one side.
            var recordSide = new Dictionary<int, int>();
            bool split = false;
            foreach (KeyValuePair<int, int> entry in sideOf) {
                for (int r = data.RecordParent[entry.Key]; r != TracedGiData.NoRecord; r = data.RecordParent[r]) {
                    if (recordSide.TryGetValue(r, out int side)) {
                        Assert.That(side, Is.EqualTo(entry.Value), $"record {r} (level {TracedGiData.PlaceLevel(data.RecordPlace[r])}) " +
                            "holds texels from both sides of the wall");
                    } else {
                        recordSide.Add(r, entry.Value);
                    }
                    split |= TracedGiData.PlaceIsland(data.RecordPlace[r]) > 0;
                }
            }
            Assert.That(split, Is.True, "a coarse texel crossed by the wall splits into islands");
        }
        // A room's south wall runs 5 cm past its east wall's outer face, both down to the floor slab's bottom, as in the
        // Rooms sample. The texel at the end of the wall's inner face holds 10 cm inside the room, 10 cm inside the east
        // wall and 5 cm outside: it keeps the room, the larger side, and no sample point of the inner face lies outside,
        // whose sky light its pixels in the room's corner would show. As Rooms' north wall (side 1: across the room, its
        // inner face looking -z), the wall's grid puts its bottom row wholly below the floor, where only the 5 cm stub
        // outside is seen: that texel keeps nothing either, or its sky light would reach the room's corner above the
        // floor by filtering.
        [TestCase(-1, -2.1f)]
        [TestCase(1, -1.63f)]
        public void AWallRunningPastACornerKeepsItsInside(int side, float wallStart) {
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(4.2f, 0.1f, 4.2f));
            Box("East", new Vector3(2.05f, 1.2f, 0f), new Vector3(0.1f, 2.6f, 4f));
            Box("Wall", new Vector3((wallStart + 2.15f) / 2f, 1.2f, side * 2.05f), new Vector3(2.15f - wallStart, 2.6f, 0.1f));
            TracedGiBuilder.Result result = TracedGiBuilder.Compute(Volume(new Vector3(8f, 8f, 8f)));
            TracedGiData data = result.Data;

            int wall = System.Array.FindIndex(result.Receivers, r => r.name == "Wall");
            bool cornerKept = false;
            for (int t = 0; t < data.TexelCount; t++) {
                if (data.Charts[data.RecordChart[t]].Receiver != wall || -side * data.SampleNormals[t * 4].z < 0.5f) {
                    continue; // only the inner face, facing the room
                }
                for (int s = 0; s < data.TexelSampleCount[t]; s++) {
                    Vector3 p = data.SamplePositions[t * 4 + s];
                    Assert.That(p.x, Is.LessThan(2.1f), $"texel {t} keeps a sample point outside the room, at {p}");
                    cornerKept |= p.x > 1.9f && p.x < 2f;
                }
            }
            Assert.That(cornerKept, Is.True, "the texel at the corner keeps its part inside the room");
        }

        // A coarse record's neighbours, which compose interpolates it with, lie on its own side of a wall standing on the
        // floor: interpolating across the wall's foot would carry the light of one side to the other.
        [Test]
        public void CoarseNeighboursNeverCrossAWall() {
            const float wallX = 0.37f;
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(6f, 0.1f, 4f));
            Box("Wall", new Vector3(wallX, 1f, 0f), new Vector3(0.1f, 2f, 4f));
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(10f, 10f, 10f))).Data;

            // Each coarse record's side: the side of its texels' sample points (all on one side, by the islands).
            var side = new Dictionary<int, int>();
            for (int t = 0; t < data.TexelCount; t++) {
                if (data.TexelSampleCount[t] == 0 || data.SampleNormals[t * 4].y < 0.5f || data.SamplePositions[t * 4].y < -0.05f) {
                    continue; // the floor's top only
                }
                int s = data.SamplePositions[t * 4].x < wallX ? 0 : 1;
                for (int r = data.RecordParent[t]; r != TracedGiData.NoRecord; r = data.RecordParent[r]) {
                    side[r] = s;
                }
            }
            int links = 0;
            foreach (KeyValuePair<int, int> entry in side) {
                for (int k = 0; k < 9; k++) {
                    int neighbour = data.RecordNeighbours[(entry.Key - data.TexelCount) * 9 + k];
                    if (k == 4 || neighbour == TracedGiData.NoRecord) {
                        continue;
                    }
                    links++;
                    Assert.That(side.TryGetValue(neighbour, out int other) ? other : entry.Value, Is.EqualTo(entry.Value),
                        $"record {entry.Key} lists record {neighbour}, on the wall's other side, as a neighbour");
                    Assert.That(TracedGiData.PlaceLevel(data.RecordPlace[neighbour]), Is.EqualTo(TracedGiData.PlaceLevel(data.RecordPlace[entry.Key])));
                }
            }
            Assert.That(links, Is.GreaterThan(20), "coarse records have neighbours to interpolate with");
        }

        // Every padding pixel copies a texel of its chart as near to it in a straight line as any: a pixel past the chart's
        // edge takes the texel straight in from it. Copying whichever texel a flood of steps reached first, the gutter pixel
        // at the foot of a wall took the texel on the wall's other side, diagonally beside it, and bilinear filtering
        // showed a bright room's light in a dark room's corner.
        [Test]
        public void PaddingCopiesTheNearestTexel() {
            const float wallX = 0.37f;
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(6f, 0.1f, 4f));
            Box("Wall", new Vector3(wallX, 1f, 0f), new Vector3(0.1f, 2f, 4f));
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(10f, 10f, 10f))).Data;

            Vector2Int Pixel(uint packed) => new Vector2Int(TracedGiData.PixelX(packed), TracedGiData.PixelY(packed));
            // The pixels that copy across a seam (PaddingRunsOnAcrossASeamBetweenCoplanarPieces) copy another chart's texel on purpose.
            var acrossSeams = new HashSet<Vector2Int>(CrossChartPadding(data).Select(c => c.pixel));
            for (int p = 0; p < data.Padding.Length; p += 2) {
                Vector2Int pixel = Pixel(data.Padding[p]);
                if (acrossSeams.Contains(pixel)) {
                    continue;
                }
                int chosen = (int)data.Padding[p + 1];
                int chart = data.RecordChart[chosen];
                float best = float.MaxValue;
                for (int t = 0; t < data.TexelCount; t++) {
                    if (data.RecordChart[t] == chart) {
                        best = Mathf.Min(best, (Pixel(data.TexelPixels[t]) - pixel).sqrMagnitude);
                    }
                }
                Assert.That((Pixel(data.TexelPixels[chosen]) - pixel).sqrMagnitude, Is.EqualTo(best),
                    $"padding pixel {pixel} copies texel {chosen}, not one as near as any of its chart's");
            }
        }

        // The padding pixels whose texel is another chart's: (pixel, texel). A pixel belongs to the chart whose rect, gutter
        // included, holds it.
        static List<(Vector2Int pixel, int own, int texel)> CrossChartPadding(TracedGiData data) {
            int OwnerOf(Vector2Int pixel) {
                for (int c = 0; c < data.Charts.Length; c++) {
                    TracedGiData.Chart chart = data.Charts[c];
                    int w = chart.Width * chart.ScaleX, h = chart.Height * chart.ScaleY;
                    if (pixel.x >= chart.AtlasX - 2 && pixel.x < chart.AtlasX + w + 2 && pixel.y >= chart.AtlasY - 2 && pixel.y < chart.AtlasY + h + 2) {
                        return c;
                    }
                }
                return -1;
            }
            var cross = new List<(Vector2Int, int, int)>();
            for (int p = 0; p < data.Padding.Length; p += 2) {
                var pixel = new Vector2Int(TracedGiData.PixelX(data.Padding[p]), TracedGiData.PixelY(data.Padding[p]));
                int texel = (int)data.Padding[p + 1];
                int own = OwnerOf(pixel);
                if (own >= 0 && data.RecordChart[texel] != own) {
                    cross.Add((pixel, own, texel));
                }
            }
            return cross;
        }

        // A floor in two pieces side by side, their tops on one plane: each chart ends at the seam, and its first gutter pixel there
        // copies the other chart's texel next to the seam, so that bilinear filtering runs on across it. Held flat out to the seam,
        // the light of a gradient (a red bounce falling off behind a bench) showed a step at the edge of the sill piece of a wall.
        [Test]
        public void PaddingRunsOnAcrossASeamBetweenCoplanarPieces() {
            Box("Floor A", new Vector3(-1.5f, -0.05f, 0f), new Vector3(3f, 0.1f, 4f));
            Box("Floor B", new Vector3(1.5f, -0.05f, 0f), new Vector3(3f, 0.1f, 4f));
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(10f, 10f, 10f))).Data;

            // The tops (the pieces' flush ends and bottoms run on into each other as well).
            var cross = CrossChartPadding(data).Where(c => data.SampleNormals[c.texel * 4].y > 0.9f).ToList();
            Assert.That(cross.Count, Is.GreaterThanOrEqualTo(16), "the seam's gutter pixels copy the other piece's texels (4 m of seam, 16 texels, both sides)");
            foreach ((Vector2Int pixel, int own, int texel) in cross) {
                // The texel is on the same plane and beside the seam: within a texel and a half of the chart's own nearest texel.
                float nearest = float.MaxValue;
                for (int t = 0; t < data.TexelCount; t++) {
                    if (data.RecordChart[t] == own && data.TexelSampleCount[t] > 0) {
                        nearest = Mathf.Min(nearest, (data.SamplePositions[t * 4] - data.SamplePositions[texel * 4]).magnitude);
                    }
                }
                Assert.That(nearest, Is.LessThan(0.25f * 1.5f), $"pixel {pixel} copies texel {texel}, which lies beside the chart");
                Assert.That(data.SampleNormals[texel * 4].y, Is.GreaterThan(0.99f), "a floor texel, on the plane");
            }
        }

        // A wall standing on a floor: the two are not on one plane, and light must not run from the one into the other. And a wall
        // between two floor pieces: they are coplanar and near, but do not see each other, and nothing runs across.
        // A sphere is several charts on a curved surface, on no common plane: each runs on into the next all the same. At 50 cm
        // records its charts have the same resolution on both sides of every seam, so no step is left. (Where an unwrap splits
        // a face in two, as here, an odd number of records across the face does not divide evenly, and a small step stays.)
        // A floor running on under a wall off the texel grid: the texel the wall stands on holds one side's light, and a ray
        // hitting either side reads a texel of that side (TracedGiData.HitTexels).
        [Test]
        public void RaysReadATexelOnTheSideTheyHit() {
            const float wallX = 0.32f, thickness = 0.1f;
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(6f, 0.1f, 4f));
            Box("Wall", new Vector3(wallX + thickness * 0.5f, 1f, 0f), new Vector3(thickness, 2f, 4f));
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(10f, 10f, 10f))).Data;

            int checkedTexels = 0;
            for (int c = 0; c < data.Charts.Length; c++) {
                TracedGiData.Chart chart = data.Charts[c];
                if (data.HitStarts[c] < 0) {
                    continue;
                }
                for (int p = 0; p < chart.Width * chart.ScaleX * chart.Height * chart.ScaleY; p++) {
                    int texel = data.HitTexels[data.HitStarts[c] + p];
                    // The floor's top is the chart of upward texels at y 0: a pixel of it clear of the wall, on one side, is owned there.
                    if (texel < 0 || data.SampleNormals[texel * 4].y < 0.9f || Mathf.Abs(data.SamplePositions[texel * 4].y) > 0.01f) {
                        continue;
                    }
                    int x = p % (chart.Width * chart.ScaleX);
                    // The floor's pixels along x, in the world: the chart spans the floor's 6 m, in either direction.
                    float along = (x + 0.5f) / (chart.Width * chart.ScaleX) * 6f - 3f;
                    float first = data.SamplePositions[data.HitTexels[data.HitStarts[c] + p - x] * 4].x;
                    float world = first < 0f ? along : -along;
                    if (world > wallX - 0.07f && world < wallX + thickness + 0.07f) {
                        continue;
                    }
                    for (int s = 0; s < data.TexelSampleCount[texel]; s++) {
                        Assert.That(data.SamplePositions[texel * 4 + s].x < wallX + thickness * 0.5f, Is.EqualTo(world < wallX),
                            $"pixel {p} at x {world} reads texel {texel} at {data.SamplePositions[texel * 4 + s]}");
                    }
                    checkedTexels++;
                }
            }
            Assert.That(checkedTexels, Is.GreaterThan(100));
        }

        [Test]
        public void PaddingRunsOnAcrossTheSeamsOfASmoothSurface() {
            GameObject sphere = Box("Ball", Vector3.zero, Vector3.one * 0.7f, shape: PrimitiveType.Sphere);
            TracedGiVolume volume = Volume(new Vector3(10f, 10f, 10f));
            volume.LevelCount = 3;
            TracedGiData data = TracedGiBuilder.Compute(volume).Data;

            var cross = CrossChartPadding(data);
            AssertNoStepAlongSeams(data, sphere.GetComponent<MeshFilter>().sharedMesh, sphere.transform);
            Assert.That(data.Charts.Length, Is.GreaterThanOrEqualTo(6), "the sphere is split into charts");
            Assert.That(cross.Select(c => c.own).Distinct().Count(), Is.EqualTo(data.Charts.Length), "every chart has a seam that it runs on across");
            foreach ((Vector2Int pixel, int own, int texel) in cross) {
                float nearest = float.MaxValue;
                for (int t = 0; t < data.TexelCount; t++) {
                    if (data.RecordChart[t] == own && data.TexelSampleCount[t] > 0) {
                        nearest = Mathf.Min(nearest, (data.SamplePositions[t * 4] - data.SamplePositions[texel * 4]).magnitude);
                    }
                }
                Assert.That(nearest, Is.LessThan(0.5f * 1.5f), $"pixel {pixel} copies texel {texel}, which lies beside the chart");
            }
        }

        // A bilinear read of the light texture reads the same on both sides of every seam of the mesh, corners included. Each
        // record is given a value of its own, so that any pixel pair that does not match shows.
        static void AssertNoStepAlongSeams(TracedGiData data, Mesh mesh, Transform transform) {
            var atlas = new float[data.AtlasWidth * data.AtlasHeight];
            float Value(int record) => record * 0.6180339f % 1f;
            for (int t = 0; t < data.TexelCount; t++) {
                atlas[TracedGiData.PixelY(data.TexelPixels[t]) * data.AtlasWidth + TracedGiData.PixelX(data.TexelPixels[t])] = Value(t);
            }
            for (int p = 0; p < data.Padding.Length; p += 2) {
                atlas[TracedGiData.PixelY(data.Padding[p]) * data.AtlasWidth + TracedGiData.PixelX(data.Padding[p])] = Value((int)data.Padding[p + 1]);
            }
            float Read(Vector2 uv) {
                float x = uv.x * data.AtlasWidth - 0.5f, y = uv.y * data.AtlasHeight - 0.5f;
                int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
                float At(int px, int py) => atlas[py * data.AtlasWidth + px];
                return Mathf.Lerp(Mathf.Lerp(At(x0, y0), At(x0 + 1, y0), x - x0), Mathf.Lerp(At(x0, y0 + 1), At(x0 + 1, y0 + 1), x - x0), y - y0);
            }
            Vector3[] vertices = mesh.vertices;
            int[] triangles = mesh.triangles;
            Vector2[] uvs = data.ReceiverUv[0];
            Vector3Int Place(int v) => Vector3Int.RoundToInt(transform.TransformPoint(vertices[v]) * 10000f);
            var edges = new Dictionary<(Vector3Int, Vector3Int), (int a, int b)>();
            for (int t = 0; t < triangles.Length; t++) {
                int a = triangles[t], b = triangles[t - t % 3 + (t + 1) % 3];
                // Two triangles of one surface run along their shared edge in opposite directions.
                if (!edges.TryGetValue((Place(b), Place(a)), out (int a, int b) other)) {
                    edges[(Place(a), Place(b))] = (a, b);
                    continue;
                }
                for (int s = 0; s <= 8; s++) {
                    Vector2 here = Vector2.Lerp(uvs[a], uvs[b], s / 8f), there = Vector2.Lerp(uvs[other.b], uvs[other.a], s / 8f);
                    Assert.That(Read(there), Is.EqualTo(Read(here)).Within(0.01f), $"a step at {Vector3.Lerp(vertices[a], vertices[b], s / 8f)}: {here} and {there}");
                }
            }
        }

        // Across a seam the light is the other chart's, but contact occlusion stays this chart's own, held flat past its edge: the
        // other chart's blocks are oriented as that chart is, and drew creases near a sphere's foot.
        [Test]
        public void ContactOcclusionPastASeamIsTheChartsOwnEdge() {
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(4f, 0.1f, 4f));
            Box("Ball", new Vector3(0f, 0.35f, 0f), Vector3.one * 0.7f, shape: PrimitiveType.Sphere);
            TracedGiVolume volume = Volume(new Vector3(10f, 10f, 10f));
            volume.LevelCount = 3;
            TracedGiData data = TracedGiBuilder.Compute(volume).Data;

            byte[] dense = TracedGiRuntime.DenseOcclusion(data);
            const int side = TracedGiData.AoSide;
            int occluded = 0;
            foreach ((Vector2Int pixel, int own, int _) in CrossChartPadding(data)) {
                TracedGiData.Chart chart = data.Charts[own];
                for (int y = pixel.y * side; y < (pixel.y + 1) * side; y++) {
                    for (int x = pixel.x * side; x < (pixel.x + 1) * side; x++) {
                        int edgeX = Mathf.Clamp(x, chart.AtlasX * side, (chart.AtlasX + chart.Width) * side - 1);
                        int edgeY = Mathf.Clamp(y, chart.AtlasY * side, (chart.AtlasY + chart.Height) * side - 1);
                        byte edge = dense[edgeY * data.AtlasWidth * side + edgeX];
                        Assert.That(dense[y * data.AtlasWidth * side + x], Is.EqualTo(edge), $"pixel {pixel} of chart {own}");
                        occluded += edge < 250 ? 1 : 0;
                    }
                }
            }
            Assert.That(occluded, Is.GreaterThan(0), "the floor occludes the sphere's foot at a seam");
        }

        [Test]
        public void PaddingDoesNotRunAcrossACornerOrThroughAWall() {
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(6f, 0.1f, 4f));
            Box("Wall", new Vector3(0.37f, 1f, 0f), new Vector3(0.1f, 2f, 4f));
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(10f, 10f, 10f))).Data;
            // The wall's end and the floor's edge are flush, one plane (z = 2), and do run on into each other; the floor's top and the
            // wall's sides are on planes of their own, and do not.
            var cross = CrossChartPadding(data).Where(c => Mathf.Abs(data.SampleNormals[c.texel * 4].x) > 0.9f || data.SampleNormals[c.texel * 4].y > 0.9f).ToList();
            Assert.That(cross, Is.Empty, "a wall on a floor: " + string.Join("; ", cross.Select(c =>
                $"pixel {c.pixel} of chart {c.own} copies texel {c.texel} of chart {data.RecordChart[c.texel]} at {data.SamplePositions[c.texel * 4]} normal {data.SampleNormals[c.texel * 4]}")));
        }

        [Test]
        public void PaddingDoesNotRunBetweenFloorPiecesWithAWallBetweenThem() {
            Box("Floor A", new Vector3(-1.55f, -0.05f, 0f), new Vector3(3f, 0.1f, 4f));
            Box("Floor B", new Vector3(1.55f, -0.05f, 0f), new Vector3(3f, 0.1f, 4f));
            Box("Wall", new Vector3(0f, 1f, 0f), new Vector3(0.1f, 2f, 4f));
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(10f, 10f, 10f))).Data;
            Assert.That(CrossChartPadding(data).Where(c => data.SampleNormals[c.texel * 4].y > 0.9f), Is.Empty, "a wall between floor pieces");
        }

        // A floor in three pieces through a doorway, a threshold in the middle wall between the two rooms' floors, as in the
        // Rooms sample. The door is not in the build: without the doorway on the volume the floor runs on through the opening,
        // with it no piece reads another's light there, wherever in the wall's depth the doorway is marked.
        [TestCase(0.32f)]
        [TestCase(0.42f)]
        public void PaddingDoesNotRunThroughADoorway(float marked) {
            TwoRoomsWithADoor();
            GameObject floor = GameObject.Find("Floor");
            floor.transform.position = new Vector3(-1.84f, -0.05f, 0f);
            floor.transform.localScale = new Vector3(4.32f, 0.1f, 4f);
            Box("Threshold", new Vector3(0.37f, -0.05f, 0f), new Vector3(0.1f, 0.1f, 4f));
            Box("Floor east", new Vector3(2.21f, -0.05f, 0f), new Vector3(3.58f, 0.1f, 4f));
            TracedGiVolume volume = Volume(new Vector3(9f, 6f, 5f));

            List<string> ThroughTheDoorway() {
                TracedGiData data = TracedGiBuilder.Compute(volume).Data;
                return CrossChartPadding(data)
                    .Where(c => data.SampleNormals[c.texel * 4].y > 0.9f)
                    .Select(c => data.SamplePositions[c.texel * 4])
                    .Where(p => Mathf.Abs(p.y) < 0.01f && Mathf.Abs(p.x - 0.37f) < 0.6f && Mathf.Abs(p.z) < 0.4f)
                    .Select(p => p.ToString("F2")).ToList();
            }

            Assert.That(ThroughTheDoorway(), Is.Not.Empty, "an opening without a door: the floor runs on");

            var settings = new SerializedObject(volume);
            settings.FindProperty("_splitIntoRooms").boolValue = true;
            settings.FindProperty("_buildRoomShading").boolValue = true;
            SerializedProperty doorways = settings.FindProperty("_roomDoorways");
            doorways.arraySize = 1;
            SerializedProperty doorway = doorways.GetArrayElementAtIndex(0);
            Vector3 Local(Vector3 world) => volume.transform.InverseTransformPoint(world);
            doorway.FindPropertyRelative("Point").vector3Value = Local(new Vector3(marked, 0f, 0f));
            doorway.FindPropertyRelative("Outward").vector3Value = Vector3.right;
            doorway.FindPropertyRelative("Inside").vector3Value = Local(new Vector3(-2f, 1f, 0f));
            doorway.FindPropertyRelative("Size").vector2Value = new Vector2(1f, 2f);
            settings.ApplyModifiedPropertiesWithoutUndo();

            Assert.That(ThroughTheDoorway(), Is.Empty, "a doorway for a door");
        }

        // A floor in one piece running on through a doorway, and the lintel's underside over it: records on either side of the
        // door do not join, and the 10 cm deep underside gets one on each side.
        [Test]
        public void ADoorwayKeepsTheRecordsOfItsTwoSidesApart() {
            TwoRoomsWithADoor();
            TracedGiVolume volume = Volume(new Vector3(9f, 6f, 5f));
            var settings = new SerializedObject(volume);
            settings.FindProperty("_splitIntoRooms").boolValue = true;
            settings.FindProperty("_buildRoomShading").boolValue = true;
            SerializedProperty doorways = settings.FindProperty("_roomDoorways");
            doorways.arraySize = 1;
            SerializedProperty doorway = doorways.GetArrayElementAtIndex(0);
            doorway.FindPropertyRelative("Point").vector3Value = volume.transform.InverseTransformPoint(new Vector3(0.37f, 0f, 0f));
            doorway.FindPropertyRelative("Outward").vector3Value = Vector3.right;
            doorway.FindPropertyRelative("Inside").vector3Value = volume.transform.InverseTransformPoint(new Vector3(-2f, 1f, 0f));
            doorway.FindPropertyRelative("Size").vector2Value = new Vector2(1f, 2f);
            settings.ApplyModifiedPropertiesWithoutUndo();
            TracedGiData data = TracedGiBuilder.Compute(volume).Data;

            int[] Under(float height, float normalY) => Enumerable.Range(0, data.TexelCount)
                .Where(t => data.TexelSampleCount[t] > 0 && data.SampleNormals[t * 4].y * normalY > 0.9f && Mathf.Abs(data.SamplePositions[t * 4].y - height) < 0.01f
                    && Mathf.Abs(data.SamplePositions[t * 4].x - 0.37f) < 0.6f && Mathf.Abs(data.SamplePositions[t * 4].z) < 0.4f).ToArray();
            // The side of the door all of a record's sample points are on, or 0 when they are on both.
            int Side(int t) {
                var xs = Enumerable.Range(0, data.TexelSampleCount[t]).Select(s => data.SamplePositions[t * 4 + s].x).ToList();
                return xs.Max() < 0.37f ? -1 : xs.Min() > 0.37f ? 1 : 0;
            }
            int[] lintel = Under(2f, -1f);
            Assert.That(lintel.Select(Side), Has.Member(-1).And.Member(1).And.No.Member(0), "the underside has records of its own on each side");

            // No coarse record of the floor holds records from both sides.
            var sides = new Dictionary<int, HashSet<int>>();
            foreach (int t in Under(0f, 1f).Where(t => Side(t) != 0)) {
                for (int r = data.RecordParent[t]; r != TracedGiData.NoRecord; r = data.RecordParent[r]) {
                    if (!sides.TryGetValue(r, out HashSet<int> held)) {
                        sides[r] = held = new HashSet<int>();
                    }
                    held.Add(Side(t));
                }
            }
            Assert.That(sides.Values.Count(held => held.Count > 1), Is.Zero, "coarse floor records keep to one side");
        }

        // A floor running on under a 10 cm wall, off the texel grid, as Rooms' ceiling over its middle wall: the floor's
        // chart gets pixels of 6.25 cm across the wall (a pixel fits in its hidden 10 cm gap), none along it, and every
        // pixel blends texels of its own side only, so the shader's fetch never mixes the two rooms' light. Walls and the
        // rest keep a pixel per texel.
        [TestCase(false)]
        [TestCase(true)]
        public void ChartUnderAWallGetsFinerPixelsThatKeepToTheirSide(bool padRoomSeams) {
            const float wallX = 0.32f, thickness = 0.1f;
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(6f, 0.1f, 4f));
            Box("Wall", new Vector3(wallX + thickness * 0.5f, 1f, 0f), new Vector3(thickness, 2f, 4f));
            TracedGiVolume volume = Volume(new Vector3(10f, 10f, 10f));
            var settings = new SerializedObject(volume);
            settings.FindProperty("_splitIntoRooms").boolValue = padRoomSeams;
            settings.FindProperty("_buildRoomShading").boolValue = padRoomSeams;
            settings.ApplyModifiedPropertiesWithoutUndo();
            TracedGiBuilder.Result result = TracedGiBuilder.Compute(volume);
            TracedGiData data = result.Data;
            Assert.That(TracedGiData.FromBytes(data.ToBytes()).PaddedRoomSeams, Is.EqualTo(padRoomSeams));

            // The floor's top: the chart whose texels' sample points face up at the floor's height.
            int floorTop = Enumerable.Range(0, data.TexelCount)
                .Where(t => data.TexelSampleCount[t] > 0 && data.SampleNormals[t * 4].y > 0.9f && Mathf.Abs(data.SamplePositions[t * 4].y) < 0.01f)
                .Select(t => data.RecordChart[t]).Distinct().Single();
            TracedGiData.Chart top = data.Charts[floorTop];
            Assert.That(top.Refined, Is.True, "the floor running under the wall is refined");
            // Whichever grid axis runs along world x crosses the wall: a 4 m by 6 m face's longer side.
            (int across, int along) = top.Width > top.Height ? (top.ScaleX, top.ScaleY) : (top.ScaleY, top.ScaleX);
            Assert.That((across, along), Is.EqualTo((padRoomSeams ? 8 : 4, 1)), "refine only across the wall");
            Assert.That(data.Charts.Count(c => c.Refined), Is.EqualTo(1), "only the floor's top is refined");

            float Side(int texel) {
                float x = 0f;
                for (int s = 0; s < data.TexelSampleCount[texel]; s++) {
                    x += data.SamplePositions[texel * 4 + s].x / data.TexelSampleCount[texel];
                }
                return Mathf.Sign(x - (wallX + thickness * 0.5f));
            }
            int pixels = data.Refined.Length / TracedGiData.RefinedStride, mixed = 0, nearWall = 0;
            for (int p = 0; p < pixels; p++) {
                int at = p * TracedGiData.RefinedStride;
                uint weights = data.Refined[at + 5];
                var sides = new HashSet<float>();
                int sum = 0;
                for (int k = 0; k < 4; k++) {
                    int texel = (int)data.Refined[at + 1 + k];
                    int weight = (int)((weights >> (8 * k)) & 0xFFu);
                    sum += weight;
                    if (texel != TracedGiData.NoRecord && weight > 0) {
                        sides.Add(Side(texel));
                        nearWall += Mathf.Abs(data.SamplePositions[texel * 4].x - wallX) < 0.3f ? 1 : 0;
                    }
                }
                Assert.That(sum, Is.EqualTo(255), $"refined pixel {p}'s weights sum to one");
                mixed += sides.Count > 1 ? 1 : 0;
            }
            Assert.That(pixels, Is.EqualTo((top.Width * top.ScaleX + 2 * TracedGiBuilder.Gutter) * (top.Height * top.ScaleY + 2 * TracedGiBuilder.Gutter)),
                "every pixel of the refined chart's rect, gutter included, has its texels");
            Assert.That(nearWall, Is.GreaterThan(0), "pixels by the wall");
            Assert.That(mixed, Is.Zero, "no pixel blends texels from both sides of the wall");

            // The contact occlusion of the refined pixels at the wall's foot is interpolated between the texels' values,
            // not their nearest: taken nearest, a pixel of 6.25 cm, the values' own spacing, held one value throughout and
            // the occlusion showed in steps.
            const int parts = TracedGiData.AoSide * TracedGiData.AoSide;
            int blocks = data.AoPixels.Length, varying = 0;
            for (int b = 0; b < blocks; b++) {
                var values = data.AoPixelBlocks.Skip(b * parts).Take(parts).ToArray();
                varying += values.Max() - values.Min() > 2 ? 1 : 0;
            }
            Assert.That(blocks, Is.GreaterThan(0), "refined pixels at the wall's foot keep contact occlusion");
            Assert.That(varying, Is.GreaterThan(blocks / 4), $"{varying} of {blocks} refined pixels' occlusion varies within them");
        }

        // One mesh with two charts touching in UV1, no margin between them, on the two faces of a thin wall: the atlas
        // gives each a rect of its own with a gutter, and every vertex's remapped UV1 lands in its own chart's grid.
        [Test]
        public void AtlasKeepsChartsApartWithoutUvMargins() {
            var mesh = new Mesh { name = "Two-faced wall" };
            mesh.SetVertices(new[] {
                // Front, facing -z: x 0..2, y 0..2, at z = -0.01.
                new Vector3(0f, 0f, -0.01f), new Vector3(0f, 2f, -0.01f), new Vector3(2f, 2f, -0.01f), new Vector3(2f, 0f, -0.01f),
                // Back, facing +z, at z = 0.01.
                new Vector3(2f, 0f, 0.01f), new Vector3(2f, 2f, 0.01f), new Vector3(0f, 2f, 0.01f), new Vector3(0f, 0f, 0.01f),
            });
            mesh.SetUVs(1, new[] {
                new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 0f),
                new Vector2(0.5f, 0f), new Vector2(0.5f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f),
            });
            mesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 }, 0);
            mesh.RecalculateNormals();
            Track(mesh);
            GameObject wall = Box("Wall", Vector3.zero, Vector3.one);
            wall.GetComponent<MeshFilter>().sharedMesh = mesh;
            TracedGiBuilder.Result result = TracedGiBuilder.Compute(Volume(new Vector3(10f, 10f, 10f)));
            TracedGiData data = result.Data;

            TracedGiData.Chart[] charts = ChartsOf(result, "Wall").ToArray();
            Assert.That(charts.Length, Is.EqualTo(2));
            foreach (TracedGiData.Chart chart in charts) {
                Assert.That((chart.Width, chart.Height), Is.EqualTo((8, 8)), "a 2 m x 2 m face is 8 x 8 texels");
            }
            RectInt Rect(TracedGiData.Chart c) => new RectInt(c.AtlasX - TracedGiBuilder.Gutter, c.AtlasY - TracedGiBuilder.Gutter,
                c.Width * c.ScaleX + 2 * TracedGiBuilder.Gutter, c.Height * c.ScaleY + 2 * TracedGiBuilder.Gutter);
            Assert.That(Rect(charts[0]).Overlaps(Rect(charts[1])), Is.False, "the two faces' rects don't overlap");

            // Vertices 0-3 are the front, whose UV1 starts at u = 0.
            TracedGiData.Chart front = charts.Single(c => c.UvMin.x < 0.25f), back = charts.Single(c => c.UvMin.x >= 0.25f);
            int receiver = System.Array.FindIndex(result.Receivers, r => r.name == "Wall");
            Vector2[] uvs = data.ReceiverUv[receiver];
            for (int v = 0; v < uvs.Length; v++) {
                var pixel = new Vector2(uvs[v].x * data.AtlasWidth, uvs[v].y * data.AtlasHeight);
                Assert.That(InGrid(pixel, v < 4 ? front : back), Is.True, $"vertex {v}'s UV1 lands in its own chart's grid");
                Assert.That(InGrid(pixel, v < 4 ? back : front), Is.False, $"vertex {v}'s UV1 stays out of the other chart's");
            }
        }

        static bool InGrid(Vector2 pixel, TracedGiData.Chart chart) =>
            pixel.x >= chart.AtlasX - 1e-3f && pixel.x <= chart.AtlasX + chart.Width * chart.ScaleX + 1e-3f
            && pixel.y >= chart.AtlasY - 1e-3f && pixel.y <= chart.AtlasY + chart.Height * chart.ScaleY + 1e-3f;

        [Test]
        public void DataSurvivesBytes() {
            Box("Slab", Vector3.zero, new Vector3(3f, 0.1f, 2f));
            Box("Leg", new Vector3(0f, 0.5f, 0f), new Vector3(0.3f, 0.3f, 0.3f));
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(10f, 10f, 10f))).Data;
            TracedGiData read = TracedGiData.FromBytes(data.ToBytes());

            Assert.That(read.RecordCount, Is.EqualTo(data.RecordCount));
            Assert.That(read.RecordPlace, Is.EqualTo(data.RecordPlace));
            Assert.That(read.RecordParent, Is.EqualTo(data.RecordParent));
            Assert.That(read.RecordAlbedo, Is.EqualTo(data.RecordAlbedo));
            Assert.That(read.SamplePositions, Is.EqualTo(data.SamplePositions));
            Assert.That(read.TileTexels, Is.EqualTo(data.TileTexels));
            Assert.That(read.Charts, Is.EqualTo(data.Charts));
            Assert.That(read.ReceiverUv.Length, Is.EqualTo(data.ReceiverUv.Length));
            Assert.That(read.ReceiverUv[0], Is.EqualTo(data.ReceiverUv[0]));
            Assert.That(read.Padding, Is.EqualTo(data.Padding));
            Assert.That(read.Refined, Is.EqualTo(data.Refined));
            Assert.That(read.HitStarts, Is.EqualTo(data.HitStarts));
            Assert.That(read.HitTexels, Is.EqualTo(data.HitTexels));
            Assert.That(read.AoTexels, Is.EqualTo(data.AoTexels));
            Assert.That(read.AoBlocks, Is.EqualTo(data.AoBlocks));
            Assert.That(read.AoPixels, Is.EqualTo(data.AoPixels));
            Assert.That(read.AoPixelBlocks, Is.EqualTo(data.AoPixelBlocks));
        }

        // A block standing on a floor, off the texel grid: the floor's texels at its foot keep contact occlusion blocks,
        // the strip of a texel that lies mostly under the block too (it read open when traced from points that all lay
        // under it); texels farther from the block than a texel's size keep none (open). Needs a graphics device.
        [Test]
        public void ContactOcclusionDarkensWhereSurfacesMeet() {
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(4f, 0.1f, 4f));
            // Off the 25 cm grid, so floor texels straddle its foot: mostly under it, with a strip in front.
            const float offset = 0.1f;
            Box("Block", new Vector3(offset, 0.25f, offset), new Vector3(0.5f, 0.5f, 0.5f));
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(10f, 10f, 10f))).Data;
            const int parts = TracedGiData.AoSide * TracedGiData.AoSide;
            var blockOf = new Dictionary<int, int>();
            for (int b = 0; b < data.AoTexels.Length; b++) {
                blockOf.Add(data.AoTexels[b], b);
            }

            int touching = 0, far = 0;
            for (int t = 0; t < data.TexelCount; t++) {
                if (data.TexelSampleCount[t] == 0 || data.SampleNormals[t * 4].y < 0.9f || data.SamplePositions[t * 4].y < -0.01f) {
                    continue; // not the floor's top
                }
                Vector3 p = data.SamplePositions[t * 4];
                // The texel's centre from its sample points, and its distance from the block's foot.
                Vector3 centre = Vector3.zero;
                for (int s = 0; s < data.TexelSampleCount[t]; s++) {
                    centre += data.SamplePositions[t * 4 + s];
                }
                centre /= data.TexelSampleCount[t];
                float dx = Mathf.Max(0f, Mathf.Abs(centre.x - offset) - 0.25f), dz = Mathf.Max(0f, Mathf.Abs(centre.z - offset) - 0.25f);
                float distance = Mathf.Sqrt(dx * dx + dz * dz);
                bool atEdge = Mathf.Abs(centre.x) > 1.6f || Mathf.Abs(centre.z) > 1.6f;
                if (distance > 0.0f && distance < 0.15f) {
                    Assert.That(blockOf.ContainsKey(t), Is.True, $"the floor texel at {centre} beside the block keeps occlusion");
                    int b = blockOf[t];
                    byte least = data.AoBlocks.Skip(b * parts).Take(parts).Min();
                    Assert.That(least, Is.LessThan(200), $"the floor at the block's foot, at {centre}, is occluded");
                    touching++;
                } else if (distance > 0.45f && !atEdge) {
                    Assert.That(blockOf.ContainsKey(t), Is.False, $"the floor texel at {centre}, away from the block, is open");
                    far++;
                }
            }
            Assert.That(touching, Is.GreaterThan(4), "floor texels beside the block");
            Assert.That(far, Is.GreaterThan(20), "floor texels away from the block");
        }

        // A wall standing down into a floor slab, off the texel grid: its texels at the floor hold points buried in the
        // slab. Both sides of the seam are darkened alike: the wall's buried points take their visible neighbours' values
        // instead of going black, which filtering spread onto the wall's visible foot while the floor beside it stayed pale.
        [Test]
        public void ContactOcclusionDarkensBothSidesOfASeam() {
            const float wallX = 0.37f;
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(4f, 0.1f, 4f));
            Box("Wall", new Vector3(wallX + 0.05f, 0.95f, 0f), new Vector3(0.1f, 2.1f, 3f));
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(10f, 10f, 10f))).Data;
            const int parts = TracedGiData.AoSide * TracedGiData.AoSide;
            var blockOf = new Dictionary<int, int>();
            for (int b = 0; b < data.AoTexels.Length; b++) {
                blockOf.Add(data.AoTexels[b], b);
            }

            var floor = new List<int>();
            var wall = new List<int>();
            for (int t = 0; t < data.TexelCount; t++) {
                int count = data.TexelSampleCount[t];
                if (count == 0) {
                    continue;
                }
                Vector3 n = data.SampleNormals[t * 4];
                float lowest = float.MaxValue, nearest = float.MaxValue, z = 0f;
                for (int s = 0; s < count; s++) {
                    Vector3 p = data.SamplePositions[t * 4 + s];
                    lowest = Mathf.Min(lowest, p.y);
                    nearest = Mathf.Min(nearest, wallX - p.x);
                    z += p.z / count;
                }
                if (Mathf.Abs(z) > 1f) {
                    continue; // away from the wall's ends
                }
                if (n.y > 0.9f && lowest > -0.01f && nearest >= 0f && nearest < 0.13f) {
                    Assert.That(blockOf.ContainsKey(t), Is.True, $"the floor texel at the wall's foot, z {z:F2}, keeps occlusion");
                    floor.Add(data.AoBlocks.Skip(blockOf[t] * parts).Take(parts).Min());
                } else if (n.x < -0.9f && Mathf.Abs(data.SamplePositions[t * 4].x - wallX) < 0.01f && lowest < 0.13f) {
                    Assert.That(blockOf.ContainsKey(t), Is.True, $"the wall texel at the floor, z {z:F2}, keeps occlusion");
                    wall.Add(data.AoBlocks.Skip(blockOf[t] * parts).Take(parts).Min());
                }
            }
            Assert.That(floor.Count, Is.GreaterThan(4), "floor texels at the wall's foot");
            Assert.That(wall.Count, Is.GreaterThan(4), "wall texels at the floor");
            Assert.That(wall.Min(), Is.GreaterThan(120), "no wall point at the seam reads as buried black");
            Assert.That(floor.Max(), Is.LessThan(225), "the floor at the wall's foot is darkened");
            Assert.That(wall.Max(), Is.LessThan(225), "the wall at the floor is darkened");
            Assert.That(Mathf.Abs((float)floor.Average() - (float)wall.Average()), Is.LessThan(50f),
                $"both sides of the seam alike: floor {floor.Average():F0}, wall {wall.Average():F0}");
        }

        // A material's albedo is its base colour times its base map's mean colour, both as the shader reads them (linear
        // in a linear project): a white material with a dark texture bounces dark, not white. Needs a graphics device.
        [Test]
        public void AlbedoIsTheBaseColourTimesTheBaseMapsMean() {
            var texture = Track(new Texture2D(4, 4, TextureFormat.RGBA32, true));
            var texels = new Color[16];
            for (int i = 0; i < texels.Length; i++) {
                texels[i] = i % 2 == 0 ? new Color(0.2f, 0.4f, 0.6f) : new Color(0.4f, 0.2f, 0.6f);
            }
            texture.SetPixels(texels);
            texture.Apply(true);
            var material = Track(new Material(Shader.Find("Universal Render Pipeline/Lit")));
            var baseColour = new Color(1f, 0.5f, 1f);
            material.SetColor("_BaseColor", baseColour);
            material.SetTexture("_BaseMap", texture);

            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            Color Read(Color c) => linear ? c.linear : c;
            // The texture's mean as the GPU samples it: each texel converted from sRGB before averaging.
            Color mean = (Read(texels[0]) + Read(texels[1])) * 0.5f;
            AssertColour(TracedGiBuilder.Albedo(material), Read(baseColour) * mean, "base colour times the texture's mean");

            material.SetTexture("_BaseMap", null);
            AssertColour(TracedGiBuilder.Albedo(material), new Color(0.95f, Read(baseColour).g, 0.95f), "no texture: the base colour, clamped to 0.95");
        }

        // The compose pass writes each texel's albedo into its pixel and its chart's gutter, in linear colour, and
        // leaves pixels outside every chart black. Needs a graphics device.
        [Test]
        public void ComposeWritesAlbedoIntoTheDebugTexture() {
            var colour = new Color(0.8f, 0.4f, 0.2f);
            Box("Slab", Vector3.zero, new Vector3(2f, 0.1f, 1f), colour);
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(10f, 10f, 10f))).Data;
            var compute = Resources.Load<ComputeShader>(TracedGiRuntime.ComputeResourcePath);
            Assert.That(compute, Is.Not.Null);

            using var runtime = new TracedGiRuntime(compute, data);
            var commands = new CommandBuffer();
            runtime.Record(commands, TracedGiView.Albedo, 0, 1u, 0u, 0u, new Vector4[TracedGiLights.MaxLights * TracedGiLights.VectorsPerLight],
                new Vector4[TracedGiLights.Layers], default, true);
            Graphics.ExecuteCommandBuffer(commands);
            commands.Release();
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(runtime.DebugTexture, 0, TextureFormat.RGBAFloat);
            request.WaitForCompletion();
            Assert.That(request.hasError, Is.False);
            Color[] pixels = request.GetData<Color>().ToArray();

            Color expected = QualitySettings.activeColorSpace == ColorSpace.Linear ? colour.linear : colour;
            Color Pixel(uint packed) => pixels[TracedGiData.PixelY(packed) * data.AtlasWidth + TracedGiData.PixelX(packed)];
            for (int t = 0; t < data.TexelCount; t++) {
                AssertColour(Pixel(data.TexelPixels[t]), expected, $"texel {t}");
            }
            for (int p = 0; p < data.Padding.Length; p += 2) {
                AssertColour(Pixel(data.Padding[p]), expected, $"padding pixel {p / 2}");
            }
            var written = new HashSet<uint>(data.TexelPixels.Concat(data.Padding.Where((_, i) => i % 2 == 0)));
            for (int y = 0; y < data.AtlasHeight; y++) {
                for (int x = 0; x < data.AtlasWidth; x++) {
                    if (!written.Contains((uint)x | ((uint)y << 16))) {
                        Assert.That(pixels[y * data.AtlasWidth + x].maxColorComponent, Is.Zero, $"pixel ({x}, {y}) is outside every chart");
                    }
                }
            }
        }

        // R11G11B10 keeps 6 or 5 bits of mantissa: about 3 % at worst.
        static void AssertColour(Color actual, Color expected, string what) {
            Assert.That(actual.r, Is.EqualTo(expected.r).Within(expected.r * 0.04f + 1e-4f), what);
            Assert.That(actual.g, Is.EqualTo(expected.g).Within(expected.g * 0.04f + 1e-4f), what);
            Assert.That(actual.b, Is.EqualTo(expected.b).Within(expected.b * 0.04f + 1e-4f), what);
        }
    }
}
