# Precomputed radiosity: design

Status: a first implementation in `package/`, with the Cabin sample baked and rendering; where it differs from this
design, and what has been measured, is under [Current state](#current-state). 2026-11-24.

## Goal

Diffuse global illumination for small, static interiors lit by fully dynamic lights, in URP, at a cost Meta Quest 3
can carry every frame. A self-contained package: no other GI system needed.

Baked lightmaps cannot follow a moving light. Per-frame ray tracing and voxel GI follow everything, but cost too much
on Quest and leak through thin walls. This design sits between them: occlusion is baked, light is not.

The reference scene is a cabin in the woods:

- moonlight through a window, with the moon moving across the sky;
- a fireplace that can be lit, with flickering flames;
- a candle the player carries.

The geometry of the cabin doesn't move. Every light can move, change colour or switch on and off.

## Idea

Bake occlusion, not light. Offline, every static surface texel records which surfaces it sees, in clusters of about
1 m, and how much of its view each one fills: its links. No light is baked, so the bake never needs to know about any
light, and nothing saved ever holds light.

At runtime, once per frame:

1. **Inject:** each light adds its direct light to the texels it reaches. Its visibility is read from each texel's
   baked visibility map, not from shadow maps or a ray cast at runtime.
2. **Gather:** each texel sums the light leaving the clusters it links to, and the sky it sees through openings.
3. **Read:** pixels take their texel's gathered light as their ambient light, through the package's copy of URP Lit.

Each update feeds the last one's result back in, adding a bounce per update, so the bounces add up to an unlimited
number over a few frames. The first bounce is always current. This is the technique behind Geomerics' Enlighten
(Unity's Realtime GI from Unity 5); this design is an implementation of the technique, not of that product.

## What is baked: occlusion

The bake stores how the static geometry occludes itself, the sky and the lights, and what its materials reflect.
Never light.

- **Texels.** Each static surface is divided into texels of about 25 cm, laid out with the mesh's lightmap UVs (UV1).
  A texel is the unit of light at runtime: it receives, holds and sends it. Baked per texel: up to four sample points
  on its surface (position, normal), and its albedo and emission, which are material properties.
- **Clusters.** The texels of each UV chart are grouped into clusters of about 1 m, 4 × 4 texels at 25 cm, never
  across charts, so a cluster is part of one surface. Light arrives per texel but leaves per cluster: a texel links to
  the clusters it sees, not to every texel. A texel that sees a whole cabin then has a few hundred possible targets
  instead of thousands, so a short list of links holds nearly all of its view. This is how Enlighten keeps its
  precomputed data small.
- **Links,** the occlusion between surfaces: per texel, the clusters it sees and how much of its view each one fills,
  with whatever stands between them already taken out. "Link" is radiosity's word for one such pair; the links are a
  fixed-size array per texel, not a linked structure, so nothing is ever found by following a pointer.
- **Sky visibility,** the occlusion of the sky: per texel, the directions in which it sees the sky, as SH L1.
- **Visibility maps,** the occlusion the lights need: per texel, a small map over its hemisphere (16 × 16 directions,
  about 9° each) of how far it sees in each direction before something stops it, and how much of each direction is
  open sky. Lights move, but the map answers for any light position or direction: a light is visible if it is nearer
  than the nearest hit in its direction. It is the per-texel form of the visibility Enlighten precomputes for
  directional lights, extended to every direction and to point lights.
- **Probes:** links, sky visibility and a visibility map over the whole sphere, for points on a grid in the open space,
  for objects that move and for objects too small for texels.

UV1 makes both lookups exact and cheap:

- a pixel finds its texel with one bilinear fetch of the runtime light texture at its UV1;
- a ray hit at bake time finds its texel by interpolating UV1 at the hit;
- a texel lies in one UV chart, and charts split at hard edges, so a texel never spans two separate surfaces.

The price is UV charting, which caused most of Enlighten's artifacts. At a 25 cm texel, charts closer together than a
texel bleed into each other, and a chart smaller than a texel gets one blurry texel. Margins computed for the GI's
texel size fix the first; the model importer computes them (Generate Lightmap UVs, Margin Method: Calculate, Min
Lightmap Resolution set to the texels per metre). Small objects reading probes instead of texels fixes the second.

## Static geometry

The package uses Unity's own settings, so a scene set up for Unity's lightmapper is set up for it too:

- **Contribute Global Illumination** (static flag): the renderer is static geometry. It blocks light and is in the bake.
- **Receive Global Illumination:** Lightmaps makes it a texel receiver; Light Probes makes it a probe reader, lit like
  a moving object. A renderer that would get fewer than 4 × 4 texels reads probes automatically.
- **Scale In Lightmap** scales a texel receiver's texel density.

A probe reader still blocks light but doesn't bounce it: it is small by definition, and a ray that hits it ends
without a link. Transparent materials (glass) neither block nor bounce.

## Bake

The bake runs in the Editor, per GI volume (a box around the area it lights). Its speed matters only for iteration.

1. **Atlas.** Each texel receiver gets a rect in the light texture, sized by its world-space surface area at the
   texel size. Rects are packed with two-texel gaps.
2. **Texels.** Each texel receiver is drawn in UV1 space at 4 × 4 the atlas resolution, which gives each texel its
   covered sub-samples: positions and normals, and albedo and emission from the material's Meta pass. The Meta pass is
   how Unity's lightmapper reads materials, so every URP shader and Shader Graph can be read. Up to four covered
   sub-samples, spread across the texel, become its sample points. Albedo is averaged over the covered part and
   clamped to 0.95.
3. **Clusters.** Each chart's texel grid is cut into tiles of 4 × 4 texels; a chart smaller than that is one cluster.
   A tile is split where something stands on its surface: two neighbouring texels are in one cluster only if their
   nearest sample points see each other 2 cm above it. A hearth runs on under a fireplace's jambs, and a floor under a
   wall between two rooms; a tile spanning the foot of such a wall would average the light of both sides. A cluster's
   texels are numbered one after another, so the runtime can average them within one thread group. Each texel's share
   of its cluster's surface area is kept, for the average.
4. **Rays.** 256–1024 cosine-weighted, stratified rays per texel start from its sample points into their own
   hemisphere. They are traced against the static triangles with Unity's Unified Ray Tracing API
   (`UnityEngine.Rendering.UnifiedRayTracing` in the Core package: a compute backend for any GPU, a hardware backend
   where available).
   - A ray that hits a front face of a texel receiver records the cluster of the texel at its UV1.
   - A ray that hits a back face shows that its sample point lies inside or under geometry. A sample point with more
     than a few percent of back-face hits is dropped; a texel with no sample point left is invalid.
   - Sample points that cannot see each other 2 cm above their surface lie on two sides of a wall: the texel keeps
     the side holding more of its area, measured by its sample points.
   - A ray that hits a probe reader ends without a link.
   - A ray that escapes adds its direction to the texel's sky visibility.
5. **Links.** Hits merge into links `(target cluster, weight)`, the weight being the fraction of the texel's rays that
   reached the cluster. Each texel has exactly N link slots, 64. Clusters are grouped into **parents**: the clusters of
   a 4 × 4 tile of clusters of one surface (4 m), split like the clusters where something stands on the surface, at
   most 16 each. A texel that sees more clusters than it has slots keeps the strongest one by one, and reaches the rest
   through their parents. Its 32 strongest keep their own links however many parents it then has to reach: near light
   is uneven, and a 4 m average loses a bright spot beside the texel. A parent's link weighs as much as its clusters the texel did not keep, and brings the
   parent's light, its clusters' averaged by area. Only if even the parents outnumber the slots are the weakest
   dropped and the kept scaled up to the texel's whole view. A small, bright surface (the fire-lit hearth seen across
   the room) so counts on every texel, through its own link or its parent's. Dropping such links and scaling up the
   kept ones, the second design, gave neighbouring texels all of its light or none: seams where two meshes meet and
   patches on the walls. Folding each into the nearest kept link, the first, made the ceiling blotchy. There is no
   distance limit: each ray hits at most one cluster, so a texel's rays bound its targets, and outdoors most rays
   escape into the sky visibility instead. A far cluster catches few rays and is reached through its parent; a range
   would drop a far surface's light (a sunlit cliff 50 m away). A texel with fewer targets is padded with zero
   weights. Each texel's links are sorted by target: neighbouring texels see much the same clusters, so at each step
   of the gather they read the light of neighbouring clusters.
6. **Padding and invalid texels** copy the nearest valid texel of their chart at runtime, so bilinear sampling at chart
   edges and over buried texels reads sensible light. Each such pixel records the one texel it copies.
7. **Visibility maps.** The rays of step 4, binned by direction into a hemi-octahedral map of 16 × 16 cells around the
   texel's normal, give each cell two bytes: its nearest hit, log-encoded, and its sky share (the share of its rays
   that escaped). That is 512 bytes per texel. Cosine-weighted rays are sparse near the horizon, so a cell no ray
   landed in gets one through its centre; at 1,024 rays, many cells near the horizon rest on that one ray. Glass
   doesn't stop a ray here either, so light shines through windows.
