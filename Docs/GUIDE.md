# Level designer guide

How to set up the starter kit's pieces in a scene, organised by domain: what to add, where, and
which Inspector fields to turn for the things people actually want to change. It stays in the
Editor and the Inspector; anything that needs code is in the [scripting guide](SCRIPTING.md).

The sample scene (`Usage samples/Scenes/PlayerDemo.unity`, imported from the Package Manager, or
under `Assets/_Samples/starter-kit` in the demo project) has a working example of everything below. When in
doubt, copy what it does.

## Setting up a project

**Tools > Acurati Starter Kit > Set Up Project** lists where the project's settings differ from what the kit recommends, as
*now → recommended*; hover over one for the reason. Untick what the game should keep, then press **Apply**. Commit the result,
`ProjectSettings/StarterKitSetup.json` included: it remembers what is kept. Run it again after updating the kit.

- **Quality:** the pipeline assets of the quality levels that Windows and Android start on, whatever those are called. The renderer
  assets are left alone. The shadows are set for URP's own shaders and a view over some tens of metres. For a game seen from close
  by, lower the *Cascade Splits*; with surfaces lit by the GI packages, set both shadow biases to 0.
- **Player:** the same for the project's Player Settings and for web build profiles with their own.
- **Web page:** `Assets/WebGLTemplates/AcuratiPwa`. Replace the pictures in its `TemplateData` and the colours in
  `style.css` with the game's; the command never overwrites those. `index.html`, `ServiceWorker.js` and
  `manifest.webmanifest` are the kit's: change them in the kit, or untick them.

**The web build needs WebGPU.** For browsers without it, untick *Web: graphics API*.

**Phones and tablets in the browser** start on the quality level named *Mobile*. Unity has one level for the web on every device, a computer's
as a rule, and that is too much for a phone. Name the light level so, and tick it in the web's column in *Project Settings > Quality*. A game
without such a level starts on the web's own. The player can pick another in the settings menu, and *Reset* brings this one back.

## Setting up a scene

1. Build the level from objects with colliders: a floor to stand on, walls to stop the player.
2. Add a player with **GameObject > Acurati Starter Kit > Player**, or drag in the sample's
   `Prefabs/Player`. Place it where the player should start.
3. Press Play: WASD and the mouse on desktop, Escape for the settings menu.

A scene that needs the settings menu without a player (a title screen) gets one from
**GameObject > Acurati Starter Kit > Settings Menu**.

**Bootstrap scene.** To keep one scene loaded while levels load next to it, put an
**Additive Scene Loader** in a bootstrap scene and set its *Scene* to the level (as listed in the
build profile). With *Skip If Other Scene Open* on, a level opened in the Editor next to the
bootstrap scene is played as it is instead of loading the default one.

### Box rooms from the Room Generator

**Window > Acurati Starter Kit > Room Generator** makes box rooms as plain meshes, with no script of the kit on them: per
room a *Floor*, *Walls*, *Ceiling* and *Outside* object (the outside of its walls, its roof and the underside of its floor,
in *Outside Material* or the wall material), each with a Mesh Collider and Contribute GI ticked. List the rooms (the middle
of the floor's top as *Position*, the inside as *Size*, the thickness of walls, floor and ceiling) and their openings (a
wall, an offset from its middle, a size, and a *Sill* of 0 for a doorway), then press **Generate**. **Add Room East** adds
a room beside the last one, joined by a doorway.

- **Each room is its own:** its floor and ceiling end at its walls, and every wall is a solid with thickness. Rooms side
  by side stand both walls' thicknesses apart, and are generated together: the faces where their walls touch are left
  out, and an opening declared by one room is cut through the other's wall too. Declare a shared opening once.
- **Light maps:** each flat face is a chart of its own in UV1, so a GI bake needs no unwrapping; *Chart Gap* is the space
  between charts, in metres of surface.
- **Again:** Generate replaces rooms of the same name under the same *Parent*, so change the list and generate again.
  With a *Mesh Folder* the meshes are saved there as assets, written over in place; without one the scene keeps them.
- Rooms are aligned to the parent's axes. Put doors, lights and scripts on other objects: a generated room is replaced
  whole.

## Player

The Player prefab holds both rigs, the HUD and the settings menu:

```
Player              rig switching, interacting, holding, screen fade, saving
  Flat Rig          flat-screen body (desktop, joystick, point and click), first or third person
    Model           the body, seen in third person
    Head
      Camera
      Hold Anchor   where held items sit on flat screens
  VR Rig            XR Origin, controllers, locomotion, Teleport Area
  Left Hand Interactor  the left VR hand's interacting; the root's is the right hand's
  HUD
  Settings Menu     with Save and Load in the sample's prefab
```

Both rigs start inactive and the right one is switched on at run time, so leave them inactive in
the prefab. Move the Player, not the rigs.

**Which mode runs** is automatic: VR while a headset is running, the virtual joystick on phones and
touch devices (mobile browsers included), desktop otherwise. Players can change it, to point and
click for instance, with the
*Control mode* setting, which only lists modes the device can use. At start, the **Player Rig
Switcher** waits up to *Xr Start Wait* (3 s) for a headset that is still starting, so a VR session
does not open with a flash of the flat view.

### Movement feel (flat screen)

On **Character Motor** (Flat Rig): *Walk Speed*, *Sprint Multiplier*, *Acceleration* (lower feels
heavier), *Jump Height* (0 disables jumping), *Standing Height* and *Crouching Height*, *Crouch
Speed*, *Eye Offset* below the top of the body, and *Max Pitch* (how far up and down the player
can look).

On **Desktop Input**: *Toggle Crouch* (or hold), *Lock Cursor*, and every binding. Each binding
can be changed in place, or switched to *Use Reference* to use an action from the game's own
input actions asset.

Mouse sensitivity, gamepad look speed, invert Y and field of view are player settings in the
menu, not Inspector fields.

### First or third person

On **Flat Player Rig** (Flat Rig), *View* picks first person (the camera in the eyes) or third
person (the camera behind the body). In third person:

- The body's model shows: the *Body*, a `Model` child of the Flat Rig (a capsule in the sample).
  Replace it with your character; it has no collider, as the Character Controller is the body.
- *Third Person Offset* places the camera from the eyes (right, up, back), turning with the view;
  it comes in when a wall is in the way, keeping *Camera Radius* from it.
- There is no crosshair: on the desktop and with the virtual joystick the player acts on the
  object nearest in front of the body, within *Third Person Reach* (0.9 m), rather than on the
  screen centre. Point and click still taps.
- Cutscenes that place the eyes, such as the bed, are seen from the eyes.

The sample has a *Camera view* setting in the Controls tab to switch while playing. A game would
usually pick one on the rig instead.

### Virtual joystick (phones, tablets, mobile web)

A thumb put down on the left of the screen becomes a stick that walks, and pushing it well past
its ring sprints. A finger dragged anywhere else looks around as a stick does: right turns right and up looks up (*Drag look speed* in the settings). A world-space UI panel takes a touch only where it has something that takes the pointer, so set **Picking Mode** to *Ignore* on all of a sign that is only there to be read.
The player aims with the crosshair. Bottom right the HUD shows jump and crouch, and above them the
action buttons. They are the same buttons as on a keyboard or controller, so an action lands where
the entry's *Button* and the **Interactor Input** put it: **interact** (a target, or **pick up**'s
hand), **use** of the held item (A in VR), **drop**, and **other** (three dots, numbered from the
second). With empty hands interact is by the thumb; with an item in hand use is there and drop
beside it. The prompt under the crosshair names the actions, each with its button's icon. Drop is labelled at the bottom. The prompt has
nothing to tap. Keep the **HUD** in the player.

