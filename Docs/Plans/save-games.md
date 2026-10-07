# Saving the game

Saves what has changed in a level — a lit candle, an open or broken door, a used-up key, where the
crates and the player are, what the player holds — and puts it back the next time the game runs.
Asked for on 2026-10-06, with Save and Load buttons in the settings menu of the sample scene.

## What a developer does

From no code to a little:

1. **Add a Saveable** to the root of anything whose state should survive. It always saves whether
   the object still exists (a used-up key stays gone) and whether it is switched on, and its list of
   **save parts** the rest. A new one has three:
   - *Children active*: which children are switched on (a lamp's light, a stove's fire, a candle's
     flame);
   - *Position*: where it is (a crate pushed aside, a candle put down elsewhere);
   - *Saved fields*: the `[Saved]` fields of the components on it and its children.

   Parts are added, removed and tuned per object in the Inspector; *Description* saves an
   interactable's description.
2. **Mark the fields** a component's state lives in with `[Saved]`: `[Saved] bool _locked;`, or
   `[field: Saved] public bool IsOpen { get; private set; }` for an auto-property.
3. **Apply them** in `ISaveCallbacks.OnAfterLoad` when the object has to act on a loaded value (a
   door turns to its saved angle). `OnBeforeSave` is the other half, for state that is not kept in
   a field.
4. **Or write a save part** (`ISavePart`) to save something about objects whose class the game does
   not own, or to save it in more than one way.

`SaveGame.Save()` and `SaveGame.Load()` do the rest; the **Save Menu Buttons** component puts them in
the settings menu.

## Pieces

| Type | Role |
| --- | --- |
| `Saveable` | Component on an object's root. Its id is its path in the scene (`Level/Room/Lamp`) unless an *Id* is typed in. Saves whether the object exists and is switched on, and runs its *Parts* (`[SerializeReference]` list, picked like interaction parts) for the rest. Unticked (disabled), the object is left out. |
| `ISavePart`, `ComponentSavePart<T>`, `TypePickerMenuAttribute`, `SaveRecord` | A part saves one thing about the object into a record of values by key; a component part (`ComponentSavePart<T>`) saves the `T` on the object, so its type names the component. The TypePicker lists them by component, like interaction parts: `GameObject/Children active`, `Transform/Position`, `Components/Saved fields`, `Interactable/Description`, `Interactable/Display name`; the Parts list (`TypePicker(FullNames = true)`) shows each by its whole menu name. The kit's: `SaveChildrenActive` (*Only* some), `SavePosition` (*Local*, *Velocity*), `SaveFields`, `SaveDescription`. |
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
- **What an object saves is a list of parts, not fixed in classes.** `[Saved]` in a class decides
  for every game that uses it, which is right for a game's own scripts but not for the kit's: one
  game wants a crate's velocity, another not even its position. So the kit's classes carry no
  `[Saved]`; what can be saved about them is a part, picked per object, and a game adds parts for
  classes it does not own. The defaults (children active, position, saved fields) keep the simple
  case at one component.
- **Children's on/off state comes free.** Most props in the kit show their state by switching a
  child on or off (*Set active* entries, `Flame`), so the Saveable records the active flag of every
  object below it (or the listed ones). A flame needs no code at all to be saved. The Player leaves
  the part out: its rig switcher decides which rig is on.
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
  activity and every part are set before the first frame is drawn, and Start sees
  the loaded values. `OnAfterLoad` waits for the Saveable's own Start, which runs after the default
  execution order, so nothing a component sets up in Start undoes it, and an object that loads
  switched off gets its callback when it first switches on.
- **Values are what Unity serializes**: numbers (invariant culture, with every bit kept), bools,
  strings, enums (by name), Unity's structs (`Vector3`, `Quaternion`, `Color`, ...),
  `[Serializable]` classes and structs, arrays and lists of those. A reference to a `GameObject` or component is saved as the scene and id of its
  object's Saveable (the held item, the door a charge sticks to); one without a Saveable is
  reported and saved as empty. Anything else is reported once and skipped.
- **One JSON document per slot.** `{version, savedAt, activeScene, scenes: [{name, objects}]}`,
  each object `{id, destroyed, active, parts: [{type, index, fields: [{name, value, items}]}]}`,
  written with `JsonUtility`. A part's keys are its own: a child's path for *Children active*,
  `path|type|index|field` for *Saved fields*.
  Saving keeps the sections of scenes that are not open, so a game with several levels does not
  forget one by saving in another; `Forget()` drops them when the player starts a new game.
- **Saves are files**, in `Application.persistentDataPath/Saves/<slot>.json`, written to a
  temporary file first so a crash cannot leave half a save. In WebGL builds they go in PlayerPrefs
  instead (`starterkit.save.<slot>`), which the browser keeps in IndexedDB. Settings stay in their own store: loading a game
  never changes the player's settings.
- **The player** is a Saveable with only *Saved fields* and a `PlayerSaveState`: the feet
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
- The `Player` prefab: a Saveable with only *Saved fields* and a `PlayerSaveState` on the root,
  `SaveMenuButtons` on the Settings Menu.
- `Door`: `[field: Saved] IsOpen`; `OnAfterLoad` puts it there without swinging, through
  `SetOpenImmediately`, which was waiting for this.
- `Lock`: `[Saved] _locked`. `Destructible`: `[field: Saved] IsBroken`, and `OnAfterLoad` shows the
  intact or the broken model.
- `Explosive`: its armed state and target are saved, and a charge saved with its fuse burning is
  stuck back on and lit again.
- `Flame` is unchanged: the flame object is a child of the candle and of the fireplace. The lamp's
  light and the stove's fire are children too.
- The fireplace's Saveable adds *Description*, so it stays "Warm.".

## Tests

`SaveGameTests` (EditMode) captures and restores objects built in the test, through the per-scene
list `SaveGame` keeps: ids (paths, numbering, typed ids, fixed when the scene is listed), children
switched on and off (all, or only listed ones), position (world and local), parts left out, a save
without a part, an object switched off, nested Saveables, a destroyed object, a disabled Saveable,
a component's saved field (`PlayerSaveState`'s), the description, `SaveRecord`, and a round trip
through JSON. Field discovery (auto-properties, base classes,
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
