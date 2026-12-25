using System.Collections.Generic;
using System.Linq;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// Rooms and openings: which room a point and a texel are in, and each opening's two rooms. Two rooms 2 m inside side
    /// by side along x, a wall between them with a doorway, on one floor slab that runs under the wall.
    /// </summary>
    public class TexelLinkedGiRoomTests {
        static readonly Vector3 s_centre = new Vector3(-1000f, 1f, 40f);

        readonly List<Object> _created = new List<Object>();
        TexelLinkedGiVolume _volume;

        [TearDown]
        public void TearDown() {
            foreach (Object created in _created) {
                if (created != null) {
                    Object.DestroyImmediate(created);
                }
            }
            _created.Clear();
        }

        [Test]
        public void APointTakesTheRoomWhoseBoxHoldsIt() {
            TwoRooms(s_centre, westFirst: true);
            TexelLinkedGiLayout layout = TexelLinkedGiLayout.Of(_volume);
            Assert.That(layout.RoomCount, Is.EqualTo(2));
            Assert.That(layout.RoomAt(s_centre + new Vector3(-1f, 1f, 0f)), Is.EqualTo(0), "west");
            Assert.That(layout.RoomAt(s_centre + new Vector3(1f, 1f, 0f)), Is.EqualTo(1), "east");
            Assert.That(layout.RoomAt(s_centre + new Vector3(0f, 4f, 3f)), Is.EqualTo(layout.Exterior), "outside");
        }

        [Test]
        public void AnOpeningFindsItsTwoRooms() {
            TwoRooms(s_centre, westFirst: true);
            TexelLinkedGiLayout layout = TexelLinkedGiLayout.Of(_volume);
            Assert.That(layout.Portals.Length, Is.EqualTo(1));
            Assert.That(layout.Portals[0].Front, Is.EqualTo(0), "the room in front, against the outward direction");
            Assert.That(layout.Portals[0].Back, Is.EqualTo(1), "the room behind");
        }

        [Test]
        public void InsideAnOpeningThePlaneDecides() {
            TwoRooms(s_centre, westFirst: true);
            TexelLinkedGiLayout layout = TexelLinkedGiLayout.Of(_volume);
            Assert.That(layout.RoomAt(s_centre + new Vector3(-0.02f, 0.5f, 0f)), Is.EqualTo(0));
            Assert.That(layout.RoomAt(s_centre + new Vector3(0.02f, 0.5f, 0f)), Is.EqualTo(1));
        }

        [Test]
        public void TouchingBoxesOfOneNameAreOneRoom() {
            Room("Hall", s_centre + new Vector3(-1f, 1f, 0f), new Vector3(2f, 2f, 2f));
            Room("Hall", s_centre + new Vector3(1f, 1f, 0f), new Vector3(2f, 2f, 2f));
            Room("Hall", s_centre + new Vector3(10f, 1f, 0f), new Vector3(2f, 2f, 2f));
            Volume(s_centre, new Vector3(30f, 6f, 10f));
            TexelLinkedGiLayout layout = TexelLinkedGiLayout.Of(_volume);
            Assert.That(layout.RoomCount, Is.EqualTo(2), "two touching boxes are one room, the one apart its own");
            Assert.That(layout.RoomAt(s_centre + new Vector3(-1f, 1f, 0f)), Is.EqualTo(layout.RoomAt(s_centre + new Vector3(1f, 1f, 0f))));
        }

        [Test]
        public void RoomsInAnotherHierarchyOrderKeepTheirNumbers() {
            TwoRooms(s_centre, westFirst: false);
            TexelLinkedGiLayout layout = TexelLinkedGiLayout.Of(_volume);
            Assert.That(layout.RoomAt(s_centre + new Vector3(-1f, 1f, 0f)), Is.EqualTo(0), "west is room 0 whatever the order");
            Assert.That(layout.RoomAt(s_centre + new Vector3(1f, 1f, 0f)), Is.EqualTo(1));
        }

        [Test]
        public void TexelsTakeTheRoomTheyFace() {
            Bake(s_centre);
        }

        [Test]
        public void ARoomFarFromTheOriginTakesItsTexels() {
            Bake(s_centre + new Vector3(5000f, 0f, 5000f));
        }

        [Test]
        public void AlbedoIsTheBaseColourTimesTheBaseMapMean() {
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            var texture = new Texture2D(4, 4, TextureFormat.RGBA32, false, !linear);
            _created.Add(texture);
            var wanted = new Color(0.5f, 0.25f, 1f);
            var pixels = new Color[16];
            for (int i = 0; i < pixels.Length; i++) {
                pixels[i] = linear ? wanted.gamma : wanted;
            }
            texture.SetPixels(pixels);
            texture.Apply();
            Material material = Material();
            material.SetTexture("_BaseMap", texture);
            Color albedo = TexelLinkedGiBaker.Albedo(material, new Dictionary<Texture, Color>());
            Assert.That(albedo.r, Is.EqualTo(0.25f).Within(0.02f));
            Assert.That(albedo.g, Is.EqualTo(0.125f).Within(0.02f));
            Assert.That(albedo.b, Is.EqualTo(0.5f).Within(0.02f));
        }

        [Test]
        public void AReceiverOutdoorsTakesTheExteriorTexelSize() {
            TwoRooms(s_centre, westFirst: true);
            Slab(s_centre + new Vector3(0f, -3f, 0f), new Vector3(8f, 0.1f, 8f));
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_volume);
            int ground = 0;
            for (int t = 0; t < result.Data.TexelCount; t++) {
                if (result.SampleCentres[t].y < s_centre.y - 2.5f) {
                    ground++;
                    Assert.That(result.Data.TexelRooms[t], Is.EqualTo((uint)result.Layout.Exterior));
                }
            }
            // At 1 m an 8 m slab's top is 64 texels, with its sides about 100; at 25 cm it would be about 1,000.
            Assert.That(ground, Is.InRange(64, 200));
        }

        [Test]
        public void TheGroundsUndersideGetsATexel() {
            TwoRooms(s_centre, westFirst: true);
            Slab(s_centre + new Vector3(0f, -3f, 0f), new Vector3(8f, 0.1f, 8f));
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_volume);
            Assert.That(At(result, s_centre.y - 3.05f), Is.EqualTo(1), "nobody can stand below it");
            Assert.That(At(result, s_centre.y - 2.95f), Is.EqualTo(64), "its top keeps its texels");
        }

        [Test]
        public void WhatTheSkyOrTheGroundSeesKeepsItsTexels() {
            // A roof standing out over the ground, as eaves or a balcony do, beside a hut that states a room.
            Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(12f, 0.1f, 12f));
            Slab(s_centre + new Vector3(0f, 3.05f, 0f), new Vector3(8f, 0.1f, 8f));
            Room("Hut", s_centre + new Vector3(8.5f, 1f, 0f), new Vector3(2f, 2f, 2f));
            Volume(s_centre, new Vector3(20f, 8f, 14f));
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_volume);
            Assert.That(At(result, s_centre.y + 3.1f), Is.EqualTo(64), "the roof's top sees the sky");
            Assert.That(At(result, s_centre.y + 3f), Is.EqualTo(64), "its underside sees the ground");
            Assert.That(At(result, s_centre.y - 0.1f), Is.EqualTo(1), "the ground's underside sees neither");
        }

        [Test]
        public void AClosedSpaceThatStatesNoRoomKeepsItsTexels() {
            // A cellar under the ground: its floor sees only walls and a ceiling, which nobody stands on. The ceiling's top, 10 cm
            // under the ground, is hidden.
            Slab(s_centre + new Vector3(0f, 2.25f, 0f), new Vector3(8f, 0.1f, 8f));
            Slab(s_centre + new Vector3(0f, 2.05f, 0f), new Vector3(4f, 0.1f, 4f));
            Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(4f, 0.1f, 4f));
            foreach (float side in new[] { -2.05f, 2.05f }) {
                Slab(s_centre + new Vector3(side, 1.05f, 0f), new Vector3(0.1f, 2.3f, 4.2f));
                Slab(s_centre + new Vector3(0f, 1.05f, side), new Vector3(4f, 2.3f, 0.1f));
            }
            Volume(s_centre, new Vector3(10f, 8f, 10f));
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_volume);
            Assert.That(At(result, s_centre.y), Is.EqualTo(256), "the floor");
            Assert.That(At(result, s_centre.y + 2f), Is.GreaterThan(250), "the ceiling");
            Assert.That(At(result, s_centre.y + 2.1f), Is.EqualTo(1), "the ceiling's top, shut in by the walls");
            Assert.That(At(result, s_centre.y - 0.1f), Is.EqualTo(5), "the undersides of the floor and the four walls");
        }

        [Test]
        public void ACeilingInARoomKeepsItsTexelsWithoutAFloor() {
            // The floor may be something the bake does not know, such as a Terrain.
            Slab(s_centre + new Vector3(0f, 2.05f, 0f), new Vector3(4f, 0.1f, 4f));
            Room("Hut", s_centre + new Vector3(0f, 1f, 0f), new Vector3(4f, 2f, 4f));
            Volume(s_centre, new Vector3(8f, 8f, 8f));
            Assert.That(At(TexelLinkedGiBaker.Compute(_volume), s_centre.y + 2f), Is.EqualTo(256));
        }

        // The level texels at a height; the slabs are 0.1 m thick, so it tells their tops from their undersides.
        static int At(TexelLinkedGiBaker.Result result, float height) =>
            Enumerable.Range(0, result.Data.TexelCount).Count(t => Mathf.Abs(result.SampleCentres[t].y - height) < 0.005f
                && Mathf.Abs(result.Data.TexelNormals[t].y) > 0.9f);

        [Test]
        public void AFloorRunningOnUnderARoomTakesTheRoomsTexelSize() {
            // The ground's top is two triangles, the middle of each outside the small room standing on it.
            Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(10f, 0.1f, 10f));
            Room("Hut", s_centre + new Vector3(0f, 1f, 0f), new Vector3(2f, 2f, 2f));
            Volume(s_centre, new Vector3(12f, 6f, 12f));
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_volume);
            int inside = 0;
            for (int t = 0; t < result.Data.TexelCount; t++) {
                if (result.Data.TexelRooms[t] == 0u) {
                    inside++;
                    Assert.That(result.Data.TexelPositions[t].w, Is.LessThan(0.1f), "a texel of 25 cm, not the exterior's 1 m");
                }
            }
            Assert.That(inside, Is.GreaterThan(40));
        }

        // A hut on ground that runs on under it, with a floor of its own 4 cm thick, that far above the ground.
        [TestCase(0f, false)]
        [TestCase(0f, true)]
        [TestCase(0.01f, false)]
        [TestCase(0.01f, true)]
        [TestCase(0.05f, false)]
        [TestCase(0.05f, true)]
        public void GroundUnderARoomsOwnFloorTakesTheExteriorTexelSize(float gap, bool roomDownToTheGround) {
            Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(20f, 0.1f, 20f));
            Slab(s_centre + new Vector3(0f, gap + 0.02f, 0f), new Vector3(4f, 0.04f, 4f));
            foreach (float side in new[] { -2.1f, 2.1f }) {
                Slab(s_centre + new Vector3(side, 1.25f, 0f), new Vector3(0.2f, 2.5f, 4.4f));
                Slab(s_centre + new Vector3(0f, 1.25f, side), new Vector3(4f, 2.5f, 0.2f));
            }
            Slab(s_centre + new Vector3(0f, 2.55f, 0f), new Vector3(4.4f, 0.1f, 4.4f));
            float bottom = roomDownToTheGround ? 0f : gap + 0.04f;
            Room("Hut", s_centre + new Vector3(0f, (bottom + 2.5f) / 2f, 0f), new Vector3(4f, 2.5f - bottom, 4f));
            Volume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(22f, 6f, 22f));
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_volume);
            Assert.That(At(result, s_centre.y), Is.InRange(380, 400), "the ground, 1 m a texel");
            Assert.That(At(result, s_centre.y + gap + 0.04f), Is.EqualTo(256), "the floor, 25 cm a texel");
            for (int t = 0; t < result.Data.TexelCount; t++) {
                if (Mathf.Abs(result.SampleCentres[t].y - s_centre.y) < 0.003f && result.Data.TexelNormals[t].y > 0.9f) {
                    Assert.That(result.Data.TexelRooms[t], Is.EqualTo((uint)result.Layout.Exterior), "hidden from the room, whatever its box holds");
                }
            }
        }

        // The walls reach down past the floor to the ground, so that their lowest texels lie partly in the dark below it.
        [TestCase(0.05f, false)]
        [TestCase(0.05f, true)]
        [TestCase(0.15f, true)]
        public void AWallsFootShowsTheLightAboveARaisedFloor(float gap, bool roomDownToTheGround) {
            Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(8f, 0.1f, 8f));
            Slab(s_centre + new Vector3(0f, gap + 0.02f, 0f), new Vector3(4f, 0.04f, 4f));
            foreach (float side in new[] { -2.1f, 2.1f }) {
                Slab(s_centre + new Vector3(side, 1.25f, 0f), new Vector3(0.2f, 2.5f, 4.4f));
                Slab(s_centre + new Vector3(0f, 1.25f, side), new Vector3(4f, 2.5f, 0.2f));
            }
            Slab(s_centre + new Vector3(0f, 2.55f, 0f), new Vector3(4.4f, 0.1f, 4.4f));
            float bottom = roomDownToTheGround ? 0f : gap + 0.04f;
            Room("Hut", s_centre + new Vector3(0f, (bottom + 2.5f) / 2f, 0f), new Vector3(4f, 2.5f - bottom, 4f));
            Volume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(10f, 6f, 10f));
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_volume);
            TexelLinkedGiData data = result.Data;
            // The same direct light on every texel of the room above the floor, and none elsewhere.
            Vector3[] direct = Enumerable.Range(0, data.TexelCount).Select(t => data.TexelRooms[t] == 0u && data.TexelPositions[t].y > s_centre.y + 0.3f ? Vector3.one : Vector3.zero).ToArray();
            Vector3[] light = TexelLinkedGiCpuSolver.Run(data, direct, 20);
            int[] wall = Enumerable.Range(0, data.TexelCount).Where(t => Mathf.Abs(data.TexelPositions[t].x - s_centre.x + 2f) < 0.01f && data.TexelNormals[t].x > 0.9f
                && Mathf.Abs(data.TexelPositions[t].z - s_centre.z) < 1.5f).ToArray();
            float Mean(float from, float to) => wall.Where(t => data.TexelPositions[t].y - s_centre.y >= from && data.TexelPositions[t].y - s_centre.y < to).Average(t => light[t].x);
            Assert.That(Mean(0f, 0.25f), Is.GreaterThan(0.7f * Mean(0.25f, 0.5f)), "the foot is about as bright as the wall just above it");
            Assert.That(result.Geometry.Warnings, Is.Empty);
        }

        [Test]
        public void AnEdgeHalfHiddenByABoardShowsTheLightInSight() {
            // As a folded blanket's edge over the part of it that hangs down the bed: a board stands 6 mm before the lower third of an edge that is one texel high.
            // Which rays its points draw differs from edge to edge, so with half of them chosen by that, one of the ten would be wrong.
            Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(12f, 0.1f, 4f));
            for (int i = 0; i < 10; i++) {
                float x = i - 4.5f;
                Slab(s_centre + new Vector3(x, 0.535f, 0f), new Vector3(0.36f, 0.07f, 0.9f));
                Slab(s_centre + new Vector3(x, 0.39f, -0.466f), new Vector3(0.36f, 0.27f, 0.02f));
            }
            Volume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(14f, 6f, 6f));
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_volume);
            TexelLinkedGiData data = result.Data;
            int[] edges = Enumerable.Range(0, data.TexelCount).Where(t => data.TexelNormals[t].z < -0.9f && Mathf.Abs(data.TexelPositions[t].z - s_centre.z + 0.45f) < 0.001f
                && Mathf.Abs(data.TexelPositions[t].y - s_centre.y - 0.535f) < 0.03f).ToArray();
            Assert.That(edges.Length, Is.GreaterThanOrEqualTo(10));
            foreach (int t in edges) {
                Assert.That(result.SampleCentres[t].y - s_centre.y, Is.GreaterThan(0.525f), $"the edge at {data.TexelPositions[t].x - s_centre.x:F1} gathers above the board");
            }
        }

        [Test]
        public void AFloorEndingAtARoomsWallsTakesTheExteriorTexelSize() {
            // Ground up to a hut's side and no further, at places where rounding may put its edge a hair inside.
            for (int i = 0; i < 8; i++) {
                float wall = 1f + i * 0.0137f;
                Slab(s_centre + new Vector3(wall + 4f, -0.05f, 0f), new Vector3(8f, 0.1f, 8f));
                Room("Hut", s_centre + new Vector3(0f, 1f, 0f), new Vector3(2f * wall, 2f, 2f));
                Volume(s_centre, new Vector3(30f, 6f, 12f));
                // At 1 m about 130 texels; at 25 cm about 2,000.
                Assert.That(TexelLinkedGiBaker.CheckGeometry(_volume).Texels, Is.LessThan(400), $"the wall at {wall} m");
                TearDown();
            }
        }

        [Test]
        public void AHousesOutsideTakesTheExteriorTexelSize() {
            // One mesh of a roof above the rooms and an underside below them: its bounds hold the rooms, but every face of it
            // looks out of them, as a Room Generator's Outside does.
            TwoRooms(s_centre, westFirst: true);
            var vertices = new List<Vector3>();
            var uv1 = new List<Vector2>();
            var triangles = new List<int>();
            void Quad(float y, bool up, float v0) {
                int first = vertices.Count;
                vertices.AddRange(new[] { new Vector3(-2f, y, -1f), new Vector3(-2f, y, 1f), new Vector3(2f, y, 1f), new Vector3(2f, y, -1f) });
                uv1.AddRange(new[] { new Vector2(0f, v0), new Vector2(0f, v0 + 0.45f), new Vector2(0.9f, v0 + 0.45f), new Vector2(0.9f, v0) });
                triangles.AddRange(up ? new[] { first, first + 1, first + 2, first, first + 2, first + 3 }
                    : new[] { first, first + 2, first + 1, first, first + 3, first + 2 });
            }
            Quad(2.5f, true, 0f);
            Quad(-0.5f, false, 0.5f);
            var mesh = new Mesh();
            _created.Add(mesh);
            mesh.SetVertices(vertices);
            mesh.SetUVs(1, uv1);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            var shell = new GameObject("Outside");
            _created.Add(shell);
            shell.transform.position = s_centre;
            shell.AddComponent<MeshFilter>().sharedMesh = mesh;
            shell.AddComponent<MeshRenderer>().sharedMaterial = Material();
            GameObjectUtility.SetStaticEditorFlags(shell, StaticEditorFlags.ContributeGI);

            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_volume);
            int outside = 0;
            for (int t = 0; t < result.Data.TexelCount; t++) {
                float y = result.SampleCentres[t].y - s_centre.y;
                if (y > 2.4f || y < -0.4f) {
                    outside++;
                    Assert.That(result.Data.TexelRooms[t], Is.EqualTo((uint)result.Layout.Exterior));
                }
            }
            // At 1 m its two faces of 8 m² are about 16 texels; at 25 cm they would be 256.
            Assert.That(outside, Is.InRange(8, 64));
        }

        // Bakes the two rooms around a centre and checks each texel's room by where it gathers its light.
        void Bake(Vector3 centre) {
            TwoRooms(centre, westFirst: true);
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_volume);
            TexelLinkedGiData data = result.Data;
            int exterior = result.Layout.Exterior;
            int floorWest = 0, floorEast = 0, wallWest = 0, wallEast = 0, outside = 0;
            for (int t = 0; t < data.TexelCount; t++) {
                Vector3 local = result.SampleCentres[t] - centre;
                Vector3 normal = data.TexelNormals[t];
                uint room = data.TexelRooms[t];
                if (normal.y > 0.9f && Mathf.Abs(local.y) < 0.01f && Mathf.Abs(local.z) < 0.95f) {
                    if (local.x < -0.06f) {
                        floorWest++;
                        Assert.That(room, Is.EqualTo(0u), $"floor texel at {local} west of the wall");
                    } else if (local.x > 0.06f) {
                        floorEast++;
                        Assert.That(room, Is.EqualTo(1u), $"floor texel at {local} east of the wall");
                    }
                } else if (Mathf.Abs(normal.x) > 0.9f && Mathf.Abs(local.x) < 0.06f && local.y > 0.1f && local.y < 1.7f
                    && Mathf.Abs(local.z) > 0.5f && Mathf.Abs(local.z) < 0.95f) {
                    if (normal.x < 0f) {
                        wallWest++;
                        Assert.That(room, Is.EqualTo(0u), $"the wall's west face at {local}");
                    } else {
                        wallEast++;
                        Assert.That(room, Is.EqualTo(1u), $"the wall's east face at {local}");
                    }
                } else if (Mathf.Abs(local.x) > 2.14f && Vector3.Dot(normal, new Vector3(local.x, 0f, 0f)) > 0f) {
                    outside++;
                    Assert.That(room, Is.EqualTo((uint)exterior), $"an outer wall's outside at {local}");
                }
            }
            Assert.That(floorWest, Is.GreaterThan(20));
            Assert.That(floorEast, Is.GreaterThan(20));
            Assert.That(wallWest, Is.GreaterThan(5));
            Assert.That(wallEast, Is.GreaterThan(5));
            Assert.That(outside, Is.GreaterThan(20));
        }

        // Two rooms 2 m inside around a centre, west and east of a 0.1 m wall at x = 0 with a doorway 0.8 m wide and 1.8 m
        // high, on one floor slab that runs on under the wall. The floor's top is at the centre's height.
        void TwoRooms(Vector3 centre, bool westFirst) {
            Slab(centre + new Vector3(0f, -0.05f, 0f), new Vector3(4.3f, 0.1f, 2.2f));
            Slab(centre + new Vector3(0f, 2.05f, 0f), new Vector3(4.3f, 0.1f, 2.2f));
            Slab(centre + new Vector3(-2.1f, 1f, 0f), new Vector3(0.1f, 2f, 2.2f));
            Slab(centre + new Vector3(2.1f, 1f, 0f), new Vector3(0.1f, 2f, 2.2f));
            Slab(centre + new Vector3(0f, 1f, -1.05f), new Vector3(4.3f, 2f, 0.1f));
            Slab(centre + new Vector3(0f, 1f, 1.05f), new Vector3(4.3f, 2f, 0.1f));
            Slab(centre + new Vector3(0f, 1f, -0.7f), new Vector3(0.1f, 2f, 0.6f));
            Slab(centre + new Vector3(0f, 1f, 0.7f), new Vector3(0.1f, 2f, 0.6f));
            Slab(centre + new Vector3(0f, 1.9f, 0f), new Vector3(0.1f, 0.2f, 0.8f));
            if (westFirst) {
                Room("West", centre + new Vector3(-1.05f, 1f, 0f), new Vector3(2f, 2f, 2f));
                Room("East", centre + new Vector3(1.05f, 1f, 0f), new Vector3(2f, 2f, 2f));
            } else {
                Room("East", centre + new Vector3(1.05f, 1f, 0f), new Vector3(2f, 2f, 2f));
                Room("West", centre + new Vector3(-1.05f, 1f, 0f), new Vector3(2f, 2f, 2f));
            }
            var go = new GameObject("Doorway");
            _created.Add(go);
            go.transform.position = centre;
            TexelLinkedGiOpening opening = go.AddComponent<TexelLinkedGiOpening>();
            opening.Set(Vector3.zero, Vector3.right, new Vector2(0.8f, 1.8f), 0.1f);
            Volume(centre + new Vector3(0f, 1f, 0f), new Vector3(12f, 8f, 12f));
        }

        void Room(string name, Vector3 position, Vector3 size) {
            var go = new GameObject(name);
            _created.Add(go);
            go.transform.position = position;
            TexelLinkedGiRoom room = go.AddComponent<TexelLinkedGiRoom>();
            room.SetBox(Vector3.zero, size);
        }

        void Volume(Vector3 position, Vector3 size) {
            var go = new GameObject("Texel Linked GI Volume");
            _created.Add(go);
            go.transform.position = position;
            _volume = go.AddComponent<TexelLinkedGiVolume>();
            var serialized = new SerializedObject(_volume);
            serialized.FindProperty("_size").vector3Value = size;
            serialized.FindProperty("_texelSize").floatValue = 0.25f;
            serialized.FindProperty("_raysPerTexel").intValue = 64;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        void Slab(Vector3 position, Vector3 size) {
            var go = new GameObject("Slab");
            _created.Add(go);
            go.transform.position = position;
            Mesh mesh = BoxMesh(size);
            _created.Add(mesh);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = Material();
            GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.ContributeGI);
        }

        Material Material() {
            var material = new Material(Shader.Find("Texel Linked GI/Lit"));
            _created.Add(material);
            material.SetColor("_BaseColor", QualitySettings.activeColorSpace == ColorSpace.Linear ? new Color(0.5f, 0.5f, 0.5f).gamma : new Color(0.5f, 0.5f, 0.5f));
            return material;
        }

        // The built-in cube's faces scaled to the size, with lightmap UVs generated for it.
        static Mesh BoxMesh(Vector3 size) {
            Mesh cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            Vector3[] vertices = cube.vertices;
            for (int i = 0; i < vertices.Length; i++) {
                vertices[i] = Vector3.Scale(vertices[i], size);
            }
            var mesh = new Mesh { vertices = vertices, normals = cube.normals, uv = cube.uv, triangles = cube.triangles };
            UnwrapParam.SetDefaults(out UnwrapParam settings);
            settings.packMargin = 0.1f;
            Unwrapping.GenerateSecondaryUVSet(mesh, settings);
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
