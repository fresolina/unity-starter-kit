# Developer guide

How to work on and tune the starter kit, organised by domain. Each component gets a section here
as it lands — what it does, and which knobs to turn for the things people actually want to change.

## Working on the package

The demo references the package with `file:../../package`, so the Editor compiles the package
sources directly: save a file in `package/Runtime/` and the open Editor recompiles it. There is no
copy step and no reimport to remember.

Two assemblies:

| Assembly | Folder | Platforms |
| --- | --- | --- |
| `Lotec.StarterKit` | `package/Runtime/` | all |
| `Lotec.StarterKit.Editor` | `package/Editor/` | Editor only; references the runtime assembly |

Editor-only code belongs in `package/Editor/`. Putting it in `Runtime/` behind `#if UNITY_EDITOR`
compiles, but it drags editor types into player builds' dependency graph — use the Editor assembly.

## Samples

Sample scenes, prefabs and scripts live in `package/Samples~/Usage samples/`. Unity ignores a
folder whose name ends in `~`, which is what keeps samples out of the package's compiled output
and lets the Package Manager offer them as an optional import.

`project-demo/Assets/_Samples` links to that folder; `scripts/setup-samples-link.sh` creates a
symlink, and `scripts\setup-samples-link.cmd` a directory junction (which is why the Windows script
needs neither Developer Mode nor elevation). Through the link the path no longer ends in `~`, so
the demo project does import and compile the samples.

**Edit samples through `package/Samples~/...`.** Editing `project-demo/Assets/_Samples/...` writes
through the same link and works, but it is easy to mistake for demo-local content and commit
confusion along with it.

The link is not committed, so:

- after cloning, run the setup script once;
- in CI, the `Import demo samples` step in `webgl-pages.yml` copies the folder in instead.

## Player

Add a player to a scene with **GameObject > Lotec Starter Kit > Player**, or drop in the sample's
`Prefabs/Player.prefab`. Either gives:

```
Player            PlayerRigSwitcher, Interactor, InteractorInput, Grabber, ScreenFader
  Flat Rig        CharacterController, CharacterMotor, DesktopInput, PointAndClickInput, FlatPlayerRig
    Head          pitch pivot at eye height
      Camera
      Hold Anchor
  VR Rig          CharacterController, XROrigin, XrPlayerRig, XrLocomotion
    Camera Offset   floor offset, set by XR Origin
      Main Camera   TrackedPoseDriver (HMD)
      Left Controller   TrackedPoseDriver (aim pose), XRRayInteractor, XRInteractorLineVisual
      Right Controller  the same
        Teleport Interactor   XRRayInteractor (projectile, Teleport layer), XRInteractorLineVisual
    Locomotion    LocomotionMediator, XRBodyTransformer (XRI)
      Gravity, Move, Snap Turn, Smooth Turn, Teleportation   XRI providers
    Teleport Area TeleportationArea, XrTeleportSurfaces
  HUD             UIDocument, PlayerHud (UI Toolkit; a floating panel in VR)
  Settings Menu   UIDocument, SettingsMenu (UI Toolkit; a VrPanelSurface in VR)
EventSystem       InputSystemUIInputModule, PanelInputConfiguration; XRUIInputModule and
                  XRUIToolkitManager added in VR (scene root)
```

Both rigs start inactive; `PlayerRigSwitcher` activates one. Place the Player where it should
spawn — both rigs start at its position.

**Which mode runs.** Automatic: VR while an XR display is running, point and click on phones,
tablets and touch-only devices (including mobile browsers), desktop otherwise. The player can
override it with the Control mode setting, which only offers the modes the device can use (VR
only while a headset runs). To try VR in the Editor without one, call
`PlayerRigSwitcher.Instance.ForceMode(PlayerMode.VR)`: the VR rig then runs without a headset,
which is enough to check UI placement.

At start the switcher activates no rig while a headset is still starting (an XR display exists
but is not running yet, which takes seconds over Link), up to `Xr Start Wait` (3 s), instead of
starting flat and switching to VR a moment later. That avoids a flash of the flat view, and keeps
packages that remember the first camera they see, such as XR Composition Layers, on the VR one.

**From game code** use `PlayerRigSwitcher.Instance.ActiveRig` (a `PlayerRig`) and nothing more
specific, so the code works in every mode and with any VR rig:

- `Teleport(feet, yaw)` stands the player somewhere.
- `ControlEnabled = false` freezes player input for a cutscene; `PlaceHead(pose)` /
  `MoveHeadTo(target, seconds)` then put the eyes anywhere (a flat rig follows the full pose, a VR
  rig only position and heading). Turning control back on stands a flat body under the head.
- `Head`, `Camera`, `HoldAnchor`, `FeetPosition`, `Mode`, and the `RigChanged` event.
- `GameplayInput.Block(owner)` / `Unblock(owner)` pauses player input without touching the rig
  (the menu uses it).