8. **Probes.** A 1 m grid over the volume. Points inside geometry (most of their rays hit back faces) are dropped.
   Each probe traces rays over the whole sphere and keeps 64 links to clusters, with four SH L1 weights each, its sky
   visibility, and a visibility map over the whole sphere (the nearest hit per direction) for the probe readers' check.

Output, one asset per volume, holding occlusion and materials and no light:

- per renderer: its rect in the light texture;
- per texel: its position in the light texture, albedo, emission and sky visibility, as halves, its share of its
  cluster's area, and its visibility map;
- per cluster: its first texel and texel count;
- links: N per texel, each `(uint16 cluster, unorm16 weight)`, stored slot by slot (link k of every texel together, so
  at each step of the gather a wave's threads read neighbouring words), and per padding or invalid pixel, the texel it
  copies;
- probes: positions, links, sky visibility and visibility maps.

A hash of the static geometry, its materials and the bake settings is stored with it. When it no longer matches, the
bake is stale and the Editor warns and offers a rebake.

## Runtime

Light exists only at runtime: in GPU buffers and a light texture, computed from the lights every update and never
saved. All the GPU work is compute dispatches in one command buffer, once per frame before the first camera renders
(`RenderPipelineManager.beginContextRendering`). The light doesn't depend on the view, so stereo VR pays for it once,
not per eye.

**Resources.** An update is four dispatches: inject; parents, which average their clusters' `outgoing` into the
parents' part of the same buffer; gather, with the probes; and the probe readers, with the padding. Within each, a
resource is either read or written, never written by one thread and read by another. So no dispatch needs atomics or
synchronisation, and everything read is bound read-only, which lets the GPU cache it and skip coherence work:

| Dispatch | Reads, bound read-only | Writes |
|---|---|---|
| Inject | lights (constant buffer), visibility maps, sample points, albedo, emission, area shares, `incoming` | `outgoing`, per cluster |
| Parents | each parent's clusters and their area shares; `outgoing`'s clusters' part, through the same read-write binding | `outgoing`, per parent |
| Gather, probes | links, `outgoing`, sky visibility, probe links | `incoming`, the light texture's texel pixels, probe SH |
| Probe readers, padding | probe SH, probe visibility maps, the readers' centres, `incoming` | the readers' SH, the light texture's padding and invalid pixels |

`incoming` and `outgoing` swap roles between the first two dispatches: each is written in one and bound read-only in
the other. Compute only ever writes the light texture, never reads it: reading a read-write texture is a typed UAV
load, which many GPUs support only for single-channel 32-bit formats. The CPU's data for each frame (the lights, the
centres of probe readers that moved) goes in through the command buffer (`CommandBuffer.SetBufferData`), in order with
the dispatches, and nothing is read back.

