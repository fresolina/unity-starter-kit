# Scripting guide

How game code uses and extends the starter kit, organised by domain. Setting things up in the
Editor is in the [level designer guide](GUIDE.md); why the kit is built the way it is, in the
[plan](PLAN.md).

## Player

Talk to `PlayerRigSwitcher.Instance.ActiveRig`, a `PlayerRig`, and to nothing more specific. Code
written that way works in every mode and with any VR rig.

- `Teleport(feet, yaw)` stands the player somewhere.
- `ControlEnabled = false` freezes player input for a cutscene. `PlaceHead(pose)` and
  `MoveHeadTo(target, seconds)` then put the eyes anywhere: a flat rig follows the full pose, a VR
  rig only position and heading. Turning control back on stands a flat body under the head.
- `Head`, `Camera`, `HoldAnchor`, `FeetPosition`, `Mode`, and `TryGetAimRay` (the eyes on a flat
  screen, the pointing hand in VR).

The switcher's `RigChanged` event fires when the player moves to the other rig, for example when a
headset is put on; anything that cached the old rig's camera or head should look again then.

In VR, `Teleport`, `PlaceHead` and `MoveHeadTo` move the XR Origin directly rather than through
the locomotion providers, so cutscenes land exactly. The sample's `Sleep` is a complete cutscene.

`GameplayInput.Block(owner)` / `Unblock(owner)` pauses player input without touching the rig; the
settings menu uses it.

**Debugging VR without a headset**: `PlayerRigSwitcher.Instance.ForceMode(PlayerMode.VR)` runs the
VR rig anyway, with the camera at the floor offset's 1.6 m. Enough to check UI placement.

**Teleport surfaces built at run time**: `XrTeleportSurfaces` collects the static colliders of each
scene as it loads. After building level geometry in code, call its `Refresh()`.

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

- Types: `BoolSetting`, `FloatSetting` (min, max, step, a .NET format such as `"0%"`),
  `ChoiceSetting` (options from a delegate, stored by index), `EnumSetting<T>` (stored by name, so
  reordering the enum keeps players' choices).
- Read with `.Value` (or implicitly); react with `Changed`.
- `IsVisible` hides a setting from the menu when it does not apply, for example outside VR. It
  keeps its value and still applies.
- `OptionAvailable` on a `ChoiceSetting` or `EnumSetting` limits the dropdown to the options the
  device can use now (the current value is always listed). The control mode uses it so a player
  cannot switch to a mode they then cannot leave.
- Prefix keys with the game's name. A changed key loses players' saved values.
- Values are written at once and flushed to disk on menu close, focus loss and quit
  (`SettingsRegistry.Save()`).

The built-in settings are in `StarterKitSettings`. Quality, resolution scale, fullscreen, v-sync
and volume are applied there whenever they change; the rest are read by the components that use
them. Resolution scale writes to the active URP asset; in the Editor the original value is put
back when play mode ends.

To keep settings somewhere else (a cloud save, a file), implement `ISettingsStore` and assign
`SettingsRegistry.Store` early; every registered setting reloads from it.

## Menu, HUD and skins

- `SettingsMenu.AddButton("Restart", action)` adds a game button to the menu's footer.
- `PlayerMessages.Show(text, seconds, tag)` from anywhere shows a message card. Showing the same
  text again keeps its card up longer instead of stacking a copy. The tag becomes a style class:
  `"Thinking"` adds `lsk-hud__message--thinking`. A new message style is a class for a new tag:
  `.lsk-hud__message--warning { border-left-color: red; }` for
  `PlayerMessages.Show(text, 3f, "Warning")`.
- `UiTheme.Current = theme` skins every panel that has no theme of its own, at any time.
- `Recenter()` on the HUD or the menu brings its VR panel back in front of the player.

A theme's style sheet is added after the kit's, so it can restyle any class, not just the colour
variables: `lsk-menu__card`, `lsk-menu__row`, `lsk-hud__prompt`, `lsk-hud__key`, ... Sizes are
panel pixels at 1920x1080. Fonts are set in USS with
`-unity-font-definition: url("Fonts/...ttf")`, one on `.lsk-ui` and one on the title classes
(`lsk-menu__title`, `lsk-hud__name`); a theme's `Font` field overrides the text font. Variable fonts
are used at their regular weight, with bold and italic synthesised.

The HUD's and menu's panel settings are made in code (the HUD at sorting order 10, the menu at 100
above it); a `PanelSettings` asset assigned on the `UIDocument` is copied and used instead.

`ModeAwareCanvas` is for a game's own uGUI canvases: a screen overlay on flat screens, a
world-space panel in VR that is fixed or follows the head, drawn over walls.

## Interactions

There are two ways to make something interactive, and both appear on the HUD together:

- **Entries** on a `ConfigurableInteractable`, composed in the Inspector from small typed parts
  (see the level designer guide). For one-off behaviour.
- **`Interaction` components**, a class each. For behaviour that recurs on many objects, such as
  the kit's `Grab`, or that needs real code, such as the sample's `Sleep` cutscene.

Entries are offered first, in list order, then the components; a disabled component is skipped.

### Interaction classes

```csharp
public class Grab : Interaction {
    public override string DisplayName => $"Pick up {Interactable.DisplayName}";       // default: class name in words
    public override bool IsAvailable(Interactor who) =>                                 // called every frame; keep it cheap
        who.Grabber != null && !who.Grabber.IsHolding;
    public override void Execute(Interactor who) => who.Grabber.Grab(Interactable);
}
```

- **Held or in the world** is availability: the interactor asks both the aimed object and the held
  item. `IsHeld(who)` says which role an object is in.
- **Depending on what is held**: `who.Grabber.TryGetHeld(out Flame flame)` works whether the item
  is in front of the camera or in a VR hand.
- **Offered before it works**: also implement `IExplainedInteraction.GetMissing`, returning what
  the player still needs (or null). The HUD then shows the action dimmed, and trying it shows that
  text as a message.

### Interaction parts

The object's behaviour lives in a plain component (the sample's `Door`: `SetOpen`, `IsOpen`,
`IsMoving`). Parts adapt it for entries in a line or two each, on top of `ComponentCondition<T>`
and `ComponentAction<T>`, in a file next to it (`DoorParts.cs`):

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

