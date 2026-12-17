using System;
using System.Collections.Generic;
using System.Linq;
using Acurati.StarterKit.Editor;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.StarterKit.Tests {
    public class RoomGeneratorTests {
        GameObject _parent;

        [SetUp]
        public void SetUp() {
            _parent = new GameObject("Room Generator Test");
            _parent.transform.position = new Vector3(30f, 5f, -20f);
        }

        [TearDown]
        public void TearDown() {
            foreach (MeshFilter filter in _parent.GetComponentsInChildren<MeshFilter>()) {
                UnityEngine.Object.DestroyImmediate(filter.sharedMesh);
            }
            UnityEngine.Object.DestroyImmediate(_parent);
        }

        [Test]
        public void ARoomIsAClosedSolidOfItsWallsFloorAndCeiling() {
            var room = new RoomGenerator.Room {
                Name = "Hall", Position = new Vector3(1f, 0f, 2f), Size = new Vector3(4f, 2.5f, 3f), Wall = 0.1f, Floor = 0.15f, Ceiling = 0.2f,
            };
            room.Openings.Add(RoomGenerator.Opening.Door(RoomGenerator.Side.South, 0.5f));
            room.Openings.Add(RoomGenerator.Opening.Window(RoomGenerator.Side.East, -0.3f, 1f, 1f, 1f));
            RoomGenerator.Generate(new[] { room }, _parent.transform);

            (Vector3 flux, float volume) = Surface(_parent);
            Assert.That(flux.magnitude, Is.LessThan(1e-3f), "closed: the faces' areas times normals sum to nothing");
            float solid = 4.2f * 2.85f * 3.2f - 4f * 2.5f * 3f - 0.9f * 2f * 0.1f - 1f * 1f * 0.1f;
            Assert.That(volume, Is.EqualTo(solid).Within(1e-3f), "the walls, floor and ceiling, less the openings");
            Assert.That(_parent.transform.Find("Hall").GetComponentsInChildren<MeshCollider>().Length, Is.EqualTo(4));
            // The Outside holds every face that looks out of the room, and nothing else does.
            var inside = new Bounds(_parent.transform.TransformPoint(room.Position + Vector3.up * 1.25f), room.Size);
            foreach (MeshFilter part in _parent.transform.Find("Hall").GetComponentsInChildren<MeshFilter>()) {
                foreach (Vector3[] t in Triangles(part.gameObject)) {
                    Vector3 front = (t[0] + t[1] + t[2]) / 3f + Vector3.Cross(t[1] - t[0], t[2] - t[0]).normalized * 0.01f;
                    if (part.name == "Outside") {
                        Assert.That(inside.Contains(front), Is.False, "an Outside face looks out");
                    } else if (part.name != "Walls") {
                        Assert.That(inside.Contains(front), Is.True, $"{part.name} looks into the room");
                    }
                }
            }
        }

        [Test]
        public void RoomsSideBySideJoinTheirWallsAndShareTheirOpenings() {
            // A doorway declared by the west room is cut through the east room's wall too, and nothing is left between them.
            var west = new RoomGenerator.Room { Name = "West", Size = new Vector3(3f, 2.5f, 3f), Wall = 0.05f };
            west.Openings.Add(RoomGenerator.Opening.Door(RoomGenerator.Side.East, 0.4f));
            var east = new RoomGenerator.Room { Name = "East", Position = new Vector3(3.1f, 0f, -0.5f), Size = new Vector3(3f, 2.5f, 4f), Wall = 0.05f };
            RoomGenerator.Generate(new[] { west, east }, _parent.transform);

            (Vector3 flux, float volume) = Surface(_parent);
            Assert.That(flux.magnitude, Is.LessThan(1e-3f), "the two rooms make one closed solid");
            float Shell(RoomGenerator.Room r) => (r.Size.x + 0.1f) * (r.Size.y + 0.2f) * (r.Size.z + 0.1f) - r.Size.x * r.Size.y * r.Size.z;
            Assert.That(volume, Is.EqualTo(Shell(west) + Shell(east) - 2f * 0.9f * 2f * 0.05f).Within(1e-3f));
            // The east room's wall goes on south of the west room, and shows there.
            Vector3 origin = _parent.transform.position;
            foreach (Vector3[] triangle in Triangles(_parent)) {
                bool between = triangle.All(p => Mathf.Abs(p.x - origin.x - 1.55f) < 1e-4f) && triangle.Average(p => p.z - origin.z) > -1.55f;
                Assert.That(between, Is.False, "no face between the two walls");
            }
        }

        [Test]
        public void EachFaceIsAChartOfItsOwnInUv1() {
            var room = new RoomGenerator.Room { Name = "Charts" };
            room.Openings.Add(RoomGenerator.Opening.Door(RoomGenerator.Side.North));
            room.Openings.Add(RoomGenerator.Opening.Window(RoomGenerator.Side.West, 0f, 1.2f, 1f, 0.9f));
            RoomGenerator.Generate(new[] { room }, _parent.transform);
            foreach (MeshFilter filter in _parent.GetComponentsInChildren<MeshFilter>()) {
                Mesh mesh = filter.sharedMesh;
                var uv = new List<Vector2>();
                mesh.GetUVs(1, uv);
                Assert.That(uv.All(p => p.x >= -1e-5f && p.x <= 1f + 1e-5f && p.y >= -1e-5f && p.y <= 1f + 1e-5f), mesh.name);
                int[] indices = mesh.triangles;
                const int Cells = 128;
                for (int x = 0; x < Cells; x++) {
                    for (int y = 0; y < Cells; y++) {
                        var point = new Vector2((x + 0.5f) / Cells, (y + 0.37f) / Cells);
                        int covering = 0;
                        for (int t = 0; t < indices.Length; t += 3) {
                            if (InTriangle(point, uv[indices[t]], uv[indices[t + 1]], uv[indices[t + 2]])) {
                                covering++;
                            }
                        }
                        Assert.That(covering, Is.LessThanOrEqualTo(1), $"{mesh.name}: UV1 overlaps at {point}");
                    }
                }
            }
        }

        [Test]
        public void AnOpeningThatDoesNotFitChangesNothing() {
            var room = new RoomGenerator.Room { Name = "Small", Size = new Vector3(2f, 2.5f, 2f) };
            room.Openings.Add(RoomGenerator.Opening.Window(RoomGenerator.Side.North, 0f, 3f, 1f, 1f));
            Assert.Throws<InvalidOperationException>(() => RoomGenerator.Generate(new[] { room }, _parent.transform));
            Assert.That(_parent.transform.childCount, Is.Zero);
        }

        [Test]
        public void GeneratingAgainReplacesTheRoom() {
            var room = new RoomGenerator.Room { Name = "Again" };
            RoomGenerator.Generate(new[] { room }, _parent.transform);
            room.Size = new Vector3(5f, 2.5f, 5f);
            RoomGenerator.Generate(new[] { room }, _parent.transform);
            Assert.That(_parent.transform.childCount, Is.EqualTo(1));
            Bounds floor = _parent.transform.Find("Again/Floor").GetComponent<MeshFilter>().sharedMesh.bounds;
            Assert.That(floor.size.x, Is.EqualTo(5f).Within(1e-4f));
        }

        [Test]
        public void GeneratingAgainIntoAFolderReshapesTheSavedMeshes() {
            const string Folder = "Assets/Room Generator Test";
            try {
                var room = new RoomGenerator.Room { Name = "Saved" };
                room.Openings.Add(RoomGenerator.Opening.Door(RoomGenerator.Side.North));
                RoomGenerator.Generate(new[] { room }, _parent.transform, Folder);
                var walls = UnityEditor.AssetDatabase.LoadAssetAtPath<Mesh>($"{Folder}/Saved Walls.asset");
                int before = walls.triangles.Length;
                room.Openings.Clear();
                RoomGenerator.Generate(new[] { room }, _parent.transform, Folder);
                Mesh now = _parent.transform.Find("Saved/Walls").GetComponent<MeshFilter>().sharedMesh;
                Assert.That(now, Is.SameAs(walls), "the same asset, so what uses it still does");
                Assert.That(now.triangles.Length, Is.LessThan(before), "without its doorway");
                Assert.That(now.GetIndexCount(0), Is.EqualTo((uint)now.triangles.Length), "the loaded mesh holds the new triangles");
            } finally {
                for (int i = _parent.transform.childCount - 1; i >= 0; i--) {
                    UnityEngine.Object.DestroyImmediate(_parent.transform.GetChild(i).gameObject);
                }
                UnityEditor.AssetDatabase.DeleteAsset(Folder);
            }
        }

        // Every triangle in the world.
        static IEnumerable<Vector3[]> Triangles(GameObject root) {
            foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>()) {
                Mesh mesh = filter.sharedMesh;
                Vector3[] vertices = mesh.vertices;
                int[] indices = mesh.triangles;
                for (int t = 0; t < indices.Length; t += 3) {
                    yield return new[] { 0, 1, 2 }.Select(k => filter.transform.TransformPoint(vertices[indices[t + k]])).ToArray();
                }
            }
        }

        // The sum of area times outward normal, nothing for a closed surface, and the volume it holds.
        static (Vector3 flux, float volume) Surface(GameObject root) {
            Vector3 flux = Vector3.zero;
            double volume = 0.0;
            Vector3 origin = root.transform.position;
            foreach (Vector3[] t in Triangles(root)) {
                Vector3 a = t[0] - origin, b = t[1] - origin, c = t[2] - origin;
                // Unity's front faces turn clockwise as seen from the front, so (b - a) x (c - a) points out of the solid.
                flux += Vector3.Cross(b - a, c - a) * 0.5f;
                volume += Vector3.Dot(a, Vector3.Cross(b, c)) / 6.0;
            }
            return (flux, (float)volume);
        }

        static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c) {
            float Side(Vector2 u, Vector2 v) => (v.x - u.x) * (p.y - u.y) - (v.y - u.y) * (p.x - u.x);
            float d1 = Side(a, b), d2 = Side(b, c), d3 = Side(c, a);
            // Strictly inside: a point on an edge two triangles share is in neither.
            return d1 > 0f && d2 > 0f && d3 > 0f || d1 < 0f && d2 < 0f && d3 < 0f;
        }
    }
}
