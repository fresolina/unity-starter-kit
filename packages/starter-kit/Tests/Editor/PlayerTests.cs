using NUnit.Framework;
using Unity.XR.CoreUtils;
using UnityEngine;

namespace Acurati.StarterKit.Tests {
    public class PlayerTests {
        [TestCase(PlayerModePreference.Auto, false, false, PlayerMode.Desktop)]
        [TestCase(PlayerModePreference.Auto, false, true, PlayerMode.PointAndClick)]
        [TestCase(PlayerModePreference.Auto, true, true, PlayerMode.VR)]
        [TestCase(PlayerModePreference.VR, false, false, PlayerMode.Desktop)]
        [TestCase(PlayerModePreference.VR, false, true, PlayerMode.PointAndClick)]
        [TestCase(PlayerModePreference.PointAndClick, true, false, PlayerMode.PointAndClick)]
        [TestCase(PlayerModePreference.Desktop, false, true, PlayerMode.Desktop)]
        public void ModeResolution(PlayerModePreference preference, bool xr, bool touch, PlayerMode expected) {
            Assert.That(PlayerModeDetection.Resolve(preference, xr, touch), Is.EqualTo(expected));
        }

        [Test]
        public void XrTeleportPutsHeadAboveTargetFacingYaw() {
            Transform head = CreateXrRig(out GameObject root, out XrPlayerRig rig);
            try {
                // The player stands off-centre in the room, turned away from the origin's forward.
                head.SetLocalPositionAndRotation(new Vector3(0.5f, 1.7f, -0.3f), Quaternion.Euler(10f, 60f, 0f));

                rig.Teleport(new Vector3(10f, 2f, 5f), 180f);

                Vector3 feet = rig.FeetPosition;
                Assert.That(Vector3.Distance(feet, new Vector3(10f, 2f, 5f)), Is.LessThan(1e-4f));
                Assert.That(head.position.y, Is.EqualTo(3.7f).Within(1e-4f));
                Assert.That(Mathf.DeltaAngle(head.eulerAngles.y, 180f), Is.EqualTo(0f).Within(1e-3f));
            } finally {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void XrPlaceHeadMovesEyesToPose() {
            Transform head = CreateXrRig(out GameObject root, out XrPlayerRig rig);
            try {
                head.localPosition = new Vector3(-0.2f, 1.6f, 0.4f);

                var target = new Pose(new Vector3(3f, 0.8f, -2f), Quaternion.Euler(0f, -90f, 0f));
                rig.PlaceHead(target);

                Assert.That(Vector3.Distance(head.position, target.position), Is.LessThan(1e-4f));
                Assert.That(Mathf.DeltaAngle(head.eulerAngles.y, -90f), Is.EqualTo(0f).Within(1e-3f));
            } finally {
                Object.DestroyImmediate(root);
            }
        }

        /// <summary>A bare XR Origin: the root is the origin, with a camera directly under it.</summary>
        static Transform CreateXrRig(out GameObject root, out XrPlayerRig rig) {
            root = new GameObject("VR Rig");
            var camera = new GameObject("Head").AddComponent<Camera>();
            camera.transform.SetParent(root.transform, false);
            var origin = root.AddComponent<XROrigin>();
            origin.Origin = root;
            origin.Camera = camera;
            rig = root.AddComponent<XrPlayerRig>();
            return camera.transform;
        }

        [Test]
        public void GameplayInputCountsOwners() {
            object menu = new();
            object cutscene = new();
            try {
                GameplayInput.Block(menu);
                GameplayInput.Block(cutscene);
                GameplayInput.Unblock(menu);
                Assert.That(GameplayInput.IsBlocked, Is.True);
                GameplayInput.Unblock(cutscene);
                Assert.That(GameplayInput.IsBlocked, Is.False);
            } finally {
                GameplayInput.Unblock(menu);
                GameplayInput.Unblock(cutscene);
            }
        }

        [Test]
        public void OnlyBlockersThatNeedThePointerFreeTheCursor() {
            object menu = new();
            object cutscene = new();
            try {
                GameplayInput.Block(cutscene, needsCursor: false);
                Assert.That(GameplayInput.IsBlocked, Is.True);
                Assert.That(GameplayInput.NeedsCursor, Is.False);
                GameplayInput.Block(menu);
                Assert.That(GameplayInput.NeedsCursor, Is.True);
                GameplayInput.Unblock(menu);
                Assert.That(GameplayInput.NeedsCursor, Is.False);
                Assert.That(GameplayInput.IsBlocked, Is.True);
            } finally {
                GameplayInput.Unblock(menu);
                GameplayInput.Unblock(cutscene);
            }
        }
    }
}