### Movement feel (flat screen)

On `CharacterMotor`: walk speed, sprint multiplier, acceleration (lower feels heavier), jump height
(0 disables), standing and crouching heights, eye offset below the top of the capsule, and max
pitch. Mouse sensitivity, gamepad look speed, invert Y and field of view are player settings, not
Inspector values.

On `DesktopInput`: toggle or hold crouch, cursor locking, and every binding. Each action is an
embedded action with defaults; switch it to "Use Reference" to use an action from the game's own
asset.

### Point and click (web, mobile)

On `PointAndClickInput`: drag threshold (pixels at 1080p), longest tap, tap layers, steepest
walkable slope, arrival distance, and an optional destination marker (a scene object or prefab).
Paths follow a NavMesh when one is baked around the destination and the player, and go straight
otherwise. Tapping an interactable walks until it is within the Interactor's reach, then selects
it; the HUD shows its interactions as buttons.

### VR

The VR Rig is the XR Interaction Toolkit's XR Origin, and everything the player does with the
controllers is XRI's. `XrPlayerRig` sits next to the `XROrigin`, reads the head camera and tracking
space from it, and adds the kit's `PlayerRig` API; assign the two controllers (`Left Hand`,
`Right Hand`). XR Origin requests floor tracking, so on a headset the camera offset drops to 0 and
the head is at the player's real height; without one (forced VR in the Editor) the camera stays at
the offset's 1.6 m. To use XRI's own XR Origin prefab from its Starter Assets instead, put
`XrPlayerRig` and `XrLocomotion` on it, assign its controllers, and add a Teleport Area (below).

The project needs XR Plug-in Management with a loader (OpenXR) for VR to start at all; the kit
does not add one. With OpenXR, also enable an **interaction profile** for the controllers under
Project Settings > XR Plug-in Management > OpenXR (Oculus Touch Controller Profile and Meta Quest
Touch Plus Controller Profile for Quest; on both the PC and Android tabs). Without one the headset
tracks but no controller exists for the Input System, so nothing moves, turns or interacts.

**Controllers.** Each has XRI's `XRRayInteractor` with an `XRInteractorLineVisual`:

- it **points**: the line stops at what it hits, blue on something XRI can grab, and an
  `XrPointerCursor` puts a white dot where it meets a menu or a grabbable item, like the Quest's
  own cursor, the same size on screen at any distance (`Angular Radius`, `Color`). XRI's line
  visual has a reticle too, but it never counts a hit on a UI Toolkit panel as valid, so it would
  not show on the menu; the cursor is drawn late in the transparent queue so the panel does not
  cover it. Assign a `Reticle` on the line visual to use XRI's instead. The kit's
  `Interactor` aims along the pointing hand's ray (a player setting), so the HUD names what it
  points at and the trigger runs its first action, as on desktop. The ray is as long as the
  `Interactor`'s `Reach` (3 m), kept in step by `XrPlayerRig` even when the reach changes at run
  time, so the line ends where interacting ends and nothing further away can be grabbed or
  clicked;
- it **presses menus**: in VR the event system switches to XRI's `XRUIInputModule`, and
  world-space canvases get XRI's `TrackedDeviceGraphicRaycaster`. While the ray is on a menu the
  trigger clicks the menu and nothing in the world counts as aimed at;
- it **grabs** with the grip button: items with the kit's `Grab` get an XRI `XRGrabInteractable`
  at start (or keep the one you added to tune), are pulled into the hand and thrown on release.
  The player's `Grabber` reports the item in hand as held, so held-item actions (a key on its
  lock, a candle to the fireplace) work as on desktop. There is no "Pick up" or "Drop" action in
  VR: you grip and let go. Items need a `Rigidbody`. Without a grab anchor an item stays where
  the hand took it (XRI's dynamic attach); with one, it snaps to that anchor (see below).

Controller inputs left unset get the kit's bindings at start (grip selects, trigger activates and
presses UI); line renderers without a material get the kit's line material. Assign the game's
own actions on an interactor to override them. The kit's interaction keys stay as on the HUD:
trigger, A, B, X.

**Locomotion** is XRI's: the `Locomotion` child holds the `LocomotionMediator`, the
`XRBodyTransformer` (which moves the `CharacterController` on the origin and keeps its capsule
under the head), and one provider per style. `XrLocomotion` enables the providers the VR settings
pick (teleport or smooth walking, snap or smooth turning), copies speeds and angles onto them, and
disables them all while a menu or cutscene holds the player. Tune the providers themselves for
anything the settings do not cover (strafe, fly, in-air control, snap debounce, gravity).
Provider inputs left empty get the kit's bindings at start: left stick moves, right stick turns.

