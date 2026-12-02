using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.SimpleGi.Tests {
    /// <summary>
    /// Coverage drawn from real meshes: which cells of a box's faces its mesh covers, seen along each axis.
    /// </summary>
    public class BoxCoverageTests {
        readonly List<Object> _created = new List<Object>();
        Material _draw;
        ComputeShader _pack;

        [SetUp]
        public void SetUp() {
            if (!SystemInfo.supportsComputeShaders) {
                Assert.Ignore("This platform has no compute shaders.");
            }
            _draw = new Material(Resources.Load<Shader>(BoxCoverage.DrawShaderResourcePath));
            _created.Add(_draw);
            _pack = Resources.Load<ComputeShader>(BoxCoverage.ComputeResourcePath);
        }

        [TearDown]
        public void TearDown() {
            foreach (Object created in _created) {
                Object.DestroyImmediate(created);
            }
            _created.Clear();
        }

        [Test]
        public void TwoCubesInOppositeCornersCoverOnlyTheirCornersSeenFromAbove() {
            // Unit cubes centred at (x 1.5, z -1.5) and (x -1.5, z 1.5), so the box spans -2..2 in x and z. From above
            // (the y axis) a face lies across z (u) then x (v): the first cube is at u cell 4, v cell 28.
            uint[] words = Capture(Combine(new Vector3(1.5f, 0.5f, -1.5f), new Vector3(-1.5f, 0.5f, 1.5f)), out GpuBox box);

            Assert.That(box.HalfSize.x, Is.EqualTo(2f).Within(1e-4f));
            Assert.That(Covered(words, face: 2, u: 4, v: 28), Is.True, "cube at x 1.5, z -1.5");
            Assert.That(Covered(words, face: 2, u: 28, v: 4), Is.True, "cube at x -1.5, z 1.5");
            Assert.That(Covered(words, face: 2, u: 4, v: 4), Is.False, "empty corner");
            Assert.That(Covered(words, face: 2, u: 28, v: 28), Is.False, "empty corner");
            Assert.That(Covered(words, face: 2, u: 16, v: 16), Is.False, "the middle");
            Assert.That(BoxCoverage.IsOpen(words, 0), Is.True);
        }

        [Test]
        public void ARingOfWallsIsOpenFromAboveAndClosedFromTheSides() {
            // Four 0.2 m walls round a 4 x 4 m square, 2 m high.
            uint[] words = Capture(Combine(
                new[] { new Vector3(1.9f, 1f, 0f), new Vector3(-1.9f, 1f, 0f), new Vector3(0f, 1f, 1.9f), new Vector3(0f, 1f, -1.9f) },
                new[] { new Vector3(0.2f, 2f, 4f), new Vector3(0.2f, 2f, 4f), new Vector3(4f, 2f, 0.2f), new Vector3(4f, 2f, 0.2f) }),
                out GpuBox _);

            Assert.That(Covered(words, face: 2, u: 16, v: 16), Is.False, "the courtyard, from above");
            Assert.That(Covered(words, face: 2, u: 0, v: 16), Is.True, "a wall, from above");
            for (int v = 0; v < BoxCoverage.Cells; v++) {
                for (int u = 0; u < BoxCoverage.Cells; u++) {
                    Assert.That(Covered(words, face: 0, u, v), Is.True, $"from the side, cell {u}, {v}");
                }
            }
        }

        [Test]
        public void ACourtyardIsSeenAsTheGroundFarBelowTheTopFace() {
            // Four 0.2 m walls, 2 m high, standing on a 0.2 m ground plate: the box is 2.2 m high (y -0.2..2). From
            // above, the walls' tops are at the face and the courtyard is the ground, 2 m down: 2 / 2.2 of the way.
            uint[] words = Capture(Combine(
                new[] {
                    new Vector3(1.9f, 1f, 0f), new Vector3(-1.9f, 1f, 0f), new Vector3(0f, 1f, 1.9f), new Vector3(0f, 1f, -1.9f),
                    new Vector3(0f, -0.1f, 0f),
                },
                new[] {
                    new Vector3(0.2f, 2f, 4f), new Vector3(0.2f, 2f, 4f), new Vector3(4f, 2f, 0.2f), new Vector3(4f, 2f, 0.2f),
                    new Vector3(4f, 0.2f, 4f),
                }),
                out GpuBox _);

            Assert.That(BoxCoverage.Depth(words, 0, 2, 16, 16) / (float)BoxCoverage.Deepest, Is.EqualTo(2f / 2.2f).Within(0.02f),
                "the courtyard, from above");
            Assert.That(BoxCoverage.Depth(words, 0, 2, 0, 16), Is.LessThanOrEqualTo(BoxCoverage.ClosedDepth), "a wall's top");
            Assert.That(BoxCoverage.Depth(words, 0, 3, 16, 16), Is.LessThanOrEqualTo(BoxCoverage.ClosedDepth), "the ground, from below");
            Assert.That(BoxCoverage.IsOpen(words, 0), Is.True);
        }

        [Test]
        public void ACubeCoversEveryCellAndIsClosed() {
            uint[] words = Capture(Combine(Vector3.zero), out GpuBox _);

            Assert.That(BoxCoverage.IsOpen(words, 0), Is.False);
        }

        [Test]
        public void CapturingWithoutWaitingGivesTheSameCoverage() {
            Mesh mesh = Combine(new Vector3(-1f, 0f, 0f), new Vector3(1f, 0f, 0f));
            uint[] waited = Capture(mesh, out GpuBox box);
            var renderer = ((GameObject)_created[_created.Count - 1]).GetComponent<Renderer>();

            uint[] later = null;
            BoxCoverage.CaptureLater(new[] { renderer }, new[] { mesh.subMeshCount }, new[] { box }, _draw, _pack, words => later = words);
            AsyncGPUReadback.WaitAllRequests();

            Assert.That(later, Is.EqualTo(waited));
        }

        uint[] Capture(Mesh mesh, out GpuBox box) {
            var go = new GameObject("Coverage test");
            _created.Add(go);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            Assert.That(BoxFit.TryFit(go.transform.localToWorldMatrix, mesh.bounds, 0.01f, out box), Is.True);
            return BoxCoverage.Capture(new Renderer[] { renderer }, new[] { mesh.subMeshCount }, new[] { box }, _draw, _pack);
        }

        Mesh Combine(params Vector3[] centres) {
            var sizes = new Vector3[centres.Length];
            for (int i = 0; i < sizes.Length; i++) {
                sizes[i] = Vector3.one;
            }
            return Combine(centres, sizes);
        }

        Mesh Combine(Vector3[] centres, Vector3[] sizes) {
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Mesh cubeMesh = cube.GetComponent<MeshFilter>().sharedMesh;
            Object.DestroyImmediate(cube);
            var parts = new CombineInstance[centres.Length];
            for (int i = 0; i < parts.Length; i++) {
                parts[i] = new CombineInstance { mesh = cubeMesh, transform = Matrix4x4.TRS(centres[i], Quaternion.identity, sizes[i]) };
            }
            var mesh = new Mesh();
            mesh.CombineMeshes(parts, true, true);
            _created.Add(mesh);
            return mesh;
        }

        static bool Covered(uint[] words, int face, int u, int v) =>
            BoxCoverage.Depth(words, 0, face, u, v) != BoxCoverage.Empty;
    }
}
