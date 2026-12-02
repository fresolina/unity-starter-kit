# Simple GI: design notes

Status: milestones 1 and 2 are built (the scene as boxes, the compute tracer, the face cache, a debug
view, and Simple GI/Lit, which lights with the cache). See [Current state](#current-state). Items marked
**(unverified)** were read from docs, forum posts or package source and have not been tested here.

## Goal

Dynamic global illumination for URP that looks good on PC and still runs on Meta Quest 3, where
the only difference between the two is a quality setting: coarser face cache, fewer rays per
frame, longer history, shorter range, lower render scale. The same scenes, assets and materials on
every tier, with no baked lightmaps, probes or shadow textures.

## Rules

1. **Direct light is never temporal.** The sun, spot lights and flashlights are shaded in the
   forward pass with this frame's shadow maps (URP's own). Only indirect light may lag. About
   5 seconds of lag on indirect light is fine, any lag on direct light is not.
2. **The GI cache holds indirect light plus steady emission.** Never store the direct term of a
   real light in it. Emission is the one exception: in URP nothing else lets an emissive surface
   light its surroundings (real-time lights are directional, point and spot; area lights are
   baked only), so its light arrives through the cache and lags like the rest. Use it only for
   steady glow (screens, signs, lit windows, lava). Anything that switches, moves or that the
   player relies on to see must be a URP light: it shows at once and still bounces.
3. **Nothing is baked.** The scene description is built at load from the meshes, and work stops
   when nothing has changed (converge, then idle).
4. **One quality meter.** Every cost is a parameter of the quality tier, not a different code path
   or different assets.
5. **Fast to change on the low tier.** If a large change arrives (a light moves), shorten the
   history for the affected region, so stale bounce light doesn't sit next to fresh direct light.
6. **Enable-disable**: the system can be turned off entirely, leaving only URP's own direct lighting and shadows.

## Performance rules

Performance is a design requirement, not a later pass: Quest 3 is the target that decides. These
are defaults; deviate only with a measurement that says otherwise, and record it here.

**Budgets and measuring**

1. **Every pass has a budget per tier in milliseconds**, measured on the device, not estimated. A
   change that adds work states its cost on PC and on Quest.
2. **One test scene per tier** records GPU time per pass and frame time, so a regression shows up as
   a number. Profile GPU passes with timestamps (D3D12 on PC), and on Quest with OVR Metrics,
   Perfetto and RenderDoc.

**Where work happens**

3. **The pixel read is fixed and tiny:** a constant, small number of texture taps and a few ALU
   operations. No loops, rays or searches in a fragment shader.
4. **Tracing runs only in compute**, spread over frames, and stops when the scene is settled. Any work
   that still runs when nothing changes counts as per-frame cost.
5. **Compute only what changed.** The CPU uploads only the boxes that moved (partial buffer
   updates), and the GPU re-traces only dirty faces.

**Memory layout**

6. **Split hot from cold data.** The ray test reads only what it needs: box centre, rotation and
   half-size, packed tight and 16-byte aligned. Albedo, emission and flags live in a separate
   buffer, read once per hit. The face cache is a third.
7. **Store what the inner loop needs in its final form.** Keep the world-to-box rotation and centre
   precomputed, so a ray test is a transform plus a slab test, with no quaternion maths per test.
8. **Keep neighbours together.** A box's six faces are adjacent in memory, so one hit reads one
   small region. Order boxes spatially (Morton order) so nearby boxes share cache lines.
9. **Bits for questions, words for answers.** Flags that a loop tests often are bits in a packed
   word; don't read a 4-byte value to learn one bit.
10. **Store in half precision, accumulate in full.** Irradiance and albedo are fp16 packed into
    `uint2` (not `StructuredBuffer<half>`, which is patchy on some APIs). Sums are fp32. A running
    average stored in fp16 is rounded stochastically (`SgToHalfStochastic`): its steps shrink below one
    half-float step as the history grows, and `f32tof16` truncates on D3D12, so plain conversion drifted
    the light down. Stochastic rounding is right on average but adds noise that grows with the history
    (about 0.5 % at 500 updates, 1.5 % at 4,096): histories much beyond 500 want an fp32 accumulator.
11. **Budget bytes per box and per face texel**, and keep a table of them here as the layout settles.

    | Data | Bytes | Per |
    |---|---|---|
    | Box as the ray test reads it (`GpuBox`) | 64 | box |
    | Surface: albedo as halves | 8 | box |
    | Box texels: first texel + texel count along each axis + open flag | 8 | box |
    | Coverage: nearest surface depth per cell, 32 x 32 per face | 6,144 | box |
    | Face cache: irradiance as halves + update count | 8 | face texel |
    | This frame's estimates | 16 | texel updated per frame |