While something can be done with the held item on the target ("Light stove" with a lit candle, see
[Buttons](#buttons)), the card shows only that, it takes the place by the thumb, and drop is the
only other action button.

On **Virtual Joystick Input** (Flat Rig): *Stick Radius* (pixels on a screen whose shorter side is
1080), *Dead Zone*, *Sprint Distance* (in radii; 0 never sprints) and *Stick Area* (the part of the
screen's width, from the left, that becomes the stick). A Flat Rig without the component gets one
with the defaults at run time; add it to change them. *Jump Height* 0 on the **Character Motor**
removes the jump button. The stick and buttons are styled by the `lsk-hud__stick`,
`lsk-hud__knob` and `lsk-hud__touch-button` classes in a skin, and a skin swaps an icon by giving
`lsk-hud__icon--pick-up`, `--interact`, `--use`, `--drop` or `--other` another `background-image`.

To try it in the Editor, open the **Device Simulator** (the Game view's *Simulator* mode) and pick
a phone.

### Point and click (web, mobile)

On **Point And Click Input**: *Drag Threshold* (how far a press moves before it is a look-drag
rather than a tap), *Max Tap Duration*, *Tap Layers*, *Max Walkable Slope*, *Arrival Distance*,
and an optional *Destination Marker* (a scene object or a prefab) shown where the player walks to.

The player walks along a **NavMesh** when one is baked, and in a straight line otherwise — bake
one for any level with obstacles. *NavMesh Snap Distance* is how far off the NavMesh a tap may
land and still be walked to. Tapping an interactive object walks into reach and selects it; its
actions appear as buttons.

### VR

**Project setup**, once per project:

- Project Settings > XR Plug-in Management: enable a loader (OpenXR) on the PC and Android tabs.
- Under OpenXR, enable an **interaction profile** for the controllers (for Quest: *Oculus Touch
  Controller Profile* and *Meta Quest Touch Plus Controller Profile*) on both tabs. Without one
  the headset tracks but the controllers do nothing.
- Recommended: install **XR Composition Layers** and enable OpenXR's *Composition Layers Support*
  on both tabs. The HUD and menu then look sharper and stay smooth when the game runs below the
  headset's refresh rate (see [HUD in VR](#in-vr)).

**Scenes need no VR setup.** Every collider that does not move (no Rigidbody) and is not part of
an interactive object becomes ground the player can teleport onto; walls are in the list but too
steep to land on. On **Xr Teleport Surfaces** (VR Rig > Teleport Area): which *Layers* count, and
*Max Slope* (30°). Put a collider on *Ignore Raycast* to keep it out.

**Controls**: hands do not act at a distance. Each hand acts on the object it is near, marked
with a small dot: its trigger runs that object's action, A (right) or X (left) uses the item in
that hand, B or Y runs an *Other* action. The grip grabs and throws: what the hand touches
first, and otherwise what a short ray (blue over something grabbable) points at, up to 1.5 m
away, so a standing player can take things off the floor. The ray also presses menu buttons.
The left stick walks, the right stick turns; pushing the right stick forward aims a teleport
arc, letting go jumps, pulling back cancels. Players pick teleport or walking, and snap or smooth
turning, in the VR settings. An item held on a flat screen is let go when the player switches to
VR.

To tune it:

- **Xr Locomotion** (VR Rig): *Aim Threshold* and *Release Threshold* (how far the stick must go
  forward to aim, and how close to centre it must come back to jump), *Blink On Teleport*, and the
  landing ring's *Reticle Color* and *Reticle Radius*. To use your own landing marker instead,
  assign it as the *Reticle* on the Teleport Interactor's line visual, modelled flat.
- The **Locomotion** child's providers: anything the settings don't cover, such as strafing,
  flying, gravity or the blink duration (*Delay Time* on the Teleportation Provider).
- The **Teleport Interactor** (under the right controller): arc speed and colours.
- **Xr Pointer Cursor** (each controller): *Angular Radius* and *Color* of the pointer dot.
- **Xr Player Rig** (VR Rig): *Grab Distance*, how far the rays grab (1.5 m), *Menu Distance*,
  how far they reach while the menu is open (5 m), and *Hand Reach*, how near a hand an object
  must be to be acted on (0.15 m, to its surface). The dot that marks it is the **Xr Reach
  Cursor** added to each controller at start.

VR can be tried in the Editor without a headset by forcing the mode from code (see the scripting
guide); the head then sits at a fixed 1.6 m, which is enough to check UI placement.

### Vehicles

In a game where the player drives (a kart, a boat, a tank), the player is a camera that chases the
vehicle and the controls that drive it. The kit provides those two. The vehicle itself, and the
script that moves it, are the game's.

Select the vehicle's root (the object with its Rigidbody) in the Hierarchy and choose
**GameObject > Acurati Starter Kit > Vehicle Player**. With nothing selected the player is made
without a vehicle: drag the vehicle's root to *Body* on the **Vehicle Rig** afterwards.

```
Vehicle Player      rig switching, screen fade
  Vehicle Rig       the chase camera's settings and the driving controls
    Camera
      Hold Anchor   where a held item would sit
  Settings Menu
```

The Vehicle Player is not placed under the vehicle, and it does not matter where it stands: the
rig puts the camera behind the *Body* every frame. It has no HUD and no walking body. It brings
the camera and the Audio Listener, so delete the Main Camera a new scene comes with. Press Play
and the camera follows the vehicle; the vehicle moves once the game's script reads the
**Vehicle Input** (see the scripting guide).

On **Vehicle Rig**:

- *Body*: the vehicle's root. Its origin is where the vehicle stands, and its forward where the
  camera looks. A Rigidbody on it gives the speed.
- *Distance* and *Height*: where the camera sits, behind and above the body's origin.
- *Look Ahead* and *Look Height*: the camera looks at a point this far in front of the body and
  this far above its origin. More *Look Ahead* shows more of the road and less of the vehicle.
- *Position Damping*: how lazily the camera swings round behind the vehicle when it turns, and
  follows it over bumps and jumps, in seconds. 0 keeps it rigidly behind. The camera never falls
  back at speed, whatever the value.
- *Rotation Damping*: how lazily the camera turns towards the point it looks at.
- *Field Of View*, *Field Of View At Speed* and *Full Speed*: the view widens from the first to
  the second as the vehicle goes from standing still to *Full Speed* (metres per second), which
  reads as speed. Set both the same for a fixed view. *Field Of View Damping* smooths the change.
  The *Field of view* setting in the menu is the walking player's and does not apply.
- *Obstacles* and *Camera Radius*: the camera comes in towards the vehicle when something on
  these layers gets between them, keeping the radius from it, and goes out again smoothly. Leave
  other vehicles out of *Obstacles* (give them a layer of their own), or a car behind pushes the
  camera in. *Nothing* switches it off.
- *Camera* and *Hold Anchor*: the rig's own children; leave them.

On **Vehicle Input**, every binding can be changed in place, or switched to *Use Reference* to use
an action from the game's own input actions asset:

| Action | Keyboard | Gamepad |
| --- | --- | --- |
| *Steer* | A and D, left and right arrows | left stick |
| *Throttle* | W, up arrow | right trigger |
| *Brake* | S, down arrow | left trigger |
| *Use* (a pickup, a horn) | Space | left face button (X on Xbox, Square on PlayStation) |
| *Reset* (back on the track) | R | top face button (Y, Triangle) |

The controls read nothing while the settings menu is open. There are no on-screen driving controls
for touch devices yet.

**Walking and driving in one game.** Keep the walking Player, and give the vehicle a Vehicle Rig
of its own that is not in the **Player Rig Switcher**'s *Rigs* list: build one with the menu item
above and move its Vehicle Rig out, or add **Vehicle Rig** and **Vehicle Input** to an object with
a camera below it. Leave that object inactive. The game's script puts the player into it and takes
them out again (see the scripting guide).

**Split screen.** Each player gets a Vehicle Rig with its camera and Vehicle Input, and none of
them is under a Player Rig Switcher, which is for the one player of a single-screen game. Set each
camera's *Viewport Rect*, keep one Audio Listener, and let the game's script give each Vehicle
Input its player's gamepad.

## Settings menu

Opens with Escape, the gamepad's Start, the left controller's menu button, or the Menu button in
the corner with the virtual joystick and in point-and-click mode. Escape does not open it while a choice offers an option marked
*Escape Picks It*: that option is picked instead. On the **Settings Menu**:

- *Title*, and whether the Quit and corner Menu buttons show.
- *Pause While Open*: untick for multiplayer games.
- *Toggle*, *Previous Tab*, *Next Tab*: the bindings, changeable like the movement bindings.

It has a tab per category and a row per setting, built automatically from the registered
settings: a new game setting appears without any UI work.

**In VR** the menu floats in front of the player when it opens. *Vr Width*, *Vr Distance* and
*Vr Height* place it, *Vr Resolution* sharpens or softens its text. The controllers press it even
through walls; it uses the built-in **UI** layer for that, so **keep level geometry off the UI
layer**.

**In Playground**, the **Graphics** tab includes extra controls on Quest and desktop.
*Cache surface textures* replaces procedural shading with generated textures as they become ready.
It uses texture memory. Surfaces with **Baked GI** ticked keep reading the baked light.
Caching defaults to on for Mobile quality and off for Desktop.
Each quality level remembers its own choice. *Sky mode* offers Full and Super Cheap. Super Cheap draws one cloud layer
and omits stars. *Dynamic sky reflections*
controls updates to the sky reflection cubemap. Settings apply during play and are saved. Use
**Reset** on the Graphics tab to restore all graphics defaults. The scene's **Dynamic Sky** object
holds the **Playground Performance** component that registers these controls.

Playground uses the **Dynamic Sky** prefab from the package's **Sky** sample. Set its date, weather and speed on the scene
instance to give each scene its own sky. **Day Length Minutes** sets the duration of a day at **Clock Speed** 1.
Increase **Clock Speed** to speed up the day cycle, clouds and weather together. Set it to 0 to pause all three.
Turn off **Drive Ambient** to restore the scene's previous ambient lighting.
The **Moon** light switches itself off while the sun outshines it.

Playground's sun uses four cascades over 100 m and overrides soft shadow filtering to Low.

## Switching GI in Playground

Open `Assets/Playground/Playground.unity` in the demo project. In Edit mode select **Global Illumination**
and choose **Solution** in the **GI Selector** Inspector. Choose **URP** for a baseline with no custom GI.
Use **Select** to open the chosen system's own Inspector. Keep the two children under the selector and
switch with the dropdown so the materials and active volume stay together. Save the scene to keep the choice.
**Demo > Add GI Selector** selects it again, and adds the volume of a solution it lacks. In another demo scene the same command sets it up from
scratch or keeps one existing standalone GI volume at the scene root. Check the new volumes' bounds before baking.

The scene file holds only the choice and the original materials. The selector puts on copies of the Lit materials with the chosen
solution's shader when the scene is opened, and takes them off while it is saved, so a switch changes only a few lines of the file. The copies, named after the
solution, cannot be edited. Edit the original material asset, then click **Refresh materials** to pick up edits or newly added renderers.
Unlit, flame and other custom shaders keep their own lighting. Procedural Materials keeps its surface types
and material exceptions. Texel Linked GI uses generated textures with its own Lit templates
so that its surfaces read its light even on Mobile. These templates take precedence over the texture cache setting. With **Per Pixel Surfaces** on, the surfaces that have
light texels are drawn per pixel instead: sharp at any distance, without contact occlusion. Moving objects keep the textures, and so does everything
where textures are cached, as on Mobile. The surfaces' mean colours differ a little between the two, so press **Bake** after switching, and **Refresh materials** after a bake that adds objects.

Each child keeps its own data. After geometry changes, select
Baked GI and **Build Geometry** then **Bake**. Select Texel Linked GI and **Bake**: it stores how the surfaces
see each other, not their light, so lights and doors can change without another bake.

Texel Linked GI needs its rooms and openings stated: [Texel Linked GI](#texel-linked-gi).

Switching alone does not rebuild data. The sky, lights and exposure are shared across solutions.

## Playground's cabin, cellar and shed

Three prefabs made by code: **Demo > Build Cabin Prefab**, **Build Cellar Prefab** and **Build Shed Prefab**. Each writes over hand
edits to its prefab, so change the numbers in its builder (`Assets/Demo/Editor`), or keep what you add beside the prefab in the
scene, as the cellar's **Stores** are. Bake the light again afterwards and save the scene.

- **The rug** has a **Slide Aside**: how far it goes, its turn and its time, and the colliders it uncovers. The entries of its
  Configurable Interactable say when it may be moved.
- **The hatch** is a **Door** lying down: its root turned 90 degrees about X, so that it turns about its hinges. Its *Open* entry has the
  condition *Slide aside / Is aside* and the requirement *Actor / Stands on*, expected off.
- **The ladder** has a **Ladder** component. Move its **Top** and **Bottom** children to change where the player comes to stand, and
  **Climb Top** and **Climb Bottom** for the way in between. It can be climbed while its **Hatch** is open.
- **The far door** cannot be unlocked: its Lock asks for *Missing Key*, which is not in the world. To open it, dig what is behind it, and
  put a Key into the scene and into the Lock's **Key** field.
- Doors that let light into a dark room belong in **Onto The Dark** of the Playground Performance component on **Dynamic Sky**, so that
  the exposure keeps up with them.

## Baked GI rooms and portals

### Generate box rooms in the demo

Use **GameObject > Demo > Room**. Keep the shells axis aligned at unit scale. Leave the sum of
the two wall thicknesses between their inside faces. Declare a shared opening on just one side.
Tick **Door** for a switched door. Leave it clear for a passage or window. Openings on a wall
must fit inside it and have disjoint horizontal spans.

A hole in the floor, such as for a hatch, goes in **Floor Holes**: x and z from the middle of the room. What it leads to
is yours to set up: a hatch, and a Texel Linked GI Opening that faces down (**Kind** *Door*, **Outward** 0, -1, 0). Its
**Point** is then the middle of one edge, and it reaches from there along the object's forward. Leave the object upright.

For a layout made entirely from scene shells, enclose them in one Baked GI Volume. Select a shell
and press **Rebuild Rooms and Set Up Baked GI**. This replaces the volume's room and portal lists
from the shells. Repeat after changing openings or moving rooms. Then **Build Geometry** and
**Bake** on the volume. A door or window facing no neighbour connects to the exterior.

For mixed or manually edited layouts use **Rebuild Rooms** and maintain the lists yourself.
Neither action rebuilds a shell in a prefab instance or in Prefab Mode: **Demo > Build Cabin Prefab**
makes the cabin's. Both actions regenerate the **Model** children, a mesh per material, so keep
hand-authored objects elsewhere. Existing scenes and prefabs keep their geometry until rebuilt.

### Define rooms by hand

The Baked GI **Rooms** sample shows seven rooms, two switched doors, four open passages and two windows.
Use automatic discovery by leaving **Explicit Rooms** empty, or define the entire volume as follows.

1. Add **Baked GI Room** to one object per room. Fit its box to the inside faces of walls, floor and ceiling.
   Add connected **Extensions** in local space for an L shape. Keep boxes axis aligned and inside the volume.
   Different rooms can touch but their interiors must be disjoint.
2. Drag each room once into the volume's **Explicit Rooms** list. References determine identity. Names can
   repeat. Space left outside the listed interiors and openings counts as exterior, including accidental gaps.
3. Add each opening to **Portals**. Set **From** and **To**, or leave **To** empty and tick **To Exterior**.
   Point the opening from the first side toward the second. Use **Door** for a Baked GI Switch. For an
   always-open passage or window use **Passage** instead. Place an empty transform at the bottom centre,
   point its blue axis through the wall and enter width, height and wall depth in metres.
4. Fix any layout errors, then **Build Geometry** and **Bake**. Use [the room diagnostics](#inspect-room-ownership). Portals describe openings. The meshes
   must still close the walls. A floor or wall can span rooms. The builder splits its lighting charts and
   generates the required render mesh while preserving the original. Expect zero shared charts and mixed
   pixels in an explicit layout. Rebuild and rebake after changing boundaries, connections or fitted meshes.

When geometry needs cutting, the builder logs one warning. Expand **Built geometry > Cut meshes** on the
volume to locate each renderer and compare source and generated vertex counts. A shared floor is a normal
reason for cuts. To reduce them, give each room its own lightmap UV island with separate vertices at the
boundary. Simply adding an edge while keeping its vertices shared still requires a split. Keep material UVs
continuous where the texture should match. Keep the Editor geometry file and lighting bake together in
source control. The player build copies cut meshes into its scene. The lighting bake contains no cut meshes.
The Editor regenerates its local preview cache under `Library/BakedGI` when needed. You can delete
that folder with Unity closed. Keep both tracked `.bakedgi.bytes` files. If you rebuild geometry
and the lighting preview switches off, run **Bake** to match the new geometry. Prefab Mode leaves
scene lighting previews off. Check the lit result on the instance in the scene.

### Bake only what changed

**Bake Changes** on the volume traces only what changed since the last bake on this machine, and gives the same
result as **Bake**. **Preview Changes** lists what it would trace first.

- Changing a lamp's colour or intensity traces no light. Moving, adding or retargeting a lamp traces that lamp.
- Moving a switched door traces the passes with it shut. Rebuilt geometry, another ray count or an updated package
  trace everything, as **Bake** does.
- What is kept lives under `Library/BakedGI` and is not shared through source control. **Bake** refills it.
  Shadow masks are kept per lamp, and putting the file together takes as long as before.

To return to automatic discovery clear **Portals** and **Explicit Rooms**, check **Switches** and rebuild
and rebake. Enabled room components still guide discovery. Remove or disable those hints for fully automatic rooms.

### Inspect room ownership

Select the volume and expand **Room and chart diagnostics**. Choose a view under **Inspect geometry**.
Stale geometry shows the last build with a warning. Shift-click a sample stroke to see its renderer,
chart, owning room and tracing cell. Use **Frame sample** and orbit when strokes overlap.

- **Ownership**, **Charts** and **Exterior** show saved assignments. **Atlas Density** shows refinement.
  **Portals** shows switched and permanent openings with an arrow facing out.
- **Conflicts** marks mixed pixels, invalid owners and missing interior probes in red. Amber shows
  other samples on shared charts. Use **Next suspect chart** and inspect both sides of the wall.
  Whole-scene tracing can be valid even when a surface belongs to one room.
- With a matching bake, **Source** shows one unit response and **Shadow Mask** shows one lamp's
  visibility. Compare open and closed doors. These views sample the texel origin, which can differ
  from other refined pixels. **Door** highlights stored dependencies. **Stored Variants** counts
  light terms per block and cannot tell you how long baking took.
- **Source** also shows **Bake time**: the last bake on this machine, for the passes that traced that source.
  Sources traced together share their passes, so the even share is an estimate. The volume shows the whole bake's
  **Last bake took**. Both say when there is no time or it was measured for another bake.

## Texel Linked GI

Bounced light for static rooms from lights that move, switch and flicker, and through doors that swing. The bake stores how the
surfaces see each other, never the light itself, so lights, the sky and doors can change at any time without another bake. The package's **Rooms** sample
shows seven rooms with lamps, a sun, two doors and a flashlight (F switches it, L the lamps), and Playground uses it in the demo.

### Setting it up

1. **Geometry.** Tick **Contribute Global Illumination** on what does not move, give it lightmap UVs, and use the shader **Texel Linked GI/Lit**
   (URP Lit, with the same properties). URP Lit, Shader Graph and other shaders that read lightmaps get the light too, without contact
   occlusion, Reflections Follow Light, and the fix for bright specks at edges with MSAA. Without Reflections Follow Light, smooth surfaces mirror the bright sky even in a closed, dark room: give the room a reflection probe or the material little smoothness. And things that move need Texel Linked GI/Lit to take a room's light. The UVs need no margins, as the bake moves the faces apart. Leave **Batching Static** off: such a renderer gets no bounced light. In the demo the [GI Selector](#switching-gi-in-playground) puts the shader on.
2. **Volume.** Add a **Texel Linked GI Volume** and set its **Size** so that its box holds the level.
3. **Rooms.** Add a **Texel Linked GI Room** per room and fit its box to the inside of the walls, floor and ceiling. Use **Extensions**
   for an L shape. What no room holds is outdoors. Ground may run on under a house whose rooms have floors of their own: hidden by them, it
   keeps the large texels of the outdoors.
4. **Openings.** Add a **Texel Linked GI Opening** to every doorway, window, passage and hatch: the middle of its bottom edge, the direction out through
   the wall, its width and height, and the wall's depth. Light reaches the next room only through an opening.
5. Press **Check Geometry** on the volume and mend what it lists (below). Then save the scene and press **Bake**.
6. If the volume asks for it, press **Fix the Project Settings**: other shaders need lightmap encoding High and the lightmap variants kept in builds. It keeps only **Baked Non-Directional** when Lightmap Modes were Automatic: if scenes of yours have Unity's own baked lightmaps, tick the modes they use too, under **Project Settings > Graphics**.

In the demo, a Room Shell states its own room and openings when its rooms are rebuilt, or with **State Room to Texel Linked GI**, which leaves its walls as they are.

### Doors

Set the opening's **Kind** to **Door** and list the door's renderers under **Leaf**. Its **Open** goes from 0, shut, to 1, open, and has to follow the door as it swings.
In the demo add **Door Opening** beside it and choose the door; elsewhere a script sets it ([scripting guide](SCRIPTING.md#texel-linked-gi)).
Bake once: the same bake serves the door open, shut and between.

### Lights

- **Which lights bounce:** every directional, point and spot light whose **Indirect Multiplier** is above 0. Set it to 0 for a light whose bounce
  nobody would miss. Cookies do not show in the bounce.
- **What costs:** a light that stands still costs almost nothing, and switching it is cheap. A flickering one keeps the bounce at work, unless it is held steady (below). A moving one,
  and one within reach of a swinging door, is drawn again every frame, a point light more than a spot. So give lamps and candles no longer **Range** than they need.
- **Candles and fires:** add **Texel Linked GI Steady Light** to the flame's light and set its **Intensity** to the flicker's mean, *Base Intensity* on a **Flame Flicker**. The flame still
  flickers on screen, and its bounce stays even and costs nothing while it burns. Leave it off a light that is dimmed: its bounce would not follow.
- **Shadows on screen** are still URP's. A lamp without shadows shines through walls directly, though its bounce does not.
- **Glowing surfaces** light the room with their material's emission as it was at the bake. To dim or flicker them, list them in a
  **Texel Linked GI Emission** and change its **Scale**. Bake again after adding one.
- **The sky** comes in through the openings and follows the scene's ambient light, also as it changes over a day.

### Things that move

Objects that move, and those too small for light texels, take the light of the room they stand in when they use Texel Linked GI/Lit, and on the sides that face a door, a window or a passage the light from beyond it.
Outdoors they take the sky's, and before an opening also what the walls and the ground there send back. If one takes the wrong room's, because its middle lies in a wall or outside, give its renderer an
**Anchor Override** inside the right room. Place it close to where the object stands, as the light is taken there: one anchor in the middle of a room lights what lies by the window as if it hung in the middle.
They do not bounce light or shade the bounce themselves.

### Reflections

Smooth metal and glass show what a reflection probe near them holds. Add a **Reflection Probe** to each room, fit its box to just outside the walls, tick **Box Projection** and set its
**Type** to **Custom** with no cubemap. In Play mode the volume renders it, and again when the room's light has changed, such as by a lamp, a door or the sun. In Edit mode it stays empty, so metal
near it looks black there. The quality level needs **Realtime Reflection Probes** on (Project Settings > Quality).
Clear **Capture Reflection Probes** on the volume to do without.

### Geometry that does not leak

**Check Geometry** lists the surfaces that show light from another room, such as a floor that runs on under a wall, and those that waste texels
outdoors. Click one to see it: every purple square is a texel that picks up another room's light.

- **Cut At Rooms** beside a surface splits it into an object per room. The original stays, switched off, with its colliders. Bake again afterwards.
  Undo takes it back; later, use **Restore Uncut Surface** on the pieces' parent, or **Cut Again** there after a wall has moved.
- Build new rooms with a floor and ceiling of their own, and walls as closed boxes with thickness. The
  [Room Generator](#box-rooms-from-the-room-generator) makes them so.

### Adjusting it

| On the volume | What it does |
| --- | --- |
| Texel Size, Exterior Texel Size | How fine the bounce is, in rooms and outdoors. Smaller costs more in the bake and while the light changes. A renderer's **Scale In Lightmap** changes it for that object: 0.25 on far ground gives it texels four times as wide. Outdoors, keep the ground apart from the rooms' floors, and ground that lies far off apart from the ground beside the house |
| Link Budget | The most connections a texel keeps to what it sees. Fewer cost less and are less exact |
| Filter Light | Evens out blotches between neighbouring texels |
| Reflections Follow Light | Dims the reflections in dark rooms, so that they do not mirror the bright sky |
| Contact Occlusion | The dark line where things meet. **Occlusion Radius** is its width and needs a bake; **Occlusion Strength** and **Occlusion On Direct Light** do not |

The texel sizes, Link Budget, **Rays Per Texel** and **Smoothing** take effect at the next bake; the rest at once.

On Quest, reading the light costs more than updating it: try it without Contact Occlusion and Reflections Follow Light first.

### When to bake again

After moving, adding or removing static geometry, rooms or openings, and after changing a static material's colour or glow. Not for lights, the sky or doors.
The volume says when the scene no longer matches its bake, and when an update of the package needs a new one. Keep the `.texellinkedgi.bytes` file beside the scene in source control.

## HUD

Shows a crosshair on desktop, compact action prompts beside the crosshair, with the target name, optional description, and drop action at the bottom. The HUD shows a binding or tap button for each
action, and short message cards (from *Show message* actions, for instance). On the HUD's
**Player Hud**: *Show Crosshair*, *Show Description*, and *Max Messages* on screen at once.

### In VR

The HUD floats ahead of the player and follows the head once it turns away, with a prompt per
hand: the left hand's on the left, the right hand's on the right. On the Player Hud:
*Vr Width*, *Vr Distance* and *Vr Height* place it, *Vr Follow Angle* is how far the head may turn
before it follows, *Vr Ui Scale* how much larger than on screen it is drawn (1.6 keeps text
readable), and *Vr Resolution* sharpens or softens it.

With XR Composition Layers set up (see [VR](#vr)), the HUD and the menu are drawn by the headset
as overlay layers; otherwise as panels in the scene. Both work. Each logs which way it is drawn,
and why, when it appears — check the Console if the HUD looks blurrier than expected.

## Skins

The HUD and the menu are skinned together by a **UI Theme** asset. Two come with the kit, in
the package's `Runtime/Resources/Acurati.StarterKit/Skins`:

- **Fantasy**: dark carved wood, parchment text, gold frames, storybook fonts.
- **London detective** (1880s): cream paper, black ink, oxblood and brass, old-print fonts.

Assign a theme to the *Theme* field on the HUD and the Settings Menu; left empty, they follow the
game's current skin. The sample's Graphics tab has an *Interface skin* setting that switches
between them live.

To make your own: **Assets > Create > Acurati Starter Kit > UI Theme**, give it a style sheet, and
optionally a font. Most reskins only change colours, with one rule in the sheet:

```css
.lsk-ui { --lsk-accent: rgb(255, 170, 60); --lsk-panel: rgba(30, 20, 10, 0.85); }
```

The other colour names (`--lsk-text`, `--lsk-panel-border`, `--lsk-row`, ...) are in the kit's
`Common.uss`; a shipped skin's `.uss` is a good starting point. Don't edit the kit's own sheets.
The shipped fonts each have a licence file (`OFL.txt`) that must ship with them.

## Interactive objects

### Building a prop

Every prop is a **logic root** with a **`Model` child**, so the model can be replaced by another
prefab without touching the setup:

```
Candle            Configurable Interactable, Rigidbody, Flame, Grab     (scale 1)
  Model           Mesh Filter, Mesh Renderer, Capsule Collider
  Flame           the effect the Flame component switches on and off
Pressure Plate    Box Collider (trigger), Interact On Trigger
  Model           Mesh Filter, Mesh Renderer
Cupboard Door     Door, Configurable Interactable                       (the root is the hinge)
  Panel           Mesh Filter, Mesh Renderer, Box Collider
```

- Scripts, the Rigidbody and trigger volumes go on the root, at scale 1. A
  [touch area](#touch-in-vr) is the exception: it marks one spot on the object, so it is a child
  of its own.
- The mesh and its solid colliders go on the `Model` child, scaled as the mesh needs.
- Never put scripts on the object with the Mesh Renderer and solid collider, prototype cubes
  included.

To give a prop another look, replace its `Model` child.

### Making it interactive

Add a **Configurable Interactable** to the root and fill in its *Display Name* and *Description*
(shown on the HUD). Then add **entries**, one per action the player can choose:

- **Label**: the action's name on the HUD ("Open", "Light stove").
- **Button**: which button runs it (see [Buttons](#buttons)). Leave it on *Auto*.
- **Run On Touch**: runs, with no button, when an item touches the object's touch area; in VR
  that is then the only way (see [Touch in VR](#touch-in-vr)).
- **Conditions**: when the entry exists at all (the stove is not lit yet).
- **Requirements** and **Hint**: what it needs to work (a lit candle in hand). While a
  requirement is missing, an entry with a hint is shown dimmed, and choosing it shows the hint as
  a message ("I need something burning to light it with."). Without a hint it stays hidden until
  it would work. Players can turn dimmed actions off with the *Show actions you cannot do yet*
  setting.
- **Actions**: what happens, in order.

Conditions, requirements and actions are picked from a menu of parts. Each part has a **Target**:
*this object*, the *held item*, the *aimed object* (what the player points at), the *actor*, or a
*specific* object you drag in. Tick **Expected off** to invert a check ("no lit flame in hand").
A target that lacks the component counts as the check failing, so with *Expected off* it passes:
"no lit flame in hand" also holds with empty hands.

Parts that come with the kit:

| Menu | Parts |
| --- | --- |
| GameObject | *Set active* (enable, disable or toggle objects), *Is active* |
| Feedback | *Show message* |
| Interactable | *Set description* (the fireplace goes from "Cold." to "Warm.") |
| Held item | *Is holding*, *This is held*, *Drop*, *Use up* |
| Actor | *Is the player* |

*Set active* covers any prop whose state is "a child is on or off": a lamp's light, a stove's
fire, an open version of a model. Only when the state is more than that does it need a component.

The sample adds parts for its components (see [Doors, locks and explosives](#doors-locks-and-explosives)):
*Door* (*Is open*, *Is moving*, *Set open*), *Lock* (*Is locked*, *Held key fits*, *Unlock*),
*Destructible / Is intact*, *Explosive* (*Is armed*, *Is stuck*, *Place held*, *Light fuse*),
*Flame* (*Is lit*, *Set lit*).

A label that depends on state is two entries with opposite conditions: "Open" when closed,
"Close" when open.

Some behaviour is a component instead of entries, because it recurs on many objects or needs
code: **Grab** (below), and in the sample the bed's **Sleep**, a cutscene that lays the player
down at its *Lying Pose* and stands them up at its *Stand Pose*. Components come after the
entries, and have the same *Button* field.

### Buttons

Each button does one kind of thing, so a key keeps its meaning wherever the player is:

| Button | Keyboard | Gamepad | VR | Runs |
| --- | --- | --- | --- | --- |
| **Interact** | E, left click | West | that hand's trigger | an action on what the player aims at (in VR: what the hand is near): pick up, open, read, and with the held item on it: light the stove with the candle |
| **Use** | R | RB | A, X | an action of the held item by itself (in VR: the item in that hand): eat the food |
| **Drop** | Q | North | the grip | letting go of the held item |
| **Other** | F | LB | B, Y | an action set to Other, or a second one whose button is taken |

In VR each hand has its own target, held item and buttons: the right hand's trigger, A and B, the
left hand's trigger, X and Y.

With *Auto*, an action takes its button from where it is offered: Interact on the object the
player aims at, Use on the held item. An entry on an item that works both lying down and in hand
moves between the two. A second action that wants a button already taken goes on Other, and a
third gets no key. The HUD lists the actions in the order of the bindings below (E, F, R, Q),
each with its key.

**With the held item on the target** (flat screens): an action that can be done only because the
player both holds the item and aims at the object goes on **Interact**, whichever of the two its
entry is on, and takes it before the target's own actions, which move to Other meanwhile. With the
candle in hand, E on the unlit stove is *Light stove*; with the key at the locked door, E is
*Unlock door* and F the dimmed *Open*. What the held item does by itself stays on Use. There is
nothing to tick: an entry counts when it works now and would not with empty hands (the target's
entries) or without that target (the item's). So give such an entry a condition or requirement
that says what it needs; one that works anywhere stays an ordinary action. While something is
missing, the action stays dimmed on its usual button.

When many items would do (any flame lights a fire), put the entry on the target; when the item is
what is special (this key, these explosives), put it on the item.

Set *Button* to keep a drastic action off Interact: the sample's *Place explosives* is set to Use,
so E still opens a door with the explosives in hand.

Set *Button* only to move an action off its usual button. A pickable note with a *Read* entry
offers Read and Pick up, both on Interact; Read comes first, as entries come before components,
so Pick up lands on Other. Set Read to *Other* and Pick up keeps E.

Change the keys, or add a binding, on the Player's **Interactor Input** (the *Left Hand
Interactor* has its own, for the left VR hand): each binding is an input and the button it
presses, and a second binding for a button takes that button's second action. Both list both
controllers' buttons; each keeps its own hand's at start, and only the right hand's takes the
keyboard, mouse and gamepad.
On the **Interactor**: *Reach* (3 m, from the eyes to the nearest surface), and which *Layers* and
triggers can be aimed at.

### Touch in VR

In VR held items act at close range: the player lights a fire by holding the candle into it,
not by pointing it at the fire and pressing a button. For that, an object gets a **touch area**,
and the entries that happen on contact get **Run On Touch**:

1. Add a child named *Touch Area* (or *Keyhole*, ...) with a **Box Collider** set to *Is
   Trigger*, and a **Touch Area** component. Shape the box like the spot that counts: the fire bed
   on top of the fireplace, not the whole fireplace.
2. Tick **Run On Touch** on the entry, on the touched object ("Light fire") or on the held item
   ("Unlock door" on the key).

In VR such an entry is then touch only: it is no longer offered on a button, so pointing a lit
candle at the fireplace offers nothing. On flat screens it stays on a button, Interact, as it takes
the held item. When a held item enters the area, its touch entries and the object's run as if the
player had aimed at the object and pressed the button: the item is the *held item*, the object the
*aimed object*. Conditions and requirements still decide, so a cold candle does nothing, and a
touch that does not work shows no hint.

On the **Touch Area**:

- *Loose Items*: items nobody holds count too, thrown, dropped or knocked in: a burning candle
  tossed into the fire lights it, in every mode. The item counts as the held item for the
  object's entries; its own entries (about using it in hand) do not run. Tick it for a fire, not
  for a keyhole.
- *Flat Screens*: held items count on flat screens too. Off by default, as there the held item
  moves with the camera and would touch things in passing.

Use it where the contact itself shows what the player means: a flame in the fire, a key in the
keyhole. Keep the area small where an accidental touch would matter, and leave actions that are
drastic or cannot be undone on their button. Tick Run On Touch only on entries whose object, or
the object they are used on, has a touch area: in VR nothing else can run them.

The sample's fireplace and stove light from a burning candle held or thrown into them, and every
`DoorLocked` door has a *Keyhole* by its brass lock plate that the key unlocks.

### Items that can be picked up

Add **Grab** and a **Rigidbody** to the root. On flat screens the player picks it up with Interact
(E) and lets go with Drop (Q); while it is held, E uses it on the target and R by itself. In VR
they grip and let go. Turning the Grab component off makes an item unpickable (an armed charge does
this).

**How it sits in the hand**: give it a child transform placed where the hand holds it, and assign
it as Grab's *Grab Anchor*. Its blue (forward) axis points away from the hand, its green (up)
axis up. The sample's candle has its anchor low on the wax so it stays upright; the key has its
anchor at the bow, turned so the blade points forward. Without an anchor the item is held at its
origin on flat screens, and where the hand took it in VR. To change the grip, move or turn the
anchor in the prefab.

**Held or in the world** is a condition: an entry on a pickable item applies in both unless
*Held item / This is held* says which. An entry on a held tool can act on what it is pointed at
(the *aimed object* target); see [Buttons](#buttons) for the key it gets.

### Put tool actions on the tool

The sample's cellar door can be opened with a key or blown open, and the door knows neither. The
door has a **Lock** and a **Destructible**, and one *Open* entry that requires "not locked" with
the hint "It's locked". The **key** carries *Unlock door* (when held, and aimed at a lock it
fits), the **explosives** carry *Place explosives* (when held, and aimed at something intact and
destructible). With the key in hand at the door, E is *Unlock door* and F offers *Open* (dimmed, as
it is locked). Any other door works with the same key and explosives, and a new tool never means
editing doors.

Blowing it open takes two steps, so that nothing drastic happens by accident:

1. **Place the charge.** In VR, hold it against the door: it sticks where it touches (the door's
   *Touch Area* covers the panel). On flat screens, aim at the door and press R. A stuck charge
   is harmless; take it again to pull it off.
2. **Light the fuse** with something burning: in VR, hold the lit candle to the fuse on top of the
   charge, or throw it there (its *Fuse* touch area takes loose items); on flat screens, aim at
   the charge with the lit candle in hand and press E. A lit charge can no longer be taken.

### Doors, locks and explosives

The sample's components, with their prefabs:

- **Door**: swings around its *Hinge* (its own transform by default) by *Open Angle* over
  *Duration*. A door's root is its hinge, on the floor: place it at the hinge side of the opening.
- **Lock**: *Locked* at start, and the *Key* that fits (empty: any key).
- **Destructible**: the *Intact* object (usually the Model) is swapped for the *Broken* one
  (rubble) when it blows; *Charge Point* is where a charge sticks when not placed by aiming.
- **Explosive**: *Fuse Seconds*, a blinking *Fuse Light*, a *Blast* effect, *Blast Radius* and
  *Blast Force*. It sticks to a destructible and is lit apart (*Place held*, *Light fuse*), and
  breaks only what it is stuck to; lit loose, it just throws things about.

Shared setup lives in prefabs, and instances only change what is their own. The door chain adds
one thing per step:

- `Door`: the Door component and its Open/Close entries.
- `DoorLocked`: + a Lock, a brass lock plate, and the *Keyhole* touch area by it.
- `DoorLockedDestructible`: + a Destructible, its rubble, and a *Touch Area* over the panel where
  a charge held against it sticks.

On an instance, set its name, description and which Key its Lock takes. Change entries in the
prefab, not on instances: every instance then gets the change, and entry lists are the part of a
prefab override that breaks most easily. The room door and the cupboard are `Door` instances, the
cupboard turned 90° with its own Model.

### Triggers

**Interact On Trigger** on a root with a trigger collider runs its conditions and actions for
whatever enters it. The sample's pressure plate opens the cupboard with a *Door / Set open* action
whose target is the specific cupboard door.

## Dialogue

Characters speak lines with subtitles and, when recorded, their voice; conversations let the
player pick what to say. The sample's **Guide** (`Prefabs/Guide`, by the start) is a complete
example in three languages.

### A character who speaks

1. Make a **Speaker** asset per character (**Assets > Create > Acurati Starter Kit > Dialogue >
   Speaker**): the *Display Name* over their subtitles, its *Name Color*, an optional *Portrait*.
   Make one for the player's own character too: it says the options the player picks.
2. On the character's root add a **Dialogue Actor** and set its *Speaker*. The voice plays from a
   *Voice* child it makes at *Head Height*, so it comes from where the character stands, at the
   same volume however far away the listener is; set your own audio source on *Voice* for a voice
   that fades with distance.
3. For a talk animation, add a component that animates the mouth or body while lines play (the
   sample's **Talk Bob** bobs the model; a rigged character plays a clip). A line's *Gesture*
   (Yell, Wave) is handed to it.

A speaker with no actor in the scene speaks with a flat voice from everywhere: a narrator, or the
player's character in first person.

### Lines

A line (*Spoken Line*) is who says it, what, and a gesture, on one row: the speaker, the gesture
and a ▶ that plays its voice, then the text. An empty speaker means whoever plays the line, the
character a conversation is on. Under the text are its id and how far each language is translated
(see [Languages](#languages)).

Directions for the voice go in the text in square brackets: `[sighs] Fine.`, `Ha! [laughs]`. A
text-to-speech voice reads them from the recording script; subtitles and options leave them out.
Write `\[` and `\]` for brackets that should show (`Press \[E\]`). Keep the tags in English in
translations.

### Conversations

Add a **Conversation** and a **Talk** next to the Dialogue Actor. Talk offers *Talk to Guide* on
the HUD (set its *Display Name* for something else) while the conversation can start. In VR,
point either empty hand's controller at the actor's solid collider and press its trigger.
Pointing uses the Interactor's *Reach* (3 m by default) when the hand has no nearby target.
On the Conversation, *Player Speaker* says the options the player picks, *Conditions* must hold for it
to start, and *Steps* run in order, each picked from the **Dialogue** menu:

- **Say**: a line.
- **Choice**: options for the player. Each has a *Label*, whether the player says it (*Player Says
  It*), whether Escape picks it (*Escape Picks It*: put it on the option that leaves the
  conversation, one per choice), *Conditions* to be offered, what happens once chosen (*Keep*,
  *Dim* so the player sees what they asked, *Hide*), its own *Steps*, and *Then*: *Back to the
  choice* (a list of questions), *Continue*, or *End the conversation*.
- **If**: steps that run only while conditions hold, and *Else* steps otherwise.
- **Do**: interaction actions, at once: switch an object, change a description.
- **Wait** and **End**.

Conditions and actions are the same parts as on interactable entries, so *GameObject/Is active*
or a game's own *Door/Is open* work here too. Gameplay input is paused while a conversation runs.
Which options the player has picked is saved through a **Saveable** on the character.

Elsewhere: an entry's *Dialogue/Say line* action says a line without stopping the player (a remark
on examining something), and *Dialogue/Start conversation* starts the conversation on its target.

### Subtitles and timing

The subtitle shows at the bottom, the options to the right; both follow the UI skin. A voiced line
lasts as long as its clip; one without voice lasts as long as it takes to read. To tune that, add
a **Dialogue Runner** to the scene: *Base Duration*, *Seconds Per Character* (scaled per language by
its *Reading Time*), *Voice Tail*, the *Advance* binding that skips a line (click, Space, Enter, the
gamepad's South button, a VR trigger), and *Free Cursor For Choices* on desktop. Choices are picked
with the number keys, a gamepad, the mouse, a tap, or in VR the controller rays, and Escape picks
the option marked *Escape Picks It* (web builds: the browser's Escape frees the cursor, which does
the same). Players set
*Subtitles*, *Subtitle size* and *Voice volume* in the settings menu.

## Languages

Every text is written in English, where it is used: a line, a name, a description, an entry's
label. Translations live in string tables: CSV files, one per language, listed under *Tables* in a
**Localization Settings** asset. A table's first row is `key,en,sv` (the last column names its
language), and each row after it a text's key, the English it was translated from, and the
translation. Open one in a spreadsheet or any text editor; the game reads the change as soon as
Unity imports the file. The player picks the language under *Language* in the settings menu.

- **Your game's languages**: make a Localization Settings asset (**Assets > Create > Acurati Starter
  Kit > Localization > Localization Settings**) named `LocalizationSettings` in a `Resources`
  folder. List the *Languages* (code such as `sv` or `zh-Hans`, the name in the language itself,
  its *Reading Time*), and set *Default Language* to start in one; empty starts in the system's
  language when offered, else English. Without one, the kit's own is used: English, Swedish and
  Chinese. The kit's menus and prompts are translated into Swedish and Chinese whatever you list.
- **Ids.** A text gets an id the first time it is edited in the Inspector (`guide.greeting.k3f9`).
  The id keeps translations and voice attached when the English is edited later; the
  translation then shows as *outdated* until it is redone, and English is shown meanwhile.
  Editing a text that a prefab variant or instance inherits gives it an id of its own, since it
  now says something else than the prefab. A text that two speakers say (two variants of one
  character, each with its own voice) needs an id each too: the Dialogue window counts ids
  shared by different texts or speakers after a *Scan*, and *Tools > Give ids* splits them.
- **Translating**: open **Window > Acurati Starter Kit > Dialogue**, pick the settings and press
  *Scan*. Every text is listed with its translations; filter for the untranslated, outdated or
  unvoiced. *Export > Texts for translation* writes a CSV a translator fills in a spreadsheet;
  *Import* reads it back into the tables (making a `<settings>.<language>.csv` beside the settings
  for a language that has none).
- **Previewing**: the window's *Preview* menu shows a language in the Editor and in play mode
  without changing the player's setting.
- **Voice**: make a **Voice Bank** per language (**Assets > Create > Acurati Starter Kit >
  Localization > Voice Bank**), list it under the settings' *Voice Banks*, and put the recordings
  in its folder named after their lines' ids (`guide.greeting.k3f9.wav`). *Export > Recording
  script* lists every line said aloud with its key (the recording's file name), speaker asset,
  text and gesture, for a voice actor or a text-to-speech generator. Options the player says are
  credited to the conversation's *Player Speaker*, and a line with no speaker to the character it
  is on; one played on someone else stays blank. It exports in the language the window previews,
  to the folder of the last export. Press *Fill from folder* on the bank, or *Tools > Fill voice
  banks* in the window. Players
  can hear one language's voices under another's subtitles with *Voice language*.
- **A level's own lines**: a **Localization Source** in a scene adds the tables of another
  Localization Settings while that scene is loaded, as the sample does.
- **Fonts**: a language's *Fonts* are used for letters the UI's font lacks. Chinese falls back to
  the system's fonts (*System Fonts*), which web builds do not have: a web game that ships Chinese
  must bundle a font there.
- **Upgrading a project** whose texts were plain strings in an older kit: run **Tools > Acurati
  Starter Kit > Upgrade Texts** once, after committing, so prefab overrides of those fields are
  kept.

## Saving the game

The sample's settings menu has **Save** and **Load**. Save remembers the level as it is; Load puts
it back, also after quitting and starting the game again. Loading starts the level over and puts
the saved state in before anything moves, so whatever a level does when it starts happens again.

**What is saved is up to the objects.** Add a **Saveable** to the root of anything whose state
matters. It always remembers whether the object still exists (a used-up key or a charge that went
off stays gone) and whether it is switched on. Its **Parts** list says what else, and a new
Saveable comes with three:

- **Children active**: which children are switched on: a lamp's light, a stove's fire, a candle's
  flame. Anything a *Set active* entry switches is saved this way. Fill *Only* to save just those
  children.
- **Position**: where it is and which way it faces: a crate pushed aside, a candle put down
  elsewhere. Tick *Local* for an object that moves with what it sits in, *Velocity* to keep
  something thrown flying.
- **Saved fields**: the state its components keep for saving: whether a door is open, a lock
  locked, a door broken.

Add, remove or reorder parts with the same type picker as interaction parts, listed by component
(*GameObject / Children active*, *Transform / Position*, *Interactable / Description*), and the
list shows each part by that name; parts load in list order.
*Interactable / Description* and *Interactable / Display name* save what the HUD shows, for an
object an action changes (the fireplace stays "Warm."). Leave out what an object does not need, such as *Position* on a lamp that never
moves. A game's programmers can add parts of their own.

On the **Saveable**:

- *Id*: leave it empty, and the object is saved under its path in the scene (`Level/Room/Lamp`).
  Renaming the object or moving it in the hierarchy then loses what earlier saves hold for it; type
  an id, unique in the scene, for objects that may be renamed after the game ships.
- Untick the component itself to leave the object out of saves.

A child with a Saveable of its own saves itself: a candle on a table. Put the Saveable in the
prefab, so every instance has one: the sample's `Door` (with its variants), `Candle`, `Key` and
`Explosives` prefabs have it, and in the scene the lamp, the stove, the fireplace (with
*Description*) and the crates.

**The player** is saved by the Player prefab: where they stand, which way they face, and what they
hold, put back in the hand on flat screens (it needs a Saveable). Its Saveable has only *Saved
fields*: the rigs move rather than the Player, and the rig switcher decides which rig is on, so
keep *Position* and *Children active* off it.

**The buttons** come from **Save Menu Buttons** on the Player's Settings Menu, which adds Save and
Load to the menu's footer. On it: the *Slot* the buttons use, their labels, and the messages shown
for each outcome. Leave it off a game that saves another way (checkpoints, a title screen).

Not saved: the settings (they are kept on their own), objects created while playing (only objects
that are in a scene when it loads are saved), and things under way: a swinging door is saved open
or shut, and a burning fuse is lit again from the start. Saves are files in the player's data
folder (`Saves` under `Application.persistentDataPath`), and in the browser's storage on the web.

## Effects

### Flame volume

A volumetric flame drawn inside a box. Start from the sample's **`Prefabs/FlameVolume`** (a
fire) or **`Prefabs/CandleFlame`** (a slim candle flame with a blue root and a dim light).

To switch it on and off from interactions, put a **Flame** on the prop's root and assign the
flame object as its *Model*. The flame is lit while that object is active, so its active checkbox
decides whether it starts lit.

- **Size and placement**: scale and move the prefab; the flame fills the box. Keep the box clear
  of scenery — anything inside the box is drawn over the flame, so rest it on top of the logs or
  the wax, not inside them.
- **A new kind of flame**: make a prefab variant and give it its own copy of the material, rather
  than editing the shared one.

On the material:

- **Shape**: *Base Radius*, *Tip Taper*, *Base Pinch*, *Top Dissipation*, *Edge Sharpness*.
- **Motion**: *Rise Speed*, *Swirl*, *Silhouette Wobble* and *Erosion* (big tongues or frayed
  edges), *Sway* / *Sway Speed* / *Sway Twist*.
- **Colour**: *Core* to *Smoke*, *Intensity*, *Heat Gain*, *Cool With Height*. *Base Zone
  Strength* turns on a candle's blue root, *Base Zone Height* sets how high it reaches.
- **Density**: *Extinction*, *Opacity*, *Core Additive* (glow or solid core), *Smoke Visibility*.
- **Cost**: *Ray Steps* and *Detail Noise*. Use Low with detail off on Quest and phones.
- **Physical light levels**: in a scene whose lights are in physical units (a light's intensity
  its lux divided by pi) with URP's *Use Exposure* on, the flame is in nits too: set *Intensity*
  to about 1,000 for a candle or a wood fire. It follows the exposure itself,
  and in the dark it stops getting brighter before its colours turn white.

The **Flicker Light** child is a point light. Its **Flame Flicker** sets *Base Intensity*,
*Flicker Amount* and *Speed*; keep the speed near the material's *Sway Speed* so light and flame
move together. A candle's light must stay dim (the candle's is 0.15) or it blooms the wax white;
light a room with a separate light. In physical units a candle's light is about 0.7 with a *Range* of
5 m, and that of a fire in a fireplace 32 with 10 m. Let it cast shadows, or it shines through walls. With
Texel Linked GI, give its **Texel Linked GI Steady Light** the same number, or only what the flame shines on directly gets lighter.

### Anime shading

A cel-shaded look: a hard line between light and shade instead of a smooth gradient, a dark
outline as wide on screen at any distance, and a thin lighter rim on the lit side. Make a material
with the shader **Acurati Starter Kit/Anime**, set its *Base Color* (and a *Base Map* if the model
has a texture) and put it on the renderer. It draws opaque surfaces only; glass and other
see-through surfaces need a material of their own, such as URP Lit.

Give the model **smooth normals**: *Normals* in the model's import settings, or smooth shading in
the modelling tool. On a flat-shaded mesh the shade boundary steps along every facet.

No light makes a surface brighter than its *Base Color*, and a surface takes the strongest light
that reaches it rather than the sum, so near a lamp, or under two, it still shows its colour
instead of washing out to white. A light's *Intensity* therefore does not brighten what is near
the lamp: it sets how far out the full light reaches before it falls off (about the square root of
the intensity, in metres). A light that something stands in front of does not reach at all: a lamp
behind a wall does not light the far side of it. What is in shade or in shadow shows the ambient
light, tinted by *Shade Color*; set it in **Lighting > Environment > Environment Lighting**, where
brighter colours make shadows lighter.

On the material:

- **Base Color** is the colour in light. **Shade Color** multiplies it in shade and in the ambient
  light that fills shadows; a slightly blue or purple shade reads more "anime" than plain grey.
- **Shade Threshold** moves the light/shade boundary (higher means more of the model in shade),
  **Shade Softness** blurs it.
- **Shadow Offset** moves the shadow lookup off the surface along its normal, in metres (0 turns it
  off). Raise it a little if dark dashes show along a character's seams as it moves; too much
  lifts shadows off the floor.
- **Highlight Color** adds a hard specular spot (black turns it off); **Highlight Threshold**
  sets its size.
- **Rim Color** and **Rim Power** set the edge glow (black turns it off).
- **Outline Color**, **Outline Width** (pixels at 1080p, the same on screen at any distance) and
  **Outline Tinted by Base** (0 = plain outline colour, 1 = outline colour times base colour).
  Width 0 draws no outline at all. A one-sided surface that the camera sees from behind (a cutaway
  wall or ceiling, where the camera looks in through the back) needs width 0: the outline is drawn
  from back faces, so any width would show them as a solid sheet.
- **Smoothness** is only used by the default look, which a game can switch every material to for
  comparing (see the [scripting guide](SCRIPTING.md#anime-shading)).

## Screen fade

**Screen Fader** on the Player fades to a colour and back, in every mode: VR teleport blinks and
the sample's bed cutscene use it. Set the fade *Color* there.

## Network play

The kit has a client for its own game server (the `server/` folder of the repository): players
share an arena and push the same crates about, each seeing their own movement at once. The server
and the client run the same physics, so this is a separate world from the rest of the kit:
networked bodies are not Unity rigidbodies and have no Unity colliders.

`Usage samples/Scenes/NetworkDemo.unity` is the working example. To try it, start the server
(`cargo run --release -p lsk-server` in `server/`, or its Docker image; see `server/README.md`),
open the scene and press Play. For a second player, run a build of the scene next to the Editor.

### Setting up a scene

One object carries the logic, as in the demo's `Network` object:

- **Network Client** connects and runs the simulation. *Host* is the server's name or address;
  *Udp Port* is used by desktop players and the Editor, *Web Port* by WebGL players. Untick
  *Connect On Start* to connect from a menu instead.
- **Network Player Input** steers the local player: *Move* and *Jump* come with keyboard and
  gamepad bindings and can be pointed at an input actions asset. Movement is relative to the
  *Viewpoint*, normally the camera.
- **Network World View** draws the world. It creates the arena, the props and the players in play
  mode, so the scene looks empty in the Editor until then.

Add **Network Follow Camera** to the camera and point it at the world view: it follows the local
player, and orbits with the right mouse button held or the right stick. *Distance*, *Height* and
*Pitch* frame the shot.

### Changing how it looks

Everything is on **Network World View**:

- The *Materials* are for the arena, the boxes, the balls, the other players and the local player.
  *Sleeping Material*, if set, is shown on props that have come to rest; it is there to watch the
  simulation fall asleep and wake, and a game would leave it empty.
- The *Models* replace the primitives. Each body is an empty object that follows the simulation
  with a `Model` child under it, so a prefab here is only the visible part. Model the player
  prefab like Unity's capsule (2 m tall, 1 m wide, centred), a box as a 1 m cube and a ball 1 m
  across; they are scaled to the size the simulation gives each body.

What is in the arena, how big it is and how the player moves are the simulation's, not the
scene's: they are changed in the server's code and need the plugin rebuilt (`server/README.md`).

### Browsers

A WebGL build connects over WebTransport, which needs a certificate on the server. With a real
certificate only *Host* matters. A development server makes its own certificate and prints its
hash when it starts: paste that into *Certificate Hash*, or leave the field empty and put it in
the page address, which the debug panel reads: `…/index.html?server=127.0.0.1&cert=<hash>`. The
hash changes every time that server starts.

### The debug panel

**Network Debug Hud** (on the demo's `Debug Panel` object, next to a UI Document) shows what the
connection and the netcode are doing. Add it to any scene with a Network Client and point
*Client* at it.

- **F3** folds it down to one line (status, round trip, traffic) and back. *Toggle* rebinds the
  key; untick *Start Expanded* to begin folded.
- The address field and button at the top connect somewhere else, or reconnect. The server keeps
  its world when everybody leaves, so reconnecting finds the arena as it was left.
- It takes its colours from the kit's skin (*Theme*, or `UiTheme.Current`), like the HUD and the
  menu.
- While it is unfolded the server sends this client a short report on itself once a second (about
  20 bytes); folded or absent, it costs nothing.

**Connection**

- *Round trip* is the delay to the server and back. *Input lead* is how many ticks early the
  server hears from this client (it settles around 2), and the clock figure how much the client is
  speeding up or slowing down to keep it there.
- *Down* and *Up* are payload per second, and the graph their last minute. At rest both sit near
  50 B/s in four packets; the top of the graph never stands for less than 500 B/s, so a quiet
  connection looks quiet.

**Simulation**

- *Tick* is what you see; *server* is how far this client has followed the server's account of
  what happened, a few ticks behind.
- *Corrections* counts the times that account differed from what this client had predicted, so it
  replayed from that tick. Alone on the server it stays at 0. With others it rises whenever
  somebody changes direction.
- *Last replay* is the latest rebuild of the prediction: how many ticks it replayed and how long
  that took, with the slowest so far. A replay is as long as the round trip plus the two ticks of
  input lead, so at 100 ms it is about eight ticks. That is a matter of distance, not of
  tuning, and it costs well under a millisecond.
- *Step cost* is what one tick of simulation costs this client in its two worlds, the server's
  account first and the prediction second, and the two together as a share of the sixtieth of a
  second a tick has. The prediction usually reads several times higher: it steps once a frame,
  between Unity's own work, so its memory is cold, while the server's account steps a few ticks
  at a time. It is measured with `Stopwatch` and averaged. In a browser the clock is coarser
  (browsers round timers for security), so read it there as a rough figure.
- *Unconfirmed inputs* are changes of control the server has not acknowledged yet; more than a
  few for long means packets are being lost on the way up.
- *Snapshots* counts the whole worlds the server has sent this client. It is 1: the state you
  joined with. Other players joining do not change it. More than 1 means the server found this
  client's world differing from its own and sent a new one; that should not happen, and the
  server logs it.
- *Bodies* is how many the simulation has awake; everything at rest is asleep and costs nothing.
- *Determinism* is a hash of a scripted run of the simulation. The server prints the same number
  for `lsk-server --selftest 600` when both compute the same physics.

**Server**

- *Tick cost* is how long one simulation step takes on the server, and what share that is of the
  sixtieth of a second it has.
- *States sent* counts complete worlds sent to single clients: one per join. *World mismatches*
  counts clients found out of step, and turns red if there has ever been one.
- *Events held* is what the server is keeping until every client has confirmed it; it should hover
  near 0.
- *Uptime* counts only time with somebody connected: an empty server stands still.
