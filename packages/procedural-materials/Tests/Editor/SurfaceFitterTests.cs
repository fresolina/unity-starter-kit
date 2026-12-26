using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.ProceduralMaterials.Tests {
    public class SurfaceFitterTests {
        [Test]
        public void EditorFitIsReusedOnlyForMatchingInputs() {
            var pattern = new SurfacePattern { Up = PatternUp.Mesh, TileSize = Vector2.one * 2 };
            SurfaceFitter.Piece Make() {
                var piece = Piece(new[] { Vector3.zero, Vector3.up, Vector3.right }, new[] { 0, 1, 2 }, pattern, Matrix4x4.identity);
                piece.Uvs[1] = Vector2.one;
                return piece;
            }
            SurfaceFitter.Report Fit(SurfaceFitter.Piece piece) =>
                ProceduralSurface.FitForEditor(new List<SurfaceFitter.Piece> { piece }, Vector3.right);
            var report = Fit(Make());
            var copy = Make();
            Assert.AreSame(report, Fit(copy));
            Assert.AreEqual(Vector2.one * 0.5f, copy.Uvs[1]);
            var moved = Make();
            moved.ToMetres = Matrix4x4.Translate(Vector3.up);
            Assert.AreNotSame(report, Fit(moved));
            var edited = Make();
            edited.Positions[0] = Vector3.left;
            Assert.AreNotSame(report, Fit(edited));
            pattern.TileSize = Vector2.one * 4;
            var changed = Make();
            Assert.AreNotSame(report, Fit(changed));
            Assert.AreEqual(Vector2.one * 0.25f, changed.Uvs[1]);
        }

        static readonly SurfacePattern s_bricks = new BrickGenerator().Pattern;
        static readonly SurfacePattern s_boards = new WoodGenerator().Pattern;

        class Fitted {
            public Vector3[] Positions;
            public Vector3[] Normals;
            public Vector2[] Uvs;
            public Vector4[] Tangents;
            public int Unfitted;
        }

        static SurfaceFitter.Piece Piece(Vector3[] positions, int[] triangles, SurfacePattern pattern, Matrix4x4 toMetres) =>
            new SurfaceFitter.Piece {
                Positions = positions, ToMetres = toMetres, Uvs = new Vector2[positions.Length], Tangents = new Vector4[positions.Length],
                Parts = new[] { new SurfaceFitter.Part { Triangles = triangles, Pattern = pattern } },
            };

        static Fitted Fit(Vector3[] positions, int[] triangles, SurfacePattern pattern, Matrix4x4 toMetres, Vector3 runAxis = default) {
            SurfaceFitter.Piece piece = Piece(positions, triangles, pattern, toMetres);
            SurfaceFitter.Report report = SurfaceFitter.Fit(new[] { piece }, runAxis);
            return new Fitted { Positions = positions, Uvs = piece.Uvs, Tangents = piece.Tangents, Unfitted = report.Unfitted };
        }

        // A box of bricks between two corners.
        static SurfaceFitter.Piece Box(Vector3 min, Vector3 max) {
            Mesh cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            return Piece(cube.vertices, cube.triangles, s_bricks, Matrix4x4.TRS((min + max) / 2f, Quaternion.identity, max - min));
        }

        // Walls round a footprint, walked anticlockwise seen from above with X right and Z up, facing out.
        static List<SurfaceFitter.Piece> Footprint(float height, params Vector2[] corners) {
            var pieces = new List<SurfaceFitter.Piece>();
            for (int i = 0; i < corners.Length; i++) {
                var a = new Vector3(corners[i].x, 0f, corners[i].y);
                Vector2 next = corners[(i + 1) % corners.Length];
                var b = new Vector3(next.x, 0f, next.y);
                pieces.Add(Piece(new[] { a, b, a + Vector3.up * height, b + Vector3.up * height }, new[] { 0, 2, 1, 2, 3, 1 },
                    s_bricks, Matrix4x4.identity));
            }
            return pieces;
        }

        // 0 where a wall's end is a whole brick's end in the even courses, 1 where it is in the odd ones.
        static int Parity(float jointCentre) {
            float steps = jointCentre / s_bricks.Step.x;
            Assert.AreEqual(Mathf.Round(steps), steps, 0.01f, "the end falls between pieces");
            return (int)Mathf.Repeat(Mathf.Round(steps), 2f);
        }

        // Each wall of a footprint ends where the next starts: one ends a course whole where the next starts it with a half.
        static void AssertInterlocked(List<SurfaceFitter.Piece> walls, SurfaceFitter.Report report) {
            for (int i = 0; i < walls.Count; i++) {
                SurfaceFitter.Piece a = walls[i], b = walls[(i + 1) % walls.Count];
                bool inner = Vector3.Cross(a.Positions[1] - a.Positions[0], b.Positions[1] - b.Positions[0]).y > 0f;
                float half = s_bricks.Gap / 2f * (inner ? 1f : -1f);
                float end = a.Uvs[1].x * s_bricks.TileSize.x - half;
                float start = b.Uvs[0].x * s_bricks.TileSize.x + half;
                Assert.AreNotEqual(Parity(end), Parity(start), $"the corner after wall {i}");
            }
        }

        // Logs always; the others by their switch, among them stones, whose pattern has steps that would otherwise be fitted.
        static SurfaceGenerator[] LaidByTheMesh() => new SurfaceGenerator[] {
            new LogGenerator(), new IronGenerator { OwnUvs = true }, new RockGenerator { OwnUvs = true }, new EarthGenerator { OwnUvs = true },
            new StoneGenerator { OwnUvs = true },
        };

        [Test]
        public void UvsInMetresOfTheMeshsOwnBecomeTilesAndNothingElseChanges([ValueSource(nameof(LaidByTheMesh))] SurfaceGenerator generator) {
            SurfacePattern logs = generator.Pattern;
            SurfaceFitter.Piece piece = Piece(new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.one },
                new[] { 0, 2, 1, 2, 3, 1 }, logs, Matrix4x4.Scale(Vector3.one * 3f));
            piece.Uvs = new[] { Vector2.zero, new Vector2(1.2f, 0f), new Vector2(0f, 0.3f), new Vector2(4.8f, 0.6f) };
            var tangent = new Vector4(0f, 1f, 0f, -1f);
            piece.Tangents = new[] { tangent, tangent, tangent, tangent };
            SurfaceFitter.Report report = SurfaceFitter.Fit(new[] { piece }, Vector3.zero);
            Assert.AreEqual(0, report.Unfitted);
            Assert.IsEmpty(report.Walls);
            // Once each, though two triangles share two of them.
            Assert.AreEqual(new Vector2(1.2f / logs.TileSize.x, 0f), piece.Uvs[1]);
            Assert.AreEqual(new Vector2(0f, 0.3f / logs.TileSize.y), piece.Uvs[2]);
            Assert.AreEqual(new Vector2(4.8f / logs.TileSize.x, 0.6f / logs.TileSize.y), piece.Uvs[3]);
            Assert.AreEqual(tangent, piece.Tangents[1]);
        }

        [Test]
        public void ARectangularHouseInterlocksAtEveryCorner([Values(3.5f, 4f, 4.07f, 5.33f)] float width,
            [Values(3.1f, 3.86f, 6.02f)] float depth) {
            List<SurfaceFitter.Piece> walls = Footprint(2.4f, new Vector2(0f, 0f), new Vector2(width, 0f),
                new Vector2(width, depth), new Vector2(0f, depth));
            AssertInterlocked(walls, SurfaceFitter.Fit(walls, Vector3.zero));
        }

        [Test]
        public void AnLShapedHouseInterlocksWithItsInnerCorner([Values(3.9f, 4.02f, 4.13f, 4.24f)] float wing) {
            List<SurfaceFitter.Piece> walls = Footprint(2.4f, new Vector2(0f, 0f), new Vector2(8f, 0f), new Vector2(8f, wing),
                new Vector2(4f, wing), new Vector2(4f, 8f), new Vector2(0f, 8f));
            SurfaceFitter.Report report = SurfaceFitter.Fit(walls, Vector3.zero);
            AssertInterlocked(walls, report);
            foreach (SurfaceFitter.Wall wall in report.Walls) {
                float bricks = wall.Steps * s_bricks.Step.x;
                Assert.AreEqual(1f, (wall.To - wall.From) / bricks, 0.045f, "no wall is stretched past the limit");
            }
        }

        [Test]
        public void CoursesMeetRoundTheCorners() {
            List<SurfaceFitter.Piece> walls = Footprint(2.37f, new Vector2(0f, 0f), new Vector2(4f, 0f),
                new Vector2(4f, 3f), new Vector2(0f, 3f));
            // One wall stands on a plinth: its courses are still the others'.
            walls[1].Positions[0].y = walls[1].Positions[1].y = 0.5f;
            SurfaceFitter.Fit(walls, Vector3.zero);
            float top = walls[0].Uvs[2].y;
            foreach (SurfaceFitter.Piece wall in walls) {
                Assert.AreEqual(top, wall.Uvs[2].y, 0.0001f, "the tops");
            }
            float perMetre = (top - walls[0].Uvs[0].y) / 2.37f;
            Assert.AreEqual(walls[0].Uvs[0].y + 0.5f * perMetre, walls[1].Uvs[0].y, 0.0001f, "the plinth wall's foot");
            float courses = (top * s_bricks.TileSize.y + s_bricks.Gap / 2f) / s_bricks.Step.y;
            Assert.AreEqual(Mathf.Round(courses), courses, 0.01f, "a whole course at the top");
        }

        // A house of four boxes: the side walls stand between the front and back ones.
        static List<SurfaceFitter.Piece> BoxHouse() => new List<SurfaceFitter.Piece> {
            Box(new Vector3(0f, 0f, 0f), new Vector3(4f, 2.4f, 0.215f)),
            Box(new Vector3(0f, 0f, 3.035f), new Vector3(4f, 2.4f, 3.25f)),
            Box(new Vector3(0f, 0f, 0.215f), new Vector3(0.215f, 2.4f, 3.035f)),
            Box(new Vector3(3.785f, 0f, 0.215f), new Vector3(4f, 2.4f, 3.035f)),
        };

        static SurfaceFitter.Wall WallAt(SurfaceFitter.Report report, Vector3 normal, float depth) =>
            report.Walls.Find(w => Vector3.Dot(w.Normal, normal) > 0.99f && Mathf.Abs(w.Depth - depth) < 0.001f
                && w.To - w.From > 1f);

        [Test]
        public void WallsRunOnAcrossBoxesAndEndWhereTheyAreSeenTo() {
            SurfaceFitter.Report report = SurfaceFitter.Fit(BoxHouse(), Vector3.zero);
            // Outside: the side wall's face and the ends of the front and back walls are one wall.
            SurfaceFitter.Wall side = WallAt(report, Vector3.left, 0f);
            Assert.AreEqual(3.25f, side.To - side.From, 0.001f);
            // Inside: the front and back walls end at the side walls.
            SurfaceFitter.Wall front = WallAt(report, Vector3.forward, 0.215f);
            Assert.AreEqual(3.57f, front.To - front.From, 0.001f);
            SurfaceFitter.Wall inside = WallAt(report, Vector3.right, 0.215f);
            Assert.AreEqual(2.82f, inside.To - inside.From, 0.001f);
        }

        // The front wall of a house with a window, built of four boxes round it.
        static List<SurfaceFitter.Piece> WindowWall(float windowFrom, float windowTo) => new List<SurfaceFitter.Piece> {
            Box(new Vector3(0f, 0f, 0f), new Vector3(windowFrom, 2.4f, 0.215f)),
            Box(new Vector3(windowTo, 0f, 0f), new Vector3(4f, 2.4f, 0.215f)),
            Box(new Vector3(windowFrom, 0f, 0f), new Vector3(windowTo, 0.9f, 0.215f)),
            Box(new Vector3(windowFrom, 2.1f, 0f), new Vector3(windowTo, 2.4f, 0.215f)),
        };

        [Test]
        public void AWallOfBoxesRoundAWindowIsFittedAsOne() {
            List<SurfaceFitter.Piece> pieces = WindowWall(1.3f, 2.6f);
            List<SurfaceFitter.Piece> whole = new List<SurfaceFitter.Piece> { Box(Vector3.zero, new Vector3(4f, 2.4f, 0.215f)) };
            SurfaceFitter.Wall one = WallAt(SurfaceFitter.Fit(whole, Vector3.zero), Vector3.back, 0f);
            SurfaceFitter.Report report = SurfaceFitter.Fit(pieces, Vector3.zero);
            Assert.AreEqual(1, report.Walls.FindAll(w => Vector3.Dot(w.Normal, Vector3.back) > 0.99f).Count);
            SurfaceFitter.Wall built = WallAt(report, Vector3.back, 0f);
            Assert.AreEqual(one.Steps, built.Steps);
            Assert.AreEqual(one.Step, built.Step, 0.0001f);
        }

        [Test]
        public void AWindowOffTheJointsIsToldOf() {
            // The outer wall of 4 m has 36 steps of 4.01 / 36 m, less half a joint at the start.
            float step = 4.01f / 36f;
            SurfaceFitter.Report onJoints = SurfaceFitter.Fit(WindowWall(12f * step - 0.01f, 24f * step), Vector3.zero);
            Assert.IsEmpty(onJoints.Misses);
            SurfaceFitter.Report off = SurfaceFitter.Fit(WindowWall(12f * step + 0.04f, 24f * step), Vector3.zero);
            Assert.IsNotEmpty(off.Misses);
            Assert.AreEqual(0.04f, off.Misses[0].Metres, 0.012f);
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

        // A box of wood, scaled, with room for each vertex's place in the wood.
        static SurfaceFitter.Piece Timber(Vector3 size) {
            Mesh cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            SurfaceFitter.Piece piece = Piece(cube.vertices, cube.triangles, s_boards, Matrix4x4.Scale(size));
            piece.Solid = new Vector3[cube.vertexCount];
            SurfaceFitter.Fit(new[] { piece }, Vector3.zero);
            return piece;
        }

        [TestCase(0.9f, 0.13f, 0.13f)]
        [TestCase(1.8f, 1.1f, 0.05f)]
        [TestCase(0.13f, 0.14f, 3f)]
        public void AllFacesOfAThinPieceCutThroughTheSameWood(float x, float y, float z) {
            SurfaceFitter.Piece piece = Timber(new Vector3(x, y, z));
            for (int a = 0; a < piece.Positions.Length; a++) {
                for (int b = 0; b < a; b++) {
                    // Where faces meet, at the same corner, the wood is the same.
                    if (piece.Positions[a] == piece.Positions[b]) {
                        Assert.AreEqual(0f, Vector3.Distance(piece.Solid[a], piece.Solid[b]), 0.0001f, $"corner {a} and {b}");
                    }
                }
            }
            // And in true size: any two corners are as far apart in the wood as in the world, but for fitting's stretch.
            for (int a = 1; a < piece.Positions.Length; a++) {
                float metres = Vector3.Scale(piece.Positions[a] - piece.Positions[0], new Vector3(x, y, z)).magnitude;
                Assert.AreEqual(metres, Vector3.Distance(piece.Solid[a], piece.Solid[0]), metres * 0.2f + 0.001f);
            }
        }

        // A mesh of several boards is as thick as they reach, on whichever side of the broadest face they are.
        [TestCase(1f)]
        [TestCase(-1f)]
        public void BoardsMergedIntoOneMeshAreNotOneThinPiece(float other) {
            Mesh cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            var mesh = new Mesh();
            try {
                mesh.CombineMeshes(new[] {
                    new CombineInstance { mesh = cube, transform = Matrix4x4.Scale(new Vector3(1.8f, 0.04f, 1.1f)) },
                    new CombineInstance {
                        mesh = cube, transform = Matrix4x4.TRS(Vector3.up * other, Quaternion.identity, new Vector3(0.9f, 0.04f, 0.5f)),
                    },
                });
                SurfaceFitter.Piece piece = Piece(mesh.vertices, mesh.triangles, s_boards, Matrix4x4.identity);
                piece.Solid = new Vector3[mesh.vertexCount];
                SurfaceFitter.Fit(new[] { piece }, Vector3.zero);
                foreach (Vector3 solid in piece.Solid) {
                    Assert.AreEqual(0f, solid.y, "every face is the surface of its own boards");
                }
            } finally {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void ABroadBoxIsPlankedFaceByFace() {
            SurfaceFitter.Piece piece = Timber(new Vector3(0.9f, 0.6f, 0.6f));
            for (int v = 0; v < piece.Positions.Length; v++) {
                Assert.AreEqual(0f, piece.Solid[v].y, "every face is the surface of its own boards");
                Assert.AreEqual(piece.Uvs[v].x * s_boards.TileSize.x, piece.Solid[v].x, 0.0001f);
            }
        }

        [TestCase(0.13f)]
        [TestCase(0.09f)]
        [TestCase(0.17f)]
        public void AFaceNoWiderThanABoardAndAHalfShowsOneBoard(float width) {
            Fitted face = Wall(width, 1f, s_boards);
            // Boards run up it, side by side across.
            float step = s_boards.Step.x, half = s_boards.Gap / 2f;
            float left = face.Uvs[0].x * s_boards.TileSize.x, right = face.Uvs[1].x * s_boards.TileSize.x;
            float board = Mathf.Floor(left / step) * step;
            Assert.GreaterOrEqual(left - board, half - 0.0001f);
            Assert.LessOrEqual(right - board, step - half + 0.0001f);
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
