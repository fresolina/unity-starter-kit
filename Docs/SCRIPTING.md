# Scripting guide

What the source code cannot tell you when writing game code against the starter kit: which type
to start from, how to extend it, and the rules that span several types — when things happen, what
breaks a save, which of two ways to use. It is not an API reference. What a member does is in its
doc comment, which the IDE shows; look there for the members this guide names but does not
explain.

Setting things up in the Editor is in the [level designer guide](GUIDE.md); how the kit is built,
in the [plan](PLAN.md).

## Player

Start from `PlayerRigSwitcher.Instance.ActiveRig`, a `PlayerRig`, and talk to nothing more
specific. Code written that way works in every mode and with any VR rig.

- **The active rig changes** when the player switches mode, for example by putting on a headset.
  Anything that cached the old rig's camera or head looks again on the switcher's `RigChanged`.
- **Cutscenes**: turn the rig's `ControlEnabled` off, then put the eyes where they should be with
  `PlaceHead` or `MoveHeadTo`. A VR rig follows only position and heading, as the player's own head
  decides the rest. The sample's `Sleep` is a complete cutscene.
- **How a rig picks what the player interacts with**: it aims (`TryGetAimRay`, the screen centre),
  or it `InteractsByReach` and gives each hand's `TryGetReach`, a point and a radius around which
  the hand's `Interactor` takes the nearest object (VR hands; in third person, in front of the
  body). A rig of a game's own picks one of the two.
- **First or third person**: `FlatPlayerRig.View`, changeable at any time.
- **Pausing input without touching the rig**, as the settings menu does:
  `GameplayInput.Block(owner)` and `Unblock(owner)`, each owner for itself. The cursor is freed
  for the block; a cutscene or anything else where nothing is clicked passes
  `Block(owner, needsCursor: false)`, so the pointer stays locked and hidden.
- **Level geometry built in code**: call `XrTeleportSurfaces.Refresh()` afterwards. VR teleport
  surfaces are collected only as scenes load.
- **VR without a headset**: `PlayerRigSwitcher.Instance.ForceMode(PlayerMode.VR)` runs the VR rig
  anyway, enough to check UI placement.
- **A rig the game names**: `PlayerRigSwitcher.Use(rig)` makes any rig the active one whatever the
  mode, and `Use(null)` goes back to the mode's. See [Vehicles](#vehicles).

### Vehicles

The kit has the player's side of a vehicle; the game has the vehicle. A `VehicleRig` is a
`PlayerRig` whose camera chases a body, and a `VehicleInput` reads the driving controls. The body
is the game's own object, usually a `Rigidbody`, moved by the game's own script, which is the only
thing that connects the two:

```csharp
public class KartMotor : MonoBehaviour {
    [SerializeField] VehicleInput _input;
    Rigidbody _body;

    void Awake() => _body = GetComponent<Rigidbody>();

    void FixedUpdate() {
        float steer = _input.Steer;        // -1 to 1
        float throttle = _input.Throttle;  // 0 to 1
        float brake = _input.Brake;        // 0 to 1
        if (_input.ConsumeUse()) FirePickup();
        if (_input.ConsumeReset()) Respawn();
        // ... forces on _body from steer, throttle and brake
    }
}
```

- **Which body**: the rig's *Body* in the Inspector, or `rig.Follow(kart.transform)` at run time,
  which also puts the camera behind it at once.
- **Buttons in `FixedUpdate`**: `ConsumeUse()` and `ConsumeReset()` keep a press until it is asked
  for, so a tap between two physics steps is not lost. Ask from one place, as asking takes the
  press. `UsePressed` and `ResetPressed` are the same presses as events.
- **Pausing needs no code in the motor.** The input reads neutral, and drops presses, while
  `GameplayInput.IsBlocked` (the menu is open) and while the rig's `ControlEnabled` is off. A
  countdown before the start is `rig.ControlEnabled = false` until "go". A motor that must do more
  when control goes (cut the engine sound) listens to the rig's `ControlEnabledChanged`.
