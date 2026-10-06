# Level designer guide

How to set up the starter kit's pieces in a scene, organised by domain: what to add, where, and
which Inspector fields to turn for the things people actually want to change. It stays at the
level of the Editor and the Inspector; how the code works is in the [plan](PLAN.md).

The sample scene (`Samples~/Usage samples/Scenes/PlayerDemo.unity`, imported from the Package
Manager or, in the demo project, under `Assets/_Samples`) has a working example of everything
below. When in doubt, copy what it does.

## Setting up a scene

1. Build the level with a floor and walls that have colliders.
2. Add a player with **GameObject > Lotec Starter Kit > Player**, or drag in the sample's
   `Prefabs/Player`. Place it where the player should start.
3. Press Play: WASD and the mouse on desktop, Escape for the settings menu.

**Bootstrap scene.** To load levels next to a scene that stays loaded, put an
`AdditiveSceneLoader` in a bootstrap scene and pick the level it loads. Opening a level in the
Editor next to the bootstrap scene and pressing Play also works: the loader then uses the level
that is already open.

## Player

The Player prefab holds both rigs, the HUD and the settings menu:

```
Player            rig switching, interacting, holding, screen fade
  Flat Rig        desktop and point-and-click body
    Head
      Camera
      Hold Anchor   where held items sit on flat screens
  VR Rig          XR Origin, controllers, locomotion, Teleport Area
  HUD
  Settings Menu
```

Both rigs start inactive; the right one is switched on at run time. Don't move the rigs inside
the prefab — move the Player.

**Which mode runs** is automatic: VR while a headset is running, point and click on phones and
touch devices (mobile browsers included), desktop otherwise. Players can change it with the
*Control mode* setting, which only lists modes the device can use.

### Movement feel (flat screen)

On **Character Motor** (Flat Rig): walk speed, sprint multiplier, acceleration (lower feels
heavier), jump height (0 disables jumping), standing and crouching heights, eye height below the
top of the body, and how far up and down the player can look.

On **Desktop Input**: toggle or hold crouch, cursor locking, and every key binding. Each binding
can be changed in place, or switched to *Use Reference* to use an action from the game's own
input actions asset.

Mouse sensitivity, gamepad look speed, invert Y and field of view are player settings in the
menu, not Inspector fields.

### Point and click (web, mobile)

On **Point And Click Input**: how far a drag must go before it counts as looking, how long a tap
may last, which layers can be tapped, the steepest slope that can be walked to, how close counts
as arrived, and an optional destination marker (a scene object or a prefab).

The player walks along a **NavMesh** when one is baked around them and the destination, and in
a straight line otherwise — bake one for levels with obstacles. Tapping an interactive object
walks into reach and selects it; its actions appear as buttons.

### VR

**Project setup**, once per project:

- Project Settings > XR Plug-in Management: enable a loader (OpenXR) on the PC and Android tabs.
- Under OpenXR, enable an **interaction profile** for the controllers (for Quest: *Oculus Touch
  Controller Profile* and *Meta Quest Touch Plus Controller Profile*) on both tabs. Without one
  the headset tracks but the controllers do nothing.
- Optional but recommended: install **XR Composition Layers** and enable OpenXR's *Composition
  Layers Support*. The HUD and menu then look sharper and stay smooth when the game runs below
  the headset's refresh rate (see [In VR](#in-vr) under the HUD).

**Scenes need no VR setup.** Every solid, static collider becomes somewhere the player can
teleport to; props (anything with a Rigidbody or interaction) are left out, and walls are too
steep to land on. Set which layers count and the steepest slope on **Xr Teleport Surfaces**
(VR Rig > Teleport Area).

**Controls**: each controller points with a ray (blue over something grabbable), the trigger
uses the HUD's first action or presses menu buttons, the grip grabs and throws. The left stick
walks, the right stick turns; pushing the right stick forward aims a teleport arc, letting go
jumps, pulling back cancels. Players choose teleport or walking, and snap or smooth turning, in
the VR settings.

To tune it:

- **Xr Locomotion** (VR Rig): when the teleport fires as the stick springs back, *Blink On
  Teleport*, and the landing ring's colour and size. To use your own landing marker, assign it as
  the *Reticle* on the Teleport Interactor's line visual, modelled flat.
