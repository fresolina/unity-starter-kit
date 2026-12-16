using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Acurati.BakedGi.Editor {
    // Capture Unity references once. The geometry worker only sees numbers and world-space bounds.
    static class BakedGiAuthoring {
        const float Epsilon = 0.001f;

        internal static BakedGiLayout Capture(BakedGiVolume volume) {
            var rooms = volume.ExplicitRooms;
            if (rooms.Length == 0) {
                if (volume.Portals.Length != 0) throw new InvalidOperationException("Portals require an explicit room list.");
                return null;
            }
            if (rooms.Length > 253) throw new InvalidOperationException("The room grid supports 253 interiors plus exterior.");
            var boxes = new List<BakedGiLayout.Box>();
            var portals = new List<BakedGiLayout.Portal>();
            var doors = new HashSet<BakedGiSwitch>();
            for (int i = 0; i < rooms.Length; i++) {
                var room = rooms[i];
                if (room == null || !room.isActiveAndEnabled || room.gameObject.scene != volume.gameObject.scene)
                    throw new InvalidOperationException($"Room slot {i} needs an enabled room in this scene.");
                if (Array.IndexOf(rooms, room) != i) throw new InvalidOperationException($"Room {room.name} is listed twice.");
                if (!Aligned(room.transform.right) || !Aligned(room.transform.up))
                    throw new InvalidOperationException($"Room {room.name} must be axis aligned.");
                var pieces = room.ExplicitBoxes().ToList();
                foreach (Bounds bounds in pieces) {
                    if (Mathf.Min(bounds.size.x, bounds.size.y, bounds.size.z) <= 0 ||
                        !volume.Bounds.Contains(bounds.min) || !volume.Bounds.Contains(bounds.max))
                        throw new InvalidOperationException($"Room {room.name} needs a positive box within the volume.");
                    foreach (var other in boxes) {
                        if (other.Room != i && Overlap(bounds, other.Bounds))
                            throw new InvalidOperationException($"Room slots {other.Room} and {i} overlap. Make their interiors disjoint.");
                    }
                    boxes.Add(new BakedGiLayout.Box { Bounds = bounds, Room = i });
                }
                var connected = new List<Bounds> { pieces[0] };
                pieces.RemoveAt(0);
                while (pieces.Count > 0) {
                    int next = pieces.FindIndex(b => connected.Any(c => Touch(c, b)));
                    if (next < 0) throw new InvalidOperationException($"Room {room.name} has a disconnected extension.");
                    connected.Add(pieces[next]);
                    pieces.RemoveAt(next);
                }
            }

            // Stable ordering keeps switch indices identical in the mask baker, light baker and player.
            foreach (var link in volume.Portals.OrderBy(p => p.Door == null)) {
                int from = Array.IndexOf(rooms, link.From);
                int to = link.ToExterior ? rooms.Length : Array.IndexOf(rooms, link.To);
                if (from < 0 || to < 0 || from == to || (link.ToExterior && link.To != null))
                    throw new InvalidOperationException("Each portal needs two different listed rooms, or From and To Exterior.");
                if ((link.Door == null) == (link.Passage == null))
                    throw new InvalidOperationException("Assign either a Door or a permanent Passage to each portal.");
                Vector3 bottom, normal;
                Vector2 size;
                float depth;
                if (link.Door != null) {
                    if (!doors.Add(link.Door) || link.Door.gameObject.scene != volume.gameObject.scene ||
                        !link.Door.TryGetDoorway(out Plane plane, out _))
                        throw new InvalidOperationException($"Invalid or repeated switch {link.Door.name}.");
                    (bottom, _, _, size) = link.Door.Opening();
                    normal = plane.normal;
                    depth = link.Door.Thickness;
                } else {
                    if (link.Passage.gameObject.scene != volume.gameObject.scene)
                        throw new InvalidOperationException("The passage must be in the volume's scene.");
                    bottom = link.Passage.position;
                    normal = link.Passage.forward;
                    size = link.PassageSize;
                    depth = link.PassageDepth;
                }
                if (!Aligned(normal) || Mathf.Abs(normal.y) > Epsilon || size.x <= 0 || size.y <= 0 || depth <= 0)
                    throw new InvalidOperationException($"Portal {from} → {to} needs positive dimensions and an axis-aligned horizontal direction.");
                Vector3 centre = bottom + Vector3.up * (size.y * 0.5f);
                Vector3 span = Mathf.Abs(normal.x) > 0.5f ? new Vector3(depth, size.y, size.x) : new Vector3(size.x, size.y, depth);
                var opening = new Bounds(centre, span);
                if (portals.Any(p => Overlap(p.Bounds, opening)))
                    throw new InvalidOperationException($"Portal {from} → {to} overlaps another portal.");
                Vector3 past = normal * (depth * 0.5f + Epsilon);
                Vector3 across = Vector3.Cross(Vector3.up, normal);
                for (int x = -1; x <= 1; x++) {
                    for (int y = -1; y <= 1; y++) {
                        Vector3 point = centre + across * (x * (size.x * 0.5f - Epsilon)) +
                            Vector3.up * (y * (size.y * 0.5f - Epsilon));
                        if (At(point - past) != from || At(point + past) != to)
                            throw new InvalidOperationException($"Portal {from} → {to} does not meet its rooms. Check its dimensions, position and outward direction.");
                    }
                }
                portals.Add(new BakedGiLayout.Portal { From = from, To = to, Bounds = opening, Outward = normal });
            }
            // By where they stand, not by their slot: charts are cut and numbered in the boxes' order, and so are the rays.
            var placed = boxes.OrderBy(b => b.Bounds.min.x).ThenBy(b => b.Bounds.min.y).ThenBy(b => b.Bounds.min.z);
            return new BakedGiLayout { Exterior = rooms.Length, Boxes = placed.ToArray(), Portals = portals.ToArray() };

            int At(Vector3 p) {
                foreach (var box in boxes) if (box.Bounds.Contains(p)) return box.Room;
                return rooms.Length;
            }
        }

        static bool Aligned(Vector3 v) => Mathf.Max(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z)) > 0.999999f;

        static bool Touch(Bounds a, Bounds b) {
            a.Expand(2f * Epsilon);
            return a.Intersects(b);
        }

        static bool Overlap(Bounds a, Bounds b) {
            Vector3 depth = Vector3.Min(a.max, b.max) - Vector3.Max(a.min, b.min);
            return depth.x > Epsilon && depth.y > Epsilon && depth.z > Epsilon;
        }
    }
}