- **Moving the vehicle in one step**, as a respawn does: `rig.Teleport(position, yaw)` moves the
  body through its Rigidbody, at rest, and puts the camera behind it at once. The rig raises
  `Teleported` in between, where the motor forgets what it kept (speed, a drift). A game that
  moves the body itself calls `rig.Snap()` afterwards, or the camera glides the whole way.
- **Cutscenes** work as with any rig: `ControlEnabled` off, then `PlaceHead` or `MoveHeadTo`. The
  camera stays where it was put until control comes back, and glides back behind the body.
- **Into a vehicle and out again**, with a walking Player in the scene: keep the vehicle's rig
  out of the switcher's *Rigs* and inactive, then `PlayerRigSwitcher.Instance.Use(vehicleRig)` to
  get in and `Use(null, carryPlace: true)` to get out, which stands the walking rig where the
  vehicle is, at its origin: `Teleport` it to the vehicle's side from there if the vehicle is
  solid. `ActiveRig` is the vehicle's rig meanwhile and `RigChanged` is raised both times, so
  the HUD, the fader and everything else that follows the active rig follows along. A vehicle
  destroyed with its rig while the player is in it puts the player back on the mode's rig.
- **A player who only drives** needs no `Use`: in the Vehicle Player the vehicle rig is the
  switcher's one rig, chosen in every flat mode.
- **Split screen**: one `VehicleRig` and `VehicleInput` per local player, with no
  `PlayerRigSwitcher` above them. The switcher, and what hangs on its `Instance` (the HUD, the
  fader, the interactor), is for the one player of a single-screen game. A rig without a switcher
  simply runs, and leaves its camera's viewport `rect` to the game.

### Input for one local player

The kit's input components embed their actions, and an embedded action listens to every device:
two gamepads both drive it. Local multiplayer gives each player's component that player's devices:

```csharp
vehicleInput.Devices = new InputDevice[] { gamepad };   // this player's alone
vehicleInput.Devices = null;                            // every device again
```

`VehicleInput` and `DesktopInput` have `Devices`. A component of a game's own does the same with
`InputActionFactory.RestrictToDevices(devices, _move, _jump)` and `LiftDeviceRestriction`. The rules:

- It is done with binding overrides, which is how the Input System restricts an action that is
  not in an action map. So it replaces overrides already on those actions, and lifting it removes
  them all: a game that also rebinds keys with overrides uses its own actions asset instead.
- A binding goes to the first of the devices that has its control. Two gamepads for one player
  therefore count as one, the first.
- `Devices` holds the device objects themselves. One that is disconnected is silent, and is the
  player's again when it reconnects; no other device takes its place, not even one that gets its
  name. When the player gets another device object instead (a phone controller that joins again
  as a new device), set `Devices` again.
- A component of a game's own that calls `RestrictToDevices` calls it again, with the same
  devices, whenever `InputSystem.onDeviceChange` reports a device `Added` or `Removed`: an override
  can only name a device, and names change hands as devices come and go. `VehicleInput` and
  `DesktopInput` do this themselves.
- An action switched to *Use Reference* is the game's asset's and is left alone: restrict the
  asset, or a copy of it per player, with its own `devices`.
- `InteractorInput`, the `SettingsMenu`, the `DialogueRunner` and the UI's own navigation still
  listen to every device.

## Settings

A setting is a typed object registered once; the menu lists it under its category and it is saved
for you:

```csharp
public static class MyGameSettings {
    [NoAutoStaticsCleanup]    // Unity.Scripting.LifecycleManagement
    public static readonly BoolSetting HardcoreMode = SettingsRegistry.Register(
        new BoolSetting("mygame.hardcore", "Hardcore mode", "Gameplay", false) {
            Tooltip = "No hints.",
        });

    // Static fields initialise on first use; register before the menu first opens.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Register() => _ = HardcoreMode;
}
```

- The types: `BoolSetting`, `FloatSetting`, `ChoiceSetting` and `EnumSetting<T>`. Read `.Value`,
  react to `Changed`.
- **Keys are save data.** Prefix them with the game's name; a changed key loses what players set.
  For a fixed list of options prefer `EnumSetting<T>` over `ChoiceSetting`: it is stored by name,
  so reordering the enum keeps players' choices, where a choice is stored by index.
