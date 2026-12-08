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
        public void EachRoomGetsOneProbeClearOfItsFurniture() {
            TwoRooms();
            // A pillar in the middle of the west room, where the middle of its box is.
            GameObject pillar = Box("Pillar", new Vector3(-1.85f, 1.25f, 0f), new Vector3(0.8f, 2.5f, 0.8f));
            TracedGiVolume volume = Volume(new Vector3(9f, 6f, 5f));
            TracedGiRoomFinder.Result result = TracedGiRoomFinder.FindNow(volume);
            volume.gameObject.SetActive(true);
            var added = TracedGiProbePlacer.Place(volume, result);
            try {
                Assert.That(added.Count, Is.EqualTo(2));
                Assert.That(added.Count(p => p.transform.position.x < 0.37f), Is.EqualTo(1), "one either side of the middle wall");
                foreach (ReflectionProbe probe in added) {
                    Vector3 at = probe.transform.position;
                    Assert.That(probe.mode, Is.EqualTo(UnityEngine.Rendering.ReflectionProbeMode.Custom));
                    Assert.That(probe.customBakedTexture, Is.Null);
                    Assert.That(pillar.GetComponent<Renderer>().bounds.Contains(at), Is.False, "not inside the pillar");
                    Assert.That(at.y, Is.EqualTo(1.25f).Within(0.15f), "halfway up a room lower than twice eye height");
                    Assert.That(Mathf.Abs(at.z), Is.LessThan(1.6f), "away from the walls");
                    var box = new Bounds(at + probe.center, probe.size);
                    Assert.That(box.min.y, Is.LessThan(0f).And.GreaterThan(-0.3f), "the floor just inside the box");
                    Assert.That(box.max.z, Is.GreaterThan(2f).And.LessThan(2.3f), "the north wall just inside the box");
                }
                Assert.That(TracedGiProbePlacer.Place(volume, result), Is.Empty, "run again, nothing is added");
            } finally {
                foreach (ReflectionProbe probe in added) {
                    Track(probe.transform.parent.gameObject);
                }
            }
        }

        [Test]
        public void ANameInARoomNamesItAndNoOtherKeepsThatName() {
            TwoRooms();
            TracedGiRoomFinder.Result result = TracedGiRoomFinder.FindNow(Volume(new Vector3(9f, 6f, 5f)));
            TracedGiRoomFinder.Room second = Rooms(result).Single(r => r.Name == "Room 2");
            TracedGiRoomFinder.Room first = Rooms(result).Single(r => r.Name == "Room 1");

            // The smaller room is named what the larger one was numbered.
            TracedGiRoomFinder.Rename(result, new System.Collections.Generic.List<(Vector3, string)> { (second.Box.center, "Room 1") });

            Assert.That(second.Name, Is.EqualTo("Room 1"));
            Assert.That(first.Name, Is.EqualTo("Room 2"), "the first free number");
        }

        // Three rooms in a row, their doorways against the same side wall, as in the Rooms sample: along that wall's foot
        // the space is equally far from geometry for metres, and one room must not creep the length of it.
        [Test]
        public void ARoomDoesNotCreepAlongAWallThroughDoorwaysIntoTheNext() {
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(3.8f, 0.1f, 12.2f));
            Box("Ceiling", new Vector3(0f, 2.55f, 0f), new Vector3(3.8f, 0.1f, 12.2f));
            Box("West", new Vector3(-1.85f, 1.25f, 0f), new Vector3(0.1f, 2.5f, 12.2f));
            Box("East", new Vector3(1.85f, 1.25f, 0f), new Vector3(0.1f, 2.5f, 12.2f));
            foreach (float z in new[] { -6.05f, 6.05f }) {
                Box("End", new Vector3(0f, 1.25f, z), new Vector3(3.8f, 2.5f, 0.1f));
            }
            foreach (float z in new[] { -2f, 2f }) {
                Box("Partition", new Vector3(0.45f, 1.25f, z), new Vector3(2.7f, 2.5f, 0.1f));
                Box("Lintel", new Vector3(-1.35f, 2.25f, z), new Vector3(0.9f, 0.5f, 0.1f));
            }
            TracedGiRoomFinder.Result result = TracedGiRoomFinder.FindNow(Volume(new Vector3(6f, 5f, 14f)));

            TracedGiRoomFinder.Room[] rooms = Rooms(result);
            Assert.That(rooms.Length, Is.EqualTo(3), TracedGiRoomFinder.Summary(null, result));
            foreach (TracedGiRoomFinder.Room room in rooms) {
                Assert.That(room.Box.size.z, Is.LessThan(4.6f), $"{room.Name} keeps to its own stretch: {room.Box.min} to {room.Box.max}");
            }
            Assert.That(result.Openings.Count, Is.EqualTo(2), "a doorway between each pair of neighbours");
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