**GPU execution**

12. **Keep waves coherent.** A thread group traces rays from the same face, so origins and directions
    are similar and traversal follows the same path. Use a flat thread layout with linear
    indexing.
13. **Cheapest and most common early-outs first**, and judge a branch by how many waves take it, not
    how many threads.
14. **Fixed loop bounds, no recursion**, and no unrolling of memory-bound loops.
15. **Fragment reads go through textures, not structured buffers.** Texture reads use the texture
    cache and free filtering; on Adreno a sampler tap is close to free while buffer reads dominate
    the fragment (measured in the voxel project). Compute writes the face cache into a texture
    atlas for the pixel read.
16. **Never read GPU data back to the CPU in a frame**, and don't make the CPU wait on the GPU.

**Mobile and bandwidth**

17. **Count bandwidth, not only instructions.** On Quest, memory traffic is a large share of power
    and heat. Avoid full-screen passes where a per-object read works, and run any full-screen GI
    pass at reduced resolution.
18. **No per-frame CPU allocations** in the update loop, and no buffers created or resized per
    frame.

## Approach

Software ray tracing with boxes as the only primitive. Rays are traced in a compute shader
against oriented boxes instead of triangles: no hardware ray tracing, no triangle BVH, no voxels.
The light is cached on the boxes' faces, and each face is updated by tracing rays from it. In
effect this is radiosity between box faces, solved with Monte Carlo rays and spread over frames.

### Scene description: boxes

- One oriented box per mesh, generated from the mesh bounds.
- **Open boxes** (`BoxCoverage`): a box is not treated as solid unless its mesh fills it. When the boxes
  are collected, the GPU draws each mesh from its box's six faces, straight inward, and records per
  face a 32 x 32 grid of the depth of the nearest surface (a byte per cell, or none): 6 KB per box,
  no readback afterwards, nothing stored with the scene. A box whose every cell has a surface right at
  its face is closed and stays solid; any other is open. A ray through an open box is stopped only at
  those surfaces: where it enters, at the depth of the entry face's cell, or else at the surface the
  exit face sees, if that lies ahead of the ray's start (it is then hit from behind). So a ring of
  walls round a courtyard, an arch, a building shell or a table lets light through where it has no
  surface, and rays starting inside it are not blocked. Each face of an open box has a second set of
  light texels for its inside, read by surfaces whose normal points back into the box (the courtyard
  side of a ring of walls). An open box's outside texels start their rays on the surface its face
  sees, not on the face.
- Open boxes are approximate: a ray reads the cell where it crosses the face, so a slanting ray is
  read a little off its path; each face knows only its nearest surface, so a third surface in a column
  (the middle shelf of a bookcase seen from above) is missed; and an inside surface's light is
  gathered from the face's plane, not from the surface itself. Several boxes per mesh would be more
  exact for thick concave shapes, but would multiply the boxes every ray tests and need a search per
  pixel; open boxes keep one box per renderer.
- A GPU buffer of boxes: centre, rotation, half-size, albedo and an optional emission colour. Only
  boxes near the camera are active. A moving object updates one entry.
- Emission is averaged over the box's surface area so the total power stays right. A small emissive
  part whose position matters (a bulb on a lamppost) gets its own box. Not part of the first
  version.
- Ray vs box is a few instructions, needs no hardware ray tracing, and runs in plain compute. The
  only acceleration structure is a coarse grid or small BVH over the active boxes, rebuilt on the
  GPU when boxes move.
- Weak spots: terrain (needs its own height-field path), vegetation, curved or organic shapes.
  An object where the box is too crude can use a convex hull or its lowest LOD in the same list.

### Light cache: the box faces

- Each of a box's six faces stores the **indirect** irradiance arriving at it, as a grid of texels.
  A box has a texel count along each of its axes, its size in texels of **Texel Size** (0.5 m by
  default) capped by the quality setting **Max Texels Per Side** (8), so a face gets a grid over its
  two tangent axes: a 10 x 0.2 x 10 m floor is 8 x 8 on top and 8 x 1 on its edges, and a small prop
  stays at one or two per side. The counts are fixed when the boxes are collected, so a box scaled
  later stretches its texels. One texel per face is an "ambient cube" per box, as Half-Life 2 used per
  object; with more, light varies across a face (brighter near a sunlit floor, darker in a corner).