The `InteractionPart` path is where the part appears in the Inspector's picker. No UnityEvents, no
member names as text, no reflection.

- **Naming**: a part's name says what it does; its Target field says what it acts on. A word like
  "held" in a name refers to the *other* object involved, which the Target cannot express: *Place
  held* places the held charge on its target, *Held key fits* checks its target lock against the
  held key.
- **A missing component fails the check**, and *Expected off* inverts it. So "no lit flame in
  hand" also holds with empty hands, but "the aimed thing is not broken" would also hold for a bare
  wall. Write such checks in the positive (`DestructibleIsIntact`) when the target may lack the
  component.
- **Actions stay instant.** Anything that takes time (a fuse, a door swinging) lives on the
  component.
- **Context**: `InteractionContext` carries `Self`, `Held`, `Aimed` and `Actor`, and the player's
  `Interactor` only when the player acts. `Interact(index, actor)` on a `ConfigurableInteractable`
  runs an entry for an NPC.

### Setting up entries from code

Editor scripts (or an AI driving the Editor) set entries up the way the Inspector reads:

```csharp
stove.AddEntry(new InteractionEntry("Light stove")
    .When(new IsActive(fire, expected: false))
    .Requires(new FlameIsLit { Target = InteractionTarget.HeldItem }, "I need something burning to light it with.")
    .Do(new SetActive(ActiveChange.Enable, fire)));
```

Prefer this over editing scene or prefab YAML: `[SerializeReference]` objects are stored as `rid`
cross-references that are easy to break by hand.

### Keeping saved parts intact

- Renaming or moving a part class breaks saved data unless the class gets
  `[UnityEngine.Scripting.APIUpdating.MovedFrom]`.
- Duplicating a list element in the Inspector shares its parts with the original in Unity 6.6;
  `OnValidate` gives the copy its own.

## Screen fade and scene loading

`ScreenFader.Instance` fades the view with the `FadeOut`, `FadeIn` and `FadeTo` coroutines, on
unscaled time. It draws a quad in front of the active camera, so it covers both eyes in VR without
a renderer feature; flat-screen overlay UI stays visible above it.
