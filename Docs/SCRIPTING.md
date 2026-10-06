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
[Serializable, TypePickerMenu("Door/Is open")]
public class DoorIsOpen : ComponentCondition<Door> {
    protected override bool Check(Door door, in InteractionContext context) => door.IsOpen;
}

[Serializable, TypePickerMenu("Door/Set open")]
public class SetDoorOpen : ComponentAction<Door> {
    [SerializeField] bool _open = true;
    public bool Open { get => _open; set => _open = value; }
    protected override void Apply(Door door, in InteractionContext context) => door.SetOpen(_open);
}
```

The `TypePickerMenu` path is where the part appears in the Inspector's picker. No UnityEvents, no
member names as text, no reflection.

The picker works on any `[SerializeReference, TypePicker]` field or list in a game's own code: it
lists every `[Serializable]` class with a parameterless constructor that fits the field's type, by
its `TypePickerMenu` path (or its class name without one). A list labels each element with the last
part of the path, "Is open"; `[TypePicker(FullNames = true)]` shows the whole path,
"Door/Is open", for a list whose elements each act on a different component, like a Saveable's
parts.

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

## Saving

A `Saveable` on an object's root (see the level designer guide) saves whether the object exists
and is switched on, and runs its list of save parts for the rest. There are two ways to save more:
mark fields in a game's own scripts with `[Saved]`, which the *Saved fields* part saves, or write a
save part, which saves something about an object without touching its class.

### Saved fields

A component under a Saveable adds its own state by marking the fields that hold it, private or
public, with `[Saved]`:

```csharp
public class Lock : MonoBehaviour {
    [SerializeField, Saved] bool _locked = true;              // a field
}

public class Door : MonoBehaviour, ISaveCallbacks {
    [field: Saved] public bool IsOpen { get; private set; }  // an auto-property's backing field

    void ISaveCallbacks.OnBeforeSave() { }
    void ISaveCallbacks.OnAfterLoad() => SetOpenImmediately(IsOpen);
}
```

A field is all most components need. `ISaveCallbacks` is for acting on loaded values (the door
turns to its saved angle; the sample's `Destructible` shows the matching model) and, in
`OnBeforeSave`, for copying state that lives elsewhere into saved fields, as `PlayerSaveState` does
with the active rig's position.

- **What can be saved**: numbers, bools, strings, enums (by name, so reordering members keeps
  saves working), Unity's structs (`Vector3`, `Quaternion`, `Color`, ...), `[Serializable]` classes
  and structs, and arrays and lists of those. Strings, arrays and lists saved as null come back
  empty, as Unity serializes them. Anything else is reported once and skipped.
- **References**: a `GameObject` or component field is saved as the scene and id of its object's
  Saveable, and points at the new copy after a load: the sample's `Explosive` keeps the door it is
  stuck to, `PlayerSaveState` the held item. Objects without a Saveable, and assets, cannot be
  referenced; save a name or an id of your own for those.
- **Renaming a saved field** loses what saves hold for it, unless the field gets
  `[FormerlySerializedAs("oldName")]`, as for the Inspector.
- **Load order**: loading reloads the level and writes the saved fields after every Awake and
  OnEnable and before any Start, so Start already sees the loaded values (and must not reset them).
  `OnAfterLoad` comes when the Saveable starts, after the other components' Start, so nothing set up
  in Start undoes it. A component on a child that is switched off when the level loads gets its
  fields but no `OnAfterLoad`; it applies them in OnEnable.

`[Saved]` is for a game's own classes, where the game decides what they keep. The kit's classes do
not use it; what can be saved about them is a part, so each game, and each object, picks.

Game-wide state, such as quest progress, goes in a component like any other, on an object with a
Saveable; an inventory too:

```csharp
public class Inventory : MonoBehaviour {
    [Serializable]
    public struct Stack {
        public string item;
        public int count;
    }

