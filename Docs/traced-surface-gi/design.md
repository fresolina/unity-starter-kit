# Traced surface GI: design

Status: steps 1 to 6 of the [plan](#plan) are implemented in `packages/traced-surface-gi/`, with the Rooms sample, and step 7 measured on the
dev PC (not on Quest); where it differs from this
design, and what has been measured, is under [Current state](#current-state). 2026-11-25.

## Goal

Diffuse global illumination for static scenes lit by dynamic lights, in URP, from PC down to Meta Quest 3, with no
light leaking through walls and no precomputed light transport. A sibling of the precomputed radiosity package,
removed on 2026-12-19 (its design is in Git's history, last in commit d79c7fa, as `Docs/precomputed-radiosity/design.md`): the same light storage and the same per-pixel read, but rays traced at runtime instead of baked
links, so there is no long bake and no per-texel occlusion data. It is a package of its own and depends on neither
Simple GI nor the radiosity package.

What it trades against the radiosity: a per-frame ray budget instead of a bake, exact light visibility instead of
visibility maps, and fine detail that converges over time instead of being current every frame.

## Idea

Light lives on the static surfaces, in texels laid out by the meshes' lightmap UVs (UV1), one grid per UV chart. Rays
are traced from texels against the static triangles, within a fixed budget per frame, and only while something is
left to do:

1. **Direct light** per texel: each light's contribution times a shadow ray, cached until the light moves.
2. **Indirect light** per texel: rays into the texel's hemisphere; a ray that hits a surface reads the light that
   surface's texel sends out, a ray that misses reads the sky. Each frame's result feeds the next, so bounces add up.
3. **Refinement:** texels exist at up to four levels, by default 2 m, 1 m, 50 cm and 25 cm, each splitting its parent 2 × 2. Coarse
   texels converge first and are shown while finer ones converge over seconds where the budget allows.
4. **Hit cache:** the geometry never moves, so neither does what a ray hits; only the light there changes. Each texel
   keeps the targets of its latest rays, and after its light moves it re-gathers them without tracing.
5. **A layer per light:** each light's GI is converged on its own, at white and unit intensity, and the shown light
   is their sum, each times its light's colour × intensity. Switching a light, dimming it, recolouring it or making
   it flicker is then exact in the same frame; only moving it costs rays. A converged layer traces nothing until its
   light moves, and a static light's layer can be baked in the Editor and loaded converged. Nothing shown is noisy:
   detail not yet precise enough is shown from a coarser level.
6. **Read:** the light is composed into one 25 cm light texture, which a copy of URP Lit reads with one bilinear fetch
   per pixel, as its ambient light.

## Buildings inside a volume

Use one Traced GI Volume around the exterior and the interiors that exchange light. Playground puts the yard,
the house's two rooms, the detached cellar, and the window and doorway openings in one build. The roofs and walls block rays, while
the openings let rays reach the exterior or the next room. With **Split Into Rooms** enabled, the builder
identifies three interior cells in Playground. The cells share the build's lighting and atlas. Interior rays check
the cell's geometry first, then fall back to the full scene when they miss. Exterior rays start with the full
scene. A narrow passage can connect two distinct cells, while a wide opening can merge them.

An enclosed room built inside a larger room works the same way. The room finder labels empty space from the
geometry, so the inner room and the space around it can become separate cells. The walls, ceiling and any
openings determine their connection. The hierarchy of GameObjects has no bearing on the result.

Traced GI currently binds the first enabled volume with loaded data. Nested or overlapping Traced GI Volume
components have no spatial priority, blending, or light exchange. Supporting independently streamed volumes
would require explicit ownership of each renderer and probe, plus a way for rays to cross between builds.

## Why it does not leak

- Rays are traced against the real triangles, so walls of any thickness block, and a shadow ray decides a light's
  visibility exactly. A ray leaves its surface by an offset scaled to the floating-point magnitude of its origin
  (Wächter and Binder, *Ray Tracing Gems*, chapter 6), not a fixed epsilon: a fixed one either hits its own surface
  or, large enough not to, starts beyond a 2 cm wall.
- Light is stored per surface: a wall's two faces are separate UV charts, each with its own texels, and charts never
  share a texel at any level (each chart has its own grids). A 25 cm texel on a 2 cm wall is fine.
- **Coarse texels are split where something stands on their surface.** A 2 m texel of a floor that runs under a wall
  between two rooms would otherwise hold both rooms' light, and the coarse levels are what shows first after a light
  change, and what fresh children start from. So a coarse texel holds one record per **island**: the 25 cm texels
  under it whose sample points see each other 2 cm above the surface, the test the radiosity package uses for its
  clusters (its hearth, averaged across the foot of the fireplace's jamb, glowed with the fire it cannot see).
- Sample points inside or under geometry (most of their rays hit back faces) are dropped, so a 25 cm texel on a floor
  running under a wall keeps only its open side.
- **A ray's hit must see the texel it reads.** A hit finds its texel through UV1, and a texel that lost sample points
  under geometry can lie across a wall from the hit (the radiosity cabin's mantel overhang lit the wall beside the
  jamb with the fire's light). A hit on such a texel, flagged at load, takes it only if a short ray from the hit
  reaches one of its sample points, else reads black. Texels with all their sample points open need no check.
- A ray that hits a back face reads black: it counts, it does not vanish. Discarding it would give more weight to
  the texel's other rays, which may be sky through a gap, and single-sided meshes give back-face hits legitimately.
- Nothing is interpolated across charts or islands: the light texture's charts sit in an atlas with gutters (see
  [Atlas](#atlas)), its padding copies each chart's own edge texels, a coarse level is upsampled only between
  records of one island, and a chart running under a wall gets pixels fine enough that the shader's bilinear fetch
  blends across it only over the wall's hidden top (see [Charts that run under a wall](#charts-that-run-under-a-wall)).
- Small objects read probes instead of texels, and a probe is skipped where a wall stands between it and the reader.

Texel size sets only how sharp the indirect light is, not whether it leaks. 25 cm is the finest level: contact detail
below it comes from the materials' occlusion maps, SSAO and the direct light's own shadows.

## Fading in

Light is faded in early and refined while it shows (changed 2026-12-08; before, it was held back until its noise was
under 2 %, which took tens of seconds). A texel or record is shown once it has **Fade In Rays Percent** of the rays per
texel (50 % by default: 2,048 rays at runtime, 8,192 in a bake; the bounce rays count) or, sooner, once its noise (the
standard error of its mean against its light) is at most **Fade In Noise Percent** (10 %, to be tuned by eye). Noise is judged
from the first rays; while a record's bounces settle (2,048 rays) its mean, and so its noise, is of its latest 64 rays
alone, so light shown then changes from update to update. A record that has seen no light waits for the rays.
Until then the level above it shows. It goes on getting rays until it has **Rays Per Texel**, so shown light can still
change a little. A level of a layer arrives per cell (room), once all
its records there can be shown, over at least 16 updates.

**Denoise** (volume setting, 0 off, experimental, added 2026-12-09): while a record's noise is high it is shown pulled toward its
parent, the record above it in its chain, which interpolates the rays of the records beside it on its own side of the surface. The
pull is by inverse variance (`DenoiseShare` in `TracedGiUpdate.compute`), so a record as quiet as its parent keeps its own light,
and so does one that differs from the parent by more than the two standard errors explain (fully beyond 4 sigma), which keeps
shadow edges. It acts in compose, on the light shown and the light that feeds the bounces, not on the rays, their counts or a bake.

- **Switching a light adds no noise at all:** it scales a converged layer. **A large move makes the light soft, not
  noisy.** After a light jumps, every texel's estimate in its layer carries the re-gather's error, so compose falls
  back to coarse levels, whose re-gather averages all their island's cached hits, and fine detail returns as new
  rays bring the error down.
- **Nothing shown changes by chance from frame to frame.** Direct light comes from fixed sample points, the same at
  every refresh, so a still light gives the same value every time. Indirect estimates move by at most one ray's
  weight (1/500 once converged) per sample, and the shown value fades rather than switches.
- **Rare bright hits are clamped** (see Trace), so one lucky ray cannot make a speck.

The price of the ceiling is time, not quality: a stricter ceiling makes detail arrive later and keeps the light
softer for longer after a change.

## Layers

Light transport is linear in the light sources, and each colour channel is independent of the others. So the GI of a
set of lights is the sum of each light's GI alone, and a light's GI at colour × intensity is its GI at white and unit
intensity times that colour × intensity, channel by channel. Each source gets a **layer**: its GI alone, at unit
strength. Compose writes, per texel,

```
shown = sum over layers (multiplier × layer)
```

with each layer's multiplier this frame's colour × intensity × Indirect Multiplier (a light), sky tint (the sky), or
emission scale (an emissive renderer). A layer depends only on where its source is and on the static geometry, never
on how bright it is.

- **What changes a layer:** its light moving (position, direction, range, spot angles). Switching it on or off,
  dimming, recolouring or flickering change only its multiplier: exact in the same frame, at no cost but a compose
  (none for a light that flickers: [Flickering lights](#flickering-lights)). A switched-off light keeps its layer and
  takes no rays at runtime; switched on, its layer goes on from what it holds, from nothing if it never was on.
- **Sources:** each light in the GI; the sky; and emission. Built: layer 0 is emission, layers 1 to 8 the lights,
  and layers 9 to 12 the sky, traced under the patterns 1, 1 + x, 1 + y and 1 + z (a ray that escapes reads the
  pattern in its direction, in white). URP's ambient probe gives the sky's radiance as L0 + 1.5 L1 . d per colour, and
  any such radiance is a0 + ax (1 + x) + ay (1 + y) + az (1 + z), with ax = 1.5 L1x and so on and a0 = L0 - ax - ay -
  az: those are the four layers' multipliers, read from the ambient probe every frame. So any change of the sky, a
  lighting scenario's day and night or a time of day, is exact in the same frame, at the cost of a compose, and a bake
  of the sky holds for every sky. The patterns are non-negative, so each layer's light is too, as the noise estimates
  need; the multipliers may be negative (a sky brighter below than above), the sum is not. The sky's L2 band is left
  out, as before. Not built: a renderer whose emission is scaled at runtime (embers, a lampshade switched on) as a
  layer of its own.
  Measured in The Cabin's playground: the day sky (about 10,000 nits from above, from the cubemap as Unity's ambient
  probe takes it) through two small windows raised the room's metered light from 0.69 to 4.2 nits by day; a slab
  under one sky switched to another showed the new sky's light in the same frame, with no ray traced (a test).
- **Constant layer:** sources marked as never changing (a light, the sky, fixed emission) share one layer, which
  saves the memory of theirs. The default is a layer of its own per light, which never needs to be undone.
- **Lifetime.** A layer whose light has not moved since it converged traces nothing, but keeps its working set: its
  levels, accumulators and direct light. When its light moves, it converges again where the light now is, starting
  from the light it held as its estimate. A light that is carried and put down (a lamp) converges while carried and
  settles again once it stops. A static light's layer (Mode Mixed) can be baked in the Editor and is then loaded
  converged (see [Baked lights](#baked-lights)).
- **Not built: freezing.** Keeping a settled layer as its composed 25 cm light alone (R11G11B10, sparse per tile) and
  releasing its working set was built and reverted: Rooms went from 5.3 MB to 2.6 MB settled, small against a scene's
  textures, for about 500 lines of slot bookkeeping and freeze and thaw paths (see [Open questions](#open-questions)).
- **Shared rays.** What a ray hits is the same for every layer, so a ray traced while several layers converge serves
  them all: one traversal, then one fetch of each converging layer's composed outgoing light at the hit. The
  traversal, the dear part, is paid once; each layer adds a fetch and its own sums.
- **Noise.** Each layer is brought under the noise ceiling relative to its own light, since its light may be the only
  one on. Errors of different layers are independent, so their sum is no noisier than each.
- **Limits:** at most 8 lights in the GI, plus emission's layer and the sky's four: 13 layers in all.

## Scenarios

Knowing which sources move, the volume knows which of these it is in, and turns off what it does not need. Each light
is **fixed** (it may switch, dim, recolour, flicker; the default), **constant** or **moving** for the GI. Moving is a
hint for the budget and memory, not a rule: any light that moves converges its layer again, and any that stops
settles.

1. **Everything static, meshes and lights.** Every layer converges once, sharing rays, then settles; nothing runs.
   No hit cache, no re-gather, no coarse estimates for moving lights, no scheduler after convergence. The lights can
   still be switched, dimmed and recoloured, exactly and instantly, which a lightmap cannot. It converges at a far
   stricter noise ceiling, since the time is spent once, during a loading screen if need be (the house: about 10 s on
   Quest at the estimated rate, 0.2 s on desktop, for all layers together; on Quest a few layers at a time, to cap the
   working sets' memory). Baked in the Editor instead (the sky, emission and every Mixed light), the layers load
   converged: lightmaps per light made by this pipeline, with no runtime tracing at all. Every layer keeps its working
   set, though: releasing the BVH and the per-texel buffers once everything has settled is not built.
2. **Static meshes and sun, a dynamic flashlight.** The sun, the sky and every fixed light converge, or are baked, as in
   1, so clouds dimming the sun or a lamp switched on still cost nothing. The flashlight is moving, and its layer is
   the only one that keeps tracing:
   - Only texels the flashlight's light can reach are scheduled: those within its range of the texels its cone lights
     this frame, and the texels those see. Elsewhere its layer stays black and costs nothing.
   - Its layer stops at 50 cm or 1 m: a flashlight's bounce is soft, and coarser texels are under the noise ceiling
     4–16 times sooner, while it moves every frame. Its hit cache exists only at those levels.
   - Its bounce is often one or two bounces deep in practice; higher bounces of a dim light can be dropped, at a loss
     of about the albedo squared of its light.
   - Usually carried by the camera, so the scheduler's camera priority and the flashlight's cone pick the same tiles.
   - Switched off, it costs nothing; switched on again where it was left, it is already converged.
3. **Most meshes static, some objects moving.** Moving objects neither block nor bounce light (see Limits), so the
   layers do not depend on them at all: the texels are as in 1 or 2, and a moving object costs only its probe reader,
   one thread when it has moved. The probes, on static geometry, have layers like the texels, at four SH L1
   coefficients each, and settle with them. Objects that move rarely (doors) are an open question.

## Static geometry and charts

As for Unity's lightmapper and the radiosity package:

- **Contribute Global Illumination** (static flag): blocks light and holds texels.
- **Lightmap UVs (UV1)** with charts split at hard edges (Generate Lightmap UVs, Hard Angle 88°, or seams marked in
  Blender), so a texel never spans two faces of a box. Margins are not critical: each chart gets grids of its own, and
  the atlas repacks charts with gutters of its own.
- **Scale In Lightmap** scales a renderer's texel density.
- A renderer too small for a 25 cm texel per face reads probes, lit like a moving object. A ray that hits one reads
  black, unless it glows, then its emission: as in the radiosity package, a probe reader blocks light but does not
  bounce it.
- Transparent materials neither block nor hold light. Alpha-tested ones (foliage) block as opaque or not at all:
  an alpha test in traversal is a texture read per candidate hit.

**Build Geometry** builds all of it in the Editor. The build also keeps a hash of each of its inputs: the volume's box,
texel size and occlusion radius, and per renderer (named by its path in the hierarchy) its placement, its mesh (the
mesh asset's dependency hash, or its vertices and triangles for a mesh that is not an asset) and its materials (Scale
In Lightmap, transparency, albedo and emission). The inspector hashes them again about once a second and warns, with
each reason, when one differs: a renderer moved, its mesh or materials changed, one new to the build or no longer in
it (removed, disabled, no longer Contribute Global Illumination, or out of the box), or the volume's settings changed.
A build changes the built data's hash, so a bake made on the old build is then out of date too.

The build runs in the background, as a bake does (`TracedGiBuildJob`): the scene's meshes, materials and input hashes
are read on the main thread, the CPU stages (charts, rasterising, the build's hierarchy, buried sample points,
neighbours, records, charts under walls, the atlas, refined pixels, the GPU's hierarchy, probes) run on a worker
thread, cancellable between and inside them, and contact occlusion is traced on the GPU a slice per Editor update, each
slice waited for and sized by its time (about 100 ms), so that no submission keeps the GPU long enough for Windows to
reset it: a fixed slice of 64K points × 256 rays did that on Sponza. A bake's frame budget follows its frame time the
same way. The summary gives each stage's time.

Measured on Sponza (the demo project's `Assets/Gi/Sponza/Traced GI`, 217 renderers, 264,754 triangles, all with UV1; dev
PC): the build took 658 s and wrote 133 MB: 166,530 texels in 9,216 charts, 5,603 tiles, a 2048 × 1620 light texture.
Two stages took nearly all of it, buried sample points (340 s, rays on the CPU's hierarchy) and refined pixels (240 s);
contact occlusion on the GPU took 9 s. Charts under walls are the bulk of the data: 2.1 million refined pixels (48 MB)
and their contact occlusion (23 MB), against 21 MB for the hierarchy and 15 MB for the sample points. Sponza's
overlapping, single-sided pieces set off the refinement far more widely than Rooms' walls do: to bound. Its bake of the
sun and sky traced 6.9 billion rays in 256 s, a 7.6 MB file.

## Data

All per-texel data is in flat GPU buffers, not textures; the only texture is the composed light texture the pixels
read. It is R11G11B10 float, 4 bytes a pixel, half of RGBA half: enough range and precision for HDR indirect light.
Compute only writes it, a typed store; whether Quest's Vulkan driver supports that format as a storage image
(`shaderStorageImageExtendedFormats`) is checked in step 1, with RGBA half as the fallback.

**Levels.** Each chart has a texel grid per level, aligned to its UV bounds, sized so a 25 cm texel covers about
25 cm on the surface. A texel at (i, j) covers the four texels (2i … 2i + 1, 2j … 2j + 1) of the level below, from
2 m down to 25 cm: children are found by doubling, as in a mip chain. A chart's levels stop at the first one where
its grid is a single texel: a 30 cm table leg has a 25 cm and a 50 cm level, not four copies of one texel, each
traced and scheduled on its own.
The volume sets the coarsest size (**Coarsest Texel Size**, 2 m) and the number of levels (**Levels**, 1 to 4, 4 by
default); the finest is the coarsest halved down through them. The sizes named in this document are those of the
defaults.

**Tiles.** Work comes in tiles of 8 × 8 texels at 25 cm (2 m × 2 m), one thread group each. A chart's grid is cut into
blocks of 8 × 8 texels, each placed in a tile. A chart more than 4 texels on both sides gets a tile per block. Smaller
charts, the bulk of a furnished room (the radiosity cabin's clusters held 7 texels on average), share tiles: each is
placed at a position aligned to its size rounded up to a power of two (2 × 2 at an even position, 4 × 4 at a multiple
of 4), so doubling and halving still stay inside it. So do thin charts, at most 4 texels across and longer (the edge
of a wall or a board): their levels stop where their narrow side is one texel, and each of their blocks is placed
aligned to that. Unused slots are marked invalid and never traced.

**Islands.** Each coarse texel has a record per island, most of them one; a texel crossed by the foot of a wall has
two. Each record stores the index of its parent's record, and each 25 cm texel its 50 cm parent's: parents are found
by one read instead of a shift. Children are still found by doubling, and kept if their island matches. Islands nest
by construction: texels connected under a 50 cm texel are connected under its 1 m parent too.

**Per 25 cm texel, shared by every layer:**

| Data | Bytes | Notes |
|---|---|---|
| Sample points | 64 | 4 × (position fp32, normal oct-encoded); buried ones dropped. Coarse texels have none: their rays start from their island's 25 cm sample points |
| Albedo, emission | 16 | 2 × RGB half, packed as `uint2`; per material, its base colour times its base map's mean colour (the Meta pass, per texel, is not built), linear in a linear project, albedo clamped to 0.95 |
| Flags | 4 | island; bits: partly buried, invalid |
| Parent record | 4 | |

**Per 25 cm texel, per layer** (its working set, kept while the layer exists, converging or settled):

| Data | Bytes | Notes |
|---|---|---|
| Direct light | 8 | RGB half, its light's alone at unit strength; a bit marks it stale |
| Incoming light | 16 | RGB fp32 and its luminance's second moment: a running mean in fp16 drifts down, as `f32tof16` truncates on D3D12 (measured in Simple GI) |
| Samples | 4 | its sample count and the error a re-gather added |
| Composed outgoing light | 24 | RGB half, `emission + albedo × (direct + incoming)` as shown (see Compose), in three buffers used in turn: compose writes one, rays read the one written last frame, and the re-gather also the one before it. It is the only light a ray reads, with one fetch per layer, whatever level the light came from. Emission is in the emission layers only |
| Hit cache | 64 | the 25 cm texel index of each of its latest 16 rays' hits, a ring; only for a moving light's layer, and only at the levels it uses |

Coarse records hold the same without sample points, with their albedo, emission and direct light as the area
averages of their island.

**Per baked layer, in the bake's file:** per record its incoming light, per texel its direct light and per probe its
SH (see [Baked lights](#baked-lights)), uploaded into the layer's working set when it loads.

**Per triangle,** split by how often it is read:

- hot, for traversal: its three vertex indices into a shared position buffer;
- cold, read once per closest hit: its chart, and the UV1 of its vertices, so a hit finds its texel.

**Per chart:** its grid origin and scale in UV1, and its tiles. **Per renderer:** its rect in the composed light
texture.

**BVH** of the static triangles, uploaded once and rebuilt only if the static set changes. For Quest, a 4- or 8-wide
BVH with each node's child bounds quantised to 8 bits relative to the node, and nodes in depth-first order with skip
links, so a shadow ray traverses without a stack (a per-thread stack spills to memory on Adreno).

## Load

Everything derived from the static geometry alone is computed once: the charts and their grids, the islands, the
small charts' places in shared tiles, the sample points and the buried ones (32 rays each, as in the radiosity bake),
the atlas, the albedo and emission (the Meta pass, drawn in UV1 space on the GPU) and the BVH. None of it depends on
a light, and none of it is light transport. On PC it runs at load; on Quest, where a BVH over 500,000 triangles on the
CPU takes too long, it is cached by the Editor in an asset with a hash of the static geometry, its materials and the
settings, and recomputed when the hash no longer matches.

## Atlas

The pixel shader samples the composed light texture at UV1 placed by the renderer's rect, so two charts closer in UV1
than a 25 cm texel would share pixels there, and bilinear filtering would blend them: a wall's inside and outside
faces, in one mesh, would share their light. The per-chart grids keep the light apart; the atlas must too. So the
atlas packs each chart's 25 cm grid on its own, with a gutter of two texels, and each renderer gets its charts' UV1
remapped into it as an additional vertex stream (`MeshRenderer.additionalVertexStreams`), which overrides UV1 without
changing the mesh asset. Renderers that share a mesh at the same texel density share the stream. Margins authored in
the UVs then don't matter for leaks.

Static batching cannot keep the streams: it draws its renderers as one combined mesh, built in play mode as the scene
loads and in a player at build time, so their streams are dropped and they fall back to URP's ambient light. It also
gives each of them the combined mesh and an identity placement, which the build's out-of-date check read as every
renderer changed. So a build turns Batching Static off on the renderers it takes (with undo, and says so in its
summary), the inspector warns when one is marked again and offers to turn it off, a build refuses to run in play mode,
and the runtime names static batching when it finds a batched receiver.

### Charts that run under a wall

Gutters keep charts apart, but not the islands within one chart. Rooms' ceiling is one chart over both rooms, its 25 cm
texels laid without regard for the middle wall under it: texel 17 (x 0.125 to 0.373) holds the west room's light,
texel 18 (0.373 to 0.62) the east room's, and the shader's one bilinear fetch blends the two for a texel's width either
side of their boundary, which falls on the wall's hidden top. Measured on the ceiling, contact occlusion off: the east
room's, which the lamp cannot reach, read 0.026 a centimetre from the wall and 0.003 ten centimetres out, seven times
brighter at the wall, with the west room's light; the west room's lost a third of its light toward the wall, 0.140 to
0.095, to the east room's dark, and contact occlusion, filtered across the same boundary, darkened it further with the
east side's corner. A floor running under a wall does the same.

Those charts get **finer pixels** so padding can carry each side's lighting beneath the wall. With room shading enabled,
the builder targets a pixel no wider than half the longest contiguous hidden gap sampled between the records.
This leaves room for the bilinear footprint even when the pixel grid and wall do not align. Refinement is capped at
32× per axis (and a chart's pixels to 2,048 along an axis), so a gap thinner than that, such as a 0.2 m wall against 2 m texels, can still fall below
what the atlas can represent: the build then logs a warning naming the charts and where, since light may blend across the wall there. (The cap was 8×
until 2026-12-09, when a 0.2 m wall against 1 m texels in Playground's cellar needed 16× and leaked.) The built data marks atlases
with the new padding rule. Their steady-state surface shading uses hardware bilinear filtering without a room-ID fetch.
Old room atlases retain the same-room tap filter until rebuilt. **Extra Patches** still shows the room boundary, split-off
record islands and refined pixels.

- **Which charts.** A chart in which two valid texels side by side lie on different sides of something standing on
  it (not neighbours, `FindNeighbours`). Every other chart, walls and furniture each in one room, keeps a pixel per
  texel.
- **Which axis.** Its pixels are split only along the axis such a pair lies on: Rooms' ceiling and floor along x, for
  the middle wall running along z. Only pairs along x or y count: the fetch blends a pixel with those beside it along
  an axis, a wall at an angle separates such pairs along both axes anyway, and diagonal pairs across a wall along one
  axis would split the other for nothing.
- **How fine.** The hidden gap between the two sides is the run of subsamples (3.1 cm) between them that are buried
  or covered by nothing. With room shading, the target is half the longest continuous run. The scale is the smallest
  of 2, 4 and 8 whose pixel fits the target, capped at 8. Without room shading, the builder uses the previous full-gap
  rule. Rooms' 10 cm walls take 4 under that rule, for 6.25 cm pixels.
- **Each pixel's light.** A fine pixel belongs to the texel its subsamples are kept by; one on a texel's other side (a
  texel straddling a wall keeps one side, `KeepLargestSide`) to the neighbouring texel whose sample point it sees just
  above the surface; one buried, covered by nothing, or in the gutter copies the nearest pixel that belongs to one, in
  a straight line, as padding does. Its light is the 25 cm texels around its centre, interpolated bilinearly as the
  fetch would, among those on its own side only (its own texel and its neighbours by `FindNeighbours`), weighed up.
  So a pixel shows the same gradient a pixel per texel showed, except that nothing comes from the other side.
  When no pixel of a chart belongs to a texel, there is none to copy: each pixel then takes the nearest valid texel of
  its chart. Left out, such pixels were never written and showed black: in The Cabin's playground, the underside of a
  log, a strip 4.6 cm high in one row of 25 cm texels, whose sample points all lay on the strip below it in the seam
  between two logs, out of sight of every point on the strip, drew a black line along two walls. Its data grew from
  4,572 to 4,884 KB.
- **Data.** Per refined chart its scale per axis; per fine pixel up to four texels and their weights. Compose also
  writes each texel's light to a buffer, and a pass over the fine pixels blends it into the light texture.
- **Contact occlusion.** A fine pixel gets a contact occlusion block of its own, its 4 x 4 values taken from its
  texel's at their places, so the shader's lookup, four values per pixel of the light texture, stays as it is, and
  the occlusion no longer blends across the wall either.
- **Cost.** Only the refined charts grow, by their scale along each split axis. Furniture standing on a floor separates
  texels too (the floor behind a cabinet against a wall), so a furnished room refines its floor around it, mostly by 2.
  Measured: Rooms refines its ceiling (4 x 1), its floor (4 x 2) and one small chart, 13,216 chart pixels becoming
  19,435, and its light texture grew from 128 x 116 to 256 x 108 pixels (58 to 108 KB) as the atlas's width rounds up
  to a power of two; the cabin refines 15 of its 306 charts, 21,500 pixels becoming 24,883, a 256 x 140 texture.
- **Result.** Rooms' ceiling either side of the middle wall, a centimetre from it, contact occlusion off: the east
  room's 0.0034 against 0.0034 ten centimetres out (0.026 before), the west room's 0.137 against 0.137 (0.095 before).

- **Rays read by pixel too.** A ray that hits a surface reads one texel's record. In a refined chart that is the texel
  the hit pixel belongs to, from a table the build writes (`TracedGiData.HitTexels`), not the texel of the hit's grid cell,
  which may hold the other side's light. Reported in Playground's closed cellar, with the door and note white in a black
  room: one of the 512 room rays hit the ceiling 3 cm inside the back wall and read the eave outdoors, and the room read
  1.8 instead of 0. Data built before the table is read as before.

Not covered: a wall more than a texel thick leaves a buried texel between the two sides, whose padding pixel copies
whichever side is nearer; a gap of a texel or more already keeps the blend nearly hidden.

## Frame

All compute, in one command buffer before the first camera renders (`RenderPipelineManager.beginContextRendering`):
the light does not depend on the view, so stereo VR pays for it once. When no light moved, no multiplier changed and
nothing is left to converge, nothing is dispatched: a settled scene costs nothing.

1. **Lights.** The CPU compares each light with last frame's. A change of colour, intensity or Indirect Multiplier
   (on, off, dimmed, flickering) changes only its layer's multiplier: compose runs, nothing is traced. A change of
   position, direction, range or angles beyond a threshold makes its layer converge again: a light parented to
   something that sways, or animated by a curve, would otherwise do so every frame. A moved layer's light goes into
   the constant buffer with this frame as its move frame.
2. **Schedule.** One dispatch over the tiles builds the frame's work lists on the GPU, where the sample counts and
   noise live: texels whose direct light a moved light made stale, texels to re-gather after a move, and rays for
   convergence and refinement, in a few priority buckets (near the camera, high noise, children far from their
   parent's light). A thread group appends its tiles with one atomic add per wave on the list's counter
   (`WaveActiveCountBits`, then `InterlockedAdd`); a single thread then writes the indirect arguments of the next
   dispatches, cut to the frame's budget. No light value is ever written atomically.
3. **Direct light** (`DispatchIndirect`), into each converging layer for its own light, at unit strength. At 25 cm,
   for stale texels within the budget: the light's falloff and N·L as URP's Lit computes them, times a **shadow
   ray** from each of its sample points to the light, averaged: four rays at most, from the same points at every
   refresh, so a still light always gives the same value and a texel on a shadow's edge holds a fraction, not a coin toss. Range, spot cone and N·L ≤ 0 are tested before the
   rays. A shadow ray stops at the first hit it finds, so it is cheaper than a ray that needs the nearest hit. Coarse
   records take their island's area average of it, so a 2 m texel half in the moonlight through a window holds half
   of it. While a light keeps moving, faster than the 25 cm refresh can follow, coarse records estimate its direct
   light themselves from a fixed set of 16 points spread over their island, a few of them a frame in a fixed order,
   blended over the frames that set takes; when it stops, the 25 cm refresh catches up and its average replaces
   theirs. A texel whose direct light is stale carries a bit, and compose shows it from the nearest level whose
   direct light is current. A still light costs nothing.
4. **Trace and gather** (`DispatchIndirect`), one thread group per tile, its lanes spent on **rays**, not texels: 64
   rays of the 2 m texel, or 4 rays each of 16 texels, so a group is full at every level and its rays start close
   together, which keeps traversal coherent.
   - Each ray starts at a sample point of its texel (for a coarse record, any of its island's), cosine-weighted into
     its hemisphere. Directions come from a low-discrepancy sequence indexed by the texel's sample count and rotated
     by a hash of the texel's index (rotations from consecutive seeds lined up into diagonal stripes in the radiosity
     bake): its error falls faster than random rays', which buys fewer rays to converge.
   - Traced for the nearest hit, once for every converging layer (see [Layers](#layers)). A hit on a front face
     interpolates UV1, finds its 25 cm texel in the hit triangle's chart, and reads that texel's composed outgoing
     light in each converging layer. A hit on a back face reads black. A miss reads black too, except in a sky layer,
     where it reads that layer's SH basis function (or the ambient SH, for a single sky layer) in the ray's
     direction. Rays are not cut short; if they ever are for cost, a ray cut short must not read the sky, or a long
     hall lights itself with it.
   - A small bright emitter is found by few rays and makes speckles (the radiosity cabin's candle top, lit by its
     flame to a hundred times the room's light). A ray's light is clamped to a multiple of its texel's mean once the
     texel has samples.
   - Each hit's texel index goes into the texel's hit cache.
   - The group sums its texels' rays in shared memory and writes each texel once: its incoming light and second
     moment, as a running mean with history capped at about 500 rays (weight `max(1/n, 1/500)`), so it keeps following
     change once converged.
5. **Re-gather** (`DispatchIndirect`, or in the same dispatch as step 4), in a moved light's layer, for some 30 frames after
   its light moves, since the move reaches every texel through the bounces. Switching or dimming a light needs none:
   that is its multiplier. Per texel, with no tracing:
   `incoming += mean over its cached hits of (outgoing last frame − outgoing the frame before)`. The cached hits are
   a random sample of its rays, so this is right on average, and its error is that of 16 rays times the size of the
   move: small for a moving moon or a carried candle, large when a light jumps. That error is added to the
   texel's own, so compose shows a coarser level until new rays bring it back under the noise ceiling, and step 6's
   invalidation cuts the texel's history so they outweigh the estimate quickly. A coarse record re-gathers through
   its island's 25 cm texels, the area average of their deltas: a 2 m record so draws on up to 1,024 cached hits, an
   eighth of a 25 cm texel's error. New rays keep replacing the cached hits, so a texel's error does not stay in one
   pattern.
6. **Refine and invalidate.**
   - A texel's four children are always refined together: they share their parent, its starting value and its
     scheduling. A patch is refined when its parent has converged and the scheduler reaches it. Its children start
     from the parent level **bilinearly interpolated** at their centres, between records of the same island, weighted
     as a few samples, not from the parent's one value: a field of 2 m blocks shows as blocks, and a refined patch
     beside one shows a step.
   - Each patch is shown as soon as it has samples, faded in per texel, never switched over globally:
     `shown = lerp(parent's shown, own estimate, w)`. `w` rises once the record can be shown ([Fading in](#fading-in)).
     A fresh child shows exactly the
     interpolated parent light, so nothing pops, and a texel can draw on several levels at once. Waiting for every
     mesh to finish a level would delay the camera's surroundings for the farthest corner, turn the switch into one
     global pop, and might never happen while lights keep moving.
   - Seams between a refined patch and a neighbour still showing a coarser level stay small: both start from the
     same interpolated coarse light, and only the refined one has added detail. If they show, neighbouring patches
     are refined together.
   - When a texel's light changes by more than its noise explains (the change against the standard error from its
     second moment), its children's sample counts are cut, in proportion to the change, so they reconverge from the
     parent's light instead of showing stale light. Its direct light changing is the noise-free trigger.
   - A record is replaced by its children's area-weighted average only when all its valid children on its island
     are fully weighted; until then it keeps its own estimate, which its children are still fading from.
7. **Compose,** when a layer converged further or a multiplier changed. One thread per 25 cm texel: for each
   layer, it walks its parent records (up to three reads), blends them as in step 6, and writes that layer's shown
   outgoing light into this frame's composed outgoing buffer; then it sums every layer, times its multiplier, into the
   light texture. A padding pass copies chart-edge and buried pixels from the nearest valid texel of their own chart and island, and a
   refine pass fills the finer pixels of charts that run under a wall from the texels' composed light (see
   [Charts that run under a wall](#charts-that-run-under-a-wall)). A
   light that flickers runs compose every frame, about one read per layer per texel: no rays.
8. **Probes** (for small and moving objects): rays from points on a grid, over the whole sphere, accumulated as SH L1
   per layer, scheduled with the texels' budget and summed like the texels' layers. Each probe reader blends
   the probes around its bounds, skipping one that a short ray shows to be behind a wall.

Compute practice, as in the radiosity package: within a dispatch a light resource is either only read (bound
read-only) or only written, never both. The trace reads only the composed outgoing light and writes only the levels;
compose reads only the levels and writes only the composed light. The work lists' counters are the only atomics, one
per wave. The composed light texture is only written by compute, never read back, and nothing is read back to the
CPU. Few large dispatches over work lists, not one per mesh: a ray can hit any mesh, so every shader must reach every
surface's light, and on Quest's tiled GPU each dispatch has a fixed cost. A frame with work is five to six
dispatches.

## Reading the light

The same as the radiosity package's copy of URP Lit:

- At load, each renderer gets an index (`Renderer.SetShaderUserValue`), which finds its rect in the light texture.
- The vertex shader passes UV1, as the atlas's additional vertex stream remapped it, on with the rect applied,
  through URP's lightmap path.
- The pixel shader takes one bilinear fetch as its indirect light, times albedo and the material's occlusion. URP's
  lights add the direct light per pixel, with their own shadows: the light texture holds indirect light only.
- Probe readers evaluate their SH L1 with the pixel normal.

URP's per-pixel point and spot lights need shadows of their own, or their direct light shines through walls whatever
the GI does (found in the radiosity package's cabin).

Those shadows started inside their casters where a light grazes a face standing on the floor: in Rooms the lamp lights
the cabinet's side at about 21° from 5.5 m, and the floor under the cabinet's edge read as lit, the shadow beginning a
few centimetres in, in a step per shadow-map row, at any Depth Bias, Normal Bias or resolution. URP sets a depth bias of
its own around every shadow slice, `SetGlobalDepthBias(1, 2.5)` in `ShadowUtils`, not shown in any setting, and its
slope part, 2.5, pushes a grazed face away from the light by a couple of texels.

(Another shader that reads the light can cast the same way: the volume sets the globals `_TracedGiShadowCull`,
`_TracedGiShadowSlope` and `_TracedGiShadowUnits` for its shadow caster pass's `Cull` and `Offset`, to these values while
it lights the scene and to URP's else, and at load, as an unset global culls nothing.)

So the copy's shadow caster pass takes its shadows from **back faces** and **cancels URP's bias** (`Offset -2.5, -1`;
the global bias adds to a pass's own offset; it is now `-5.5, -1`, see The bright line along a wall's base, and the sun
also draws front faces, see The backstop). A lit surface then compares against its object's far side, not against
itself, so it needs no bias against shadowing itself, and a shadow starts where its caster meets the floor. What bias
remains is each light's own Depth Bias and Normal Bias, and the samples' lights set both to 0 (not the pipeline's, which
Simple GI's scenes share). Rendered with direct light only (no GI, ambient or reflections), hard shadows:

- Rooms: no acne where the lamp grazes the floor at about 20°, on the cabinet or the walls; the ball's, the table legs'
  and the cabinet's shadows start at their contact.
- The cabin (moon, fire, candle) looks as with URP's own pass. With URP's default bias (1, 1) a thin lit line showed
  along the fireplace's edge: bias pushes a back face the wrong way, so the lights keep 0.
- Cancelling URP's bias while keeping front faces does not work: the floor showed acne under the point light (URP gives
  point lights no normal bias, so its slope part was their only angle-dependent bias) and the cabin's moon leaked in
  stripes. Halving it (`Offset -1.5, -1`) left half the strip under the cabinet's edge.
- Under a caster's footprint the floor shows stripes: the caster's bottom face is a back face lying on the floor, at the
  floor's own depth. The caster hides that floor.
- A mesh with no far side (a plane, a single-sided mesh) casts nothing from a lamp: give its renderer Cast Shadows Two
  Sided. From the sun it casts by the backstop below, a few centimetres behind itself.
- A surface whose geometry faces away from a light is its own object's far side: it compares against itself and reads
  as unshadowed. Its N.L normally hides that, but a normal map tilts some of its texels toward the light. In The
  Cabin's playground, whose walls are two open shells of logs, the moon (22.5° high, both biases 0) lit the bark on
  the logs' room side in patches shaped by the shadow map, whether or not the GI ran; URP's own shadow caster pass
  did not, and neither did this one with the normal map off. Two Sided casting on the outer shell hid it, but with no
  bias the outer logs and the roof then showed acne. So the forward pass gates every light's direct light by the
  interpolated vertex normal: a smoothstep from N.L 0 to 0.1, none on the dark side, so a surface facing the light by
  more than that keeps all of its normal-mapped shading. It first faded on the dark side, from -0.1 to 0, and a low sun
  lit the bevelled mortar joints of Playground's cellar walls from behind: most of its specks (2026-12-08, 42,000 lit
  pixels over six views and 324 sun directions, 10,500 after). The hairlines left where two
  surfaces meet are the backstop's (below). The wall's room side then rendered as with URP's own pass, and two renders
  of the moonlit outside before and after differed no more than two renders after (4% of pixels by over 2 levels,
  the GI's own frame-to-frame change). The gate is in the wrappers of URP's `MainLightShadow` and
  `AdditionalLightShadow`, in every variant; the GBuffer pass sets no normal and has none.

### The backstop: front faces too, for the sun (2026-12-08)

Casting back faces alone left hairlines of sun where two surfaces meet, in the corners of Playground's closed cellar: there
the wall that should block and the surface it shades are equally far from the sun, and nothing else covers the edge. No
bias removed them without giving up the contact shadows, and neither did overlapping the walls more or shading MSAA
pixels at their centroid.

So while a volume lights the scene the pass draws both sides (`Cull Off`), and its vertex shader places each side for the
sun (`TracedGiShadowPass.hlsl`):

- It first takes back the 3 texels of slope that the pass's `Offset` moves casters towards the light. Back faces then lie
  where they are, and give every contact shadow.
- Front faces are moved further away, by 3 cm and 5 texels of their slope: the outer side of a wall then stands behind
  the tie in its corner. A lit surface is not shadowed by its own front face, which lies behind it. This also closes the
  bright line along a wall's base (below), which the 3 texels did before.

A wall thinner than the move has no backstop (Playground's 8 cm door has one; pushing 10 cm let its specks back in).
Lamps cast as before: back faces only, their front faces discarded per pixel, with the `Offset`'s 3 texels, as their
texel size is not known to the pass. Without those 3 texels a lamp showed the line along a thin wall's base.

Measured in Playground, against the casting before:

- Six views in the cellar over 324 sun directions: 3 lit pixels (10,500 before).
- The floor behind walls 5, 10 and 20 cm thick: no light beyond what the casting before let through, which was none.
- Six outdoor views over 48 sun directions: darker nowhere on a box on the floor, and in under 800 of 14.7 million
  pixels in the other views. Brighter along the feet of lit faces, where a sawtooth fringe from the 3 texels is gone,
  and on the far floor.
- Close up (views 10 cm across), a box's shadow starts at its edge.

Left over: far away, where a texel is some 20 cm, a sawtooth can still show on a wall under a roof's edge (less than
before). Moving back faces three times as far there hid most of it, and would detach far shadows further.

**The sun's casters get no slope bias** (decided 2026-12-09). A ball's lit side is darkened in 3 to 6% of its pixels,
near the shadow side. One texel of slope bias took that under 1%, and 3 removed it, but already 1 opened a lit slit of a
few millimetres where a box meets the floor. Contacts come first. Open ground shows no acne from 3° of sun up, apart from
a narrow strip at the ground slab's outer edge.

Looked for first (2026-12-08): second-depth casting is this pass already; midpoint and dual-depth maps need a second map;
conservative rasterisation is a hardware extension whose support on the headset is not known; receiver plane bias
addresses the soft filter, not the tie.

### Reflections

URP Lit's environment reflection comes from the reflection probes: without one in the scene, the sky's (the default
procedural sky in Rooms). Nothing occludes it, so every smooth surface in a closed room mirrored the bright blue-grey
sky, most at grazing angles where the Fresnel term is large. Now the reflection is scaled, per colour, by the traced
light against the probes' own light from the same direction: their blurriest mip, without screen-space reflections,
capped at 64 times. A texel receiver compares at its normal, the only direction the light texture holds; a probe reader
along its reflection, from its SH. The reflection keeps its detail and takes the brightness and colour of the light that
reaches the surface: dark in a closed room, warm by a fire. Since the scale compares with whatever the probes hold, a
reflection probe placed in a room (which already sees that room's light) is scaled by about 1 and stays as it is. One
extra blurry cubemap fetch per pixel. It is a copy of URP's eleven-argument `GlobalIllumination`, in `TracedGiLit.hlsl`,
as Simple GI's is: redo it on a URP upgrade. Screen-space reflections, where on, are scaled with the probes'.

The scale is only as right as the traced light. In The Cabin's playground, whose materials are white with dark
textures, the albedo was the base colour alone (0.95 after the clamp) until the base map's mean was taken into it, and
the traced light came out about ten times what the room renders (0.3 on the walls against a capture averaging 0.044).
The scale then sat at its cap of 64 over most of the room, and a smooth floor at a grazing angle mirrored the room
far brighter than the room itself. With the logs at 0.11 and the floor at 0.03, the traced light fell to a tenth and
the floor's reflection to the brightness of what it reflects.

### Captured probes

A reflection probe baked to a file goes stale when the light changes, and Unity's Baked type also runs its lightmapper:
in a scene with Baked Global Illumination on, pressing Bake on such a probe baked lightmaps too. In Play Mode the volume
captures probes itself (**Capture Reflection Probes**, on by default): every enabled probe in its box of type **Custom** with no
cubemap is rendered with `ReflectionProbe.RenderProbe` into a render texture and given it as its custom cubemap. A
probe with a cubemap of its own is left alone. The texture is never saved: the scene keeps an empty slot (the probe's
capture exposure is saved, so saving after a capture changes that number).

- **Edit Mode.** The GI preview still runs. On Unity 6000.7.0b11, the native probe API accepted an Edit Mode request but
  did not render any faces while the Scene view redrew. After entering Play Mode the request rendered its six faces but
  its old render ID still reported unfinished. Keeping automatic requests in Play Mode avoids carrying stale IDs across
  the transition.
- **When.** Once the light of the last change shows at its coarsest level: the 2 m records have their rays and have
  faded in, or nothing is left to solve. Since 2026-12-08 that is within seconds ([Fading in](#fading-in)), so a capture
  holds rougher light than the figures here, measured before. The finer levels are not waited for: in the playground in the Editor, from a
  restart, the coarse level was ready within about 14 s and everything settled after about 2 minutes, and the capture
  taken at the coarse level differed from one taken settled by a median of 2 to 3% per pixel (95th percentile up to
  22%, face means within 4%). It is taken again after a change (a light added, or one moved that is not directional),
  when a sun has moved far enough (below), when the layers' multipliers have changed by more than a quarter of their
  sum (a light dimmed or switched, the sky changed: nothing traces for those; flickering lights' layers are left out),
  or when the probe's position or capture settings change. At least 2 s between two captures of a probe. Where no level
  is ever solved (a light moving every frame, its moves not deferred), a capture due for 20 s is taken as the light is,
  and again once a level shows. Geometry or materials changing is not seen: `RecaptureReflectionProbes`.
- **The sun's schedule.** A directional light calls for a capture once it has turned far enough since the last one,
  by its elevation (**Probe Sun Step**, a curve): 2 degrees from -8 (past civil twilight) to 10 up, 6 at 30, 15 from
  60. Lower than -8 it calls for none. At latitude 45 at an equinox that is a capture about every 8 minutes of the
  day's own time from 05:15 to 07:00 and from 17:00 to 18:45, every 25 to 45 minutes in the middle of the day, and
  about 50 in a day. The multipliers' rule adds captures where the sun's colour and brightness change fast.
- **Cost.** One probe at a time, one face a frame (`ReflectionProbeTimeSlicingMode.IndividualFaces`, set for the
  capture and then put back): 6 frames of one camera each, then 2 for the mips. Traced Surface GI Auto Exposure sets
  reflection cameras to a fixed EV of 8 for every face. The player camera keeps adapting during captures.
  On the dev laptop (AMD integrated GPU), in the Editor, the playground at 128 pixels: a probe's face camera (which
  renders at 256 and is scaled down) took 2.2 ms of main thread time (median of 48, 1.7 to 2.5). A test camera
  rendering faces, 6 against 24 before one GPU wait, took 3.0 ms a face in all, 2.1 of it on the CPU: about 1.0 ms
  with nothing to draw (URP's cost of a camera), 1.3 ms the shadows, 0.5 ms the objects and 0.15 ms the sky. So it is
  mostly the cost of one more camera with its shadow maps, not of its pixels. A player build, the GPU time alone and
  the mips' filtering are not measured.
- **How it shows.** Until its first capture the probe has no texture and the surfaces reflect the default reflection.
  Each capture goes into a new texture, shown when finished.
- **Changes during capture.** A light change can make a probe due again, but its in-flight capture finishes first.
  The next capture uses the latest lighting after a two-second cooldown measured from completion. If Unity rejects a
  request or it is still unfinished after five seconds and at least sixteen update frames, the probe keeps its last
  finished cubemap and gives up the capture slot. It can retry without time slicing after ten seconds. The oldest
  eligible request goes next so a repeatedly failing probe cannot monopolize the queue.
- **Exposure and range.** One capture holds sky and room together: the cubemap is half float, and URP records the
  exposure it was captured at in the probe's `exposureValue` and undoes it when shading. In Forward, a mirror sphere in
  the playground's room read 4.5 with a capture in memory, 4.7 with a Realtime probe and 4.1 with the same probe baked
  to an `.exr` (compressed to RGBM).
- **Not measured yet.** The mips' filtering, a Quest and a player build.

### Placing probes

**Place Reflection Probes** on the volume runs the room search and adds one probe to each room that holds none: an
ordinary probe, Custom without a cubemap, under a **Reflection Probes** object in the scene, to be edited or deleted.
It is not done at runtime: a bad placement can then be moved, and a probe not worth its captures deleted.

- **Position.** In the layer of the room's voxels nearest 1.5 m above its floor (halfway up a lower room), the voxel
  farthest from anything that is not the room, so clear of walls and furniture; among equals the one nearest the middle
  of the room's box, which for an L-shaped room need not be inside it.
- **Box.** The room's box and a voxel more, with box projection and a blend distance of 5 cm: URP fades a probe out
  towards its box's faces, so the room's surfaces must lie just inside them.
- **Not placed.** The exterior, which includes any space open to the volume's boundary (the playground's room has no
  roof, so the search finds no room there), and hidden cavities.
- **Rooms sample:** 7 probes in its 7 rooms, all captured.
- **The URP asset** needs **Box Projection** on for the fitted boxes to count, and **Probe Blending** for a mesh
  running through two rooms to reflect both. The demo's GI quality levels' desktop asset has both on, and its probe
  atlas off.
- **Forward and Forward+** (2026-12-05), with box projection, blending and, for Forward+, the probe atlas switched on: in the Rooms sample with every floor made a mirror, each room's floor reflected its own room from the
  captures in both, and the two renders looked the same. The sample's floors span two rooms at most.
- **Open:** splitting an L-shaped room into two boxes. In Forward a renderer takes two probes at most, by its own
  bounds, so a mesh running through more rooms than that cannot reflect them all; Forward+ picks per pixel.
### Contact occlusion

The traced light already holds occlusion at the texels' scale: a texel under a table or in a corner gets fewer rays that
reach light. What 25 cm texels cannot show is the occlusion finer than them: the dark line where a box meets the floor,
or two walls meet. The build adds it, from the static geometry alone, so it costs the frame nothing but a texture fetch:

- Each texel holds 4 x 4 values (6.25 cm at 25 cm texels). They are traced from the texel's rasterised subsamples, 8 x 8
  (3.1 cm apart), each of its own, and each value is the mean of the 2 x 2 subsamples in its part that are seen.
- From each subsample, 256 cosine-weighted rays as long as the volume's **Occlusion Radius** (12 cm by default), R2
  low-discrepancy and rotated per point, traced on the GPU against the built hierarchy
  (`Editor/TracedGiContactOcclusion.compute`). A ray hitting at distance t blocks by 1 - t / radius. Short rays keep it
  to what the texels miss: anything farther than a texel the traced light already shades, and longer rays would shade
  it twice.
- A subsample whose rays hit back faces more than a tenth of the time is buried under or inside geometry, and is not
  seen, nor is one no triangle covers; a part with no seen subsample takes the mean of its nearest seen parts in the
  block. Where two surfaces meet, one usually runs on into the other (a wall down into the floor slab, or the slab on
  under a wall), and its points just past the seam are buried. Kept black, as they were at first, filtering spread them
  onto that surface's visible strip at the seam, a heavy dark band, while the surface that ends at the seam showed only
  its true, paler occlusion: the shading sat on one side of a corner, the floor in one place and the wall in another.
  Traced instead from one point per part, the mean of its subsamples, a texel mostly under a bench with a 3 cm strip in
  front of it had every point buried, kept no block and read open: a light line along the bench's foot, the darkest
  shading a few centimetres out from the corner. From the subsamples, that strip keeps its own value from 1.5 cm out
  (0.6), and the floor reads 0.6, 0.81, 0.94, 0.99 going out from the bench, darkest at the corner, which a test checks
  on a wall standing into a slab.
- Only the texels with some value under 250 of 255 keep a block of 16 bytes: at a 12 cm radius, in Rooms 832 of 5,050
  texels, in the cabin 1,525 of 5,139. Rooms builds in 1.9 s with it, the cabin in 5.1 s.
- On disk it stays sparse. At load it is expanded into one dense R8 texture at four times the light texture's
  resolution, each light texture pixel's 4 x 4 square its block: a padding pixel takes its texel's block stretched
  outward per axis (its edge column or row repeated), so filtering across a chart's edge does not reach the open; a
  pixel without a block is open (255). Receivers read it with one hardware bilinear fetch at their light texture UV and
  multiply their indirect light by it, and so their reflection (the reflection's scale compares the occluded light).
  In the cabin (512 x 276 light texture) it is 2048 x 1104, 2.2 MB; an atlas wider than a quarter of the GPU's largest
  texture fails to load with a message saying so.
- The volume's **Ambient Occlusion** switches it: off, the shader skips the fetch.
- How it looks is set on the volume, the last two without building again:
  - **Occlusion Radius**, at build time: how wide the shading along a corner is. At first rays ran a texel's size,
    25 cm, and the walls' corners showed a broad grey band.
  - **Occlusion Strength**: the value is raised to this power, 2 by default. Squaring keeps the open floor open and
    deepens what is already dark, the line at a seam and the foot of a thin leg: a 6 cm table leg blocks little of what
    a point beside it sees (0.7 at its foot), and at 1 it hardly showed.
  - **Occlusion On Direct Light**, 0.5 by default: how much the occlusion also darkens the lights' direct light, as
    URP's SSAO does by its Direct Lighting Strength. Physically the occlusion is the indirect light's alone, but where a
    lamp lights the leg and the floor around it, the indirect light is a small part of what shows, and the contact
    shading only reads through the direct light. URP applies its SSAO to direct light only under its own keyword, so
    `TracedGiLit.hlsl` wraps URP's `MainLightShadow` and `AdditionalLightShadow`: it includes `Shadows.hlsl` first,
    defines functions that call the originals and multiply in the occlusion, and redirects the two names with macros
    before `RealtimeLights.hlsl`, whose `GetMainLight` and `GetAdditionalLight` call them, is included. Forward and
    Forward+ only: deferred lighting evaluates the lights in a pass of its own.

  Rendered from beside the table in Rooms: at 12 cm, strength 2 and 0.5 on the direct light, the corners are narrow
  lines and the legs' feet show a soft contact shadow; at 25 cm and strength 1 (the first defaults) the corners are wide
  bands and the legs show none.

What it costs: 4 bytes of GPU memory per light texture pixel for the index, and 16 per block: 71 KB in Rooms and 128 KB
in the cabin at a 12 cm radius, against 232 KB and 416 KB laid out densely, 4 times finer than the light texture, as it
was at first.
Eight buffer loads per receiver pixel. Compressing the blocks to 4 bits a value, or a 16-bit index where the blocks
number fewer than 4,096, would cut it further if Quest needs it. It does not darken probe readers (they have no texels).

### Exposure

GI makes light levels vary far more than URP's flat ambient light, and real-world levels vary by eighteen stops
between sun and moon, so a fixed exposure fits neither. `TracedGiAutoExposure` models the parts of human vision a
display needs: the eye's adaptation, how far it goes in the dark, where the eye looks, and rod vision at night. It
drives URP 6.7's pre-exposure: the Exposure volume's fixed EV, with Use Exposure on in the Graphics settings. URP then
shows a pixel times 2^-EV, multiplied in by each shader into its own lighting, which it sums in full float, so a sun
at 31,800 does not overflow half floats, and there is no full-screen pass of its own (Quest).

- **Units.** A light's intensity is its illuminance in lux divided by pi, so a white surface renders at its luminance
  in nits (URP's Lit has no 1/pi in its diffuse term): sun 31,831 (100,000 lux), full moon 0.080 (0.25 lux), a candle
  0.32 (1 cd), a fireplace fire about 32 (100 cd; 100-300 cd for a lively one). Skies by their luminance: a clear
  day's about 6,000 nits on average, a moonlit night's about 0.003, and the ambient probe taken from such a skybox is
  the sky's light. Emissive things are in nits too: a flame's core is about 10,000.
- **Tonemapping.** The eye compresses highlights; a display clips them. Without a tonemapper everything above 1 after
  exposure clips to white: a window ten stops brighter than the room, a moonlit patch the exposure has lifted, the
  flame in front of the fireplace's bricks. Pair the component with AgX in the scene's volume (about 16 stops; its
  contrast 0.9 rather than 1.19 keeps a little more of the highlights), HDR on in the URP asset, and post-processing
  on for the camera. LDR colour grading is enough: URP tonemaps the HDR colour in the uber pass before the LUT. Check
  that the renderer has post-processing at all: a URP renderer without post-process data runs none, silently (The
  Cabin's mobile renderer, so the tonemapping never ran on its Quest). On a tile-based GPU (Quest) use URP 17.7's
  On-Tile Post Processing renderer feature with Tile-Only mode instead of URP's post-processing: it reads the colour
  in the same render pass and resolves MSAA in the shader, covering tonemapping, the grading LUT with its curves,
  colour adjustments, vignette and film grain. Measured in The Cabin on a Quest 3: no cost against the final copy
  the frame makes anyway.
- **Metering.** Every 8 frames (Meter Interval) a hidden camera renders the main camera's view (its pose, field of
  view, culling and renderer) into a 64 x 64 HDR target of its own, already pre-exposed, which is read back
  asynchronously. It used to downsample the frame itself after transparents; on a Quest that read broke the render
  pass and wrote the 4x multisampled image out to memory to resolve it, 0.7 ms a frame, and Tile-Only mode forbids
  it. The camera costs the scene's draw calls and shadow map once more per measurement: 0.03 ms a frame measured on
  the Quest. The weighted log-average of the pixels between the 30th
  and 98th percentile of weight, ordered by luminance, times 2^EV, is the scene's: a plain log-average was ruled by a
  moonlit room's black pixels and pinned the exposure at its limit. The weight favours the middle of the view, where
  the eye looks (a Gaussian 0.12 of the view's width wide, mixed 85% with an even weight), so the eye adapts to a window or
  a fire it looks at rather than only to the room. In VR the camera's pose is the centre eye's.
- **Adaptation.** The target EV puts the average at middle grey (0.18), plus up to 2.5 EV darker below a scene EV of
  2 down to -2, so that night stays dark; it moves at 1.5 EV a second while brightening and 3 while darkening, faster
  the further it is, between EV -2.5 and 16. The lower limit is how much the dark-adapted eye makes up for darkness,
  not how dark the eye can see: at -2.5 a moonlit white surface (0.06 nits) shows as a dim grey. At -8, its first
  value, the exposure multiplied moonlight 256 times, and a moonlit table looked sunlit.
- **Rod vision.** Below about 0.04 nits the eye sees with its rods: no colour, a shift towards blue. The share of rods
  at a luminance L is 0.04 / (0.04 + L) (Krawczyk et al. 2005), per pixel: the component's hidden volume carries Color
  Curves whose Lum vs Sat curve takes that share of the colour away and whose red, green and blue curves then tint
  the grey that is left by the same share. A display value x is a luminance of about x * 2^EV (the tonemapper's toe
  is close to linear), so the curves are rebuilt whenever the EV moves by 0.05. A moonlit room is grey-blue while the
  part the fire lights keeps its colour; by day nothing visible changes. Built for LDR colour grading, where the
  curves see display values.
- **Following a sudden change.** From a black cellar, daylight is 14 stops over-exposed, and at the usual rate and
  metering interval a door opening whites the screen out. Game code that knows the light is changing quickly (a door
  swinging, a lamp switched on) calls `Follow(seconds)`: for that long the view is metered every other frame and shown
  at most 2 stops brighter than its target, the rest adapting as ever. The extra metering renders cost only then. Two
  frames of dazzle remain, the light's compose and the readback's delay. Not automatic: detecting the change would
  take that metering all the time.
- **Not modelled.** Local adaptation: the eye adapts to each part of the view, so from across a sunny room it sees
  both the room and, through the window, the outside. A global exposure must choose; the centre weighting adapts to
  the window once the eye is on it and it fills the middle of the view, and a local tonemapping pass would be the
  next step, at the cost of a full-screen pass. The middle's metering may differ from the whole view's by only 2 stops
  (Centre Bias EV), so that a dark object filling the middle (a black sign in daylight) does not light everything
  else up, and no pixel counts for more than 5 stops (Range EV) below the view's bright part (its 90th percentile), so a
  big dark thing is not metered as the black it is. The view's brightest 2 % may lie at most 1.5 stops (Highlight EV)
  above the metering, so the sunlit brick beside a black sign filling the view keeps its colour, not white. Nor glare, or the loss of acuity at night.
- **Against Simple GI's.** `SimpleAutoExposureFeature` (Simple GI) predates URP's exposure: it scales the finished HDR
  image in a full-screen pass, needs an HDR target, and stops at EV ±8, too narrow for the sun, whose sun-lit image
  can overflow half floats before it is scaled. It meters on the GPU with no readback, which this one does not.
- Measured in The Cabin's playground, in the Editor: night by moonlight EV -2.5 (its limit; scene average 1e-6 nits),
  by the fire about 0 (0.03 nits), by day 6 to 7.6 (13 to 35 nits, the sky's light through two small windows
  included).

## Lights

- Up to 8 lights, directional, point and spot, at colour × intensity × Indirect Multiplier.
- Each has a layer of its own (see [Layers](#layers)) and is **fixed** (the default), **constant** or **moving** for
  the GI (see [Scenarios](#scenarios)).
- **Switching, dimming, recolouring and flicker are free and exact:** its layer times this frame's colour ×
  intensity × Indirect Multiplier. A flickering fire's bounce flickers with its flame; see
  [Flickering lights](#flickering-lights) for how that costs no compose.
- A moving light (a carried candle, the moon over the night) converges its layer again: coarse direct light
  estimated every frame and the re-gather of its texels' cached hits for its bounce; the 25 cm direct light catches up
  when it stops, and the layer settles again.

### Flickering lights

A multiplier that changes every frame (a fire's flicker) used to compose the light texture every frame, and with it
pad, refine, fade and the probe readers: on the Quest 3, about 1.0 ms of compute a frame, and 1.8 ms of GPU time
with the wait between the compute and the eye pass, though nothing had moved and no ray was traced. So a light that
flickers gets a light map of its own:

- **Which lights.** A light whose multiplier changed in at least 6 of the last 8 frames takes one of two flicker
  slots, and keeps it until its multiplier has not changed for 32 frames (half a second at 72 Hz). TracedGiLights
  finds them; the volume's **Flicker Maps** switches it.
- **Composing.** Compose leaves the slots' layers out of the light texture and writes each at unit strength into its
  slot's map (same size and format), and the probe readers' SH likewise, after their own. A light taking or leaving a
  slot composes once.
- **Reading.** The Lit copy adds each slot's map times its multiplier, set every frame (`_TracedGiFlicker0`, `1`), and
  the readers' SH likewise. So a flicker changes two shader values and composes nothing: the bounce stays exact, as
  the light is linear in each layer's multiplier.
- **Only while used.** The extra reads are compiled in under the `_TRACED_GI_FLICKER` keyword, which the volume sets
  while a slot holds a light. Compiled in but unused, they still cost the eye pass about 0.15 ms on the Quest
  (registers it reserves for them).
- **Cost.** Two more light-sized textures (1.1 MB in the cabin); one more filtered read per receiver pixel and slot
  in use.
- **Measured** on the Quest 3 (CPU and GPU level 3, The Cabin's benchmark, two runs): the cabin with its fire lit
  went from 10.10–10.15 ms of GPU time a frame to 9.47–9.56 ms, with Traced GI recording in no frame where it had
  recorded in every one; at night and by day, with no light flickering, 7.77–7.98 ms against 7.72–7.91 before.

### Baked lights

A light that stays put need not converge at every load. The volume's **Bake** converges emission's layer, the sky's
four and the layers of the lights whose Mode is **Mixed** (Unity's own meaning: real-time direct light, baked indirect
light), and saves them next to the built data, so they start solved.

- **No frame to keep.** A bake runs a runtime of its own on Editor updates, a slice of time each, with the whole
  volume as each frame's budget, in the background (Unity's background tasks, cancellable), and with **Bake Rays Per
  Texel** averaged rays per record (16,384 by default) against **Rays Per Texel** at runtime (4,096): a quarter of
  the noise's variance.
- **What it saves,** per layer: per record its incoming light, per texel its direct light, per probe its SH; a light's
  layer also its placement. The sky's layers hold for any sky, so no ambient probe is kept (version 2 of the format;
  a version 1 bake is refused and asks to be baked again). Tied to the built data by a hash of it, and by its counts.
- **Loading is setting solved.** When a layer starts (emission's and the sky's on the runtime's first frame, a light's
  when it gets a layer), its baked light is uploaded after the layer is cleared: every record with all its rays, no
  spread, shown fully, its direct light and its probes' SH. Nothing traces it; its direct light is not computed again.
- **What still converges:** a light placed otherwise than when it was baked converges at runtime from nothing, and
  the inspector says which. A baked light moved while running is cut and
  converges like any light that moves, from its baked light. Colour, intensity and the Indirect Multiplier are
  multipliers, so a baked light can be dimmed, switched and recoloured.
- **Out of date.** The inspector compares the bake with what a bake would hold now and warns with each reason, the
  button then reading Bake Again: built again since (a hash of the built data, kept while its file is unchanged), a
  baked light moved (or its range or spot angles changed), a baked light no longer static (its component disabled, set
  back to Realtime, its Indirect Multiplier 0, deleted), a static light not in the bake. A light's colour, intensity
  and Indirect Multiplier are not part of a bake, nor the sky. Checked on Rooms, one change at a time.
- **Lighting scenarios.** A static light is one whose component is enabled, whatever its GameObject: a scenario that
  switches its sun or moon by activating a parent (day and night) still has it baked. The bake finds lights under
  inactive GameObjects too and traces their layers at unit strength like any other (their multiplier stays 0, which only
  composing reads). At runtime a light whose GameObject is inactive takes no layer; activated, it is found at the next
  search for lights (30 frames at most) and its baked layer loads, and deactivated again it keeps its layer at 0.
  In The Cabin's traced GI playground, sun, moon and fire baked together in 3.7 s; then, with the moon at load, the
  fire lit, a switch to day and back to night, every layer loaded baked and no ray was traced at runtime. A test bakes
  a lamp under an inactive parent and finds its direct light and bounce as baked active. The sky follows the
  scenario through its layers (see [Layers](#layers)): each scenario keeps its own ambient probe, and switching it
  recomposes the sky's light.
- A change to an emissive material's emission is part of the build, not the bake: it marks the build out of date
  (see [Static geometry and charts](#static-geometry-and-charts)), and building again marks the bake out of date.
- The lights a bake holds are kept on the volume (a build cannot read a light's Mode), so lights renamed or deleted
  since are left out until the next bake.

Both samples' lights are Mixed and baked; with no Lighting Settings asset and nothing baked by Unity, URP still draws
them as realtime lights. Measured on the dev PC: Rooms (the lamp) traced 157 million rays in 1.7 s (1,201 frames at
16,384 rays per texel), a 205 KB file; the Cabin (moon, candle and fire, whose flicker only scales its intensity) 424
million in 4.9 s, 643 KB. Opened from disk, each started with every layer solved, traced nothing, and settled 100
frames in. A test bakes a lamp, loads it into a fresh runtime (nothing traced, the light
within 2 % of the baked), then moves the lamp: it converges to within 3 % of where a fresh start ends.

## Cost

Estimates, not measurements. Rays per texel to converge: about 500 with random directions, fewer with the
low-discrepancy sequence. Ray rates for software tracing of a BVH in a compute shader: Quest 3 about 1.5 million rays
per second within 1 ms a frame, about 21,000 rays a frame at 72 Hz; a desktop GPU about 75 million (with a few
milliseconds), and hardware ray tracing about 10× that. A ray costs roughly the logarithm of the triangle count, so
500,000 triangles cost a few times more per ray than 600, not hundreds. Every figure below rests on the Quest rate,
which is why it is measured in step 2 of the plan.

The cabin. Its surface, not its 140 m² of floor: the radiosity bake of the same cabin measured 5,589 texels at 25 cm
on its 51 static renderers, walls, ceiling, both faces of every board and the furniture. The coarse levels hold at
most a quarter of the level below each; small charts stop earlier.

| Level | Texels, at most | Rays to converge | Quest | Desktop |
|---|---|---|---|---|
| 2 m | ~90 | ~45 k | instant | instant |
| 1 m | ~350 | ~0.17 M | ~0.1 s | instant |
| 50 cm | ~1,400 | ~0.7 M | ~0.5 s | instant |
| 25 cm | ~5,600 | ~2.8 M | ~2 s | 0.04 s |

A furnished house of 500,000 triangles, about 2,000 m² of surface (every face, as in the cabin):

| Level | Texels | Rays to converge | Quest | Desktop, software | Desktop, hardware RT |
|---|---|---|---|---|---|
| 2 m | ~500 | ~0.25 M | ~0.2 s | instant | instant |
| 1 m | ~2,000 | ~1 M | ~0.7 s | instant | instant |
| 50 cm | ~8,000 | ~4 M | ~3 s | 0.05 s | instant |
| 25 cm | ~32,000 | ~16 M | ~10 s | 0.2 s | instant |

Direct light for the house: 32,000 texels × 3 lights × 4 sample points is about 400,000 shadow rays for a full
refresh, some 20 frames of Quest's whole budget, once per light and again only when it moves. A sun that
moves continuously would take 128,000 shadow rays a frame at 25 cm, six times the budget, hence the coarse estimates
while a light moves.

Rays to converge depend on the noise ceiling: about 500 random rays give some 2 %, and 1 % takes about four times as
many, fewer with the low-discrepancy sequence. The tables use 500; at a 1 % ceiling, fine detail takes longer to
arrive on Quest, while the coarse levels, shown meanwhile, are under it far sooner.

Layers converging together share their rays: the tables' times hold for all of them at once, plus one fetch per
layer per ray. The re-gather after a light moves reads 16 cached hits per texel of its layer, about 0.7 million
reads a frame for the house and no traversal, for some 30 frames. Switching or dimming a light costs a compose:
32,000 texels × one read per layer, no rays.

Memory, for the house:

| Data | Size |
|---|---|
| Shared per texel (sample points, albedo, emission, flags), 88 bytes at 25 cm, less for coarse records | ~3 MB |
| Working set per converging layer, 52 bytes a texel and record | ~2.2 MB |
| A moving light's hit cache at 50 cm and coarser | ~0.7 MB |
| The light texture, R11G11B10, with gutters | ~0.2 MB |

Eight lights and a sky layer keep their working sets, settled or not: about 20 MB, so Quest would want fewer layers
or freezing (built and reverted, see [Layers](#layers)). A binary BVH of fp32 boxes over 500,000 triangles would be
30–60 MB, the largest item on Quest; the wide, quantised one with indexed triangles should be about a third of that
(an estimate, to measure in step 2). Releasing everything but the light texture once a scene has settled is not
built.

Against the precomputed radiosity on the same house: no bake (its CPU bake takes minutes) and no 25 MB of baked
occlusion, but a ray budget while anything changes and fine detail that lags moving lights by seconds.

### Profiling

Every frame's GPU work sits inside profiling samplers (`TracedGiProfiling`): **Traced Surface GI** around the whole
update, and inside it one per stage, in the order a frame runs them: Clear (with loading baked layers), Cut, Direct,
Regather, Schedule (with the trace's arguments), Trace (all levels), Probe Trace, Readers, Fade, Compose, Pad and
Refine. A frame with nothing to do records none. The C# side of a frame (the lights' changes, the readers,
recording the commands) is the CPU marker **Traced Surface GI.Record**. The names show in the Profiler, the Frame
Debugger and GPU captures in every build, for the cost of a begin and end marker each.

Timings are measured only while `TracedGiProfiling.Recording` is on, since that adds GPU timestamp queries around
each stage: then each sampler's `gpuElapsedTime` and `cpuElapsedTime` hold the last frame's milliseconds, in a
player too. That is what a benchmark reads on Quest. The stages' sum is less than the whole update's time; the rest
is the gaps between dispatches.

First reading, The Cabin's playground in the Editor on a GTX 1080, at night with the fire just lit (a baked light, so
its layer loads converged and nothing is traced): the update 0.57 ms, of which Compose 0.10, Readers 0.08, Pad 0.08,
Fade 0.02, Refine 0.01.

## Limits

- Static geometry blocks and holds light; moving objects read probes and don't block.
- Diffuse only.
- Fine detail converges over seconds on Quest. Switching, dimming and recolouring a light are exact at once. After
  a light moves, every level of its layer follows at once through the re-gather, softer the larger the move, until
  new rays settle it.
- Early light over noise-free light: until a record can be shown ([Fading in](#fading-in)) a texel shows its
  parent's light; detail shown early can be rough until more rays arrive.
- 25 cm is the finest level; detail below it comes from occlusion maps and SSAO.
- Up to 8 lights in the GI, each a layer; 13 layers in all with emission's and the sky's four.

## Current state

Steps 1 to 6 of the [plan](#plan) are built in `package/`, and step 7 measured on the dev PC; each has a section
below, then the cabin; baking is described with the lights (see [Baked lights](#baked-lights)). Step 1: the Editor's **Build
Geometry** lays out the charts, their grids at four levels, the tiles, the islands, the sample points and the atlas;
at load the volume gives each receiver its UV1 in the atlas as an additional vertex stream, and a compose pass writes
the R11G11B10 light texture, which Traced Surface GI/Lit reads. At step 1 no light was traced yet, and the texture
showed a debug view, each texel's albedo or a colour per record, at a chosen level: still the volume's **View**.

Measured on the Rooms sample (`package/Samples~/Rooms`; since then a two-room wing with a window each was added to its south-east, an L, and these numbers are of the first two rooms): two rooms of Unity cubes on one 8 m × 4 m floor slab, the
wall between them standing on it off the texel grid (x = 0.37 m), with a doorway, and a table, a cabinet, a crate and a
bench.

| | |
|---|---|
| Static renderers | 19, 228 triangles, 114 charts (46 small, 48 thin) |
| Records per level | 5,016 texels at 25 cm; 1,306 at 50 cm, 379 at 1 m, 118 at 2 m |
| Tiles | 130, 60 % of their slots holding a texel |
| Light texture | 128 × 116, R11G11B10 (supported as a storage format on the dev PC's AMD GPU, Direct3D 12) |
| Data | 822 KB |
| Build | 1.0 s, on the CPU of the laptop it was developed on |

- **The 50 cm records split at the wall; the 2 m records do not, through the doorway.** A 2 m texel of the floor that
  the wall crosses holds the texels on both sides of it when they join through the doorway within that texel: one
  island, rightly, since light passes there. In the tests' closed wall, it splits into two.
- **Thin charts share tiles.** A chart is *thin* when its narrow side is at most 4 texels and its long side more (the
  edges of walls, boards and the slab, 10 cm across and up to 4 m long, and faces up to 1 m wide). Its levels stop
  where its narrow side is one texel, and its 8 × 8 blocks are placed in shared tiles like small charts, aligned to its
  coarsest texel. Before, each got whole tiles of its own: the sample took 218 tiles, 98 of them holding 658 texels of
  46 charts one or two texels wide, a tenth of their slots. A face 1 m wide and long now has no 2 m level, only 1 m.

Where it differs from the design, for now:

- **The build always runs in the Editor,** on PC too, and is saved with the scene, as the design has it for Quest. The
  buried sample points and the islands are found with rays on the CPU, against a median-split hierarchy of the static
  triangles (`TriangleBvh`, a copy of the radiosity package's), until step 2 brings tracing to the GPU.
- **Albedo is the material's base colour** (`_BaseColor`, else `_Color`), as in the radiosity package, not the Meta
  pass: textures don't colour it yet.
- **Each receiver has its own stream** of UV1 in the atlas, absolute, not one shared by renderers of the same mesh and
  density with a rect per renderer; the shader passes it through. Its UV1 is placed per chart, at the chart's own
  density along u and along v, so Unity's cube, stretched by an uneven scale, still gets square texels.
- **The ray offset** follows Wächter and Binder, as the design says (`TracedGiBuilder.OffsetRayOrigin`).
- **A texel straddling the foot of a wall keeps one side** (as in the radiosity package), and the pixels of its other
  side, up to a texel from the wall, read it. Which side matters: in the Rooms sample the south wall runs 5 cm past
  the east wall's outer face, and the texels at the end of its inner face (8.6 cm in the room, 10 cm in the east wall,
  5 cm outside) kept the outside, by one sample point each way, so the room's south-east corner glowed with sky light.
  A texel that loses a sample point is now decided by its subsamples, on an 8 × 8 grid: sorted into sides (buried ones
  out, neighbours joined when they see each other just above the surface), it keeps the side with the most area,
  weighed by how enclosed it is (times the share of its rays that do not escape to the sky). By area alone the bottom
  texel of that column, open down to the ground outside, still went outside: sky light leaking into a room shows far
  more than a room's light on a hidden stub outside. Two sides indoors, or two outdoors, go by area.
- **A sliver open to the sky is dropped.** On the north wall, whose grid falls differently, the bottom texel of that
  column lay wholly below the floor: in the slab and the east wall, but for the 5 x 9 cm stub outside. It kept the
  stub, rightly for itself, but bilinear filtering spread its sky light into the room's corner above the floor, the
  lower half of the texel above it: a blue patch about 10 cm high. A partial texel whose kept side lets more than a
  quarter of its rays escape and covers less than a quarter of a texel now keeps nothing; its pixels copy the nearest
  valid texel in a straight line, here the room's. It dropped 25 texels in Rooms and 4 in the cabin, all outside
  stubs, which now show the room's light. A test runs the wall-past-a-corner case with the wall on either side, so
  both grid alignments are checked.
- **Not yet:** the stale-build hash, probes and small renderers reading them, anything about light.

The tests (`package/Tests/Editor/`) check, on Unity cubes: grids at the texel size; small and thin charts sharing tiles at
aligned positions without overlapping; levels stopping at each chart's top, each record's parent in its own chart and
tile; a floor under a wall, where no record at any level holds texels from both sides and the coarse texels the wall
crosses split into islands; two charts of one mesh touching in UV1 getting rects of their own, each vertex's UV1 in
its own; the data surviving its bytes; and the compose pass writing each texel's albedo into its pixel and its gutter,
and nothing outside the charts.

### Step 2: tracing on the GPU

The build also makes the hierarchy the GPU traces (`Editor/GpuBvh.cs`, `ShaderLibrary/TracedGiTrace.hlsl`): binary,
split by a binned surface area heuristic (12 bins, at most 4 triangles a leaf), its nodes in depth-first order, each
two uint4, with a skip link to the node after its subtree. A ray walks it without a stack, into the first child on a
hit and to the skip link on a miss or after a leaf, so each node is visited at most once and the loop is bounded by the
node count. The nearest hit clips the ray as it goes; the first hit stops at any. Each triangle keeps its chart and its
vertices' places in that chart's grid, so a hit finds its texel.

Measured on the dev PC's integrated GPU (AMD Radeon, Direct3D 12), with `TracedGiTraceTests.RaysPerSecond` (explicit):
two closed rooms with 200 balls of 760 triangles that only block, 138,312 triangles and 144,321 nodes; one
cosine-weighted ray per thread from the texels' sample points, 64 to a texel, nearest hit. **About 280 million rays a
second**: 1,048,576 rays in 3.8 ms, the best of six interleaved runs. That is nearly four times the design's estimate
for a desktop GPU (75 million), on an integrated one, with coherent rays from neighbouring points; incoherent rays and
a bigger scene will be slower. A Quest 3 measurement is still to come: every cost estimate rests on it.

Where it differs from the plan:

- **Our own hierarchy only.** Unified Ray Tracing, which the plan sets against it, is not compared yet; nor are a wide
  or quantised hierarchy, or front-to-back order. The stackless binary one is the simplest that runs on Quest, and fast
  enough here to build on.
- **No Quest measurement** (no device in this setup).

The tests trace rays from every texel's sample points and from anywhere in two closed rooms, some of them short,
through the GPU and through the CPU's reference over the same triangles: the same nearest hit, distance and face, and
the same answer for any hit, for all but rays grazing an edge two triangles share (fewer than one in a thousand).

### Step 3: the light

`Runtime/Resources/TracedGi/TracedGiUpdate.compute`, driven by `TracedGiRuntime` and `TracedGiLights`. Layer 0 is
emission; layers 1 to 8 a light each, at unit strength, kept while the light exists; layers 9 to 12 the sky's patterns
(see [Layers](#layers)). Each frame:

- **Lights** (`TracedGiLights`): a light whose position, direction, range or spot angles moved beyond a threshold
  (1 cm, 0.25°) clears its layer; one that changed colour or intensity, or was switched off, changes only its
  multiplier. Switching a light off and on again is exact in the same frame, and traces nothing.
- **Direct:** per 25 cm texel, for each layer cleared this frame, the light's falloff and N·L as URP's Lit computes them,
  times a shadow ray from each sample point, averaged. Every texel at once: the budget is step 4's.
- **Trace:** a thread group per top record (a chart's coarsest, per island), 64 rays a frame, one per lane, from its
  island's sample points, cosine-weighted, R2 low-discrepancy over the record's rays and rotated per record. Each ray
  serves every converging layer: a hit reads its 25 cm texel's composed outgoing light in each, a miss the sky's pattern
  (the sky's layers only), a back face or an occluder black. A hit on a texel that lost sample points takes it only
  if a short ray reaches its sample point. The group sums the rays in shared memory and writes each layer once.
- **Two phases:** for the first 2,048 rays a record's estimate is replaced each frame, so the bounces settle at
  1 − albedo a frame; then a fresh running mean, capped at 512 rays. A single running average from the start slowed
  the bounces by its history: a glowing room of albedo 0.5 had settled 13 % short after 3,072 rays. After 4,096 rays,
  64 frames, a layer stops tracing.
- **Compose:** per 25 cm texel and layer, the light it sends out, `emission + albedo × (direct + incoming)`, from its top
  record's incoming light for now; and the light texture, every layer's incoming light times its multiplier.

Where it differs from the design, for now: the incoming light shown is the top record's (refinement is step 4), so
the light comes in blocks up to 2 m; the 25 cm direct light is not averaged into coarse records yet; a layer stops
tracing but keeps its working set; the sky is traced at whatever the ambient probe
holds, and a change to it is not followed; outgoing light is stored as floats, not halves.

In the Rooms sample, with a shadowed point lamp in the west room, the west room is lit by its bounce and the east room
by the light through the doorway. Seen from above, the 25 cm strip of floor on the west side of the middle wall is
darker than the rest of the room: its 2 m record joins the floor on both sides of the wall through the doorway, one
island, rightly, but its average holds the dark east room. Refinement (step 4) is what shows the difference.

The tests, in closed rooms of 10 cm slabs: everything glowing with emission 0.1 and albedo 0.5 settles inside at
0.2 within 6 %; a point light inside leaves the ground outside dark (under a millionth of the light inside), and
switching it off leaves nothing lit, in the same frame, without tracing. Unity's new scenes hold a directional light,
which the tests switch off: it lit the ground outside, rightly, and looked like a leak.

### Step 4: scheduling and refinement

Every record traces now, not only the top ones, in three dispatches a frame while anything converges:

- **Schedule,** a thread per record: it needs rays while a converging layer has given it fewer than **Rays Per Texel**
  (4,096 by default, of which the first half, at most 2,048, are its bounces'), and its parent has had its bounce rays
  and 1,024 more (a first average). It is
  appended to its level's list with one atomic add on the list's counter.
- **Args,** one thread: the frame's budget (4,096 records, 262,144 rays, by default) taken from the lists coarsest
  first, written as the indirect arguments of four Trace dispatches, one per level.
- **Trace,** as in step 3, a group of 64 rays per listed record, from its island's sample points.
- **Settling:** the CPU reads the lists' counts back asynchronously, a few frames late and without waiting; once a
  frame after the last change scheduled nothing, it stops dispatching. A settled scene costs nothing.
- **Compose** fades each texel down its chain of records: the top record's light, then each finer record over it by
  its fade, which rises once it can be shown ([Fading in](#fading-in)).
- **A coarse record joined through a doorway is a leak until its children show.** In the Rooms sample the east room's
  floor showed its 2 m record's light, which takes in the bright west room through the doorway, at 5 to 15 times its
  own: its texels, dark, with rays that see the bright room now and then, never got under the ceiling against their own
  light. Three changes: a record's error is measured against the brighter of its own light and the light shown
  otherwise; a child that differs from what is shown otherwise by more than three standard errors is shown, a parent
  clearly wrong being worse than a noisy child; and a record whose error is still over the ceiling after its 6,144 rays
  keeps tracing, up to 65,536 more, its average uncapped meanwhile. The sample's east floor is now a smooth fall from
  the doorway, and it settles within 600 frames.
- **Padding copies the nearest texel in a straight line.** A flood of steps through neighbouring pixels gave the gutter
  pixel at the foot of the middle wall, in the east room's corner, the texel diagonally beside it on the wall's west
  side, and bilinear filtering showed the west room's light in the corner.
- **The top records fade in too, and no patch flashes.** The top records were shown from the first frame, while their
  bounce phase replaces each estimate with 64 fresh rays every frame: in the cabin, a frame in which a few rays from the
  wall beside the window reached the fire flashed a metre of wall, gone the next frame (a 20 × 20 pixel block's
  brightness jumped by up to 66 of 255 between frames 15 and 28). Now the light shown takes its top record by its own
  noise as well, from no light, so the bounce light fades in once the first estimates are quiet, about half a second
  in; the light the surfaces send out, which feeds the bounces, still takes the top record's estimate as it is. And a
  child is shown for differing from its parent only once it has 1,024 averaged rays: with fewer, rare bright rays make
  its mean and its spread both chance. Rendered frame by frame from a fresh start, the same view's largest change of a
  block between frames is now 9.6, and under 2 apart from two blocks.
- **Levels fade in over frames.** The weights were computed afresh in every compose from that frame's noise estimate,
  which jitters, and a child shown for differing from its parent went from 0 to 1 within a frame: levels switched in
  and out. Now a Fade pass keeps per record and layer how much of it is shown, and moves it toward the weight it should
  have by at most 1/16 a frame, so a level takes at least 16 frames to fade in or out; compose reads the fades, and keeps
  running 17 frames after the last change so they arrive. A record with no rays shows nothing at once. Frame by frame
  from a fresh start, the largest change of a block between frames is now 3.9 of 255.
- **Solving in the Editor.** The volume's **Resolve In Editor** says whether the light is solved in the Editor outside
  Play mode; off, the light keeps what it last held. The inspector's debug info on the solving (frame, settling, records
  scheduled, rays cast, per-level convergence) and its Pause, Step One Frame and Restart buttons were removed once the
  light was working; the runtime still counts the rays it casts, for bakes and tests.
- **Waiting for parents, and rays cast.** The volume's **Wait For Parents** (off by default, to compare) starts a record
  only once its parent has all its 6,144 rays, not from its parent's 3,072: each level then starts from a converged
  coarser one, and the levels arrive one after another instead of overlapping. It holds per record, not per level: a
  record with no parent (a small chart's top record at 1 m or finer) starts at once either way. The inspector restarts
  the light when it changes. In the cabin, the lists each level held (2 m / 1 m / 50 cm / 25 cm):

  | Frame | Overlapping            | Waiting                |
  | ----- | ---------------------- | ---------------------- |
  | 50    | 101 / 411 / 406 / 611  | 101 / 119 / 97 / 355   |
  | 100   | 73 / 397 / 1377 / 1386 | 74 / 397 / 393 / 534   |
  | 150   | 69 / 318 / 1348 / 5004 | 69 / 392 / 391 / 505   |
  | 200   | 61 / 289 / 1092 / 4962 | 61 / 314 / 1350 / 1251 |
  | 300   | 60 / 266 / 923 / 4151  | 60 / 264 / 1052 / 4815 |

  Neither settled within 900 frames: records whose noise stays over the ceiling keep tracing up to their 67,584 rays,
  and at frame 700 some 3,000 25 cm records still traced. The inspector also counts the rays cast since the start: the
  records' (64 per record traced, from the lists cut to the budget as read back), the probes' (64 per probe a traced
  frame) and the direct light's shadow rays (at most one per sample point and moved light), and the records' rays in
  the last frame against the budget. In 900 frames of the cabin: 214M records' rays overlapping, 191M waiting, 72M
  probes' and 0.06M shadow rays.

Where it differs from the design, for now: one record per thread group, not a tile's texels sharing a group's lanes;
one atomic add per record, not one per wave; the lists are ordered by level only, not by camera distance or noise;
and invalidation within a layer is not needed yet, since a layer is cleared whole when its light moves (step 5).

- **Coarse levels are interpolated.** At first a fresh child showed its parent's one value, so before the 25 cm level
  was shown the light came in blocks up to 2 m with hard edges (the cabin's wall around its window, its first frames).
  Now compose takes each coarse level at a texel bilinearly between the record it falls in and the records of the
  three cells nearest the texel's centre at that level, the way the design has it. Only records on the same side of
  anything standing on the surface count: the build lists, per coarse record, the records of the eight cells around
  it that some texel of it neighbours at 25 cm (`RecordNeighbours`), so interpolation never crosses the foot of a wall;
  a neighbour missing, on the other side or not traced yet is left out and the rest weighed up. In the cabin's first
  20 frames the window wall is a gradient, not a square. A test checks no coarse record lists a neighbour across a
  wall standing on the floor.

In the Rooms sample, refined to 25 cm, the floor under the table is darker than around it, the strip of floor by the
middle wall no longer takes the east room's light through its 2 m record, and the east room shows the light through
the doorway texel by texel, with no visible noise. A test lights a closed room from a lamp low in a corner: every
texel ends refined to its full count of rays, shows its own light within the R11G11B10 texture's precision, and the
light varies within a 2 m record.

### Step 5: moving lights

- **A light that moves converges its layer again, it does not clear it.** `TracedGiLights` tells a light that moved from one that
  appeared or went away (only those clear their layer). A moved light's direct light is computed again at once, and a
  Cut pass leaves each record's light as it was with its history cut to 256 averaged rays, so it traces again and new
  rays outweigh the old light within a few frames, while the old light is shown meanwhile.
- **Hit cache and re-gather.** Each record keeps the 25 cm texels hit by its latest 16 rays (a miss, back face or
  occluder as none). For 30 frames after its light moves, a Regather pass adds to each record of the layer the mean
  change in the light its cached hits send out, last frame against the frame before, with no tracing. The light sent
  out is kept in two buffers used in turn: compose writes one while the rays and the re-gather read the other, and
  the one compose is about to write still holds the frame before's.

Where it differs from the design, for now: direct light is computed again for every texel at once when a light moves
(no coarse estimates while it moves, no budget); the cut is the same for every record, not in proportion to its
change; the re-gather's error is not added to a record's noise, so a large jump can show the re-gather's 16-ray noise
until new rays settle it.

A test moves a converged room's lamp by 1 m: the light inside never falls below half its level while it converges
again, and it ends within 3 % of a room lit from the new place from scratch.

### Step 6: probes and probe readers

- **Probes:** the build places a grid 1 m apart, centred in the volume, and drops the points inside geometry (more
  than a quarter of 32 rays over the sphere hit back faces).
- **ProbeTrace:** while anything converges, each probe traces 64 rays a frame over the whole sphere (R2 low-discrepancy,
  rotated per probe), reading the light the surfaces send out as the texels' rays do. Per layer it keeps SH L1 in the
  form URP's ambient probe takes, convolved for diffuse light: per colour, the light a surface facing n receives is
  w + xyz · n, w the mean radiance and xyz twice the mean of radiance times direction; with the same two phases, cut
  and clear as the records. Settling waits for the probes too.
- **Readers:** every renderer in the box with Traced Surface GI/Lit, or with a shader whose SubShader is tagged
  `"TracedSurfaceGi" = "Lit"` because it reads the light the same way, that is not a texel receiver (small and moving
  objects), found every 30 frames, gets user value 2 + its index. The volume sends their bounds' centres each frame;
  a Readers pass blends the eight probes around each, trilinearly, without any that a ray from the centre shows to be
  behind something, every layer times its multiplier, into a buffer the Lit copy reads at the pixel's normal. Only
  when every probe around is hidden does it take them all.

Where it differs from the design, for now: the readers' light is read per pixel from a structured buffer, not passed
per vertex; probes trace within a budget of their own (`ProbeBudget`, 1,024 a frame, in turn, 2026-12-06; they had none before); at most 256 readers.

**Room lighting.** Build Room Shading enables one live SH L1 result per analyzed interior room and one for the yard, up to 32 interiors. The runtime falls back to grid probes if the built labels or GPU texture support are unavailable.
Each result integrates 512 rays from eight existing free-space positions. The positions seed the room estimate only;
there is no runtime grid trace, interpolation, or per-renderer reader dispatch in this mode. Where a ray hits a surface it reads the light that surface
sends out, as the records' bounce rays do, so a room result has as many bounces as the surfaces have solved: only direct
light and emission right after a restart. The results are written to a small GPU texture just after the light is
composed, every 8 updates while it changes and at the last one, without a CPU readback. Moving surfaces use the room on their side
of the surface. At the start, static surfaces show the room result and fade to their traced atlas as the coarse solve
arrives and its patches refine. A settled door changes the slab and restarts the surface records, direct lighting and room probes on the two sides of the doorway.
The connected cells keep showing their previous atlas and room results, for surfaces and moving objects alike, until
the coarse solve is ready, then crossfade to it over half a second: the room estimate is not shown on the way. (A door
that changes before the first traced picture has faded in has nothing older to show, and uses the estimate.) Other cells keep their live atlas and existing samples. The Scene view uses the authored room shading in Edit Mode as well. Finer records in room mode keep their coarser parent where the error is high, even if they differ significantly from it. After the room preview hands off, an applied directional-light move holds the displayed atlas at its current detail. The updated layers reuse the existing hierarchy and ray history. Their atlas replaces the held image over half a second once the moved layers meet the existing ray and noise limits. Additional directional moves wait for the handoff; direct lighting remains live. The direct and patch solves still cover
the whole volume. Static receivers use one baked room ID per atlas texel, including padding and refined charts. An unassigned edge texel first looks for a label on its chart, then for nearby free room space on the side it faces. In both cases a ray checks that the actual geometry leaves the path clear.
The fine voxel analysis stays in the Editor; Build Room Shading emits compact surface IDs and optional doorway
metadata. Moving renderers carry one room ID in their renderer user value. The CPU resolves it from the existing
coarse cell map and tracks crossings of the open doorway using the previous and current renderer centre.
A doorway panel, and every renderer under it, takes one of its two rooms by the side of the panel's middle plane the shaded point is on (not by face normal: an edge face, or a lock plate's side, faces neither room and read outdoors into a dark cellar). The volume authors up to four doorways, each a
plane and an inside point in local coordinates. For each, the builder resolves the room at the inside point and the one beyond the plane (the
first free space out from it, within 2 m; the exterior if that is what it finds), and keeps an exact threshold at the
plane between them. So each of a doorway's two rooms must lie on its own side of its plane. A door change restarts the rooms of
the doors that changed, and the exterior with the surfaces of no room; a door that changes while another's change is
still arriving joins it. Each closed door is a box the traced rays stop at. It does not
split the static surfaces, so one that runs straight through the opening, as a floor does, can show up to a texel of the
other room's light beside the closed door; a wall that does so past a doorway in a corner showed it clearly. In the Rooms sample the doors are between
Rooms 3 and 4 and between Rooms 6 and 7.

One result per room does not vary with position: a moving object can be brighter or darker than the static surface
right beside it, as Room 4's side of the closed door is brighter than the wall around it.


In the Rooms sample, a ball in each room, not static: the west one lit by the lamp's bounce, the east one by the
light through the doorway, brighter on the side facing it. The tests: a probe in the glowing room settles at
E / (1 − a) within 6 % with no direction; in a room lit from inside, a reader inside is lit and one just outside the
wall, whose surrounding probes include some inside, reads under a ten-thousandth of it.

### Step 7: what it costs, on the dev PC

Measured with `TracedGiProfileTests.RoomsCost` (explicit), on the Rooms sample's built data (5,016 texels, 6,819
records, 63 probes, 228 triangles) with its lamp, on the dev PC's integrated GPU (AMD Radeon, Direct3D 12). A frame is
timed on the CPU from submitting it to a 4-byte readback after it: the GPU's time and a little more.

| Budget a frame | Converging frame, median (90th percentile) | Frames to settle | Settled frame | Lamp moves: that frame, the next |
|---|---|---|---|---|
| 4,096 records, 262,144 rays | 1.05 ms (1.33) | 289 | 0 | 2.07 ms, 0.53 ms |
| 256 records, 16,384 rays | 0.58 ms (0.74) | 2,592 | 0 | 1.42 ms, 0.93 ms |

GPU memory: 4.4 MB, buffers and light texture.

- **A settled scene costs nothing:** no dispatch at all, once a frame after the last change has scheduled nothing.
- **The fixed part of a converging frame is about half a millisecond here,** whatever the budget: Schedule over
  every record and Compose over every texel, nine layers each, every frame. With a sixteenth of the rays, a frame
  costs half as much and settling takes nine times as many frames. To do: compose only the tiles whose records
  changed, and only the layers that converge.
- **The frame a light moves** adds the direct light of every texel with four shadow rays each, about 1 ms here: the
  design's budget for direct light, and coarse estimates while a light moves, are not built yet.
- **About 5 seconds at 60 frames a second to settle the sample from nothing** at the default budget: mostly the 25 cm
  level, 6,144 rays for each of 5,016 texels.

**Not measured: Quest 3.** The plan's step 7 is a measurement on the device, which this setup does not have. Every
cost estimate above (1.5 million rays a second on Quest) is still to be checked there, before anything is tuned for
it.

### The cabin, against the precomputed radiosity

`package/Samples~/Cabin` is the radiosity package's cabin, copied with new GUIDs (both samples are linked into the
demo), its materials on Traced Surface GI/Lit and its Radiosity Volume replaced by a Traced Surface GI Volume of the
same box, with no reference to the radiosity package. Built: 51 receivers, 612 triangles, 306 charts (194 small, 92
thin) in 159 tiles, 5,139 texels at 25 cm (the radiosity bake makes 5,589), a 256 × 104 light texture, 989 KB, in 4.9 s.
From the scenes' own camera, after convergence, the two match closely: the fire's glow on the hearth, the jambs and
the ceiling, the candle's pool on the table, the same dark corners; the traced GI is a little brighter on the wall left
of the window and in the far corner. Its fire and candle are on URP's Medium shadow tier: two point lights at High ask
for twelve 1024 shadow maps, more than the 2048 atlas holds.

### Finding rooms (analysis)

The first step towards cells (see [Open questions](#open-questions), Cells): **Find Rooms** on the volume
(`TracedGiRoomFinder`) finds the rooms in the static geometry and the openings between them and to the outside, and
shows them in the inspector and, while the volume is selected, the Scene view. Nothing the light uses changes yet. It
runs on a worker thread after reading the meshes, as the build does.

1. **Voxels.** The volume's box and a margin of air around it (a quarter of its largest side, 2 to 10 m) are voxelised
   at 10 cm, coarser past 8 million voxels; a voxel is solid where a triangle crosses it (the exact triangle-box test),
   so a single-sided wall closes the voxels it crosses. The margin matters: a box that hugs a building made its rooms
   exterior where they met the box under the roof (the cabin), and Sponza's courtyard ended in a thin layer under the
   box's top. Each solid voxel keeps the facing of the lowest-numbered triangle crossing it (deterministic).
2. **Distance.** Each empty voxel's exact horizontal distance to the nearest solid voxel in its layer (Felzenszwalb and
   Huttenlocher's separable transform, along x and z), capped at twice its vertical distance to the floor or ceiling above
   or below. The middle of a room is far from everything; a doorway is a narrow pass between two such peaks.
3. **Watershed.** Empty voxels from the farthest down, in a union-find: a voxel touching no region starts one; one
   touching regions joins the region of its neighbour farthest from geometry (joining the widest region instead let a
   region creep along the surface where two rooms meet, as each voxel there touched both and one won every tie). Two
   regions meeting here merge when the passage is at least 0.6 of the narrower one's widest point, or that one is too
   small to be a room (under 0.5 m from geometry at its widest): an open-plan room, the space either side of a table.
   Space reaching the grid's boundary is the exterior; exteriors that touch are one.
   Voxels at the same distance are placed from the farther ones outwards, not in grid order: along a wall's foot the
   distance is the same for metres, and in grid order one room crept through two doorways into the next but one
   (Rooms, 2026-12-08).
4. **Thin space.** Space nearer than 15 cm (and 1.5 voxels) to geometry is no passage: the watershed stops above it,
   and it is filled after, breadth first, by whichever region reaches it first. Without it a region crept round a room
   along the one-voxel shell beside its walls; a crack in an outer wall does not make a room exterior either.
5. **Specks, cavities.** A room under 4 m³ joins the region it shares the most faces with. A region most of whose
   surroundings face away from it (under 65 % facing into it) is a cavity, needing no cell: the inside of a hollow
   shell, the space under a floor or under single-sided terrain. Rooms measured 92–100 % (Rooms, the cabin, Sponza's
   gallery) and Synty Western's interiors 72–87 %; Sponza's hollow shell 55 %, the space under its floor 18 %, under
   Synty's terrain 21–52 %.
6. **Openings.** The faces between empty voxels of two regions, per pair: area, centre and bounds.

Measured on the dev PC:

| Scene | Triangles | Voxels | Time | Found |
|---|---|---|---|---|
| Rooms | 228 | 129 × 72 × 89 at 10 cm | 0.5 s | the two rooms (95 and 96 % of their boxes), the 1.8 m² doorway between them |
| Cabin | 612 | 225 × 115 × 225 at 10 cm | 3.4 s | one room, 6 × 2.5 × 4.9 m, and a 0.9 m² opening to the outside |
| Sponza | 264,754 | 192 × 160 × 256 at 20 cm | 4.7 s | the courtyard and ground arcades exterior, the first-floor gallery a room opening to them through its arches (about 60 m²); its hollow shell and the space under its floor borderline or cavities |
| Synty Western (town, 100 × 30 × 180 m) | 619,027 | 227 × 95 × 378 at 53 cm | 6.2 s | 13 interiors from 6 to 198 m³, 116 cavities (closed building shells, the space under the terrain), the same on every run |

Tests: two sealed rooms are two rooms with no opening; a doorway is their one opening, of about its area, and neither
room creeps through it; a window opens a room to the exterior without making it exterior.
Of three rooms in a row with their doorways against one wall, each keeps to its own stretch.

### Cells, first step: a hierarchy per room

The volume's **Split Into Rooms** (off by default, on in Rooms) makes the build run the room finder on its own
triangles before the texels become records, and make each room a cell (`TracedGiBuilder.AddCells`). Inside rooms
first: the exterior is no cell (its bordering triangles are most of a town's, so its hierarchy would be the scene's
again, stored twice, for no saving; its texels trace the whole scene, as before cells), and a cavity is none. A single
room is a cell too (a cabin's lights' shadow rays then stay in it).

- **Texels facing only cavities are dropped** (`DropHidden`), as buried ones are: no record, no rays, their pixels
  copying a neighbour's. A texel's sample points look a little way along their normals; one that sees a cavity and never
  a room or the exterior faces only space nothing visible looks into. The buried test already drops the texels whose
  rays mostly hit back faces, as in a cavity walled by single-sided faces turned away (a test of one dropped them all
  before this step); Sponza's hollow shell and the space under its floor are walled by faces turned towards each other,
  which the buried test keeps: there this step dropped **51,825 of its 166,530 texels (31 %)**, its records per level
  from 166,530 / 47,360 / 14,560 / 4,002 to 114,705 / 33,959 / 11,071 / 3,113, the rooms stage taking 7 s of a 602 s
  build. Its ten views rendered with the same bake settings before and after showed no smear or missing light, only an
  overall shift of exposure.

- **A cell's texels:** a texel's sample points look a little way along their normals (half a voxel, up to four steps);
  the room they see, by majority, is its cell. One that sees only solid or a cavity is in none and traces the whole
  scene, as before.
- **A cell's hierarchy:** over the triangles bordering its room (the empty voxels beside the voxels a triangle crosses),
  so a wall's faces are in the rooms they face and a single-sided wall in both. Built as the scene's is and appended
  after it in the same buffers, its skip links and leaves moved past what is there, its triangles copied with their
  charts and grid places, so a hit in a cell reads its texel as any hit does. The data keeps the scene's own node and
  triangle counts (`SceneNodeCount`, `SceneTriangleCount`), so a walk of the whole scene stops at its end.
- **Tracing:** a bounce ray traces its texel's cell first (`TracedGiTraceNearestFromCell`) and, when it hits nothing
  there, the whole scene: having missed every surface bordering its room, it has left through an opening, and its first
  hit in the whole scene is what lies beyond. No portals, no voxels on the GPU. A probe's rays do the same from its
  cell (the room its point stands in, carried in its position's w).
- **Shadow rays** (`TracedGiTraceAnyFromCell`): the texel's cell first, where any hit shades it; missing every surface
  of its room, it is lit when the light is in the same cell, and otherwise has left through an opening and goes on into
  the whole scene. So a lamp's own room is shaded by its room's hierarchy alone, and a room it reaches through a doorway
  costs a cell trace (most of which end on that room's own walls) plus a whole-scene one for the rays through the door.
  The light's cell comes from a coarse grid in the data (`CellGrid`, at least 0.5 m apart; Rooms: 1,080 points, 547 of
  them certain), looked up on the CPU when the lights are uploaded and written into each light's data. A grid point gets
  a cell only when every empty voxel within one fine voxel of it belongs to that room; beside a wall, in a doorway, in
  no room, it gets none, and a light there traces the whole scene: never a wrong cell. (Without that margin of a voxel,
  a light 2 cm off a wall's far face would have been put in the room behind the wall, whose voxels were the only empty
  ones in its grid point.) A directional light has no cell. Not exact for a non-convex room: a segment between two
  points of one room that leaves it through one opening and comes back through another is shaded only by that room's
  surfaces. The check that a hit sees its texel, probe readers and contact occlusion still trace the whole scene.

So the light is the same as without cells, by construction; what this step adds is the structure, and cheaper bounce
rays wherever most rays stay in their room. Rooms: two cells, the west and east rooms; the rooms and cells stages take
0.8 s of a 2.7 s build.

- **Voxels on the grid's lines.** The room finder's triangle-box test takes the voxel a thousandth larger: a face lying
  exactly on a voxel's side must touch it. Without the margin rounding decided, and a test whose grid fell on round
  numbers lost a 10 cm slab aligned with it entirely and a wall's plane from both voxels beside it, so a closed box read
  as open to the outside; earlier scenes had only escaped by their grids lying half a voxel off. Test: two rooms joined by a doorway, a lamp in one, converged with and without cells: the floor's mean light the
same to four places in both rooms (0.0462 and 0.0033), the room beyond the doorway lit through it by the rays handed on.

The same test with shadow rays and probes on their cells: the same light to four places again, the lamp's room shaded
by its own hierarchy; the coarse grid certain in the middle of each room and uncertain in the wall between; every probe
in the west room in its cell. Rooms' lamp is in its room's cell, and all 63 probes in a cell.

**Measured** (`TracedGiCellCostTests.CellsCost`, explicit; dev PC, AMD Radeon integrated, Direct3D 12): a house of
4 × 3 rooms, 4 m square and 2.5 m high, a doorway in every inner wall, each room holding 25 spheres as occluders
(231,084 triangles, 22,448 texels), three lamps, each in its room's cell. Built without cells in 48.5 s, with in 54.7 s:
13 cells, hierarchies of 59 to 13,833 nodes against the scene's 239,767. The two runtimes converged frame by frame in
turn (4,786 frames each, at the default budget):

| | Without cells | With cells |
|---|---|---|
| Converging frame, median | 7.08 ms | 5.71 ms |
| All frames to settle | 31.0 s | 27.2 s (12 % less) |
| The frame a lamp moves, median of 10 | 4.12 ms | 4.10 ms |

The saving is in the bounce rays, most of which end in their own room: a cell's hierarchy is a twentieth of the
scene's, but a ray's cost grows with the hierarchy's depth (about 14 levels against 18), and both are dominated here by
the spheres in the ray's own room. Shadow rays saved nothing measurable on the frame a lamp moves: an any-hit ray stops
at its first hit, inside its own room either way, and most of that frame is the direct light's other work and the
compose. So in one building cells are a modest gain on the GPU; what they are for is what comes next, each cell's work
and memory apart (residency), and large areas.

The first run of this test found a fault in the room finder: its distance field was three-dimensional, so a 2.5 m
ceiling capped a room's widest point at 1.25 m, the spheres filling each room's lower half brought it to 0.7 m, and
every 1 m doorway passed for wide: the twelve rooms came out as one. The distance is now horizontal, a layer at a time,
capped at twice the vertical distance to the floor or ceiling above or below, so a low slot over a wall stays thin.
Rooms and the cabin came out the same; Sponza's hollow shell is now a cavity (54 % facing in), Synty Western's town 19
interiors where it was 13.

Next: per-cell scheduling and residency; doors as switches on the hand-off.

## Plan

Steps 1 to 6 are done, and step 7 on the dev PC: see [Current state](#current-state). Quest 3 profiling is still to
do.

| Step | Work |
|---|---|
| 1 | Charts, per-chart grids from UV1 with each chart's own top level, islands, tiles with small charts packed, sample points and buried points; the atlas with gutters and its additional vertex streams; the composed R11G11B10 light texture (storage-image support checked on Quest) read by the Lit copy, shown with albedo as the light |
| 2 | Tracing: Unified Ray Tracing (`UnityEngine.Rendering.UnifiedRayTracing` in Core, public API, a compute and a hardware backend) against a BVH of our own (wide, quantised, stackless shadow rays); nearest-hit and first-hit traversal; a test against a CPU reference. **Rays per second on Quest 3 at the house's triangle count**, before anything is built on the estimate |
| 3 | Direct light at 25 cm with its averages and its cache; indirect rays at the coarsest level with feedback through the composed outgoing light; sky; layers per light sharing rays, summed with their multipliers (scenario 1); freezing converged layers was built and reverted, and static lights are baked instead |
| 4 | The GPU scheduler and indirect dispatches, refinement and invalidation, composition and padding |
| 5 | Moving lights (scenario 2): converging a moved light's layer from what it held, coarse direct estimates, the hit cache and re-gather, against plain re-tracing after a move: noise, time to settle, cost |
| 6 | Probes and probe readers |
| 7 | Quest profiling of the whole: ray budget, traversal cost, memory |

Tests, as for the radiosity package:

- A closed room of thin slabs, where a light inside leaves the ground outside dark.
- A room glowing everywhere settles at its emission over one minus its albedo.
- Refinement converges to the same light as tracing the finest level directly.
- Two rooms on one floor slab, with a wall between them standing on it: a light in one room leaves the other room's
  floor dark at every level, including the coarse records and the children started from them, during refinement
  and after the light switches on.
- A floor texel under that wall, hit from the dark room, gives it none of the lit room's light.
- Two charts of one mesh with no UV margin between them don't share light in the composed texture.
- The re-gather after a light moves agrees with re-tracing, within the noise of 16 rays times the change.
- Noise: on a flat, evenly lit wall, a settled scene's shown light of neighbouring texels differs by less than the noise
  ceiling, and a
  settled scene's shown light does not change from frame to frame.
- Layers: two lights' layers summed equal both lights traced together, within the noise ceiling; a layer at
  colour × intensity equals the light traced at that colour and intensity; switching a light off leaves exactly the
  other layers' light, in the same frame.

## Open questions

- **Next: a test scene for the lighting itself (2026-11-30).** In The Cabin it is hard to tell what is Traced GI's
  fault and what the scene's (see the next item). A scene in the demo project, or the Rooms sample reworked, that keeps
  the scene out of the question:
  - *Known materials:* walls of 0.18 albedo, one red and one green (Cornell-box style), all matte but one glossy test
    object, so light levels and colour bleeding can be checked against numbers.
  - *A consistent outdoors:* a sky and a sun that describe the same conditions (a sun's illuminance that fits its
    elevation and the sky's clouds), real ground outside the windows, and the ambient probe taken from that sky.
  - *Both unit setups side by side:* Unity-style values (sun 1 to 3, no exposure, LDR is fine) and physical values
    (exposure, HDR, tonemapping). A fault in both is the GI; one only in the physical setup is the exposure and
    tonemapping chain.
  - *Measured checks:* a few points reporting their luminance (a wall facing the window, the ceiling, a corner) against
    what the scene should give, as the build tests already do on simple geometry.
- **What The Cabin's scene got wrong (2026-11-30), and what it worked around.** Found looking at its day and night
  lighting; each is a scene problem, not Traced GI's, but each looked like one:
  - *The sky's lower half is as bright as the sky.* Its cubemap (a cloudy morning) holds about 9,000 nits below the
    horizon against 10,300 above (the day scenario's ambient probe, evaluated down and up), and nothing outside hides
    it: the cabin's Ground renderer is off. Real ground of albedo 0.2 under this sun and sky would be about 3,700
    nits. So the room gets far too much light from below through the windows, onto the ceiling (its bright patches),
    in Traced GI's sky layers too, which take the ambient probe. To do: a skybox that blends below the horizon to
    ground lit by its sun and sky (albedo x illuminance / pi), or real ground outside, then the scenarios' ambient
    probes and the reflection probes captured again.
  - *Sun and sky do not describe the same day.* A cloudy morning sky with a 100,000 lux sun (31,831) only 15 degrees
    up: at 15 degrees the real sun gives roughly 30,000 to 60,000 lux and is orange (3,500 to 4,500 K), less behind
    morning clouds. Unity does not tie a skybox to the sun: its brightness is the cubemap times the material's
    Exposure (105 here, set for a sky of about 10,000 nits; 3,000 to 8,000 is usual for a cloudy one).
  - *A white window from the room by day.* The sky (10,000 nits) is about 11 stops brighter than the room: more than
    one exposure and a tonemapper show, so the window clips or the room goes black. The eye adapts each part of the
    view on its own; games dim the sky they draw. The Cabin's SkyViewDimming draws the visible sky 3 stops darker
    while a Game or Scene view camera renders, leaving the lighting and probe captures the real sky: the window then
    shows sky from the room, and near it both. Tried and dropped: holding the exposure down by the brightest few
    percent of the view (no visible effect in the test).
  - *White edges on the logs.* Their reflection of the probe at grazing angles (Fresnel), on rough wood (smoothness
    0.24): the probe, captured in the middle of the room, sees the bright windows, and nothing dims a reflection in a
    gap between logs or facing the floor. Worked around by turning environment reflections off on the logs. To do in
    the Lit copy: contact occlusion on the reflection always (it applies only through Reflections Follow Light now),
    and a horizon term for reflections that point below the surface.
  - *A white fire.* The firelit stone inside the fireplace (tens of nits, against a room near 1) and the flame (a few
    thousand) are far above white at the room's exposure (EV 0.7, where about 30 nits is white), and AgX fades bright
    colours to white by design: the fire's orange becomes white. Neutral and ACES keep its hue; the eye sees it orange.
    Cones compress each on its own (per-channel, as ACES roughly does), and the eye adapts locally, which no global
    tonemapper does. The Cabin's volume is on ACES for now.
  - *A black night.* Min EV -2.5 stops the exposure long before the room (about 0.00002 nits on average, through two
    small windows by moonlight) needs it, about EV -11; at -11 with partial adaptation (the Adaptation power law) and rod vision the room shows
    as a dim blue-grey. The Cabin is trying Min EV -6. At such exposures the light texture's R11G11B10 holds values
    below its smallest normal (about 0.00006): no banding seen in the editor, to check on Quest.
- **The lighting chain's requirements are not checked.** Traced GI itself does not care about units: light transport
  is linear, and the light texture is HDR (R11G11B10) whatever the camera does, so Unity-style values work without
  exposure, HDR or tonemapping, as a lightmap would. Physical values need three things: URP's pre-exposure (Use
  Exposure, driven by TracedGiAutoExposure), without which nearly everything clips; an HDR colour target, without which
  everything above 1 after exposure is cut at 1 (LDR still shows the mid-tones right, with flat white highlights); and
  tonemapping, so post-processing on for the camera and a renderer that runs it. Nothing warns when one is missing (a
  renderer without post-process data ran no tonemapping on The Cabin's Quest, silently). To do: warnings on
  TracedGiAutoExposure, in the Inspector and once in the console, for Use Exposure off, an LDR camera or URP asset, and
  a camera or renderer without post-processing. Related, from The Cabin: a Tile-Only renderer made the default fails
  every frame on cameras without post-processing, the exposure meter's included, which then stops measuring.
- **Reflections Follow Light's cost on Quest.** It costs 0.62 ms of a 8.40 ms frame on the Quest 3 (the cabin at night
  by the window), so the cabin turns it off (a static scene's baked probes will do). The GPU's counters
  (ovrgpuprofiler, on against off) put it all in the per-pixel work: 10 more ALU and 1.8 more EFU instructions and 0.4
  more texture fetches per fragment, on a GPU busy with ALU. That is the second probe evaluation (URP's
  `GlossyEnvironmentReflection`, a cubemap sample at the blurriest mip and its HDR decode, `exp2` and `pow` in float
  with exposure on) and the per-colour divide. Tried and slower: the probe light per vertex (8.61 ms; the extra
  interpolator costs about 0.1 ms even when off). Not usable: a per-texel probe light texture (the Quest's renderer has
  probe blending off, so each object reads its own probe, not one weighted by position). Not yet tried:
  - the divisor from SH L1 per reflection probe, projected once from its blurriest mip in compute (when a probe's
    texture changes), each texel receiver given its probe's index (`Renderer.GetClosestReflectionProbes`) beside its
    user value: no cubemap sample or decode per pixel; the divisor a few percent smoother, up to about 15 % where a
    probe's light changes sharply;
  - half precision: URP's light sums in half in the Lit copy (`URP_LIGHT_ACCUM3`) saved 0.19 ms (8.21 ms) in a test
    build, but direct sun on a glossy surface overflows half (31,831 × a specular term near 290 × 0.04, about 370,000)
    before exposure scales it, so it needs a clamp per light before the sum.
- Directional light per texel (SH L1, or an ambient cube of six colours) for curved surfaces and normal maps: 4–6× the
  light storage.
- Scheduler priorities and thresholds: the priority buckets, how fast to cut children's samples after a change, how
  much of the budget goes to the camera's surroundings, and whether the budget follows the GPU's frame time
  (`FrameTimingManager`).
- The hit cache's size: 16 hits per texel against 32, its memory against the re-gather's noise.
- Tracing each renderer's lowest LOD instead of its full mesh: fewer triangles in the BVH and cheaper rays, if the LOD
  keeps the UV1 charts and keeps walls closed.
- The noise ceiling's value, and the rays it costs on Quest: 1 % against 2 %, judged by eye on the cabin's flat walls.
- A sun on a known path (time of day): baked layers at a few sun positions along it, blended by the sun's position.
  Not exact, since shadows move between them, but the indirect light is soft; how many positions keep the blend
  invisible?
- Geometry that moves rarely (doors): refit the BVH, and cut the history of every texel that may see through the
  door's swept volume (both rooms), since their cached hits and estimates no longer hold. Until then a door is
  static in one state.
- Large moving objects (a vehicle, a crowd) blocking indirect light through simple proxies (capsules, boxes) tested
  by every ray: a cost per ray, and every texel that sees one re-converging as it moves. Scenario 3 assumes not.
- Hardware ray tracing where available, with the compute BVH as the fallback.
- A shared base with the radiosity package (charts, atlas, Lit copy, probes) if both continue.
- **Very large ground.** Texels grow with surface area: 500 m × 500 m of ground at 25 cm is 4 million texels, about
  0.7 GB of working set, and a chart's grid is capped at 1,024 texels a side (past 256 m its texels stretch). UV1 is
  not the problem: each chart gets a grid of its own at its own density, so a 1 km ground in a 0 – 1 UV1 still resolves
  0.06 mm. In order of cost:
  - clip each chart's grid to the volume, so only the ground inside the box gets texels and the padding clamps at its
    edge (what the Limits already imply: geometry outside the volume neither blocks nor holds light);
  - texel density falling with distance from the volume's core, an automatic Scale In Lightmap: 25 cm near the play
    area, 1 – 2 m further out, where bounce light is soft anyway;
  - for open worlds, sparse residency: only tiles near the camera keep their 25 cm texels, the rest their 2 m record,
    and the light texture becomes a small virtual texture, an indirection page per tile, two fetches per pixel;
  - Unity Terrain, which has no MeshRenderer and no UV1: grids straight from its x and z, rays against a coarse LOD of
    its triangles.
- **Standard URP instead of the Lit copy:** the light texture handed to Unity as a lightmap
  (`LightmapSettings.lightmaps`, `Renderer.lightmapIndex`, `Renderer.lightmapScaleOffset` as the atlas rect), so URP
  Lit, Simple Lit, Shader Graph and any shader that supports lightmaps get the GI, and directional light per texel
  could use URP's directional lightmaps. URP Lit takes a lightmap as ambient light only; with every light in Realtime
  mode its direct light and shadows are still added per pixel, and the mixed-lighting code (subtractive, shadowmask)
  never runs, so a lightmap holding indirect light only is what it expects.

  **Tried on Rooms** (2026-11-26, in the Editor, Direct3D 12; a scratch script, nothing in the package): the receivers
  switched to stock URP Lit, the light texture set as lightmap 0 (non-directional), each receiver's `lightmapIndex` 0
  and `lightmapScaleOffset` (1, 1, 0, 0), since the volume's UV1 stream is already in atlas coordinates. Rendered with
  auto exposure off against Traced Surface GI/Lit:
  - **The indirect diffuse light is exact.** With reflection intensity 0 and contact occlusion off, walls, floor and
    the dark room match the Lit copy pixel for pixel; without the lightmap, stock Lit falls back to the sky's ambient
    probe (mean luminance 0.33 against 0.49). Unity sets `LIGHTMAP_ON` per renderer from a lightmap index assigned
    in code, with no lighting data asset in the scene.
  - **`Texture2D` has no R11G11B10 format** (Unity refuses to create one: no Sample support), so the lightmap must be
    RGBA half, 8 bytes a pixel: 220 KB for Rooms. `Texture2D.CreateExternalTexture` on an RGBA half render texture
    shares it with no copy and gave the same image as `Graphics.CopyTexture` into a `Texture2D`; with compose writing
    RGBA half directly, a lightmap would cost no copy at all. Not tried on Vulkan or Quest.
  - **Encoding:** Windows and WebGL default to High (full HDR, read as is); Android defaults to **Low** (dLDR), whose
    decode multiplies the sample by about 4.59 in linear space. Either set Android to High, or divide the texture by
    the decode factor when composing (a float texture loses nothing by it). Not tried on a device.
  - **Edit mode:** a lightmap index set in code does not dirty the scene and is not saved with it (renderers keep
    their indices in the lighting data asset, not the scene); `LightmapSettings.lightmaps` survived a scene save.
    The volume would assign both again in `OnEnable`, which also runs after a domain reload.
  - **Probe readers work through Custom Provided SH:** `lightProbeUsage = CustomProvided` and a property block with
    `unity_SHAr`, `unity_SHAg`, `unity_SHAb` set to the reader's three float4 (already in URP's convolved form) and the
    L2 terms zero. The spheres went from 0.22 mean difference (URP's sky probe) to 0.025, the rest being the
    reflection scale. Their SH must come to the CPU (`AsyncGPUReadback`, a frame or two late), and a property block
    takes the renderer out of the SRP Batcher.
  - **Not tried: variant stripping.** The project's Lightmap Modes are Automatic, which per Unity's documentation strips
    `LIGHTMAP_ON` from a build with no baked lightmaps; set them to Custom, keeping Baked Non-Directional. To check
    with a build.
  - **Not tried: Shader Graph, Simple Lit, deferred.** They read lightmaps through the same `InitializeBakedGI` path as Lit.

  **What only the Lit copy can do** (each a change to Lit's own code, which no setting reaches):
  - **Contact occlusion**, on the indirect and the direct light: it is sampled from the volume's occlusion texture, four
    times finer than the texels. Multiplied into the lightmap it would be at texel resolution and lose what it is for.
    Stock URP's nearest equivalent is its SSAO renderer feature.
  - **Reflections scaled by the traced light.** Stock Lit reflects the reflection probes as they are, by default the
    sky's: in Rooms the dark room beyond the doorway reflected the sky, and the lamp-lit room reflected less than the
    copy's (3 % of mean luminance in Rooms, whose materials are matte; more on smooth ones). With stock Lit, the user
    would place URP reflection probes, as with baked lightmaps.
  - **Back-face shadow casting without URP's built-in bias** (see [Lights](#lights)): stock Lit's caster pass draws
    front faces, so with the lights' bias at 0 it showed acne on the surfaces the lamp grazes; it needs URP's default
    bias back, and its offset contact shadows.

  So the light itself can be handed to any URP shader that supports lightmaps, and probe readers too at the cost of a
  readback and the SRP Batcher; contact occlusion, the reflection scale and the shadow fix stay with the Lit copy. A
  volume could support both: a lightmap for every receiver, and the Lit copy reading the light texture as now.
- **Contact occlusion's loads per pixel: done, a dense texture (2026-11-29).** The shader used to filter four of its
  values by hand from the sparse buffers, each an index word and a row word: eight dependent loads against one fetch for
  the light. On the dev PC (integrated AMD Radeon, Direct3D 12) that measured within the harness's noise of a single
  load, but on the Quest 3 (Adreno 740, Vulkan, CPU and GPU level 3, the cabin at night by the window, The Cabin's
  benchmark) occlusion cost 1.41 ms of a 9.47 ms frame. The two ways to fewer loads were to deduplicate them (about
  three on average, memory unchanged) or a dense texture read with one hardware bilinear fetch; the second was taken,
  expanded at load from the sparse data on disk. Occlusion now costs 0.29 ms (8.40 ms against 8.11 ms off), and the
  frame fell from 9.47 to 8.40 ms. The price is memory: 2.2 MB in the cabin at R8 against 0.59 MB sparse (mostly its index); BC4 would
  halve it, at a block-compression step at load.
- **Cells: a volume per room** (for large areas and many houses; [Finding rooms](#finding-rooms-analysis) and
  [a hierarchy per room](#cells-first-step-a-hierarchy-per-room) are its first steps). Light inside a room depends on the outside only through its openings, and not on the outside's detail. So:
  - a cell per room (or house), with a BVH of only its own geometry, its shell included, and texels at 25 cm, built and
    baked on its own in seconds; an exterior cell for the street or town, coarser (50 cm to 1 m), with only shells,
    ground and large shapes, solved at runtime for sun and sky;
  - each chart belongs to one cell (a wall's two faces are separate charts), all cells in one shared light-texture
    atlas, so the shader does not change; light from the next room cannot leak through a crack, an overlap or a
    single-sided wall, since that room's surfaces are not in this room's BVH at all (a slab running on under a wall is
    still one chart, and keeps today's per-texel sides and refinement);
  - a ray reaching its cell's box without a hit carries on in the BVH of the cell holding that point (one hand-off at
    most), else reads the exterior cell's probes, else the sky: doorways need no portals, bounce light from the next
    room is exact, and a lamp in the next room lights this room's floor through the door by its shadow rays handed off
    the same way; a light gets a layer in each cell it reaches;
  - a door is a probe reader that blocks nothing, and a switch on the hand-off across its doorway, scaled by how open
    it is (0 closed: the rooms independent), opening or closing it re-converging the two rooms' coupled layers;
  - residency per cell: a cell with nothing converging keeps only its composed light (4 bytes a texel);
  - a house alone, with no exterior cell, reads the sky through its openings, as now: the one-house case costs nothing.
  Risks: rooms that are not boxes (several boxes per cell), ownership along shells and in doorways, light needing two
  hand-offs (hall, kitchen, pantry) arriving only through the middle room's own light, the shared atlas.
- **Refining only for walls, not posts** (Sponza: 2.1 million refined pixels, 71 MB of its 133 MB and 240 s of its
  658 s build; see [Static geometry and charts](#static-geometry-and-charts)). A chart is refined as a whole as soon as
  any two texels side by side are separated by something standing on it, at the scale the thinnest such thing needs,
  so Sponza's columns, pedestals and overlapping trim set its big floor and wall charts to 8 × 8 pixels a texel. Two
  steps, to try in order:
  - refine for a separated pair only when its texels do not connect through their neighbour links within a small
    window (about 5 × 5 texels): a column or pedestal is gone round within it, one space whose light is nearly the same
    on both sides; a wall runs on past it, the Rooms case. Test: a post on a floor refines nothing, and
    `ChartUnderAWallGetsFinerPixelsThatKeepToTheirSide` still passes;
  - a cap on a chart's refined pixels (for example 16 times its texels), taking the next coarser scale past it, and the
    summary saying how many charts were capped.
- **Buried sample points on the GPU** (Sponza: 340 s of 658 s). DropBuried traces 32 rays per sample point on the CPU's
  hierarchy, and a texel that loses one sorts its 64 subsamples into sides (KeepLargestSide), each with its own buried
  test and rays between subsamples; Sponza's interpenetrating pieces leave many texels partial. First split the stage's
  time between the sample points and the partial texels. Then trace the back-face share on the GPU beside contact
  occlusion (its hierarchy and time-sized slices; contact occlusion traced 10.6 million points in 9 s there), in two
  batches: every texel's sample points, then the partial texels' subsamples; the CPU keeps the decisions. The rays
  between subsamples, and the refined pixels' buried tests, can follow. The data should not change: check Rooms byte
  for byte.
- **Sponza's traced GI scene** (`project-demo/Assets/Gi/Sponza/Traced GI`) is not committed: its data is 133 MB until the
  refinement is bounded. Build, bake and commit it after (its data and bake in Git LFS, which the demo project's
  `.gitattributes` does not yet cover for `*.tracedgi.bytes`).
- **What a converged layer keeps.** Rooms holds 5.3 MB of GPU memory settled, nearly all of it nine layers' working
  sets. What a moved light could reuse: its history is cut to `CUT_HISTORY` rays when it moves, so its accumulators
  and sample counts are mostly thrown away then; what carries over is its estimate, and the hit cache, which is the
  geometry's, valid for any light and already one buffer shared by every layer (about 430 KB in Rooms). Freezing was
  built on that (commit 8be436f): working sets per slot, held only by converging layers; on settling, each layer's light
  and direct light kept in a frozen buffer and its working set released; a moved light thawed from what it kept.
  Rooms went from 5.3 MB to 3.3 MB converging and 2.6 MB settled. It was reverted (57a9a1b): a few megabytes, small
  against a scene's textures, did not pay for about 500 lines of slot bookkeeping and freeze and thaw paths, and
  baking static lights loads them converged with no freezing. Worth revisiting for Quest, or a scene with many
  lights. Baked lightmaps for the same rooms would be some 0.1 to 0.3 MB (300 m² of surface at 20 texels a metre,
  BC6H; an estimate, not a bake).

### The volume's box sets the room finder's voxel size

Found 2026-12-01 when two rooms were added to the Rooms sample and its box grew to 18 x 5 x 14 m: the room finder keeps its grid under a cell budget, so its voxel grew from 10 to 11 cm, thicker than the sample's 10 cm walls. Walls stopped separating the rooms, three rooms were read as cavities (3 cells, 3,236 texels dropped as facing only cavities, and no light for them). With the box cut to the house (18 x 3.4 x 14 m) the voxel is 10 cm again and the finder reports six rooms and no cavities. Keep a volume's box tight to the static geometry, in height as well as in plan.

### A top record that cannot get quiet is shown, not hidden (found 2026-12-01, Rooms Sky)

History: the weighting described here was replaced on 2026-12-08 ([Fading in](#fading-in)).

A record's own estimate is shown by its noise alone: weight 0 above twice the noise ceiling, 1 below the ceiling, and a top record
has no coarser record to fall back on, so it faded in from no light. A surface that gets its light through a rare line of sight to a
very bright source, a sky of 1,000 to 5,000 nits seen in a straight line through a window and two doorways (the Rooms sample's
Rooms 4, 3 and the east room), is found by about one ray in five thousand. After its 67,584 rays a record has a few dozen hits
and a noise of 10 to 15 %: over the ceiling, and it has no rays left, so it never gets under it. Its weight stayed 0 for ever, and
the wall that held a smooth 0.2 nits read black (with a few texels' worth of an early estimate that caught a hit: it started as
bright specks and darkened to black as the averages settled). The data showed it: on that wall every record of the sky's layer held a
correct, smooth mean over its full rays (about 2.5e-4 of the sky, 0.25 nits at 1,000), and the top record's fade was 0.00.

Found by comparing the light texture with an independent CPU path tracer (diffuse, three bounces, the walls' boxes): the GI agreed
within a factor of two on every other surface, and on this wall was 0.03 against 0.21, five times too dark. Light crossing rooms was
not at fault (the cells off gave the same, and the data held the light): surfaces carry light on, so the hops are dense; it is only the
sky seen straight down the line of sight that is rare. Not the cause either: the sun layer, the sky's SH, the shadow map, geometry
leaks, ray starting points, and a floor under the spread of records that saw no light (14 % more rays, the same picture).

`QuietWeight` now shows a record with nothing shown under it (a top record, or one under a black parent) at least by the share of its rays it has had,
`(n - BOUNCE_RAYS) / (MAX_RAYS - BOUNCE_RAYS)`: 1 once it has used them all, the best estimate there is. Its first version showed it only at that point, and
the light appeared all at once after the first few hundred frames (a wall's edge strip read 0.1 nits to frame 300 and 9.8 at 500); by the share of its rays
it fades in as they come (2.7, 3.2, 5.5, 8.5, 9.7 at frames 10, 30, 100, 200, 500). It is soft and as noisy as its few dozen hits, not black: a room lit only by a
rare source, Rooms Sky's Room 7 (a closed room with a 20 cm hole in the roof), shows soft blotches of some 20 % where the sun and sky come in. The wall is 0.22 against
0.21 in the path tracer, with the bake loaded or solved at runtime, and the Rooms sample's east room, with its doors where they were, is smooth at frames 8, 50, 200 and 1,000.
The test, `ALightSeenOnlyThroughAPinholeIsShownNotBlack`: a dark closed room 10 m high whose only opening is a 30 cm pinhole in the ceiling under a sky of
radiance 1, so that a floor ray finds it about once in 3,500, and every record has some twenty hits and a noise of 20 %, over the ceiling, with the light
nearly the same over the floor. It asserts the logic, that every top record of the sky's layer that has used all its rays is shown (without the change: 44 of
them, none shown, fade 0), and, loosely, that the floor's middle holds more than 40 % of the pinhole's direct light. A first room 2.5 m high did not show
the bug: its light varies so much across a 2 m record that the 25 cm texels differ from their parent by more than their noise, and are shown. The numbers
of the Rooms sample above are from the scene.

### A level fades in when it has solved, and its fade is as smooth as its light (2026-12-01)

History: the fade is still interpolated; the weights described here were replaced on 2026-12-08 ([Fading in](#fading-in)).

Seen in the first frames of a scene (with the exposure the camera really has, after it had adapted; a fixed gain on the raw light hid it): the coarse
level, 2 m, looks right, and as the finer levels start (1 m, 50 cm) the walls break into blocks, which are gone some tens of frames later. Two causes.
(1) A level's own light is interpolated bilinearly between its records, but the fade that blends the level over its parent was the single value of the
texel's own record: neighbouring records at different fades (their noise differs, so one is under the noise ceiling before the next) stepped along every
cell border. The fade is now interpolated with the same weights as the light (`Interpolated` returns both). (2) A child was shown over its parent at once when
it differed from it by more than three standard errors, on 1,024 averaged rays: a child with a handful of hits differs from its parent, and was shown, each at
its own moment. A child now needs to have solved (`_RaysToConverge`, all its rays) before it may override its parent that way; until then its parent, smooth, is shown,
and its noise-gated weight (`QuietWeight`) still shows it as soon as its noise is under the ceiling. Wait For Parents, which only delays when a child starts
tracing, was not the lever: it changed nothing measurable.
Measured as the mean difference between an early frame and the settled frame, in the east room at 9:00 with the exposure the camera adapts to: the committed
code 0.0156, 0.0109, 0.0059 at frames 2, 4, 8; the smooth fade alone 0.0160, 0.0108, 0.0048; both changes 0.0138, 0.0087, 0.0041. Not gone: the sun's layer
brightens the room as it arrives, and a few frames of coarse light remain.

Baked layers are not the source of the patches seen after a restart (Rooms Sky, sun off, so that everything is baked): after Restart the light texture is within 0.05 % of its settled
state at the first frame and stays there; a baked record is loaded with all its rays, a zero spread and a fade of 1. What changes is the layer that is solved at runtime, here the
sun (a dynamic light): it brightens the room for some two hundred frames (the texture 60 % off its settled value at frame 3, 34 % at frame 200, at 262,144 rays a frame), and its 25 cm
level arrives last. A texel has no neighbour to interpolate its fade with (only the coarse levels do), so each faded in at its own moment and the texture showed 25 cm patches: the texels under
one 50 cm record now fade in together, at the least of their weights (the Fade kernel reads the records' members). Measured as the high-frequency share of the difference between a frame and
the settled texture ("patchiness", 0 for a change that is smooth): 0.074, 0.075, 0.095, 0.097, 0.128 at frames 3, 21, 60, 130, 200 before; 0.063, 0.065, 0.084, 0.082, 0.102 after.

### A layer is published by its cells, and coarse levels are solved first (2026-12-08)

A level of a layer is shown, per cell (room), only when every record of that level in that cell can be shown
([Fading in](#fading-in)), so a level arrives as a whole instead of record by record; the level above shows until then.
Schedule counts, per layer, level and cell slot, the records that cannot be shown in `_LevelPending`. Top records are
gated the same way. A published level stays shown when its light moves. A record belongs to the cell of its first texel;
records in no cell, and cells past the 32nd, share the last slots (`CELL_SLOTS`).

- **Order.** Coarser levels go first in every cell; within a level, the cells nearest the camera. The runtime ranks the
  cells by distance from the camera to their box (`CameraPosition`, set by the volume from the first Game camera, else
  the first camera), and Schedule appends a record to the work lists only while the records ahead of it that needed rays
  last frame (`_CellNeeded`, per level and cell, ping-pong) are fewer than the budget. Before, the order was by cell
  first, and from Playground's start two of its three rooms got no rays at any level for over a minute.
- **Handoffs.** The room preview gives way once every 2 m record can be shown, and a held sun's lighting once every
  record of the moved layers can be, no sooner than the 17 updates their fades take.

## Performance

See the [performance log](performance.md).

### The bright line along a wall's base (2026-12-01, Room 5)

A thin bright line ran along the base of a wall the sun shines through (Rooms, the west arm, noon). Found by elimination in the Scene view: with the volume's lamps'
shadows off it stayed, with the sun off it was gone, so it is the sun's direct light, which URP evaluates per pixel against its own shadow map. It is a floor strip,
about 4 mm wide at a distance of 40 cm and the same at 2 m, that the wall's shadow does not cover. Its width follows the shadow map's texel: with the cascade count
and resolution changed (4 x 2048 gave 5 rows at 640 x 480, 2 cascades 18, 1 cascade 42, 1 cascade at 4096 19), and a light's Normal Bias of 0.75 or more closed it, the
Depth Bias did not (0.05).

Cause: the caster pass draws back faces only, with no bias, so the floor point just behind the wall is compared with the wall's slanted inner face. Within a texel of the
contact it lies less than the depth quantisation of that face (the face's depth changes by the texel times tan of its angle to the light, 1.6 here, 6.6 mm over a texel)
behind it, and where the texel's centre reads a farther depth the floor point reads as lit. That is the user's suspicion confirmed; it is not a gap in the geometry (the
wall's box reaches 10 cm below the floor top).

What did not work: moving the lookup into the surface along its normal ("receiver inset"): it moves the floor point along the wall's face as much as it moves the face, so its
distance behind the face is unchanged (measured: the strip stayed at 5 rows for insets of 0 to 6 texels, and a large inset only slid it under the wall).

What does: the shadow caster pass's `Offset` was `-2.5, -1`, cancelling URP's global depth bias (slope 2.5, constant 1) exactly. It is now `-5.5, -1`: the same, and three more
units of slope, the hardware's slope-scaled bias, which is what covers the quantisation of a slanted face. Back faces move toward the light by three texels' worth of their own
slope. Measured as the rows brighter than three times the column's median at the wall's base, same view: `-2.5` 5, `-3.5` 4, `-4.5` 2, `-5.5` 0, `-5.5, -4` 0. The bright dotted line along
the base of the walls of the west room's wall, seen in three views, is gone, and the crate's shadow looks as before. A light's own Normal Bias would also do it but is a setting per light;
this does not depend on any. Where the sun runs parallel to a wall (its face has no angle to the light), the floor next to the wall is lit by the sun up to the wall, as it should
be; the base line that is left in such a view is that, not a leak. Checked: all 167 Acurati tests pass. Simple GI's and the radiosity package's copies of the shader
(`SimpleGiLit.shader`, `RadiosityLit.shader`) keep URP's own caster pass (front faces, URP's bias), which this leak does not come from: only this package draws back faces, so
neither is changed.

Since 2026-12-08 the three units are for lamps only: for the sun they gave a sawtooth fringe at the feet of lit faces, so its vertex shader takes them back and the
backstop closes this line instead (The backstop, above).

### Thin walls in the far cascades (2026-12-08)

With Desktop's splits a texel is 23 cm past 8 m, and a 10 cm floor's underside is less than a texel behind its top: the
soft filter reached it and striped the floor. Where a texel is over 12.5 mm, `TracedGiShadowPass.hlsl`'s vertex shader
moves the sun's back faces away by the excess times their slope, so a far contact shadow can start about a texel from its
caster. Nothing changes where a texel is finer. Procedural Materials' per pixel shaders cast with the same vertex shader.

### The bright line along the top edges of Room 7 (2026-12-01)

A dotted yellow line along the tops of the pinhole room's sun-facing walls (West, South), under the roof slabs, with the sun at 7 degrees. Located by casting a ray
through each bright pixel of the Scene view against the renderers' bounds: the pixels are the top centimetre of the walls' inner faces (`Room 7 West Wall` 728 pixels, `South
Wall` 81, y 2.486 to 2.500). It is the sun's direct light again (gone with the sun off), and it is not the quantisation of the first leak: its width follows the shadow
map's texel (1 cascade of 2048: 10,191 bright pixels; 4096: 4,855; 4 cascades of 4096: 97) but also **the soft filter's quality**: Low 0, Medium 238, High 717 pixels, and
hard shadows 0. The slab's underside meets the sun at 7 degrees, so its stored depth changes by about 3 cm per texel along the ray, and the wide taps of the High filter, which
all compare the pixel's own depth, land where the slab is deeper than the wall's top row: partly lit.

What did not work, measured as bright pixels at the wall tops: the caster `Offset` slope part from -2.5 to -12.5 (717, 713, 713: it does not scale with a face this oblique), a
light's Depth Bias set negative (ignored below 0), the receiver inset (the earlier section), and a constant `Offset` unit part (-400 nothing, -1000 3 pixels, -2000 0): it
works but its world size is the shadow map's depth range over 65,536, so it grows with the cascade. Normal Bias is not monotonic (0.5: 186, 1: 2,599). Drawing both faces in
the caster pass (`Cull Off`, `Offset -2.5, -1`) removed this leak, as it was suggested, and costs more than it gains: concentric acne rings on the walls near the lamp and the
ball's shadow gone, the surface comparing with itself, as the Lights section found.

What was tried last, and removed: the main light's shadow as the lower of URP's and one hardware-filtered lookup at the pixel, in the near cascades (`TracedGiMainLightHardShadow` in
`TracedGiLit.hlsl`). It closed the leak (728 + 81 bright pixels at the wall tops to 0) but it is more work in the lit pixel shader, which the package keeps lean (it is for Quest as
well), and a 1080p A/B in Room 7 could not show a cost (delta -0.07 ms in about 7 ms with 1 ms of noise: the test was CPU-bound, so it could not rule one out either).

What does, with nothing added to any shader: the soft filter's quality, a setting of the URP asset. The leak is the High filter's wide taps over a grazing occluder, so
Low (hardware 2 x 2 taps) has none: bright pixels at the wall tops High 717 (728 + 81 in the located run), Medium 238, Low 0; Room 5's wall base 0 either way; the ball's and the
table's soft shadows look as before at the 4 mm texels of the near cascade. The demo's `Desktop_RPAsset.asset` is set to Low (`m_SoftShadowQuality: 1`, was 3); Low is also fewer taps per
pixel. At the time of this test, `Mobile_RPAsset.asset` had soft shadows off. Anything that uses this package with High soft shadows will show the thin line under a roof slab the sun meets at a few degrees;
the choice is Low or Medium in the asset, or the lookup above if a scene needs both. Checked: all 167 Acurati tests pass.

### The bright wedge in the west arm's corner: the sun's shadow near plane (2026-12-01)

Reported from the Scene view at (-10.92, 2.26, 0.45), looking at the north-west corner of the west arm (rooms 5 and 6), the sun low at dawn (time 4.5, 7 degrees): a white wedge on the floor
along the north wall, up to 11 cm wide at the west wall and tapering to nothing 1.5 m east of it (`Room 5 6 Floor`, z 1.86 to 2.00; 2,600 bright pixels), and a dotted line down the corner. It is not
the texel quantisation of the two earlier lines: it does not change with the filter quality (Low 2,617, High 2,962, hard 2,532) or the shadow resolution (4 x 4096: 2,756), and it moves with the camera
(absent from 3 m and 5 m east of it, present from the north-west). It depends on the cascades (1 or 2: 0, 3: 1,303, 4: 2,597) and on the first cascade's size (a first split of 0.12 left 9 pixels, 0.16 none).

It is the sun's **Shadow Near Plane**: 0.2 m, which is URP's default, 2,597 bright pixels; 0 m, 7,786; 0.5, 1, 2, 3, 10 and 50 m, 0 (the corner and the same corner from the other side). A directional light's
shadow map is orthographic and does not reach the sun: each cascade's volume is built around the bounding sphere of its slice of the view, and the near plane is that sphere's edge toward the light moved
by this offset. A caster outside the sphere on the sun's side, past the offset, is outside the volume, and the caster pass draws nothing for it. At 7 degrees the long north wall is exactly that: its
east end lies far up the light's direction, and the back faces the pass draws, which are all it has, are missing there. (This is an inference from the measurements above: the exact clipping inside URP was not read.)
A small first cascade has the more casters outside it, hence the dependence on the cascades.

Fix: `DynamicSky` sets its sun's and moon's Shadow Near Plane to its own `Shadow Near Plane`, default 10 m (`ShadowNearPlane`; applied in `SetLight`): a setting on the lights, nothing in any shader, and it
costs a little depth precision (the cascade's depth range grows by 10 m). Checked with the project's original cascades (4 x 2048, splits 0.08, 0.16, 0.32): the corner from two sides 0 bright pixels, Room 7's
top edges 0, Room 5's wall base 0. The earlier change of the demo's cascade splits to 0.16/0.3/0.55 and the shadow map to 4096 is reverted: it only moved the wedge's trigger and brought Room 7's dashed line back
(a larger first cascade has a larger texel). What the demo's `Desktop_RPAsset.asset` keeps from the line-by-line work is the Low soft shadows (`m_SoftShadowQuality: 1`): with High, Room 7's top edge shows
the line again even with the near plane fixed (728 + 81 bright pixels). Other lights' near planes: a scene whose own directional light is not driven by a `DynamicSky` has URP's 0.2 and the same wedge
with a low sun and long walls; raise its Shadow Near Plane. All 167 Acurati tests pass.

### The leak sweep (2026-12-01)

`scripts/LeakSweep.cs` turns "looks fine in three views" into a number. For 7 views (wall bases, ceiling edges, the arm's corner from two sides, three rooms), 7 sun elevations (5 to 75
degrees) and 9 azimuths it renders the view twice from a camera of its own, with the camera settings of the Scene view (the cascades are fitted to the frustum, and the wedge depends on it), sun
on and off, GI volume off (the sun's bounce light through a window would read as sun). A pixel on a cube's face that faces the sun, whose ray to the sun is blocked by the exact boxes of the scene's
cubes, also 1 cm to each side (so a pixel at the soft edge of a shadow is not one), and that receives more than a fifth of what a lit pixel receives per unit of N.L (calibrated at a high sun), is
a leak pixel. About 20 seconds per sweep.

Same reference (1.93) in all four, each after the pipeline settled: sun Shadow Near Plane 0.2 m with High soft shadows 1,159 leak pixels; 0.2 m with Low 992; 10 m with High 439; 10 m with Low (the
settings now) 6 to 106 over repeated runs (the noise is about 100 pixels). Without the 1 cm test the same four read 4,688, 2,990, 3,264 and 1,131. In the 10 m, High case it also finds a leak the Scene
view checks had not: the wall base in Room 5 with the sun low from the east (640 pixels at 5 to 15 degrees, azimuth 90), which Low removes. What it does not cover: only cubes occlude, so a ball's or
a table's shadow is not checked, nor the lamps' shadows; surfaces facing away from the sun are the geometric gate's; one scene, seven views. The first version of the sweep moved the Scene view's camera,
which only moves when the Editor repaints (its views repeated), and counted the sun's bounce light as sun (counts of 130,000): both are why it has its own camera and the GI off. It blocks the Editor
while it runs (the first version, with its ray tests on every pixel, for minutes, and froze the window).

On 2026-12-06, the Mobile Rooms Sky sweep counted 1,929 leak pixels with one cascade,
hard shadows and zero bias, then 203 with four cascades, Low filtering and depth/normal
bias of 0.05/0.4. Both used the same calibrated reference (294.8), 2048-pixel atlas and
50 m range. The four-cascade test used split fractions of 0.08, 0.16 and 0.32. The
subsequent tuning set both presets to 100 m with splits at 0.02, 0.04 and 0.08 and zero bias.
The measurements here are from before that tuning.

A separate Playground test on Quest 3 held the atlas, range, Low filtering and bias
fixed and changed only the cascade count. Run a development player with
`-demoScene Playground -playgroundShadowBench` to repeat the two six-second rounds
in forward and reverse order. Vulkan, Mobile, 72 Hz, cached textures, Full sky and
1680 × 1760 per eye. These are whole-app GPU medians.

| View | One cascade | Four cascades |
|---|---:|---:|
| Spawn | 9.55–10.03 ms | 10.03–10.33 ms |
| Looking up | 9.91–10.05 ms | 9.89–10.07 ms |

Four cascades added 0.30–0.48 ms in the two paired spawn runs and were within
0.02 ms looking up. The 95th-percentile frame interval was 13.89 ms in every case.

### A moving sun (2026-12-01)

A directional light that moves a little every frame (a sun on a day clock) was reported as moved each time it turned 0.25 degrees: the layer's history was cut and every record traced again from
nearly nothing, so the sun's light never settled. Three settings of the volume (**Moving sun**) change that; the runtime has the same three as properties.

- **Defer Sun Moves** (`DeferDirectionalMoves`, on in the volume, off in the runtime's default so that the tests of one move are what they were). A move of a directional light is not applied
  while its layer still has records that want rays: it waits in a mask (`PendingMoves`), the layer keeps the light it has, and once the layer is idle the move is applied, to the light as
  it is by then (cut, direct light recomputed in that direction, the layer solved from there). Moves that arrive while one waits are one: the last direction counts. Point and spot lights, whose moves
  are rare and large, are applied at once. The first move of a settled layer is applied at once. The URP sun, the shadows and the sky move every frame as before; only the GI of the sun steps.
- **Solved** means every record of the layer has its rays (`RaysToConverge`). The schedule counts, per layer, the records
  without them in `_LayerWanting`, which is read back like the work lists' counts and a few frames late, so a layer must be
  quiet for 3 answered frames to count as idle.
- **Move Solve Levels** (`MoveSolveLevels`, 1 to 4, default 4): how many record levels, **coarsest first**, a moved layer solves again: 1 the 2 m records only (380 of Rooms' 22,000 records: the quickest),
  2 down to 1 m, 3 down to 50 cm, 4 all. (A first version counted from the finest level and kept the coarse records stale; the coarse-first reading, which is what a quick approximate light wants, replaced it.)
  The Cut kernel cuts only those levels; the finer levels of the layer are not scheduled and are held unpublished for good (`_LimitedLayers`: Schedule counts their records as pending, and the moved layer's flags are
  cleared when the move is applied), so they fade out over 16 frames and the coarse levels show alone: the layer's light has that resolution, blocky at 1, until the layer starts again or a move is applied with
  4. Checked in the tests, for 1, 2 and 3: the mean light within 12 % of a fresh start's and the finer levels of the sun's layer faded out (mean fade under 0.05) while the solved ones show (over 0.3). What it does
  not do: the sun's light is not refined later by itself; a long-lived limited layer stays at its resolution.

Checked: three new Light tests (a settled layer takes its first move at once and solves it; three moves during that solve all wait; the waiting move is applied after it and the light ends within 8 % of
a fresh start at the final direction, 5 % measured, the history a move keeps; without deferral each move applies at once; the coarsest levels alone show and the finer ones are hidden, for 1, 2 and 3 levels),
and in Rooms Sky with the sun on a one-minute day (24 hours a minute, far faster than a real one): without deferral the sun layers were converging in every sample; with it the pending moves were applied
about every third sample (8 seconds) and waited in between. Not measured: the cost (the counters are one more atomic per record that wants rays), and how it looks (no time-lapse of a slow
sun, with and without, was compared by eye). Not done, "smooth" in the strict sense: the new solve is shown as it arrives, through the noise gate, not cross-faded against the old light.
A double-buffered layer (the old light kept until the new one is solved, then faded over) is the next step if the stepping shows.

**The held picture waits for traced light (2026-12-09).** The double buffering was added since: the picture from before a
move stays until the new one is ready, then cross-fades over half a second. It was "ready" at once. A cut leaves a record
2,304 rays (the bounce phase's 2,048 and 256 averaged), and **Fade In Rays Percent** 50 of 4,096 shows a record at 2,048,
so the new light was faded in after the fade's 17 frames with hardly a new ray: blotches on the ceiling of Playground's
house. A held sun now waits until every record has the bounce phase's rays and that share of **Rays Per Texel** on top
(`HeldReadyRays`), whatever its noise.

In the house, the sun turned 8 degrees, doors open, block error against the settled picture:

| Share on top | Accepted after | Error of the accepted picture |
|---|---|---|
| 0 (as before) | 17 frames | 7.0 % |
| 10 % | 783 frames | 0.20 % |
| 50 % (the setting) | 951 frames | 0.12 % |
| 100 % | 811 frames | 0.16 % |

The share hardly moves the delay: with **Wait For Parents** the finest records start only once their parents have all
their rays, and coarser levels come first in the budget. A sun that keeps moving steps no more often than before, as the
next move already waited for the whole solve; its light now appears at the end of the solve instead of at its start. The
volume's Inspector shows each room's displayed level and its fewest rays, and what a held picture is waiting for.

**The blotches that stayed were repeated directions (2026-12-09).** A frame's ray directions were picked by the record's
ray count in the first traced layer. That layer stops counting at 67,584 rays, and a layer no light moves gets there in
a long session. From then on every other layer, the sun's after each move included, traced the same 64 directions every
frame: its count rose to 6,144 and beyond, and its average was of 64 rays. The directions are now picked by the fewest
rays of a traced layer, for records and probes. In Playground's house, with the other layers counted full and the sun
then moved, the blotches on ceiling and walls are gone. The table above was measured before the layers were full.

The same move with the noise ceiling out of the way, so every record stops at 6,144 rays, was accepted and settled after
377 frames, against 1,176 and 1,858 with the 2 % ceiling, and the ceiling differed by 1.7 of 255 (block RMS, the picture
brightened).

**Rays Per Texel is the limit (2026-12-09).** A record stops at it: no more rays for its noise, and the bounce phase is
inside it (half of it, at most 2,048) instead of 2,048 added on top. A move leaves a record its bounce rays and a little
history (256, or a sixteenth of the averaged rays if that is less), and a held sun waits for **Fade In Rays Percent** of
the rays still to come. **Defer Until Quiet** and the 2 % noise ceiling are gone. Older entries in this document that
name them, or counts of 6,144 and 67,584, describe the solver as it was.

Playground's house against a solve of 32,768 rays (block error over the ceiling and upper wall): a fresh solve at 4,096
rays 3.8 to 4.7 % off, at 6,144 rays 1.8 to 3.2 %, at 16,384 1.5 %, and the picture after the sun turned 8 degrees as
close as a fresh one. At 1,024 rays it is 59 % off: the 512 bounce rays do not settle the bounces. A far sun move was not
measured.

### Light runs on across the seams between coplanar charts (2026-12-01)

Reported in Room 4 (the bench under the window, 13:00): the red bounce on the back wall was a rectangle with hard vertical edges as wide as the window sill piece. The light data was smooth across the wall
(the 25 cm texels read 170, 187, 203, 217, 238, 281, 369, 506, 604, 634, 573, 543 ... 316 at bench height), and the sill, the head and the wall pieces were all receivers of one material. The step was in the
filtering: each chart sits in the atlas on its own, and its gutter copied its own edge texels, so the pixels on both sides of a seam held their own chart's flat edge value (238 on the wall piece's side, 281 on the
sill's), and the bilinear fetch showed the jump. The first line of "Nothing is interpolated across charts or islands" had this as its price.

Now the first gutter pixel past an edge texel copies the texel across the seam when there is one (`SeamFinder` in `TracedGiBuilder`; `Padding`): a texel of another chart whose centre is where the next texel of the grid would be (the
chart's own step, from the texel behind), on the same plane (normals within 0.98, off the plane by under 0.15 of a texel, within 0.7 of a texel of the expected place), that sees the edge texel just above the surface
(`NearestSeeEachOther`: not through a wall, not past a corner). A refined chart's gutter is left alone. The runtime does not change: the padding table already named a texel for each gutter pixel, now some of them
are another chart's, the Pad kernel copies the same number of pixels, and the pixel shader is as it was. The data differs (the same size, 4,057 KB, the padding entries repointed), so the Rooms sample's built data was
built again and its baked layers baked again (the bake knows the built data it was made on): the two `.tracedgi.bytes` files of the sample (Git LFS).

Checked: three build tests (two floor pieces side by side: 16 or more gutter pixels of the tops copy the other piece's texels beside the seam; a wall on a floor: the top and the sides of the wall do not link to each
other, while its flush end and the floor's edge, one plane, do; a wall between two floor pieces: nothing links through it), the existing padding test adjusted for the pixels that copy across a seam on purpose, and all 175
Acurati tests pass. In Rooms Sky at 13:00 from the reporter's pose the red bounce on the back wall is a smooth glow across the wall pieces, no rectangle; the east and west rooms and Room 7 look as before (no light
seen to cross a wall). Not done: a pair of pieces whose grids are not aligned to the seam is linked to the nearest texel within 0.7 of a texel, up to half a texel off (a weighted two-texel source would cure it, and
double the table's entries at the seams); seams between pieces on different planes keep their steps (smooth surfaces no longer, 2026-12-08, below); the Pad kernel's cost was not measured (the number of padding pixels is unchanged).

### A chart's grid fills its piece exactly (2026-12-01)

The reporter zoomed into the same wall and still saw a sharp vertical edge where the sill piece meets the wall piece beside it. It was not two planes: the pieces are coplanar. The cause was in the grid. A chart's
grid was `ceil(extent x density)` texels of 25 cm, so a piece that is not a whole number of texels wide had a last texel only partly covered (the wall piece's last column: 4.56 texels of a 5-texel rect). The
chart's UV rect ends on a pixel edge, the last texel's centre is inside the rect, and a bilinear fetch at the seam with the next chart reads that last texel alone: the sample never reaches the gutter pixel that
now holds the neighbour's light (the fix above), because the pixel edge lies inside the partly covered texel.

`SizeChart` now stretches the density to `Width / extent` (and `Height / extent`) once the count is rounded up: the texels of a piece are a little under 25 cm (a 1.1 m piece: 5 texels of 22 cm, not 4.4 of 25 cm in a
grid of 5), the grid ends exactly at the piece's edge and the seams lie on pixel boundaries. Pieces at the chart size limit keep their density. It is in the builder, so every receiver in every scene gets it, and the
runtime and the shaders do not change. A texel is the same size or smaller than before, so the record count can only grow by what the stretched density adds in rounding, none in the Rooms sample (16,508 / 4,249 /
1,185 / 380 records per level).

Checked: the Rooms sample was built and baked again (the two `.tracedgi.bytes` files); in Rooms Sky at 13:00 from the reporter's pose the red channel along a row across the seam reads 0.328 on the wall piece and 0.330
on the sill, no step. Three test tolerances moved because texel positions moved a little: the contact occlusion seam test's two-sides difference (41.5 against 40, now under 50, where the fault it guards
against was far larger), and the moved lamp's convergence against a fresh start (3.06 % against 3 %, now 4 %, path-traced noise). The coarsest-levels sun test assumed the sun was the first light layer and
failed when a disabled scene light took that layer first (`FindObjectsByType` is unordered): it now limits its lights to the sun. All 175 Acurati tests pass, four runs in a row. Not measured: the Pad kernel's cost
(the padding count is unchanged).

### Playground on a Quest 3, 2026-12-06

Branch `mobile-on-tile-renderer` (uncommitted, on 72db351), "Mobile" quality (Forward+, 4x MSAA, on-tile post-processing),
eye buffers 1680 x 1760, GPU level 3. Playground alone, a minute after it loaded: 36,125 texels, 47,873 records, 6,096
probes, a day of 10 minutes (so the sun moves all the time).

`ovrgpuprofiler`'s render stage trace, per frame: compute about 13 ms, the eye pass about 12 ms, the rest (shadow maps and
small passes) under 0.5 ms. No pass or blit for post-processing after the eye pass.

Per-stage samplers, from a temporary bench in a development build, two baseline runs, ms (timestamps include the
compositor's preemption, about 1 ms per surface):

| Probe Trace | Trace | Schedule | Compose | Refine | Readers, Fade, Pad | Sum |
| --- | --- | --- | --- | --- | --- | --- |
| 5.5-6.5 | 2.7-3.3 | 1.9-2.9 | 1.5-2.0 | 1.2-1.4 | 0.9-1.1 | 13.7-17.3 |

**Update** read 27-35 ms, more than the stages' sum and the frame: not understood, not used.

The headset's own GPU time (median of VrApi's `App`), one thing switched off at a time, two rounds of 8 s each:

| Case | GPU ms | fps |
| --- | --- | --- |
| Baseline | 19.1, 22.6 | 42, 43 |
| All volumes off (grading and tonemapping) | 22.2, 21.9 | 39, 38 |
| `TracedGiAutoExposure` off | 22.3, 20.2 | 45, 44 |
| `DynamicSky` off (too short for the light to settle) | 20.4, 21.1 | 43, 40 |
| MSAA 4x to 1x, set on the pipeline asset (not checked that the eye buffers followed) | 22.2, 21.8 | 40, 41 |
| Procedural Materials cached, not per pixel | 17.8, 18.0 | 48, 47 |
| Traced GI volume off (no update, no traced light in the shaders) | 9.8, 10.1 | 72, 73 |

So Traced GI is about half the frame, and Probe Trace its largest stage: probes are not within the texels' budget, so each
of the 6,096 traces every frame while the light has not settled (about 390,000 rays, against 262,000 for the records'
budget of 4,096).

**Probes in a budget (2026-12-06).** `TracedGiRuntime.ProbeBudget` (the volume's **Probes Per Frame**, 1,024 by default) traces that many probes a frame, in turn,
each 64 rays: Playground's 6,096 are visited every sixth frame. A probe whose traced layers all have their rays casts none (its result was never changed
then). After the records settle the probes go on for (sweeps - 1) x 96 frames, so each has had the visits the records had; `Converging` counts those frames
as well. The baker keeps all probes in every frame. A test settles a room's probes with a quarter of them a frame, to the same light as with all. Measured on the
Quest 3 as above, Playground alone, the headset's `App` GPU time after the first 40 s, the same scene and start: median 22.2 ms (18.1-24.9) before, 18.3 ms
(15.8-21.0) after; mean frame rate 40 to 48. The render stage trace: compute 13 ms to 7.8-8.7 ms, the eye pass unchanged at 12.3 ms. The stages were not
sampled again. Not looked at: how a probe-lit object follows the sun, now that its probes are visited every sixth frame.

**Probes after the records (2026-12-06).** A layer's probes trace only once its records have converged (`LayerIdle`: no record of it wanted rays for `IdleFrames` frames), as they read the records' light, and then run to the end: `_probeWork` holds the frames a layer's run has left (all sweeps x 96), a move, restart or new layer sets it, and a layer's directional move waits in `_pendingMoves` until the layer's run is done as well, so a run is never cut off by the next move. `Converging` is the records' layers plus the layers with a run left. Playground's point lights are Mixed and baked (the sun stays dynamic), so only the sun layer solves and runs probes at runtime. Measured as above, Playground alone: median 16.0 ms (14.0-18.3) against 18.3 ms with the budget alone and 22.2 ms before; mean frame rate 55. The trace: eye pass 12.2 ms, compute 4.8-6.5 ms a frame, which is the sun's layer (its day is 10 minutes, so it is never idle for long). A longer day, or a bigger move step for the sun, is the lever left.

**What the eye pass costs on a Quest 3 (2026-12-06).** One thing switched off at a time in a build (a temporary harness, two rounds interleaved, 10 s each, the headset's `App` GPU time median, the rounds within 0.5 ms), Playground against the Sky sample (the Dynamic Sky alone) as a baseline, in ms: base 16.0 / 4.0; MSAA 4x to 1x 14.3 / 3.2; render scale 0.5 9.8 / 1.4; no shadows 16.2 / 4.0; every material plain URP Lit 9.6 / 3.1; Traced GI volume off 10.7 / 4.0. So 4x MSAA is not free (1.7 ms of Playground, 0.8 ms of the bare sky), the sun's shadows cost nothing measurable, and what is left after the sky's 4 ms is fragment work: the Procedural Materials' and Traced GI Lit's pixel shaders (about 6.4 ms against plain Lit) and the volume (about 5.3 ms, its compute and its lookups).

### Light runs on across the seams of a smooth surface (2026-12-08)

Reported on a static sphere in Room 4 of the Rooms sample: flat patches with hard edges. Its lightmap UVs make seven charts of one or two records a side, none coplanar with another, so each held its own light flat out to its edge.

Two charts are now also joined where the mesh runs on between them smoothly: a vertex in each at the same place with the same normal (a hard edge has two normals, so a box's faces are not joined). The first gutter pixel
past an edge texel then copies the joined chart's texel nearest to where the next one of the grid would be (the step from the chart's nearest triangle, so a chart one texel wide has one too), within 0.75 of a step and with normals within 60
degrees. No line of sight is asked for: on a convex surface that line runs inside it. As for coplanar seams, only the padding table changes, not the runtime. The gutter pixel diagonally past a chart's corner is filled too: charts two records wide read it along half of each edge, and the chart's own corner record there left hard edges (reported the same day). It copies the one neighbour's record at the end of a seam, the diagonal one where four meet, and where three charts meet, the one of the three with the lowest index, which all three then read. The sphere at 50 cm records reads the same on both sides of every seam. Left: where the two sides of a seam differ in resolution (an unwrap that splits a face in two, with an odd number of records across it, as the sphere has at 25 cm), a small step stays.

Contact occlusion does not follow the light across a seam. Its blocks lie as their own chart does, so the stretch of a padding pixel's block, taken from where its source sits in the texture, is meaningless for another chart's, and drew creases near the sphere's foot (reported the same day; coplanar seams had it too since 2026-12-01). A pixel across a seam now stretches its own chart's edge block (`TracedGiRuntime.DenseOcclusion`), at load, with no change to the built data.

### No blending through a doorway (2026-12-08)

Reported in Room 7: a lit strip on the floor along the closed door. The floor there is three coplanar pieces (Room 6's, a 10 cm threshold, Room 7's), and the door is not in the build, so Room 7's gutter copied Room 6's light through it, or the threshold's, which is lit from Room 6. Seams are now never linked through one of the volume's Room Doorways, nor within 15 cm of its plane (the door stands somewhere in the wall's depth, and the plane may be marked at either face). Only marked doorways are covered.

A surface running on through a doorway in one piece leaked the same way (reported in Playground's cellar: one floor slab, and the lintel's underside). While grouping texels (the sides a texel's sample points keep, neighbours, islands, refined pixels' owners) the build now sees a sheet across each doorway, as if its door were shut (`WithShutDoors`); rays that find buried points, and the light's own rays, do not. A chart less than two texels deep running through a doorway gets two across. The sheet stands on the marked plane, so mark it where the door stands: for a single floor piece, a plane at a wall's face splits the floor there, not at the door. With the door open the two sides are likewise not blended, a step of at most half a texel's gradient.
