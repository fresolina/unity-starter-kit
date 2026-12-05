using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TracedGi.Editor {
    /// <summary>
    /// Adds a reflection probe to each room a volume's room search found (Docs/traced-surface-gi/design.md, Placing
    /// probes): ordinary probes of type Custom without a cubemap, which the volume captures, to be moved, resized or
    /// deleted at will. A room that holds a probe already is left alone, so it can be run again.
    /// </summary>
    public static class TracedGiProbePlacer {
        public const string ParentName = "Reflection Probes";
        /// <summary>A probe stands this high above its room's floor, or halfway up a room lower than twice this.</summary>
        public const float EyeHeight = 1.5f;
        // The box reaches a voxel past the room's empty space, so that its surfaces lie just inside it, and the blend
        // ends before them: URP fades a probe out towards its box's faces.
        const float BlendDistance = 0.05f;

        /// <summary>Adds the probes to the volume's scene, as one undo step. Returns the ones added.</summary>
        public static List<ReflectionProbe> Place(TracedGiVolume volume, TracedGiRoomFinder.Result result) {
            var taken = new HashSet<int>(Object.FindObjectsByType<ReflectionProbe>(FindObjectsInactive.Include)
                .Select(p => TracedGiRoomFinder.RoomAt(result, p.transform.position)));
            var added = new List<ReflectionProbe>();
            Transform parent = null;
            int rooms = 0;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            for (int index = 0; index < result.Rooms.Count; index++) {
                TracedGiRoomFinder.Room room = result.Rooms[index];
                if (room.Exterior || room.Hidden) {
                    continue;
                }
                rooms++;
                // A room outside the volume's box (in the margin the search looks around it) gets no light from it.
                if (taken.Contains(index) || !Position(result, index, out Vector3 position) || !volume.Bounds.Contains(position)) {
                    continue;
                }
                if (parent == null) {
                    parent = Parent(volume);
                }
                var go = new GameObject($"Reflection Probe {room.Name}");
                Undo.RegisterCreatedObjectUndo(go, "Place Reflection Probes");
                Move(go, volume);
                go.transform.SetParent(parent, false);
                go.transform.position = position;
                var probe = Undo.AddComponent<ReflectionProbe>(go);
                probe.mode = ReflectionProbeMode.Custom;
                probe.resolution = 128;
                probe.boxProjection = true;
                probe.blendDistance = BlendDistance;
                Bounds box = room.Box;
                box.Expand(2f * result.VoxelSize);
                probe.size = box.size;
                probe.center = box.center - position;
                added.Add(probe);
            }
            if (added.Count > 0) {
                EditorSceneManager.MarkSceneDirty(volume.gameObject.scene);
            }
            Undo.CollapseUndoOperations(group);
            Debug.Log(rooms == 0
                ? $"{volume.name}: no rooms to place probes in. A space open to the volume's boundary, such as a room without " +
                    "a roof, counts as the exterior: place its probe by hand."
                : $"{volume.name}: added {added.Count} reflection probe{(added.Count == 1 ? "" : "s")} to {rooms} room{(rooms == 1 ? "" : "s")}" +
                    (added.Count < rooms ? "; the others hold one already or lie outside the volume's box." : "."), volume);
            return added;
        }

        static void Move(GameObject go, TracedGiVolume volume) {
            if (go.scene != volume.gameObject.scene) {
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, volume.gameObject.scene);
            }
        }

        static Transform Parent(TracedGiVolume volume) {
            foreach (GameObject root in volume.gameObject.scene.GetRootGameObjects()) {
                if (root.name == ParentName) {
                    return root.transform;
                }
            }
            var go = new GameObject(ParentName);
            Undo.RegisterCreatedObjectUndo(go, "Place Reflection Probes");
            Move(go, volume);
            return go.transform;
        }

        // In the layer of the room's voxels nearest eye height, the voxel farthest from anything that is not the room
        // (walls, furniture, a doorway's other side); among equals, the one nearest the middle of the room's box. A layer
        // without any of the room falls back to the next nearest.
        internal static bool Position(TracedGiRoomFinder.Result result, int room, out Vector3 position) {
            Bounds box = result.Rooms[room].Box;
            float voxel = result.VoxelSize;
            Vector3Int lo = Vector3Int.RoundToInt((box.min - result.Origin) / voxel);
            Vector3Int size = Vector3Int.RoundToInt(box.size / voxel);
            float eye = box.min.y + Mathf.Min(EyeHeight, 0.5f * box.size.y);
            foreach (int y in Enumerable.Range(lo.y, size.y).OrderBy(y => Mathf.Abs(result.Origin.y + (y + 0.5f) * voxel - eye))) {
                // A two-pass chamfer distance (3 along an axis, 4 diagonally) over the layer, outside the box counting as
                // not the room.
                int w = size.x + 2, h = size.z + 2;
                var distance = new int[w * h];
                for (int z = 1; z < h - 1; z++) {
                    for (int x = 1; x < w - 1; x++) {
                        Vector3 p = result.Origin + new Vector3(lo.x + x - 0.5f, y + 0.5f, lo.z + z - 0.5f) * voxel;
                        distance[x + w * z] = TracedGiRoomFinder.RoomAt(result, p) == room ? int.MaxValue / 2 : 0;
                    }
                }
                for (int z = 1; z < h - 1; z++) {
                    for (int x = 1; x < w - 1; x++) {
                        int i = x + w * z;
                        distance[i] = Mathf.Min(distance[i], distance[i - 1] + 3, distance[i - w] + 3, distance[i - w - 1] + 4, distance[i - w + 1] + 4);
                    }
                }
                for (int z = h - 2; z > 0; z--) {
                    for (int x = w - 2; x > 0; x--) {
                        int i = x + w * z;
                        distance[i] = Mathf.Min(distance[i], distance[i + 1] + 3, distance[i + w] + 3, distance[i + w + 1] + 4, distance[i + w - 1] + 4);
                    }
                }
                int best = 0;
                float bestOff = float.MaxValue;
                position = default;
                for (int z = 1; z < h - 1; z++) {
                    for (int x = 1; x < w - 1; x++) {
                        int d = distance[x + w * z];
                        if (d == 0 || d < best) {
                            continue;
                        }
                        Vector3 p = result.Origin + new Vector3(lo.x + x - 0.5f, y + 0.5f, lo.z + z - 0.5f) * voxel;
                        float off = new Vector2(p.x - box.center.x, p.z - box.center.z).sqrMagnitude;
                        if (d > best || off < bestOff) {
                            best = d;
                            bestOff = off;
                            position = p;
                        }
                    }
                }
                if (best > 0) {
                    return true;
                }
            }
            position = default;
            return false;
        }
    }
}
