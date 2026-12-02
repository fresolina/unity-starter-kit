using System.Linq;
using Acurati.TracedGi.Editor;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.TracedGi.Tests {
    /// <summary>
    /// Finding rooms (Docs/traced-surface-gi/design.md, Rooms): two rooms side by side on one floor slab, sealed, or joined by a doorway,
    /// or with a window to the outside. The rooms, the exterior and the openings between them, at the finest voxel.
    /// </summary>
    sealed class TracedGiRoomTests : TracedGiTestScene {
        static TracedGiRoomFinder.Room[] Rooms(TracedGiRoomFinder.Result result) => result.Rooms.Where(r => !r.Exterior && !r.Hidden).ToArray();

        [Test]
        public void SealedRoomsAreTwoRoomsWithNothingBetweenThem() {
            TwoRooms();
            TracedGiRoomFinder.Result result = TracedGiRoomFinder.FindNow(Volume(new Vector3(9f, 6f, 5f)));
            Assert.That(result.Error, Is.Null);
            TracedGiRoomFinder.Room[] rooms = Rooms(result);
            Assert.That(rooms.Length, Is.EqualTo(2), TracedGiRoomFinder.Summary(null, result));
            Assert.That(result.Rooms.Count(r => r.Exterior), Is.EqualTo(1), "one exterior");
            Assert.That(rooms.Any(r => r.Box.center.x < 0.37f) && rooms.Any(r => r.Box.center.x > 0.37f), "a room either side of the middle wall");
            Assert.That(result.Openings, Is.Empty, "sealed rooms have no openings");
        }

        [Test]
        public void ADoorwayIsTheOnlyOpeningBetweenTwoRooms() {
            TwoRoomsWithADoor();
            TracedGiRoomFinder.Result result = TracedGiRoomFinder.FindNow(Volume(new Vector3(9f, 6f, 5f)));
            TracedGiRoomFinder.Room[] rooms = Rooms(result);
            Assert.That(rooms.Length, Is.EqualTo(2), "the doorway does not join the rooms");
            foreach (TracedGiRoomFinder.Room room in rooms) {
                // Each room stays on its side of the middle wall: a region must not creep through the doorway.
                Assert.That(room.Box.min.x > 0.2f || room.Box.max.x < 0.55f, $"{room.Name} keeps to its side: {room.Box.min} to {room.Box.max}");
                Assert.That(room.Fill, Is.GreaterThan(0.85f), $"{room.Name} fills its box");
            }
            Assert.That(result.Openings.Count, Is.EqualTo(1), "one opening");
            TracedGiRoomFinder.Opening door = result.Openings[0];
            Assert.That(door.Area, Is.EqualTo(2f).Within(0.5f), "about the doorway's 1 x 2 m");
            Assert.That(door.Centre.x, Is.EqualTo(0.37f).Within(0.15f), "in the middle wall");
            Assert.That(Mathf.Abs(door.Centre.z), Is.LessThan(0.2f), "at the doorway");
        }

        [Test]
        public void AWindowOpensARoomToTheExterior() {
            TwoRooms();
            // A 1 m x 1 m window in the west room's west wall: the wall in four pieces around it.
            Object.DestroyImmediate(GameObject.Find("West"));
            Box("West below", new Vector3(-4.05f, 0.5f, 0f), new Vector3(0.1f, 1f, 4f));
            Box("West above", new Vector3(-4.05f, 2.25f, 0f), new Vector3(0.1f, 0.7f, 4f));
            Box("West north", new Vector3(-4.05f, 1.45f, 1.25f), new Vector3(0.1f, 0.9f, 1.5f));
            Box("West south", new Vector3(-4.05f, 1.45f, -1.25f), new Vector3(0.1f, 0.9f, 1.5f));
            TracedGiRoomFinder.Result result = TracedGiRoomFinder.FindNow(Volume(new Vector3(9f, 6f, 5f)));
            Assert.That(Rooms(result).Length, Is.EqualTo(2), "the window does not make the room exterior");
            TracedGiRoomFinder.Opening window = result.Openings.Single();
            Assert.That(result.Rooms[window.A].Exterior || result.Rooms[window.B].Exterior, "the window opens to the exterior");
            Assert.That(window.Centre.x, Is.EqualTo(-4.05f).Within(0.15f), "in the west wall");
        }
    }
}
