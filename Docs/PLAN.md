# Implementation plan

The plan of record for `com.acurati.starter-kit`, the largest of the packages in this repository. The GI packages and
the sky have design documents of their own, as does Dynamic Textures, in `Docs/<package>/design.md`.
It should be possible to recreate the
package and its demo by reading this document. Sub-plans live in [Plans/](Plans/) as separate
markdown files; break a section out into one when it grows too large.

## Goal

A starter kit package: the pieces a new Unity game needs on day one, packaged so a project can
take them with one Package Manager entry instead of copying files between repositories.

Concretely, a game built on the kit is playable from the first scene on every platform the
games here target, with one player prefab:

- **Desktop**: mouse and keyboard or gamepad, first person.
- **VR**: a head-mounted display with tracked controllers.
- **Web and mobile**: a virtual joystick to walk and dragging to look, or point and click.

plus a settings menu that works in all of those, and a look-and-interact system.

## Status

Player rigs, settings, settings menu, interaction (with configurable interactables on trial), HUD,
UI skins, screen fader, scene loader, a volumetric flame shader and a cel-shading (anime) shader are in place, with EditMode
tests, an Editor menu item that builds the player, and a usage sample the demo boots into. Verified in the Editor in all three modes (VR forced without a headset) and by
a Windows player build. The sample also runs in a WebGPU build in Chrome and on a Quest 3 (2026-12-02). Not yet
verified: the controllers and the menu on a real headset, and a phone.

Saved games (Save and Load in the sample's menu) were added on 2026-10-06 without an Editor at
hand: the code compiles against Unity 6's assemblies and the codec and file storage were run
outside Unity, but the EditMode tests, the scene and prefab wiring and a play-through are still to
be checked in the Editor. The design is in [Plans/save-games.md](Plans/save-games.md).

Dialogue (spoken lines with voice, conversations built in the Inspector) and localization (every
text written in English and translated; the kit ships Swedish and Simplified Chinese) were added
on 2026-10-09, with EditMode tests, and checked in the Editor on desktop: the sample's guide talks
in all three languages, Chinese through a system font, and the menu relabels live. Not yet
checked: the dialogue in VR and point and click, and Chinese in a WebGL build (it needs a bundled
font). The design is in [Plans/dialogue.md](Plans/dialogue.md).

Networking (a Rust game server and a Unity client that runs the same Rapier simulation for
prediction) was added on 2026-11-16, with a demo scene. The netcode has its own Rust tests, run
over a simulated bad network; the Linux container and the Windows build produce the same
determinism hash; and two clients were run in the Editor against the server. Not yet checked: a
real network, and the server on its target host. The design is in
[Plans/networking.md](Plans/networking.md).

The components were extracted from The Cabin (desktop + Meta VR) and generalised. How that game
moves onto the kit, and what was left behind, is in [Plans/the-cabin-migration.md](Plans/the-cabin-migration.md).

## Repository shape

| Path | What it is |
| --- | --- |
| `packages/starter-kit/` | The UPM package. `Runtime/` and `Editor/` each hold an assembly definition; `Shaders/` holds shaders and the textures they default to; `Tests/Editor/` the EditMode tests; `Samples~/Usage samples/` holds importable sample content. |
| `packages/simple-gi/`, `precomputed-radiosity/`, `traced-surface-gi/`, `dynamic-sky/`, `dynamic-textures/` | The GI packages, the sky and the generated textures. No package depends on another (a shader may support one optionally), and only the starter kit may depend on XR packages. |
| `project-demo/` | The Unity project that consumes the packages through `file:../../packages/<package>`. Based on the `main` branch of `unity-template-empty`. Lists the package under `testables` so its tests run there. |
| `.github/workflows/` | `release-please.yml` keeps the release pull request current, and when it is merged builds and publishes the demo through the reusable `webgl-pages.yml`. |
| `server/` | The game server and the client netcode, a Rust workspace: `net/` (the shared simulation and protocol), `server/` (the server binary), `plugin/` (the C interface Unity loads), a `Dockerfile`, and `build-plugin.ps1`, which builds the plugin into `packages/starter-kit/Runtime/Network/Plugins`. Not part of the UPM package. |

Decisions worth keeping in mind:

- The package folder is a plain directory, not a Unity project. Only `project-demo` opens in Unity.
- `project-demo/Assets/_Samples/<package>` is a local link to each package's `Samples~`, so sample content has
  exactly one copy. CI copies it in rather than relying on the link.
- Versions are driven by conventional commits. release-please owns each package's `package.json`
  `version` field and `CHANGELOG.md`; neither is edited by hand.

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
  counts an item in a hand as held by that hand, so held-item interactions work the same in VR.
  What stays the kit's is what must work in every mode: the `Interactor` (the screen centre on
  desktop; one per VR hand, acting on what the hand is near, as hands do not act at a distance in
  VR), its interactions, and the HUD. Headset detection stays engine-level
  (`XRDisplaySubsystem`), and button bindings stay the Input System's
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
- **Interaction keys by meaning, not by position.** A key runs one kind of action wherever the
  player is: Interact on what is aimed at (picking up included), Use on the held item, Drop to
  let go, Other for the rest. Numbering the offered actions put Pick up and Drop on the same key
  and moved every key whenever the list changed. Where an action is offered from decides its
  button, unless the action names one; which inputs press which button is data on the player.
