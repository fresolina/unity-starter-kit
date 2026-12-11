# Baked GI: design

`com.acurati.baked-gi` (`Acurati.BakedGi`) is the baked variant of [Traced Surface GI](../traced-surface-gi/design.md), cut
down to what a bake needs. The Editor traces the scene once, per light and per state of the doors, and the runtime only mixes
the results. Nothing is traced in a player: a lit frame costs one small compute pass when a light's strength or a door's
openness changes, and nothing otherwise.

## What it keeps from Traced Surface GI

- **Texel charts and one atlas.** One detail level: every surface is sampled at `_texelSize` (scaled by the renderer's Scale
  In Lightmap). The built geometry is the same, minus the coarser levels, the refinement hierarchy of records and the
  runtime update machinery. Each receiver's UV1 addresses the atlas through the mesh's additional vertex streams.
- **Light layers.** The light of the scene is a sum of layers: emission, the baked lights, and the sky's four
  spherical-harmonic patterns. Each is baked at unit strength. The runtime light texture is the sum of each layer times its
  multiplier (a light's colour, intensity and enabled state; the sky's current ambient probe; the emission scale), so
  switching a light off is changing a multiplier. The engine holds eight lights at once, so a bake runs them in groups; a
  scene may have any number.
- **Rooms.** The room finder, the cells and the doorways are unchanged, and a moving object reads the light of the room it is
  in. There is no grid of probes: each room has up to eight sample sites, chosen by farthest-point sampling over its empty
  voxels, and its probe is the SH the bake gathers at them (the exterior has its own).
- **Contact occlusion** at the build, finer than the texels.

## What it drops

The runtime tracer and its BVH, the per-frame updates and fades, the probe grid, the coarser levels, runtime reflection probe
capture, the flicker maps and the debug views. The Editor assembly still carries the engine that bakes, so the code the bake
needs is shared with nothing else in a build.

## Stored per room

What a layer gives a room is a **part**: the room's pixels of the light texture that the layer lights, kept as 8 x 8 blocks,
and the room's probe. A pixel belongs to one room (the exterior when it is in none), so the parts of a block sum to it
exactly. A layer is stored for a room only where it gives it more than 1/2000 of the brightest light it gives anywhere:
fainter light is not seen, and open doorways would otherwise carry every lamp to every room. A volume has no fixed number of
lamps, doors or rooms; its cost is what its parts take, which the bake logs per room.

## Switches: lighting that follows the doors

A `BakedGiSwitch` is a door or doorway whose openness changes the light. The bake works out, per part, which switches change
it: the room's own light from that layer differs by more than 3 % between the switch open and shut
(`BakedGiBaker.Differs`). Judged against the room, a door keeps counting however large the building is. A part is baked once
for every combination of the switches it follows: behind one door two variants, behind two doors four. Each further door
doubles it, so a room that many doors change is dear; the log names the worst.

The bake runs with all doors open, then with each door shut alone, for the layers that light a room beside it, then the
combinations that parts need. A door that matters only together with another, and not alone, is missed.

At runtime a switch's `Open` (0 to 1) blends the variants: a part is the multilinear blend of its variants by the openness
of each of its switches, so a swinging door fades the light through rather than popping it. A closed door is a slab for the
bake (`ClosedSlab`) and the builder separates the rooms on both sides of it as it does for a doorway in Traced Surface GI
(`WithShutDoors`).

Limits: the slab is axis aligned, and a door that is not a switch does not change the light.

## Shadow masks

URP lights a surface with a baked lamp directly; the mask says how much of the lamp the surface sees, so lamps cast shadows
without shadow maps and their light stops at walls and shut doors. Every baked light has a mask: point and spot lamps, and
directional suns and moons.

- **Resolution.** A mask texel is a quarter of a light texture pixel (about 6 cm at 25 cm texels).
- **Per block, four lamps.** Each 8 x 8 block of the light texture (2 x 2 m) lists the up to four lamps seen from it, and a
  tile of their visibility, or one value each where it is the same all over. A lamp not listed is dark there. More than four
  keeps the four that light it most and the bake logs an error. There is no limit on lamps in a scene.
- **Suns apart.** A block has a second mask of the same form for its suns, so that a sun takes no lamp's place. A sun is
  baked where it stands. One turned since, as by a running day cycle, keeps its baked shadows and bounce light: they are
  wrong for its new direction, which is accepted. Its realtime shadows would add a second, moving set, so leave them off.
  Day and night are two suns, switched by their objects or intensities; no state of one sun is blended to another.
- **Bake.** 16 rays per texel and light, to points on a 5 cm ball around a lamp or over the sun's half degree disc, from
  points spread over the texel's square, the same for every door state. A texel that no surface covers, or that lies
  inside something, takes the darkest neighbour, so that filtering blends towards shadow.
- **Doors.** A block follows a switch when a texel of it changes with the door shut; its tiles are stored per combination
  and composed on the GPU when the door moves, so a swinging door cross-fades its shadows.
- **Which light is which.** URP numbers its lights anew per camera, so a render pass tells the shader which of them is which
  baked lamp. Other lights, such as a flashlight, are not touched.
- **Objects without texels** take one value per light for the room they are in: the share of the room's surfaces facing it
  that see it, for a lamp twice that, at most one. They are not shadowed by furniture. For the main light they use its
  realtime shadows instead, when it casts them.
- **Realtime shadows** still apply on top, for moving casters. A masked light needs none for the static scene.
- **Moving Shadow Layer** (optional, needs URP's Light Layers): the baked lights' shadow maps draw only the renderers that
  are not in the bake, which the volume puts on that rendering layer itself, so a baked wall casts no second shadow. Lights
  not in the bake, such as a flashlight, draw everything. Objects without texels then have only their room's value against
  walls. Each light that casts shadows still costs its shadow lookups per pixel, however few objects it draws.
- **What casts into a mask** is the static geometry the volume was built from, and only `Baked GI/Lit` surfaces in the
  volume read one: the ground outside the volume has no sun shadow unless the sun casts realtime ones.

Not done: mip maps (distant shadow edges may shimmer), finer detail than the mask texel (a sun's sharp window patch is as
soft as the texel), soft shadows by lamp size.

## Baked data

Two assets next to the scene:

- **Built geometry** (`<Volume>.bakedgi.bytes`): everything the Editor traces against. It is Editor-only (the field exists
  under `UNITY_EDITOR`), so it never enters a player build.
- **Bake** (`<Volume> Bake.bakedgi.bytes`): what a player holds. The atlas size, each receiver's UV1, contact occlusion, the
  rooms, the layers, the parts (per part its blocks, R11G11B10, see `BakedGiPacking`, and SH probe, in each variant), and the
  shadow masks.

Both are in Git LFS (the root `.gitattributes`).

## Runtime

The blocks are one GPU buffer, and each block of the light texture lists its terms: a stored block and a weight. When a
multiplier or a switch changed since the last frame, `BakedGiVolume.Compose` updates the weights and runs
`BakedGiCompose.compute` over only the blocks of the parts whose weights did, so a flickering lamp costs the rooms it lights.
The rooms' probes are summed on the CPU into a texture of three texels a room. Materials with the `Baked GI/Lit` shader (a
copy of URP's Lit, with its differences marked `Baked GI`) read the light texture through UV1 and, if they belong to a moving
object, the room's probe selected by a user value. They read the shadow masks the same way, per additional light, so masks
work in Forward and Forward+, not Deferred, and only on materials with this shader (or one that includes its library).

## Costs

Measured in [performance.md](performance.md).