- **A setting's field is kept** between play sessions when domain reload is off, hence the attribute: it is registered
  once, and its initialiser does not run again. The kit's other static state is reset, including its static events and an
  assigned `SaveGame.Storage`, so subscribe and assign again in each session.
- The kit's own settings are in `StarterKitSettings`.
- **Keeping settings elsewhere** (a cloud save, a file): implement `ISettingsStore` and assign
  `SettingsRegistry.Store` early.

## Menu, HUD and skins

Start from `SettingsMenu.AddButton` for game actions in the menu, `PlayerMessages.Show` for a line
of text to the player, and `UiTheme.Current` to skin every panel. `ModeAwareCanvas` is for a game's
own uGUI canvases: a screen overlay on flat screens, a world-space panel in VR.

- **A theme's style sheet comes after the kit's**, so it can restyle any class, not just the colour
  variables: `lsk-menu__card`, `lsk-menu__row`, `lsk-hud__prompt`, `lsk-hud__key`, ... Sizes are
  panel pixels at 1920x1080.
- **Fonts are set in USS** with `-unity-font-definition: url("Fonts/...ttf")`, one on `.lsk-ui` and
  one on the title classes (`lsk-menu__title`, `lsk-hud__name`); a theme's `Font` field overrides
  the text font. Variable fonts are used at their regular weight, with bold and italic synthesised.
- **A message's tag is a style class**, so a new message style is a rule for a new tag:
  `.lsk-hud__message--warning { border-left-color: red; }` for
  `PlayerMessages.Show(text, 3f, "Warning")`.

## Interactions

There are two ways to make something interactive, and both appear on the HUD together:

- **Entries** on a `ConfigurableInteractable`, composed in the Inspector from small typed parts
  (see the level designer guide). For one-off behaviour.
- **`Interaction` components**, a class each. For behaviour that recurs on many objects, such as
  the kit's `Grab`, or that needs real code, such as the sample's `Sleep` cutscene.

Entries are offered first, in list order, then the components; a disabled component is skipped.

**Buttons.** Every interaction has a `Button`, an `InteractionButton`. On `Auto` the interactor
puts it on Interact when the aimed object offers it and on Use when the held item does;
`Interactor.Buttons` holds the result next to `Available`. Override `Button` in a class whose
action always belongs on another button. A game's own controls (on-screen buttons, a radial menu)
should place actions with `InteractorInput.Assign`, the rule the kit's keys follow: no button
takes another button's action.

**Held item on the target.** On flat screens an action that brings the held item and the target
together goes on Interact, ahead of the target's own. Entries work this out from their conditions
and requirements; a class whose action needs both implements `ICombiningInteraction` to be put
there. `Combines` is asked every frame, and should be true only while the action can run, and only
because of the pair.

### Interaction classes

```csharp
public class Grab : Interaction {
    public override string DisplayName => $"Pick up {Interactable.DisplayName}";       // default: class name in words
    public override bool IsAvailable(Interactor who) =>                                 // called every frame; keep it cheap
        who.Grabber != null && !who.Grabber.IsHolding;
    public override void Execute(Interactor who) => who.Grabber.Grab(Interactable);
}
```

A `Grab` subclass also names the Drop action offered while its item is held, by overriding
`DropDisplayName` (for a game in another language, say).

- **Held or in the world** is availability: the interactor asks both the aimed object and the held
  item. `IsHeld(who)` says which role an object is in.
- **One interactor per VR hand.** An interaction runs with the interactor of the hand that acted:
  its `Held` is that hand's item, its `Aimed` what that hand is near. Ask `who.Held` and
  `who.TryGetHeld`, not the grabber, whose `Held` is only the item taken last.
- **Depending on what is held**: `who.TryGetHeld(out Flame flame)` works whether the item
  is in front of the camera or in a VR hand.