    [Saved] List<Stack> _stacks = new();   // on the Player, which has a Saveable
}
```

### Save parts

A part saves one thing about the Saveable's object into a `SaveRecord` of values by key, and puts it
back. It is a small `[Serializable]` class, picked in the Saveable's *Parts* list like an
interaction part, and its serialized fields are its settings:

```csharp
[Serializable, TypePickerMenu("Animator/Speed")]
public class SaveAnimatorSpeed : ISavePart {
    public void Save(Saveable owner, SaveRecord record) =>
        record.Write("speed", owner.GetComponent<Animator>().speed);

    public void Load(Saveable owner, SaveRecord record) {
        if (record.TryRead("speed", out float speed)) owner.GetComponent<Animator>().speed = speed;
    }
}
```

- For a part about one component, derive from `ComponentSavePart<T>` and implement
  `SaveComponent` and `LoadComponent`; the part works on the `T` on the Saveable's object, so
  picking the part picks the component. `SaveDescription` is one.
- `SaveRecord.Write` and `TryRead` take what a saved field can hold. A key missing from an older
  save reads as false: leave the object as the scene has it.
- The kit's parts: `SaveChildrenActive` (optionally `Only` some children), `SavePosition` (`Local`,
  `Velocity`), `SaveFields`, `SaveDescription` and `SaveDisplayName` (each a `ComponentSavePart<Interactable>`). `Saveable.DefaultParts()` is what a new Saveable
  gets: children active, position, saved fields. Parts load in list order, after the object itself
  is switched on and before any Start.
- Setting up from code: `saveable.Parts.Clear(); saveable.Parts.Add(new SaveFields());`, as the
  Player gets from **GameObject > Lotec Starter Kit > Player**.
- A part's class name is part of the save data: renaming or moving one loses what saves hold for
  it, and the class needs `[MovedFrom]` to keep the Inspector's data, as for interaction parts.

### Saving and loading from code


- `SaveGame.Save(slot)`, `SaveGame.Load(slot)`, `HasSave(slot)` and `Delete(slot)`; the slot
  defaults to `"save"`. Save and Load return false when nothing could be done, and log why.
- `Load` reloads the active scene when the save holds state for it; other open scenes with saved
  state (a bootstrap scene) get it where they are, and a saved level that is not open gets its
  state when it loads. It does not change level: a game with several levels calls `Load` from its
  title screen and then loads the saved level, which it can keep in a saved field of its own.
- Events: `Saved` and `Loaded` with the slot, and `Loading` before a load reloads anything. The
  player lets go of what they hold on `Loading`. `IsLoading` is true until `Loaded`, and `Save`
  refuses until then.
- Saving keeps what the last save or load held for levels that are not open, so moving between
  levels forgets nothing that was saved. Call `SaveGame.Forget()` when the player starts a new
  game.
- `SaveGame.Find(sceneName, id)` returns a Saveable in an open scene by the id it is saved under,
  its `Id`.
- Only objects that are in a scene when it loads are saved. A Saveable created later logs a
  warning and is left out, as a load could not create it again.

**Where saves go**: `SaveGame.Storage`, an `ISaveStorage` (`Exists`, `Read`, `Write`, `Delete`). By
default `FileSaveStorage`, a JSON file per slot in `Application.persistentDataPath/Saves`, written
to a temporary file first; in WebGL builds `PlayerPrefsSaveStorage`, which the browser keeps.
`MemorySaveStorage` is for tests. Assign another, such as a cloud store, before saving or loading.

`SaveMenuButtons` puts Save and Load in the settings menu through `SettingsMenu.AddButton`; a game
with its own save screen calls `SaveGame` instead.

## Screen fade and scene loading

`ScreenFader.Instance` fades the view with the `FadeOut`, `FadeIn` and `FadeTo` coroutines, on
unscaled time. It draws a quad in front of the active camera, so it covers both eyes in VR without
a renderer feature; flat-screen overlay UI stays visible above it.