- **A texel per connected surface** (`FaceSurfaces`, `TexelLayout`). Each grid cell of a face, its
  **patch**, has a texel for every connected surface its coverage cells see, not one for the patch. When
  the boxes are collected, each face's 32 x 32 coverage cells are flood-filled into surfaces:
  neighbouring cells join when their depths differ by no more than a slope of two cells' width per
  cell (about 63 degrees) plus two steps of rounding. A step in depth separates them: the top of a
  wall against the floor beside it, a ledge against the ground far below, an edge against empty cells.
  Surfaces of one or two cells join their nearest neighbour; a patch keeps at most four, its smaller
  surfaces joining the kept one nearest in depth; a patch that sees nothing keeps one texel gathered on
  the face itself, for slivers of the mesh its coverage missed (a skirting board along a building-long
  trim). A face that sees one surface has one texel per patch, exactly as before. Why: with one texel
  per patch, a texel's rays started on whatever its cells saw, so a 4 m texel of Sponza's building
  shell averaged sky-lit cells near the roof with a slab 12.6 m below, and the interpolation carried
  that light across a wall onto a dark corridor floor. Finer texels only narrowed such a leak (16 per
  side cleared it at 1.7 times the texels, 32 at 3.5); splitting by surface removes it at 8, wherever
  the step shows in the coverage. Separate renderers (a wall on another renderer's floor) and planes
  seen edge-on do not show there, so they still rely on resolution.
- **Updating a texel:** shoot rays from random points on the texel's own surface in its patch over
  its hemisphere (random cells of the patch tried until one is the surface's, up to 64 tries, else a
  cell recorded for it). A ray that hits another box reads the outgoing light of the texel of the
  surface it hit, in the cell where it was found; a ray that misses reads the sky. Results are
  blended into the texel's history. One thread group per texel.
- **Outgoing light at a hit** = albedo × (direct light computed fresh at the hit with a shadow ray
  against the boxes + the hit texel's cached indirect) + emission. Only indirect light is cached, so
  the direct term never lags (rules 1 and 2), and multiple bounces arrive over time.
- **Leak control comes from the faces.** A wall's sunlit outer face and dark inner face are separate
  values, so light can't interpolate through the wall. Thin boxes are inflated to a minimum
  thickness so rays can't slip through, and ray origins are offset along the face normal.
- **Dirty tracking** (`DirtyBoxes`): a box that moves, scales or is switched on or off marks itself
  and every box whose surface lies within **Change Reach** (8 of its radii by default) of where it was
  and where it is; beyond that it covers under 2 % of a surface's view. A sun, sky or quality change
  marks every box. A marked box gets `ConvergedPasses` more full passes over its texels, then rests.
  Only the moved box's own history is shortened (rule 5); its neighbours keep theirs. Each frame the
  dirty boxes are walked in order, at most one pass each, until `TexelsPerFrame` is used, and the GPU
  gets that work as a short list of texel ranges (8 bytes each). When no box is marked, updating stops.
  Marking is by distance, not by which texels' rays saw the box, so a change whose effect reaches
  further (a large door closing off the sun) can leave light outside the reach stale.
- **Probes only for empty space.** Things with no box (particles, fog) read a coarse probe grid that
  is updated from the same rays. It is not the main cache.

### Cheap extras

- Closed-form ambient occlusion and soft shadows from boxes, for contact shading.
- Sky light and sky occlusion come for free: face rays that miss every box read the sky.
- Emissive boxes light their surroundings like coarse area lights, but only for steady glow: the
  light is low detail and lags with the cache (see rule 2).

### Reading it in URP Lit

A mesh pixel reads the faces of its own box: for each of the box's axes, the face on the normal's
side, weighted by the normal's squared component along that axis less 0.1, with the weights scaled to
sum to 1 (an ambient cube). Each face read costs about ten buffer reads, and with the plain squared
components a normal-mapped surface, whose normals tilt a little every way, read all three faces at
almost every pixel. Less 0.1, a normal within about 18 degrees of an axis reads one face, and a face's
share still falls to 0 smoothly as the normal turns away, so no seam shows where it stops being read.
In an open box, coverage decides which side of a face a surface reads: a surface that the face
on its normal's side does not see, because another part of the mesh lies in between (deeper than that
face's coverage depth in its cell, with a margin of two cells and a 64th of the box for slanting
surfaces), faces the box's inside and reads the inside of the opposite face, which gathers light looking
the same way as its normal (the courtyard side of a ring of walls). Which half of the box the point is in
does not decide it: a flat mesh lies on its box's middle plane, and a floor read that way took the dark
inside of the bottom face. On a face's outside, the pixel blends the four nearest patches only where they
hold a texel of its own connected surface (the surface its coverage cell belongs to), weighting the rest up;
if none of the four does, its own cell's patch does. A pixel whose cell sees nothing takes each patch's
first texel. So light is not blended across a step in depth, at the cost of a few more buffer reads per
face. The weakness is the same as for tracing: a mesh that fits its box badly gets coarse light.

The environment reflection is rebalanced the same way. URP's reflections come from the sky's reflection
probe, which nothing occludes, so a metal bowl in a shaded arcade mirrored the full bright sky and glowed.
The probe is scaled per colour by the cache's light from the reflection direction over the sky's ambient
light from there (reflection normalization, as engines normalize reflection captures by the local
diffuse light): it keeps its detail but takes the colour and brightness of what surrounds the point, the
warm sunlit stone of a courtyard or the dark of an arcade. One factor per colour, not one in all: a single
luminance ratio keeps the sky's blue, and where it exceeded 1 beside a sunlit wall it laid a blue sheen
over every smooth surface. Capped at 64 where the sky is nearly black from that direction. It costs a
second lookup per pixel, for the reflection direction: up to three more bilinear face reads.

**Simple GI/Lit** (`Shaders/SimpleGiLit.shader`) is how Lit gets it: a copy of URP Lit with the same
properties, keywords, passes and material inspector, so a material switches by changing its shader
(**Assets > Simple GI > Switch Materials to Simple GI Lit**). The copy differs from URP's file in a
few marked lines, re-applied on each URP upgrade:

- In ForwardLit and GBuffer, the keyword `_SIMPLE_GI` replaces URP's `_SCREEN_SPACE_IRRADIANCE`, and
  defines it as a plain `#define`. That turns on URP's irradiance path, where `InitializeBakedGI`
  (called from the passes' `InitializeBakedGIData`) would read Lit's ambient light from URP's screen texture.
- `ShaderLibrary/SimpleGiLit.hlsl`, included before the pass code, points the passes' `InitializeBakedGI`
  call at a function that reads the renderer's box instead (URP 17.6 had a `SAMPLE_GI` macro there, which
  17.7's Lit no longer calls). It also includes the first files of URP's `Lighting.hlsl` itself and then points
  Lit's eleven-argument `GlobalIllumination` call (in `UniversalFragmentPBR` and the GBuffer pass) at a
  copy of URP's function that scales the reflection; the copy's one change is marked `Simple GI`. The
  rest is URP's own code, unchanged. Scaling the reflection through URP's occlusion instead (one factor
  for both indirect terms, with the diffuse light divided back) lost the diffuse light where the factor
  reached 0.
- The box index comes per renderer from `MeshRenderer.SetShaderUserValue` (box index + 1; 0 means no
  box, and the shader falls back to URP's ambient probe). It is per-draw data in `UnityPerDraw`, not a
  property block, so the SRP Batcher and the GPU Resident Drawer keep working.
- `SimpleGiSystem` binds the boxes and the face cache as globals and turns `_SIMPLE_GI` on while it
  runs; turned off, Simple GI/Lit is URP Lit (rule 6).

So a pixel reads three faces and its box's axes: no prepass, no full-screen pass and no screen
texture, and it works in forward and deferred, in XR, and on transparent surfaces. Materials that keep
URP Lit, and Shader Graph, SimpleLit, ComplexLit and terrain materials, get URP's ambient light only.

Why not URP Lit itself, through `_SCREEN_SPACE_IRRADIANCE` and its internal irradiance texture slot:
milestone 2 first did that, with a renderer feature that rebuilt each pixel's position and searched the
boxes for it. It works in the Editor, which compiles variants on demand, but URP 17.6 strips every
variant with that keyword from player builds whenever its stripping is on (its stripper keeps them
only for Unity's own Surface Cache GI), so in a player Lit silently used its own ambient light. Turning
**Strip Unused Variants** off keeps them, but turns off stripping for every shader: the demo's build went
from 72 Lit variants to 46k variants to compile. URP's master branch (17.7, Unity 6.7) keeps the
variants only while an active `SurfaceCacheGIRendererFeature` is in a renderer, and the texture slot
stays internal, so a newer Unity does not open the hook either.

### Exposure

GI makes light levels vary far more than URP's flat ambient light does: a sunlit courtyard and the
shaded arcade beside it differ by four or five stops (measured while the demo was in gamma colour
space), so one fixed exposure leaves one of them black or white. In linear colour space, where a bounce
off a mid-grey wall keeps about a fifth of the light rather than half, Sponza's rooms lit only by bounces
under a low sun needed more than the demo's +6 EV and came out nearly black, so the demo now allows
+10. URP has no auto exposure, so the package brings one, **Simple Auto Exposure**
(`SimpleAutoExposureFeature`), a renderer feature to pair with a Tonemapping override:

- **Metering** (`SimpleGiExposure.compute`, one 256-thread group per camera per frame): a histogram of
  the log luminance of a 64 x 64 grid of samples of the HDR image before post-processing,
  centre-weighted (a Gaussian falloff with a sigma of 0.3 of the image; the corners count about a
  sixteenth of the middle). It averages the EV of the light between two percentiles by weight, the
  darkest and brightest 30 % ignored by default, and exposes that average to middle grey (0.18).
  Averaging the brighter half instead (40-95 %) let a sunlit courtyard seen from the arcade set the
  exposure and left the arcade in the dark; a plain log-average is dragged down by black gaps.
- **Adaptation** in EV per second (1.5 brightening, 3 darkening), the first frame jumping, timed with
  the real clock per camera (frame time does not advance in Edit Mode), so the Game and Scene views
  adapt separately. Nothing is read back to the CPU.
- **Applying** it is a full-screen multiply of the camera colour before post-processing, into a
  single-sampled copy that post-processing then reads. Measured at 1080p with 4x MSAA on the dev PC's
  integrated GPU (median GPU frame time over 300 frames in Play Mode, two runs each): with the feature,
  with only its metering, and without it, all within 30.1-30.8 ms, below what the run-to-run noise
  resolves (about 0.3 ms for the copy by bandwidth). A copy that took the camera colour's MSAA cost
  about 1 ms: it wrote every sample and URP resolved it a second time (0.57 ms a frame). Folding the
  factor into URP's own Post Exposure would remove the copy, since URP's uber pass multiplies by it
  anyway, but URP takes that value on the CPU from the volume stack, so it would need a readback a
  frame or two late and work only with post-processing on.
- **HDR only.** A camera whose colour is 8-bit is skipped: one with HDR off, or one rendering into an
  8-bit render texture (URP then uses the texture's format throughout, so the light is clipped before
  post-processing and may be gamma-encoded). Scaling such an image was measured to multiply
  gamma-encoded values, a different curve per brightness.
- Why not meter the face cache's light (cheaper, and it is already there): the cache holds the
  indirect light arriving at the boxes, not the direct sun or the sky the camera sees, so a sunlit view
  would be exposed for its shade, and the metering costs next to nothing already.

### Scalability knobs

Face cache resolution (texels per face), rays per face per frame, active range, update rate,
bounce count, history length, render scale of the irradiance pass, foveation level where the headset
has eye tracking.

### Tracing backends: compute and hardware

All tracing goes through one function, for example
`TraceRay(origin, direction) → (box index, face, distance)`. Everything else (the box list, the face
cache, update scheduling, shading at a hit, the pixel read) is shared, so hardware ray tracing is a
second implementation of that one function, chosen at startup.

| | Compute (the fallback, and Quest) | Hardware (PC with ray tracing) |
|---|---|---|
| Scene | Box buffer plus a coarse grid or small BVH over the boxes | A `RayTracingAccelerationStructure` with one instance per box |
| Primitive | Analytic slab test in box space | A unit cube mesh (12 triangles) instanced with the box's transform |
| Trace | Walk the grid, test the boxes in each cell | Inline ray query in the same compute shader |
| Face of a hit | The slab test says which face | Triangle index ÷ 2 |

- **Triangles, not procedural boxes, on the hardware path.** Triangle intersection is what the
  hardware does fastest; procedural primitives call back into a custom intersection test.
- **Both backends live in one compute shader** behind a keyword: Unity 6 supports inline ray
  queries in compute (`#pragma require inlineraytracing`). The hardware backend is used when
  `SystemInfo.supportsInlineRayTracing` is true, and the compute backend otherwise.
- **They must return the same hits.** A test traces one fixed set of rays through both backends and
  compares the results.
- **The acceleration structure's rebuild or refit when boxes move** is a pass with its own budget
  (performance rule 1).
- **Order of work:** write the tracing as that one function from the start, and build the hardware
  backend only after the compute version works.
- **Unity's Unified Ray Tracing library** (used by Surface Cache GI) offers the same split, but its
  compute fallback is a general triangle BVH, slower than analytic boxes, so the compute backend here
  stays our own. **(unverified)** whether that library is public API.

### Upgrade path

For boxes alone the hardware backend gains little: the compute path is already cheap at a few
hundred or thousand boxes. Its real gain is that a box can be swapped for the mesh's lowest LOD in
triangles, for more accurate hits. The face cache still works, because a hit position projects
onto that object's box faces.

## Current state

Milestone 1 is built: the scene as boxes, the compute tracer, the face cache and a debug view. The debug
view draws each box with its texels' light, and **Box Outlines** draws every box's edges as lines, each box
in its own colour, with or without it.
Milestone 2 is built: Simple GI/Lit lights with the cache, in the Editor and in player builds (see
[Reading it in URP Lit](#reading-it-in-urp-lit)). In the demo the shadows pick up the floor's warm
bounce and the tall box's sides take on the red and green walls.

- Tests check the per-pixel lookup with every face holding its own index as its light: a renderer's
  value picks its box, a turned box is read in its own axes, a 45-degree normal reads half of each
  face, and a value of 0 or past the last box reads no box. A build check reports how many Simple
  GI/Lit variants in a player build read the cache, and warns if stripping removed them all.
- A renderer belongs to exactly one box. Objects outside Simple GI (other layers, skinned meshes)
  get URP's ambient light, not the light of the box around them.
- Open boxes are tested with meshes drawn into coverage (cubes in opposite corners land in the right
  cells, a ring of walls is open from above and covered from the sides, a courtyard on a ground plate is
  seen as the ground 2/2.2 of the way down) and with coverage set by hand (a box covering nothing lets
  a crate inside it see the whole sky; a ring open above gives a crate at its bottom the 0.29 view
  factor of the opening; in a 4 m box whose mesh is two walls 0.5 m in from its sides, a point on one
  wall facing the other is hidden from the far face by the other wall and reads the inside of the face
  behind it, but only when the box is open; a flat mesh on its box's middle plane reads the outside
  from both sides). Auto exposure is tested on uniform images, whose answers are exact: the first frame
  exposes to middle grey, a brighter view darkens at the darkening speed, a black band is ignored, a
  dark square in the middle counts more than a dark band along an edge, and the limits hold.
- Sponza (demo project, 217 renderers) shows why: as solid boxes, its building shell, ring walls and
  courtyard roofs closed the courtyard and the GI was nearly black. With open boxes every one of its
  217 boxes is open (no Sponza mesh fills its box), the cache holds 22,208 texels (both sides of every
  face), and a rebuild including the coverage capture takes 71 ms on the dev PC. The courtyard is a slot
  about 4 m wide and 13 m deep, so its floor sees about 9 % of the sky; the sunlit floor lights the
  walls and galleries above it.
- Sponza's lighting needs the sky in proportion to the sun. Light intensities in URP compare directly:
  the sun adds albedo × intensity × N·L and the sky albedo × its ambient probe, so their ratio is the
  ratio of sun to sky illuminance, about 5-10 to 1 on a clear day. With a sun of 10 and Unity's default
  procedural sky (exposure 1.3, ambient 0.19) it was 50 to 1: surfaces lit mostly by the sky fell five
  or six stops below sunlit stone, the shade went black under any exposure, and the sky itself looked
  black. Sponza has its own sky at exposure 8 (ambient 1.38, 7 to 1). Auto exposure makes the absolute
  level irrelevant, so only that ratio matters. The demo uses Neutral tonemapping: ACES's toe crushed
  the arcade's indirect light, which is what the demo is there to show.
- Lighting changes are judged with visual checks (`VisualChecks`, driven by a Visual Check Set): every view
  of a set rendered under the scene's sun and each sun angle, as the Game view shows it, to images and a
  contact sheet. Sponza's set has ten views (courtyard, arcades, galleries, corners, the hanging vase)
  under its sun, a sunrise along the courtyard (8 degrees) and a low sun across it (20 degrees); 30 images
  take about 15 s. Under both low suns the courtyard is in sky-lit shade, lit by the sunlit upper walls,
  with no leaks or black patches.
- Sponza's meshes are single-sided and URP's shadow pass culls back faces, so its vaults (facing down,
  away from the sun) cast no shadow and the sun came through the cracks along the roof's edges as thin
  bright streaks on the gallery walls and floor. Its renderers cast two-sided shadows. That is direct
  light (rule 1), not Simple GI.

- `SimpleGiSystem`, one per scene, turns every mesh renderer on its layers into one box fitted to the
  mesh bounds. It uploads only boxes that moved, updates only the boxes dirty tracking marks, and
  stops once none is left. `FaceCache` holds the GPU side, so tests drive it with boxes placed by
  hand.
- Dirty tracking, measured by moving each box of a layout once (random boxes 0.4-4 m across, default
  reach; `DirtyBoxesTests`, explicit): one move marks 38-41 % of the texels when 256 or 1,024 boxes
  share a 40 x 40 m area, and 2.5 % when 1,024 boxes are spread over 200 x 200 m. In the demo rooms
  (10 m) a moving box reaches nearly everything: the 1.2 m moving box marks all 7 boxes, the 0.8 m
  crate 10 of 11. The saving is in large, spread-out scenes; small rooms cost what they did.
- Light is in Unity's units: the value Lit multiplies by albedo. Tests check it against answers
  worked out on paper: under a uniform sky of 1, every face of a lone box reads 1; over a floor of
  albedo 0.5, a box reads 1 on top, 0.5 underneath and 0.75 on its sides; a sunlit floor's cached
  light stays 0 (rule 2).
- Rule 5 is `HistoryAfterChange`: a moved box's faces keep at most that many updates of history
  (default 4). Resetting them to zero made a box that moves every frame show only its latest
  64 rays.
- **Rays Per Update** (default 64) is how finely the tracing is sliced over frames. From 64 up a
  thread group shares a texel; below, each thread traces its own, down to one ray per texel per frame.
  Measured on the dev PC's integrated GPU, one update of every texel costs 4.5 ms at 64 rays and
  0.10 ms at 1 ray for 8,606 texels (49 ms and 0.86 ms for 35,762): per ray, 1.1-1.5 times dearer. In
  the textured room, 64 rays with a 16-update history settle at 0.9-1.1 % noise per texel; 1 ray with a
  500-update history at 1.3-1.7 % (about 1,000 rays of averaging, plus rounding noise), but take some
  1,000-2,000 frames to settle instead of about 31 updates. Noise and settling follow the rays spent
  per second; the slicing only sets how smoothly they arrive. A single ray per update needs a longer
  `HistoryAfterChange` (4 updates is 4 rays) and history shortening on lighting changes before it suits
  moving objects or a moving sun.
- A box's albedo is its materials' base colour times their base texture's average colour (`_BaseMap`,
  or `_MainTex`), averaged over the renderer's materials and clamped to 0.98. The texture average is
  taken on the GPU when the boxes are collected, from an 8 x 8 grid of a small mip level (exact for a
  texture with mips, and for one without as long as its size is a multiple of 8), so textures need not
  be readable and nothing is read back. A material or texture change is picked up by `Refresh()` or
  `Rebuild()`.
- The sky is Unity's ambient probe, which is stored convolved for diffuse light, so face rays see a
  blurred sky.
- Moved, scaled and switched objects are noticed automatically. Added and removed objects, and changed
  meshes and materials, are found by `Refresh()`, which keeps the light of every other box. Each box's
  coverage and part of the texel layout (its patches, texels and labelled surfaces) depend only on that
  box, so they are made once and kept with it. Refresh draws and labels only the new boxes, and joins the
  kept parts again into new buffers. Kept boxes stay in their order and new ones come after them, in
  their own spatial order. A compute pass then copies the kept boxes' texels, light and history, from
  the old cache to the new one. A renderer whose mesh changed counts as removed and added. New boxes
  start from nothing. The boxes near an added, removed or restyled object are updated again, as when
  one is switched on or off. In Sponza (217 boxes), adding a mid-sized object takes 8 ms against 160-170
  ms for `Rebuild()`; removing it takes 5.5 ms; with nothing changed, 0.8 ms. These times have
  occasional spikes to 25-55 ms in the Editor. After an add, the light settles in 116 updates instead of
  397: the boxes within Change Reach of the new one are updated again. `Rebuild()` still starts over: it
  puts every box back in spatial order and refits texel counts to the objects' current size. It also
  runs when a setting that shapes the boxes or their texels changes.
- Only the sun bounces so far: point and spot lights add nothing at ray hits yet, and emission is
  not read.
- Faces are divided into texels (see [Light cache](#light-cache-the-box-faces)), and Simple GI/Lit reads
  them bilinearly at each pixel's position. Tests check the layout, the bilinear read (exact at texel
  centres, linear between them, held at the edges), and that a floor texel beside a 10 m wall sees
  0.5-0.6 of a uniform sky while one 7.5 m from it sees over 0.8. In the textured room the shaded wall is
  lit warmer near the sunlit floor and darker towards its top. Neighbouring texels carry independent
  noise, which shows faintly on large flat walls.
- Connected surfaces are tested on the CPU (a wall across a floor splits it, a slope and a speck do not,
  a patch across two surfaces gets two texels, one that sees nothing keeps a texel on the face, a face of
  one surface keeps the old layout) and on the GPU: in one patch, a sky-lit ledge reads the whole sky
  while the floor below it, under a black slab, reads 0.2-0.7, where one texel gave both the average;
  and a point beside a step reads only its own surface's light, not the 3.4 a blend across it would.
  In Sponza they add 14 % of texels (22,208 to 25,404) and 14 % of updates to settle from scratch (347 to
  397), and the rebuild's labelling on the CPU takes it from about 80 to 200 ms. The leak across a plane
  wall onto the corridor floor beside it is gone at 8 texels per side. Sponza's visual checks are
  otherwise alike; the undersides of the arches, whose curve splits into several surfaces where it is
  steeper than the slope limit, read darker and cooler.
- Simple GI/Lit's per-pixel lookup costs more than the face update. Sponza's ten visual-check views at
  2560 x 1440 on the dev PC took 351 ms summed with Simple GI on, against 106 ms with it off (Lit then
  reads URP's ambient probe), with the light settled, so no face update ran. Each pixel reads its box
  twice, for its normal and for its reflection, at up to three faces of about ten buffer reads each. The
  minimum face weight of 0.1 (see Reading it in URP Lit) cut the frame by 21 % (381 to 299 ms, the settings
  interleaved view by view in one session); 0.05 cut 15 %. Sponza's visual checks change by less than two
  renders of the same code differ (exposure and the cache's noise) at 0.05, and a little more at 0.1, where
  vaults read slightly brighter.

Measured on the dev PC's AMD Radeon integrated GPU (Direct3D 12), one update of every texel at 64
rays each (`FaceCachePerformanceTests`, explicit; random boxes 0.4-4 m across):

| Boxes | Texels | ms per full update |
|---|---|---|
| 64 | 384 (one per face) | 0.39 |
| 64 | 8,606 (0.5 m, at most 8 per side) | 5.4 |
| 256 | 1,536 (one per face) | 2.3 |
| 256 | 35,762 (0.5 m, at most 8 per side) | 49 |
| 1,024 | 6,144 (one per face) | 31 |

Measured again on 2026-11-24, after open boxes, connected surfaces and the read-only bindings: 0.73, 3.9,
3.1, 63 and 38 ms. Earlier runs that day gave up to twice those: this laptop's GPU changes speed with its
temperature, so only runs interleaved in one session (the shader settings alternating run by run) compare
two versions fairly. Binding the face cache read-only in the tracing kernels, naming each texel's box in
its info instead of a binary search, uploading each update's ranges through its command buffer and
keeping the trace batch as halves each measured within run-to-run noise on this GPU; they are there for
GPUs with separate read-only caches and less bandwidth, such as Quest's.

One texel per face costs what one face did before texels (0.38, 3.6 and 27 ms in the milestone 1
measurement, within run-to-run noise). A texel costs about the same as a face did, and the time per
frame is capped by `TexelsPerFrame` (4096 by default, about 2.5 ms per frame at 64 boxes on this GPU
while the light is settling, and nothing once it has settled). The demo rooms have 784 and 806 texels.
Every ray tests every box, so the cost grows faster than the box count: the grid over boxes is next
for larger scenes.

On a Quest 3 (2026-12-02, `scripts/quest-smoke.ps1`, quality level GI Mobile, the headset's own GPU time at the clocks it chose, standing
still, light settled or settling): 16.3 ms in the box room, 16.2 ms in the textured room and 87.6 ms in Sponza, where a frame at 72 Hz is
13.9 ms. For comparison in the same run: 6.1 ms for the radiosity cabin, 6.0 ms for Traced Surface GI's Rooms. How much of it is the
lookup per pixel and how much the face update has not been separated.

## Open questions

- Cost on Quest 3 of the face update and of Simple GI/Lit's lookup, apart from each other, measured over a 10-minute run for
  heat. Together they are over the budget (above). Tools: OVR Metrics, Perfetto.
- Shader Graph materials: a Custom Function node can call the same lookup, but Shader Graph's Lit
  target has no way to replace its ambient light.
- Whether Meta's Vulkan driver exposes ray queries on Quest 3. Not confirmed. Adreno hardware ray
  tracing is documented for the Snapdragon 8 Gen 2 family, which the XR2 Gen 2 is related to, but
  this is not confirmed for the headset.
- Whether eye tracking is present on Meta's next headset. Quest 3 has none.
- How skinned characters should be proxied (capsules or a box per body part).
- Whether open boxes need a second depth layer per face (the nearest surface facing away from the face
  as well), so inside light is gathered from the real surface and a third surface in a column is seen.
- Walls the coverage does not show still let light through a coarse texel: a separate renderer standing
  on a big floor (the floor's coverage holds only its own mesh), and a single plane seen edge-on (no
  footprint from above). Drawing nearby renderers, and mesh edges as lines, into a capture used only for
  telling surfaces apart would show both. The inside layer of open boxes is still one texel per patch.

## Prior art checked

- **Unity Surface Cache GI** (URP, preview in 6.7, broad availability planned with 6.7 LTS).
  Real-time diffuse indirect light stored in patches on surfaces, traced against triangles through
  Unity's ray tracing library with a compute fallback where hardware ray tracing isn't available.
  Known to leak (patches cover an area, and temporal smoothing makes it worse), and no Quest or
  mobile numbers were found. Worth testing on Quest before building further. **(unverified)**
- **Voxel GI** (`Unity-Voxel-Lighting`, previous attempt): 32³ irradiance grid with a baked
  occupancy and a voxel shadow system. Leakage is built into the method (its own measurements
  found no usable setting) and the options grew large. This project starts fresh and does not
  reuse its code.
- **GTA V**: cascaded shadow maps, screen-space AO and hand-placed ambient, no real-time GI.
  GTA 6 reportedly uses ray-traced GI and reflections at about 1440p / 30 fps on PS5. Neither is a
  target to copy.