- **An item that sticks to things** (the sample's charge on a door) comes loose in `Grab.Taking`,
  raised before the item is taken on a flat screen or in VR: both note the item's parent and
  whether it was kinematic, and put them back when it is let go.
- **Offered before it works**: also implement `IExplainedInteraction.GetMissing`. The HUD then
  shows the action dimmed, and trying it shows what is missing as a message; the `Interactor`
  does not call `Execute` until `GetMissing` returns null.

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
- **Act on `context.Held`, not on the grabber's held item.** A `TouchArea` runs an entry for the
  item that touched it, and with both VR hands full that need not be `Grabber.Held`. Read the item
  from the context, and let go of it with `Grabber.Drop(context.Held)`; the kit's *Drop* and *Use
  up* do.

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

### Keeping parts intact

- Renaming or moving a part class breaks saved data unless the class gets
  `[UnityEngine.Scripting.APIUpdating.MovedFrom]`.
- Duplicating a list element in the Inspector shares its parts with the original in Unity 6.6;
  `OnValidate` gives the copy its own.

## Text and languages

Every text a player reads is written in English and translated through `Localization`.

- **Text in a component**: a `LocalizedText` field where a `string` would be, read through `.Text`
  (the current language) or `.Format(args)` for `{0}` placeholders. The Inspector gives it an id;
  translations are filed under the id, so editing the English keeps them, marked outdated. For a
  taller box mark it `[LongText]`, never `[TextArea]`: Unity's string-only drawer then takes over
  the field and shows an error in place of the text.
- **Text in code**: `Localization.Tr("Volume")` or `Localization.Tr("Pick up {0}", name)`, looked up
  by the English itself. Add the English to a table like any other text. The kit's settings menu,
  HUD key names and `PlayerMessages.Show` already pass what they show through `Tr`, so a setting's
  label, a category and a message are translated by their English with no further code.
- **Refreshing**: `Localization.Changed` is raised when the player picks another language. Text
  read each time it is shown (the HUD's names) needs nothing; text set once into UI must be set
  again.
- **A field that was a `string`** keeps its saved values: name the new `LocalizedText` field as the
  old one, add the old one back as a hidden string with `[FormerlySerializedAs]`, and move it over in
  `ISerializationCallbackReceiver.OnAfterDeserialize` with `LocalizedText.Upgrade`. The kit's own
  fields do this (`Interactable`); then run *Upgrade Texts* so prefab overrides follow.
- **Saving text**: save the `LocalizedText` (it is serializable), not the string it shows, so a save
  loads in the player's language at the time.
- **Fonts for a game's own panels**: `LocalizationFonts.Apply(panelSettings)` gives them the
  current language's fallback fonts, as the kit's panels have.

## Dialogue

Start from `Dialogue.Say(line)` in a coroutine, with a `SpokenLine` field the level designer
fills in:

```csharp
[SerializeField] SpokenLine _greeting;

IEnumerator Arrive() {
    yield return walker.WalkTo(desk);
    yield return Dialogue.Say(_greeting);           // waits until heard, read or skipped
    Dialogue.Bark(_ouch, patientActor);             // does not wait; the next line cuts it off
}
```

- **Who speaks**: the line's `Speaker`, through the enabled `DialogueActor` that has it; a line
  without a speaker is said by the actor passed in. A speaker with no actor speaks flat (2D).
- **Talk animation**: implement `ITalkAnimator` on a component next to the `DialogueActor`.
  `BeginTalking(gesture)` comes with the line's gesture, `EndTalking` when it ends or is cut off.
- **Waiting for a line from an action**: actions are instant, so start the line on the runner,
  `DialogueRunner.Instance.StartCoroutine(Dialogue.Say(line))`, as *Dialogue/Say line* does.
- **Choices from code**: `Dialogue.Choose(options, i => picked = i)`; or build a `Conversation`.
- **A conversation step of the game's own** is a `[Serializable]` class with a `TypePickerMenu`,
  implementing `IDialogueStep.Run(DialogueContext)` as a coroutine. For a step on a component,
  derive from `ComponentStep<T>`, which finds the component on its target as `ComponentAction<T>`
  does:

  ```csharp
  [Serializable, TypePickerMenu("Patient/Lie down")]
  public class LieDown : ComponentStep<Patient> {
      protected override IEnumerator Run(Patient patient, DialogueContext context) => patient.LieDown();
  }
  ```

  `ISummarized` gives a step a one-line summary in the Inspector's list.
- **Another look**: implement `IDialogueView` on a component on the `DialogueRunner`'s object, and
  the runner shows lines and choices through it instead of the kit's view.

## Saving

A `Saveable` on an object's root (see the level designer guide) saves whether the object exists
and is switched on, and runs its list of save parts for the rest. There are two ways to save more:

- **`[Saved]` fields** in a game's own scripts, which the *Saved fields* part saves. The game
  decides what its classes keep.
- **A save part**, which saves something about an object without touching its class. The kit's
  classes do not use `[Saved]`; what can be saved about them is a part, so each game, and each
  object, picks.

### Saved fields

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
turns to its saved angle) and for copying state that lives elsewhere into saved fields before a
save, as `PlayerSaveState` does with the active rig's position.

- **Load order**: loading reloads the level and writes the saved fields after every Awake and
  OnEnable and before any Start, so Start already sees the loaded values and must not reset them.
  `OnAfterLoad` comes after the other components' Start, so nothing set up in Start undoes it.
- **References** to a `GameObject` or component are saved as its object's Saveable, and point at
  the new copy after a load: the sample's `Explosive` keeps the door it is stuck to. Objects
  without a Saveable, and assets, cannot be referenced; save a name or an id of your own for those.
- **Renaming a saved field** loses what saves hold for it, unless the field gets
  `[FormerlySerializedAs("oldName")]`.
- **Game-wide state**, such as quest progress or an inventory, goes in a component like any other,
  on an object with a Saveable (the Player has one):
  `[Saved] List<Stack> _stacks = new();` with `Stack` a `[Serializable]` struct.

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

- **A part about one component** derives from `ComponentSavePart<T>`, so picking the part picks
  the component. The kit's `SaveDescription` is one.
- **Older saves**: a key missing from the record reads as false; leave the object as the scene has
  it.
- **Order**: parts load in list order, after the object itself is switched on and before any Start.
  `Saveable.DefaultParts()` is what a new Saveable gets.
- **A part's class name is save data**, as for interaction parts: renaming or moving one needs
  `[MovedFrom]`.

### Saving and loading from code

Start from `SaveGame.Save(slot)`, `Load(slot)` and `HasSave(slot)`.

- **Loading does not change level.** It reloads the active scene when the save holds state for it.
  A game with several levels calls `Load` from its title screen and then loads the saved level,
  which it can keep in a saved field of its own.
- **Saving keeps what the last save or load held for levels that are not open**, so moving between
  levels forgets nothing. Call `SaveGame.Forget()` when the player starts a new game.
- **Only objects in a scene when it loads are saved.** A Saveable created later logs a warning and
  is left out, as a load could not create it again.
- **Where saves go**: `SaveGame.Storage`, an `ISaveStorage`. Assign another, such as a cloud store,
  before saving or loading.
- `SaveMenuButtons` puts Save and Load in the settings menu; a game with its own save screen calls
  `SaveGame` instead.

## Loading screen of the web page

The kit's web page covers the game until the first scene is loaded. When that scene only loads another, call
`WebLoadingScreen.Hold()` in an `Awake` of it and `WebLoadingScreen.Done()` when there is something to see; `Step` and
`Progress` move the bar meanwhile. Outside a web build the calls do nothing, so they need no `#if`.

## Screen fade

`ScreenFader.Instance` fades the view with the `FadeOut`, `FadeIn` and `FadeTo` coroutines. It
covers both eyes in VR; flat-screen overlay UI stays visible above it.

## Anime shading

`Acurati Starter Kit/Anime` has a global shader keyword, `ANIME_SHADING_OFF`, that makes every
material using it draw with URP Lit's lighting and no outline, to compare the look with the default
one. Switch it with `Shader.SetKeyword(GlobalKeyword.Create("ANIME_SHADING_OFF"), true)`; it
changes no asset, so it works in play mode.

- **The kit never sets it.** A game that wants a switch adds one, an Editor menu item for example.
- **It lasts for the session.** A global keyword is not saved, so a game that keeps the choice sets
  it again when it starts.

## Box rooms from code

Editor scripts (or an AI driving the Editor) make rooms with `RoomGenerator.Generate` (`Acurati.StarterKit.Editor`),
which the Room Generator window calls: a list of `RoomGenerator.Room` (`Opening.Door` and `Opening.Window` for their
openings), a parent, and a folder to save the meshes in, or none.

- **Generate neighbours together:** walls back to back are joined, and openings cut through both, only between rooms of
  one call.
- **It checks first:** an opening that does not fit its wall, or overlaps another, throws `InvalidOperationException`
  before anything changes; otherwise rooms of the same name under the parent are replaced, in one undo step.

## Texel Linked GI

`com.acurati.texel-linked-realtime-gi` reads the scene every frame, so game code mostly changes what it always would: a light's position, colour, intensity or
`enabled`, the sky's ambient probe. The bounce follows by itself over the next frames. Two things it cannot see:

- **A door's swing:** set `TexelLinkedGiOpening.Open` every frame while the door moves, 0 shut to 1 open. The leaf's renderers, listed on the opening, are
  followed by themselves. The demo's `DoorOpening` is an example. Leave the opening enabled: disabled or destroyed, it counts as open.
- **A glow that changes:** the bounce reads a material's emission as baked. Set `TexelLinkedGiEmission.Scale` together with the material's own emission, from the
  script that makes it flicker.

Rules that span it:

- **New lights and objects** are looked for every 30 updates, so one spawned in play joins the bounce up to half a second late. To switch a light at once, keep it in the
  scene and set `enabled`, or its object active or not.
- **Nothing static may move in play.** The bake holds where it stood. What moves should not be marked Contribute Global Illumination.
- **Reflection probes** the volume renders follow the light, not objects: after moving or repainting something large, call `TexelLinkedGiVolume.RecaptureReflectionProbes()`.
- **One volume at a time.** Unloading its scene or disabling it frees what it holds, and enabling it starts dark and bounces the light in over some frames.
- **A shader of your own** reads the light with `ShaderLibrary/TexelLinkedGiLit.hlsl`, included as `TexelLinkedGiLit.shader` does. Any other shader gets URP's ambient light, the
  sky's, also in a dark room.

## Networking

The kit's network client is C#, speaking the protocol of `server/PROTOCOL.md` to the Rust game
server in `server/`. The only native code on a client is the game's **world**: its simulation, the
same code the server runs, so the client steps it bit for bit as the server does. C# never steps
physics and never reads a world's bytes; it carries them.

Which type to start from:

- **`NetworkClient`** (a component): the demo's arena on a one-world server, input in and bodies
  out. Start here for the demo, or as the example to copy.
- **`RaceClient`**: one race connection to any game's world (handshake, inputs, state transfer,
  prediction and rollback, clock steering, view poses). `NetworkClient` is a thin component around
  one.
