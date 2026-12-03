using System.Collections.Generic;
using NUnit.Framework;
using Unity.XR.CoreUtils;
using UnityEngine;

namespace Acurati.StarterKit.Tests {
    public class PlayerTests {
        [TestCase(PlayerModePreference.Auto, false, false, PlayerMode.Desktop)]
        [TestCase(PlayerModePreference.Auto, false, true, PlayerMode.VirtualJoystick)]
        [TestCase(PlayerModePreference.Auto, true, true, PlayerMode.VR)]
        [TestCase(PlayerModePreference.VR, false, false, PlayerMode.Desktop)]
        [TestCase(PlayerModePreference.VR, false, true, PlayerMode.VirtualJoystick)]
        [TestCase(PlayerModePreference.PointAndClick, false, true, PlayerMode.PointAndClick)]
        [TestCase(PlayerModePreference.VirtualJoystick, false, false, PlayerMode.VirtualJoystick)]
        [TestCase(PlayerModePreference.PointAndClick, true, false, PlayerMode.PointAndClick)]
        [TestCase(PlayerModePreference.Desktop, false, true, PlayerMode.Desktop)]
        public void ModeResolution(PlayerModePreference preference, bool xr, bool touch, PlayerMode expected) {
            Assert.That(PlayerModeDetection.Resolve(preference, xr, touch), Is.EqualTo(expected));
        }

