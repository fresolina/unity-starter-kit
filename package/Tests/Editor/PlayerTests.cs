using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Lotec.StarterKit.Tests {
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
            var root = new GameObject("VR Rig");
            try {
                var head = new GameObject("Head").transform;
                head.SetParent(root.transform, false);
                // The player stands off-centre in the room, turned away from the origin's forward.
                head.SetLocalPositionAndRotation(new Vector3(0.5f, 1.7f, -0.3f), Quaternion.Euler(10f, 60f, 0f));
                var rig = root.AddComponent<XrPlayerRig>();
                var serialized = new SerializedObject(rig);
                serialized.FindProperty("_origin").objectReferenceValue = root.transform;
                serialized.FindProperty("_head").objectReferenceValue = head;
                serialized.ApplyModifiedPropertiesWithoutUndo();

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
            var root = new GameObject("VR Rig");
            try {
                var head = new GameObject("Head").transform;
                head.SetParent(root.transform, false);
                head.localPosition = new Vector3(-0.2f, 1.6f, 0.4f);
                var rig = root.AddComponent<XrPlayerRig>();
                var serialized = new SerializedObject(rig);
                serialized.FindProperty("_head").objectReferenceValue = head;
                serialized.ApplyModifiedPropertiesWithoutUndo();

                var target = new Pose(new Vector3(3f, 0.8f, -2f), Quaternion.Euler(0f, -90f, 0f));
                rig.PlaceHead(target);

                Assert.That(Vector3.Distance(head.position, target.position), Is.LessThan(1e-4f));
                Assert.That(Mathf.DeltaAngle(head.eulerAngles.y, -90f), Is.EqualTo(0f).Within(1e-3f));
            } finally {
                Object.DestroyImmediate(root);
            }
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
    }
}