- **`RoomConnection`**: a room server's lobby (`LobbyClient`) and its races on one socket; it
  makes a `RaceClient` whenever the room says this player races, and ends it after.
- **`ServerFinder`**: finds servers on the local network and at known addresses (LAN broadcast on
  desktop, one WebTransport session per known host in a browser).

Rules that span the types:

- **A game brings its world as a library.** Export the world from the game's Rust crate with
  `lsk_net::export_world_abi!`, and what the game draws of it as a table of functions of its own. In C#
  write a class like `LskWorldApi`, which finds the two tables: `NativeWorldApi` calls the world's for any
  game, and everything else is the kit's. Leave the scripting define `STARTERKIT_DEMO_WORLD` out then: two
  such libraries do not link into one web player. A world library is checked when a `RaceClient` is made, its
  interface version first (`NativeWorld.CheckAbi`, before any other call), then a world's info
  (`NativeWorld.CheckCompatible`): a stale library throws, naming what does not match. Game data that the
  library refuses throws too, with the library's own reason.
- **A mistake in the Rust code is a `NativeWorldException`**, with its file and line, thrown by the call it
  happened in. The world may be half way through a tick then, so never step or draw it again: end that
  race. `RaceClient` does so by itself (it logs the mistake, leaves the server and keeps it in `Fault`).
  After a function of the game's own call `NativeWorldApi.ThrowIfFailed`, and where it read a
  `RaceClient`'s world pass what that throws to `RaceClient.Fail`. A game that steps a world itself
  catches the exception where it does. Two mistakes still end the program: a stack that is too deep on
  the desktop, and memory that has run out.
