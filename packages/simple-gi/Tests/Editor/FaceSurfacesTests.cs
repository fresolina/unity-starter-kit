using NUnit.Framework;
using UnityEngine;

namespace Acurati.SimpleGi.Tests {
    /// <summary>
    /// How a face's coverage is grouped into connected surfaces (FaceSurfaces), and the texel layout that gives each surface
    /// of a patch its own texel (TexelLayout). On the CPU only.
    /// </summary>
    public class FaceSurfacesTests {
        const int PlusY = 2;
        const int Cells = BoxCoverage.Cells;
        // A 32 x 10 x 32 m box: its top face's cells are 1 m wide, and its depth bytes about 4 cm each.
        static readonly Vector3 s_halfSize = new Vector3(16f, 5f, 16f);

        [Test]
        public void AWallAcrossAFloorSplitsItIntoSurfacesOnEitherSide() {
            // The top face sees a floor 8 m down, and along u = 15 and 16 the top of a wall 1 m down.
            uint[] coverage = Coverage((u, v) => u == 15 || u == 16 ? 25 : 200);

            int count = Label(coverage, out byte[] surfaces);

            Assert.That(count, Is.EqualTo(3));
            Assert.That(surfaces[At(0, 0)], Is.Not.EqualTo(surfaces[At(31, 0)]), "the floor on either side");
            Assert.That(surfaces[At(15, 9)], Is.EqualTo(surfaces[At(16, 20)]), "the wall's top is one surface");
            Assert.That(surfaces[At(0, 0)], Is.EqualTo(surfaces[At(14, 31)]), "the floor on one side is one surface");
        }

        [Test]
        public void ASlopeIsOneSurface() {
            // Rising one 4 cm step per 1 m cell along u and two along v: well within a slope of two cells per cell.
            uint[] coverage = Coverage((u, v) => 40 + u + 2 * v);

            Assert.That(Label(coverage, out _), Is.EqualTo(1));
        }

        [Test]
        public void ASpeckJoinsTheSurfaceAroundIt() {
            // One cell of a floor sees something 6 m above it: a speck, not a place of its own.
            uint[] coverage = Coverage((u, v) => u == 10 && v == 10 ? 50 : 200);

            int count = Label(coverage, out byte[] surfaces);

            Assert.That(count, Is.EqualTo(1));
            Assert.That(surfaces[At(10, 10)], Is.EqualTo(surfaces[At(0, 0)]));
        }

        [Test]
        public void EmptyCellsSeeNoSurface() {
            uint[] coverage = Coverage((u, v) => u < 8 ? BoxCoverage.Empty : 200);

            int count = Label(coverage, out byte[] surfaces);

            Assert.That(count, Is.EqualTo(1));
            Assert.That(surfaces[At(3, 3)], Is.EqualTo(FaceSurfaces.None));
            Assert.That(surfaces[At(20, 3)], Is.EqualTo(0));
        }

        [Test]
        public void APatchAcrossTwoSurfacesGetsATexelForEach() {
            // One patch per face. The top face's patch sees a ledge at the top over half its cells and a floor at the
            // bottom over the other half: two surfaces, two texels. Its other faces see one surface each.
            uint[] coverage = Coverage((u, v) => u < 16 ? 0 : (int)BoxCoverage.Deepest);
            var layout = new TexelLayout(new[] { Vector3Int.one }, new[] { true }, coverage, new[] { s_halfSize });

            int top = layout.FirstOutsideInFace(0, PlusY);
            int afterTop = layout.FirstOutsideInFace(0, PlusY + 1);
            Assert.That(afterTop - top, Is.EqualTo(2));
            Assert.That(layout.OutsideTexels(0), Is.EqualTo(7));
            Assert.That(layout.TexelCount, Is.EqualTo(7 + 6), "and one inside texel per face, as the box is open");
        }

