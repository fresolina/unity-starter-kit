# Implementation plan

The plan of record for `com.lotecsoftware.starter-kit`. It should be possible to recreate the
package and its demo by reading this document. Sub-plans live in [Plans/](Plans/) as separate
markdown files; break a section out into one when it grows too large.

## Goal

A starter kit package: the pieces a new Unity game needs on day one, packaged so a project can
take them with one Package Manager entry instead of copying files between repositories.

Concretely, a game built on the kit is playable from the first scene on every platform the
games here target, with one player prefab:

- **Desktop**: mouse and keyboard or gamepad, first person.
- **VR**: a head-mounted display with tracked controllers.
- **Web and mobile**: point and click — tap to walk and interact, drag to look.

plus a settings menu that works in all of those, and a look-and-interact system.

## Status

Player rigs, settings, settings menu, interaction, HUD, screen fader and scene loader are in
place, with EditMode tests, an Editor menu item that builds the player, and a usage sample the
demo boots into. Verified in the Editor in all three modes (VR forced without a headset) and by
a Windows player build. Not yet verified: a real headset, a phone, and a WebGL build.

The components were extracted from The Cabin (desktop + Meta VR) and generalised. How that game
moves onto the kit, and what was left behind, is in [Plans/the-cabin-migration.md](Plans/the-cabin-migration.md).

## Repository shape

| Path | What it is |
| --- | --- |
| `package/` | The UPM package. `Runtime/` and `Editor/` each hold an assembly definition; `Shaders/` holds shaders and the textures they default to; `Tests/Editor/` the EditMode tests; `Samples~/Usage samples/` holds importable sample content. |
| `project-demo/` | The Unity project that consumes the package through `file:../../package`. Based on the `main` branch of `unity-template-empty`. Lists the package under `testables` so its tests run there. |
| `.github/workflows/` | `release-please.yml` keeps the release pull request current; `webgl-release.yml` builds and publishes the demo when that pull request is merged, through the reusable `webgl-pages.yml`. |
| `Docs/` | This plan and the [level designer guide](GUIDE.md). |

Decisions worth keeping in mind:

- The package folder is a plain directory, not a Unity project. Only `project-demo` opens in Unity.
- `project-demo/Assets/_Samples` is a local symlink to `package/Samples~`, so sample content has
  exactly one copy. CI copies it in rather than relying on the link.
- Versions are driven by conventional commits. release-please owns `package/package.json`'s
  `version` field and `package/CHANGELOG.md`; neither is edited by hand.

## Architecture decisions

- **VR on Unity's XR Interaction Toolkit.** The VR rig is XRI's XR Origin ("XR Rig"): XR Origin
  for the tracking space, camera offset and floor tracking, and XRI's locomotion (mediator, body
  transformer, gravity, continuous move, snap and continuous turn, teleportation providers) for
  moving. The controllers are XRI's too: an `XRRayInteractor` per hand points, presses menus
  through `XRUIInputModule`, and grabs `XRGrabInteractable`s (which `Grab` adds to pickable items);
  a projectile ray on the Teleport interaction layer aims teleports at a `TeleportationArea`.
  `XrPlayerRig` puts the kit's `PlayerRig` API on top; `XrLocomotion` maps the VR settings onto
  the providers and turns the stick into the teleport ray's selection; `XrTeleportSurfaces` fills
  the area with the scene's static colliders, so scenes need no teleportation areas; `Grabber`
  counts an item in a hand as held, so held-item interactions work the same in VR. What stays the
  kit's is what must work in every mode: the `Interactor` (aiming along the pointing hand's ray in
  VR), its interactions, and the HUD. Headset
  detection stays engine-level (`XRDisplaySubsystem`), and button bindings stay the Input System's
  OpenXR usages (`<XRController>{RightHand}/{TriggerButton}`), so the package needs no XR SDK
  beyond XRI and no loader: the game picks OpenXR or another.
- **Game code talks to `PlayerRig`, never a concrete rig.** Position, head, hold anchor, aim ray,
  teleport, head placement and control lock are the whole contract, so cutscenes and interactions
  work identically in every mode and survive swapping the VR SDK.
