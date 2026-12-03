using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.DynamicTextures.Tests {
    public class SurfaceFitterTests {
        static readonly SurfacePattern s_bricks = new BrickGenerator().Pattern;
        static readonly SurfacePattern s_boards = new WoodGenerator().Pattern;

        class Fitted {
            public Vector3[] Positions;
            public Vector3[] Normals;
            public Vector2[] Uvs;
            public Vector4[] Tangents;
            public int Unfitted;
        }

        static Fitted Fit(Vector3[] positions, int[] triangles, SurfacePattern pattern, Matrix4x4 toMetres, Vector3 runAxis = default) {
            var result = new Fitted {
                Positions = positions, Uvs = new Vector2[positions.Length], Tangents = new Vector4[positions.Length],
            };
            result.Unfitted = SurfaceFitter.Fit(positions, new[] { new SurfaceFitter.Part { Triangles = triangles, Pattern = pattern } },
                toMetres, runAxis, result.Uvs, result.Tangents);
            return result;
        }

        static Fitted FitMesh(Mesh mesh, SurfacePattern pattern, Vector3 scale) {
            Fitted result = Fit(mesh.vertices, mesh.triangles, pattern, Matrix4x4.Scale(scale));
            result.Normals = mesh.normals;
            return result;
        }

        // A wall facing -Z, as Unity's quad does.
        static Fitted Wall(float width, float height, SurfacePattern pattern) => Fit(new[] {
            new Vector3(0f, 0f, 0f), new Vector3(width, 0f, 0f), new Vector3(0f, height, 0f), new Vector3(width, height, 0f),
        }, new[] { 0, 2, 1, 2, 3, 1 }, pattern, Matrix4x4.identity);

        static float Repeat(float value, float length) => Mathf.Repeat(value + length / 2f, length) - length / 2f;

        [Test]
        public void ALongWallStartsAndEndsWithAWholeOrHalfBrick() {
            for (float width = 1.41f; width < 12f; width += 0.0137f) {
                Fitted wall = Wall(width, 2.4f, s_bricks);
                float left = wall.Uvs[0].x * s_bricks.TileSize.x, right = wall.Uvs[1].x * s_bricks.TileSize.x;
                float step = s_bricks.Step.x, half = s_bricks.Gap / 2f;
                Assert.AreEqual(0f, Repeat(left - half, step), 0.0005f, $"start of a {width} m wall");
                Assert.AreEqual(0f, Repeat(right + half, step), 0.0005f, $"end of a {width} m wall");
                Assert.AreEqual(1f, width / (right - left), s_bricks.MaxStretch.x + 0.0001f, $"stretch of a {width} m wall");
            }
        }

        [Test]
        public void AShortWallGetsEqualCutsAtBothEnds() {
            const float Width = 0.40f;
            Fitted wall = Wall(Width, 1f, s_bricks);
            float left = wall.Uvs[0].x * s_bricks.TileSize.x, right = wall.Uvs[1].x * s_bricks.TileSize.x;
            Assert.AreEqual(Width, right - left, 0.0005f, "true size");
            float step = s_bricks.Step.x;
            float cutAtStart = Mathf.Repeat(-left, step), cutAtEnd = Mathf.Repeat(right, step);
            Assert.AreEqual(cutAtStart, cutAtEnd, 0.0005f);
        }

        [Test]
        public void CoursesStartAtTheBottom() {
            Fitted wall = Wall(2f, 2.37f, s_bricks);
            float bottom = wall.Uvs[0].y * s_bricks.TileSize.y;
            Assert.AreEqual(0f, Repeat(bottom - s_bricks.Gap / 2f, s_bricks.Period.y), 0.0005f);
        }

        [Test]
        public void AScaledCubeShowsTrueSizesOnEveryFace() {
            Mesh cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            var scale = new Vector3(3f, 1.5f, 2f);
            Fitted fitted = FitMesh(cube, s_bricks, scale);
            Assert.AreEqual(0, fitted.Unfitted);
            int[] triangles = cube.triangles;
            for (int t = 0; t < triangles.Length; t += 3) {
                for (int e = 0; e < 3; e++) {
                    int a = triangles[t + e], b = triangles[t + (e + 1) % 3];
                    float metres = Vector3.Scale(fitted.Positions[a] - fitted.Positions[b], scale).magnitude;
                    float pattern = Vector2.Scale(fitted.Uvs[a] - fitted.Uvs[b], s_bricks.TileSize).magnitude;
                    Assert.AreEqual(metres, pattern, metres * 0.045f);
                }
            }
        }

        [TestCase(1f, 1f, 1f)]
        [TestCase(-2f, 1f, 3f)]
        public void TheTangentFrameFollowsTheUvs(float x, float y, float z) {
            Mesh cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            Matrix4x4 toMetres = Matrix4x4.TRS(Vector3.zero, Quaternion.Euler(0f, 30f, 0f), new Vector3(x, y, z));
            Fitted fitted = Fit(cube.vertices, cube.triangles, s_bricks, toMetres);
            int[] triangles = cube.triangles;
            for (int t = 0; t < triangles.Length; t += 3) {
                int i = triangles[t], j = triangles[t + 1], k = triangles[t + 2];
                Vector3 e1 = toMetres.MultiplyVector(fitted.Positions[j] - fitted.Positions[i]);
                Vector3 e2 = toMetres.MultiplyVector(fitted.Positions[k] - fitted.Positions[i]);
                Vector2 d1 = fitted.Uvs[j] - fitted.Uvs[i], d2 = fitted.Uvs[k] - fitted.Uvs[i];
                float r = 1f / (d1.x * d2.y - d2.x * d1.y);
                Vector3 dpdu = ((e1 * d2.y - e2 * d1.y) * r).normalized;
                Vector3 dpdv = ((e2 * d1.x - e1 * d2.x) * r).normalized;
                Vector4 tangent = fitted.Tangents[i];
                Vector3 tangentWs = toMetres.MultiplyVector(tangent).normalized;
                Vector3 normalWs = toMetres.inverse.transpose.MultiplyVector(cube.normals[i]).normalized;
                Vector3 bitangent = Vector3.Cross(normalWs, tangentWs) * (tangent.w * Mathf.Sign(toMetres.determinant));
                Assert.Greater(Vector3.Dot(tangentWs, dpdu), 0.999f);
                Assert.Greater(Vector3.Dot(bitangent, dpdv), 0.999f);
                // Not mirrored as seen from outside: V is 90 degrees anticlockwise from U, as on Unity's quad.
                Assert.Greater(Vector3.Dot(Vector3.Cross(normalWs, dpdv), dpdu), 0.999f);
                if (Mathf.Abs(normalWs.y) < 0.5f) {
                    Assert.Greater(dpdv.y, 0.999f, "courses are level and the right way up");
                }
            }
        }

        [Test]
        public void BoardsRunAlongTheLongestSide() {
            Fitted wide = Wall(4f, 1f, s_boards);
            Assert.AreEqual(4f, Mathf.Abs(wide.Uvs[1].y - wide.Uvs[0].y) * s_boards.TileSize.y, 0.001f);
            Fitted tall = Wall(1f, 4f, s_boards);
            Assert.AreEqual(4f, Mathf.Abs(tall.Uvs[2].y - tall.Uvs[0].y) * s_boards.TileSize.y, 0.001f);
        }

        [Test]
        public void ARunAxisTurnsTheBoards() {
            var corners = new[] { new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 1f), new Vector3(4f, 0f, 0f), new Vector3(4f, 0f, 1f) };
            Fitted floor = Fit(corners, new[] { 0, 1, 2, 1, 3, 2 }, s_boards, Matrix4x4.identity, Vector3.forward);
            Assert.AreEqual(1f, Mathf.Abs(floor.Uvs[1].y - floor.Uvs[0].y) * s_boards.TileSize.y, 0.001f);
        }

        [Test]
        public void FacesThatShareVerticesAreCountedAndLeft() {
            // Two walls at a right angle, welded along their edge.
            var corners = new[] {
                new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f), new Vector3(1f, 1f, 0f),
                new Vector3(1f, 0f, 1f), new Vector3(1f, 1f, 1f),
            };
            Fitted fitted = Fit(corners, new[] { 0, 2, 1, 2, 3, 1, 1, 3, 4, 3, 5, 4 }, s_bricks, Matrix4x4.identity);
            Assert.AreEqual(2, fitted.Unfitted);
            Assert.AreEqual(Vector2.zero, fitted.Uvs[0]);
        }

        [Test]
        public void TwoQuadsInOnePlaneThatTouchAreOneFace() {
            var corners = new List<Vector3> {
                new Vector3(0f, 0f), new Vector3(1f, 0f), new Vector3(0f, 1f), new Vector3(1f, 1f),
                new Vector3(1f, 0f), new Vector3(2f, 0f), new Vector3(1f, 1f), new Vector3(2f, 1f),
            };
            Fitted fitted = Fit(corners.ToArray(), new[] { 0, 2, 1, 2, 3, 1, 4, 6, 5, 6, 7, 5 }, s_bricks, Matrix4x4.identity);
            Assert.AreEqual(fitted.Uvs[1].x, fitted.Uvs[4].x, 0.0001f);
        }
    }
}
