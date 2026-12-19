using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using Object = UnityEngine.Object;

namespace Acurati.StarterKit.Tests {
    /// <summary>The chase camera of a <see cref="VehicleRig"/>, alone and under a switcher, and the switcher's named rig.</summary>
    public class VehicleRigTests {
        const float Distance = 6f;
        const float Height = 2.5f;
        const float Frame = 1f / 60f;

        readonly List<GameObject> _objects = new();
        EventSystem[] _eventSystems;

        [SetUp]
        public void SetUp() {
            _eventSystems = Object.FindObjectsByType<EventSystem>(FindObjectsInactive.Include);
        }

        [TearDown]
        public void TearDown() {
            foreach (GameObject go in _objects) {
                if (go != null) Object.DestroyImmediate(go);
            }
            _objects.Clear();
            // A switcher makes the scene an event system when it has none.
            foreach (EventSystem eventSystem in Object.FindObjectsByType<EventSystem>(FindObjectsInactive.Include)) {
                if (Array.IndexOf(_eventSystems, eventSystem) < 0) Object.DestroyImmediate(eventSystem.gameObject);
            }
        }

        [Test]
        public void FollowPutsTheCameraBehindTheBodyAtOnce() {
            VehicleRig rig = CreateRig();
            Transform body = CreateBody(new Vector3(10f, 0f, 5f), 90f);

            rig.Follow(body);

            Transform camera = rig.Camera.transform;
            Assert.That(Vector3.Distance(camera.position, Behind(body)), Is.LessThan(1e-3f));
            Assert.That(camera.position.x, Is.EqualTo(10f - Distance).Within(1e-3f), "behind a body that faces +X");
            Assert.That(Vector3.Dot(Flat(camera.forward), body.forward), Is.GreaterThan(0.999f), "looks the way the body faces");
            Assert.That(camera.forward.y, Is.LessThan(0f), "and down at it");
            Assert.That(camera.right.y, Is.EqualTo(0f).Within(1e-4f), "level");
            Assert.That(rig.Head, Is.SameAs(camera));
            Assert.That(rig.FeetPosition, Is.EqualTo(body.position));
            Assert.That(rig.Supports(PlayerMode.Desktop) && rig.Supports(PlayerMode.VirtualJoystick) && rig.Supports(PlayerMode.PointAndClick));
            Assert.That(rig.Supports(PlayerMode.VR), Is.False);
            Assert.That(rig.TryGetAimRay(out Ray aim), Is.True);
            Assert.That(Vector3.Distance(aim.origin, camera.position) + Vector3.Angle(aim.direction, camera.forward), Is.LessThan(1e-3f));
        }

        [Test]
        public void TheCameraSettlesBehindABodyThatTurned() {
            VehicleRig rig = CreateRig();
            Transform body = CreateBody(Vector3.zero, 0f);
            rig.Follow(body);
            Transform camera = rig.Camera.transform;

            body.SetPositionAndRotation(new Vector3(3f, 1f, 0f), Quaternion.Euler(0f, 120f, 0f));
            rig.Tick(Frame);

            Assert.That(Vector3.Distance(camera.position, Behind(body)), Is.GreaterThan(1f), "on its way, not there at once");
            for (int i = 0; i < 30; i++) {
                rig.Tick(Frame);
                Assert.That(camera.right.y, Is.EqualTo(0f).Within(1e-4f), "level all the way round");
                Vector3 arm = camera.position - body.position;
                Assert.That(new Vector2(arm.x, arm.z).magnitude, Is.EqualTo(Distance).Within(1e-3f), "swings round at arm's length");
            }
            for (int i = 0; i < 300; i++) rig.Tick(Frame);

            Assert.That(Vector3.Distance(camera.position, Behind(body)), Is.LessThan(0.01f));
            Assert.That(Vector3.Dot(Flat(camera.forward), body.forward), Is.GreaterThan(0.999f));
        }

        [Test]
        public void TheCameraMovesTheSameAtAnyFrameRate() {
            VehicleRig slow = CreateRig();
            VehicleRig fast = CreateRig();
            Transform body = CreateBody(Vector3.zero, 0f);
            slow.Follow(body);
            fast.Follow(body);

            // A quarter of a second after the body turned: 6 frames for one camera, 60 for the other.
            body.SetPositionAndRotation(new Vector3(0f, 2f, 0f), Quaternion.Euler(0f, 90f, 0f));
            for (int i = 0; i < 6; i++) slow.Tick(0.25f / 6f);
            for (int i = 0; i < 60; i++) fast.Tick(0.25f / 60f);

            Transform a = slow.Camera.transform, b = fast.Camera.transform;
            Assert.That(Vector3.Distance(a.position, Behind(body)), Is.GreaterThan(1f), "still on its way");
            Assert.That(Vector3.Distance(a.position, b.position), Is.LessThan(1e-3f));
            Assert.That(Quaternion.Angle(a.rotation, b.rotation), Is.LessThan(3f));
        }