**At load,** every texel receiver and probe reader gets an index (`Renderer.SetShaderUserValue`). The shader uses it
to find the renderer's rect in the light texture, or its SH if it reads probes. Moving renderers become probe readers
through a small component on them, or by registering from code.

**Lights.** Up to 8 enabled lights in Realtime mode contribute, each at its colour × intensity × Indirect Multiplier
(`Light.bounceIntensity`); an Indirect Multiplier of 0 leaves a light out of the GI. Directional, point and spot
lights; cookies are ignored. They reach the GPU as a small constant buffer.

**Inject,** one thread per texel, in groups that hold whole clusters:

```
direct[p]   = sum over lights (light(p) * visibility(p, light))
leaving(p)  = emission[p] + albedo[p] * (direct[p] + incoming[p])    // incoming from the last update
outgoing[c] = sum over the cluster's texels (area share[p] * leaving(p))
```

A cluster's texels sit next to each other in one thread group, so the group sums them in its shared memory and writes
one value per cluster. No texel's own outgoing light is ever stored.

`light(p)` is what URP's Lit computes for a pixel at the texel before shadows: colour, distance and spot falloff,
N·L. `visibility(p, light)` is read from the texel's visibility map in the light's direction, blended over the four
nearest cells. In each cell, a point or spot light counts as visible if it is nearer than the cell's nearest hit; a
directional light counts by the cell's sky share. That is four reads per texel and light, every update: nothing is
cached and nothing is marched, so a moving light costs the same as a still one.

