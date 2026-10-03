# Moving The Cabin onto the kit

The player, settings and interaction code in the kit were extracted from The Cabin. This is the
map from what the game has today to what replaces it, and the order to do it in. Nothing in The
Cabin has been changed yet.

## Blocker first

The package declares `"unity": "6000.6"`; The Cabin is on 6000.5.3. Either upgrade the game or
lower the package's minimum after checking it compiles on 6000.5 (nothing in it is known to need
6.6).

## What replaces what

| The Cabin | Kit | Notes |
| --- | --- | --- |
| `PlayerSetup` (VR or flat by `XRNode.Head` and `OVRManager.HMDAcquired`) | `PlayerRigSwitcher` | SDK-free detection; also switches back when the headset stops. |
| `PlayerSetup.CameraRig` / `CharacterRig` | `PlayerRigSwitcher.Instance.ActiveRig` (`Head`, `Teleport`, `PlaceHead`, `ControlEnabled`) | |
| `SimplePlayerController` + `IPlayerController` | `CharacterMotor` | Mouse look is no longer multiplied by `deltaTime` (it was framerate-dependent). |
| `DesktopPlayerInput` (hard-coded keys) | `DesktopInput` | Rebindable; cursor handling for menus and browsers. |
| Cinemachine camera on the flat rig | camera under `FlatPlayerRig`'s head | Keep Cinemachine only if the game needs blends; then point the CinemachineCamera at the head. |
| `[BuildingBlock] Camera Rig` (OVRCameraRig) | `XrPlayerRig` on a parent of the rig | Origin: TrackingSpace; Head: CenterEyeAnchor; hands: controller anchors. Untick floor tracking (OVRManager sets it). Disable `XrLocomotion` while Meta's teleport blocks are used. |
| `LockOVRCameraRig` | `PlayerRig.ControlEnabled = false` + `PlaceHead` | It is not used in any scene today. |
| `WakeUpAction` (moves camera rig and character rig, eyelid blinks) | `ControlEnabled`, `MoveHeadTo`, `Teleport`, `ScreenFader` | The sample's `Sleep` interaction is the same sequence. Keep the eyelid shader as a game effect if wanted; it needs a renderer feature and changes its material asset at run time. |
| `Player.Think` → `Speaker` → `TextSpeaker` | `PlayerMessages.Show(text, seconds, "Thinking")` + `PlayerHud` | Keep `Speaker` only for audio; subscribe it to `PlayerMessages.Shown`. |
| `GameSettings.ShowPossibleInteractions` | `StarterKitSettings.ShowUnavailableActions` | Built in; entries with a requirement and a hint follow it. |
| `GameSettings.IsHardcoreMode` | a `BoolSetting` registered in a game settings class | As `SampleSettings` does; it then appears in the menu. |
| Lotec.Utils interaction system (`SimpleInteractionSystem`, `InteractionSystemSensor`, `InteractionSystemInput`, `InteractionSystemUI`, `InfoHandler`, `Interactable`, `Interaction`) | `Interactor`, `InteractorInput`, `PlayerHud`, `Interactable`, `Interaction` | Interactions get the `Interactor` passed in instead of reaching for singletons. |
| `GrabManager`, `GrabManagerInput`, `Grab` | `Grabber`, `Grab` | Held-item actions are listed interactions (`WhenHeld`) with key hints, instead of separate primary/secondary buttons — the README's "always show which action the buttons are" item. |
| `LightFire` (`GrabManager.Instance.TryGetHolding<Fire>`) | an entry: requirement `FlameIsLit` on the held item, with a hint | The sample's fireplace and stove; or `interactor.Grabber.TryGetHeld(out Fire fire)` in a class. |
| `SimpleSceneLoader` | `AdditiveSceneLoader` | The Editor-only `SceneAsset` field and the build-settings edit in `OnValidate` are gone; list scenes in the build profile. |
| `DebugKeysInput` quality keys | Quality setting in the menu | Fire toggles stay game debug code. |

Stays in the game: `Progression`, `Danger`, `ConditionedAction`, the day actions, `Fire` and its
lighting-scenario variants, `Cabin`, `GameManager`.

## Order

1. Add the package and import the sample; play the sample in The Cabin's project to check URP
   settings and input.
2. Replace the player in `Main.unity` with the kit's Player prefab (or GameObject > Lotec Starter
   Kit > Player). Re-parent the Meta rig under the VR rig, or keep the kit's minimal rig while
   testing flat.
3. Port interactions: change base classes to the kit's `Interaction`, `Execute(Interactor)`
   instead of `OnStartInteraction`, `IsAvailable(Interactor)` instead of `IsValid`.
4. Port `WakeUpAction` to the `PlayerRig` API, and `Player.Think` to `PlayerMessages`.
5. Register the game's settings.
6. Remove `PlayerSetup`, `SimplePlayerController`, `DesktopPlayerInput`, `IPlayerController`,
   `LockOVRCameraRig`, `Speaker`/`TextSpeaker` and the Lotec.Utils interaction components.

## Switching from Meta building blocks to XR Origin

Because game code only sees `PlayerRig`, this touches the VR rig object only:

1. Add `com.unity.xr.interaction.toolkit` and `com.unity.xr.openxr`; enable OpenXR with the Meta
   Quest feature group; remove the Meta SDK packages.
2. Put XRI's XR Origin (from its Starter Assets sample) under the Player's VR Rig object, or
   replace the VR Rig's children with it.
3. On `XrPlayerRig`: Origin = XR Origin, Head = Main Camera, hands = the controllers' aim
   transforms; untick floor tracking (XR Origin sets it).
4. Choose locomotion: keep `XrLocomotion` (simplest), or disable it and use XRI's teleport and
   turn providers. If XRI's providers are used, map the kit's VR settings onto them — a small
   adapter component reading `StarterKitSettings.TurnStyle` etc. That adapter is a good candidate
   for an optional assembly in the kit that compiles only when XRI is present (`versionDefines`).
5. UI: the kit's world-space canvases already accept tracked-controller input through the Input
   System UI module. XRI's own UI input (`XRUIInputModule`) replaces it if XRI interactors should
   drive the UI; then remove `InputSystemUIInputModule` from the event system.
