using System.Collections.Generic;
using System.Linq;
using Acurati.Demo.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Acurati.Demo.Tests {
    /// <summary>
    /// Playground's buildings are meshes made by code, and let light through where their faces do not share whole edges: where the
    /// corner of one lies in the middle of another's edge, the GPU leaves single pixels open, bright dots in a dark room. These look
    /// at the geometry alone, so they draw nothing. Other leaks, such as a gap that no edge touches, they do not find.
    /// </summary>
    public sealed class BuildingMeshTests {
        const string Folder = "Assets/Playground/";
        // Places closer than this are one corner; an edge passes through a corner that is as close to it.
        const float Same = 0.0001f;
        // A corner this close to an edge's end belongs to a piece laid on purpose a little past it.
        const float End = 0.002f;

        // The parts that keep light in or out. Logs, boards and furniture overlap and lie in front of them.
        [TestCase("Cellar/Cellar.prefab", "Room/Walls/Stones")]
        [TestCase("Cellar/Cellar.prefab", "Room/Walls/Earth")]
        [TestCase("Cellar/Cellar.prefab", "Room/Ceiling")]
        [TestCase("Cellar/Cellar.prefab", "Room/Floor")]
        public void NoCornerLiesInTheMiddleOfAnEdge(string prefab, string part) {
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(Folder + prefab);
            Assert.IsNotNull(root, prefab);
            Transform at = root.transform.Find(part);
            Assert.IsNotNull(at, $"{prefab} has no {part}: name the part that closes the room instead.");
            var triangles = new List<Vector3>();
            foreach (MeshFilter filter in at.GetComponentsInChildren<MeshFilter>()) {
                Add(filter.sharedMesh, filter.transform.localToWorldMatrix, triangles);
            }
            AssertNoCracks(triangles, part);
        }

        [Test]
        public void TheCabinsRoomHasNoCracks() =>
            AssertRoomHasNoCracks(AssetDatabase.LoadAssetAtPath<GameObject>(Folder + "Cabin/Cabin.prefab").transform.Find("Room"), "the cabin's room");

        /// <summary>
        /// The shed's room is the scene's own: read where it is open, and else opened for as long as it takes.
        /// </summary>
        [Test]
        public void TheShedsRoomHasNoCracks() {
            const string path = Folder + "Playground.unity";
            Scene scene = SceneManager.GetSceneByPath(path);
            bool open = scene.isLoaded;
            if (!open) scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            try {
                GameObject level = scene.GetRootGameObjects().FirstOrDefault(root => root.name == "Level");
                Transform room = level != null ? level.transform.Find("Shed/Room") : null;
                Assert.IsNotNull(room, "Playground has no Level/Shed/Room");
                AssertRoomHasNoCracks(room, "the shed's room");
            } finally {
                if (!open) EditorSceneManager.CloseScene(scene, true);
            }
        }

        /// <summary>What the Room tool allows and neither house has: doors out of line, openings up to the ceiling, a hatch at a wall, a step to the next room.</summary>
        [Test]
        public void RoomsOfAnyLayoutHaveNoCracks() {
            RoomShell.Opening Opening(RoomShell.Side wall, float offset, float width, float sill, float height) =>
                new RoomShell.Opening { Wall = wall, Offset = offset, Width = width, Sill = sill, Height = height };
            Scene scene = EditorSceneManager.NewPreviewScene();
            try {
                RoomShell Room(string name, Vector3 at, Vector3 size) {
                    var go = new GameObject(name);
                    SceneManager.MoveGameObjectToScene(go, scene);
                    go.transform.position = at;
                    var shell = go.AddComponent<RoomShell>();
                    shell.Size = size;
                    return shell;
                }
                RoomShell first = Room("First", new Vector3(3.3f, 0.1f, -7.7f), new Vector3(4f, 2.6f, 5f));
                first.Openings.Add(Opening(RoomShell.Side.North, 0.1f, 1f, 0.6f, 1.6f));
                first.Openings.Add(Opening(RoomShell.Side.South, 0.4f, 1f, 0f, 2.1f));
                first.Openings.Add(Opening(RoomShell.Side.South, -1f, 0.7f, 0.9f, 1.7f));
                first.Openings.Add(Opening(RoomShell.Side.East, 0.35f, 0.9f, 0f, 2.6f));
                first.Openings.Add(Opening(RoomShell.Side.West, -0.2f, 1.1f, 0f, 2f));
                first.FloorHoles.Add(new Rect(-2f, 0.7f, 0.9f, 1f));
                first.FloorHoles.Add(new Rect(0.2f, -0.6f, 0.8f, 0.7f));
                // Its floor is level with the sill of the first one's opening.
                RoomShell second = Room("Second", new Vector3(3.3f, 0.7f, -7.7f + 2.5f + 2f * first.Wall + 1.5f), new Vector3(4f, 2.4f, 3f));
                second.Openings.Add(Opening(RoomShell.Side.North, -0.3f, 1f, 0f, 2.1f));
                RoomShellEditor.Rebuild(first, second);
                AssertRoomHasNoCracks(first.transform, "the first room");
                AssertRoomHasNoCracks(second.transform, "the second room");
            } finally {
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        // The Room tool's output: its inner faces and the openings' near halves. Its outer faces have cracks that light no room.
        static void AssertRoomHasNoCracks(Transform room, string what) {
            var shell = new SerializedObject(room.GetComponent("RoomShell"));
            Vector3 size = shell.FindProperty("_size").vector3Value;
            var inner = new Bounds(room.position + Vector3.up * size.y / 2f, size + Vector3.one * (1.2f * shell.FindProperty("_wall").floatValue));
            var all = new List<Vector3>();
            foreach (MeshFilter filter in room.Find("Model").GetComponentsInChildren<MeshFilter>()) {
                Add(filter.sharedMesh, filter.transform.localToWorldMatrix, all);
            }
            int faces = Enumerable.Range(0, all.Count / 3).Count(i => inner.Contains(all[i * 3]) && inner.Contains(all[i * 3 + 1]) && inner.Contains(all[i * 3 + 2]));
            // Its floor, ceiling and walls at least: blocks laid side by side, as an older tool made them, leave none of their faces here.
            Assert.GreaterOrEqual(faces, 12, $"{what} has too few faces inside. Press Rebuild Rooms on its Room Shell.");
            AssertNoCracks(all, what, inner.Contains);
        }

        [Test]
        public void TheGroundHasNoCracksRoundTheHatch() {
            var triangles = new List<Vector3>();
            Add(AssetDatabase.LoadAssetAtPath<Mesh>(Folder + "Cellar/Yard Ground.asset"), Matrix4x4.Scale(new Vector3(30f, 0.1f, 30f)), triangles);
            AssertNoCracks(triangles, "the ground");
        }

        [Test]
        public void ACornerInTheMiddleOfAnEdgeIsFound() {
            Vector3 V(float x, float z) => new Vector3(x, 0f, z);
            // One long rectangle against two short ones.
            var split = new List<Vector3> {
                V(0, 0), V(0, 1), V(2, 1), V(0, 0), V(2, 1), V(2, 0),
                V(0, 1), V(0, 2), V(1, 2), V(0, 1), V(1, 2), V(1, 1),
                V(1, 1), V(1, 2), V(2, 2), V(1, 1), V(2, 2), V(2, 1),
            };
            Assert.AreEqual(1, Cracks(split).Count);
            Assert.AreEqual(0, Cracks(split.Skip(6).ToList()).Count, "two that share their whole edge");
        }

        [TestCase("Barrel")]
        [TestCase("Barrel Tall")]
        [TestCase("Keg")]
        public void NoLightPassesBetweenTheStaves(string barrel) {
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{Folder}Cellar/{barrel}.asset");
            Assert.IsNotNull(mesh, barrel);
            var go = new GameObject("Barrel") { hideFlags = HideFlags.HideAndDontSave };
            try {
                var solid = go.AddComponent<MeshCollider>();
                solid.sharedMesh = mesh;
                Bounds bounds = mesh.bounds;
                int open = 0;
                foreach (float height in new[] { 0.2f, 0.35f, 0.5f, 0.65f, 0.8f }) {
                    Vector3 middle = bounds.center + Vector3.up * ((height - 0.5f) * bounds.size.y);
                    for (int i = 0; i < 1440; i++) {
                        Vector3 outward = Quaternion.Euler(0f, i * 0.25f, 0f) * Vector3.forward;
                        // To the middle only: past it, the far side's inside would not count as closed.
                        if (!solid.Raycast(new Ray(middle + outward * 2f, -outward), out _, 1.99f)) open++;
                    }
                }
                Assert.AreEqual(0, open, "of 7,200 rays towards the middle meet no wood");
            } finally {
                Object.DestroyImmediate(go);
            }
        }

        static void Add(Mesh mesh, Matrix4x4 place, List<Vector3> triangles) {
            Assert.IsNotNull(mesh);
            Vector3[] vertices = mesh.vertices;
            triangles.AddRange(mesh.triangles.Select(i => place.MultiplyPoint3x4(vertices[i])));
        }

        static void AssertNoCracks(List<Vector3> triangles, string what, System.Func<Vector3, bool> where = null) {
            Assert.IsNotEmpty(triangles, what);
            List<string> cracks = Cracks(triangles, where);
            Assert.IsEmpty(cracks.Take(10), $"{cracks.Count} corners in the middle of an edge in {what}. Lay it out as a grid cut at every hole's edges (Shape.Cells).");
        }

        // A surface that goes on past the edge, such as a wall that reaches a little under the floor, is seen in place of what is
        // behind it. It may be of several faces: it has to be there all round the corner, 2 mm away.
        static bool Backed(Vector3 corner, Vector3 from, Vector3 to, List<Vector3> triangles) {
            bool Holds(int i, Vector3 normal, Vector3 p, float margin) {
                for (int k = 0; k < 3; k++) {
                    Vector3 a = triangles[i + k], b = triangles[i + (k + 1) % 3];
                    if (Vector3.Dot(Vector3.Cross(normal, (b - a).normalized), p - a) < margin) return false;
                }
                return true;
            }
            Vector3 Normal(int i) => Vector3.Cross(triangles[i + 1] - triangles[i], triangles[i + 2] - triangles[i]).normalized;
            var touching = new List<(int triangle, Vector3 normal)>();
            for (int i = 0; i < triangles.Count; i += 3) {
                // Not the face whose edge it is.
                bool Has(Vector3 p) => Enumerable.Range(i, 3).Any(k => (triangles[k] - p).sqrMagnitude < Same * Same);
                if (Has(from) && Has(to)) continue;
                Vector3 normal = Normal(i);
                if (normal != Vector3.zero && Mathf.Abs(Vector3.Dot(corner - triangles[i], normal)) < Same && Holds(i, normal, corner, -Same)) touching.Add((i, normal));
            }
            return touching.Any(face => {
                Vector3 side = Vector3.Cross(face.normal, Mathf.Abs(face.normal.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
                return Enumerable.Range(0, 8).All(k => {
                    Vector3 p = corner + Quaternion.AngleAxis(k * 45f + 20f, face.normal) * side * 0.002f;
                    return touching.Any(other => Vector3.Dot(other.normal, face.normal) > 0.9999f && Holds(other.triangle, other.normal, p, -Same));
                });
            });
        }

        // Only an edge that one triangle has can open: two that share theirs are drawn without a gap.
        static List<string> Cracks(List<Vector3> triangles, System.Func<Vector3, bool> where = null) {
            var corners = new List<Vector3>();
            var cells = new Dictionary<Vector3Int, List<int>>();
            int Corner(Vector3 p) {
                Vector3Int cell = Vector3Int.FloorToInt(p / (4f * Same));
                for (int x = -1; x <= 1; x++) {
                    for (int y = -1; y <= 1; y++) {
                        for (int z = -1; z <= 1; z++) {
                            if (!cells.TryGetValue(cell + new Vector3Int(x, y, z), out List<int> near)) continue;
                            foreach (int i in near) if ((corners[i] - p).sqrMagnitude < Same * Same) return i;
                        }
                    }
                }
                if (!cells.TryGetValue(cell, out List<int> own)) cells.Add(cell, own = new List<int>());
                own.Add(corners.Count);
                corners.Add(p);
                return corners.Count - 1;
            }
            int[] index = triangles.Select(Corner).ToArray();
            var uses = new Dictionary<(int, int), int>();
            for (int i = 0; i < index.Length; i += 3) {
                for (int k = 0; k < 3; k++) {
                    int a = index[i + k], b = index[i + (k + 1) % 3];
                    if (a == b) continue;
                    (int, int) edge = (Mathf.Min(a, b), Mathf.Max(a, b));
                    uses[edge] = uses.TryGetValue(edge, out int n) ? n + 1 : 1;
                }
            }
            (int a, int b)[] open = uses.Where(e => e.Value == 1).Select(e => e.Key).ToArray();
            int[] rim = open.SelectMany(e => new[] { e.a, e.b }).Distinct().Where(i => where == null || where(corners[i])).ToArray();
            var found = new List<string>();
            foreach ((int a, int b) in open) {
                Vector3 from = corners[a], along = corners[b] - from;
                float length = along.magnitude;
                along /= length;
                foreach (int i in rim) {
                    Vector3 to = corners[i] - from;
                    float share = Vector3.Dot(to, along);
                    if (share > End && share < length - End && (to - along * share).sqrMagnitude < Same * Same) {
                        if (!Backed(corners[i], from, corners[b], triangles)) found.Add($"{corners[i]:F3} on the edge from {from:F3} to {corners[b]:F3}");
                    }
                }
            }
            return found;
        }
    }
}