        [Test]
        public void APatchThatSeesNothingKeepsATexelOnTheFace() {
            // The top face sees nothing over u < 16: its two patches there keep one texel each, gathered on the face, for
            // slivers of the mesh the coverage missed; the two that see the floor have one for it.
            uint[] coverage = Coverage((u, v) => u < 16 ? BoxCoverage.Empty : 200);
            var layout = new TexelLayout(new[] { new Vector3Int(2, 1, 2) }, new[] { true }, coverage, new[] { s_halfSize });

            Assert.That(layout.FirstOutsideInFace(0, PlusY + 1) - layout.FirstOutsideInFace(0, PlusY), Is.EqualTo(4));
        }

        [Test]
        public void AFaceOfOneSurfaceHasOneTexelPerPatchAsBefore() {
            var counts = new[] { new Vector3Int(4, 2, 3) };
            var layout = new TexelLayout(counts, new[] { false }, BoxCoverage.AllCovered(1), null);

            Assert.That(layout.TexelCount, Is.EqualTo(FaceTexels.CountInBox(counts[0])));
            for (int face = 0; face < GpuBox.FacesPerBox; face++) {
                Assert.That(layout.FirstOutsideInFace(0, face), Is.EqualTo(FaceTexels.FirstInFace(counts[0], face)), $"face {face}");
            }
        }

        [Test]
        public void EveryTexelNamesItsBoxAndKeepsItsSeedCell() {
            // Three boxes, the middle one open: each texel's second info word holds its box in its top 16 bits, above its
            // seed cell, which must come through unchanged.
            var counts = new[] { new Vector3Int(2, 1, 1), Vector3Int.one, new Vector3Int(1, 3, 2) };
            var open = new[] { false, true, false };
            TexelLayout.Box[] parts = TexelLayout.CreateBoxes(counts, open, BoxCoverage.AllCovered(3), null);
            var layout = new TexelLayout(parts);

            for (int box = 0; box < counts.Length; box++) {
                for (int i = 0; i < parts[box].Texels; i++) {
                    int texel = layout.FirstTexel(box) + i;
                    uint y = layout.TexelInfo[texel * 2 + 1];
                    Assert.That(y >> 16, Is.EqualTo((uint)box), $"box {box}, texel {i}");
                    Assert.That(y & 0xFFFFu, Is.EqualTo(parts[box].Info[i * 2 + 1]), $"box {box}, texel {i}: its seed cell");
                }
            }
        }

        [Test]
        public void EachCellBelongsToThePatchItsCentreLiesIn() {
            // Three patches over 32 cells end at 10.67 and 21.33 cells: cell 10's centre (10.5) lies in the first, cell
            // 21's (21.5) in the last. So 0-10, 11-20 and 21-31.
            Assert.That(FaceSurfaces.PatchOfCell(10, 3), Is.EqualTo(0));
            Assert.That(FaceSurfaces.PatchOfCell(11, 3), Is.EqualTo(1));
            Assert.That(FaceSurfaces.PatchOfCell(20, 3), Is.EqualTo(1));
            Assert.That(FaceSurfaces.PatchOfCell(21, 3), Is.EqualTo(2));
            Assert.That(FaceSurfaces.PatchOfCell(31, 3), Is.EqualTo(2));
            Assert.That(FaceSurfaces.FirstCellOfPatch(1, 3), Is.EqualTo(11));
            Assert.That(FaceSurfaces.FirstCellOfPatch(2, 3), Is.EqualTo(21));
            Assert.That(FaceSurfaces.FirstCellOfPatch(3, 3), Is.EqualTo(32));
        }

        /// <summary>A box's coverage with every face covered at its face, and the top face's depths from <paramref name="depth"/>.</summary>
        static uint[] Coverage(System.Func<int, int, int> depth) {
            uint[] coverage = BoxCoverage.AllCovered(1);
            for (int v = 0; v < Cells; v++) {
                for (int u = 0; u < Cells; u++) {
                    BoxCoverage.SetDepth(coverage, 0, PlusY, u, v, (byte)depth(u, v));
                }
            }
            return coverage;
        }

        static int Label(uint[] coverage, out byte[] surfaces) {
            surfaces = new byte[Cells * Cells];
            return FaceSurfaces.Label(coverage, 0, PlusY, s_halfSize, surfaces);
        }

        static int At(int u, int v) => v * Cells + u;
    }
}