- **One body for every flat-screen scheme.** `CharacterMotor` is driven by `DesktopInput` or
  `PointAndClickInput`; an AI or network driver can drive it the same way.
- **Embedded default input actions.** Each input component has `InputActionProperty` fields with
  default bindings, so nothing needs an input actions asset; a game switches a field to "Use
  Reference" to drive it from its own asset.
- **Settings are data; the menu is generated.** Typed settings are registered in
  `SettingsRegistry` and persisted through an `ISettingsStore` (PlayerPrefs by default). The menu
  lists whatever is registered, so a game adds settings without touching UI.
- **UI in UI Toolkit, skinned by USS.** The HUD and the settings menu are built in code and styled
  by USS in `Runtime/Resources/Lotec.StarterKit` (loaded from Resources, so components added in
  code find it): `Common.uss` holds the shared colour variables on `.lsk-ui`, `PlayerHud.uss` and
  `SettingsMenu.uss` the layouts. A `UiTheme` is a skin (a style sheet added after the kit's, and a
  font), assigned per panel or globally through `UiTheme.Current`; Fantasy and London detective
  skins ship with the kit. The menu builds every page once and shows or hides it, so tabs and
  setting changes never rebuild it.
- **VR panels.** World-space UI Toolkit panels depth-test, and the kit has found no way to draw them
  over a wall, so the HUD and the menu render into textures on a `VrPanelSurface`: a compositor
  quad overlay when the XR Composition Layers package and OpenXR's layer support are present
  (sharp, and at the headset's refresh rate), and otherwise an in-scene quad with an on-top
  material. The menu has the higher draw order in both, so it covers the HUD. The menu is pressed
  by XRI's rays through a solid collider on its surface (on the UI layer, with the rays limited to
  that layer while it is open, so walls in front do not block them); the surface turns ray hits and the
  trigger into pointer events on the panel (as from a mouse) and draws a cursor dot inside it,
  since a layer covers anything drawn in the scene. XR Composition Layers' own interactive UI is
  for uGUI canvases only. The kit still configures XRI for world-space UI Toolkit in VR
  (`XRUIToolkitManager`, UI Toolkit off the event system) for games' own world-space panels; on
  flat screens UI Toolkit goes through the event system again, so tap-to-walk can tell UI taps
  from world taps. `ModeAwareCanvas` remains for games' own uGUI and draws on top (UI/Default with
  `ZTest Always`).

## Components