**Gather,** one thread per texel:

```
incoming[p] = sky(p) + sum over the N links (weight * outgoing[cluster])
light texture at p = incoming[p]
```

`sky(p)` is the sky's radiance in SH L1 (the scene's ambient probe) dotted with the texel's sky visibility.

Inject writes only `outgoing`, from the texels' own `incoming`; gather writes only `incoming`, from the clusters'
`outgoing`. So there is no double buffering, no atomics, and no texel waits on another. Inject runs first, so the
gather already sees this update's direct light: the first bounce is never late, and each higher bounce follows one
update after the one before. The third dispatch fills the light texture's padding and invalid pixels, each from the
`incoming` of the one texel it copies: no thread walks a list, and nothing reads the light texture back.

The light texture holds `incoming` only: indirect light. Pixels get their direct light from URP's lights, at full
resolution and with their own shadows; adding the texel's direct light would count it twice.

**Emission.** An emissive surface (glowing embers, a lampshade) lights the room through the gather at no extra cost.
Its strength can be scaled per renderer at runtime.

**Probes** are gathered in the same dispatch, one thread per probe: SH L1 = sky + the sum over its links of weight ×
the cluster's `outgoing`. Then one thread per probe reader blends the probes around the centre of its bounds into the
renderer's SH. It skips a probe whose visibility map shows something nearer than the reader in the reader's direction,
so a probe outside a wall is never used inside. The CPU only uploads the centres of probe readers that moved.

**Units.** Everything is in the units URP multiplies by albedo: a white surface whose light is 1 shows 1. Link weights
are fractions of cosine-weighted rays, so a texel surrounded by clusters whose `outgoing` is B receives B. The ambient
probe is stored convolved for diffuse light; its L1 band is turned back into radiance for `sky(p)`.

**Convergence.** A texel's link weights sum to at most 1 and albedo stays below 1, so the feedback converges. With
everyday albedos most of the light is in the first three or four bounces, and after a large change the light settles
within about 10–20 updates. When no light, emission or sky changed and the light has settled, the passes stop. They
can also run every second frame: half the cost, for a barely visible lag in the higher bounces.

## Reading the light

The package's shader is a copy of URP Lit whose ambient light (URP's SH or lightmap) is replaced by the GI. Its
changes are marked, so the copy can be redone on a URP upgrade. Per pixel:

```
texel receiver:  ambient = light texture at (UV1 * rect.xy + rect.zw), bilinear
probe reader:    ambient = the renderer's SH L1, at the normal
```

The vertex shader reads the renderer's rect at its index and passes UV1 on already placed in the light texture, as
URP's lightmap path does with its scale and offset. So a pixel costs one texture fetch, as much as a baked lightmap,
and no buffer read. A probe reader's SH is read and evaluated per vertex too. URP Lit passes UV1 on only for
lightmapped renderers; the copy always does. The material's occlusion map still darkens the ambient light per
pixel, and URP's lights add the direct light as usual. An HLSL function gives custom shaders the same read. Renderers
without an index, or with another shader, keep URP's own ambient light.

