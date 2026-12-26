# Implementation plan

Temporary checklists live in [Docs/WIP](WIP/). Keep this overview and the package designs current as changes ship.

The starter kit gives a new Unity game a playable first scene with one player prefab. The kit supports desktop mouse, keyboard and gamepad, tracked VR controllers, and web or mobile touch controls with a virtual joystick or point and click. Each mode supports movement, interaction, and a settings menu.

## Player and interactions

- Player rigs share one contract for movement, aiming, interaction and cutscenes. Flat screens support first and third person. In VR, each hand interacts independently with nearby objects.
- The same Player can drive. A vehicle rig follows a body with a chase camera, and a driving input reads steering, throttle, brake and two buttons. The game owns the vehicle and how it moves: the kit has no vehicle physics. A game can put the walking player into a vehicle and back out, and a game where the player only drives uses the vehicle rig alone. A game can have its input read ahead of physics, so that a vehicle answers a frame sooner. On flat screens only for now, without on-screen driving controls for touch.
- For local multiplayer, each player's input listens to that player's own devices, and a vehicle rig runs without the unique Player above it, one per split-screen view. The walking rigs, the HUD and the interactor still serve one player.
- Bind actions by meaning: interact with the target, use the held item, drop it, or run another offered action. Props can use reusable interaction components or configure one-off conditions and actions in the Inspector.
- Show a compact action prompt near the aim point. Put target details and drop hints at the bottom of the HUD. Point and click uses tap targets, and virtual joystick mode has dedicated action buttons. The settings menu works in every mode and is generated from registered settings.

## Game systems

- [Saved games](Plans/save-games.md) preserve player state and opted-in scene objects across restarts.
- [Dialogue and localization](Plans/dialogue.md) support voiced lines, branching conversations and translations. The sample ships in English, Swedish and Simplified Chinese.
- [Networking](Plans/networking.md) uses an authoritative server and shares the physics simulation with the predicting Unity client.
- [Baked GI](baked-gi/design.md) supports explicit rooms and portals alongside automatic discovery. Each explicit chart and its padding belong to one room. The demo's Room Shell generator can create the layout and separate surfaces at its boundaries. The Editor caches generated previews locally and restores authored renderer state after drawing. Player builds install cut meshes in their scene copies without depending on the preview cache.
- [Texel Linked Realtime GI](texel-linked-realtime-gi/design.md) lights static rooms from lights that move, switch and flicker, through doors that swing. Its bake holds how surfaces see each other and no light, so one bake serves every state, and nothing is computed while nothing changes. Rooms and openings are stated by the level designer.
- With Baked GI, indoor lighting uses room-local responses and shadow masks for up to four baked lamps per surface block. A moving light contributes real-time direct light and an approximate room bounce.
- Each package works on its own. Integration between packages belongs in the demo. Rendering designs live with the [GI and rendering documentation](../README.md).

## Project setup

- Project settings and web pages cannot come with a package, so the kit has a command that gives them to a project: sharp, soft shadows and smooth edges on its quality levels, no Unity splash screen, and a small WebGPU web build on the kit's own page. It shows every difference before changing it. What a game keeps different is remembered with the project, so that the command can be run again when the kit is updated.
- The package is the only place the recommended settings are written. The demo is held to them by a test, with its exceptions listed and explained.
- The kit's web page is an installable app that keeps its build in the browser, one store per address, and stays up as a loading screen until the game has something to show. The pictures and colours on it are the game's.
- In the browser of a phone or a tablet a game starts on its Mobile quality level, as Unity gives the web on every device a computer's.

## Samples and demo