- The **Locomotion** child's providers: anything the settings don't cover, such as strafing,
  flying, gravity or the blink duration (*Delay Time* on the teleportation provider).
- The **Teleport Interactor** (right controller): arc speed and colours.
- **Xr Pointer Cursor** (each controller): size and colour of the pointer dot.
- How far the rays reach follows the **Interactor**'s *Reach* on the Player (3 m).

To test VR in the Editor without a headset, run
`PlayerRigSwitcher.Instance.ForceMode(PlayerMode.VR)` (for example from a debug button); the VR
rig then runs at a fixed head height, which is enough to check UI placement.

## Settings menu

Opens with Escape, the gamepad's Start, the left controller's menu button, or the Menu button in
point-and-click mode (each can be rebound on the Settings Menu). It pauses the game while open —
untick **Pause While Open** for multiplayer games. The same component sets the title, and whether
the Quit and corner Menu buttons show. It has a tab per category and a row per setting, and is built from the
settings automatically: new game settings appear without UI work (a programmer task, see the
[plan](PLAN.md)).

**In VR** the menu floats in front of the player. On the Settings Menu: *Vr Width*, *Vr Distance*
and *Vr Height* place it, *Vr Resolution* sharpens or softens its text. Rays press it even through
walls; it uses the built-in **UI** layer for that, so **keep level geometry off the UI layer**.

## HUD

