using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;
using UnityEngine.XR.Interaction.Toolkit.Locomotion;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Gravity;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Movement;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Teleportation;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Turning;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// GameObject > Acurati Starter Kit menu items that add a ready-to-play player to the open scene:
    /// a flat-screen rig, an SDK-free VR rig, interaction, HUD, settings menu and event system.
    /// Vehicle Player adds the player of a driving game instead: a chase camera and driving input.
    /// </summary>
    public static class PlayerFactory {
        const string MenuRoot = "GameObject/Acurati Starter Kit/";

        [MenuItem(MenuRoot + "Player", priority = 10)]
        static void CreatePlayerMenu(MenuCommand command) {
            GameObject player = CreatePlayer();
            GameObjectUtility.SetParentAndAlign(player, command.context as GameObject);
            Selection.activeGameObject = player;
        }

        [MenuItem(MenuRoot + "Vehicle Player", priority = 11)]
        static void CreateVehiclePlayerMenu(MenuCommand command) {
            // The player is not put below the selected object: it follows it, as its vehicle. The
            // Hierarchy's right-click menu passes the object; the main menu passes nothing.
            var vehicle = command.context as GameObject;
            if (vehicle == null) vehicle = Selection.activeGameObject;
            if (vehicle != null && !vehicle.scene.IsValid()) vehicle = null;
            GameObject player = CreateVehiclePlayer(vehicle != null ? vehicle.transform : null);
            Selection.activeGameObject = player;
        }

        [MenuItem(MenuRoot + "Settings Menu", priority = 12)]
        static void CreateSettingsMenuMenu(MenuCommand command) {
            GameObject menu = CreateSettingsMenu(null);
            GameObjectUtility.SetParentAndAlign(menu, command.context as GameObject);
            EnsureEventSystem();
            Selection.activeGameObject = menu;
        }

        /// <summary>Creates the whole player with undo support and returns its root.</summary>
        public static GameObject CreatePlayer() {
            var root = new GameObject("Player");
            Undo.RegisterCreatedObjectUndo(root, "Create Player");

            var switcher = root.AddComponent<PlayerRigSwitcher>();
            var interactor = root.AddComponent<Interactor>();
            root.AddComponent<InteractorInput>();
            root.AddComponent<Grabber>();
            // The right hand's interactor is on the root, and the flat screen's; VR's left hand has its own.
            GameObject leftHand = Child("Left Hand Interactor", root.transform);
            SetField(leftHand.AddComponent<Interactor>(), "_hand", (int)Handedness.Left);
            leftHand.AddComponent<InteractorInput>();
            root.AddComponent<ScreenFader>();
            // Saved games keep where the player stands and what they hold. The rigs move, not the
            // root, and the switcher decides which rig is on.
            var saveable = root.AddComponent<Saveable>();
            saveable.Parts.Clear();
            saveable.Parts.Add(new SaveFields());
            root.AddComponent<PlayerSaveState>();

            GameObject flat = CreateFlatRig(root.transform, interactor);
            GameObject vr = CreateVrRig(root.transform);
            GameObject hud = CreateHud(root.transform, interactor);
            SetField(hud.GetComponent<PlayerHud>(), "_leftHand", leftHand.GetComponent<Interactor>());
            CreateSettingsMenu(root.transform);
            EnsureEventSystem();

            // Only the switcher decides which rig runs; start both off so the scene opens cleanly.
            flat.SetActive(false);
            vr.SetActive(false);
            SetField(switcher, "_rigs", new Object[] { flat.GetComponent<PlayerRig>(), vr.GetComponent<PlayerRig>() });
            return root;
        }

        /// <summary>
        /// Creates a player who drives a vehicle, with undo support, and returns its root: the rig
        /// switcher and screen fader, a <see cref="VehicleRig"/> with its chase camera and
        /// <see cref="VehicleInput"/>, and the settings menu. No HUD and no walking body. The camera
        /// follows <paramref name="body"/>, the vehicle; without one, assign the rig's Body afterwards.
        /// </summary>
        public static GameObject CreateVehiclePlayer(Transform body = null) {
            var root = new GameObject("Vehicle Player");
            Undo.RegisterCreatedObjectUndo(root, "Create Vehicle Player");
            if (body != null) root.transform.SetPositionAndRotation(body.position, Quaternion.Euler(0f, body.eulerAngles.y, 0f));

            var switcher = root.AddComponent<PlayerRigSwitcher>();
            root.AddComponent<ScreenFader>();
            GameObject rig = CreateVehicleRig(root.transform, body);
            CreateSettingsMenu(root.transform);
            EnsureEventSystem();

            // The only rig, so it can stay on: its camera then shows in the Game view while editing.
            SetField(switcher, "_rigs", new Object[] { rig.GetComponent<PlayerRig>() });
            return root;
        }

        /// <summary>
        /// The vehicle rig: the chase camera as its child, with the hold anchor in front of it, and
        /// the driving input. Also what a split-screen game makes one of per local player, without a
        /// switcher above it: with no parent it is a scene root, created with undo support.
        /// </summary>
        public static GameObject CreateVehicleRig(Transform parent, Transform body = null) {
            GameObject rig = Child("Vehicle Rig", parent);
            if (parent == null) Undo.RegisterCreatedObjectUndo(rig, "Create Vehicle Rig");
            GameObject cameraGo = Child("Camera", rig.transform);
            cameraGo.tag = "MainCamera";
            var camera = cameraGo.AddComponent<Camera>();
            camera.nearClipPlane = 0.1f;
            camera.fieldOfView = 60f;
            cameraGo.AddComponent<AudioListener>();
            GameObject hold = Child("Hold Anchor", cameraGo.transform);
            hold.transform.localPosition = new Vector3(0f, -0.25f, 0.8f);

            var vehicleRig = rig.AddComponent<VehicleRig>();
            SetField(vehicleRig, "_camera", camera);
            SetField(vehicleRig, "_holdAnchor", hold.transform);
            if (body != null) {
                SetField(vehicleRig, "_body", body);
                // Behind the vehicle straight away, as it will be when the game starts.
                vehicleRig.Snap();
            }
            var input = rig.AddComponent<VehicleInput>();
            SetField(input, "_rig", vehicleRig);
            return rig;
        }

        static GameObject CreateFlatRig(Transform parent, Interactor interactor) {
            GameObject rig = Child("Flat Rig", parent);
            var controller = rig.AddComponent<CharacterController>();
            controller.height = 1.8f;
            controller.center = new Vector3(0f, 0.9f, 0f);
            controller.radius = 0.3f;
            controller.stepOffset = 0.35f;
            controller.skinWidth = 0.03f;

            GameObject head = Child("Head", rig.transform);
            head.transform.localPosition = new Vector3(0f, 1.7f, 0f);
            GameObject cameraGo = Child("Camera", head.transform);
            cameraGo.tag = "MainCamera";
            var camera = cameraGo.AddComponent<Camera>();
            camera.nearClipPlane = 0.05f;
            camera.fieldOfView = 70f;
            cameraGo.AddComponent<AudioListener>();
            GameObject hold = Child("Hold Anchor", head.transform);
            hold.transform.localPosition = new Vector3(0.25f, -0.25f, 0.55f);

            var motor = rig.AddComponent<CharacterMotor>();
            SetField(motor, "_head", head.transform);
            var desktop = rig.AddComponent<DesktopInput>();
            SetField(desktop, "_motor", motor);
            var pointAndClick = rig.AddComponent<PointAndClickInput>();
            SetField(pointAndClick, "_motor", motor);
            SetField(pointAndClick, "_interactor", interactor);
            pointAndClick.enabled = false;
            var joystick = rig.AddComponent<VirtualJoystickInput>();
            SetField(joystick, "_motor", motor);
            joystick.enabled = false;

            // The body, seen in third person: a capsule the size of the controller, without a
            // collider of its own (the CharacterController is the body's).
            GameObject body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            body.name = "Model";
            Object.DestroyImmediate(body.GetComponent<Collider>());
            body.transform.SetParent(rig.transform, false);
            body.transform.localPosition = new Vector3(0f, 0.9f, 0f);
            body.transform.localScale = new Vector3(0.6f, 0.9f, 0.6f);
            body.SetActive(false);

            var flatRig = rig.AddComponent<FlatPlayerRig>();
            SetField(flatRig, "_camera", camera);
            SetField(flatRig, "_body", body);
            SetField(flatRig, "_holdAnchor", hold.transform);
            SetField(flatRig, "_desktopInput", desktop);
            SetField(flatRig, "_pointAndClickInput", pointAndClick);
            SetField(flatRig, "_joystickInput", joystick);
            return rig;
        }

        /// <summary>
        /// The VR rig as XRI's XR Origin: Camera Offset with the head camera and both controllers
        /// (each with XRI's ray for pointing, UI and grabbing; the right one also with the teleport
        /// ray), a Locomotion child with XRI's mediator, body transformer and providers, and the
        /// Teleport Area.
        /// </summary>
        public static GameObject CreateVrRig(Transform parent) {
            GameObject rig = Child("VR Rig", parent);
            var body = rig.AddComponent<CharacterController>();
            body.height = 1.6f;
            body.center = new Vector3(0f, 0.8f, 0f);
            body.radius = 0.2f;
            body.skinWidth = 0.02f;

            // Floor tracking puts the offset at 0 on a headset; without one the camera stays at standing height.
            GameObject offset = Child("Camera Offset", rig.transform);
            offset.transform.localPosition = new Vector3(0f, 1.6f, 0f);

            GameObject cameraGo = Child("Main Camera", offset.transform);
            cameraGo.tag = "MainCamera";
            var camera = cameraGo.AddComponent<Camera>();
            camera.nearClipPlane = 0.05f;
            cameraGo.AddComponent<AudioListener>();
            AddPoseDriver(cameraGo, "<XRHMD>/centerEyePosition", "<XRHMD>/centerEyeRotation", "<XRHMD>/trackingState");

            GameObject left = Child("Left Controller", offset.transform);
            left.transform.localPosition = new Vector3(-0.2f, -0.5f, 0.3f);
            AddPoseDriver(left, InputActionFactory.LeftHand + "/pointerPosition",
                InputActionFactory.LeftHand + "/pointerRotation", InputActionFactory.LeftHand + "/trackingState");
            GameObject right = Child("Right Controller", offset.transform);
            right.transform.localPosition = new Vector3(0.2f, -0.5f, 0.3f);
            AddPoseDriver(right, InputActionFactory.RightHand + "/pointerPosition",
                InputActionFactory.RightHand + "/pointerRotation", InputActionFactory.RightHand + "/trackingState");

            var origin = rig.AddComponent<XROrigin>();
            origin.Origin = rig;
            origin.CameraFloorOffsetObject = offset;
            origin.Camera = camera;
            origin.RequestedTrackingOriginMode = XROrigin.TrackingOriginMode.Floor;
            origin.CameraYOffset = 1.6f;

            var xrRig = rig.AddComponent<XrPlayerRig>();
            SetField(xrRig, "_leftHand", left.transform);
            SetField(xrRig, "_rightHand", right.transform);

            CreateLocomotion(rig.transform, origin, camera.transform);
            rig.AddComponent<XrLocomotion>();
            AddPointer(left);
            AddPointer(right);
            AddTeleportRay(right.transform);
            CreateTeleportArea(rig.transform);
            return rig;
        }

        /// <summary>
        /// XRI's locomotion: the mediator and body transformer (which moves the CharacterController
        /// on the origin and keeps it under the head), gravity, and one provider per movement style.
        /// <see cref="XrLocomotion"/> enables the ones the settings pick and supplies their input.
        /// </summary>
        static void CreateLocomotion(Transform rig, XROrigin origin, Transform head) {
            GameObject locomotion = Child("Locomotion", rig);
            var mediator = locomotion.AddComponent<LocomotionMediator>();
            locomotion.GetComponent<XRBodyTransformer>().xrOrigin = origin;

            var gravity = Child("Gravity", locomotion.transform).AddComponent<GravityProvider>();
            gravity.mediator = mediator;
            var move = Child("Move", locomotion.transform).AddComponent<ContinuousMoveProvider>();
            move.mediator = mediator;
            move.forwardSource = head;
            move.gravityProvider = gravity;
            var snapTurn = Child("Snap Turn", locomotion.transform).AddComponent<SnapTurnProvider>();
            snapTurn.mediator = mediator;
            snapTurn.enableTurnAround = false;
            var smoothTurn = Child("Smooth Turn", locomotion.transform).AddComponent<ContinuousTurnProvider>();
            smoothTurn.mediator = mediator;
            smoothTurn.enableTurnAround = false;
            var teleport = Child("Teleportation", locomotion.transform).AddComponent<TeleportationProvider>();
            teleport.mediator = mediator;
            // Time for XrLocomotion's blink to fade out before the move.
            teleport.delayTime = 0.08f;

            // Left stick moves, right stick turns. The used readers stay unset, and XrLocomotion
            // gives them the kit's bindings; assign the game's own actions there to override.
            move.rightHandMoveInput.inputSourceMode = XRInputValueReader.InputSourceMode.Unused;
            snapTurn.leftHandTurnInput.inputSourceMode = XRInputValueReader.InputSourceMode.Unused;
            smoothTurn.leftHandTurnInput.inputSourceMode = XRInputValueReader.InputSourceMode.Unused;
        }

        /// <summary>
        /// XRI's ray on a controller: points (the line stops at what it hits), presses world-space UI,
        /// and grabs items with the grip, pulling them into the hand. Its inputs stay unset here;
        /// XrPlayerRig gives it the kit's bindings at start.
        /// </summary>
        static void AddPointer(GameObject controller) {
            var ray = controller.AddComponent<XRRayInteractor>();
            ray.lineType = XRRayInteractor.LineType.StraightLine;
            // XrPlayerRig keeps this equal to the Interactor's reach at run time.
            ray.maxRaycastDistance = 3f;
            ray.enableUIInteraction = true;
            ray.useForceGrab = true;
            ray.manipulateAttachTransform = false;
            ray.interactionLayers = ~XrLocomotion.TeleportLayerMask;
            var visual = controller.AddComponent<XRInteractorLineVisual>();
            visual.lineWidth = 0.005f;
            visual.validColorGradient = Fade(new Color(0.3f, 0.8f, 1f, 0.9f), 0.9f);
            visual.invalidColorGradient = Fade(new Color(1f, 1f, 1f, 0.6f), 0f);
            SetUpLine(controller.GetComponent<LineRenderer>());
        }

        /// <summary>
        /// XRI's projectile ray for teleporting, on the Teleport interaction layer only. It starts
        /// inactive; XrLocomotion shows it and selects with it while the stick is pushed forward.
        /// </summary>
        static void AddTeleportRay(Transform hand) {
            GameObject go = Child("Teleport Interactor", hand);
            var ray = go.AddComponent<XRRayInteractor>();
            ray.lineType = XRRayInteractor.LineType.ProjectileCurve;
            ray.velocity = 8f;
            ray.interactionLayers = XrLocomotion.TeleportLayerMask;
            ray.enableUIInteraction = false;
            ray.selectActionTrigger = XRBaseInputInteractor.InputTriggerType.State;
            ray.activateInput.inputSourceMode = XRInputButtonReader.InputSourceMode.Unused;
            var visual = go.AddComponent<XRInteractorLineVisual>();
            visual.lineWidth = 0.015f;
            visual.validColorGradient = Fade(new Color(0.3f, 0.8f, 1f), 1f);
            visual.invalidColorGradient = Fade(new Color(1f, 0.3f, 0.3f), 1f);
            SetUpLine(go.GetComponent<LineRenderer>());
            go.SetActive(false);
        }

        /// <summary>The teleport target: an XRI area that XrTeleportSurfaces fills with the scene's walkable colliders.</summary>
        static void CreateTeleportArea(Transform rig) {
            GameObject go = Child("Teleport Area", rig);
            go.AddComponent<TeleportationArea>();
            go.AddComponent<XrTeleportSurfaces>();
        }

        static void SetUpLine(LineRenderer line) {
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.numCapVertices = 4;
        }

        /// <summary>A gradient from <paramref name="color"/> to the same colour at <paramref name="endAlpha"/>.</summary>
        static Gradient Fade(Color color, float endAlpha) {
            var gradient = new Gradient();
            gradient.SetKeys(
                new[] { new GradientColorKey(color, 0f), new GradientColorKey(color, 1f) },
                new[] { new GradientAlphaKey(color.a, 0f), new GradientAlphaKey(endAlpha, 1f) });
            return gradient;
        }

        static void AddPoseDriver(GameObject go, string position, string rotation, string trackingState) {
            var driver = go.AddComponent<TrackedPoseDriver>();
            driver.positionInput = new InputActionProperty(InputActionFactory.Value("Position", "Vector3", position));
            driver.rotationInput = new InputActionProperty(InputActionFactory.Value("Rotation", "Quaternion", rotation));
            driver.trackingStateInput = new InputActionProperty(InputActionFactory.Value("Tracking State", "Integer", trackingState));
        }

        public static GameObject CreateHud(Transform parent, Interactor interactor) {
            GameObject hud = Child("HUD", parent);
            hud.layer = LayerMask.NameToLayer("UI");
            // The UIDocument's panel settings can stay empty: the HUD makes its own, and copies an assigned one.
            var playerHud = hud.AddComponent<PlayerHud>();
            SetField(playerHud, "_interactor", interactor);
            SetField(playerHud, "_input", interactor.GetComponent<InteractorInput>());
            return hud;
        }

        public static GameObject CreateSettingsMenu(Transform parent) {
            GameObject menu = Child("Settings Menu", parent);
            if (parent == null) Undo.RegisterCreatedObjectUndo(menu, "Create Settings Menu");
            menu.layer = LayerMask.NameToLayer("UI");
            // UIDocument without panel settings: the menu makes its own, screen and world space.
            menu.AddComponent<SettingsMenu>();
            return menu;
        }

        static void EnsureEventSystem() {
            bool existed = Object.FindAnyObjectByType<EventSystem>() != null;
            EventSystem eventSystem = UiEventSystem.Ensure();
            if (!existed) Undo.RegisterCreatedObjectUndo(eventSystem.gameObject, "Create EventSystem");
        }

        static GameObject Child(string name, Transform parent) {
            var go = new GameObject(name);
            if (parent != null) go.transform.SetParent(parent, false);
            return go;
        }

        /// <summary>Sets a serialized private field the way the Inspector would.</summary>
        static void SetField(Object target, string field, object value) {
            var serialized = new SerializedObject(target);
            SerializedProperty property = serialized.FindProperty(field);
            if (property == null) {
                Debug.LogError($"{target.GetType().Name} has no serialized field '{field}'.");
                return;
            }
            switch (value) {
                case Object[] objects:
                    property.arraySize = objects.Length;
                    for (int i = 0; i < objects.Length; i++) property.GetArrayElementAtIndex(i).objectReferenceValue = objects[i];
                    break;
                case Object obj:
                    property.objectReferenceValue = obj;
                    break;
                case float f:
                    property.floatValue = f;
                    break;
                case int i when property.propertyType == SerializedPropertyType.Enum:
                    property.enumValueIndex = i;
                    break;
                case int i:
                    property.intValue = i;
                    break;
                case bool b:
                    property.boolValue = b;
                    break;
                default:
                    Debug.LogError($"Unsupported value for '{field}'.");
                    break;
            }
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
