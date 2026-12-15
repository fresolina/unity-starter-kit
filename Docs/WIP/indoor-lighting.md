# Indoor lighting

Use the [order](#order) below. The [Baked GI design](../baked-gi/design.md) describes shipped behavior.
The remaining sections describe options and constraints for the indoor demo. Treat proposed sizes as estimates.

## The game it is for

- Mainly indoors, possibly with day and night scenarios.
- We control all assets.
- Players switch lamps and open doors, and the light visibly responds.
- The player carries one dynamic light: a flashlight, or a point light such as a candle.

PC and Quest are assumed as targets.

## Direction

Build on [Baked GI](../baked-gi/design.md). It already mixes a layer per light and a variant per door state at runtime,
which Unity's whole-scene lighting scenarios do not give us. Nothing is traced in a player.

| What | Lit by | Shadows |
|---|---|---|
| Floors, walls, ceilings, large static furniture | surface texels (indirect), the lamps (direct) | baked shadow masks |
| Small and movable objects, characters | a probe grid per room | contact or blob shadows |
| Sun or moon | real-time direct, baked bounce for a fixed direction | a real-time shadow map |
| The carried light | a spot or point light, with a bounce limited to the room it hits | real-time shadows (a point light renders six faces, a spot one) |
| Reflections | a box-projected probe per room, [captured while playing](#reflections) | |

## The carried light

Tried with the sample candle on 2026-12-11: with real-time shadows, hard or soft, nothing of it reaches the room beyond a
wall or a shut door; without them it does. Its bounce is an even fill of the room it is in (Baked GI Bounce Light), which
cannot leak and has no direction. Not built: spill through open doorways, and light that is brighter near where the
carried light points.

## Reflections

Not built. Each room has one box-projected reflection probe, rendered by Unity while playing, as Traced Surface GI does,
rather than captured at bake time: lamps, doors and the time of day make too many states to capture ahead. Until a probe
is captured again, the reflections still dim and tint with the room's light (Reflections Follow Light).

**When a probe is captured again.** One test for every kind of change: the room's own baked light, all its sources
summed, differs by more than about a quarter from what it was at the probe's last capture. So a neighbouring room, a
door or the sky matters only as far as it changes the light here, and no script has to report a change.

| Change | Rooms captured again |
|---|---|
| A lamp switched, dimmed or recoloured | the rooms whose light it changes enough |
| A door opened or closed | rooms on either side whose light changed enough, once the door has stopped |
| The sun or the sky | rooms they light; a closed room never |
| Nothing | none |

**Left out:** flickering lights, the carried light and moving objects. The outdoors has no probe and keeps the sky's
reflection. A call by hand covers what the light test cannot see, such as moved furniture or a wall destroyed.

**Pace.** Every room is captured once at load. After that one probe at a time, one face a frame, at least 2 s between two
captures of the same probe; the player's room first, then rooms through open doors, then the rest. The quarter and the
2 s are starting values, to tune by eye.

**Cost, to settle first.** A face took about 2 ms on the development laptop in Playground 2, in the Editor
([performance log](../baked-gi/performance.md)): half of it shadow maps, and 1.1 ms without any. Mobile quality has real-time reflection probes off,
which a capture needs on. Measure it on Quest before building (`scripts/quest-playground-bench.ps1 -Bench playgroundProbeBench`). If Playground 2 cannot hold 72 FPS there while capturing one face a frame, capture the probes at bake
time instead: one picture per room with its lamps on, dimmed by Reflections Follow Light, and a picture per lamp later
only if a switched-off lamp shows in a reflection.

**Known weakness:** a reflection that shows another room through a doorway stays old if that room changes without
changing the light here.

## Rules against light leaks

A leak is a value computed at one point and used at another with a wall between them. Rule it out by construction
rather than with a test per case:

- Walls are closed solids, at least 10 cm thick, and no surface runs under one: each room has its own floor, walls and
  ceiling.
- Light crosses between rooms only through portals (doors, windows, holes). A ray that misses in a room does not fall
  back to the whole scene or the sky.
- Filtering, padding and mipmaps stay within one surface, and probes within one room.
- A test seals every opening, puts bright lights and the sun outside, and requires every indoor texel and pixel to be
  exactly zero.

## One volume, rooms as the unit

Keep one volume, so that light travels between rooms with nothing extra. Make the room the unit of storage.

**No limit that does not buy realtime performance.** A count that only costs bake time or memory has no fixed maximum:
the bake reports what it costs. Where a limit does buy frame time, it counts per room if it can, and going over it is a
clear error, never quietly wrong light.

- A light keeps data only for the rooms it reaches.
- A room has variants only for the doors that change its light, judged against that room's light.
- A change updates only what it lights. Rebaking only the rooms an edit touches is not built.

## Authored rooms

Production scenes will probably use rooms modelled in external tools such as Blender, and the "Create room" tool is
probably mostly for prototyping. So the bake must not depend on the tool: a modelled room states the same things as a
generated one (which room it is, its portals, lightmap UVs and surface tags) and follows the same rules against leaks.
How a model carries them through import is still to be designed, and the sealed-room test checks the result.

The demo's [Room Shell tool](../GUIDE.md#generate-box-rooms-in-the-demo) creates a Baked GI Room per
box and can populate the volume's explicit layout. It uses a shared quad with separate material and
lighting UV channels. Inside faces stop at the room box. Sills, lintels and jambs stop at the portal
midpoint, even for walls of different thicknesses. Lighting seams do not split the box colliders.
Doors retain their two lit faces, switches and Unity occlusion portals. The bake assigns ownership
from the same explicit layout used for imported surfaces. The generator stores no second room ID.

Other floor plans, surface tags, reflection probes and Blender authoring remain open.

A "Create room" tool where the room is the source of truth: floor plan, height, openings, and a surface tag per face.
It generates the meshes, lightmap UVs, portals, door switches, colliders, probe grid and reflection probe, so such a
scene needs no room finding or splitting.

- Start with straight walls, flat floors and ceilings, and rectangular openings. Other shapes are hand-made pieces with
  their own portals.
- Surface tags name Dynamic Textures surface types. A variation is new settings for an existing generator; a new kind of
  material needs a new generator or an imported texture. A missing one shows as a placeholder.
- Furniture comes from a prefab library that says how each piece is lit, where it goes and what space it needs free. It
  never changes the room's shape. Automatic placement is seeded, keeps doorways clear, and never overwrites hand edits
  unasked.
- The tool combines packages, so it lives in the demo or the game project.

The room finder stays for scenes and models that do not state their rooms. Refine its result with hints in the scene, which survive a
rebuild: a portal splits, markers with the same name merge, and a marker adds a missed room. A preview shows what the
bake will use, and a hint that has no effect or contradicts another gives a warning.

## Shadow masks

How much of a lamp each static surface point sees, traced in the bake. The shader still computes the lamp's light and
multiplies by it, so lamps can be dimmed, recoloured and switched, but not moved.

- About 5 cm texels against 25 cm for indirect light. Four channels, so four lamps may overlap on a surface.
- Mipmaps generated per surface, a few levels, with padding for the smallest.
- A door between two states cross-fades its shadows. If that looks wrong, use a real-time shadow while it swings.
- The probe grid stores each lamp's visibility too, for objects that cannot read the masks.
- A 4 × 5 × 3 m room is about 37,000 mask texels, roughly 40 to 150 KB by compression, against about 6 KB for one layer
  of indirect light. Coarser texels where a surface is evenly lit or dark could save much of it.

## Probe grid per room

About 0.5 m spacing, fitted to the room, holding light from several directions. It replaces today's few sample sites
per room. Probes buried in geometry take a valid neighbour's light, and the two grids at a doorway must agree.

A probe grid does not replace the surface texels: it blends across partitions and large furniture within a room, and
flattens corners.

## Indoor sunlight through portals (to try)

An indoor pixel gets sun only if its ray toward the sun passes through one of its room's openings: a few ray-rectangle
tests, with no bias, cascades or near plane. Rooms with many openings cost more.

## Order

- [x] Implement per-room storage. Exercise the generated house with more than 8 lamps, 4 doors and 32 rooms and inspect the last room's probe.
- [x] Implement room shells, explicit portals and room-owned charts. Track remaining leak checks in [Baked GI verification](baked-gi-verification.md).
- [x] Implement lamp shadow masks with door dependencies. Keep sunlight on real-time shadows.
- [x] Support bounce from the carried light in its current room.
- [ ] Prototype the probe grid described above in the Baked GI builder and runtime. Traverse the same route with a character and furniture near a wall. Check continuous lighting within rooms and no interpolation through a closed wall.
- [ ] Prototype [per-room reflections](#reflections) in the demo. Compare a doorway, a shiny indoor surface and a bright exterior with the door shut and open. Check for cross-wall highlights and measure refresh cost on Quest.
- [ ] Record decisions in the relevant design, keep timings in the performance log and remove this plan when finished.

Surface tags, the furniture library and then automatic placement follow step 2 when wanted. Measure costs on Quest as
each step lands.

## Risks and open questions

- Door combinations: a room that 4 doors affect has 16 variants of each affected light. Level design should avoid it.
- Lamps that players carry or move cannot be baked, and would be handled like the flashlight.
- Costs on Quest of shadow masks, the carried light and reflection captures are unknown.
- Which room shapes the game needs (angled walls, stairs, several floors) decides how the floor plan works.

## Not chosen

- **Unity's lightmapper with Adaptive Probe Volumes:** more capable in general, but individual lamps and doors would
  need our own layer and door blending beside it.
- **A volume per room:** light exchange and ownership between volumes would have to be built.
- **Per-pixel path tracing or screen-space GI:** too expensive for Quest, or blind to what is off screen.
