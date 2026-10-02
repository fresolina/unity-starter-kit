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
  VR Rig          CharacterController, XrPlayerRig, XrLocomotion, XrPointerRay
    Camera        TrackedPoseDriver (HMD)
    Left Hand     TrackedPoseDriver (aim pose)
    Right Hand
  HUD             Canvas, ModeAwareCanvas (follows the head in VR), PlayerHud
  Settings Menu   Canvas, ModeAwareCanvas, SettingsMenu
EventSystem       InputSystemUIInputModule (scene root)
```

Both rigs start inactive; `PlayerRigSwitcher` activates one. Place the Player where it should
spawn — both rigs start at its position.

**Which mode runs.** Automatic: VR while an XR display is running, point and click on phones,
tablets and touch-only devices (including mobile browsers), desktop otherwise. The player can
override it with the Control mode setting. To try a mode in the Editor, set Control mode in the
menu, or call `PlayerRigSwitcher.Instance.ForceMode(PlayerMode.VR)` — the VR rig then runs without
a headset, which is enough to check UI placement.

**From game code** use `PlayerRigSwitcher.Instance.ActiveRig` (a `PlayerRig`) and nothing more
specific, so the code works in every mode and with any VR SDK:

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

`XrPlayerRig` only needs transforms, so the rig can come from anywhere:

| Rig | Origin | Head | Hands | Floor tracking |
| --- | --- | --- | --- | --- |
| Kit's own (default) | VR Rig | Camera | Left/Right Hand | on |
| XR Origin (XRI) | XR Origin | Main Camera | controllers' aim transforms | off (XR Origin sets it) |
| OVRCameraRig (Meta) | TrackingSpace | CenterEyeAnchor | Left/RightControllerAnchor | off (OVRManager sets it) |

The project needs XR Plug-in Management with a loader (OpenXR) for VR to start at all; the kit
does not add one.

`XrLocomotion` gives teleport or smooth walking and snap or smooth turning, as chosen in the VR
settings. Disable it when the rig brings its own locomotion. Tune the teleport arc speed, landing
layers, max slope, NavMesh-only landing, colours and the blink (needs a `ScreenFader`). The
optional `CharacterController` on the VR Rig makes smooth walking collide; its capsule follows
the head.

`XrPointerRay` draws the pointing hand's ray up to what it hits, including world-space menus. The
pointing hand is a player setting.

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

`SettingsMenu` opens with Escape, the gamepad's Start, the left VR controller's menu button, or
the Menu button shown in point-and-click mode. In web builds it also opens when the browser frees
the cursor, because the browser eats that Escape press. It pauses time while open (untick
`Pause While Open` for multiplayer), and offers Reset (the open tab), Quit (not on WebGL or iOS)
and Resume. `AddButton("Restart", action)` adds game buttons to the footer.

**Restyle** with a `UiTheme` asset (Assets > Create > Lotec Starter Kit > UI Theme): font, font
sizes, text, panel, row, control and accent colours. Assign it to the menu and the HUD.

**Placement** is `ModeAwareCanvas`: a screen overlay on flat screens, scaled from a reference
resolution (portrait fits width, landscape height); a world-space panel in VR at a set width,
distance and height, either fixed (re-centred when opened) or following the head. In VR it draws
over the world so walls never cut it; untick `Vr Draw On Top` to depth-test it instead.

`PlayerHud` shows a crosshair on desktop, the target's name and description, and the available
interactions with the button that triggers each (for whichever device was used last), or as
buttons to tap in point and click. `PlayerMessages.Show(text, seconds)` puts a line above the
centre, from anywhere.

## Interaction

An object becomes interactive with an `Interactable` (name, description) and one or more
`Interaction` components on the same object, and a collider on it or a child. Write an
interaction by subclassing `Interaction`:

```csharp
public class OpenDoor : Interaction {
    public override string DisplayName => _open ? "Close" : "Open";   // default: class name in words
    public override bool IsAvailable(Interactor who) => !_moving;     // called every frame; keep it cheap
    public override void Execute(Interactor who) { ... }
}
```

- **Usage** decides when it is offered: `WhenTargeted` (pointing at it or tapped), `WhenHeld`
  (holding it, wherever the player looks — "Light candle"), or `Always`.
- **Held items.** `who.Grabber.TryGetHeld(out Flame flame)` lets an interaction depend on what is
  held, like the sample's fireplace that needs a lit candle. `Grab` picks an item up; while holding,
  "Drop" is offered automatically.
- **Order** in the HUD and on the keys: the target's interactions, then the held item's, then Drop.
  Keys are positional: E, Q, R, F; gamepad West, North, RB, LB; VR right trigger, A, B, left X —
  rebind on `InteractorInput`.
- **Reach** (`Interactor`) is measured from the eyes to the nearest collider surface, 3 m by
  default. Layers and trigger handling are on the same component.
- The aim ray ignores the player's own colliders and anything held (`PlayerPhysics.Raycast`).

### Configurable interactables (data instead of classes) — trial

`ConfigurableInteractable` is an `Interactable` whose interactions are a list of entries set up in
the Inspector, so most objects need no interaction class. It is being tried side by side with the
class-based `Interaction`; the sample's cupboard, notice, stove and pressure plate use it, the
door, sign, lamp and fireplace use classes.

The idea: the object's behaviour lives in a plain component (`Door` with `Open`, `Close`,
`Toggle`, `IsOpen`), and each entry only says how it may be used:

| Entry field | What it does |
| --- | --- |
| Label, alternate label + condition | "Open", or "Close" while `Door.IsOpen` holds |
| Usage | When targeted, when held, or always |
| Conditions | All must hold for the entry to be offered at all |
| Requirements | All must hold to run; with *Offer when requirements unmet* it is still offered and choosing it shows the unmet message (optionally only while a bool setting is on) |
| Actions | Steps in order: call methods (Unity event), show a message, pick up, drop |

Conditions and actions are `[SerializeReference]` objects picked from a type menu. The kit has
*Component bool* (reads e.g. `Door.IsOpen` on the target, the held item, the actor or a picked
object), *Is holding*, *Bool setting* and *Actor has tag*; a game adds its own by writing a small
`[Serializable]` class implementing `IInteractionCondition` or `IInteractionAction` (see the
sample's `FlameIsLit`).

Entries run for anyone: `Interact("Open", actor)` from code, or `InteractOnTrigger` for a
pressure plate; the context carries the actor and what it holds, and the player's interactor only
when the player acts. Entries are offered before any `Interaction` components on the object, in
list order, which is also the key order.

Things to know:

- *Component bool* finds its member by name, like a Unity event but invisible to code stripping:
  mark such members `[Preserve]` for IL2CPP builds with stripping above Minimal, or write a typed
  condition instead. A renamed member logs a warning and the condition stops holding.
- Duplicating an entry in the Inspector shares its conditions and actions with the original in
  Unity 6.6; `ConfigurableInteractable.OnValidate` gives the copy its own objects.
- Renaming or moving a condition or action class breaks saved entries unless the class gets
  `[UnityEngine.Scripting.APIUpdating.MovedFrom]`.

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
