using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// A volume's rooms and openings in a fixed order (Docs/texel-linked-realtime-gi/design.md, Rooms and openings): which
    /// room a point is in, and each opening's two rooms. Rooms are ordered by where they stand, not by the hierarchy or a
    /// list, so that moving a component in the hierarchy changes nothing baked; the exterior comes last.
    /// </summary>
    internal sealed class TexelLinkedGiLayout {
        internal struct Box {
            public Bounds Bounds;
            public int Room;
        }

        internal struct Portal {
            public Bounds Bounds;
            public Vector3 Centre;
            public Vector3 Outward;
            /// <summary>The room in front of the opening, against its outward direction, and the room behind it.</summary>
            public int Front;
            public int Back;
        }

        // Boxes this far apart still touch: less than the thinnest wall between two rooms.
        const float Touching = 0.02f;
        // How far past an opening's depth its rooms are looked for.
        const float Beyond = 0.05f;

        /// <summary>Interior rooms; the exterior is room <see cref="Exterior"/>.</summary>
        public int RoomCount;
        public string[] RoomNames = Array.Empty<string>();
        public Box[] Boxes = Array.Empty<Box>();
        /// <summary>Per opening, in <see cref="Openings"/>' order.</summary>
        public Portal[] Portals = Array.Empty<Portal>();
        public TexelLinkedGiOpening[] Openings = Array.Empty<TexelLinkedGiOpening>();

        public int Exterior => RoomCount;

        /// <summary>
        /// The room a point is in. Inside an opening's box, the side of its plane the point is on decides; elsewhere the
        /// room whose box holds it, else the exterior.
        /// </summary>
        public int RoomAt(Vector3 point) {
            foreach (Portal portal in Portals) {
                if (portal.Bounds.Contains(point)) {
                    return Vector3.Dot(point - portal.Centre, portal.Outward) > 0f ? portal.Back : portal.Front;
                }
            }
            return BoxRoomAt(point);
        }

        /// <summary>Whether a point is inside an opening's box.</summary>
        public bool InOpening(Vector3 point) => Portals.Any(p => p.Bounds.Contains(point));

        int BoxRoomAt(Vector3 point) {
            foreach (Box box in Boxes) {
                if (box.Bounds.Contains(point)) {
                    return box.Room;
                }
            }
            return Exterior;
        }

        /// <summary>The rooms and openings in a volume's scene that reach into its box.</summary>
        public static TexelLinkedGiLayout Of(TexelLinkedGiVolume volume) {
            Bounds area = volume.Bounds;
            IEnumerable<TexelLinkedGiRoom> rooms = UnityEngine.Object.FindObjectsByType<TexelLinkedGiRoom>(FindObjectsInactive.Exclude)
                .Where(r => r.isActiveAndEnabled && r.gameObject.scene == volume.gameObject.scene && r.Boxes().Any(b => b.Intersects(area)));
            IEnumerable<TexelLinkedGiOpening> openings = UnityEngine.Object.FindObjectsByType<TexelLinkedGiOpening>(FindObjectsInactive.Exclude)
                .Where(o => o.isActiveAndEnabled && o.gameObject.scene == volume.gameObject.scene && o.Box().Intersects(area));
            return Of(rooms, openings);
        }

        public static TexelLinkedGiLayout Of(IEnumerable<TexelLinkedGiRoom> rooms, IEnumerable<TexelLinkedGiOpening> openings) {
            var layout = new TexelLinkedGiLayout();
            // Touching boxes of one name are one room; each room is then placed by its first box's centre.
            var groups = new List<(string name, List<Bounds> boxes)>();
            foreach (TexelLinkedGiRoom room in rooms.OrderBy(r => r.RoomName, StringComparer.Ordinal).ThenBy(r => Key(r.Boxes().First().center))) {
                List<Bounds> boxes = room.Boxes().ToList();
                (string name, List<Bounds> boxes) joined = groups.FirstOrDefault(g => g.name == room.RoomName
                    && g.boxes.Any(a => boxes.Any(b => Touch(a, b))));
                if (joined.boxes != null) {
                    joined.boxes.AddRange(boxes);
                } else {
                    groups.Add((room.RoomName, boxes));
                }
            }
            groups.Sort((a, b) => Key(a.boxes[0].center).CompareTo(Key(b.boxes[0].center)));
            layout.RoomCount = groups.Count;
            layout.RoomNames = groups.Select(g => g.name).Append("Exterior").ToArray();
            layout.Boxes = groups.SelectMany((g, index) => g.boxes.Select(b => new Box { Bounds = b, Room = index })).ToArray();

            layout.Openings = openings.OrderBy(o => Key(o.Centre)).ToArray();
            layout.Portals = new Portal[layout.Openings.Length];
            for (int i = 0; i < layout.Openings.Length; i++) {
                TexelLinkedGiOpening opening = layout.Openings[i];
                (_, _, _, Vector3 outward) = opening.Frame();
                Vector3 centre = opening.Centre;
                float reach = opening.Depth * 0.5f + Beyond;
                layout.Portals[i] = new Portal {
                    Bounds = opening.Box(),
                    Centre = centre,
                    Outward = outward,
                    Front = layout.BoxRoomAt(centre - outward * reach),
                    Back = layout.BoxRoomAt(centre + outward * reach),
                };
            }
            return layout;
        }

        static bool Touch(Bounds a, Bounds b) {
            a.Expand(2f * Touching);
            return a.Intersects(b);
        }

        // Where something stands, as a key that orders it the same way every time.
        static (float, float, float) Key(Vector3 p) => ((float)Math.Round(p.x, 3), (float)Math.Round(p.z, 3), (float)Math.Round(p.y, 3));
    }
}
