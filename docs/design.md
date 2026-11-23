# Simple GI: design notes

Status: milestone 1 is built (the scene as boxes, the compute tracer, the face cache and a debug
view); URP Lit does not read the cache yet. See [Current state](#current-state). Items marked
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
    `uint2` (not `StructuredBuffer<half>`, which is patchy on some APIs). Sums are fp32.
11. **Budget bytes per box and per face texel**, and keep a table of them here as the layout settles.

    | Data | Bytes | Per |
    |---|---|---|
    | Box as the ray test reads it (`GpuBox`) | 64 | box |
    | Surface: albedo as halves | 8 | box |
    | Face cache: irradiance as halves + update count, 6 faces | 48 | box |
    | This frame's estimates | 16 | face updated per frame |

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

- One oriented box per mesh by default, generated from the mesh bounds. Hollow things (rooms,
  buildings with interiors) need several boxes, produced by an automatic split that can be edited.
  This is like compound box colliders.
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

- Each of a box's six faces stores the **indirect** irradiance arriving at it: one value per face
  at first, later a small grid of texels sized by the face's area (with a cap for huge faces). One
  value per face is an "ambient cube" per box, as Half-Life 2 used per object, but it moves with the
  object and can vary across a face.
- **Updating a face:** shoot rays from points on the face over its hemisphere. A ray that hits
  another box reads that face's outgoing light; a ray that misses reads the sky. Results are blended
  into the face's history.
- **Outgoing light at a hit** = albedo × (direct light computed fresh at the hit with a shadow ray
  against the boxes + the hit face's cached indirect) + emission. Only indirect light is cached, so
  the direct term never lags (rules 1 and 2), and multiple bounces arrive over time.
- **Leak control comes from the faces.** A wall's sunlit outer face and dark inner face are separate
  values, so light can't interpolate through the wall. Thin boxes are inflated to a minimum
  thickness so rays can't slip through, and ray origins are offset along the face normal.
- **Dirty tracking:** a moved box or a changed light re-queues only the faces whose rays touched it.
  A settled scene stops updating.
- **Probes only for empty space.** Things with no box (particles, fog) read a coarse probe grid that
  is updated from the same rays. It is not the main cache.

### Cheap extras

- Closed-form ambient occlusion and soft shadows from boxes, for contact shading.
- Sky light and sky occlusion come for free: face rays that miss every box read the sky.
- Emissive boxes light their surroundings like coarse area lights, but only for steady glow: the
  light is low detail and lags with the cache (see rule 2).

### Reading it in URP Lit

A mesh pixel reads the faces of its own box: it picks the face (or blends the faces) that best match
its normal and samples it at the pixel's position projected onto that face. The weakness is the same
as for tracing: a mesh that fits its box badly gets wrong light, which is what splitting into several
boxes is for.

One HLSL function, for example `SampleSimpleGi(boxIndex, positionWS, normalWS)`, does this lookup.
The pixel's box index reaches the shader per renderer (a property block or the per-object data). It
has two possible consumers:

1. **URP's `_SCREEN_SPACE_IRRADIANCE` hook.** URP's Lit family has a keyword that makes it take its
   baked GI from a screen-sized texture `_ScreenSpaceIrradiance`, read at the pixel's coordinates,
   then multiply by albedo and occlusion as usual. A renderer feature would run a compute pass
   after the depth-and-normals prepass, evaluate the cache per pixel, write the texture, set it as
   a global and enable the keyword. URP Lit stays unchanged. **(unverified)** that it works
   without Unity's Surface Cache feature enabled. URP's shader stripper removes this keyword from
   builds unless Surface Cache is enabled, so a player build needs a workaround.
2. **A thin fork of URP Lit** that changes only the one line calling `SAMPLE_GI`, so the fragment
   shader reads its box's faces directly: no prepass and no screen texture. Keep
   the diff to that one line so it can be re-applied on a URP upgrade. Shader Graph doesn't offer a
   GI override.

Start with 1 to prove the system on PC. Move Quest to 2 if the extra prepass and full-screen
texture are too costly there. For a renderer made of several boxes, the screen-space path can
find the right box from the pixel's position; the fork needs the box index per pixel, which is an
open question below.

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

Milestone 1 is built: the scene as boxes, the compute tracer, the face cache and a debug view. URP
Lit does not read the cache yet; that is milestone 2.

- `SimpleGiSystem`, one per scene, turns every mesh renderer on its layers into one box fitted to the
  mesh bounds. It uploads only boxes that moved and stops updating once nothing has changed for
  `ConvergedPasses` full passes. `FaceCache` holds the GPU side, so tests drive it with boxes
  placed by hand.
- Light is in Unity's units: the value Lit multiplies by albedo. Tests check it against answers
  worked out on paper: under a uniform sky of 1, every face of a lone box reads 1; over a floor of
  albedo 0.5, a box reads 1 on top, 0.5 underneath and 0.75 on its sides; a sunlit floor's cached
  light stays 0 (rule 2).
- Rule 5 is `HistoryAfterChange`: a moved box's faces keep at most that many updates of history
  (default 4). Resetting them to zero made a box that moves every frame show only its latest
  64 rays.
- Albedo is the material's base colour; textures are not read yet.
- The sky is Unity's ambient probe, which is stored convolved for diffuse light, so face rays see a
  blurred sky.
- New objects are found only by `Rebuild()`; moved, scaled and switched objects are noticed
  automatically.
- Only the sun bounces so far: point and spot lights add nothing at ray hits yet, and emission is
  not read.
- Each face holds one value; texels per face come later.

Measured on the dev PC's AMD Radeon integrated GPU (Direct3D 12), one update of every face at 64
rays each (`FaceCachePerformanceTests`, explicit):

| Boxes | Faces | ms per full update |
|---|---|---|
| 64 | 384 | 0.38 |
| 256 | 1,536 | 3.6 |
| 1,024 | 6,144 | 27 |

The 6-box demo costs about 0.03 ms of GPU per frame with every face updating every frame (Profiler
capture in Play Mode: trace 0.015 ms, shorten 0.012 ms, apply 0.003 ms). Every ray tests every box,
so the cost grows faster than the box count: the grid over boxes is next for larger scenes, and
`FacesPerFrame` caps the cost per frame meanwhile. Not measured on Quest yet.

## Open questions

- Does the `_SCREEN_SPACE_IRRADIANCE` hook work with a custom feature, in the editor and in builds?
- Cost on Quest 3 of the prepass plus the irradiance pass, and of the face update, measured over a
  10-minute run for heat. Tools: OVR Metrics, Perfetto.
- Whether Meta's Vulkan driver exposes ray queries on Quest 3. Not confirmed. Adreno hardware ray
  tracing is documented for the Snapdragon 8 Gen 2 family, which the XR2 Gen 2 is related to, but
  this is not confirmed for the headset.
- Whether eye tracking is present on Meta's next headset. Quest 3 has none.
- How skinned characters should be proxied (capsules or a box per body part).
- How a pixel finds its box when one renderer has several boxes (a split room): search the
  renderer's boxes by position, or bake a box index into the mesh (vertex colour or UV channel).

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