**Teleport** is XRI's too. Push the right stick forward: the right hand's `Teleport Interactor`, a
projectile `XRRayInteractor` on interaction layer 31 (the one XRI's Starter Assets name
"Teleport"), shows its arc and selects the `TeleportationArea` it lands on. Let go and the area
sends the destination to the `TeleportationProvider`; pull the stick back to cancel. The arc stays
up while the stick springs back, and the jump happens once it is near the centre (`Release
Threshold` on `XrLocomotion`). Turning pauses while aiming, since it shares the stick, and that
hand's pointer line hides while the arc shows. Only the line is switched off, not the pointer ray
itself, so an item held in that hand stays held. (XRI's Starter Assets do this with their
`ControllerInputActionManager`, a sample script the kit cannot depend on.) With
`Blink On Teleport` and a `ScreenFader`, the screen blinks during the provider's `Delay Time`.

Scenes need no teleportation areas: `XrTeleportSurfaces`, on the VR Rig's `Teleport Area`, fills
its `TeleportationArea` with every solid, static collider in the loaded scenes (on its `Layers`),
leaving out props (anything with a `Rigidbody`, under an `Interactable` or an XRI interactable)
and the player. XRI refuses surfaces steeper than `Max Slope` by their normal, so walls are in the
list but cannot be landed on. Scenes loaded later are added when they load; call `Refresh()` after
building level geometry at run time. Arc speed and colours are on the Teleport Interactor and its
line visual.

A **reticle** marks where the teleport lands: a ring with a faint filled centre, lying flat on the
surface, shown by XRI's line visual while the target is valid. `XrLocomotion` builds it in code
(`Reticle Color`, `Reticle Radius`), so it needs no assets. To use your own, assign a prefab or
object as the Teleport Interactor line visual's `Reticle`; the kit's is then not made. XRI turns
it so its up follows the surface: model it flat in its XZ plane.

Game code still uses `PlayerRig` only; `Teleport`, `PlaceHead` and `MoveHeadTo` move the XR Origin
directly through its own helpers, without the providers, so cutscenes are exact.

## Settings

Every setting is a typed object registered once, saved through `SettingsRegistry.Store`
(PlayerPrefs by default) and listed by the menu under its category:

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

