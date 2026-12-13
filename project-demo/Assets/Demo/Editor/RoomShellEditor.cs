using System.Collections.Generic;
using System.Linq;
using Acurati.BakedGi;
using Acurati.StarterKit.Samples;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Acurati.Demo.Editor {
    /// <summary>Makes the geometry, the stated room and the door switches of every <see cref="RoomShell"/>.</summary>
    [CustomEditor(typeof(RoomShell))]
    public sealed class RoomShellEditor : UnityEditor.Editor {
        const string ModelName = "Model", DoorPrefix = "Door ", LeafName = "Door", PortalName = "Occlusion Portal";
        const string BackName = "Far Face", NearName = "Near Light", FarName = "Far Light";
        const string DoorPrefab = "Assets/_Samples/starter-kit/Usage samples/Prefabs/Door.prefab";
        // The door model must take its light from the volume, as the walls do.
        const string DoorMaterial = "Assets/Playground2/Materials/Wood.mat";
        const float LeafThickness = 0.08f;

        public override void OnInspectorGUI() {
            DrawDefaultInspector();
            if (GUILayout.Button(new GUIContent("Rebuild Rooms",
                    "Make every Room Shell's walls and doors again: an opening is cut through the neighbour's wall too."))) {
                RebuildAll();
            }
        }

        [MenuItem("GameObject/Demo/Room", false, 10)]
        static void Create(MenuCommand command) {
            var go = new GameObject("Room");
            GameObjectUtility.SetParentAndAlign(go, command.context as GameObject);
            Undo.RegisterCreatedObjectUndo(go, "Create Room");
            var shell = go.AddComponent<RoomShell>();
            shell.FloorMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/Playground2/Materials/Floor.mat");
            shell.WallMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/Playground2/Materials/Wall.mat");
            shell.CeilingMaterial = shell.WallMaterial;
            // Beside the rooms there are, a shared wall's two thicknesses apart.
            RoomShell last = Object.FindObjectsByType<RoomShell>().Where(r => r != shell)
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
            RoomShell[] rooms = Object.FindObjectsByType<RoomShell>();
            foreach (RoomShell room in rooms) {
                // Unity does not let a prefab instance's children be replaced: rebuild such a room in its prefab.
                // It still counts as a neighbour, whose openings are cut through the other rooms.
                if (PrefabUtility.IsPartOfPrefabInstance(room)) {
                    continue;
                }
                Rebuild(room, rooms);
                EditorSceneManager.MarkSceneDirty(room.gameObject.scene);
            }
        }

        struct Hole {
            public float From, To, Bottom, Top;
        }

        static void Rebuild(RoomShell room, RoomShell[] rooms) {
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
            Box(model.transform, "Floor", new Vector3(0f, -t * 0.5f, 0f), new Vector3(size.x, t, size.z), room.FloorMaterial);
            Box(model.transform, "Ceiling", new Vector3(0f, size.y + t * 0.5f, 0f), new Vector3(size.x, t, size.z), room.CeilingMaterial);
            foreach (RoomShell.Side side in System.Enum.GetValues(typeof(RoomShell.Side))) {
                Wall(model.transform, room, side, Holes(room, side, rooms));
            }

            var stated = root.GetComponent<BakedGiRoom>();
            if (stated == null) {
                stated = Undo.AddComponent<BakedGiRoom>(root.gameObject);
            }
            Undo.RecordObject(stated, "Rebuild Rooms");
            stated.SetBox(new Vector3(0f, size.y * 0.5f, 0f), size);
            Doors(room);
        }

        // The holes of a wall: the room's own openings in it, and those a neighbour has facing it.
        static List<Hole> Holes(RoomShell room, RoomShell.Side side, RoomShell[] rooms) {
            (Vector3 outward, Vector3 along) = RoomShell.Axes(side);
            var holes = room.Openings.Where(o => o.Wall == side)
                .Select(o => new Hole { From = o.Offset - o.Width * 0.5f, To = o.Offset + o.Width * 0.5f, Bottom = o.Sill, Top = o.Sill + o.Height })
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
                    holes.Add(new Hole { From = middle - o.Width * 0.5f, To = middle + o.Width * 0.5f, Bottom = foot.y, Top = foot.y + o.Height });
                }
            }
            return holes.OrderBy(h => h.From).ToList();
        }

        // The room on the far side of an opening, or null when it leads outdoors.
        static RoomShell Neighbour(RoomShell room, RoomShell.Opening opening, RoomShell[] rooms) {
            Vector3 outward = room.transform.TransformDirection(RoomShell.Axes(opening.Wall).outward);
            Vector3 beyond = room.Foot(opening) + outward * (2f * room.Wall + 0.05f) + Vector3.up * (opening.Height * 0.5f);
            return rooms.FirstOrDefault(r => r != room && r.Contains(beyond));
        }

        // The wall in pieces around its holes. The north and south walls take the corners.
        static void Wall(Transform model, RoomShell room, RoomShell.Side side, List<Hole> holes) {
            (Vector3 outward, Vector3 along) = RoomShell.Axes(side);
            (float distance, float length) = room.Extent(side);
            float t = room.Wall, height = room.Size.y;
            float corner = side == RoomShell.Side.North || side == RoomShell.Side.South ? t : 0f;
            Vector3 middle = outward * (distance + t * 0.5f);
            int piece = 0;
            void Piece(float from, float to, float bottom, float top) {
                if (to - from < 1e-3f || top - bottom < 1e-3f) {
                    return;
                }
                Vector3 centre = middle + along * ((from + to) * 0.5f) + Vector3.up * ((bottom + top) * 0.5f);
                var size = new Vector3(Mathf.Abs(along.x) * (to - from) + Mathf.Abs(outward.x) * t, top - bottom,
                    Mathf.Abs(along.z) * (to - from) + Mathf.Abs(outward.z) * t);
                Box(model, $"{side} {++piece}", centre, size, room.WallMaterial);
            }
            float reached = -length * 0.5f - corner;
            foreach (Hole hole in holes) {
                float from = Mathf.Max(hole.From, -length * 0.5f), to = Mathf.Min(hole.To, length * 0.5f);
                if (from < reached || to <= from) {
                    Debug.LogWarning($"{room.name}: an opening in the {side} wall overlaps another or lies outside it, and is left out.", room);
                    continue;
                }
                Piece(reached, from, -t, height + t);
                // Under a doorway this is the threshold: the floor stops at the walls.
                Piece(from, to, -t, Mathf.Max(0f, hole.Bottom));
                Piece(from, to, Mathf.Min(height, hole.Top), height + t);
                reached = to;
            }
            Piece(reached, length * 0.5f + corner, -t, height + t);
        }

        static void Box(Transform parent, string name, Vector3 centre, Vector3 size, Material material) {
            GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            box.name = name;
            box.transform.SetParent(parent, false);
            box.transform.localPosition = centre;
            box.transform.localScale = size;
            if (material != null) {
                box.GetComponent<MeshRenderer>().sharedMaterial = material;
            }
            // Occluder and occludee, so that Unity's occlusion culling hides what lies behind a room's walls.
            GameObjectUtility.SetStaticEditorFlags(box, StaticEditorFlags.ContributeGI | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic);
        }

        // A switch and a door per door opening, kept by name over rebuilds so that what refers to them still does.
        static void Doors(RoomShell room) {
            Transform root = room.transform;
            var wanted = new HashSet<string>();
            var count = new Dictionary<RoomShell.Side, int>();
            foreach (RoomShell.Opening opening in room.Openings) {
                if (!opening.Door) {
                    continue;
                }
                count[opening.Wall] = count.TryGetValue(opening.Wall, out int n) ? n + 1 : 1;
                string name = $"{DoorPrefix}{opening.Wall} {count[opening.Wall]}";
                wanted.Add(name);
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
                // The door stands in this room's own wall, which the closed slab fills.
                Vector3 outward = RoomShell.Axes(opening.Wall).outward;
                door.position = room.Foot(opening) + root.TransformDirection(outward) * (room.Wall * 0.5f);
                door.localRotation = Quaternion.identity;
                var serialized = new SerializedObject(door.GetComponent<BakedGiSwitch>());
                serialized.FindProperty("_point").vector3Value = Vector3.zero;
                serialized.FindProperty("_outward").vector3Value = outward;
                serialized.FindProperty("_inside").vector3Value = -outward * (room.Wall * 0.5f + 0.5f) + Vector3.up;
                serialized.FindProperty("_size").vector2Value = new Vector2(opening.Width, opening.Height);
                serialized.FindProperty("_thickness").floatValue = room.Wall;
                serialized.ApplyModifiedProperties();
                Portal(room, door, opening, outward);
                Leaf(room, door, opening, outward);
            }
            for (int i = root.childCount - 1; i >= 0; i--) {
                Transform child = root.GetChild(i);
                if (child.name.StartsWith(DoorPrefix) && child.GetComponent<BakedGiSwitch>() != null && !wanted.Contains(child.name)) {
                    Undo.DestroyObjectImmediate(child.gameObject);
                }
            }
        }

        // The opening as an occlusion portal, shut with the door, for Unity's occlusion culling: a unit box in the wall's slab.
        static void Portal(RoomShell room, Transform doorway, RoomShell.Opening opening, Vector3 outward) {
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
            child.localScale = new Vector3(opening.Width, opening.Height, room.Wall);
        }

        // The usage samples' door, hinged at one side of the opening, flush with the room's wall and swinging into the room.
        static void Leaf(RoomShell room, Transform doorway, RoomShell.Opening opening, Vector3 outward) {
            Transform leaf = doorway.Find(LeafName);
            if (leaf == null) {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(DoorPrefab);
                if (prefab == null) {
                    Debug.LogWarning($"No door at {DoorPrefab}: import the samples (scripts/setup-samples-link).", room);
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
            leaf.localPosition = -right * (opening.Width * 0.5f) - outward * (room.Wall * 0.5f - LeafThickness * 0.5f);
            PrefabUtility.RecordPrefabInstancePropertyModifications(leaf);
            // The leaf is two faces, each lit by the room it looks into: the model, with the collider, and a copy beyond it.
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
            void Face(Transform face, float depth, Transform anchor) {
                face.localPosition = new Vector3(opening.Width * 0.5f, opening.Height * 0.5f, depth);
                face.localScale = new Vector3(opening.Width, opening.Height, LeafThickness * 0.5f);
                var renderer = face.GetComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.probeAnchor = anchor;
                PrefabUtility.RecordPrefabInstancePropertyModifications(face);
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
            float half = room.Wall * 0.5f;
            Face(model, -LeafThickness * 0.25f, Point(doorway, NearName, -outward * (half + 0.5f)));
            Face(back, LeafThickness * 0.25f, Point(doorway, FarName, outward * (half + room.Wall + 0.5f)));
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

        // A point a metre up on one side of the doorway, which stays put while the door swings.
        static Transform Point(Transform doorway, string name, Vector3 away) {
            Transform point = doorway.Find(name);
            if (point == null) {
                var go = new GameObject(name);
                Undo.RegisterCreatedObjectUndo(go, "Rebuild Rooms");
                go.transform.SetParent(doorway, false);
                point = go.transform;
            }
            point.localPosition = away + Vector3.up;
            return point;
        }
    }
}
