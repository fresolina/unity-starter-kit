using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Acurati.StarterKit.Tests {
    /// <summary>The virtual joystick fed by a touchscreen's own events, as on a phone.</summary>
    public class VirtualJoystickTouchTests : InputTestFixture {
        GameObject _player;
        VirtualJoystickInput _joystick;
        Touchscreen _screen;

        public override void Setup() {
            base.Setup();
            _screen = InputSystem.AddDevice<Touchscreen>();
            _player = new GameObject("Player");
            var motor = _player.AddComponent<CharacterMotor>();
            _joystick = _player.AddComponent<VirtualJoystickInput>();
            var serialized = new UnityEditor.SerializedObject(_joystick);
            serialized.FindProperty("_motor").objectReferenceValue = motor;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        public override void TearDown() {
            Object.DestroyImmediate(_player);
            base.TearDown();
        }

        float Yaw => _player.transform.eulerAngles.y;

        // A frame: the input system takes in what happened, then the joystick reads it.
        void Frame() {
            InputSystem.Update();
            _joystick.ReadTouches();
        }

        void Down(int id, Vector2 position) {
            BeginTouch(id, position, queueEventOnly: true, screen: _screen);
            Frame();
        }

        void Drag(int id, Vector2 position) {
            MoveTouch(id, position, queueEventOnly: true, screen: _screen);
            Frame();
        }

        void Lift(int id, Vector2 position) {
            EndTouch(id, position, queueEventOnly: true, screen: _screen);
            Frame();
        }

        [Test]
        public void EveryNewFingerCountsAlsoWhileAnotherIsHeld() {
            var left = new Vector2(Screen.width * 0.2f, Screen.height * 0.3f);
            var right = new Vector2(Screen.width * 0.8f, Screen.height * 0.4f);
            Vector2 up = Vector2.up * _joystick.StickRadius;
            Vector2 aside = Vector2.right * 100f;

            int id = 1;
            for (int round = 0; round < 3; round++) {
                int stick = id++, look = id++;
                Down(stick, left);
                Assert.That(_joystick.IsStickHeld, Is.True, $"round {round}: the stick");
                Drag(stick, left + up);
                Assert.That(_joystick.Move.y, Is.GreaterThan(0.9f), $"round {round}: walking");

                float yaw = Yaw;
                Down(look, right);
                Drag(look, right + aside);
                Assert.That(Mathf.DeltaAngle(yaw, Yaw), Is.GreaterThan(0f), $"round {round}: looking while walking");
                Lift(look, right + aside);

                // A second look with the stick still held.
                int again = id++;
                yaw = Yaw;
                Down(again, right);
                Drag(again, right + aside);
                Assert.That(Mathf.DeltaAngle(yaw, Yaw), Is.GreaterThan(0f), $"round {round}: looking again");
                Lift(again, right + aside);

                Lift(stick, left + up);
                Assert.That(_joystick.IsStickHeld, Is.False, $"round {round}: the stick lifted");
                Frame();
            }
        }
    }
}
