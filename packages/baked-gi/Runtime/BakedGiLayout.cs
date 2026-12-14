using System.IO;
using UnityEngine;

namespace Acurati.BakedGi {
    // A snapshot shared by the worker, the bake and the player. IDs are volume slots. Exterior is the last probe.
    sealed class BakedGiLayout {
        internal const uint Tag = 0x3154594c; // LYT1
        internal struct Box {
            public Bounds Bounds;
            public int Room;
        }

        internal struct Portal {
            public Bounds Bounds;
            public Vector3 Outward;
            public int From, To;
        }

        internal int Exterior;
        internal Box[] Boxes;
        // Switches first in bake order, followed by permanently open passages.
        internal Portal[] Portals;

        internal int RoomAt(Vector3 point) {
            foreach (var portal in Portals) {
                if (portal.Bounds.Contains(point)) {
                    return Vector3.Dot(point - portal.Bounds.center, portal.Outward) > 0f ? portal.To : portal.From;
                }
            }
            foreach (var box in Boxes) {
                if (box.Bounds.Contains(point)) return box.Room;
            }
            return Exterior;
        }

        internal void Write(BinaryWriter writer) {
            writer.Write(Tag);
            writer.Write(Exterior);
            writer.Write(Boxes.Length);
            foreach (var box in Boxes) {
                writer.Write(box.Room);
                WriteVector(box.Bounds.center);
                WriteVector(box.Bounds.size);
            }
            writer.Write(Portals.Length);
            foreach (var portal in Portals) {
                writer.Write(portal.From);
                writer.Write(portal.To);
                WriteVector(portal.Bounds.center);
                WriteVector(portal.Bounds.size);
                WriteVector(portal.Outward);
            }

            void WriteVector(Vector3 v) {
                writer.Write(v.x);
                writer.Write(v.y);
                writer.Write(v.z);
            }
        }

        internal static BakedGiLayout Read(BinaryReader reader, int rooms) {
            Vector3 Vector() => new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            int Count(int stride) {
                int count = reader.ReadInt32();
                if (count < 0 || count * (long)stride > reader.BaseStream.Length - reader.BaseStream.Position)
                    throw new InvalidDataException("Invalid Baked GI layout length.");
                return count;
            }

            int exterior = reader.ReadInt32();
            if (exterior <= 0 || exterior != rooms) throw new InvalidDataException("Baked GI room count mismatch.");
            var boxes = new Box[Count(28)];
            for (int i = 0; i < boxes.Length; i++) {
                int room = reader.ReadInt32();
                if (room < 0 || room >= exterior) throw new InvalidDataException("Invalid Baked GI room index.");
                boxes[i] = new Box { Room = room, Bounds = new Bounds(Vector(), Vector()) };
            }
            var portals = new Portal[Count(44)];
            for (int i = 0; i < portals.Length; i++) {
                int from = reader.ReadInt32(), to = reader.ReadInt32();
                if (from < 0 || from >= exterior || to < 0 || to > exterior || from == to)
                    throw new InvalidDataException("Invalid Baked GI portal endpoints.");
                portals[i] = new Portal { From = from, To = to, Bounds = new Bounds(Vector(), Vector()), Outward = Vector() };
            }
            return new BakedGiLayout { Exterior = exterior, Boxes = boxes, Portals = portals };
        }
    }
}