- **Order within a frame**: receive, the lobby's update, the race's update, send (`NetworkLink`
  does the receiving and sending; `RoomConnection.Update` does all four). Pass unscaled time: the
  server's clock does not slow down with the game's. `NetworkClient` runs at execution order -50;
  set its input before that (`NetworkPlayerInput` runs at -60) or it applies a frame late, and read
  `Bodies` in `LateUpdate`.
- **Inputs are bytes.** `RaceClient.SetInput` takes the world's input as it encodes it
  (`WorldInfo.InputSize` bytes; the demo's is `DemoInput`). Keep the encoding in the game's Rust
  (an `encode` function in its plugin) so rounding is the server's.
- **Read worlds each frame, never keep their handles.** `RaceClient.PredictedWorld` is what is
  drawn; pass it to the game's read-out functions every frame. A `RoomConnection` disposes a race
  client right after `RaceEnded`, and a disposed client's worlds are `IntPtr.Zero`, which every
  world function treats as nothing. The lobby's `Room` and `List` (and the `RoomView` a
  `RaceDataProvider` is given) are reused objects too, valid until the next `Receive` or `Update`:
  copy one with `CopyFrom` to keep it.
- **Draw with the view poses.** `RaceClient.GetViewPose` interpolates between ticks and blends a
  correction out; `ViewFraction` is the same interpolation for whatever else a game draws. Poses
  are in Unity's coordinates (the world's `pose` converter in Rust).