| Area | Types | Notes |
| --- | --- | --- |
| Mode | `PlayerMode`, `PlayerModePreference`, `PlayerModeDetection` | Desktop, PointAndClick, VR. Auto: VR while an XR display runs, point and click on mobile or touch-only devices, desktop otherwise. A saved VR preference without a headset falls back to the flat mode. |
| Rigs | `PlayerRig` (abstract), `FlatPlayerRig`, `XrPlayerRig`, `PlayerRigSwitcher` | The switcher keeps one rig active, polls the XR display every 0.5 s, listens to the control mode setting, and carries the player's feet and heading over on a switch. `ForceMode` is for debugging. |
| Flat body | `CharacterMotor`, `DesktopInput`, `PointAndClickInput` | Walk 3.5 m/s, sprint ×1.7, jump 1 m, stand 1.8 m, crouch 1.1 m with a head-clearance check. Point and click follows NavMesh paths when baked, else goes straight; tapping an interactable walks into reach, then selects it. |
| VR | `XrPlayerRig`, `XrLocomotion`, `XrTeleportSurfaces`, `XrControllerDefaults`, `Reticle`, `XrPointerCursor`, on XRI's `XROrigin`, `XRRayInteractor`, `XRInteractorLineVisual`, `TeleportationArea`, `XRGrabInteractable`, `XRUIInputModule`, `LocomotionMediator`, `XRBodyTransformer` and providers | XR Origin rig (camera offset, floor tracking). Per controller an XRI ray, as long as the interaction reach, that points (with a constant-size cursor dot on menus and grabbables, `XrPointerCursor`), presses menus and grabs with the grip (force grab, throw on release); the kit's `Interactor` aims along the pointing hand's ray and ignores the world while it is on a menu. Teleport (right stick forward shows XRI's projectile ray, let go to jump, pull back to cancel; lands on the scene's static colliders, max slope by hit normal; a code-built ring reticle where it lands; blink during the provider's delay) or smooth walking (`ContinuousMoveProvider` with gravity); snap or smooth turning, switched and tuned from the VR settings; turning paused and that hand's pointer line hidden while a teleport is aimed. `CharacterController` body on the origin, sized under the head by XRI. Unset controller inputs and line materials get kit defaults at start. |
| Physics | `PlayerPhysics` | Raycasts that skip the player's own colliders (the eyes sit inside the body capsule). |
| Input gating | `GameplayInput` | Owners block and unblock player input (menu, cutscene). |
| Settings | `Setting<T>`, `BoolSetting`, `FloatSetting`, `ChoiceSetting`, `EnumSetting<T>`, `SettingsRegistry`, `ISettingsStore`, `StarterKitSettings` | Choice settings can limit their options to the ones usable now (`OptionAvailable`, `IChoiceSetting.IsOptionAvailable`); the control mode offers only modes the device can use (`PlayerModeDetection.CanUse`). Built-ins: control mode, mouse sensitivity, gamepad look speed, invert Y, drag look speed; VR movement, walk speed, turning, snap angle, turn speed, pointing hand; quality, resolution scale (URP), fullscreen, v-sync, field of view; show actions you cannot do yet (read by interaction entries with a hint); volume. Each has a visibility rule per mode. Saved on menu close, focus loss and quit. |
| UI | `SettingsMenu`, `PlayerHud`, `VrPanelSurface`, `PanelCompositionLayer`, `UiTheme`, `HeadFollow`, `ModeAwareCanvas`, `UiEventSystem`, `PlayerMessages` | Menu (UI Toolkit): tab per category with pages built once, a row per visible setting (switch, slider with value, dropdown limited to usable options), hint line, Reset/Quit/Resume, `AddButton` for game actions, shoulder buttons switch tabs, pauses time; screen overlay, or in VR a composition layer (or on-top quad) over the HUD, pressed by XRI's rays through ray-to-pointer events, with a cursor dot drawn in the panel. HUD (UI Toolkit): crosshair dot that opens into a ring over an interactable (desktop); a card with the target's name, description and each interaction with a key cap for the device used last (Trigger, A, B, X in VR), or tap buttons in point and click; offered-but-impossible actions dimmed (`IExplainedInteraction`), their hint left for the message shown when tried; messages as fading cards, up to three, a repeated line extends the shown one, the tag becomes a style class (`Thinking` is italic). In VR the HUD renders into a texture shown as a composition layer overlay (`VrPanelSurface`, when the XR Composition Layers package and a compositor are present) or on a quad that follows the head and draws on top, 1.6x larger. Skins: shared `--lsk-*` variables, `UiTheme` (style sheet and font, per panel or `UiTheme.Current`), Fantasy (Alegreya, Cinzel) and London detective (Libre Caslon Text, IM Fell English SC) skins, with their SIL OFL fonts and licences. |
| Interaction | `Interactable`, `Interaction`, `IInteraction`, `Interactor`, `InteractorInput`, `Grabber`, `Grab`; on trial: `ConfigurableInteractable`, `InteractionEntry`, `InteractionContext`, `IInteractionCondition`, `IInteractionAction`, `ComponentCondition<T>`, `ComponentAction<T>`, `SetActive`, `IsActive`, `IsHeld`, `UseUpHeld`, `SetDescription`, `InteractOnTrigger` — composition of small typed classes, no UnityEvents or reflection | Interactions come from the aimed object and the held item, plus Drop (flat screens; in VR the grip holds and lets go, and an item in a hand counts as held). `Grab` takes an optional grab anchor (forward away from the hand, up up) that is placed on the hold anchor on flat screens and is the XRI attach transform in VR; without one, flat holds the item at its origin and VR where the hand took it. Whether an action applies held or in the world is part of its availability (`Interaction.IsHeld`, the `IsHeld` condition); the entry context names both the held item and the aimed object, so a held key works on the lock it points at. Reach 3 m from the eyes to the nearest collider surface. Keys E, Q, R, F; gamepad West, North, RB, LB; VR right trigger, A, B, left X. |
| Effects | `Acurati/Flame Volume` shader (`Shaders/FlameVolume.shader`), `FlameNoise3D` | URP. A raymarched volumetric flame inside a unit box: an analytic tapered profile in object space, its silhouette displaced by a tiling 3D noise (four periodic Perlin octaves packed in RGBA, 32³, the shader's default `_NoiseTex`) scrolling upward, integrated front to back with premultiplied alpha. An optional blue zone at the root (off by default, used by the candle) is a height mask that reaches higher where the flame is thin. Step count (8/12/16) and a second noise tap are material keywords. Follows the Lotec Voxel Lighting package's global `TONEMAP_*` keywords and `_ExposureLinear` when that package sets them; otherwise untonemapped, for URP's post-processing. Extracted from The Cabin, which now uses it from the kit (same shader GUID). |
| Other | `ScreenFader`, `AdditiveSceneLoader` | Fader: a quad in front of the active camera, unscaled time. Loader: bootstrap scene loads a level additively and makes it active. |
| Editor | `PlayerFactory` | GameObject > Lotec Starter Kit > Player / Settings Menu. |

## Game code

How a game extends the kit from code. Setting things up in the Editor is in the
[level designer guide](GUIDE.md).

**Player.** Game code uses `PlayerRigSwitcher.Instance.ActiveRig` (a `PlayerRig`) and nothing more
specific, so it works in every mode and with any VR rig: `Teleport(feet, yaw)`;
`ControlEnabled = false` for a cutscene, then `PlaceHead(pose)` / `MoveHeadTo(target, seconds)`
(a flat rig follows the full pose, a VR rig position and heading; turning control back on stands
a flat body under the head); `Head`, `Camera`, `HoldAnchor`, `FeetPosition`, `Mode`, `RigChanged`.
In VR, `Teleport`, `PlaceHead` and `MoveHeadTo` move the XR Origin directly, not through the
providers, so cutscenes are exact. `GameplayInput.Block(owner)` / `Unblock(owner)` pauses player
input without touching the rig. `PlayerRigSwitcher.Instance.ForceMode(PlayerMode.VR)` runs the VR
rig without a headset. `XrTeleportSurfaces.Refresh()` after building level geometry at run time.

**Settings.** Register typed settings once; the menu lists them under their category:

```csharp
public static class MyGameSettings {
    public static readonly BoolSetting HardcoreMode = SettingsRegistry.Register(
        new BoolSetting("mygame.hardcore", "Hardcore mode", "Gameplay", false) {
            Tooltip = "No hints.",
        });

    // Static fields initialise on first use; register before the menu first opens.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Register() => _ = HardcoreMode;
}
```

Read with `.Value`, react with `Changed`; `IsVisible` hides a setting from the menu without
changing its value; `OptionAvailable` limits a choice's options to those usable now. Prefix keys
with the game's name — a changed key loses saved values. Values are written at once and flushed
on menu close, focus loss and quit (`SettingsRegistry.Save()`). Built-in defaults are edited in
`StarterKitSettings`. Another store (cloud, file): implement `ISettingsStore` and assign
`SettingsRegistry.Store` early. `SettingsMenu.AddButton("Restart", action)` adds footer buttons.

**UI.** `PlayerMessages.Show(text, seconds, tag)` from anywhere; the tag becomes a style class
(`"Warning"` → `lsk-hud__message--warning`). `UiTheme.Current` skins every panel without its own
theme. `Recenter()` on the HUD or menu places the VR panel in front again. A `PanelSettings`
asset on a `UIDocument` is copied and used instead of the code-made one (HUD sorting order 10,
menu 100). Restyle any class in a theme's sheet (`lsk-menu__card`, `lsk-hud__key`, ...); sizes
are panel pixels at 1920x1080.

**Interactions as classes.** Subclass `Interaction`; implement `IExplainedInteraction.GetMissing`
to be offered dimmed with a hint:

```csharp
public class Grab : Interaction {
    public override string DisplayName => $"Pick up {Interactable.DisplayName}";       // default: class name in words
    public override bool IsAvailable(Interactor who) =>                                 // called every frame; keep it cheap
        who.Grabber != null && !who.Grabber.IsHolding;
    public override void Execute(Interactor who) => who.Grabber.Grab(Interactable);
}
```

`IsHeld(who)` for held-only actions, `who.Grabber.TryGetHeld(out Flame flame)` to depend on what
is held. Component interactions come after a `ConfigurableInteractable`'s entries; disabled ones
are skipped.

**Interaction parts.** A component holds the behaviour (`Door`: `SetOpen`, `IsOpen`); parts adapt
it in a line or two, next to it (`DoorParts.cs`):

```csharp
[Serializable, InteractionPart("Door/Set open")]
public class SetDoorOpen : ComponentAction<Door> {
    [SerializeField] bool _open = true;
    public bool Open { get => _open; set => _open = value; }
    protected override void Apply(Door door, in InteractionContext context) => door.SetOpen(_open);
}
```

A part's name says what it does, its Target what it acts on; "held" in a name means the *other*
object. A missing component fails a check, so write checks in the positive when the target may
lack the component (`DestructibleIsIntact`). Entries are set up from code the way the Inspector
reads, rather than by editing scene YAML (`[SerializeReference]` `rid`s break easily):

```csharp
stove.AddEntry(new InteractionEntry("Light stove")
    .When(new IsActive(fire, expected: false))
    .Requires(new FlameIsLit { Target = InteractionTarget.HeldItem }, "I need something burning to light it with.")
    .Do(new SetActive(ActiveChange.Enable, fire)));
```

`Interact(index, actor)` runs an entry for an NPC. Duplicating a list element in the Inspector
shares its parts in Unity 6.6; `OnValidate` gives the copy its own. Renaming or moving a part class
needs `[MovedFrom]`, or saved data breaks.

## Sample and demo

`Samples~/Usage samples/`: `Scenes/PlayerDemo.unity`, `Prefabs/` (`Player`, `Key`, `Explosives`, the
variant chain `Door` → `DoorLocked` → `DoorLockedDestructible`, and `FlameVolume` — a cube with
the flame material and a child point light flickered by the sample's `FlameFlicker`, and its variant
`CandleFlame` — a slim, calm teardrop with a blue root, its own `CandleFlame.mat` and a dim light), sample scripts in
`Scripts/` (assembly `Lotec.StarterKit.Samples`) and `SampleSettings` (a game setting in the
Gameplay tab). In the scene:

- one class-based interaction, the bed's `Sleep` (a cutscene through the `PlayerRig` API), and
  crates picked up by the kit's `Grab` component;
- configurable interactables for the rest: a lamp (its light object switched by *Set active*), a
  sign, a candle that lights or blows out while held, upright by its grab anchor (its flame a `CandleFlame` instance standing
  on the wax), a fireplace it lights (its description going from "Cold." to "Warm."; its fire a
  `FlameVolume` instance, resting on top of the box), the room door and a
  cupboard (`Door` prefab instances) with a pressure plate,
  a notice, and a stove lit by enabling its fire object;
- a locked cellar behind the start point (instances of the `Key`, `Explosives` and
  `DoorLockedDestructible` prefabs), opened with a key (an "Unlock door" entry on the key,
  aimed at the door's `Lock`) or blown open (a "Place explosives" entry on the charge, aimed at the
  door's `Destructible`; the `Explosive` component owns the fuse).

Every prop has its logic on a root and its mesh and solid collider on a `Model` child.

The demo's `Assets/Scenes/Bootstrap.unity` holds only an `AdditiveSceneLoader` that loads the
sample; the build scene list is Bootstrap, then the sample.

## Next steps

1. Verify on hardware: a Quest through OpenXR (add `com.unity.xr.openxr` to the demo and enable the
   loader), a phone browser, and the WebGL build from CI.
2. Lower `"unity"` in `package.json` once the code is checked on the oldest editor wanted
   (The Cabin is on 6000.5).
3. Settle `ConfigurableInteractable` (on trial in the sample). Leaning: keep both, entries for
   one-off behaviour and `Interaction` components for patterns that recur (`Grab` for picking up);
   then convert the sample's remaining class-based props and The Cabin to that split.