        [Test]
        public void ThumbOnTheLeftIsTheStick() {
            var go = new GameObject("Player");
            try {
                var joystick = go.AddComponent<VirtualJoystickInput>();
                float radius = joystick.StickRadius;
                var start = new Vector2(Screen.width * 0.2f, Screen.height * 0.3f);

                joystick.BeginTouch(1, start);
                joystick.MoveTouch(1, start + Vector2.up * (radius * 0.1f));
                Assert.That(joystick.Move, Is.EqualTo(Vector2.zero), "in the dead zone");

                joystick.MoveTouch(1, start + Vector2.up * radius);
                Assert.That(joystick.Move.y, Is.EqualTo(1f).Within(1e-4f));
                Assert.That(joystick.IsSprinting, Is.False);

                joystick.MoveTouch(1, start + Vector2.right * (radius * 2f));
                Assert.That(joystick.Move.x, Is.EqualTo(1f).Within(1e-4f));
                Assert.That(joystick.Knob.magnitude, Is.EqualTo(1f).Within(1e-4f));
                Assert.That(joystick.IsSprinting, Is.True);

                joystick.EndTouch(1);
                Assert.That(joystick.IsStickHeld, Is.False);
                Assert.That(joystick.Move, Is.EqualTo(Vector2.zero));
            } finally {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void OtherFingersLook() {
            var go = new GameObject("Player");
            try {
                var motor = go.AddComponent<CharacterMotor>();
                var joystick = go.AddComponent<VirtualJoystickInput>();
                SetMotor(joystick, motor);
                var right = new Vector2(Screen.width * 0.8f, Screen.height * 0.5f);

                joystick.BeginTouch(1, right);
                Assert.That(joystick.IsStickHeld, Is.False);

                // Dragging the world: a drag to the right turns left.
                joystick.MoveTouch(1, right + Vector2.right * 100f);
                Assert.That(Mathf.DeltaAngle(0f, go.transform.eulerAngles.y), Is.LessThan(0f));

                // With the stick held, a second thumb on the left looks too.
                var left = new Vector2(Screen.width * 0.2f, Screen.height * 0.3f);
                joystick.BeginTouch(2, left);
                joystick.BeginTouch(3, left);
                float yaw = go.transform.eulerAngles.y;
                joystick.MoveTouch(3, left + Vector2.left * 100f);
                Assert.That(Mathf.DeltaAngle(yaw, go.transform.eulerAngles.y), Is.GreaterThan(0f));
                Assert.That(joystick.Move, Is.EqualTo(Vector2.zero));
            } finally {
                Object.DestroyImmediate(go);
            }
        }

        sealed class Offer : IExplainedInteraction, ICombiningInteraction {
            public string Missing;
            public bool Combining;
            public bool Combines(Interactor interactor) => Combining;
            public string DisplayName => "Offer";
            public InteractionButton Asks;
            public InteractionButton Button => Asks;
            public bool IsAvailable(Interactor interactor) => true;
            public string GetMissing(Interactor interactor) => Missing;
            public void Execute(Interactor interactor) { }
        }

        static (int, TouchIcon)[] Places(IInteraction[] offers, bool carrying, params InteractionButton[] buttons) {
            var places = new System.Collections.Generic.List<TouchAction>();
            TouchActions.Place(offers, buttons, TouchActions.DefaultBindings, carrying, null, places);
            return places.ConvertAll(p => (p.Index, p.Icon)).ToArray();
        }

        [Test]
        public void CarryingPutsUseByTheThumbThenDropThenInteract() {
            var offers = new IInteraction[] { new Offer(), new Offer(), new Offer() };

            var places = Places(offers, true, InteractionButton.Interact, InteractionButton.Use, InteractionButton.Drop);

            Assert.That(places, Is.EqualTo(new[] { (1, TouchIcon.Use), (2, TouchIcon.Drop), (0, TouchIcon.Interact) }));
        }

        [Test]
        public void ACombiningActionTakesUseFromTheHeldItemsOwn() {
            // "Light stove" on the stove aimed at; the candle's "Blow out" and a Use action in hand.
            var lightStove = new Offer { Combining = true };
            var putOut = new Offer();
            var blowOut = new Offer();
            var available = new List<IInteraction> { putOut, lightStove, blowOut };
            var buttons = new List<InteractionButton> { InteractionButton.Interact, InteractionButton.Interact, InteractionButton.Use };

            Interactor.GiveUseToCombined(null, available, buttons);

            Assert.That(available, Is.EqualTo(new[] { putOut, lightStove }));
            Assert.That(buttons, Is.EqualTo(new[] { InteractionButton.Interact, InteractionButton.Use }));
        }

        [Test]
        public void WithoutACombiningActionTheButtonsStay() {
            var available = new List<IInteraction> { new Offer(), new Offer() };
            var buttons = new List<InteractionButton> { InteractionButton.Interact, InteractionButton.Use };

            Interactor.GiveUseToCombined(null, available, buttons);

            Assert.That(available.Count, Is.EqualTo(2));
            Assert.That(buttons, Is.EqualTo(new[] { InteractionButton.Interact, InteractionButton.Use }));
        }

        [Test]
        public void ACombiningActionKeepsAButtonItAsksFor() {
            var available = new List<IInteraction> { new Offer { Combining = true, Asks = InteractionButton.Other }, new Offer() };
            var buttons = new List<InteractionButton> { InteractionButton.Other, InteractionButton.Use };

            Interactor.GiveUseToCombined(null, available, buttons);

            Assert.That(available.Count, Is.EqualTo(2));
            Assert.That(buttons, Is.EqualTo(new[] { InteractionButton.Other, InteractionButton.Use }));
        }

        [Test]
        public void ACombiningActionLeavesOnlyItselfAndDrop() {
            var offers = new IInteraction[] { new Offer { Combining = true }, new Offer(), new Offer() };

            var places = Places(offers, true, InteractionButton.Interact, InteractionButton.Use, InteractionButton.Drop);

            Assert.That(places, Is.EqualTo(new[] { (0, TouchIcon.Use), (2, TouchIcon.Drop) }));
        }

        [Test]
        public void DropKeepsItsPlaceWithNothingToUse() {
            var places = Places(new IInteraction[] { new Offer() }, true, InteractionButton.Drop);
            Assert.That(places, Is.EqualTo(new[] { (-1, TouchIcon.Use), (0, TouchIcon.Drop) }));
        }

        [Test]
        public void EveryActionGetsAButtonAsOnAController() {
            var item = new GameObject("Item");
            try {
                var grab = item.AddComponent<Grab>();
                var offers = new IInteraction[] { grab, new Offer(), new Offer() };
                var interact = InteractionButton.Interact;

                // The second action on an object goes on Other; the third has no binding left.
                var places = Places(offers, false, interact, interact, interact);

                Assert.That(places, Is.EqualTo(new[] { (0, TouchIcon.PickUp), (1, TouchIcon.Other), (2, TouchIcon.Other) }));
            } finally {
                Object.DestroyImmediate(item);
            }
        }
        static void SetMotor(VirtualJoystickInput joystick, CharacterMotor motor) {
            var serialized = new UnityEditor.SerializedObject(joystick);
            serialized.FindProperty("_motor").objectReferenceValue = motor;
            serialized.ApplyModifiedPropertiesWithoutUndo();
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
