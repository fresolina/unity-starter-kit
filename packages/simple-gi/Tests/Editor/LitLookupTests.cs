using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Acurati.SimpleGi.Tests {
    /// <summary>
    /// The lookup Simple GI/Lit makes per pixel: the renderer's own box, named by its shader user value, and its faces
    /// blended by the normal. Every face holds its own index (box * 6 + face) as its light, so every answer is exact.
    /// </summary>
    public class LitLookupTests {
        const string ComputePath = "Packages/com.acurati.simple-gi/Tests/Editor/SimpleGiSampleTest.compute";
        const int Floor = 0;
        const int Crate = 1;
        const int Turned = 2;
        const int PlusX = 0;
        const int MinusX = 1;
        const int PlusY = 2;
        const int MinusY = 3;
        const int PlusZ = 4;
        const int NoBox = -1;

        ComputeShader _compute;
        FaceCache _cache;

        [SetUp]
        public void SetUp() {
            if (!SystemInfo.supportsComputeShaders) {
                Assert.Ignore("This platform has no compute shaders.");
            }
            _compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ComputePath);
            Assert.That(_compute, Is.Not.Null, "the test compute shader is missing");

            // A floor, a crate on it, and a box turned 90 degrees about y (its +X axis points along world -Z).
            var boxes = new[] {
                Box(new Vector3(0f, -0.5f, 0f), Vector3.right, Vector3.forward, new Vector3(20f, 0.5f, 20f)),
                Box(new Vector3(0f, 0.5f, 0f), Vector3.right, Vector3.forward, Vector3.one * 0.5f),
                Box(new Vector3(5f, 0.5f, 0f), Vector3.back, Vector3.right, Vector3.one * 0.5f),
            };
            _cache = new FaceCache(Resources.Load<ComputeShader>(FaceCache.ComputeResourcePath), boxes.Length);
            _cache.SetBoxes(boxes, 0, boxes.Length);
            var faces = new PackedHalf4[boxes.Length * GpuBox.FacesPerBox];
            for (int i = 0; i < faces.Length; i++) {
                faces[i] = PackedHalf4.From(new Vector4(i, i, i, 0f));
            }
            _cache.FaceBuffer.SetData(faces);
        }

        [TearDown]
        public void TearDown() {
            _cache?.Dispose();
            _cache = null;
        }

        [Test]
        public void ARendererReadsItsOwnBoxsFaceFacingTheNormal() {
            Vector4 result = Sample(RendererValue(Crate), Vector3.up);

            Assert.That(result.w, Is.EqualTo(Crate));
            Assert.That(result.x, Is.EqualTo(Face(Crate, PlusY)).Within(1e-3f));
        }

        [Test]
        public void ANormalBetweenTwoFacesBlendsThemByTheSquaredComponents() {
            Vector4 result = Sample(RendererValue(Crate), new Vector3(1f, 1f, 0f).normalized);

            Assert.That(result.x, Is.EqualTo(0.5f * Face(Crate, PlusX) + 0.5f * Face(Crate, PlusY)).Within(1e-2f));
        }

        [Test]
        public void AFaceWithASmallShareIsLeftOutAndTheOthersMakeUpForIt() {
            // Each squared component less 0.1, scaled to sum to 1. 0.6 and 0.8 square to 0.36 and 0.64: 0.26 and 0.54
            // over 0.8. A normal 0.3 off an axis squares to 0.09 there, under 0.1: only the other face is read.
            Vector4 between = Sample(RendererValue(Crate), new Vector3(0.6f, 0.8f, 0f));
            Vector4 nearlyUp = Sample(RendererValue(Crate), new Vector3(0.3f, 0f, 0.954f).normalized);

            Assert.That(between.x, Is.EqualTo((0.26f * Face(Crate, PlusX) + 0.54f * Face(Crate, PlusY)) / 0.8f).Within(1e-2f));
            Assert.That(nearlyUp.x, Is.EqualTo(Face(Crate, PlusZ)).Within(1e-3f));
        }

        [Test]
        public void ATurnedBoxIsReadInItsOwnAxes() {
            // World -Z is the turned box's +X, and world +X its +Z.
            Assert.That(Sample(RendererValue(Turned), Vector3.back).x, Is.EqualTo(Face(Turned, PlusX)).Within(1e-3f));
            Assert.That(Sample(RendererValue(Turned), Vector3.forward).x, Is.EqualTo(Face(Turned, MinusX)).Within(1e-3f));
            Assert.That(Sample(RendererValue(Turned), Vector3.right).x, Is.EqualTo(Face(Turned, PlusZ)).Within(1e-3f));
        }

        [Test]
        public void TexelsAreBlendedBilinearlyAcrossAFace() {
            // A 4 x 2 x 4 m box in 1 m texels. Its top face lies across z (u) and x (v); each top texel holds
            // u + 10 v as its light, so the light at a point is the point's texel coordinates, clamped to the outer
            // texel centres.
            GpuBox box = Box(new Vector3(0f, 1f, 0f), Vector3.right, Vector3.forward, new Vector3(2f, 1f, 2f));
            var counts = new[] { new Vector3Int(4, 2, 4) };
            using var cache = new FaceCache(Resources.Load<ComputeShader>(FaceCache.ComputeResourcePath), counts);
            cache.SetBoxes(new[] { box }, 0, 1);
            var texels = new PackedHalf4[cache.TexelCount];
            int top = cache.FirstTexel(0, PlusY);
            for (int v = 0; v < 4; v++) {
                for (int u = 0; u < 4; u++) {
                    texels[top + u + v * 4] = PackedHalf4.From(new Vector4(u + 10f * v, 0f, 0f, 0f));
                }
            }
            cache.FaceBuffer.SetData(texels);

            // Texel centres are at -1.5, -0.5, 0.5 and 1.5 m along each axis.
            Assert.That(Sample(RendererValue(0), Vector3.up, new Vector3(-1.5f, 2f, -1.5f), cache).x, Is.EqualTo(0f).Within(1e-3f));
            Assert.That(Sample(RendererValue(0), Vector3.up, new Vector3(1.5f, 2f, 0.5f), cache).x, Is.EqualTo(32f).Within(1e-2f));
            Assert.That(Sample(RendererValue(0), Vector3.up, new Vector3(0f, 2f, 0f), cache).x, Is.EqualTo(16.5f).Within(1e-2f));
            Assert.That(Sample(RendererValue(0), Vector3.up, new Vector3(-1f, 2f, 1.25f), cache).x, Is.EqualTo(7.75f).Within(1e-2f));
            Assert.That(Sample(RendererValue(0), Vector3.up, new Vector3(-2f, 2f, -2f), cache).x, Is.EqualTo(0f).Within(1e-3f), "clamped at the edge");
        }

        [Test]
        public void ASurfaceFacingIntoAnOpenBoxReadsTheInsideOfTheFaceBehindIt() {
            // A 4 m box with one texel per face, its mesh two walls at x = 1.5 and -1.5 (so each x face sees a surface
            // 0.5 m in). Outside texels hold their face index, inside ones 100 more. A point on the +x wall facing -x
            // (into the box) is hidden from the -x face by the other wall: when the box is open it reads the inside of
            // the +x face, behind it. Facing +x, it is the surface the +x face sees: the outside of the +x face.
            // A closed box is solid: the outside of the face the normal points at, as before.
            GpuBox box = Box(Vector3.zero, Vector3.right, Vector3.forward, Vector3.one * 2f);
            foreach (bool open in new[] { true, false }) {
                using FaceCache cache = OneTexelBox(box, open, WallsAt(0.5f / 4f), out _);

                float facingIn = Sample(RendererValue(0), Vector3.left, new Vector3(1.5f, 0f, 0f), cache).x;
                float facingOut = Sample(RendererValue(0), Vector3.right, new Vector3(1.5f, 0f, 0f), cache).x;

                Assert.That(facingIn, Is.EqualTo(open ? 100 + PlusX : MinusX).Within(1e-2f), $"open {open}, facing in");
                Assert.That(facingOut, Is.EqualTo(PlusX).Within(1e-2f), $"open {open}, facing out");
            }
        }

        [Test]
        public void AFlatMeshOnItsBoxsMiddleReadsTheOutsideFromBothSides() {
            // A flat floor: its 4 cm box is open, and the floor lies on the box's middle plane, so the y faces see it
            // half way down. A point a hair below the middle, facing up, is still the surface the top face sees: it
            // reads the outside of the top face, not the inside of the bottom face (which went dark in Sponza).
            GpuBox floor = Box(Vector3.zero, Vector3.right, Vector3.forward, new Vector3(2f, 0.02f, 2f));
            using FaceCache cache = OneTexelBox(floor, true, FloorAtMiddle, out _);

            Assert.That(Sample(RendererValue(0), Vector3.up, new Vector3(0.3f, -1e-5f, 0.2f), cache).x, Is.EqualTo(PlusY).Within(1e-2f));
            Assert.That(Sample(RendererValue(0), Vector3.down, new Vector3(0.3f, 1e-5f, 0.2f), cache).x, Is.EqualTo(MinusY).Within(1e-2f));
        }

        [Test]
        public void APointReadsOnlyItsOwnSurfacesTexelsBesideAStep() {
            // A 4 m open box in 2 m patches. Its top face sees a ledge at the top over z < 0 and a floor at the bottom over
            // z >= 0: two surfaces, each filling its own column of patches. The ledge's texels hold 1, the floor's 5.
            // A point on the floor 0.2 m from the step is 0.6 of the way from the ledge's patch centre to the floor's:
            // blended it would read 3.4, but it reads only its own surface's light.
            GpuBox box = Box(Vector3.zero, Vector3.right, Vector3.forward, Vector3.one * 2f);
            uint[] coverage = BoxCoverage.AllCovered(1);
            for (int v = 0; v < BoxCoverage.Cells; v++) {
                for (int u = 0; u < BoxCoverage.Cells; u++) {
                    BoxCoverage.SetDepth(coverage, 0, PlusY, u, v, u < BoxCoverage.Cells / 2 ? (byte)0 : BoxCoverage.Deepest);
                }
            }
            using var cache = new FaceCache(Resources.Load<ComputeShader>(FaceCache.ComputeResourcePath),
                new[] { new Vector3Int(2, 2, 2) }, new[] { true }, coverage, new[] { (Vector3)box.HalfSize });
            cache.SetBoxes(new[] { box }, 0, 1);
            Assert.That(cache.OutsideTexelsInFace(0, PlusY), Is.EqualTo(4), "one surface in each of the top face's patches");
            var texels = new PackedHalf4[cache.TexelCount];
            int top = cache.FirstTexel(0, PlusY);
            for (int v = 0; v < 2; v++) {
                for (int u = 0; u < 2; u++) {
                    // The top face lies across z (u) and x (v), so u = 0 is the ledge.
                    texels[top + u + v * 2] = PackedHalf4.From(Vector4.one * (u == 0 ? 1f : 5f));
                }
            }
            cache.FaceBuffer.SetData(texels);

            Assert.That(Sample(RendererValue(0), Vector3.up, new Vector3(0f, -1.99f, 0.2f), cache).x, Is.EqualTo(5f).Within(1e-2f), "floor");
            Assert.That(Sample(RendererValue(0), Vector3.up, new Vector3(0f, 2f, -0.2f), cache).x, Is.EqualTo(1f).Within(1e-2f), "ledge");
        }

        [Test]
        public void AMeshPointWhereTheFaceSeesNothingReadsTheLightOnTheFace() {
            // A 4 m open box in 2 m patches whose top face's coverage missed its mesh altogether (a sliver thinner than a
            // capture pixel). Each patch keeps a texel gathered on the face, holding u + 10 v; a point of the mesh under the
            // middle of the face reads them as before surfaces: blended, here their mean.
            GpuBox box = Box(Vector3.zero, Vector3.right, Vector3.forward, Vector3.one * 2f);
            uint[] coverage = BoxCoverage.AllCovered(1);
            for (int v = 0; v < BoxCoverage.Cells; v++) {
                for (int u = 0; u < BoxCoverage.Cells; u++) {
                    BoxCoverage.SetDepth(coverage, 0, PlusY, u, v, BoxCoverage.Empty);
                }
            }
            using var cache = new FaceCache(Resources.Load<ComputeShader>(FaceCache.ComputeResourcePath),
                new[] { new Vector3Int(2, 2, 2) }, new[] { true }, coverage, new[] { (Vector3)box.HalfSize });
            cache.SetBoxes(new[] { box }, 0, 1);
            var texels = new PackedHalf4[cache.TexelCount];
            int top = cache.FirstTexel(0, PlusY);
            for (int v = 0; v < 2; v++) {
                for (int u = 0; u < 2; u++) {
                    texels[top + u + v * 2] = PackedHalf4.From(Vector4.one * (u + 10f * v));
                }
            }
            cache.FaceBuffer.SetData(texels);

            Assert.That(Sample(RendererValue(0), Vector3.up, new Vector3(0f, 1.9f, 0f), cache).x, Is.EqualTo(5.5f).Within(1e-2f));
        }

        /// <summary>
        /// A cache of one box with one texel per face: outside texels hold their face index, inside ones 100 more, and
        /// the coverage comes from <paramref name="depthOfFace"/> (a face's surface depth as a fraction of the box).
        /// </summary>
        static FaceCache OneTexelBox(GpuBox box, bool open, System.Func<int, float> depthOfFace, out uint[] coverage) {
            coverage = BoxCoverage.AllCovered(1);
            for (int face = 0; face < GpuBox.FacesPerBox; face++) {
                var depth = (byte)Mathf.RoundToInt(depthOfFace(face) * BoxCoverage.Deepest);
                for (int v = 0; v < BoxCoverage.Cells; v++) {
                    for (int u = 0; u < BoxCoverage.Cells; u++) {
                        BoxCoverage.SetDepth(coverage, 0, face, u, v, depth);
                    }
                }
            }
            var cache = new FaceCache(Resources.Load<ComputeShader>(FaceCache.ComputeResourcePath), new[] { Vector3Int.one },
                new[] { open }, coverage, new[] { (Vector3)box.HalfSize });
            cache.SetBoxes(new[] { box }, 0, 1);
            var texels = new PackedHalf4[cache.TexelCount];
            for (int face = 0; face < GpuBox.FacesPerBox; face++) {
                texels[cache.FirstTexel(0, face)] = PackedHalf4.From(Vector4.one * face);
                if (open) {
                    texels[cache.FirstTexel(0, face, inside: true)] = PackedHalf4.From(Vector4.one * (100 + face));
                }
            }
            cache.FaceBuffer.SetData(texels);
            return cache;
        }

        /// <summary>Two walls across x, <paramref name="fraction"/> of the box in from each x face; the other faces see them at once.</summary>
        static System.Func<int, float> WallsAt(float fraction) => face => face / 2 == 0 ? fraction : 0f;

        /// <summary>A flat mesh on the box's middle y plane: the y faces see it half way down.</summary>
        static float FloorAtMiddle(int face) => face / 2 == 1 ? 0.5f : 0f;

        [Test]
        public void ARendererWithoutABoxGetsNone() {
            // 0 is a renderer Simple GI does not cover; a value past the last box is left over from a larger scene.
            Assert.That(Sample(0u, Vector3.up).w, Is.EqualTo(NoBox));
            Assert.That(Sample(RendererValue(Turned) + 1u, Vector3.up).w, Is.EqualTo(NoBox));
            Assert.That(Sample(RendererValue(Floor), Vector3.up).w, Is.EqualTo(Floor));
        }

        Vector4 Sample(uint rendererValue, Vector3 normal, Vector3 position = default, FaceCache cache = null) {
            cache ??= _cache;
            int kernel = _compute.FindKernel("CSSampleTest");
            var points = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, 16);
            var results = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16);
            try {
                points.SetData(new[] { (Vector4)position, new Vector4(normal.x, normal.y, normal.z, rendererValue) });
                cache.SetLookupBuffers(_compute, kernel);
                _compute.SetBuffer(kernel, "_SgTestPoints", points);
                _compute.SetBuffer(kernel, "_SgTestResults", results);
                _compute.SetInt("_SgTestPointCount", 1);
                _compute.Dispatch(kernel, 1, 1, 1);
                var data = new Vector4[1];
                results.GetData(data);
                return data[0];
            } finally {
                points.Release();
                results.Release();
            }
        }

        /// <summary>The shader user value SceneBoxes gives the renderer of this box.</summary>
        static uint RendererValue(int box) => (uint)box + 1u;

        static float Face(int box, int face) => box * GpuBox.FacesPerBox + face;

        static GpuBox Box(Vector3 center, Vector3 xAxis, Vector3 zAxis, Vector3 halfSize) =>
            GpuBox.FromAxes(center, xAxis, Vector3.up, zAxis, halfSize);
    }
}