        [Test]
        public void TheCameraKeepsItsDistanceFromASpeedingBodyAndWidensTheView() {
            VehicleRig rig = CreateRig();
            Set(rig, "_fieldOfView", 60f);
            Set(rig, "_fieldOfViewAtSpeed", 80f);
            Set(rig, "_fullSpeed", 20f);
            Transform body = CreateBody(Vector3.zero, 0f);
            rig.Follow(body);
            Assert.That(rig.Camera.fieldOfView, Is.EqualTo(60f).Within(1e-3f));

            // Two seconds at 40 m/s, twice the full speed.
            for (int i = 0; i < 120; i++) {
                body.position += Vector3.forward * (40f * Frame);
                rig.Tick(Frame);
            }

            Assert.That(rig.Speed, Is.EqualTo(40f).Within(0.1f));
            Assert.That(rig.Camera.fieldOfView, Is.EqualTo(80f).Within(0.1f));
            Assert.That(Vector3.Distance(rig.Camera.transform.position, Behind(body)), Is.LessThan(1e-3f), "does not fall behind");
        }

        [Test]
        public void TeleportMovesTheBodyAndSnapsTheCamera() {
            VehicleRig rig = CreateRig();
            Transform body = CreateBody(Vector3.zero, 0f);
            var rigidbody = body.gameObject.AddComponent<Rigidbody>();
            rigidbody.useGravity = false;
            rig.Follow(body);
            rigidbody.linearVelocity = new Vector3(0f, 0f, 25f);
            rigidbody.angularVelocity = new Vector3(0f, 2f, 0f);
            var told = new List<(Vector3, float)>();
            rig.Teleported += (position, yaw) => told.Add((position, yaw));

            var target = new Vector3(20f, 1f, -4f);
            rig.Teleport(target, 180f);

            Assert.That(Vector3.Distance(body.position, target), Is.LessThan(1e-4f));
            Assert.That(Mathf.DeltaAngle(body.eulerAngles.y, 180f), Is.EqualTo(0f).Within(1e-3f));
            Assert.That(Vector3.Distance(rigidbody.position, target), Is.LessThan(1e-4f));
            Assert.That(rigidbody.linearVelocity, Is.EqualTo(Vector3.zero));
            Assert.That(rigidbody.angularVelocity, Is.EqualTo(Vector3.zero));
            Assert.That(told, Is.EqualTo(new[] { (target, 180f) }));
            Assert.That(Vector3.Distance(rig.Camera.transform.position, Behind(body)), Is.LessThan(1e-3f), "at once, without a tick");
            Assert.That(rig.Camera.transform.position.z, Is.EqualTo(-4f + Distance).Within(1e-3f), "behind a body that faces -Z");
            Assert.That(rig.Speed, Is.EqualTo(0f));
        }

        [Test]
        public void ACutsceneHoldsTheCameraUntilControlReturns() {
            VehicleRig rig = CreateRig();
            Transform body = CreateBody(Vector3.zero, 0f);
            rig.Follow(body);
            var changes = new List<bool>();
            rig.ControlEnabledChanged += changes.Add;
            var pose = new Pose(new Vector3(40f, 12f, 3f), Quaternion.Euler(30f, 200f, 0f));

            rig.ControlEnabled = false;
            rig.PlaceHead(pose);
            for (int i = 0; i < 10; i++) rig.Tick(Frame);

            Transform camera = rig.Camera.transform;
            Assert.That(Vector3.Distance(camera.position, pose.position), Is.LessThan(1e-4f));
            Assert.That(Quaternion.Angle(camera.rotation, pose.rotation), Is.LessThan(1e-2f));

            rig.ControlEnabled = true;
            rig.Tick(Frame);
            Assert.That(Vector3.Distance(camera.position, pose.position), Is.LessThan(8f), "glides back from where it was");
            for (int i = 0; i < 600; i++) rig.Tick(Frame);

            Assert.That(Vector3.Distance(camera.position, Behind(body)), Is.LessThan(0.01f));
            Assert.That(changes, Is.EqualTo(new[] { false, true }));
        }

