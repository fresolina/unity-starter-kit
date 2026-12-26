using System.Collections.Generic;
using System.Linq;
using Acurati.BakedGi;
using Acurati.StarterKit.Samples;
using Acurati.TexelLinkedGi;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Acurati.Demo.Editor {
    /// <summary>Makes the geometry, the stated room and the door switches of every <see cref="RoomShell"/>.</summary>
    [CustomEditor(typeof(RoomShell))]
    public sealed class RoomShellEditor : UnityEditor.Editor {
        const string ModelName = "Model", DoorPrefix = "Door ", LeafName = "Door", PortalName = "Occlusion Portal";
        const string BackName = "Far Face";
        const string PassagePrefix = "Baked GI Passage ";
        const string DoorPrefab = "Assets/_Samples/starter-kit/Usage samples/Prefabs/Door.prefab";
        // The door model must take its light from the volume, as the walls do.
        const string DoorMaterial = "Assets/Playground/Materials/Wood.mat";
        const float LeafThickness = 0.08f;
        // How far a wall's inner face reaches behind the floor, the ceiling and the next wall.
        const float Past = 0.005f;

        public override void OnInspectorGUI() {
            DrawDefaultInspector();
            if (GUILayout.Button(new GUIContent("Rebuild Rooms",
                    "Make every Room Shell's walls and doors again: an opening is cut through the neighbour's wall too."))) {
                RebuildAll();
            }
            RoomShell shell = (RoomShell)target;
            using (new EditorGUI.DisabledScope(PrefabUtility.IsPartOfPrefabInstance(shell))) {
                if (GUILayout.Button(new GUIContent("State Room to Texel Linked GI",
                        "Add this room and its openings for Texel Linked GI, without making its walls again. Rebuild Rooms does it too."))) {
                    StateTexelLinked(shell);
                }
            }
            var volumes = Object.FindObjectsByType<BakedGiVolume>()
                .Where(v => v.gameObject.scene == shell.gameObject.scene && v.Bounds.Contains(shell.transform.position)).ToArray();
            if (volumes.Length == 1 && GUILayout.Button(new GUIContent("Rebuild Rooms and Set Up Baked GI",
                    "Replace the volume's room and portal lists from its scene shells. Use Rebuild Rooms for manual layouts."))) {
                RebuildLayout(volumes[0]);
            }
        }

        [MenuItem("GameObject/Demo/Room", false, 10)]
        static void Create(MenuCommand command) {
            var go = new GameObject("Room");
            GameObjectUtility.SetParentAndAlign(go, command.context as GameObject);
            Undo.RegisterCreatedObjectUndo(go, "Create Room");
            var shell = go.AddComponent<RoomShell>();
            shell.FloorMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/Playground/Materials/Floor.mat");
            shell.WallMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/Playground/Materials/Wall.mat");
            shell.CeilingMaterial = shell.WallMaterial;
            // Beside the rooms there are, a shared wall's two thicknesses apart.
            RoomShell last = Object.FindObjectsByType<RoomShell>().Where(r => r != shell && r.gameObject.scene == go.scene)
                .OrderBy(r => r.transform.position.x + r.Size.x * 0.5f).LastOrDefault();
            if (last != null) {
                go.transform.position = last.transform.position
                    + Vector3.right * ((last.Size.x + shell.Size.x) * 0.5f + last.Wall + shell.Wall);
                shell.Openings.Add(new RoomShell.Opening { Wall = RoomShell.Side.West, Width = 1f, Height = 2.1f, Door = true });
                go.name = $"Room {Object.FindObjectsByType<RoomShell>().Length}";
            } else {
                go.name = "Room 1";
            }
            Selection.activeGameObject = go;
            RebuildAll();
        }

        /// <summary>Rebuilds every room in the open scenes.</summary>
        public static void RebuildAll() {
            foreach (var scene in Object.FindObjectsByType<RoomShell>().GroupBy(r => r.gameObject.scene))
                RebuildShells(scene.ToArray());
        }

        /// <summary>Rebuilds these rooms, as if there were no others.</summary>
        public static void Rebuild(params RoomShell[] rooms) => RebuildShells(rooms);

        static void RebuildShells(RoomShell[] rooms, Queue<Transform> anchors = null) {
            Mesh quad = AssetDatabase.LoadAssetAtPath<Mesh>("Assets/Demo/Room Surface.asset");
            if (quad == null) throw new System.InvalidOperationException("The shared Room Surface mesh is missing.");
            // Validate every opening, including those received from neighbours, before replacing any model.
            var walls = new Dictionary<(RoomShell, RoomShell.Side), List<Hole>>();
            foreach (var room in rooms) {
                foreach (RoomShell.Side side in System.Enum.GetValues(typeof(RoomShell.Side))) {
                    var holes = Holes(room, side, rooms);
                    float half = room.Extent(side).length / 2;
                    float reached = -half;
                    foreach (var hole in holes) {
                        if (hole.From < reached || hole.To > half || hole.To <= hole.From || hole.Bottom < 0 ||
                            hole.Top > room.Size.y || hole.Top <= hole.Bottom)
                            throw new System.InvalidOperationException($"{room.name} has an overlapping or invalid opening on {side}.");
                        reached = hole.To;
                    }
                    walls.Add((room, side), holes);
                }
                for (int i = 0; i < room.FloorHoles.Count; i++) {
                    Rect hole = room.FloorHoles[i];
                    if (hole.width <= 0f || hole.height <= 0f || hole.xMin < -room.Size.x / 2 || hole.xMax > room.Size.x / 2 ||
                        hole.yMin < -room.Size.z / 2 || hole.yMax > room.Size.z / 2 || room.FloorHoles.Take(i).Any(hole.Overlaps))
                        throw new System.InvalidOperationException($"{room.name} has an overlapping or invalid hole in its floor.");
                }
            }
            foreach (RoomShell room in rooms) {
                // Unity does not let a prefab instance's children be replaced: rebuild such a room in its prefab.
                // It still counts as a neighbour, whose openings are cut through the other rooms.
                if (PrefabUtility.IsPartOfPrefabInstance(room)) {
                    continue;
                }
                Rebuild(room, quad, side => walls[(room, side)]);
                Doors(room, rooms, anchors);
                StateTexelLinked(room, rooms);
                if (!EditorSceneManager.IsPreviewScene(room.gameObject.scene)) EditorSceneManager.MarkSceneDirty(room.gameObject.scene);
            }
        }

        /// <summary>
        /// States a room and its openings to Texel Linked GI, on the room, its doorways and its passages, without touching its walls or doors, so that
        /// no other solution's bake goes stale. A door opening must have its door already (Rebuild Rooms).
        /// </summary>
        public static void StateTexelLinked(RoomShell room) {
            var rooms = room.gameObject.scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RoomShell>()).ToArray();
            StateTexelLinked(room, rooms);
            EditorSceneManager.MarkSceneDirty(room.gameObject.scene);
        }

        static void StateTexelLinked(RoomShell room, RoomShell[] rooms) {
            T On<T>(GameObject go) where T : Component {
                var component = go.TryGetComponent(out T had) ? had : Undo.AddComponent<T>(go);
                Undo.RecordObject(component, "State Room");
                return component;
            }
            On<TexelLinkedGiRoom>(room.gameObject).SetBox(new Vector3(0f, room.Size.y * 0.5f, 0f), room.Size);
            foreach ((RoomShell.Opening opening, string name) in Named(room)) {
                float depth = Depth(room, Neighbour(room, opening, rooms));
                var size = new Vector2(opening.Width, opening.Height);
                if (!opening.Door) {
                    // A passage faces outward. What else is stated on it, such as a door made by hand, stays.
                    On<TexelLinkedGiOpening>(Passage(room, opening, name, rooms).gameObject).Set(Vector3.zero, Vector3.forward, size, depth);
                    continue;
                }
                Transform doorway = room.transform.Find(name), leaf = doorway != null ? doorway.Find(LeafName) : null;
                if (leaf == null) {
                    throw new System.InvalidOperationException($"{room.name} has no door at {name}. Press Rebuild Rooms first.");
                }
                bool had = doorway.TryGetComponent(out TexelLinkedGiOpening _);
                var stated = On<TexelLinkedGiOpening>(doorway.gameObject);
                stated.Set(Vector3.zero, RoomShell.Axes(opening.Wall).outward, size, depth);
                stated.Kind = TexelLinkedGiOpening.OpeningKind.Door;
                stated.SetLeaf(leaf.GetComponentsInChildren<MeshRenderer>());
                if (!had) {
                    // Shut, as its door starts.
                    stated.Open = 0f;
                }
                On<DoorOpening>(doorway.gameObject).Door = leaf.GetComponent<Door>();
            }
        }

        // A room's openings with the names of their objects, which they keep over rebuilds: a doorway's, or a passage's.
        static IEnumerable<(RoomShell.Opening opening, string name)> Named(RoomShell room) {
            int passages = 0;
            var doors = new Dictionary<RoomShell.Side, int>();
            foreach (RoomShell.Opening opening in room.Openings) {
                if (opening.Door) {
                    doors[opening.Wall] = doors.TryGetValue(opening.Wall, out int n) ? n + 1 : 1;
                    yield return (opening, $"{DoorPrefix}{opening.Wall} {doors[opening.Wall]}");
                } else {
                    yield return (opening, PassagePrefix + ++passages);
                }
            }
        }

        // An opening without a door: an object in the middle of its bottom edge, facing outward.
        static Transform Passage(RoomShell room, RoomShell.Opening opening, string name, RoomShell[] rooms) {
            Transform passage = room.transform.Find(name);
            if (passage == null) {
                passage = new GameObject(name).transform;
                Undo.RegisterCreatedObjectUndo(passage.gameObject, "Rebuild Rooms");
                passage.SetParent(room.transform, false);
            }
            Undo.RecordObject(passage, "Rebuild Rooms");
            passage.forward = room.transform.TransformDirection(RoomShell.Axes(opening.Wall).outward);
            passage.position = room.Foot(opening) + passage.forward * (Depth(room, Neighbour(room, opening, rooms)) / 2);
            return passage;
        }

        // Generate the explicit layout only on request. Ordinary rebuilds also serve prefab generation
        // and scenes which mix hand-built geometry with shells.
        public static void RebuildLayout(BakedGiVolume volume) {
            var rooms = volume.gameObject.scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<RoomShell>())
                .Where(r => volume.Bounds.Contains(r.transform.position)).ToArray();
            if (rooms.Length == 0) throw new System.InvalidOperationException("The volume contains no Room Shells.");
            if (rooms.Any(PrefabUtility.IsPartOfPrefabInstance))
                throw new System.InvalidOperationException("Set up prefab rooms in the volume by hand.");
            bool Generated(Transform t, string prefix) => t != null && t.name.StartsWith(prefix) &&
                t.parent != null && rooms.Contains(t.parent.GetComponent<RoomShell>());
            var serialized = new SerializedObject(volume);
            var list = serialized.FindProperty("_explicitRooms");
            var portals = serialized.FindProperty("_portals");
            for (int i = 0; i < list.arraySize; i++) {
                var room = list.GetArrayElementAtIndex(i).objectReferenceValue as BakedGiRoom;
                if (room != null && !rooms.Contains(room.GetComponent<RoomShell>()))
                    throw new System.InvalidOperationException("This volume already contains hand-authored rooms. Keep its explicit layout and use Rebuild Rooms.");
            }
            for (int i = 0; i < portals.arraySize; i++) {
                var link = portals.GetArrayElementAtIndex(i);
                var door = link.FindPropertyRelative("Door").objectReferenceValue as BakedGiSwitch;
                var passage = link.FindPropertyRelative("Passage").objectReferenceValue as Transform;
                if (!(door != null && Generated(door.transform, DoorPrefix) && passage == null ||
                      door == null && Generated(passage, PassagePrefix)))
                    throw new System.InvalidOperationException("This volume already contains hand-authored portals. Use Rebuild Rooms.");
            }
            foreach (var room in rooms) {
                var corners = new Bounds(room.Size.y * 0.5f * Vector3.up, room.Size);
                if (!volume.Bounds.Contains(room.transform.TransformPoint(corners.min)) ||
                    !volume.Bounds.Contains(room.transform.TransformPoint(corners.max)))
                    throw new System.InvalidOperationException($"Fit {room.name} inside the Baked GI volume.");
            }
            var anchors = new Queue<Transform>();
            RebuildShells(rooms, anchors);
            list.arraySize = rooms.Length;
            portals.ClearArray();
            for (int i = 0; i < rooms.Length; i++) {
                var room = rooms[i];
                var from = room.GetComponent<BakedGiRoom>();
                list.GetArrayElementAtIndex(i).objectReferenceValue = from;
                foreach (var o in room.Openings) {
                    var anchor = anchors.Dequeue();
                    var other = Neighbour(room, o, rooms);
                    int index = portals.arraySize;
                    portals.arraySize = index + 1;
                    var link = portals.GetArrayElementAtIndex(index);
                    link.FindPropertyRelative("Door").objectReferenceValue = null;
                    link.FindPropertyRelative("Passage").objectReferenceValue = null;
                    link.FindPropertyRelative("From").objectReferenceValue = from;
                    link.FindPropertyRelative("To").objectReferenceValue = other == null ? null : other.GetComponent<BakedGiRoom>();
                    link.FindPropertyRelative("ToExterior").boolValue = other == null;
                    if (o.Door) {
                        link.FindPropertyRelative("Door").objectReferenceValue = anchor.GetComponent<BakedGiSwitch>();
                    } else {
                        link.FindPropertyRelative("Passage").objectReferenceValue = anchor;
                        link.FindPropertyRelative("PassageSize").vector2Value = new Vector2(o.Width, o.Height);
                        link.FindPropertyRelative("PassageDepth").floatValue = Depth(room, other);
                    }
                }
            }
            serialized.ApplyModifiedProperties();
        }

        struct Hole {
            public float From, To, Bottom, Top, Depth;
        }

        static void Rebuild(RoomShell room, Mesh quad, System.Func<RoomShell.Side, List<Hole>> holes) {
            Transform root = room.transform;
            Transform old = root.Find(ModelName);
            if (old != null) {
                Undo.DestroyObjectImmediate(old.gameObject);
            }
            var model = new GameObject(ModelName);
            Undo.RegisterCreatedObjectUndo(model, "Rebuild Rooms");
            model.transform.SetParent(root, false);

            Vector3 size = room.Size;
            float t = room.Wall;
            var surfaces = new Surfaces(model.transform, quad);
            // Cut where a doorway's sill, or the head of an opening up to the ceiling, has its corners on the edge.
            float[] Ends(bool alongX, System.Func<Hole, bool> meets) => System.Enum.GetValues(typeof(RoomShell.Side)).Cast<RoomShell.Side>()
                .Where(s => (s == RoomShell.Side.North || s == RoomShell.Side.South) == alongX).SelectMany(s => holes(s)).Where(meets)
                .SelectMany(h => new[] { h.From, h.To }).ToArray();
            bool Low(Hole h) => h.Bottom <= 0f;
            bool High(Hole h) => h.Top >= size.y;
            float[] lowX = Ends(true, Low), lowZ = Ends(false, Low), highX = Ends(true, High), highZ = Ends(false, High);
            surfaces.Slab(-t, t, size, room.FloorMaterial, room.FloorHoles, lowX, lowZ);
            surfaces.Slab(size.y, t, size, room.CeilingMaterial, System.Array.Empty<Rect>(), highX, highZ);
            foreach (RoomShell.Side side in System.Enum.GetValues(typeof(RoomShell.Side))) {
                bool alongX = side == RoomShell.Side.North || side == RoomShell.Side.South;
                Wall(surfaces, room, side, holes(side), alongX ? lowX : lowZ, alongX ? highX : highZ);
            }
            surfaces.Make(room);

            var stated = root.GetComponent<BakedGiRoom>();
            if (stated == null) {
                stated = Undo.AddComponent<BakedGiRoom>(root.gameObject);
            }
            Undo.RecordObject(stated, "Rebuild Rooms");
            stated.SetBox(new Vector3(0f, size.y * 0.5f, 0f), size);
        }

        // The holes of a wall: the room's own openings in it, and those a neighbour has facing it.
        static List<Hole> Holes(RoomShell room, RoomShell.Side side, RoomShell[] rooms) {
            (Vector3 outward, Vector3 along) = RoomShell.Axes(side);
            var holes = room.Openings.Where(o => o.Wall == side)
                .Select(o => new Hole { From = o.Offset - o.Width * 0.5f, To = o.Offset + o.Width * 0.5f, Bottom = o.Sill,
                    Top = o.Sill + o.Height, Depth = Depth(room, Neighbour(room, o, rooms)) })
                .ToList();
            foreach (RoomShell other in rooms) {
                if (other == room) {
                    continue;
                }
                foreach (RoomShell.Opening o in other.Openings) {
                    if (Neighbour(other, o, rooms) != room) {
                        continue;
                    }
                    Vector3 foot = room.transform.InverseTransformPoint(other.Foot(o));
                    Vector3 away = room.transform.InverseTransformDirection(other.transform.TransformDirection(RoomShell.Axes(o.Wall).outward));
                    if (Vector3.Dot(away, outward) > -0.9f) {
                        continue;
                    }
                    float middle = Vector3.Dot(foot, along);
                    holes.Add(new Hole { From = middle - o.Width * 0.5f, To = middle + o.Width * 0.5f, Bottom = foot.y,
                        Top = foot.y + o.Height, Depth = Depth(room, other) });
                }
            }
            // A neighbour's opening has been through the world and back: level with the floor, it is a rounding error off.
            const float Level = 0.001f;
            return holes.OrderBy(h => h.From).Select(h => {
                if (Mathf.Abs(h.Bottom) < Level) h.Bottom = 0f;
                if (Mathf.Abs(h.Top - room.Size.y) < Level) h.Top = room.Size.y;
                return h;
            }).ToList();
        }

        // The room on the far side of an opening, or null when it leads outdoors.
        static RoomShell Neighbour(RoomShell room, RoomShell.Opening opening, RoomShell[] rooms) {
            Vector3 outward = room.transform.TransformDirection(RoomShell.Axes(opening.Wall).outward);
            Vector3 foot = room.Foot(opening) + Vector3.up * (opening.Height * 0.5f);
            return rooms.FirstOrDefault(r => r != room && r.Contains(foot + outward * (Depth(room, r) + 0.001f))
                && !r.Contains(foot + outward * (Depth(room, r) - 0.001f)));
        }

        static float Depth(RoomShell room, RoomShell other) => room.Wall + (other == null ? 0f : other.Wall);

        // Keep the solid collision pieces. Emit only the exposed sides, a quad each with vertices of its own and so a chart
        // of its own, grouped into one mesh per material: a renderer per quad costs several times as much to draw.
        sealed class Surfaces {
            readonly Transform _model;
            readonly Mesh _quad;
            readonly Dictionary<Material, List<CombineInstance>> _faces = new Dictionary<Material, List<CombineInstance>>();

            public Surfaces(Transform model, Mesh quad) {
                _model = model;
                _quad = quad;
            }

            public void Solid(Vector3 centre, Vector3 size) {
                var collider = _model.gameObject.AddComponent<BoxCollider>();
                collider.center = centre;
                collider.size = size;
            }

            public void Face(Vector3 centre, Vector3 normal, Vector3 up, float width, float height, Material material) {
                if (width < 0.001f || height < 0.001f) return;
                if (material == null) material = AssetDatabase.GetBuiltinExtraResource<Material>("Default-Material.mat");
                if (!_faces.TryGetValue(material, out var faces)) _faces.Add(material, faces = new List<CombineInstance>());
                faces.Add(new CombineInstance {
                    mesh = _quad, transform = Matrix4x4.TRS(centre, Quaternion.LookRotation(-normal, up), new Vector3(width, height, 1f)),
                });
            }

            public void Slab(float bottom, float t, Vector3 size, Material material, IReadOnlyList<Rect> holes, float[] alsoX, float[] alsoZ) {
                Shape.Cells(-size.x / 2, size.x / 2, -size.z / 2, size.z / 2, holes, (x0, x1, z0, z1) => {
                    var centre = new Vector3((x0 + x1) / 2, bottom + t * 0.5f, (z0 + z1) / 2);
                    Solid(centre, new Vector3(x1 - x0, t, z1 - z0));
                    Face(centre + Vector3.up * (t * 0.5f), Vector3.up, Vector3.forward, x1 - x0, z1 - z0, material);
                    Face(centre + Vector3.down * (t * 0.5f), Vector3.down, Vector3.forward, x1 - x0, z1 - z0, material);
                }, alsoX, alsoZ);
                // The holes' sides, cut where the floor round them is. At a wall, which reaches a little under the floor in the same plane, the
                // side stands whole, just behind it and on past its ends.
                IEnumerable<float> xs = holes.SelectMany(h => new[] { h.xMin, h.xMax }).Concat(alsoX), zs = holes.SelectMany(h => new[] { h.yMin, h.yMax }).Concat(alsoZ);
                void Side(float from, float to, IEnumerable<float> cuts, System.Func<float, Vector3> at, Vector3 normal) {
                    Vector3 middle = Vector3.up * (bottom + t / 2);
                    bool atWall = Vector3.Dot(at(0f), -normal) > Vector3.Dot(size / 2, new Vector3(Mathf.Abs(normal.x), 0, Mathf.Abs(normal.z))) - 0.001f;
                    if (atWall) Face(at((from + to) / 2) + middle - normal * 0.001f, normal, Vector3.up, to - from + 0.02f, t, material);
                    else Shape.Split(from, to, cuts, (a, b) => Face(at((a + b) / 2) + middle, normal, Vector3.up, b - a, t, material));
                }
                foreach (Rect hole in holes) {
                    Side(hole.yMin, hole.yMax, zs, z => new Vector3(hole.xMin, 0, z), Vector3.right);
                    Side(hole.yMin, hole.yMax, zs, z => new Vector3(hole.xMax, 0, z), Vector3.left);
                    Side(hole.xMin, hole.xMax, xs, x => new Vector3(x, 0, hole.yMin), Vector3.forward);
                    Side(hole.xMin, hole.xMax, xs, x => new Vector3(x, 0, hole.yMax), Vector3.back);
                }
            }

            // Faces that share a corner are placed by their middles, which leaves it a rounding error apart.
            static void Snap(Mesh mesh) {
                const float Steps = 8192f;
                mesh.vertices = mesh.vertices.Select(v => new Vector3(Mathf.Round(v.x * Steps), Mathf.Round(v.y * Steps), Mathf.Round(v.z * Steps)) / Steps).ToArray();
                mesh.RecalculateBounds();
            }

            public void Make(RoomShell room) {
                foreach (var group in _faces) {
                    var mesh = new Mesh { name = $"Shell {room.name} {group.Key.name}" };
                    mesh.CombineMeshes(group.Value.ToArray(), true, true);
                    Snap(mesh);
                    var go = new GameObject(group.Key.name, typeof(MeshFilter), typeof(MeshRenderer));
                    go.transform.SetParent(_model, false);
                    // The scene keeps the mesh. A prefab made from the shell has to save it as an asset (CabinBuilder).
                    Undo.RegisterCreatedObjectUndo(mesh, "Rebuild Rooms");
                    go.GetComponent<MeshFilter>().sharedMesh = mesh;
                    go.GetComponent<MeshRenderer>().sharedMaterial = group.Key;
                    GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.ContributeGI | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic);
                }
            }
        }

        // floorEdge and ceilingEdge: where the openings of this wall and the opposite one cut the edges it meets.
        static void Wall(Surfaces surfaces, RoomShell room, RoomShell.Side side, List<Hole> holes, float[] floorEdge, float[] ceilingEdge) {
            // Holes in the floor cut its edge along this wall.
            float[] floorCuts = room.FloorHoles.SelectMany(h => side == RoomShell.Side.North || side == RoomShell.Side.South ? new[] { h.xMin, h.xMax } : new[] { h.yMin, h.yMax }).ToArray();
            (Vector3 outward, Vector3 along) = RoomShell.Axes(side);
            (float distance, float length) = room.Extent(side);
            float t = room.Wall, height = room.Size.y;
            float half = length * 0.5f;
            float end = side == RoomShell.Side.North || side == RoomShell.Side.South ? half + t : half;
            Vector3 Point(float x, float y, float z) => along * x + Vector3.up * y + outward * (distance + z);
            void Face(Vector3 centre, Vector3 normal, Vector3 up, float width, float h) =>
                surfaces.Face(centre, normal, up, width, h, room.WallMaterial);

            // The outside covers the edges of the floor and ceiling. The inside reaches a little past the room box, behind the floor, the
            // ceiling and the next wall, or single pixels of what is behind the wall show through where they meet.
            // A doorway reaches as far: a cut at the floor would leave that rim as strips of their own, which a light bake lights from outside.
            float Low(Hole hole) => hole.Bottom <= 0f ? -Past : hole.Bottom;
            float High(Hole hole) => hole.Top >= height ? height + Past : hole.Top;
            Rect[] inside = holes.Select(h => Rect.MinMaxRect(h.From, Low(h), h.To, High(h))).ToArray(), outside = holes.Select(h => Rect.MinMaxRect(h.From, h.Bottom, h.To, h.Top)).ToArray();
            void Side(float x0, float x1, float y0, float y1, float z, Vector3 normal, Rect[] cut) => Shape.Cells(x0, x1, y0, y1, cut,
                (a, b, c, d) => Face(Point((a + b) / 2, (c + d) / 2, z), normal, Vector3.up, b - a, d - c));
            Side(-end, end, -t, height + t, t, outward, outside);
            Side(-half - Past, half + Past, -Past, height + Past, 0f, -outward, inside);
            // The jambs, sill and head of an opening, cut where the wall and the floor beside them are.
            float[] acrossCuts = holes.SelectMany(h => new[] { h.From, h.To }).ToArray(), upCuts = holes.SelectMany(h => new[] { Low(h), High(h) }).ToArray();

            void Piece(float from, float to, float bottom, float top) {
                if (to <= from || top <= bottom) return;
                var size = along * (to - from) + Vector3.up * (top - bottom) + new Vector3(Mathf.Abs(outward.x), 0, Mathf.Abs(outward.z)) * t;
                surfaces.Solid(Point((from + to) / 2, (bottom + top) / 2, t / 2), size);
            }

            Face(Point(0, -t, t / 2), Vector3.down, outward, 2 * end, t);
            Face(Point(0, height + t, t / 2), Vector3.up, outward, 2 * end, t);
            if (end > half) {
                Face(Point(-end, height / 2, t / 2), -along, Vector3.up, t, height + 2 * t);
                Face(Point(end, height / 2, t / 2), along, Vector3.up, t, height + 2 * t);
            }
            float reached = -end;
            foreach (Hole hole in holes) {
                float from = hole.From, to = hole.To;
                Piece(reached, from, -t, height + t);
                Piece(from, to, -t, hole.Bottom);
                Piece(from, to, hole.Top, height + t);
                reached = to;

                // Both rooms supply their own part of the jambs, sill and lintel. An exterior
                // opening, or the thicker of two walls, also contains the far half of the portal.
                void Reveal(float start, float stop) {
                    float z = (start + stop) / 2, depth = stop - start;
                    Shape.Split(Low(hole), High(hole), upCuts, (a, b) => {
                        Face(Point(from, (a + b) / 2, z), along, Vector3.up, depth, b - a);
                        Face(Point(to, (a + b) / 2, z), -along, Vector3.up, depth, b - a);
                    });
                    Shape.Split(from, to, hole.Bottom <= 0f ? acrossCuts.Concat(floorCuts).Concat(floorEdge) : acrossCuts, (a, b) =>
                        Face(Point((a + b) / 2, hole.Bottom, z), Vector3.up, outward, b - a, depth));
                    Shape.Split(from, to, hole.Top >= height ? acrossCuts.Concat(ceilingEdge) : acrossCuts, (a, b) =>
                        Face(Point((a + b) / 2, hole.Top, z), Vector3.down, outward, b - a, depth));
                }
                float split = Mathf.Min(t, hole.Depth / 2);
                Reveal(0, split);
                if (split < t) Reveal(split, t);
            }
            Piece(reached, end, -t, height + t);
        }

        // A switch and a door per door opening, kept by name over rebuilds so that what refers to them still does.
        static void Doors(RoomShell room, RoomShell[] rooms, Queue<Transform> anchors) {
            Transform root = room.transform;
            var wanted = new HashSet<string>();
            foreach ((RoomShell.Opening opening, string name) in Named(room)) {
                wanted.Add(name);
                if (!opening.Door) {
                    Transform passage = Passage(room, opening, name, rooms);
                    anchors?.Enqueue(passage);
                    continue;
                }
                Transform door = root.Find(name);
                if (door == null) {
                    var go = new GameObject(name);
                    Undo.RegisterCreatedObjectUndo(go, "Rebuild Rooms");
                    go.transform.SetParent(root, false);
                    var added = new SerializedObject(go.AddComponent<BakedGiSwitch>());
                    // Shut, as its door starts.
                    added.FindProperty("_open").floatValue = 0f;
                    added.ApplyModifiedPropertiesWithoutUndo();
                    door = go.transform;
                }
                // The light switch spans both wall thicknesses. The leaf stays on the declaring side.
                anchors?.Enqueue(door);
                Undo.RecordObject(door, "Rebuild Rooms");
                Vector3 outward = RoomShell.Axes(opening.Wall).outward;
                float depth = Depth(room, Neighbour(room, opening, rooms));
                door.position = room.Foot(opening) + root.TransformDirection(outward) * (depth * 0.5f);
                door.localRotation = Quaternion.identity;
                var serialized = new SerializedObject(door.GetComponent<BakedGiSwitch>());
                serialized.FindProperty("_point").vector3Value = Vector3.zero;
                serialized.FindProperty("_outward").vector3Value = outward;
                serialized.FindProperty("_inside").vector3Value = -outward * (depth * 0.5f + 0.5f) + Vector3.up;
                serialized.FindProperty("_size").vector2Value = new Vector2(opening.Width, opening.Height);
                serialized.FindProperty("_thickness").floatValue = depth;
                serialized.ApplyModifiedProperties();
                Portal(depth, door, opening, outward);
                Leaf(door, opening, outward, depth);
            }
            for (int i = root.childCount - 1; i >= 0; i--) {
                Transform child = root.GetChild(i);
                if (!wanted.Contains(child.name) && (child.name.StartsWith(PassagePrefix) ||
                    child.name.StartsWith(DoorPrefix) && child.GetComponent<BakedGiSwitch>() != null)) {
                    Undo.DestroyObjectImmediate(child.gameObject);
                }
            }
        }

        // The opening as an occlusion portal, shut with the door, for Unity's occlusion culling: a unit box in the wall's slab.
        static void Portal(float depth, Transform doorway, RoomShell.Opening opening, Vector3 outward) {
            Transform child = doorway.Find(PortalName);
            if (child == null) {
                var go = new GameObject(PortalName);
                Undo.RegisterCreatedObjectUndo(go, "Rebuild Rooms");
                go.transform.SetParent(doorway, false);
                Undo.AddComponent<OcclusionPortal>(go);
                child = go.transform;
            }
            child.localPosition = Vector3.up * (opening.Height * 0.5f);
            child.localRotation = Quaternion.LookRotation(outward);
            child.localScale = new Vector3(opening.Width, opening.Height, depth);
        }

        // The usage samples' door, hinged at one side of the opening, flush with the room's wall and swinging into the room.
        static void Leaf(Transform doorway, RoomShell.Opening opening, Vector3 outward, float depth) {
            Transform leaf = doorway.Find(LeafName);
            if (leaf == null) {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(DoorPrefab);
                if (prefab == null) {
                    Debug.LogWarning($"No door at {DoorPrefab}: import the samples (scripts/setup-samples-link).", doorway);
                    return;
                }
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, doorway);
                Undo.RegisterCreatedObjectUndo(instance, "Rebuild Rooms");
                instance.name = LeafName;
                leaf = instance.transform;
            }
            // The door turns its +X towards its -Z as it opens.
            leaf.localRotation = Quaternion.LookRotation(outward);
            Vector3 right = leaf.localRotation * Vector3.right;
            leaf.localPosition = -right * (opening.Width * 0.5f) - outward * (depth * 0.5f - LeafThickness * 0.5f);
            PrefabUtility.RecordPrefabInstancePropertyModifications(leaf);
            // The leaf is two faces, the model with the collider and a copy beyond it. Neither has a probe anchor: Baked GI then
            // lights each face by the room it looks into, and fades it as the door swings into another.
            Transform model = leaf.Find(ModelName);
            Transform back = leaf.Find(BackName);
            if (back == null) {
                GameObject copy = GameObject.CreatePrimitive(PrimitiveType.Cube);
                copy.name = BackName;
                DestroyImmediate(copy.GetComponent<Collider>());
                copy.transform.SetParent(leaf, false);
                Undo.RegisterCreatedObjectUndo(copy, "Rebuild Rooms");
                back = copy.transform;
            }
            var material = AssetDatabase.LoadAssetAtPath<Material>(DoorMaterial);
            void Face(Transform face, float depth) {
                face.localPosition = new Vector3(opening.Width * 0.5f, opening.Height * 0.5f, depth);
                face.localScale = new Vector3(opening.Width, opening.Height, LeafThickness * 0.5f);
                var renderer = face.GetComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.probeAnchor = null;
                PrefabUtility.RecordPrefabInstancePropertyModifications(face);
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
            Face(model, -LeafThickness * 0.25f);
            Face(back, LeafThickness * 0.25f);
            // The points that older builds anchored the faces to.
            foreach (string old in new[] { "Near Light", "Far Light" }) {
                Transform point = doorway.Find(old);
                if (point != null) {
                    Undo.DestroyObjectImmediate(point.gameObject);
                }
            }
            // The collider keeps the whole thickness.
            var box = model.GetComponent<BoxCollider>();
            box.size = new Vector3(1f, 1f, 2f);
            box.center = new Vector3(0f, 0f, 0.5f);
            PrefabUtility.RecordPrefabInstancePropertyModifications(box);
            var light = doorway.GetComponent<RoomDoorLight>();
            if (light == null) {
                light = Undo.AddComponent<RoomDoorLight>(doorway.gameObject);
            }
            Undo.RecordObject(light, "Rebuild Rooms");
            light.Door = leaf.GetComponent<Door>();
            light.Portal = doorway.Find(PortalName)?.GetComponent<OcclusionPortal>();
        }
    }
}