## Lights in the cabin

The GI needs no shadow maps: every texel's visibility map knows where the roof and the walls are. Shadows are only for
the direct light the player sees, and their budget is the game's choice. But a point or spot light near a wall needs
one: URP's direct light from a light without a shadow shines through walls, whatever the GI does. In the cabin, while
the project's URP asset had shadows for additional lights off, the fire lit the snow outside the north wall.

- **Moon:** directional light. Its light enters through the window and nowhere else, whatever the camera looks at, and
  its direction can move over the night: the maps cover every direction, so nothing is baked per light. Per pixel,
  URP's main light shadow only has to cover the view.
- **Fireplace:** point light in the hearth. Its glowing logs are emissive surfaces. Per pixel: a shadow, which keeps
  its light in the room and lets the jambs and the mantel shade the walls beside it; a static one rendered once would
  do.
- **Candle:** point light, small range, carried: each update reads its visibility from the maps like any other light's.
  Per pixel: a small shadow, updated every second frame if it must be cheap. Without one it lights the floor through
  the table top, and the snow through the west wall within its 3 m.

The bake holds diffuse light only. Reflections stay URP's reflection probes, by default the sky's, which nothing
occludes, so the shader scales a texel receiver's reflection down to the light it receives against the probes' own
from the same direction: without this a closed room is washed out by the sky at grazing angles. Its cost, a probe
sample per pixel, has not been measured. Use reflection probes (re-rendered on large light
changes) and SSR where needed.

## Leakage

Leaks in voxel and probe methods come from one sample straddling both sides of a wall. Here they are avoided by
construction:

- rays leave a texel only into its own hemisphere, so an inside texel never sees outside;
- links are traced against real triangles, so thin walls, doors and frames block;
- a light's visibility comes from rays traced against real triangles from the texel itself: a light behind a wall is
  farther than the wall in its direction, so it is shadowed;
- a texel lies in one UV chart, and bilinear sampling never blends two charts;
- a cluster lies in one chart too, so the light leaving one surface is never averaged with another's, and on one side
  of anything standing on that surface;
- a sample point inside or under geometry is dropped, and a texel straddling a wall keeps one side;
- the bake's noise filter averages a texel's links only with neighbours on its own side of anything standing on its
  surface. Averaged across the foot of the cabin fireplace's jamb, the hearth beside the jamb, which sees none of the
  fire, gathered half the fire-lit inside of the fireplace and glowed orange;
- a ray's hit finds its texel through the light texture, and a pixel without a texel of its own copies the nearest
  one, which can lie across a wall. Such a texel, or one that lost sample points under geometry, is taken only if the
  hit sees its sample points, else the nearest one in reach that it does, else none. The mantel's 5 cm overhang past
  the cabin fireplace's jamb has no texel of its own; its nearest was over the fire, so the jamb's outer face and the
  wall beside it, which see the overhang, gathered the fire's light.

Remaining leak sources and their fixes:

| Source | Fix |
|---|---|
| A floor or wall that runs under a wall to the outside | the texel keeps the side holding more of its area; the other side's pixels read it |
| UV charts closer together than a texel | lightmap UV margins computed for the GI's texel size |
| A light just past the edge of an opening, in a map cell shared with the wall | the cell's nearest hit decides, so the light counts as shadowed, not leaked |
| A light hidden just behind an edge, within a map cell of it | none yet: the four-cell blend counts it partly visible when a neighbouring cell looks past the edge, up to three quarters of it (see below) |

The four-cell blend is the one way a light reaches a texel that cannot see it. Its own cell is shadowed, but a
neighbouring cell in the blend looks past the occluder's edge, and the light is nearer than that cell's nearest hit.
It is a penumbra about a cell wide around every edge. Through a closed wall it shows only at grazing angles: in the
tests' closed room with a light inside, 6 ground texels at the far corners get up to 9 % of the light's direct light,
and the light that reaches the ground after the bounces is about 1e-8 of the light inside. Storing each cell's
nearest hit as the least over its 3 × 3 neighbours would close it, since every cell of the blend would then include
the light's own cell. It would also hide a light just above geometry from all around: the cabin's fire, 15 cm above
its logs, is seen across the room only through the cells above the logs, whose blend with the log's cell this would
remove. Kept as it is for now.
| A moving object near a wall, between probes on both sides | probes whose maps show the wall between are skipped |