- **PlayerDemo** demonstrates movement, interactions with props, a branching conversation, and save and load. The cellar can be opened with a key or with explosives lit from a flame.
- **NetworkDemo** demonstrates client prediction and reports connection and simulation diagnostics.
- Scripted Quest builds skip the Unity splash because its final blit is incompatible with the tile-only renderer.
- On Quest the demo runs at 90 Hz with foveated rendering that eases off while the GPU has time to spare, and asks for sustained high GPU performance, trading one CPU level for a higher GPU level (6 on a Quest 3). The resolution stays full: dynamic resolution is on but pinned at 1, for the GPU level alone, as scaling it breaks the on-tile post-processing that the demo keeps for its lower cost. The Playground benchmarks turn foveation off while measuring.
- Playground has a one-room log cabin, a prefab, its logs sealed with moss (in a plain version on the Mobile quality level), with surfaces from Procedural Materials: a door that opens, two windows, a stone fireplace and chimney that can be lit, a bed to sleep in, a shelf of books, a table, a chest and firewood, and a rug over the hatch to its cellar.
- A plaque by Playground's start says what sets each package it uses apart, in the player's language. The demo starts in English until the player picks another language.
- Playground's shed is where its locked stone cellar used to stand: boards with battens, a roof of rusty corrugated iron, garden tools, pots, sacks and a workbench inside. Its door opens with a key or with explosives. Its lantern is off until the player turns it on: with the door shut one sees nothing.
- Playground's cabin has a cellar dug under it, which nothing gives away but a rug worn along one edge. The player moves the rug aside, opens the hatch under it and climbs down a ladder into the dark. The cellar is roughly a rectangle with uneven walls: one long side and the ends are walled with stones, the other long side is still the bare, dug earth, propped with logs and boards, and the masonry stops in steps where its maker got to. Barrels and bottles are kept there. At the far end from the ladder is a low, locked door; nothing opens it yet. The only daylight is what falls through the open hatch. The hatch does not open under the player's feet, and the rug does not go back over an open hatch.
- Playground keeps its geometry, lights and sky in one scene when the designer switches between URP, Baked GI and Texel Linked GI in the Editor. Each solution keeps its own data. Shared material assets stay unchanged and the saved choice determines which solver runs.
- In Playground the player sees as an eye does, not as a camera: a room stays as light as it is when a window, an open door or a flame comes into view, and what is outside is seen in its colours. Looking about in a room hardly changes the exposure. Walking in from daylight, the room is dark for a second; opening a door onto daylight dazzles for as long. A dark room stays dark, and what lights up in it does not blind. Fires and candles give as much light as real ones: a fire lights its whole room, a candle the table around it. By night a flame is white at its core and orange at its edges, by day golden.
- What the player carries through a doorway is lit on each side by the room that side faces: by day the back of a candle stays dark until it has left the shed, and at night only the side towards the lit room shows.
- Daylight in a room changes evenly, however short the day is made: no pulses while the sun goes on its way, no bursts at dusk and dawn, and no jump when a cloud passes. What a player does, such as lighting a lamp or opening a door, still shows at once.
- The demo always starts in Playground, lit by Texel Linked GI, without remembering the last scene shown, and offers scenes compatible with the current device.
- The web demo holds Playground alone, with only the surface shaders it draws with, so that its download stays small and each file fits the host's 25 MiB limit. The other scenes stay in the project and in other builds.
- The web demo built with a web build profile is an installable app that keeps its build in the browser, so it starts without a connection. When the server has a newer build, it asks at start whether to download and start it; declining keeps the current one. An update downloads only the game files that changed. On phones and tablets it fills the screen in landscape where the browser allows it.

See the [starter kit and demo design](Plans/starter-kit-design.md) for detailed design, [The Cabin migration](Plans/the-cabin-migration.md) for integration history, and the [monorepo plan](Plans/monorepo.md) for repository and release work.

## Next steps

1. Verify on hardware: the controllers, walking and the menu on a Quest (the sample scene runs there, seen from one
   place), and a phone browser.
2. `"unity"` in `package.json` is 6000.7, the version of the demo that tests it; lower it only with a project on the older
   Editor to check it in.
3. Settle `ConfigurableInteractable` (on trial in the sample). Leaning: keep both, entries for
   one-off behaviour and `Interaction` components for patterns that recur (`Grab` for picking up);
   then convert the sample's remaining class-based props and The Cabin to that split.
4. Saved games: run the EditMode tests and play the sample through in the Editor and a WebGL
   build, then the next steps in [Plans/save-games.md](Plans/save-games.md) (objects created at run
   time, level changes, slots).
5. Dialogue: check it in VR and point and click; bundle a Chinese font (an OFL one such as Noto
   Sans SC, subset to the glyphs the tables use) so Chinese shows in web builds; record the guide's
   voice; then the later items in [Plans/dialogue.md](Plans/dialogue.md).
6. Networking: a real network and the target host; then the plugin for more client platforms and
   the kit's own player rig on a networked body. See [Plans/networking.md](Plans/networking.md).
7. What is left of the move to one repository: [Plans/monorepo.md](Plans/monorepo.md).
8. Much later, once Unity 6.7.0 is released: building and publishing the web demo in CI, also in
   [Plans/monorepo.md](Plans/monorepo.md).
9. Performance logging for the other packages: give `SkyCost.cs`, `ComposeCost.cs` and `HouseCost.cs` the same output
   as `TextureCost.cs` (machine-readable lines, a setup line, a reference row) and a comparison script like
   `scripts/compare-cost.sh` for their package, then go through the Baked GI and Dynamic Sky
   performance logs and replace entries that cannot be compared (no before and after in one run, no script) by a short
   summary of their ratios.
10. Texel Linked Realtime GI: its remaining
    faults and its costs on Quest 3: [WIP/texel-linked-gi-next.md](WIP/texel-linked-gi-next.md).
