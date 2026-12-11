# Indoor lighting

Status: a direction from brainstorming on 2026-12-10. Steps 1 and 3 of the [order](#order) are built and step 2 is started, see
[Baked GI's design](../baked-gi/design.md) (the masks without mip maps or probe grid visibility, and for lamps only: the sun keeps realtime shadows); the
rest is not, and its sizes are estimates from sample counts.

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
| Reflections | a box-projected probe per room and time of day | |

## The carried light

Tried with the sample candle on 2026-12-11: with real-time shadows, hard or soft, nothing of it reaches the room beyond a
wall or a shut door; without them it does. It has no bounce yet. Proposed first step, not agreed: one soft fill for the
room it is in, from its brightness and the room's size and surface colours, blended through doorways. It cannot leak, and
has no direction.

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

Built so far: a scene states its rooms to the bake with **Baked GI Room** boxes, and the demo has a first **Room Shell**
tool (**GameObject > Demo > Room**) for box rooms with openings, which makes their solids, stated room, doors and door switches. A door is two faces, each lit by the room it looks into.
Not yet: other floor plans, surface tags, lightmap UVs (Baked GI needs none), reflection probes, and how a Blender model states
its rooms and doors.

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

| Step | Content | Done when |
|---|---|---|
| 1 | Per-room storage, no needless limits | a level with more than 8 lamps, 4 doors and 32 rooms bakes, an object in its last room gets that room's light, and the bake reports memory per room |
| 2 | Authored rooms and doorways | two rooms and a door go from "Create room" to a finished bake, and the sealed-room test passes |
| 3 | Shadow masks | lamps cast shadows without shadow maps and follow their switches and the doors |
| 4 | Probe grid per room | furniture and characters change with their place in the room |
| 5 | Flashlight bounce and per-room reflections | neither shows through a wall |

Surface tags, the furniture library and then automatic placement follow step 2 when wanted. Measure costs on Quest as
each step lands.

## Risks and open questions

- Door combinations: a room that 4 doors affect has 16 variants of each affected light. Level design should avoid it.
- Lamps that players carry or move cannot be baked, and would be handled like the flashlight.
- Cost and look of shadow masks and the flashlight bounce are unknown.
- Which room shapes the game needs (angled walls, stairs, several floors) decides how the floor plan works.

## Not chosen

- **Unity's lightmapper with Adaptive Probe Volumes:** more capable in general, but individual lamps and doors would
  need our own layer and door blending beside it.
- **A volume per room:** light exchange and ownership between volumes would have to be built.
- **Per-pixel path tracing or screen-space GI:** too expensive for Quest, or blind to what is off screen.