## Performance

Cabin scale: about 4,000 texels at 25 cm in about 250 clusters, 64 links per texel, and about 150 probes.

| Data | Size |
|---|---|
| Links | 256k × 4 B ≈ 1 MB |
| Incoming light, per texel (RGB halves) | 4k × 8 B ≈ 32 KB |
| Outgoing light, per cluster (RGB halves) | 250 × 8 B ≈ 2 KB |
| Light texture with padding (RGBA halves) | ≈ 128 KB |
| Albedo, emission, sky visibility | ≈ 100 KB |
| Visibility maps, 16 × 16 cells of 2 bytes | 4k × 512 B ≈ 2 MB |
| Probes, 64 links and a visibility map each | ≈ 140 KB |

- Gather: 256k multiply-adds and 1 MB of links read per update, streamed in order. The `outgoing` reads are random, but
  all land in the clusters' 2 KB, which stays in cache. About 75 MB/s at 72 Hz.
- Inject: per texel and light, four visibility-map reads and a few multiply-adds, the same for a moving light as for a
  still one. Of the 2 MB of maps, an update reads only the cells around each light's direction.
- Per pixel: one bilinear fetch, as for a baked lightmap; the rect is applied per vertex.
- Probe readers: one thread each, a visibility-map read per probe.

Measured on a desktop integrated GPU (AMD Radeon, Direct3D 12), with a synthetic benchmark of inject and gather
(visibility maps as above, 16 texels per cluster, random link targets), per full update of every texel:

| Scene | Texels | Clusters | Lights | ms per update |
|---|---|---|---|---|
| Cabin | 4,096 | 256 | 3 | 0.078 |
| Cabin, 128 links to texels instead of clusters | 4,096 | — | 3 | 0.105 |
| House | 40,960 | 2,560 | 3 | 0.61 |
| House | 40,960 | 2,560 | 8 | 0.97 |
| Four houses | 163,840 | 10,240 | 3 | 2.4 |

On Quest:

- Dispatch at the start of the frame, before the first render pass, so no tiled pass is split. Once per frame, for
  both eyes.
- Store halves (packed with `f32tof16`), accumulate in fp32.
- Fixed link counts, stored slot by slot, keep every thread of a wave on the same loop, reading neighbouring words,
  with no offset table.
- Four dispatches per update: on a tiled GPU every dispatch and the barrier after it has a fixed cost.
- Bandwidth is heat on Quest: keep the links in the low megabytes. A bigger scene reaches more of each texel's view
  through parents, or takes an update every second frame.

Expected on Quest 3 (Adreno 740), estimated, not measured:

| Pass | Cost |
|---|---|
| Inject | under 0.05 ms |
| Gather | about 0.1 ms |
| Probe readers | negligible |
| Per pixel | as a baked lightmap |
| 40k texels (a house), 64 links | ~1–2 ms per update; update every second frame |

Measure a prototype on device before relying on these numbers.

## Limits

- Static geometry only. Moving objects receive light but don't block or bounce it.
- Diffuse only.
- Probe readers don't bounce light.
- Detail is the texel size: shading in corners and under furniture is soft. Materials' occlusion maps still apply per
  pixel.
- Light arrives per 25 cm texel but leaves per 1 m cluster: the bounce from a small bright patch, such as the moonlight
  on the floor, comes from its whole cluster. Bounce light is soft anyway, so this rarely shows.
- A rebake after every change to static geometry or to its materials' albedo (seconds at cabin scale; grows with
  texels × rays).
- Memory and bake time grow with surface area, as texels × (links + visibility map): fine for interiors and houses,
  not for open worlds. A volume holds at most 65,536 clusters (16-bit indices), about 65,000 m² of surface.
