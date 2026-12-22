using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Acurati.StarterKit.Tests {
    /// <summary>The driving input fed by the devices' own events, and input kept to one player's devices.</summary>
    public class VehicleInputTests : InputTestFixture {
        readonly List<GameObject> _objects = new();
        readonly object _blocker = new();

        public override void TearDown() {
            GameplayInput.Unblock(_blocker);
            foreach (GameObject go in _objects) {
                foreach (VehicleInput input in go.GetComponentsInChildren<VehicleInput>(true)) input.StopListening();
                Object.DestroyImmediate(go);
            }
            _objects.Clear();
            base.TearDown();
        }

        [Test]
        public void ReadsTheDrivingControls() {
            var gamepad = InputSystem.AddDevice<Gamepad>();
            var keyboard = InputSystem.AddDevice<Keyboard>();
            VehicleInput input = CreateInput();
            Assert.That((input.Steer, input.Throttle, input.Brake), Is.EqualTo((0f, 0f, 0f)));

            Set(gamepad.leftStick, new Vector2(-1f, 0f));
            Set(gamepad.rightTrigger, 0.5f);
            Set(gamepad.leftTrigger, 1f);
            Assert.That(input.Steer, Is.EqualTo(-1f).Within(1e-4f));
            Assert.That(input.Throttle, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(input.Brake, Is.EqualTo(1f).Within(1e-4f));

            Set(gamepad.leftStick, Vector2.zero);
            Set(gamepad.rightTrigger, 0f);
            Set(gamepad.leftTrigger, 0f);
            Press(keyboard.dKey);
            Press(keyboard.upArrowKey);
            Assert.That(input.Steer, Is.EqualTo(1f));
            Assert.That(input.Throttle, Is.EqualTo(1f));
            Assert.That(input.Brake, Is.EqualTo(0f));

            Release(keyboard.dKey);
            Press(keyboard.leftArrowKey);
            Press(keyboard.sKey);
            Assert.That(input.Steer, Is.EqualTo(-1f));
            Assert.That(input.Brake, Is.EqualTo(1f));
        }

        /// <summary>As the guide promises, and as a prefab or a scene holds them: the copy reads what was serialized.</summary>
        [Test]
        public void ListensToTheKeysSetInTheInspector() {
            var keyboard = InputSystem.AddDevice<Keyboard>();
            var changed = new GameObject("Changed Input");
            _objects.Add(changed);
            var serialized = new SerializedObject(changed.AddComponent<VehicleInput>());
            SerializedProperty brake = serialized.FindProperty("_brake.m_Action.m_SingletonActionBindings");
            brake.GetArrayElementAtIndex(0).FindPropertyRelative("m_Path").stringValue = "<Keyboard>/leftShift";
            // One more than there were, at the end.
            brake.InsertArrayElementAtIndex(brake.arraySize - 1);
            brake.GetArrayElementAtIndex(brake.arraySize - 1).FindPropertyRelative("m_Path").stringValue = "<Keyboard>/rightShift";
            // The left key of the first composite.
            SerializedProperty steer = serialized.FindProperty("_steer.m_Action.m_SingletonActionBindings");
            steer.GetArrayElementAtIndex(1).FindPropertyRelative("m_Path").stringValue = "<Keyboard>/j";
            serialized.ApplyModifiedPropertiesWithoutUndo();

            GameObject copy = Object.Instantiate(changed);
            _objects.Add(copy);
            var input = copy.GetComponent<VehicleInput>();
            input.Listen();

            Press(keyboard.sKey);
            Assert.That(input.Brake, Is.EqualTo(0f), "the default key was replaced");
            Press(keyboard.leftShiftKey);
            Assert.That(input.Brake, Is.EqualTo(1f));
            Release(keyboard.leftShiftKey);
            Press(keyboard.rightShiftKey);
            Assert.That(input.Brake, Is.EqualTo(1f), "the added key");
            Press(keyboard.jKey);
            Assert.That(input.Steer, Is.EqualTo(-1f));
            Release(keyboard.jKey);
            Press(keyboard.dKey);
            Assert.That(input.Steer, Is.EqualTo(1f), "the rest of the composite is as it was");
        }

        [Test]
        public void ReadsNeutralWhileInputIsBlocked() {
            var gamepad = InputSystem.AddDevice<Gamepad>();
            VehicleInput input = CreateInput();
            Set(gamepad.leftStick, new Vector2(1f, 0f));
            Set(gamepad.rightTrigger, 1f);
            Set(gamepad.leftTrigger, 1f);
            Assert.That(input.Steer, Is.EqualTo(1f).Within(1e-4f));

            GameplayInput.Block(_blocker);

            Assert.That(input.IsPaused, Is.True);
            Assert.That((input.Steer, input.Throttle, input.Brake), Is.EqualTo((0f, 0f, 0f)));

            GameplayInput.Unblock(_blocker);

            Assert.That(input.Steer, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(input.Throttle, Is.EqualTo(1f).Within(1e-4f));
        }

        [Test]
        public void ReadsNeutralWhileItsRigHasControlOff() {
            var gamepad = InputSystem.AddDevice<Gamepad>();
            var rigObject = new GameObject("Vehicle Rig");
            _objects.Add(rigObject);
            var rig = rigObject.AddComponent<VehicleRig>();
            // On a child: the input finds the rig above it.
            VehicleInput input = CreateInput(parent: rigObject.transform);
            int uses = 0;
            input.UsePressed += () => uses++;
            Set(gamepad.rightTrigger, 1f);
            Assert.That(input.Throttle, Is.EqualTo(1f).Within(1e-4f));

            rig.ControlEnabled = false;
            Press(gamepad.buttonWest);
            Release(gamepad.buttonWest);

            Assert.That(input.Throttle, Is.EqualTo(0f));
            Assert.That(uses, Is.EqualTo(0));

            rig.ControlEnabled = true;

            Assert.That(input.Throttle, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(input.ConsumeUse(), Is.False, "a press made without control is dropped");
        }

        [Test]
        public void APressIsKeptUntilItIsTaken() {
            var gamepad = InputSystem.AddDevice<Gamepad>();
            VehicleInput input = CreateInput();
            int uses = 0, resets = 0;
            input.UsePressed += () => uses++;
            input.ResetPressed += () => resets++;

            // A tap that is over before anyone asks, as between two physics steps.
            Press(gamepad.buttonWest);
            Release(gamepad.buttonWest);
            InputSystem.Update();
            InputSystem.Update();

            Assert.That(uses, Is.EqualTo(1));
            Assert.That(input.ConsumeReset(), Is.False);
            Assert.That(input.ConsumeUse(), Is.True);
            Assert.That(input.ConsumeUse(), Is.False, "once");

            Press(gamepad.buttonNorth);
            Assert.That(resets, Is.EqualTo(1));
            Assert.That(input.ConsumeUse(), Is.False);
            Assert.That(input.ConsumeReset(), Is.True);
            Assert.That(input.ConsumeReset(), Is.False);
            Assert.That(uses, Is.EqualTo(1));
        }

        [Test]
        public void APressWhileBlockedIsDropped() {
            var gamepad = InputSystem.AddDevice<Gamepad>();
            VehicleInput input = CreateInput();
            int uses = 0;
            input.UsePressed += () => uses++;

            GameplayInput.Block(_blocker);
            Press(gamepad.buttonWest);
            Release(gamepad.buttonWest);
            GameplayInput.Unblock(_blocker);

            Assert.That(uses, Is.EqualTo(0));
            Assert.That(input.ConsumeUse(), Is.False);

            // And one made before the block is not taken during it, nor kept for after.
            Press(gamepad.buttonWest);
            GameplayInput.Block(_blocker);
            Assert.That(input.ConsumeUse(), Is.False);
            GameplayInput.Unblock(_blocker);
            Assert.That(input.ConsumeUse(), Is.False);
        }

        [Test]
        public void EachPlayersGamepadDrivesOnlyThatPlayer() {
            var first = InputSystem.AddDevice<Gamepad>();
            var second = InputSystem.AddDevice<Gamepad>();
            var keyboard = InputSystem.AddDevice<Keyboard>();
            VehicleInput one = CreateInput();
            VehicleInput two = CreateInput();

            // Unrestricted, every device drives both.
            Set(first.leftStick, new Vector2(1f, 0f));
            Assert.That(one.Steer, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(two.Steer, Is.EqualTo(1f).Within(1e-4f));

            one.Devices = new InputDevice[] { first };
            two.Devices = new InputDevice[] { second };
            // A frame: a value held through the change is read again on the next update.
            InputSystem.Update();

            Assert.That(one.Steer, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(two.Steer, Is.EqualTo(0f));

            Set(second.rightTrigger, 1f);
            Set(second.leftStick, new Vector2(-1f, 0f));
            Assert.That(two.Throttle, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(two.Steer, Is.EqualTo(-1f).Within(1e-4f));
            Assert.That(one.Throttle, Is.EqualTo(0f));
            Assert.That(one.Steer, Is.EqualTo(1f).Within(1e-4f));

            Press(second.buttonWest);
            Assert.That(two.ConsumeUse(), Is.True);
            Assert.That(one.ConsumeUse(), Is.False);
            Press(first.buttonNorth);
            Assert.That(one.ConsumeReset(), Is.True);
            Assert.That(two.ConsumeReset(), Is.False);

            // The keyboard is neither player's.
            Press(keyboard.sKey);
            Press(keyboard.spaceKey);
            Assert.That(one.Brake, Is.EqualTo(0f));
            Assert.That(two.Brake, Is.EqualTo(0f));
            Assert.That(one.ConsumeUse() || two.ConsumeUse(), Is.False);
            Release(keyboard.spaceKey);

            // Lifted, both listen to everything again.
            one.Devices = null;
            two.Devices = null;
            InputSystem.Update();

            Assert.That(one.Devices, Is.Null);
            Assert.That(one.Brake, Is.EqualTo(1f), "the key still held");
            Assert.That(two.Brake, Is.EqualTo(1f));
            Assert.That(one.Throttle, Is.EqualTo(1f).Within(1e-4f), "the second gamepad's trigger");
            Release(second.buttonWest);
            Press(second.buttonWest);
            Assert.That(one.ConsumeUse(), Is.True);
            Assert.That(two.ConsumeUse(), Is.True);
        }

        [Test]
        public void ADeviceThatTakesThePlayersNameIsNotThePlayers() {
            var first = InputSystem.AddDevice<Gamepad>();
            InputSystem.AddDevice<Gamepad>();
            VehicleInput one = CreateInput();
            one.Devices = new InputDevice[] { first };
            string name = first.name;

            // The player's gamepad goes, and the next one to be plugged in gets its name.
            InputSystem.RemoveDevice(first);
            var third = InputSystem.AddDevice<Gamepad>();
            Assert.That(third.name, Is.EqualTo(name), "the name is free to take");
            Set(third.leftStick, new Vector2(1f, 0f));
            Set(third.rightTrigger, 1f);
            Press(third.buttonWest);

            Assert.That((one.Steer, one.Throttle), Is.EqualTo((0f, 0f)));
            Assert.That(one.ConsumeUse(), Is.False);

            // And the player's own comes back, under another name now.
            InputSystem.AddDevice(first);
            Assert.That(first.name, Is.Not.EqualTo(name));
            Set(first.leftStick, new Vector2(-1f, 0f));

            Assert.That(one.Steer, Is.EqualTo(-1f).Within(1e-4f));
            Assert.That(one.Throttle, Is.EqualTo(0f), "still not the third's");
        }

        [Test]
        public void ADeviceWithAnOddNameCanBeThePlayers() {
            var odd = InputSystem.AddDevice<Gamepad>("Phone 2/<Anna> {left}*");
            var other = InputSystem.AddDevice<Gamepad>("Phone 2");
            VehicleInput input = CreateInput();

            input.Devices = new InputDevice[] { odd };
            Set(other.leftStick, new Vector2(1f, 0f));
            Set(odd.rightTrigger, 1f);
            Press(odd.buttonWest);

            Assert.That(input.Throttle, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(input.Steer, Is.EqualTo(0f));
            Assert.That(input.ConsumeUse(), Is.True);
        }

        [Test]
        public void AKeyboardPlayerBesideAGamepadPlayer() {
            var gamepad = InputSystem.AddDevice<Gamepad>();
            var keyboard = InputSystem.AddDevice<Keyboard>();
            // Set before the input starts listening, as a game does when it makes a player.
            VehicleInput keys = CreateInput(listen: false);
            VehicleInput pad = CreateInput(listen: false);
            keys.Devices = new InputDevice[] { keyboard };
            pad.Devices = new InputDevice[] { gamepad };
            keys.Listen();
            pad.Listen();

            Press(keyboard.aKey);
            Press(keyboard.wKey);
            Set(gamepad.leftStick, new Vector2(1f, 0f));

            Assert.That(keys.Steer, Is.EqualTo(-1f));
            Assert.That(keys.Throttle, Is.EqualTo(1f));
            Assert.That(pad.Steer, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(pad.Throttle, Is.EqualTo(0f));
        }

        [Test]
        public void NoDevicesIsSilence() {
            var gamepad = InputSystem.AddDevice<Gamepad>();
            var keyboard = InputSystem.AddDevice<Keyboard>();
            VehicleInput input = CreateInput();

            input.Devices = new InputDevice[0];
            Set(gamepad.leftStick, new Vector2(1f, 0f));
            Set(gamepad.rightTrigger, 1f);
            Press(gamepad.buttonWest);
            Press(keyboard.dKey);

            Assert.That((input.Steer, input.Throttle, input.Brake), Is.EqualTo((0f, 0f, 0f)));
            Assert.That(input.ConsumeUse(), Is.False);
        }

        [Test]
        public void TheFactoryRestrictsEmbeddedActionsAndLeavesReferencedOnes() {
            var first = InputSystem.AddDevice<Gamepad>();
            var second = InputSystem.AddDevice<Gamepad>();
            var keyboard = InputSystem.AddDevice<Keyboard>();
            // As a component embeds them: a composite of keys with a stick, and a button.
            var move = new InputActionProperty(InputActionFactory.Move());
            var jump = new InputActionProperty(InputActionFactory.Button("Jump", "<Keyboard>/space", "<Gamepad>/buttonSouth"));
            // And one from a game's own asset, which is not the component's to change.
            var asset = ScriptableObject.CreateInstance<InputActionAsset>();
            InputAction shared = asset.AddActionMap("Player").AddAction("Fire", InputActionType.Button, "<Gamepad>/buttonEast");
            InputActionReference reference = InputActionReference.Create(shared);
            var fire = new InputActionProperty(reference);
            try {
                InputActionFactory.Enable(move, jump, fire);

                InputActionFactory.RestrictToDevices(new InputDevice[] { second }, move, jump, fire);

                Set(first.leftStick, new Vector2(0f, 1f));
                Press(first.buttonSouth);
                Press(keyboard.wKey);
                Press(keyboard.spaceKey);
                Assert.That(move.action.ReadValue<Vector2>(), Is.EqualTo(Vector2.zero));
                Assert.That(jump.action.IsPressed(), Is.False);
                Set(second.leftStick, new Vector2(1f, 0f));
                Press(second.buttonSouth);
                Assert.That(move.action.ReadValue<Vector2>().x, Is.EqualTo(1f).Within(1e-4f));
                Assert.That(jump.action.IsPressed(), Is.True);
                Assert.That(shared.bindings[0].overridePath, Is.Null);
                Press(first.buttonEast);
                Assert.That(shared.IsPressed(), Is.True, "the asset's action still hears every gamepad");

                // A keyboard and a gamepad together, as one player's.
                InputActionFactory.RestrictToDevices(new InputDevice[] { keyboard, first }, move, jump);
                InputSystem.Update();
                Vector2 held = move.action.ReadValue<Vector2>();
                Assert.That(held.y, Is.EqualTo(1f).Within(1e-4f), "W, and the first stick");
                Assert.That(held.x, Is.EqualTo(0f).Within(1e-4f), "not the second stick");

                InputActionFactory.LiftDeviceRestriction(move, jump, fire);
                foreach (InputBinding binding in move.action.bindings) Assert.That(binding.overridePath, Is.Null);
                Release(first.buttonSouth);
                Release(second.buttonSouth);
                Release(keyboard.spaceKey);
                Assert.That(jump.action.IsPressed(), Is.False);
                Press(first.buttonSouth);
                Assert.That(jump.action.IsPressed(), Is.True);
                Release(first.buttonSouth);
                Press(second.buttonSouth);
                Assert.That(jump.action.IsPressed(), Is.True);
            } finally {
                InputActionFactory.Disable(move, jump);
                shared.Disable();
                Object.DestroyImmediate(reference);
                Object.DestroyImmediate(asset);
            }
        }

        VehicleInput CreateInput(Transform parent = null, bool listen = true) {
            var go = new GameObject("Vehicle Input");
            if (parent != null) go.transform.SetParent(parent, false);
            else _objects.Add(go);
            var input = go.AddComponent<VehicleInput>();
            // Edit mode runs no OnEnable.
            if (listen) input.Listen();
            return input;
        }
    }
}