Shows a crosshair on desktop, a card naming what the player aims at with a button for each
action, and short message cards (from interactions' *Show message* actions, for instance). On the
HUD's **Player Hud**: *Show Crosshair*, *Show Description*, and *Max Messages* on screen at once.

### In VR

The HUD floats ahead of the player and follows the head once it turns away. On the Player Hud:
*Vr Width*, *Vr Distance* and *Vr Height* place it, *Vr Follow Angle* is how far the head may turn
before it follows, *Vr Ui Scale* how much larger than on screen it is drawn (1.6 keeps text
readable), and *Vr Resolution* sharpens or softens it.

With XR Composition Layers set up (see [VR](#vr)), the HUD and menu are drawn by the headset as
overlay layers; otherwise as panels in the scene. Both work. Each logs which way it is drawn,
and why, when it appears — check the Console if the HUD looks blurrier than expected.

## Skins

The HUD and the menu are skinned together by a **UI Theme** asset. Two come with the kit, in
the package's `Runtime/Resources/Lotec.StarterKit/Skins`:

- **Fantasy**: dark carved wood, parchment text, gold frames, storybook fonts.
- **London detective** (1880s): cream paper, black ink, oxblood and brass, old-print fonts.

Assign a theme to the **Theme** field on the HUD and the Settings Menu; left empty, they use the
game's current skin. The sample's Graphics tab has an *Interface skin* setting that switches
between them live.

To make your own: **Assets > Create > Lotec Starter Kit > UI Theme**, give it a style sheet, and
optionally a font. Most reskins only change the colours, with one rule in the sheet:

```css
.lsk-ui { --lsk-accent: rgb(255, 170, 60); --lsk-panel: rgba(30, 20, 10, 0.85); }
```

The other colour names (`--lsk-text`, `--lsk-panel-border`, `--lsk-row`, ...) are listed at the
top of the kit's `Common.uss`; copy a shipped skin's `.uss` as a starting point. Don't edit the
kit's own sheets. The shipped fonts carry a licence file (`OFL.txt`) that must stay with them.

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

- Scripts, the Rigidbody and trigger volumes go on the root, at scale 1.
- The mesh and its solid colliders go on the `Model` child, scaled as the mesh needs.
- Never put scripts on the object with the Mesh Renderer and solid collider, prototype cubes
  included.

To give a prop another look, replace its `Model` child.

### Making it interactive

Add a **Configurable Interactable** to the root and fill in its name and description (shown on
the HUD). Then add **entries** — one per action the player can choose:

- **Label**: the action's name on the HUD ("Open", "Light stove").
- **Conditions**: when the entry exists at all (the stove is not lit yet).
- **Requirements** and **Hint**: what it needs to work (a lit candle in hand). While a
  requirement is missing, an entry with a hint is shown dimmed, and choosing it shows the hint as
  a message ("I need something burning to light it with."). Without a hint it stays hidden until
  it would work.
- **Actions**: what happens, in order.

Conditions, requirements and actions are picked from a menu of parts. Each part has a **Target**:
*this object*, the *held item*, the *aimed object* (what the player points at), the *actor*, or a
*specific* object you drag in. Tick **Expected off** to invert a check ("no lit flame in hand").

Parts that need no code:

- *GameObject / Set active* enables, disables or toggles objects: a lamp's light, a stove's fire,
  an open version of a model. *GameObject / Is active* checks one.
- *Show message*, *Set description* (the fireplace goes from "Cold." to "Warm."), *Drop*, *Use up
  held item*, *Is holding*, *Is the player*, *Held item / This is held*.
- Parts for the kit's and sample's components: *Door*, *Lock*, *Destructible*, *Flame*.

A label that depends on state is two entries with opposite conditions: "Open" when closed,
"Close" when open.

Entries appear on the HUD in list order, which is also the key order: E, Q, R, F on the keyboard;
gamepad West, North, RB, LB; in VR right trigger, A, B, left X. Change the keys on the Player's
**Interactor Input**. *Reach* (3 m) and which layers can be aimed at are on the **Interactor**.

Some behaviour is a component rather than entries, when it recurs on many objects: **Grab**
(below), and in the sample the bed's **Sleep**.

### Items that can be picked up

Add **Grab** and a **Rigidbody** to the root. On flat screens the player gets "Pick up" and then
"Drop"; in VR they grip and let go.

**How it sits in the hand**: give it a child transform placed where the hand holds it, and assign
it as Grab's **Grab Anchor**. Its blue (forward) axis points away from the hand, its green (up)
axis up. The sample's candle has its anchor low on the wax so it stays upright; the key has its
anchor at the bow, turned so the blade points forward. Without an anchor the item is held at its
origin on flat screens, and where the hand took it in VR. To change the grip, move or turn the
anchor in the prefab.

**Held or in the world** is a condition: an entry on a pickable item applies in both unless
*Held item / This is held* says which. An entry on a held tool can act on what it is pointed at
(the *aimed object* target).

### Put tool actions on the tool

The sample's cellar door can be opened with a key or blown open, and the door knows neither. The
door has a **Lock** and a **Destructible**, and one *Open* entry that requires "not locked" with
the hint "It's locked". The **key** carries *Unlock door* (when held and aimed at a lock it fits),
the **explosives** carry *Place explosives* (when held and aimed at something destructible). Any
other door works with the same key and explosives, and a new tool never means editing doors.

### Prefabs and variants

Shared setup lives in prefabs; instances only change what is their own. The sample's door chain
adds one thing per step:

- `Door`: the Door component and its Open/Close entries.
- `DoorLocked`: + a Lock (any key fits unless you pick one).
- `DoorLockedDestructible`: + a Destructible and its rubble.

Give an instance its name, description and which Key its Lock takes. Change entries in the
prefab, not on instances — every instance then gets the change, and entry lists are the part of a
prefab override that breaks most easily. A door's root is its hinge, on the floor: place it at the
hinge side of the opening.

### Triggers

**Interact On Trigger** on a root with a trigger collider runs conditions and actions for whatever
enters it. The sample's pressure plate opens the cupboard with a *Door / Set open* action whose
target is the specific cupboard door.

## Effects

### Flame volume

A volumetric flame drawn inside a box. Start from the sample's **`Prefabs/FlameVolume`** (a
fire) or **`Prefabs/CandleFlame`** (a slim candle flame with a blue root and a dim light). A
**Flame** component on the prop's root switches it on and off, and the flame starts lit when its
object is active.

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

The **Flicker Light** child is a point light; its **Flame Flicker** speed should stay near the
material's *Sway Speed* so light and flame move together. A candle's light must stay dim (the
candle's is 0.15) or it blooms the wax white; light a room with a separate light.

## Screen fade

**Screen Fader** on the Player fades to a colour and back, in every mode: VR teleport blinks and
the sample's bed cutscene use it. Set the fade colour there.