        [Test]
        public void AWallBehindTheBodyPullsTheCameraIn() {
            VehicleRig rig = CreateRig();
            Set(rig, "_obstacles", ~0);
            Set(rig, "_cameraRadius", 0.3f);
            Transform body = CreateBody(new Vector3(500f, 0f, 500f), 0f);
            // The body's own collider does not count.
            body.gameObject.AddComponent<SphereCollider>().radius = 1.5f;
            GameObject wall = Track(new GameObject("Wall"));
            wall.transform.position = body.position + new Vector3(0f, 2f, -3f);
            wall.AddComponent<BoxCollider>().size = new Vector3(20f, 20f, 0.5f);
            Physics.SyncTransforms();

            rig.Follow(body);

            Transform camera = rig.Camera.transform;
            float wallFace = wall.transform.position.z + 0.25f;
            Assert.That(camera.position.z, Is.GreaterThan(wallFace + 0.25f), "on the body's side of the wall, clear of it");
            Assert.That(camera.position.z, Is.LessThan(body.position.z - 1f), "and still behind the body");

            Object.DestroyImmediate(wall);
            Physics.SyncTransforms();
            rig.Tick(Frame);
            Assert.That(camera.position.z, Is.GreaterThan(body.position.z - Distance + 1f), "out again at its own pace");
            for (int i = 0; i < 600; i++) rig.Tick(Frame);
            Assert.That(Vector3.Distance(camera.position, Behind(body)), Is.LessThan(0.01f));
        }

        [Test]
        public void UnderASwitcherTheRigIsChosenAndFollows() {
            PlayerRigSwitcher switcher = CreateSwitcher(out VehicleRig rig, out Transform body, new Vector3(-7f, 0f, 2f), 45f);
            int changes = 0;
            switcher.RigChanged += _ => changes++;

            switcher.ForceMode(PlayerMode.Desktop);
            rig.Tick(Frame);

            Assert.That(switcher.ActiveRig, Is.SameAs(rig));
            Assert.That(switcher.ExplicitRig, Is.Null);
            Assert.That(rig.Mode, Is.EqualTo(PlayerMode.Desktop));
            Assert.That(rig.gameObject.activeSelf, Is.True);
            Assert.That(changes, Is.EqualTo(1));
            Assert.That(Vector3.Distance(rig.Camera.transform.position, Behind(body)), Is.LessThan(1e-3f), "behind the body on its first frame");
        }

        [Test]
        public void UseNamesTheRigWhateverTheMode() {
            PlayerRigSwitcher switcher = CreateSwitcher(out VehicleRig walker, out Transform walkerBody, Vector3.zero, 0f);
            VehicleRig vehicle = CreateRig("Kart Rig");
            Transform kart = CreateBody(new Vector3(30f, 0f, 10f), 90f);
            vehicle.Follow(kart);
            switcher.ForceMode(PlayerMode.Desktop);
            Assert.That(switcher.ActiveRig, Is.SameAs(walker));
            var changes = new List<PlayerRig>();
            switcher.RigChanged += changes.Add;

            switcher.Use(vehicle);

            Assert.That(switcher.ActiveRig, Is.SameAs(vehicle));
            Assert.That(switcher.ExplicitRig, Is.SameAs(vehicle));
            Assert.That(vehicle.gameObject.activeSelf, Is.True);
            Assert.That(walker.gameObject.activeSelf, Is.False);
            Assert.That(kart.position, Is.EqualTo(new Vector3(30f, 0f, 10f)), "the vehicle stays where it is");
            Assert.That(changes, Is.EqualTo(new PlayerRig[] { vehicle }));

            // The mode still changes under a named rig, and the rig stays.
            switcher.ForceMode(PlayerMode.PointAndClick);
            Assert.That(switcher.ActiveRig, Is.SameAs(vehicle));
            Assert.That(switcher.Mode, Is.EqualTo(PlayerMode.PointAndClick));
            Assert.That(vehicle.Mode, Is.EqualTo(PlayerMode.PointAndClick));
            Assert.That(changes.Count, Is.EqualTo(2));

            // Using it again changes nothing.
            switcher.Use(vehicle);
            Assert.That(changes.Count, Is.EqualTo(2));

            // Out again, to stand where the vehicle is.
            switcher.Use(null, carryPlace: true);

            Assert.That(switcher.ActiveRig, Is.SameAs(walker));
            Assert.That(switcher.ExplicitRig, Is.Null);
            Assert.That(walker.gameObject.activeSelf, Is.True);
            Assert.That(vehicle.gameObject.activeSelf, Is.False);
            Assert.That(Vector3.Distance(walkerBody.position, kart.position), Is.LessThan(1e-4f));
            Assert.That(Mathf.DeltaAngle(walkerBody.eulerAngles.y, 90f), Is.EqualTo(0f).Within(1e-3f));
            Assert.That(changes[2], Is.SameAs(walker));
        }