- **Settings are data; the menu is generated.** Typed settings are registered in
  `SettingsRegistry` and persisted through an `ISettingsStore` (PlayerPrefs by default). The menu
  lists whatever is registered, so a game adds settings without touching UI.
- **UI in UI Toolkit, skinned by USS.** The HUD and the settings menu are built in code and styled
  by USS in `Runtime/Resources/Acurati.StarterKit` (loaded from Resources, so components added in
  code find it): `Common.uss` holds the shared colour variables on `.lsk-ui`, `PlayerHud.uss` and
  `SettingsMenu.uss` the layouts. A `UiTheme` is a skin (a style sheet added after the kit's, and a
  font), assigned per panel or globally through `UiTheme.Current`; Fantasy and London detective
  skins ship with the kit. The menu builds every page once and shows or hides it, so tabs and
  setting changes never rebuild it.
- **VR panels.** World-space UI Toolkit panels depth-test, and the kit has found no way to draw them
  over a wall, so the HUD and the menu render into textures on a `VrPanelSurface`: a compositor
  quad overlay when the XR Composition Layers package and OpenXR's layer support are present
  (sharp, and at the headset's refresh rate), and otherwise an in-scene quad with an on-top
  material. The overlays live outside the scenes and are reused when the player changes with its
  scene. The menu has the higher draw order in both, so it covers the HUD. The menu is pressed
  by XRI's rays through a solid collider on its surface (on the UI layer, with the rays limited to
  that layer while it is open, so walls in front do not block them); the surface turns ray hits and the
  trigger into pointer events on the panel (as from a mouse) and draws a cursor dot inside it,
  since a layer covers anything drawn in the scene. XR Composition Layers' own interactive UI is
  for uGUI canvases only. The kit still configures XRI for world-space UI Toolkit in VR
  (`XRUIToolkitManager`, UI Toolkit off the event system) for games' own world-space panels. That
  support treats a collider below a `UIDocument` as such a panel, so an interactive surface is never
  below one; otherwise each trigger pull also presses the panel at a wrong place, and dropdown lists
  stop picking. On flat screens UI Toolkit goes through the event system again, so tap-to-walk can
  tell UI taps from world taps. `ModeAwareCanvas` remains for games' own uGUI and draws on top (UI/Default with
  `ZTest Always`).
- **Text is written in English and translated by the kit, not Unity's Localization package.** That
  package needs Addressables (a build step, asynchronous loading, WebGL and CI work) and has
  designers edit key tables. A `LocalizedText` keeps its English where it is used and an id that
  survives edits; translations are per-language CSV files (key, English, translation), read as
  `StringTable`s, and exchanged with translators as CSV. Code strings are translated by their
  English. Details in [Plans/dialogue.md](Plans/dialogue.md).
- **Dialogue is a step list on a component, not a node graph.** A `Conversation` reads top to
  bottom like a screenplay, with choices nesting their own steps, and reuses the interaction
  conditions and actions; cutscene code plays single `SpokenLine`s with `Dialogue.Say`.
- **Networked physics is one Rust codebase on both ends.** The game server (`server/`) simulates
  with Rapier, built for cross-platform determinism; the Unity client loads the same crate as a
  native plugin and predicts with it, so client and server cannot disagree about the physics, only
  about what other players are about to do. So the server sends what happened (whose controls
  changed at which tick), not where things are; clients replay it, and predict ahead of it. The
  server stays the authority: it never rewinds, sends a joining player its complete state, and can
  replace the world of any client that differs. Unity's own physics is not involved: networked
  bodies have no Unity colliders. The reasoning is in [Plans/networking.md](Plans/networking.md).

## Components

