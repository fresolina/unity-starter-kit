using System.Collections.Generic;
using System.Linq;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>How the bake lays a mesh's UV charts out in the light texture, and what its pixels without a texel show.</summary>
    public class TexelLinkedGiChartTests {
        // Off the world's origin, as other tests.
        static readonly Vector3 s_centre = new Vector3(40f, 0f, -20f);
        TestScene _scene;
        Material _grey;

        [SetUp]
        public void SetUp() {
            _scene = new TestScene();
            _grey = _scene.Material(0.5f);
        }

        [TearDown]
        public void TearDown() => _scene.Dispose();

        // Level squares facing up, each a corner, its size along x and z, in one mesh whose UV1 puts them side by side without a gap.
        GameObject Panels(params (Vector3 corner, Vector2 size)[] panels) {
            GameObject go = _scene.Slab(s_centre, Vector3.one, _grey);
            Mesh mesh = go.GetComponent<MeshFilter>().sharedMesh;
            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            for (int i = 0; i < panels.Length; i++) {
                (Vector3 corner, Vector2 size) = panels[i];
                int first = vertices.Count;
                vertices.AddRange(new[] { corner, corner + new Vector3(0f, 0f, size.y), corner + new Vector3(size.x, 0f, size.y), corner + new Vector3(size.x, 0f, 0f) });
                float from = (float)i / panels.Length, to = (i + 1f) / panels.Length;
                uvs.AddRange(new[] { new Vector2(from, 0f), new Vector2(from, 1f), new Vector2(to, 1f), new Vector2(to, 0f) });
                triangles.AddRange(new[] { first, first + 1, first + 2, first, first + 2, first + 3 });
            }
            mesh.Clear();
            mesh.SetVertices(vertices);
            mesh.SetNormals(Enumerable.Repeat(Vector3.up, vertices.Count).ToArray());
            mesh.SetUVs(1, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return go;
        }

        static (int x, int y) Pixel(uint pixel) => ((int)(pixel & 0xFFFFu), (int)(pixel >> 16));

        static IEnumerable<(uint pixel, int texel, bool filled)> Padding(TexelLinkedGiData data) {
            for (int p = 0; p < data.PaddingCount; p++) {
                yield return (data.Padding[p * 2], (int)data.Padding[p * 2 + 1], p >= data.PaddingCount - data.UnlitCount);
            }
        }

        [Test]
        public void TwoFacesCloseInUv1ShareNoTexel() {
            Panels((new Vector3(-3f, 0f, 0f), new Vector2(1f, 1f)), (new Vector3(2f, 1f, 0f), new Vector2(1f, 1f)));
            _scene.MakeVolume(s_centre, Vector3.one * 10f);
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;

            Assert.That(data.TexelCount, Is.EqualTo(32), "a metre each way is four texels");
            bool First(int texel) => data.TexelPositions[texel].x < s_centre.x;
            for (int t = 0; t < data.TexelCount; t++) {
                Vector3 at = (Vector3)data.TexelPositions[t] - s_centre;
                Assert.That(at.y, Is.EqualTo(First(t) ? 0f : 1f).Within(1e-3f), "on one face, not between them");
                Assert.That(data.TexelPositions[t].w, Is.EqualTo(0.0625f).Within(1e-4f));
            }
            // Nor does any pixel that one of them reads, half a pixel past its edge, show the other.
            var shown = Enumerable.Range(0, data.TexelCount).ToDictionary(t => Pixel(data.TexelPixels[t]), t => t);
            foreach ((uint pixel, int texel, _) in Padding(data)) {
                shown.Add(Pixel(pixel), texel);
            }
            for (int t = 0; t < data.TexelCount; t++) {
                (int x, int y) = Pixel(data.TexelPixels[t]);
                for (int dy = -1; dy <= 1; dy++) {
                    for (int dx = -1; dx <= 1; dx++) {
                        Assert.That(First(shown[(x + dx, y + dy)]), Is.EqualTo(First(t)));
                    }
                }
            }
        }

        [Test]
        public void AStretchedCubeHasSquareTexels() {
            GameObject go = _scene.Slab(s_centre, Vector3.one, _grey);
            go.GetComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            go.transform.localScale = new Vector3(2f, 0.25f, 0.5f);
            _scene.MakeVolume(s_centre, Vector3.one * 10f);
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            // 8 x 2 above, 8 x 1 before and behind, 2 x 1 at the ends; below, where nobody can see it, one.
            Assert.That(data.TexelCount, Is.EqualTo(16 + 2 * (8 + 2) + 1));
            Assert.That(data.TexelPositions.Select(p => p.w).OrderBy(area => area).Take(36), Is.All.EqualTo(0.0625f).Within(1e-4f));
        }

        // A panel under a roof, and one in the open under a block that leaves a strip of 2 cm bare along one side: too little for any of
        // its texels' sample points. Beside the strip runs the ground.
        TexelLinkedGiBaker.Result HiddenPanel() {
            Panels((new Vector3(-3f, 0.01f, -0.5f), new Vector2(1f, 1f)), (new Vector3(2f, 0.01f, -0.5f), new Vector2(0.25f, 1f)));
            _scene.Slab(s_centre + new Vector3(2.115f, 0.26f, 0f), new Vector3(0.23f, 0.502f, 1.1f), _grey);
            _scene.Slab(s_centre + new Vector3(3.25f, -0.04f, 0f), new Vector3(2f, 0.1f, 2f), _grey);
            _scene.Slab(s_centre + new Vector3(-2.5f, 1f, 0f), new Vector3(3f, 0.1f, 3f), _grey);
            _scene.MakeVolume(s_centre, Vector3.one * 10f);
            return TexelLinkedGiBaker.Compute(_scene.Volume);
        }

        [Test]
        public void AFaceWithoutATexelShowsTheNearestInTheWorld() {
            TexelLinkedGiData data = HiddenPanel().Data;
            int panel = Enumerable.Range(0, data.TexelCount).Count(t => data.TexelNormals[t].y > 0.9f && data.TexelPositions[t].y - s_centre.y is > 0.005f and < 0.015f
                && data.TexelPositions[t].x - s_centre.x is > 2f and < 2.25f);
            Assert.That(panel, Is.Zero, "every texel of the panel under the block is buried");
            (uint pixel, int texel, bool filled)[] filled = Padding(data).Where(p => p.filled).ToArray();
            // The panel's four, and the block's underside besides, which lies on it.
            Assert.That(filled.Length, Is.GreaterThanOrEqualTo(4));
            foreach ((_, int texel, _) in filled) {
                Assert.That(data.TexelPositions[texel].x - s_centre.x, Is.GreaterThan(1f), "of what stands there, not of the panel beside it in UV1");
            }
        }

        [Test]
        public void LightOnAFaceWithoutATexelGoesToNoOther() {
            TexelLinkedGiBaker.Result result = HiddenPanel();
            var compute = Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath);
            using var runtime = new TexelLinkedGiRuntime(compute, result.Data);
            using var commands = new CommandBuffer();
            runtime.AddLight(TexelLinkedGiLights.Source.Directional(Vector3.down, Color.white));
            runtime.Record(commands);
            Graphics.ExecuteCommandBuffer(commands);
            Vector3[] direct = runtime.ReadDirect();
            for (int t = 0; t < result.Data.TexelCount; t++) {
                Vector3 at = (Vector3)result.Data.TexelPositions[t] - s_centre;
                if (at.x < -1.9f && at.x > -3.1f && Mathf.Abs(at.z) < 0.6f && at.y < 0.5f) {
                    Assert.That(direct[t].x, Is.Zero, "under the roof");
                }
                Assert.That(direct[t].x, Is.LessThan(1.6f), "no more than the sun, but for the coarse view it is drawn in");
            }
        }

        [Test]
        public void LightRunsOnAcrossASeam() {
            // A floor in two pieces, and a third beside it, 10 cm higher.
            _scene.Slab(s_centre + new Vector3(-1f, 0f, 0f), new Vector3(2f, 0.1f, 2f), _grey);
            _scene.Slab(s_centre + new Vector3(1f, 0f, 0f), new Vector3(2f, 0.1f, 2f), _grey);
            _scene.Slab(s_centre + new Vector3(3f, 0.1f, 0f), new Vector3(2f, 0.1f, 2f), _grey);
            _scene.MakeVolume(s_centre, Vector3.one * 10f);
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            var own = Enumerable.Range(0, data.TexelCount).ToDictionary(t => Pixel(data.TexelPixels[t]), t => t);
            int across = 0;
            foreach ((uint pixel, int texel, bool filled) in Padding(data).Where(p => !p.filled)) {
                (int x, int y) = Pixel(pixel);
                foreach ((int dx, int dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }) {
                    if (!own.TryGetValue((x + dx, y + dy), out int beside)) {
                        continue;
                    }
                    Vector3 from = (Vector3)data.TexelPositions[beside] - s_centre, to = (Vector3)data.TexelPositions[texel] - s_centre;
                    bool top = data.TexelNormals[beside].y > 0.9f;
                    if (top && Mathf.Abs(from.x) < 0.25f) {
                        // The texel on the other side of the seam, in the same row.
                        if (from.x * to.x < 0f) {
                            Assert.That(to.z, Is.EqualTo(from.z).Within(0.01f));
                            across++;
                        }
                    } else if (top && from.x is > 1.75f and < 2.25f) {
                        Assert.That((to.x - 2f) * (from.x - 2f), Is.GreaterThan(0f), "not up or down the step");
                    }
                }
            }
            Assert.That(across, Is.GreaterThanOrEqualTo(16), "eight rows, from both sides");
        }

        [Test]
        public void TheStreamsAreOnlyThereWhileRendering() {
            MeshRenderer renderer = Panels((new Vector3(-1f, 0f, 0f), new Vector2(1f, 1f)), (new Vector3(1f, 0f, 0f), new Vector2(1f, 1f))).GetComponent<MeshRenderer>();
            TexelLinkedGiVolume volume = _scene.MakeVolume(s_centre, Vector3.one * 10f);
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(volume);
            TexelLinkedGiStreams streams = new TexelLinkedGiStreams(result.Receivers, result.Data);
            var target = new RenderTexture(16, 16, 24);
            var view = new GameObject("View");
            Mesh during = null;
            void Look(ScriptableRenderContext context, Camera camera) => during = renderer.additionalVertexStreams;
            RenderPipelineManager.beginCameraRendering += Look;
            try {
                Assert.That(renderer.GetShaderUserValue(), Is.EqualTo(1u));
                Assert.That(renderer.additionalVertexStreams == null);
                var camera = view.AddComponent<Camera>();
                camera.targetTexture = target;
                camera.Render();
                Assert.That(during != null);
                Assert.That(during.vertexCount, Is.EqualTo(renderer.GetComponent<MeshFilter>().sharedMesh.vertexCount));
                Assert.That(renderer.additionalVertexStreams == null, "so that the scene is not saved with them");
                streams.Release();
                streams = null;
                during = null;
                camera.Render();
                Assert.That(during == null);
                Assert.That(renderer.GetShaderUserValue(), Is.Zero);
            } finally {
                RenderPipelineManager.beginCameraRendering -= Look;
                streams?.Release();
                Object.DestroyImmediate(view);
                Object.DestroyImmediate(target);
            }
        }
    }
}