- Up to 8 lights in the GI at once.
- The GI's shadows from lights are soft over a visibility-map cell (5–10°). A point light just past the edge of an
  opening counts as shadowed, one just behind an edge partly visible, one just above geometry partly hidden, and the
  moon through a small window is spread over a cell. The direct light the player sees keeps URP's sharp shadows.
- Only materials with the package's shader receive the GI; the rest keep URP's ambient light.
- Static geometry outside the volume neither blocks nor bounces light (the forest around the cabin), and volumes don't
  exchange light: a house is one volume.

## Package

- **One component, the GI volume:** a box around the area. In the Editor it holds the Bake button and the baked asset;
  at runtime it does all the work.
- **One shader,** the copy of URP Lit described above, with a menu that switches URP Lit materials to it, and an HLSL
  function for custom shaders.
- **Requirements,** checked by the Editor: URP (designed on Unity 6.6), compute shaders, and lightmap UVs (UV1) on
  static meshes.

## Current state

A first implementation is in `package/`, with the Cabin sample (`package/Samples~/Cabin`) baked and rendering: the
fire's bounce lights the ceiling, the walls and the bed, and the moon through the window lays the mullions' shadows
on the floor. Measured on the cabin, 51 static renderers of 612 triangles:

| | |
|---|---|
| Texels at 25 cm | 5,589, in 799 clusters (7 texels each on average: furniture has small charts) and 266 parents |
| Light texture | 256 × 196 |
| Rays | 1,024 per texel, 5.75 million |
| Baked data | 4.5 MB: visibility maps 2.7 MB, links 1.4 MB |
| Bake | 9–11 s, on the CPU of the laptop it was developed on |
| A texel's view reached through parents | 11 % on average, at most 43 % (40 % and all of it before the strongest clusters had 32 slots of their own) |

Where it differs from the design above, for now:

- **The rays run on the CPU,** in parallel over texels, against a median-split bounding volume hierarchy of the
  volume's static triangles, not with Unified Ray Tracing. 10 s is fine at cabin scale.
- **Albedo is the material's base colour** (`_BaseColor`, else `_Color`) and emission its emission colour when
  `_EMISSION` is on, not the Meta pass: textures don't colour the bounce yet. Like the shader, the bake takes them
  as sRGB and converts them to linear in a linear project.
- **No probes.** A renderer too small for 4 × 4 texels only blocks light and keeps URP's ambient light, unless it
  glows, and moving objects keep URP's ambient light too. Given 4 × 4 texels anyway, the candle's top, lit by its
  flame 6 cm above to a hundred times the room's light, was a speck that one in a thousand rays found: the four
  ceiling texels whose rays happened to hit it shone four times brighter than their neighbours. A glowing one (the
  embers) still bounces, or its glow would light nothing.
- **Noise:** each texel's links and sky visibility are averaged with those of its 3 × 3 neighbours on the same chart
  whose normals are within about 25° of its own, and whose nearest sample points see its own 2 cm above the surface.
  Without that last condition the filter carried light under walls (see Leakage). Its ray pattern is rotated by a
  hash of its index. Rotations from consecutive seeds made neighbouring texels' errors line up into diagonal stripes.
- **Links beyond the slots** go through parents (step 5). Folding them into the nearest kept link, as first designed,
  made the ceiling blotchy with only 6 % of the view folded on average. Dropping them and scaling up the kept ones
  smoothed the ceiling, but left a seam where the west wall's two meshes meet at 1 m, 1.5–2.5 times brighter above:
  the fire-lit hearth, 0.4 % of a texel's view and 40 % of its light, was kept by the texels above and dropped by
  those below. At 128 links the seam went and faint patches stayed; at 256 (nothing dropped, four times the gather)
  both went, and so they do with parents at 64.
- **Near clusters before parents.** A slot for every parent a texel saw left many texels in the cabin no links to
  clusters at all, and a flashlight's bounce beside its spot was lost. Against a reference with a link to every
  texel, with a flashlight as the only light, the bounce differed by 57 % of its mean, and changed 48 % as much as
  the reference's as the flashlight moved; with 32 slots for the strongest clusters, 27 % and 95 %, at the same cost.
  The 4 m parents themselves matter little there: dropping the weakest clusters instead gave 31 %. 256 links give 10 %.