- Types: `BoolSetting`, `FloatSetting` (min, max, step, .NET format such as `"0%"`),
  `ChoiceSetting` (options from a delegate, stored by index), `EnumSetting<T>` (stored by name, so
  reordering the enum keeps players' choices).
- Read with `.Value` (or implicitly); react with `Changed`.
- `IsVisible` hides a setting from the menu when it does not apply, for example only in VR; it
  keeps its value and still applies.
- Prefix keys with the game's name. A changed key loses players' saved values.
- Values are written at once and flushed to disk on menu close, focus loss and quit
  (`SettingsRegistry.Save()`).

The built-in settings are in `StarterKitSettings`. Quality, resolution scale, fullscreen, v-sync
and volume are applied there whenever they change; the rest are read by the components that use
them. Changing a built-in default means editing `StarterKitSettings`. Resolution scale writes to
the active URP asset; in the Editor the original value is put back when play mode ends.

To keep settings somewhere else (a cloud save, a file), implement `ISettingsStore` and assign
`SettingsRegistry.Store` early; every registered setting reloads from it.

## Settings menu and HUD

Both are UI Toolkit, built in code, styled by USS in `Runtime/Resources/Lotec.StarterKit`, and
skinned together by a `UiTheme` (below).

### Settings menu

`SettingsMenu` opens with Escape, the gamepad's Start, the left VR controller's menu button, or
the Menu button shown in the corner in point-and-click mode. In web builds it also opens when the
browser frees the cursor, because the browser eats that Escape press. It pauses time while open
(untick `Pause While Open` for multiplayer), and offers Reset (the open tab), Quit (not on WebGL
or iOS) and Resume. `AddButton("Restart", action)` adds game buttons to the footer.

It is generated from the settings registry: a tab per category, a row per visible setting, with a
switch for a `BoolSetting`, a slider and its value for a `FloatSetting`, and a dropdown for a
choice (`ChoiceSetting`, `EnumSetting`). Hovering or focusing a row shows its tooltip in the hint
line. Every page is built once and then only shown or hidden, so switching tabs and changing
settings never rebuild it; a setting that shows or hides others (turn style shows snap angle or
turn speed) just toggles their rows. Gamepad: the stick moves between controls, the shoulder
buttons switch tabs (`Previous Tab`, `Next Tab`).

A dropdown lists only the options the device can use now, plus the current value
(`IChoiceSetting.IsOptionAvailable`; set `OptionAvailable` on a `ChoiceSetting` or `EnumSetting`).
The control mode uses it: VR only while a headset runs, mouse and keyboard only on a device that
is not touch-first, point and click only with a mouse or touchscreen, so a player cannot switch
to a mode they then cannot leave.

**Placement.** On flat screens the menu is a screen overlay over a dimmed game, scaled from
1920x1080 (portrait fits width, landscape height); the card is 1240x820 and shrinks to fit small
screens. In VR the menu renders into a texture (`Vr Resolution`, 1.5 times the card for sharp
text) on a `VrPanelSurface`, `Vr Width` wide, `Vr Distance` ahead and `Vr Height` above or below
the eyes, placed when it opens (`Recenter()` places it again). Like the HUD it is a composition
layer when the headset can draw one and an in-scene quad otherwise, over the world either way,
and over the HUD: the menu's surface has the higher draw order, as a layer and as a quad.

**Pressing it in VR.** A composition layer is not in the scene, so the rays cannot hit it. The
surface has a box collider where the menu is shown (solid, because XRI's rays ignore triggers;
it exists only while the menu is open, and belongs to the player, whose own raycasts skip it). The
surface turns each ray hit into pointer events on the panel, as a mouse would: moving the ray
hovers, the trigger presses, holding it drags a slider. The ray that is pressing keeps the
pointer; otherwise the pointing hand's ray drives it, else the other. Each ray on the menu gets a
cursor dot drawn inside the panel (`.lsk-cursor` in `Common.uss`), since a layer would cover a
dot drawn in the scene. XR Composition Layers has interactive layer UI of its own ("Interactable
UI Mirror"), but only for uGUI canvases.

The surface moves its collider into the physics world at once when placed (`Physics.SyncTransforms`):
the menu pauses the game, and while time stands still no physics step would do it.

The menu is drawn over everything, so it can be pressed through everything too. Its collider is on
the built-in **UI** layer, and while the menu is open both rays only hit that layer: a door or wall
between the player and the menu does not stop them. Each ray gets its own mask back when the
menu closes. Keep world geometry off the UI layer.

`ModeAwareCanvas` is still in the kit for a game's own uGUI canvases: a screen overlay on flat
screens, a world-space panel in VR that is fixed or follows the head, drawn over walls.

### Skins

The HUD and the menu share their colours as USS variables on `.lsk-ui`
(`Resources/Lotec.StarterKit/Common.uss`): `--lsk-text`, `--lsk-text-dim`, `--lsk-panel`,
`--lsk-panel-solid`, `--lsk-panel-border`, `--lsk-accent` and its `-soft`/`-strong` variants,
`--lsk-on-accent`, `--lsk-control`, `--lsk-row`, `--lsk-key`, `--lsk-message-edge`,
`--lsk-thinking` and a few more. A **`UiTheme`** asset (Assets > Create > Lotec Starter Kit > UI
Theme) is a skin: a style sheet added after the kit's, and optionally a font. Assign it to the HUD
and the menu, or set `UiTheme.Current` to skin every panel that has none, at any time.
Recolouring is one rule in the theme's sheet:

```css
.lsk-ui { --lsk-accent: rgb(255, 170, 60); --lsk-panel: rgba(30, 20, 10, 0.85); }
```

and any class can be restyled too (`lsk-menu__card`, `lsk-menu__row`, `lsk-hud__prompt`,
`lsk-hud__key`, ...); sizes are panel pixels at 1920x1080. Don't edit the kit's sheets in the
package.

Two skins come with the kit, in `Resources/Lotec.StarterKit/Skins` (`FantasyTheme`,
`DetectiveTheme`, each with its `.uss`):

- **Fantasy**: dark carved wood, parchment text, gold frames and a glowing gold title, wax-seal key
  caps, arcane violet thoughts. Text in Alegreya, a calligraphic storybook serif; titles in
  Cinzel, Roman inscription capitals.
- **London detective** (1880s): cream writing paper and black ink, oxblood and brass, square ruled
  frames, ledger-ruled menu rows, case-note thoughts in oxblood italics. Text in Libre Caslon
  Text; titles in IM Fell English SC, old-print small caps.

The skins set their fonts in USS (`-unity-font-definition: url("Fonts/...ttf")`): one on `.lsk-ui`
for all text, and one on the title classes (`lsk-menu__title`, `lsk-hud__name`). The fonts are in
`Skins/Fonts`, unmodified from Google Fonts, each with its SIL Open Font Licence file (`OFL.txt`),
which must stay with the font when a game ships it. Alegreya, Cinzel and Libre Caslon are variable
fonts; Unity uses their regular weight and synthesises bold and italic. A theme's `Font` field,
when set, overrides the text font. The sample's Graphics tab has an *Interface skin* setting that
switches between the skins live.

### HUD

`PlayerHud` is built in code on the HUD's `UIDocument`:

- a crosshair dot on desktop that opens into a ring in the accent colour over something interactive;
- a card below the centre with the target's name and description, then each available
  interaction with a key cap for the button that triggers it, for the device used last (E, Q on
  the keyboard; the gamepad's buttons; Trigger, A, B, X in VR). In point and click the
  interactions are round buttons to tap instead;
- actions that are offered but not possible yet (an entry with a requirement and a hint, while the
  "show unavailable actions" setting is on) are dimmed. Their hint is not repeated on the card: it
  appears as a message once the player tries the action;
- `PlayerMessages.Show(text, seconds, tag)` from anywhere puts a card above the centre that fades
  in and out. Up to three stack (`Max Messages`), the oldest leaving first; showing the same text
  again keeps the card up longer instead of stacking a copy. The tag becomes a style class:
  `"Thinking"` adds `lsk-hud__message--thinking`, which is italic with its own edge colour. A new
  message style is a class for a new tag: `.lsk-hud__message--warning { border-left-color: red; }`
  for `PlayerMessages.Show(text, 3f, "Warning")`.

**In VR**, where screen overlays are not drawn, the HUD renders into a texture (`Vr Resolution`)
on a panel `Vr Distance` ahead that follows the head once it turns more than `Vr Follow Angle`, and
draws over walls. `Vr Ui Scale` draws everything larger than on a flat screen (1.6 by default),
since text needs to span about a degree to be read in a headset. `Recenter()` brings it back in
front at once.

**As a composition layer.** With the XR Composition Layers package
(`com.unity.xr.compositionlayers`) in the project and OpenXR's **Composition Layers Support**
feature on (Project Settings > XR Plug-in Management > OpenXR, PC and Android tabs), the HUD's
texture is shown as a quad overlay layer instead: the headset's compositor draws it over the scene
at the display's own resolution and refresh rate, so text is sharper and the HUD stays smooth when
the game renders below the headset's rate. The kit compiles this only when the package is
installed (`STARTERKIT_COMPOSITION_LAYERS`), and the panel's `VrPanelSurface` (shared with the
settings menu) switches between the layer and its in-scene quad every frame depending on whether
a compositor is drawing layers, so forced VR in the Editor without a headset still shows the
quad. The demo has the package and the feature on. Each surface logs which way it is drawn when
it is shown and whenever that changes ("[StarterKit] HUD Surface (VR): drawn as a composition
layer", or "drawn as a quad in the scene, not a composition layer:" and the reason), with the VR rig's camera and the camera the package places layers relative to; the layer is used only when they are the same.

One limit of the package: it places layers relative to the first camera it found as `Camera.main`
and never looks again while that camera exists. A session that starts flat and only later goes to
VR (a headset put on mid-game) would get misplaced layers, so the HUD then stays on its in-scene
quad and logs a warning once; a session that starts in VR is unaffected (see the start-up wait
under Player).

Another: with domain reload off (as in the demo), the package stops its manager when play ends
and nothing restarts it before OpenXR's session begins in the next play, so OpenXR never sets up
its layer provider and every play after the first after a recompile would show quads. The kit
restarts the stopped manager when play starts (Editor only, `PanelCompositionLayer`); if a
package update renames what it uses, it logs a warning instead.

The HUD's and the menu's panel settings are made in code (the HUD at sorting order 10, the menu
at 100 above it); a `PanelSettings` asset assigned on the `UIDocument` is copied and used instead.

## Interaction

An object becomes interactive with an `Interactable` (name, description) and one or more
`Interaction` components on the same object, and a collider on a child. Write an interaction by
subclassing `Interaction`. An interaction that should be offered before it can work also
implements `IExplainedInteraction.GetMissing`, returning what the player still needs (or null);
the HUD then shows it dimmed, and the interaction shows that text when tried.

**Build props as a logic root with a `Model` child**, so the 3D model can be replaced by another
prefab without touching the scripts:

```
Candle            ConfigurableInteractable, Rigidbody, Flame, Grab     (scale 1)
  Model           MeshFilter, MeshRenderer, CapsuleCollider
  Flame           the effect Flame switches on and off
Pressure Plate    BoxCollider (trigger), InteractOnTrigger             (the trigger is logic)
  Model           MeshFilter, MeshRenderer
Cupboard Door     Door, ConfigurableInteractable                       (the root is the hinge)
  Panel           MeshFilter, MeshRenderer, BoxCollider
```

Never put scripts on the GameObject holding the Mesh Renderer and solid collider, prototype
primitives included. The aim ray finds the root through `GetComponentInParent`, a `Rigidbody` on
the root uses the child colliders, and the `Grabber` moves the whole hierarchy; the player's raycasts
skip a held item: on a flat screen it sits under the player, and in a VR hand the `Interactor`
passes it as `PlayerPhysics.Raycast`'s second ignored transform.

An interaction class — the kit's `Grab`, the pattern every pickable item shares:

```csharp
public class Grab : Interaction {
    public override string DisplayName => $"Pick up {Interactable.DisplayName}";       // default: class name in words
    public override bool IsAvailable(Interactor who) =>                                 // called every frame; keep it cheap
        who.Grabber != null && !who.Grabber.IsHolding;
    public override void Execute(Interactor who) => who.Grabber.Grab(Interactable);
}
```

The real `Grab` also hides that action in VR, where it gives the item XRI's `XRGrabInteractable`
instead and the grip picks it up (see VR above).

The sample keeps one class-based interaction of its own, the bed's `Sleep`, because it runs a
cutscene; everything else is entries on a `ConfigurableInteractable` (see below).

- **Held or in the world is just availability.** The interactor asks both the aimed object and the
  held item; an interaction that only makes sense in one role says so in `IsAvailable` — the
  `IsHeld(who)` helper for classes, the *This is held* condition for entries.
- **Held items.** `who.Grabber.TryGetHeld(out Flame flame)` lets an interaction depend on what is
  held, like the sample's fireplace that needs a lit candle, whether it is in front of the camera
  or in a VR hand. `Grab` picks an item up; while holding on a flat screen, "Drop" is offered
  automatically (in VR the player just lets go).
- **How an item sits in the hand** is its `Grab`'s optional **Grab Anchor**, a child transform
  placed where the hand holds it. Its forward axis points away from the hand and its up axis is
  up. On a flat screen the anchor is put on the rig's hold anchor; in VR it becomes the
  `XRGrabInteractable`'s attach transform (dynamic attach off), so the item is held the same way
  in both. The sample's candle has its anchor low on the wax, unrotated, so it stays upright; the
  key has its anchor at the bow, turned 90° about Y so the blade points forward. Without an anchor
  the item is held at its origin on a flat screen. To change the grip, move or turn the `Grab
  Anchor` child in the prefab. A grab anchor also replaces the attach transform of an
  `XRGrabInteractable` you added yourself.
- **Order** in the HUD and on the keys: the target's interactions, then the held item's, then Drop.
  Keys are positional: E, Q, R, F; gamepad West, North, RB, LB; VR right trigger, A, B, left X —
  rebind on `InteractorInput`.
- **Reach** (`Interactor`) is measured from the eyes to the nearest collider surface, 3 m by
  default. Layers and trigger handling are on the same component.
- The aim ray ignores the player's own colliders and anything held (`PlayerPhysics.Raycast`).

### Configurable interactables (composed from small classes) — trial

`ConfigurableInteractable` is an `Interactable` whose interactions are a list of entries, each
composed from small condition and action classes. It is data-driven in what an object is
composed of, and strictly class-based in every piece: no UnityEvents, no member names as text, no
reflection. It is being tried side by side with `Interaction` subclasses; the sample's cupboard,
notice, stove and pressure plate use it.

The object's behaviour lives in a plain component (`Door`: `SetOpen`, `IsOpen`, `IsMoving`).
Typed parts adapt it, one or two lines each, on top of `ComponentCondition<T>` and
`ComponentAction<T>`:

```csharp
[Serializable, InteractionPart("Door/Is open")]
public class DoorIsOpen : ComponentCondition<Door> {
    protected override bool Check(Door door, in InteractionContext context) => door.IsOpen;
}

[Serializable, InteractionPart("Door/Set open")]
public class SetDoorOpen : ComponentAction<Door> {
    [SerializeField] bool _open = true;
    public bool Open { get => _open; set => _open = value; }
    protected override void Apply(Door door, in InteractionContext context) => door.SetOpen(_open);
}
```

- **Target**: each part works on one object: *this object* (the one the entry belongs to, held
  or lying in the world), the *held item*, the *aimed object* (what the actor points at), the
  *actor*, or a *specific* component picked in the Inspector. The interaction context names the
  same objects (`Self`, `Held`, `Aimed`, `Actor`), and the player's `Interactor.Aimed` is what it
  points at. **Expected off** inverts a condition, and a missing component counts as the check
  failing, so "no lit flame in hand" (`FlameIsLit`, held item, expected off) also holds with empty
  hands. The flip side: "the aimed thing is not broken" would also hold for a bare wall, so write
  such checks in the positive (`DestructibleIsIntact`) when the target may lack the component.
- **Naming parts**: a part's name says what it does; its Target field says what it acts on. A
  word like "held" in a name refers to the *other* object involved, which the Target field cannot
  express ("Place held" places the held charge on its target; "Held key fits" checks its target
  lock against the held key).
- **An entry** is a label and:
  - **conditions** — whether the entry exists right now (the stove is not lit yet);
  - **requirements** and a **hint** — whether it works (a lit candle in hand). With a requirement
    missing, an entry with a hint is still offered while the player's *Show actions you cannot do
    yet* setting (Gameplay tab, on by default) is on, dimmed in the HUD, and choosing it shows the
    hint as a message; without a hint, or with the setting off, it stays hidden until it would work;
  - **actions**, run in order.

  A label that depends on state is two entries with opposite conditions ("Open" when closed,
  "Close" when open).
- **Set up from code** (Editor scripts, or an AI driving the Editor) reads like the Inspector:

  ```csharp
  stove.AddEntry(new InteractionEntry("Light stove")
      .When(new IsActive(fire, expected: false))
      .Requires(new FlameIsLit { Target = InteractionTarget.HeldItem }, "I need something burning to light it with.")
      .Do(new SetActive(ActiveChange.Enable, fire)));
  ```

  Prefer this over editing the scene YAML: `[SerializeReference]` objects are stored as `rid`
  cross-references that are easy to break by hand.
- **Anyone can act**: `InteractionContext` carries the actor and what it holds, and the player's
  interactor only when the player acts. `Interact(index, actor)` runs an entry for an NPC;
  `InteractOnTrigger` runs conditions and actions for whatever enters a trigger (the pressure plate
  opens the cupboard with a Specific `SetDoorOpen`).
- **Enabling and disabling GameObjects** needs no game code: *GameObject / Set active* enables,
  disables or toggles a list of objects, and *GameObject / Is active* checks one (its own flag).
  A prop whose state is "a child is on or off" — the stove's fire, a light, an open variant of a
  model — is then just entries. Give it a component only when the state is more than that.
- **Held or lying in the world is a condition, not a field.** An entry on an item that can be
  picked up applies in both roles unless *Held item / This is held* says which. The context
  carries both the held item and the aimed object, so an entry on a held tool works on what it is
  pointed at.
- **Put tool actions on the tool.** The sample's cellar door is opened by a key or by
  explosives, and the door knows neither: it has `Lock` and `Destructible` (abilities, with their
  state), and one *Open* entry whose requirement is "not locked" with the hint "It's locked". The
  key carries *Unlock door* (this is held, `HeldKeyFits` on the aimed lock; `UnlockLock`, a
  message, *Use up held item*); the explosives carry *Place explosives* (this is held,
  `DestructibleIsIntact` on the aimed object; `PlaceHeldExplosive`). Any other lock or
  destructible works with them unchanged, and a new tool never touches the doors. The fuse and the
  blast live on the `Explosive` component; actions stay instant. Both items are picked up by a
  `Grab` component, and arming the charge turns its `Grab` off.
- **Prefabs carry the shared setup.** The sample has `Key`, `Explosives` and a door chain built
  from variants, each step adding one thing: `Door` (Door, Open/Close entries) → `DoorLocked`
  (+ `Lock`; any key fits) → `DoorLockedDestructible` (+ `Destructible` and its rubble). An
  instance overrides only what is its own: a name, a description, which `Key` its `Lock` takes.
  Change an entry in a prefab and every instance gets it. The base door's *Open* already requires
  "not locked" (`LockIsLocked`, expected off), which holds on a door with no `Lock`, so the
  variants only add components and never override the entry lists — keep it that way, since
  `[SerializeReference]` lists are the fragile part of prefab overrides. To give a key or door
  another look, replace its `Model` child. A door's root is its hinge, on the floor: place it
  at the hinge side of the opening and it swings around that point; the room door and the cupboard
  are `Door` instances placed that way, the cupboard turned 90° with its own `Model`.
- **Entries for one-offs, components for patterns.** When the same entry turns up on many objects,
  make it a component (an `Interaction` subclass) instead of repeating it. *Pick up* is the first:
  every pickable item would otherwise repeat "not held, hands empty → pick up", so they all get
  the kit's `Grab` component, the counterpart of the *Drop* the `Grabber` adds by itself. Component
  interactions are offered after the object's entries; a disabled one is skipped, which is how an
  armed charge stops being pickable.
- Other kit parts: *Is holding*, *Is the player*, *Show message*, *Set description*, *Drop*,
  *Use up held item*. *Set description* changes what the HUD shows under an object's name: the
  sample's fireplace reads "Cold." until *Light fire* sets it to "Warm.". Game parts sit next to the component they adapt (`DoorParts.cs`, `LockParts.cs`,
  `DestructibleParts.cs`, `FlameParts.cs`).
- Entries are offered before any `Interaction` components on the object, in list order, which is
  also the key order.
- Duplicating a list element in the Inspector shares its parts with the original in Unity 6.6;
  `OnValidate` gives the copy its own. Renaming or moving a part class breaks saved data unless the
  class gets `[UnityEngine.Scripting.APIUpdating.MovedFrom]`.

## Effects

### Flame volume

`Acurati/Flame Volume` (`package/Shaders/FlameVolume.shader`, URP) draws a volumetric flame inside
whatever box mesh carries it: a Unity cube, so the flame fills its object-space unit box. Start
from the sample's `Prefabs/FlameVolume` (with `Materials/FlameVolume.mat`), or make a material with
the shader — its noise texture defaults to `Shaders/FlameNoise3D`, so a new material works as is.
The sample scene's fireplace uses an instance as its fire: the fireplace's `Flame` component
switches it on and off. `Flame` is lit while its model is active, so whether a flame starts lit is
just that object's active checkbox.

For a candle, use `Prefabs/CandleFlame`, a variant of `FlameVolume` with `Materials/CandleFlame.mat`:
a slim teardrop (low *Base Pinch*, little *Silhouette Wobble* and *Erosion*), a yellow core, a
blue root (*Base Zone Strength* 1, *Height* 0.4) and no smoke, in a 0.05 × 0.12 × 0.05 box with a dim, steadier light (intensity 0.15) raised above the
flame. The light sits a few centimetres from the white wax, so anything much brighter blooms the
candle top into a hotspot; light a room with a separate light rather than this one. The sample's candle carries one as its `Flame` child, its box resting on
top of the wax; to make a new flame type, make another variant and tune its own material rather
than the shared one.

- **Size and placement**: scale and move the prefab root; the flame scales with the box. The box
  must not cut through scenery — the depth test runs against the box's near side, so geometry
  inside the box is drawn over (fit the box above the logs or the bowl, not into them).
- **Shape**: *Base Radius*, *Tip Taper*, *Base Pinch* (how quickly it rounds out at the fuel),
  *Top Dissipation* (fade towards the lid, so the smoke has no flat top) and *Edge Sharpness*.
- **Motion**: *Rise Speed*, *Swirl*, *Silhouette Wobble* and *Erosion* (big tongues vs. frayed
  edges), *Sway* / *Sway Speed* / *Sway Twist* for the plume wandering.
- **Colour**: the four HDR colours run from *Core* (hottest) to *Smoke*; *Intensity* scales all of
  it; *Heat Gain* and *Cool With Height* move where the colours fall. *Base (blue zone)* is a
  candle's blue root, off by default: *Base Zone Strength* turns it on, and *Base Zone Height* is
  how far up the box it reaches. The zone reaches higher where the flame is thin, so it wraps
  the outside like a cup while the dense core stays yellow lower down.
- **Density**: *Extinction* (how optically thick), *Opacity*, *Core Additive* (glow vs. occluding
  core), *Smoke Visibility*.
- **Cost**: *Ray Steps* Low/Medium/High (8/12/16) and *Detail Noise* (a second texture tap) are
  keywords. Use Low with detail off on Quest and phones.
- **Light**: the prefab's *Flicker Light* child is a realtime point light whose `FlameFlicker`
  modulates the intensity; keep its *Speed* near the material's *Sway Speed* so they move together.

With the Lotec Voxel Lighting package, the flame follows that package's tonemap keyword and
exposure (VoxelLit tonemaps in-shader, so the flame must match it). Without it, the flame outputs
linear HDR for URP's post-processing to tonemap.

## Screen fade and scene loading

`ScreenFader` (on the Player) fades the view to a colour and back with `FadeOut`, `FadeIn` or
`FadeTo` coroutines on unscaled time; `ScreenFader.Instance` finds it. It draws a quad in front of
the active camera, so it covers both eyes in VR without a renderer feature. Flat-screen overlay UI
(menu, HUD) stays visible above it.

`AdditiveSceneLoader` in a bootstrap scene loads a level next to it and makes the level the active
scene. With another scene already open in the Editor it only activates that one, so a level can be
played from Play with the bootstrap scene loaded beside it.

## Tests

EditMode tests live in `package/Tests/Editor/` (assembly `Lotec.StarterKit.Tests.Editor`); the demo
lists the package under `testables` so the Test Runner shows them. Settings tests swap in a
`MemorySettingsStore`, so they never touch the real PlayerPrefs. Components that must be attached
in a test have to come from a runtime assembly — Unity refuses to attach a MonoBehaviour defined
in an Editor assembly — so the interaction tests use the kit's own `Grab`.

## Building

```bash
dotnet build project-demo/project-demo.slnx
```

Unity generates the `.slnx` and the `.csproj` files; they are gitignored. If they are missing, open
the project in Unity once, or use **Edit > Preferences > External Tools > Regenerate project
files**.

## Releasing

Write conventional commits: `feat:` for a minor bump, `fix:` for a patch bump, anything else for
neither. Pushing to `main` refreshes the release pull request; merging it tags `<version>`, bumps
`package/package.json`, writes `package/CHANGELOG.md`, and publishes a WebGL build of the demo.

Never edit the `version` field or the changelog by hand — release-please owns both, and a manual
edit is overwritten on the next release.

## Publishing an unreleased build

Run the `webgl-pages` workflow from the Actions tab. It takes an optional git ref, a folder name
under `versions/`, and a label for the index page; left empty they default to the selected branch
and the date plus the short SHA.

If a build in CI behaves as though it imported the wrong sources, bump `LIBRARY_CACHE_SALT` in
`.github/workflows/webgl-pages.yml`. The Library cache falls back through `restore-keys` on a miss,
which is normally what you want but does let a run build against artifacts imported from different
files; bumping the salt forces a cold Library without deleting caches by hand.