        [Test]
        public void UseCarriesThePlaceOnlyWhenAsked() {
            PlayerRigSwitcher switcher = CreateSwitcher(out VehicleRig walker, out Transform walkerBody, new Vector3(1f, 0f, 2f), 30f);
            VehicleRig vehicle = CreateRig("Kart Rig");
            Transform kart = CreateBody(new Vector3(30f, 0f, 10f), 90f);
            vehicle.Follow(kart);
            switcher.ForceMode(PlayerMode.Desktop);
            // A frame, so that the walker looks the way its body faces.
            walker.Tick(Frame);

            switcher.Use(vehicle);
            switcher.Use(null);
            Assert.That(walkerBody.position, Is.EqualTo(new Vector3(1f, 0f, 2f)), "back where it was left");
            Assert.That(kart.position, Is.EqualTo(new Vector3(30f, 0f, 10f)));

            switcher.Use(vehicle, carryPlace: true);
            Assert.That(Vector3.Distance(kart.position, walkerBody.position), Is.LessThan(1e-4f), "the vehicle comes to the player");
            Assert.That(Mathf.DeltaAngle(kart.eulerAngles.y, 30f), Is.EqualTo(0f).Within(1e-3f));
            Assert.That(Vector3.Distance(vehicle.Camera.transform.position, Behind(kart)), Is.LessThan(1e-3f));
        }

        [Test]
        public void ANamedRigThatWasDestroyedGivesWayToTheModes() {
            PlayerRigSwitcher switcher = CreateSwitcher(out VehicleRig walker, out Transform _, Vector3.zero, 0f);
            VehicleRig vehicle = CreateRig("Kart Rig");
            vehicle.Follow(CreateBody(new Vector3(30f, 0f, 10f), 90f));
            switcher.ForceMode(PlayerMode.Desktop);
            switcher.Use(vehicle);
            var changes = new List<PlayerRig>();
            switcher.RigChanged += changes.Add;

            // The vehicle goes, rig and all, and nobody tells the switcher. What its next frame does:
            Object.DestroyImmediate(vehicle.gameObject);
            switcher.LeaveDestroyedRig();

            Assert.That(switcher.ActiveRig, Is.SameAs(walker));
            Assert.That(switcher.ExplicitRig, Is.Null);
            Assert.That(walker.gameObject.activeSelf, Is.True);
            Assert.That(changes, Is.EqualTo(new PlayerRig[] { walker }));

            // And with a rig that is still there, nothing.
            switcher.LeaveDestroyedRig();
            Assert.That(changes.Count, Is.EqualTo(1));
        }

        /// <summary>Where the camera comes to rest: behind the body's heading and above its origin.</summary>
        static Vector3 Behind(Transform body) =>
            body.position - Flat(body.forward) * Distance + Vector3.up * Height;

        static Vector3 Flat(Vector3 direction) {
            direction.y = 0f;
            return direction.normalized;
        }

        /// <summary>A player: a switcher whose one rig follows a body of its own.</summary>
        PlayerRigSwitcher CreateSwitcher(out VehicleRig rig, out Transform body, Vector3 position, float yaw) {
            GameObject player = Track(new GameObject("Player"));
            var switcher = player.AddComponent<PlayerRigSwitcher>();
            rig = CreateRig("Rig", player.transform);
            body = CreateBody(position, yaw);
            Set(rig, "_body", body);
            var serialized = new UnityEditor.SerializedObject(switcher);
            UnityEditor.SerializedProperty rigs = serialized.FindProperty("_rigs");
            rigs.arraySize = 1;
            rigs.GetArrayElementAtIndex(0).objectReferenceValue = rig;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return switcher;
        }

        /// <summary>A rig with its camera as a child, as the factory builds it, and no walls to mind.</summary>
        VehicleRig CreateRig(string name = "Vehicle Rig", Transform parent = null) {
            var go = new GameObject(name);
            if (parent != null) go.transform.SetParent(parent, false);
            else Track(go);
            var camera = new GameObject("Camera").AddComponent<Camera>();
            camera.transform.SetParent(go.transform, false);
            var rig = go.AddComponent<VehicleRig>();
            Set(rig, "_distance", Distance);
            Set(rig, "_height", Height);
            Set(rig, "_obstacles", 0);
            return rig;
        }

        Transform CreateBody(Vector3 position, float yaw) {
            GameObject body = Track(new GameObject("Body"));
            body.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            return body.transform;
        }

        GameObject Track(GameObject go) {
            _objects.Add(go);
            return go;
        }

        static void Set(Object target, string field, object value) {
            var serialized = new UnityEditor.SerializedObject(target);
            UnityEditor.SerializedProperty property = serialized.FindProperty(field);
            Assert.That(property, Is.Not.Null, field);
            switch (value) {
                case float f: property.floatValue = f; break;
                case int mask: property.intValue = mask; break;
                case Object reference: property.objectReferenceValue = reference; break;
                default: Assert.Fail($"Unsupported value for {field}."); break;
            }
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