- **Buried sample points** are those whose rays hit back faces more than 10 % of 32 times. Of a texel straddling a
  wall thinner than a texel, with open sample points on both sides, the side with more of them is kept.
- **Bakes are reproducible:** the renderers are taken in the hierarchy's order, so a scene bakes to the same data
  every time. In the order Unity lists them, which follows instance IDs, merely reopening the cabin changed its data
  (5,612 texels, then 5,615): the texels' order sets their ray patterns.
- **Not yet:** the stale-bake hash, the menu that switches materials, scaling emission per renderer, stopping when the
  light has settled, updating every second frame, an HLSL function for custom shaders.
- **Runtime costs on the cabin itself are not measured yet;** the synthetic benchmark under Performance stands.

The tests (`package/Tests/Editor/`) check the light where it can be worked out on paper: a closed room of 10 cm slabs,
2 m inside, with and without a ground slab under it.

- Every texel inside sees only the room: its links sum to 1 within 2 % and its sky to under 0.5 %. The roof's top
  sees only sky.
- Glowing everywhere with emission E = 0.1 and albedo 0.5, the room settles at E / (1 − 0.5) within 4 %, and so does
  a 6 m hall, whose texels see about 200 clusters each and reach most of them through parents.
- No texel outside links to a cluster inside.
- With the floor running on outside under one wall, no cluster holds texels of the floor on both sides, and no texel
  of the floor outside links to a cluster inside. Before the fix above, a texel gathering just outside the wall
  linked inside.
- With the roof overhanging the walls by 5 cm, no texel outside links to a cluster inside. Before hits were checked
  against the texel they land on, one did, through the overhang.
- A point light inside leaves the ground outside dark, to under a millionth of the light inside. The trace that gets
  there, about 1e-8 of it, is the four-cell blend of the visibility maps (see Leakage).

## Plan

Steps 1–4 are done, with the bake on the CPU, and so are the asset and the Bake button of step 6: see
[Current state](#current-state).

Estimates for one developer.

| Step | Work | Estimate |
|---|---|---|
| 1 | Atlas, texels from UV1, Meta pass albedo, the Lit copy reading the light texture, shown on Quest with albedo as the light | ~1 week |
| 2 | Bake: clusters, hemisphere rays with Unified Ray Tracing, links to clusters, sky visibility, invalid and padding texels | 1–2 weeks |
| 3 | Gather with feedback, sky only | a few days |
| 4 | Visibility maps from the bake's rays, inject for directional, point and spot lights | ~1 week |
| 5 | Probes and per-renderer SH | ~1 week |
| 6 | Asset, stale-bake detection, Editor UI, material switching | ~1 week |
| 7 | Quest profiling, leak and seam polish | ongoing |

Step 1 comes first: it proves the texel layout and the shader path on Quest before any light is computed. A first
visible result, the sky through the window bouncing around the room, is steps 1 to 3 with a crude bake, about two
weeks; the moonlight's bounce follows with step 4. A solid version is 5–7 weeks.

## Open questions

- Texel size, cluster size, links per texel and visibility map size: the trade between detail, noise in the links,
  the softness of the GI's shadows, memory and bake time, measured on the cabin. A 12 × 12 map would halve the maps'
  memory at 12° cells.
- Shader Graph: its Lit target can't replace URP's ambient light. A Custom Function node could add the GI through
  Emission, with the scene's ambient light set to black.
- Doors: links and visibility maps per state (open, closed), blended?
- Parents of parents, for scenes bigger than a house, where a texel sees more than 64 parents.
- Should the player's capsule block injected light (one ray–capsule test per texel and light)?
- A light whose direct light is soft anyway (a dim fill light, a distant lamp) could put its direct light in the light
  texture too and skip its per-pixel cost: worth it on Quest? Sharp light, such as the moon through the window or the
  candle beside a wall, must stay per pixel.
- Directional light texture (a dominant direction per texel), so normal maps show the indirect light's direction:
  worth 4 more bytes per texel?
