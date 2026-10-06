# Saving the game

Saves what has changed in a level — a lit candle, an open or broken door, a used-up key, where the
crates and the player are, what the player holds — and puts it back the next time the game runs.
Asked for on 2026-10-06, with Save and Load buttons in the settings menu of the sample scene.

## What a developer does

From no code to a little:

1. **Add a Saveable** to the root of anything whose state should survive. On its own it saves:
   - whether the object still exists (a used-up key stays gone);
   - whether it is switched on, and which of its children are (a lamp's light, a stove's fire, a
     candle's flame);
   - where it is (a crate pushed aside, a candle put down elsewhere);
   - the saved fields of the components on it and its children.
2. **Mark the fields** a component's state lives in with `[Saved]`: `[Saved] bool _locked;`, or
   `[field: Saved] public bool IsOpen { get; private set; }` for an auto-property.
3. **Apply them** in `ISaveCallbacks.OnAfterLoad` when the object has to act on a loaded value (a
   door turns to its saved angle). `OnBeforeSave` is the other half, for state that is not kept in
   a field.

`SaveGame.Save()` and `SaveGame.Load()` do the rest; the **Save Menu Buttons** component puts them in
the settings menu.

## Pieces

| Type | Role |
| --- | --- |
| `Saveable` | Component on an object's root. Its id is its path in the scene (`Level/Room/Lamp`) unless an *Id* is typed in. *Save Position* and *Save Children Active* (both on by default) choose what besides fields is saved. Unticked (disabled), the object is left out. |
| `SavedAttribute` | `[Saved]` on a field of any component on a Saveable's object or its children (down to the next Saveable). `[FormerlySerializedAs]` on a saved field keeps old saves working after a rename. |
| `ISaveCallbacks` | `OnBeforeSave()` before the fields are read, `OnAfterLoad()` after they are written. |
| `SaveGame` | Static API: `Save(slot)`, `Load(slot)`, `HasSave(slot)`, `Delete(slot)`, `Forget()`, `IsLoading`, `Storage`, `Find(scene, id)`; events `Saved`, `Loading`, `Loaded`. The slot defaults to `"save"`. |
| `ISaveStorage` | Where saves go: `FileSaveStorage` (default), `PlayerPrefsSaveStorage` (default in WebGL builds), `MemorySaveStorage` (tests). |
| `PlayerSaveState` | On the Player, next to its Saveable: where the player stands, which way they face, and what they hold. |
| `SaveMenuButtons` | On the Settings Menu: Save and Load buttons, and a message for each outcome. |

## Decisions

- **An attribute and two callbacks, not a serializer per component.** Marking a field is the least
  code there can be, and most components need nothing more; the callback is there for the ones
  that must act on a value. The fields are found by reflection once per type, and read and
  written only while saving and loading. The request allowed an attribute; the interaction parts'
  "no reflection" rule is about Inspector data, which is untouched here.
- **Children's on/off state comes free.** Most props in the kit show their state by switching a
  child on or off (*Set active* entries, `Flame`), so the Saveable records the active flag of every
  object below it. A flame needs no code at all to be saved. The Player turns it off: its rig
  switcher decides which rig is on.
- **Ids are hierarchy paths by default.** No setup and readable save files. Renaming or moving an
  object loses its saved state, which a typed *Id* avoids. Siblings with the same name are numbered
  in hierarchy order (`Crate#2`); a typed id used twice in a scene is reported and numbered the
  same way, so both objects still save.
- **Only what was in a scene when it loaded is saved.** The scene's Saveables are listed when it
  loads (inactive ones included), with their ids, before anything moves; an object destroyed since
  is saved as destroyed. Objects created at run time are reported and not saved.
- **Loading reloads the level, then applies the save before anything starts.** A fresh level
  means nothing from before the load leaks in (a burning fuse, an object destroyed after the save
  was made), and destroyed objects come back without a prefab to rebuild them from. The active
  scene is reloaded (alone, or unloaded and loaded again next to a bootstrap scene, then made
  active again); other open scenes with saved state get it applied where they are; saved scenes
  that are not open get theirs when they load.
- **The save is applied in `sceneLoaded`**, after every Awake and OnEnable and before any Start:
  activity, children, position and fields are set before the first frame is drawn, and Start sees
  the loaded values. `OnAfterLoad` waits for the Saveable's own Start, which runs after the default
  execution order, so nothing a component sets up in Start undoes it, and an object that loads
  switched off gets its callback when it first switches on.
- **Values are what Unity serializes**: numbers (invariant culture, with every bit kept), bools,
  strings, enums (by name), Unity's structs (`Vector3`, `Quaternion`, `Color`, ...),
  `[Serializable]` classes and structs, arrays and lists of those. A reference to a `GameObject` or component is saved as the scene and id of its
  object's Saveable (the held item, the door a charge sticks to); one without a Saveable is
  reported and saved as empty. Anything else is reported once and skipped.
- **One JSON document per slot.** `{version, savedAt, activeScene, scenes: [{name, objects}]}`,
  each object `{id, destroyed, active, hasPose, position, rotation, children: [{path, active}],
  components: [{path, type, index, fields: [{name, value, items}]}]}`, written with `JsonUtility`.
  Saving keeps the sections of scenes that are not open, so a game with several levels does not
  forget one by saving in another; `Forget()` drops them when the player starts a new game.
- **Saves are files**, in `Application.persistentDataPath/Saves/<slot>.json`, written to a
  temporary file first so a crash cannot leave half a save. In WebGL builds they go in PlayerPrefs
  instead (`starterkit.save.<slot>`), which the browser keeps in IndexedDB. Settings stay in their own store: loading a game
  never changes the player's settings.
- **The player** is a Saveable (neither position nor children) with a `PlayerSaveState`: the feet
  and heading of the active rig, restored with `PlayerRig.Teleport` once a rig is active (it may
  still be waiting for a headset), and the held item, put back in the hand with `Grabber.Grab` on
  flat screens. In VR the item is left where the hand held it, and falls. Before loading, the
  player lets go of what they hold, so an item held by a player in another scene goes back to its
  own.
- **The menu buttons** are a component that calls `SettingsMenu.AddButton`, so the settings menu
  knows nothing of saving. Save shows "Game saved."; Load shows "Game loaded." from the reloaded
  scene's menu, or says there is no save yet.

## In the sample

- `Saveable` on the `Door` prefab (and so on the room door, the cupboard and the cellar door, through
  the variant chain), the `Candle`, `Key` and `Explosives` prefabs, and in the scene on the lamp,
  the stove, the fireplace and the three crates.
- The `Player` prefab: a Saveable (no position, no children) with a `PlayerSaveState` on the root,
  `SaveMenuButtons` on the Settings Menu.
- `Door`: `[field: Saved] IsOpen`; `OnAfterLoad` puts it there without swinging, through
  `SetOpenImmediately`, which was waiting for this.
- `Lock`: `[Saved] _locked`. `Destructible`: `[field: Saved] IsBroken`, and `OnAfterLoad` shows the
  intact or the broken model.
- `Explosive`: its armed state and target are saved, and a charge saved with its fuse burning is
  stuck back on and lit again.
- `Flame` is unchanged: the flame object is a child of the candle and of the fireplace. The lamp's
  light and the stove's fire are children too.
- The kit's `Interactable` saves its description, so the fireplace stays "Warm.".

## Tests

`SaveGameTests` (EditMode) captures and restores objects built in the test, through the per-scene
list `SaveGame` keeps: ids (paths, numbering, typed ids, fixed when the scene is listed), children
switched on and off, position and the options that leave them out, an object switched off, nested
Saveables, a destroyed object, a disabled Saveable, a component's saved field (`Interactable`'s
description), and a round trip through JSON. Field discovery (auto-properties, base classes,
`[FormerlySerializedAs]`), every supported kind of value, enums by name, unsupported types,
references, file storage, and loading an empty or unreadable slot are tested on their own. A test
assembly cannot add its own components, so `OnAfterLoad` is checked in the sample, as is reloading
scenes, which needs play mode.

## Limits of the first version

- Objects created at run time are not saved.
- Load does not change level: it reloads the open one. A save made in another level is applied
  when the game loads that level, and a level left without saving forgets what happened there.
- References only to objects that have a Saveable.
- One slot in the menu; the API takes any slot name.

## Next steps

1. Play it through in the Editor and in a WebGL build: lamp, stove, fireplace, candle in hand,
   doors, the key used, the cellar door blown, the player's place, then quit, start and load.
2. Objects created at run time: a prefab id on the Saveable, so a save can recreate them.
3. Level changes on load, together with `AdditiveSceneLoader`, and remembering a level's state when
   the player leaves it.
4. A slot list with dates, autosave and checkpoints, quick save and load keys.
