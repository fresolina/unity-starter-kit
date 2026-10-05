# Moving The Cabin onto the kit

The player, settings and interaction code in the kit were extracted from The Cabin. This is the
map from what the game had and what replaced it, and the order it was done in.

**Done** on 2026-10-04, on The Cabin's branch `feature/starter-kit`: the game was upgraded to
6000.6, references the kit from its local checkout (`file:` path, until the kit is published), and
the Meta XR SDK is removed. Departures from the plan below: `Player.Think` became a small
`PlayerThoughts.Think` helper over `PlayerMessages` (no audio speaker existed), and the
playground's two Meta hand-grab books got the kit's `Grab`.

## Blocker first

The package declares `"unity": "6000.6"`; The Cabin was on 6000.5.3. It was upgraded to 6000.6.

## What replaces what

| The Cabin | Kit | Notes |
| --- | --- | --- |
| `PlayerSetup` (VR or flat by `XRNode.Head` and `OVRManager.HMDAcquired`) | `PlayerRigSwitcher` | SDK-free detection; also switches back when the headset stops. |
| `PlayerSetup.CameraRig` / `CharacterRig` | `PlayerRigSwitcher.Instance.ActiveRig` (`Head`, `Teleport`, `PlaceHead`, `ControlEnabled`) | |
| `SimplePlayerController` + `IPlayerController` | `CharacterMotor` | Mouse look is no longer multiplied by `deltaTime` (it was framerate-dependent). |
| `DesktopPlayerInput` (hard-coded keys) | `DesktopInput` | Rebindable; cursor handling for menus and browsers. |
| Cinemachine camera on the flat rig | camera under `FlatPlayerRig`'s head | Keep Cinemachine only if the game needs blends; then point the CinemachineCamera at the head. |
| `[BuildingBlock] Camera Rig` (OVRCameraRig) and Meta's teleport blocks | the Player prefab's VR Rig: XRI's XR Origin with `XrPlayerRig`, `XrLocomotion` | The kit's VR rig is XR Origin now; there is no OVRCameraRig adapter. Moving to the kit means leaving Meta's building blocks (below). |
| `LockOVRCameraRig` | `PlayerRig.ControlEnabled = false` + `PlaceHead` | It is not used in any scene today. |
| `WakeUpAction` (moves camera rig and character rig, eyelid blinks) | `ControlEnabled`, `MoveHeadTo`, `Teleport`, `ScreenFader` | The sample's `Sleep` interaction is the same sequence. Keep the eyelid shader as a game effect if wanted; it needs a renderer feature and changes its material asset at run time. |
| `Player.Think` → `Speaker` → `TextSpeaker` | `PlayerMessages.Show(text, seconds, "Thinking")` + `PlayerHud` | Keep `Speaker` only for audio; subscribe it to `PlayerMessages.Shown`. |
| `GameSettings.ShowPossibleInteractions` | `StarterKitSettings.ShowUnavailableActions` | Built in; entries with a requirement and a hint follow it. |
| `GameSettings.IsHardcoreMode` | a `BoolSetting` registered in a game settings class | As `SampleSettings` does; it then appears in the menu. |
| Lotec.Utils interaction system (`SimpleInteractionSystem`, `InteractionSystemSensor`, `InteractionSystemInput`, `InteractionSystemUI`, `InfoHandler`, `Interactable`, `Interaction`) | `Interactor`, `InteractorInput`, `PlayerHud`, `Interactable`, `Interaction` | Interactions get the `Interactor` passed in instead of reaching for singletons. |
| `GrabManager`, `GrabManagerInput`, `Grab` | `Grabber`, `Grab` | Held-item actions are listed interactions with key hints, instead of separate primary/secondary buttons — the README's "always show which action the buttons are" item. |
| `LightFire` (`GrabManager.Instance.TryGetHolding<Fire>`) | an entry: requirement `FlameIsLit` on the held item, with a hint | The sample's fireplace and stove; or `interactor.Grabber.TryGetHeld(out Fire fire)` in a class. |
| `SimpleSceneLoader` | `AdditiveSceneLoader` | The Editor-only `SceneAsset` field and the build-settings edit in `OnValidate` are gone; list scenes in the build profile. |
| `Fire/FlameVolume.shader` (`Sponza/Flame Volume`) | `Shaders/FlameVolume.shader` (`Acurati/Flame Volume`) | Moved on 2026-10-05 with its GUID, so The Cabin's `FlameVolume.mat` uses the kit's copy unchanged. The game keeps its material, prefab, noise texture, noise generator and `FlameFlicker`. |
| `DebugKeysInput` quality keys | Quality setting in the menu | Fire toggles stay game debug code. |

Stays in the game: `Progression`, `Danger`, `ConditionedAction`, the day actions, `Fire` and its
lighting-scenario variants, `Cabin`, `GameManager`.

## Order

1. Add the package and import the sample; play the sample in The Cabin's project to check URP
   settings and input.
2. Replace the player in `Main.unity` with the kit's Player prefab (or GameObject > Lotec Starter
   Kit > Player). Its VR Rig is an XR Origin; drop the Meta camera rig (see the last section).
3. Port interactions: change base classes to the kit's `Interaction`, `Execute(Interactor)`
   instead of `OnStartInteraction`, `IsAvailable(Interactor)` instead of `IsValid`.
4. Port `WakeUpAction` to the `PlayerRig` API, and `Player.Think` to `PlayerMessages`.
5. Register the game's settings.
6. Remove `PlayerSetup`, `SimplePlayerController`, `DesktopPlayerInput`, `IPlayerController`,
   `LockOVRCameraRig`, `Speaker`/`TextSpeaker` and the Lotec.Utils interaction components.

## Switching from Meta building blocks to XR Origin

The kit's VR rig is already XRI's XR Origin with XRI's locomotion, so this is done by taking the
kit's player:

1. Add `com.unity.xr.openxr` (XRI comes with the kit); enable OpenXR with the Meta Quest feature
   group; remove the Meta SDK packages and the `[BuildingBlock]` objects.
2. Use the kit's Player prefab: its VR Rig is the XR Origin, with teleport, smooth walking and
   both turn styles driven by the kit's VR settings.
3. UI, pointing, grabbing and teleporting in VR are XRI's (`XRUIInputModule`, ray interactors,
   `XRGrabInteractable` on items with `Grab`, a `TeleportationArea` filled automatically), so
   Meta's ray, grab and teleport building blocks have nothing left to do.