| Area | Types | Notes |
| --- | --- | --- |
| Mode | `PlayerMode`, `PlayerModePreference`, `PlayerModeDetection` | Desktop, PointAndClick, VR, VirtualJoystick. Auto: VR while an XR display runs, the virtual joystick on mobile or touch-only devices, desktop otherwise. A saved VR preference without a headset falls back to the flat mode. |
| Rigs | `PlayerRig` (abstract), `FlatPlayerRig`, `XrPlayerRig`, `PlayerRigSwitcher` | The switcher keeps one rig active, polls the XR display every 0.5 s, listens to the control mode setting, and carries the player's feet and heading over on a switch. `ForceMode` is for debugging. In VR, `Teleport` and `PlaceHead` move the XR Origin directly rather than through the locomotion providers, so cutscenes land exactly. |
| Flat body | `CharacterMotor`, `DesktopInput`, `PointAndClickInput`, `VirtualJoystickInput` | Walk 3.5 m/s, sprint ×1.7, jump 1 m, stand 1.8 m, crouch 1.1 m with a head-clearance check. Point and click follows NavMesh paths when baked, else goes straight; tapping an interactable walks into reach, then selects it. First or third person (`FlatPlayerRig.View`): third person puts the camera behind and above the eyes (0.45, 0.3, -2.4 m), turning with them and pulled in by a sphere cast against walls, shows the body's model, and on the desktop interacts by reach, with the object nearest a point in front of the body at chest height (0.9 m), and no crosshair; cutscenes are seen from the eyes. Virtual joystick: a floating stick where a thumb lands on the left half (radius 130 px at a 1080 px short side, dead zone 0.15, sprint past 1.6 radii), other fingers drag to look; aims with the screen centre (third person by reach); the HUD draws the stick, jump and crouch buttons, the crosshair and an icon button (own SVGs, `Resources/Acurati.StarterKit/Icons`) for every action on offer, mirroring the `InteractorInput` bindings (Interact, Use, Drop, Other; a `Grab` shows a hand; actions beyond the bindings get numbered "other" buttons): Interact by the thumb with empty hands, Use there and Drop beside it while carrying. While an entry combines the held item and the target (`ICombiningInteraction`: it works now, and would not with empty hands, or without the target for the item's own entries), the card lists only those and the buttons are those (the first by the thumb as Use) and Drop. The card names the actions with their button's icon and has nothing to tap. A flat rig without the component gets one at run time. |
| VR | `XrPlayerRig`, `XrLocomotion`, `XrTeleportSurfaces`, `XrControllerDefaults`, `Reticle`, `XrPointerCursor`, `XrReachCursor`, on XRI's `XROrigin`, `XRRayInteractor`, `XRInteractorLineVisual`, `TeleportationArea`, `XRGrabInteractable`, `XRUIInputModule`, `LocomotionMediator`, `XRBodyTransformer` and providers | XR Origin rig (camera offset, floor tracking). Per controller an XRI ray, 1.5 m long (5 m while the menu is open), that points (with a constant-size cursor dot on menus and grabbables, `XrPointerCursor`), presses menus and grabs with the grip (force grab, throw on release), after a near grab per controller (an `XRDirectInteractor` sphere of the hand reach, ahead of the ray in an `XRInteractionGroup`, added at start when the controller has none) that takes what the hand touches; one kit `Interactor` per hand (the right hand's on the Player root, also the flat screens' one; the left's on a child) takes the interactable nearest the hand, within 0.15 m of its surface, marked by a dot (`XrReachCursor`), and ignores the world while its ray is on a menu. With an empty hand and no nearby target, either controller can point at a solid collider within the Interactor reach (3 m by default) to offer only available Talk actions; solid obstacles block the ray. Its trigger, A or X, and B or Y run that object's and that hand's item's actions. An item held on a flat screen is let go on switching to VR. Teleport (right stick forward shows XRI's projectile ray, let go to jump, pull back to cancel; lands on the scene's static colliders, max slope by hit normal; a code-built ring reticle where it lands; blink during the provider's delay) or smooth walking (`ContinuousMoveProvider` with gravity); snap or smooth turning, switched and tuned from the VR settings; turning paused and that hand's pointer line hidden while a teleport is aimed. `CharacterController` body on the origin, sized under the head by XRI. Unset controller inputs and line materials get kit defaults at start. |
| Physics | `PlayerPhysics` | Raycasts that skip the player's own colliders (the eyes sit inside the body capsule). |
| Input gating | `GameplayInput` | Owners block and unblock player input (menu, cutscene). A block frees the cursor unless the owner says it needs no pointer (a cutscene), which keeps it locked and hidden; the desktop input stays enabled without rig control so it keeps the cursor locked. |
| Settings | `Setting<T>`, `BoolSetting`, `FloatSetting`, `ChoiceSetting`, `EnumSetting<T>`, `SettingsRegistry`, `ISettingsStore`, `StarterKitSettings` | Choice settings can limit their options to the ones usable now (`OptionAvailable`, `IChoiceSetting.IsOptionAvailable`); the control mode offers only modes the device can use (`PlayerModeDetection.CanUse`). Built-ins: control mode, mouse sensitivity, gamepad look speed, invert Y, drag look speed; VR movement, walk speed, turning, snap angle, turn speed, pointing hand; quality, resolution scale (URP), fullscreen, v-sync, field of view; show actions you cannot do yet (read by interaction entries with a hint); volume. Each has a visibility rule per mode. Saved on menu close, focus loss and quit. Resolution scale writes to the active URP asset; in the Editor the original value is put back when play mode ends. |
| UI | `SettingsMenu`, `PlayerHud`, `VrPanelSurface`, `PanelCompositionLayer`, `UiTheme`, `HeadFollow`, `ModeAwareCanvas`, `UiEventSystem`, `PlayerMessages` | Menu (UI Toolkit): tab per category with pages built once, a row per visible setting (switch, slider with value, dropdown limited to usable options), hint line, Reset/Quit/Resume, `AddButton` for game actions, shoulder buttons switch tabs, pauses time; screen overlay, or in VR a composition layer (or on-top quad) over the HUD, pressed by XRI's rays through ray-to-pointer events, with a cursor dot drawn in the panel. HUD (UI Toolkit): crosshair dot that opens into a ring over an interactable (desktop); a card with the target's name, description and each interaction with the key cap of its button for the device used last (Trigger, A, B, X in VR), listed in the order of the bindings (in VR a card per hand, side by side), or tap buttons in point and click, or with the virtual joystick the icon of the action's button; offered-but-impossible actions dimmed (`IExplainedInteraction`), their hint left for the message shown when tried; messages as fading cards, up to three, a repeated line extends the shown one, the tag becomes a style class (`Thinking` is italic). In VR the HUD renders into a texture shown as a composition layer overlay (`VrPanelSurface`, when the XR Composition Layers package and a compositor are present) or on a quad that follows the head and draws on top, 1.6x larger. Skins: shared `--lsk-*` variables, `UiTheme` (style sheet and font, per panel or `UiTheme.Current`), Fantasy (Alegreya, Cinzel) and London detective (Libre Caslon Text, IM Fell English SC) skins, with their SIL OFL fonts and licences. The HUD's and menu's panel settings are made in code (HUD sorting order 10, menu 100 above it); a `PanelSettings` asset on the `UIDocument` is copied and used instead. |
| Interaction | `Interactable`, `Interaction`, `IInteraction`, `InteractionButton`, `Interactor`, `InteractorInput`, `Grabber`, `Grab`; on trial: `ConfigurableInteractable`, `InteractionEntry`, `InteractionContext`, `IInteractionCondition`, `IInteractionAction`, `ComponentCondition<T>`, `ComponentAction<T>`, `SetActive`, `IsActive`, `IsHeld`, `UseUpHeld`, `SetDescription`, `InteractOnTrigger`, `TouchArea` — composition of small typed classes, no UnityEvents or reflection | Interactions come from the aimed object and the held item, plus Drop (flat screens; in VR the grip holds and lets go, and an item in a hand counts as held). Each goes on an `InteractionButton`: Interact for the aimed object's (Pick up included), Use for the held item's, Drop, and Other; an interaction or entry can name its own instead of Auto. On flat screens an Auto action that can run only because the player both holds the item and aims at the object (`ICombiningInteraction`; entries work it out from their conditions and requirements) goes on Interact and is listed first, so it takes the key before the target's own actions (which move to Other); Use stays what the held item does by itself. The sample's *Place explosives* asks for Use, so that Interact still opens a door. `InteractorInput` binds inputs to buttons: every action takes the first free binding of its button, one left over takes a free Other binding, and no button takes another's action, so a key's meaning never depends on what else is offered. In VR, contact replaces the button where the contact shows intent: a `TouchArea` (a trigger child marking a spot, such as a fire bed or a keyhole) runs the entries ticked *Run on touch*, on the touched object and on the held item that entered it, once per entry into the area, with the item as held and the object as aimed; a touch that fails explains nothing. In VR those entries are not offered on buttons; flat screens keep the button. An area can take loose items too (thrown, dropped), which then count as the held item for the object's entries only. What touch does is harmless or exactly what was meant; the drastic step stays deliberate (a charge sticks by touch but is lit apart, with a flame). An item counts as touching again only after 0.25 s outside, as physics reports a body that changes (taken, stuck) leaving and coming back. Held items count in VR only unless the area is set for flat screens too. `Grab` takes an optional grab anchor (forward away from the hand, up up) that is placed on the hold anchor on flat screens and is the XRI attach transform in VR; without one, flat holds the item at its origin and VR where the hand took it. Whether an action applies held or in the world is part of its availability (`Interaction.IsHeld`, the `IsHeld` condition); the entry context names both the held item and the aimed object, so a held key works on the lock it points at. Reach 3 m from the eyes to the nearest collider surface. Interact E or left click, gamepad West, VR trigger of the hand; Use R, RB, A or X; Drop Q, North, the VR grip; Other F, LB, B or Y. |
| Localization | `LocalizedText`, `Localization`, `LocalizationSettings`, `LanguageInfo`, `StringTable`, `VoiceBank`, `LanguageSetting`, `LocalizationFonts`, `LocalizationSource`, `Csv`; Editor: `LocalizedTextDrawer`, `LocalizedTextIds`, `DialogueTexts`, `DialogueWindow`, `LocalizedTextUpgrade` | Every text is English plus an id; a translation is filed by the id (or the English, for code strings) with the English it was made from, and counts as outdated, showing English, once that English changes (line endings and outer spaces aside). Settings: the game's `Resources/LocalizationSettings`, else the kit's (`Resources/Acurati.StarterKit/Localization`, English, Swedish, Simplified Chinese with reading time 2.5 and system fonts); the kit's tables are always under the game's, and a `LocalizationSource` adds a scene's between them. Settings menu: *Language* (stored by code; empty is the default language: the settings' own, else the system's when offered, else English), *Voice language* (shown only when any voice is recorded), *Subtitles*, *Subtitle size*, *Voice volume*. Fonts: the kit's panels share a `PanelTextSettings` whose fallback fonts are the language's bundled fonts, else its first installed system font. The drawer gives a text an id on its first edit (object, field and four random letters); the Dialogue window scans prefabs, assets and build scenes, exports and imports CSV (UTF-8 with BOM, CRLF), exports recording scripts, gives missing or shared ids and fills voice banks by file name. Fields that were strings keep a hidden `[FormerlySerializedAs]` string moved over in `OnAfterDeserialize`; *Upgrade Texts* points prefab overrides at `._text`. |
| Dialogue | `Dialogue`, `DialogueRunner`, `DialogueView`, `IDialogueView`, `Speaker`, `DialogueActor`, `ITalkAnimator`, `SpokenLine`, `Conversation`, `IDialogueStep`, `DialogueContext`, `ComponentStep<T>`, `SayStep`, `ChoiceStep`, `ChoiceOption`, `IfStep`, `DoStep`, `WaitStep`, `EndStep`, `Talk`, `StartConversation`, `SayLine`, `ConversationIsRunning`, `DialogueIsBusy`, `ISummarized` | A line plays through the runner (made on first use): the view shows it, the voice (by the text's key in the voice language's banks) plays from the speaker's enabled actor (a 3D source at 1.6 m, panned but not quieter with distance) or flat, the actor's talk animators get the gesture, and it lasts the clip plus 0.3 s, or 1.4 s plus 0.055 s per character times the language's reading time. Advance (pointer press, Space, Enter, gamepad South, a VR trigger) skips a waited line from its second frame. A bark is cut off by the next line. Choices block gameplay (the cursor freed except on desktop), number keys 1–9 pick. A conversation blocks gameplay while it runs and saves its chosen options' keys (`[Saved]`); options dim or hide once chosen and go back to the choice, on, or end. View: UI Toolkit, `Dialogue.uss`, sorting order 50 (between HUD and menu), scaled by the subtitle size; in VR on its own surfaces, draw order 1 (HUD 0, menu 2), an interactive one while choosing. |
| Effects | `Acurati/Flame Volume` shader (`Shaders/FlameVolume.shader`), `FlameNoise3D` | URP. A raymarched volumetric flame inside a unit box: an analytic tapered profile in object space, its silhouette displaced by a tiling 3D noise (four periodic Perlin octaves packed in RGBA, 32³, the shader's default `_NoiseTex`) scrolling upward, integrated front to back with premultiplied alpha. An optional blue zone at the root (off by default, used by the candle) is a height mask that reaches higher where the flame is thin. Step count (8/12/16) and a second noise tap are material keywords. Follows the Lotec Voxel Lighting package's global `TONEMAP_*` keywords and `_ExposureLinear` when that package sets them; otherwise untonemapped, for URP's post-processing, and pre-exposed by URP 6.7's exposure (`_EXPOSURE`) when Use Exposure is on, so an *Intensity* in nits (about 4,000 for a wood fire) works with physical light units. Extracted from The Cabin, which now uses it from the kit (same shader GUID). |
| Shading | `Acurati Starter Kit/Anime` shader (`Shaders/Anime.shader`, `Shaders/AnimeInput.hlsl`) | URP, opaque, one base map. Cel shading: the surface normal against each light gives a hard light/shade band (*Shade Threshold*, with a narrow *Shade Softness* edge), where the shade side shows the base colour times *Shade Color*. A light's colour times its falloff is capped at full brightness by its largest channel (hue kept), and a surface takes its strongest light, main or additional, rather than the sum, so in full light it shows exactly its base colour and never washes out. The ambient light is the light probe's average (one flat colour, no gradient across the form) times *Shade Color*, a floor under the direct light rather than added to it. A light blocked by a shadow does not reach at all, so a lamp behind a wall does not light the far side of it. The shadow lookup starts *Shadow Offset* metres off the surface along the normal, so a smooth-normalled seam is not shadowed by its own triangle. A hard specular highlight (a threshold on N·H) and a rim, a thin edge on the lit side of any light, are off when their colours are black. The outline is a second pass, an inverted hull (front faces culled) whose back faces are pushed out along the screen-space normal by a width in pixels at 1080p, scaled with the screen height, so it is as wide on screen at any distance; it is *Outline Color* times the base colour by *Outline Tinted by Base*, and width 0 draws none (a one-sided face seen from behind, such as a cutaway wall, needs that). The shadow caster, depth and depth-normals passes are URP's own, and one `UnityPerMaterial` buffer keeps it SRP Batcher compatible. It needs smooth normals: on a flat-shaded mesh the band follows every facet. The global keyword `ANIME_SHADING_OFF` makes every material draw with URP Lit's lighting (*Smoothness*) and no outline, for comparing; the kit never sets it, a game does ([SCRIPTING.md](SCRIPTING.md#anime-shading)). Extracted from Doctor Joakim, which now uses it from the kit (same shader GUID). |
| Saving | `SaveGame`, `Saveable`, `ISavePart` (`SaveChildrenActive`, `SavePosition`, `SaveFields`, `SaveDescription`, `SaveDisplayName`), `SaveRecord`, `SavedAttribute`, `ISaveCallbacks`, `ISaveStorage` (`FileSaveStorage`, `PlayerPrefsSaveStorage`, `MemorySaveStorage`), `PlayerSaveState`, `SaveMenuButtons` | A `Saveable` on an object's root saves whether it exists and is switched on, and runs its list of save parts for the rest, picked per object: by default which children are switched on, where it is, and the `[Saved]` fields of the components below it (down to the next Saveable). `[Saved]` is for a game's own classes; the kit's are saved through parts. `ISaveCallbacks` act on loaded values. Ids are hierarchy paths unless typed. Only objects in a scene when it loads are saved. `SaveGame.Save`/`Load` per slot, JSON through `JsonUtility`, a file per slot (PlayerPrefs on WebGL). Load reloads the active scene and applies the save in `sceneLoaded`, before any Start; `OnAfterLoad` runs at the Saveable's Start. The player's feet, heading and held item (`PlayerSaveState`); Save and Load in the settings menu (`SaveMenuButtons`). Details in [Plans/save-games.md](Plans/save-games.md). |
| Other | `ScreenFader`, `AdditiveSceneLoader` | Fader: a quad in front of the active camera, unscaled time. Loader: bootstrap scene loads a level additively and makes it active. |
| Network | `NetworkClient`, `NetworkState`, `NetworkStats`, `NetworkBody`, `INetworkTransport` (`UdpTransport`, `WebTransportTransport`), `NetworkPlayerInput`, `NetworkWorldView`, `NetworkFollowCamera`, `NetworkDebugHud`, `NetworkServerInfo`; native: `lsk_plugin` | Client for the Rust game server in `server/`. The plugin is the server's own simulation and protocol code, so the client predicts with the same physics (Rapier) and replays only for what other players did. 60 ticks a second; the server sends input events, not positions, and its complete state once to a player who joins, and to nobody else. UDP on desktop and in the Editor, WebTransport datagrams on WebGL. `NetworkDebugHud` is a UI Toolkit panel (`NetworkHud.uss`, skinned like the rest) with connection, simulation and server readouts and a traffic graph; the server reports on itself only to clients showing it. The server keeps its world while empty. Plugin binaries for Windows x64 and WebGL. Details in [Plans/networking.md](Plans/networking.md). |
| Editor | `PlayerFactory`, `TypePickerDrawer` | GameObject > Acurati Starter Kit > Player / Settings Menu. The player gets a Saveable with only *Saved fields* and a `PlayerSaveState`; the menu buttons are left to the game. The type picker lists interaction parts and save parts, each placed in its menu by `TypePickerMenu`. |

## Sample and demo

`Samples~/Usage samples/` holds:

- `Scenes/PlayerDemo.unity`, the scene the demo boots into.
- `Prefabs/`: `Player`; `Key` and `Explosives`; the door variant chain `Door` → `DoorLocked` →
  `DoorLockedDestructible`; `FlameVolume`, a cube with the flame material and a child point light
  flickered by `FlameFlicker`, and its variant `CandleFlame`, a slim, calm teardrop with a blue
  root, its own `CandleFlame.mat` and a dim light.
- `Scripts/` (assembly `Acurati.StarterKit.Samples`): the components `Door`, `Lock`, `Key`,
  `Destructible`, `Explosive`, `Flame` and `FlameFlicker`, each with its interaction parts
  (`DoorParts`, `LockParts`, `DestructibleParts`, `FlameParts`); the `Sleep` interaction; and
  `SampleSettings` (a game setting in the Gameplay tab, the *Interface skin* choice in the
  Graphics tab, and *Camera view*, first or third person, in the Controls tab). `Door`, `Lock`, `Destructible` and `Explosive` save their state with `[Saved]`
  fields, and the door, the destructible and the charge act on it in `OnAfterLoad`.

In the scene:

- one class-based interaction, the bed's `Sleep` (a cutscene through the `PlayerRig` API), and
  crates picked up by the kit's `Grab` component;
- configurable interactables for the rest: a lamp (its light object switched by *Set active*), a
  sign, a candle, burning from the start and held upright by its grab anchor (its flame a
  `CandleFlame` instance standing on the wax), a fireplace it lights (its description going from
  "Cold." to "Warm."; its fire a `FlameVolume` instance resting on top of the box; in VR only by
  holding or throwing the burning candle into its touch area, as for the stove; a candle thrown
  or dropped in lights it in every mode), the room door
  and a cupboard (`Door` prefab instances) with a pressure plate, a notice, and a stove lit by
  enabling its fire object;
- a locked cellar behind the start point (instances of the `Key`, `Explosives` and
  `DoorLockedDestructible` prefabs), opened with a key (an "Unlock door" entry on the key,
  aimed at the door's `Lock`; in VR only by holding the key into the *Keyhole* touch area by the
  door's brass lock plate) or blown open in two steps: a "Place explosives" entry on the charge
  sticks it on the door's `Destructible`, unlit and free to be pulled off again (R aimed at the
  door; in VR only by holding it against the door's touch area), and a "Light fuse" entry on the
  stuck charge, needing a lit flame in hand, lights it (E aimed at it; in VR only by holding or
  throwing the burning candle to the fuse's touch area). The `Explosive` component owns sticking
  and the fuse, and comes loose when taken through `Grab.Taking`.

A guide (`Prefabs/Guide`: a capsule with a visor, a `DialogueActor`, the `TalkBob` talk animation,
a `Conversation` and `Talk`) stands by the start and answers questions about the house, in English,
Swedish or Chinese; its speakers and the sample's translations are in `Dialogue/`, added to the
scene's languages by a `LocalizationSource`. Everything in the sample is translated, its code
strings (the bed's messages, the sample settings) included.

Every prop has its logic on a root and its mesh and solid collider on a `Model` child.

The settings menu has Save and Load (`SaveMenuButtons` in the Player prefab). The `Door`, `Candle`,
`Key` and `Explosives` prefabs and the lamp, stove, fireplace and crates in the scene have a
`Saveable` (the fireplace's with *Description*), so lights, fires, doors, the used key, the blown door, where things are and what the
player holds survive a save, a restart and a load.

`Scenes/NetworkDemo.unity` is the network demo, separate from the rest of the sample: a
`Network` object (`NetworkClient`, `NetworkPlayerInput`, `NetworkWorldView`) with a `Debug Panel`
child (`NetworkDebugHud`), a camera with `NetworkFollowCamera`, and a light. Everything else in view is
created in play mode from the simulation's description of the arena. It connects to a server on
this machine; the panel shows the connection, the netcode's and the server's counters, a traffic
graph and the determinism hash, and has a field to connect elsewhere. In a browser the
server and its certificate hash can be given in the page address (`?server=…&cert=…`). It is not
in the build scene list.

The demo's own `Assets/Playground/Playground.unity` is a copy of PlayerDemo that combines the kit with three other packages:

- **House**: the brick house has a roof and two rooms linked by an open doorway. The front room holds the bed and cupboard.
  The back room holds the fireplace, stove and table, with an open east-facing window above a wooden sill.
- **Cellar**: the detached brick cellar has a wooden roof. Its doorway opens onto the yard.
- **Surfaces** (Dynamic Textures): a Dynamic Surface on the groups `Level`, `House` and `Cellar` and on the fireplace, stove,
  doors, splinters and crates, each choosing types by the object's material: dark stone tiles on the ground, red brick round
  the room, old brick round the cellar, yellow brick pillars, dark brick fireplace, white tiled stove, and woods for the
  furniture, doors and crates. Mobile quality defaults to cached textures, and Desktop defaults to procedural shading.
  The procedural shaders read traced light directly. Its materials in `Assets/Playground/Materials` are copies of the sample's
  with Traced Surface GI/Lit. Paper, accent and brass objects keep a plain colour.
- **Sky** from the shared Dynamic Sky prefab, including its sun and moon lights. Clock Speed scales the day cycle,
  cloud drift and weather together.
  At speed 0, the sky still responds to manual edits and finishes pending lighting updates.
  Playground starts on day 150 at 13:00, at 55 degrees north, with a 20-minute day at Clock Speed 1.
  Cloud drift uses a wind speed of 160 km/h so that clouds can cross the upper sky faster than the accelerated sun.
- **Light** (Traced Surface GI): one volume covers the yard, both house rooms and the cellar. Geometry separates the three rooms within the volume,
  and light can travel through the window and doorways. The Mixed point lights have baked GI and the sun updates at runtime.
  Auto exposure (adaptation 0.6, EV up to 17) and AgX tonemapping (contrast 0.9) come from `Assets/Settings/Global Post-processing.asset`.
  Reflection cameras use a fixed exposure while the player's exposure continues adapting.
  In Play Mode, probe captures finish before lighting changes can trigger another update, with a cooldown after completion and a retry if a capture stalls.
  The light is in nits, so the flame materials are brighter copies. The lamp casts shadows. What moves (doors, crates, props)
  neither blocks nor holds traced light, and takes its light from the probes.
- No static object is Batching Static, which neither the surfaces nor the GI allow.
- Playground adds its rendering controls to the pause menu's **Graphics** tab on desktop and in VR. Players can switch procedural surfaces to
  cached textures, pick Full or Super Cheap sky rendering, and toggle dynamic sky reflections. The choices apply
  during play and are saved between visits. The cache preference is saved separately for Mobile and Desktop.
  Reset on Graphics restores the graphics defaults, including the cache preferences for both quality levels.
- Mobile and Desktop use four sun-shadow cascades with splits at 2%, 4% and 8% of a 100 m range.
  Mobile uses Low soft filtering and Desktop uses High.

The demo's `Assets/Scenes/Bootstrap.unity` holds only a `DemoSceneSelector` (`Assets/Demo`), which loads one of the scenes in
`Demo Catalog.asset` next to it and switches between them from a Scenes tab in the settings menu. Scenes of the GI packages and the sky
have no player: they get the kit's, without saving (`Demo Player.prefab`), where their camera stands, and mesh colliders as they are built
or played, so the packages' samples need neither. Each scene says how many storage buffers it needs;
the menu leaves out what the device cannot run and its tooltip says why. A scene can be asked for with `-demoScene "Rooms"` or, on the
web, `?scene=Rooms`. Without either, and with no saved choice, the catalogue starts with Playground. The build scene list is Bootstrap, then the catalogue's scenes.

The demo has two quality levels, shared by all scenes, with their assets in `Assets/Settings`: "Desktop" (Windows, the web and
consoles; not on iPhone) and "Mobile" (Android, iPhone and headsets). Both are Forward+ with 4x MSAA. "Desktop" has four shadow
cascades, soft shadows and shadows from additional lights. "Mobile" has one cascade and hard shadows. Neither has a renderer
feature for exposure: a scene brings its own.

The Mobile renderer is in URP's Tile-Only Mode with the On Tile Post Processing feature in place of the built-in post-processing:
colour grading, tonemapping, vignette and film grain, but no bloom, depth of field or camera anti-aliasing (MSAA stays). URP turns
Tile-Only Mode off in web builds, where the feature samples a texture instead. A camera drawn with it has post-processing on,
or URP adds a final blit that the mode does not allow: the player the demo adds to a scene always has it on. Phone browsers start
on "Mobile" unless the player has picked a level.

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
7. Traced Surface GI on WebGPU, and what else is left of the move to one repository: [Plans/monorepo.md](Plans/monorepo.md).
8. Much later, once Unity 6.7.0 is released: building and publishing the web demo in CI, also in
   [Plans/monorepo.md](Plans/monorepo.md).
