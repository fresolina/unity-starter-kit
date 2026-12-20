# Acurati Starter Kit

`com.acurati.starter-kit`

The pieces a new Unity game needs on day one, playable on desktop, in VR, and with touch controls
(virtual joystick or point and click) on the web and on phones, from one player prefab:

- **Player rigs** — a first-person body driven by mouse and keyboard, gamepad, virtual joystick or tap-to-walk, and
  a VR rig on the XR Interaction Toolkit: XR Origin, its locomotion and teleporting, and its rays
  for pointing, menus and grabbing. The right one is chosen at run time, and the player moves
  across when a headset is put on or taken off.
- **Vehicles** — the player's side of a kart, boat or tank: a chase camera that follows the body
  the game moves, widening with speed and coming in from walls, and driving input (steer, throttle,
  brake, two buttons) that a physics step can read without missing a tap. The game brings the
  vehicle and its physics. One per player for split screen, each listening to that player's own
  gamepad.
- **Settings** — typed, saved settings in a registry, with the usual controls, VR comfort, graphics
  and audio settings built in. Games register their own.
- **Settings menu** in UI Toolkit — generated from the registry, with switches, sliders and
  dropdowns that only offer what the device can use; screen overlay on flat screens, a panel in
  front of the player in VR. Mouse, touch, gamepad and VR controllers.
- **Interaction** — look at (or tap, or point at) an object and pick from what can be done with
  it, including what the held item allows. Each key does one kind of thing: E acts on what is
  aimed at, R uses the held item, Q drops it; the HUD shows the key for each action.
- **HUD** in UI Toolkit — what is aimed at and the button for each action, fading message cards,
  styled with USS; a floating panel in VR.
- **Skins** — the HUD and menu share USS colour variables; a `UiTheme` restyles both, and Fantasy
  and London detective skins are included.
- **Saved games** — a `Saveable` on an object saves whether it still exists and the parts picked
  for it: which children are switched on, where it is, the fields its components mark `[Saved]`, or
  a game's own save parts; the player's place and held item too. `SaveGame.Save()` and `Load()`, and Save and Load buttons for the menu.
- **Dialogue** — characters speak lines with subtitles and recorded voice from where they stand;
  conversations with choices are built from steps in the Inspector, with the same conditions and
  actions as interactions.
- **Languages** — every text is written in English where it is used and translated through string
  tables exchanged with translators as CSV, with voice per language and fonts for scripts such as
  Chinese. The kit's own menus and prompts come in English, Swedish and Simplified Chinese.
- **Player messages, screen fade, additive scene loader.**
- **Project setup** — a command that shows where a project's quality, player and web settings differ from the kit's, changes
  what is ticked and remembers the rest; with a web page that installs as an app, starts offline and asks before updating.

VR builds on the XR Interaction Toolkit (a dependency) but not on any device SDK: the game picks
its XR loader (OpenXR for Quest, Index, and the rest).

## Install

Add it to a project's `Packages/manifest.json`:

```json
"com.acurati.starter-kit": "https://github.com/fresolina/unity-starter-kit.git?path=/packages/starter-kit"
```

Pin a release by appending `#<version>`, for example `...?path=/packages/starter-kit#2.0.0`.

The skins' fonts are stored with Git LFS, so the machine installing from git needs
[Git LFS](https://git-lfs.com) (`git lfs install` once). Without it the Package Manager fetches
pointer files instead of the fonts, and the Fantasy and detective skins log font errors.

Requires Unity 6000.7, the Input System (active input handling set to the Input System or Both)
and uGUI; the XR Interaction Toolkit comes with the package. URP is optional; it adds the resolution
scale setting. VR additionally needs XR Plug-in Management with a loader such as OpenXR.

## Upgrading from 1.1

The company behind the kit is now called Acurati, and the kit shares its repository with other packages. In a project that uses it:

1. In `Packages/manifest.json`, replace `com.lotecsoftware.starter-kit` with the line above: the package's name and its path in the
   repository have both changed.
2. In the project's code, replace the namespace `Lotec.StarterKit` with `Acurati.StarterKit`, and the same in the references of its
   assembly definitions.
3. Samples imported earlier are the project's own copies: make the same replacements in `Assets/Samples/Lotec Starter Kit`, or
   delete them and import them again.
4. Anything loaded from the kit's `Resources` by name is now under `Acurati.StarterKit/`, and the Anime shader is
   `Acurati Starter Kit/Anime`.

Scenes, prefabs and materials keep working: the assets' GUIDs are the same. Saved games from 1.1 lose what the kit's own components
saved, as a save names them by their full type name.

## Quick start

1. **Tools > Acurati Starter Kit > Set Up Project**, and **Apply**, for the recommended project settings.
2. **GameObject > Acurati Starter Kit > Player** in a scene with a floor.
3. Press Play. WASD and the mouse on desktop; Escape for the settings menu.
4. Make something interactive: add `Interactable` and an `Interaction` subclass to an object with a
   collider. Import the **Usage samples** from the Package Manager for working examples.

See the [level designer guide](../../Docs/GUIDE.md) for setting each part up in the Editor, and the
[scripting guide](../../Docs/SCRIPTING.md) for using and extending it from code.

## Layout

- `Runtime/` — runtime code, assembly `Acurati.StarterKit`, namespace `Acurati.StarterKit`.
- `Editor/` — editor-only code, assembly `Acurati.StarterKit.Editor`, namespace
  `Acurati.StarterKit.Editor`. References the runtime assembly.
- `Shaders/` — URP shaders: `Acurati/Flame Volume`, a volumetric flame, with its noise texture, and
  `Acurati Starter Kit/Anime`, a cel-shaded look with an outline.
- `Tests/Editor/` — EditMode tests, assembly `Acurati.StarterKit.Tests.Editor`.
- `Samples~/Usage samples/` — sample scene, Player prefab and sample interactions, importable from
  the Package Manager window. Unity ignores a folder whose name ends in `~`, so nothing here is
  compiled as part of the package.

## Third-party fonts

The UI skins in `Runtime/Resources/Acurati.StarterKit/Skins/Fonts` use fonts licensed under the SIL
Open Font License 1.1, each with its `OFL.txt`: Alegreya (The Alegreya Project Authors), Cinzel
(The Cinzel Project Authors), Libre Caslon Text (The Libre Caslon Text Project Authors) and IM FELL
English SC (Igino Marini). Keep the licence files with the fonts when shipping a game that uses the
skins.

## Development

The demo project in `project-demo/` consumes this package through a `file:` reference, so an edit
here is picked up by the open Editor straight away. See the [repository README](../../README.md).