- **Bodies are indexed by id, and the list never changes length.** The first sixteen are the
  player slots, used or not; the player in slot s is body s. `NetworkClient.LocalBodyId` is the
  local player's index, -1 while not connected.
- **Nothing here is a Unity physics object.** A networked body has no `Rigidbody` or collider, so
  raycasts, triggers and the kit's `Interactor` do not see it. Game logic that depends on the
  simulation belongs in the simulation (Rust), where the server runs it too.
- **Do not move what `NetworkWorldView` creates.** It sets each body's root every frame. Attach
  effects to the root (`NetworkWorldView.LocalPlayer` is the local player's) or swap the `Model`
  through the view's prefab fields.
- **Numbers for a readout.** `RaceClient.Stats` (round trip, lead, time scale, corrections,
  replays and their timings, snapshots, loading), `NetworkLink.Traffic` (bytes and datagrams of
  the one socket, lobby and race together, without IP or UDP headers). The server's own report
  (`TryGetServerInfo`) comes only while `WantsServerInfo` is on: switch it on while a display is
  visible and off after, as `NetworkDebugHud` does through `NetworkClient.DebugInfo`.
- **States for flow.** `NetworkState`: connecting, connected, and the ways it ends:
  `Disconnected`, `ServerFull`, `VersionMismatch`, `NotInvited` (a room's race this player is not
  in). `Connect` may be called again from any state (`RoomConnection.RejoinRace` does, with a new
  nonce).
- **No allocation per frame.** The clients allocate nothing in steady state, corrections and
  replays included; keep game read-outs the same way (buffers made once).
- **Another transport** implements `INetworkTransport`: unreliable, unordered datagrams, polled
  from the main thread (wrap one to add delay or loss in tests). `NetworkTransports.Open` picks UDP
  or WebTransport by platform.
- **Changing the protocol** means changing `server/PROTOCOL.md`, the Rust and the C# together: the
  golden vectors (`Tests/Editor/ProtocolVectors.txt`) and the differential tests fail until they
  agree. A new platform needs the game's world library built for it.

### Changing the Rust code with the Editor open

Changed Rust code is in the next play session, as changed C# is. A game registers its library for that, with the cargo package
that makes it and the record in that package's folder (`server/README.md`, "Libraries that are out of date"):

```csharp
[InitializeOnLoad]
static class GameWorldLibrary {
    static GameWorldLibrary() => new WorldLibraryBuild("game_net", "game-net", "Server/plugin/libraries.txt").Register();
}
```

- **What Play does.** While the code and the library are the ones in the record, the committed library is used. Otherwise Play has cargo
  build the code first, without a release's optimising: seconds after a change, minutes the first time, with a progress bar that can
  cancel it. The same code is built once. What is saved while cargo works may have to wait for the next Play.
- **Code that does not compile** keeps the Editor in edit mode, with the compiler's errors in the Console, and so does anything else that
  goes wrong. In batch mode an Editor with `-runTests` or `-executeMethod` ends with exit code 1, as it would wait for play mode for ever.
- **Without Rust on the computer**, or when the record is missing or unusable, a warning says so and the committed library is used.
  Virtual players of Multiplayer Play Mode have no record in their folder, so they always use the committed library.
- **Nobody else has the change yet**, until the game's build script makes new libraries with their record, which are committed with the
  code. The Editor may stay open for that. A build of the game stops until then, as its players would have the old rules, and at any
  library that is not the recorded one. It cannot tell whether a starter kit in a folder has changed.
- **Editor tests** run on the library that the last Play left. To have them test the code as it is, call `Prepare(out _)` before them,
  in a `[SetUpFixture]`.
- **The Editor uses a copy of the library** (`EditorLibrary`), or the file could not be built again. So compile no `[DllImport]`
  of it in the Editor: ask `EditorLibrary.Find` for its functions, each time rather than once, as `LskWorldApi` does. A play session
  keeps the library it began with. Outside play mode a new one counts from the next update of the Editor on: whoever holds a world for
  longer keeps with it the `NativeWorldApi` that made it and the address of the game's own table.
- **A server of the same code**: `Prepare(out string built, "game-server")` builds programs too and says where they are. The last server
  must have ended by then, or cargo cannot replace it. Call it on the way into play mode (`PlayModeStateChange.ExitingEditMode`), from
  a handler added before `Register`, so that cargo runs once. Let no exception out of that handler: Unity asks nobody after it then, and
  Play starts with the old library. What it has to say it tells with `WorldLibraryBuild.LogOnPlay`, as the Console's Clear on Play wipes
  anything else.
- **A number of its own**, eight hexadecimal digits made of the code's hash and the starter kit's commit, is in the environment variable
  `LSK_TRIAL` during the build. (With a starter kit in a folder it stays the same when the kit changes.) A game that mixes
  `option_env!("LSK_TRIAL")` into its world's fingerprint has servers with other rules, such as those of the last release,
  turn the changed world away.

### Levels that the server reads

A level that the server reads is exported from its scene and committed, and that is as easily forgotten as a library. So a record of what it was
made from goes beside it as well (`server/README.md`, "Libraries that are out of date"). The game's exporter says what it reads to a
`SourceFiles`, and `SourceRecord` makes the record of that:

```csharp
var files = new SourceFiles();
files.AddFile(scene.path);
files.AddFile("Assets/Game/Editor/LevelExporter.cs");
foreach (GameObject root in scene.GetRootGameObjects()) files.AddParts(root);
foreach (Tile tile in FindTiles(scene)) {
    files.AddPart(tile.Collider);
    var ground = files.Follow<GroundType>(new SerializedObject(tile).FindProperty("_ground"));
    // ... writes both into the level
}
if (files.Lost.Count > 0 || files.FindUnsaved().Any()) return; // and says in the Console what is in the way
File.WriteAllText("Assets/Levels/One.json", level);
File.WriteAllText("Assets/Levels/One.txt", SourceRecord.Make("What One.json was exported from.", files.Paths.Prepend("Assets/Levels/One.json")));
```

- **Who looks at it.** `SourceRecord.Check` tells what is no longer as the record says: call it in an `IPreprocessBuildWithReport`, so that no
  build of the game has an old level. `changed_files` of `lsk-record` does the same in `cargo test`, on every pull request and without Unity.
- **Export nothing while something is in `Lost`.** To Unity a thing whose file is gone was never there: a wall without its prefab is no wall, and a
  field is null as if it had been left empty. The level would come out wrong, with a new record that no longer names the file. `AddParts` finds
  lost prefabs and scripts, and `Follow` lost references, so read every reference that counts with it.
- **What else decides about a level** is for the exporter to add: the project settings it reads, such as layers and gravity, and the code that works
  something out for it. Leave out code that mostly changes for other reasons, and hold every level against a new export in an Editor test.
