# Simple GI: design notes

Status: design only, nothing built yet. Items marked **(unverified)** were read from docs, forum posts
or package source and have not been tested here.

## Goal

Dynamic global illumination for URP that looks good on PC and still runs on Meta Quest 3, where
the only difference between the two is a quality setting: lower probe density, fewer rays per
frame, longer history, shorter range, lower render scale. The same scenes, assets and materials on
every tier, with no baked lightmaps, probes or shadow textures.

## Rules

1. **Direct light is never temporal.** The sun, spot lights and flashlights are shaded in the
   forward pass with this frame's shadow maps (URP's own). Only indirect light may lag. About
   5 seconds of lag on indirect light is fine, any lag on direct light is not.
2. **The GI cache holds indirect light only.** Never store the direct term in it.
3. **Nothing is baked.** The scene description is built at load from the meshes, and work stops
   when nothing has changed (converge, then idle).
4. **One quality meter.** Every cost is a parameter of the quality tier, not a different code path
   or different assets.
5. **Fast to change on the low tier.** If a large change arrives (a light moves), shorten the
   history for the affected region, so stale bounce light doesn't sit next to fresh direct light.

## Approach

### Scene description: boxes

- One oriented box per mesh by default, generated from the mesh bounds. Hollow things (rooms,
  buildings with interiors) need several boxes, produced by an automatic split that can be edited.
  This is like compound box colliders.
- A GPU buffer of boxes: centre, rotation, half-size, albedo, emission. Only boxes near the camera
  are active. A moving object updates one entry.
- Ray vs box is a few instructions, needs no hardware ray tracing, and runs in plain compute.
- Weak spots: terrain (needs its own height-field path), vegetation, curved or organic shapes.
  An object where the box is too crude can use a convex hull or its lowest LOD in the same list.

### Light cache

- A camera-centred probe grid, each probe tracing a budget of rays per frame against the boxes and
  storing spherical harmonics. Large static things use a coarse grid.
- Optional per-object volumes in the object's local box space (for example 4×4×4 samples), so a
  moving prop keeps its lighting.
- A ray hit gets albedo times the cache's own previous irradiance at that point (so multiple
  bounces arrive over time) plus a direct-light visibility ray against the boxes.
- Leak control is analytic: reject samples inside a solid box, inflate thin boxes to a minimum
  thickness, offset samples along the face normal.
- Dirty tracking: a moved box or a changed light re-queues only the samples whose rays touched it.

### Cheap extras

- Closed-form ambient occlusion and soft shadows from boxes, for contact shading.
- Sky occlusion from a few upward rays per probe.
- Emissive boxes as area lights.

### Reading it in URP Lit

One HLSL function, for example `SampleSimpleGi(positionWS, normalWS)`, reads the cache. It has two
possible consumers:

1. **URP's `_SCREEN_SPACE_IRRADIANCE` hook.** URP's Lit family has a keyword that makes it take its
   baked GI from a screen-sized texture `_ScreenSpaceIrradiance`, read at the pixel's coordinates,
   then multiply by albedo and occlusion as usual. A renderer feature would run a compute pass
   after the depth-and-normals prepass, evaluate the cache per pixel, write the texture, set it as
   a global and enable the keyword. URP Lit stays unchanged. **(unverified)** that it works
   without Unity's Surface Cache feature enabled. URP's shader stripper removes this keyword from
   builds unless Surface Cache is enabled, so a player build needs a workaround.
2. **A thin fork of URP Lit** that changes only the one line calling `SAMPLE_GI`, so the fragment
   shader reads the cache directly with one 3D texture tap: no prepass and no screen texture. Keep
   the diff to that one line so it can be re-applied on a URP upgrade. Shader Graph doesn't offer a
   GI override.

Start with 1 to prove the system on PC. Move Quest to 2 if the extra prepass and full-screen
texture are too costly there. A per-object spherical harmonics fallback through a
`MaterialPropertyBlock` suits small props and characters, but one value per object is wrong for large
meshes.

### Scalability knobs

Probe spacing, rays per probe per frame, active range, update rate, spherical harmonic order,
bounce count, history length, render scale of the irradiance pass, foveation level where the headset
has eye tracking.

### Upgrade path

On hardware with exposed ray tracing the same box list can become procedural primitives or 12
triangles per box. The cache and sampling stay the same.

## Open questions

- Does the `_SCREEN_SPACE_IRRADIANCE` hook work with a custom feature, in the editor and in builds?
- Cost on Quest 3 of the prepass plus the irradiance pass, and of the probe update, measured over a
  10-minute run for heat. Tools: OVR Metrics, Perfetto.
- Whether Meta's Vulkan driver exposes ray queries on Quest 3. Not confirmed. Adreno hardware ray
  tracing is documented for the Snapdragon 8 Gen 2 family, which the XR2 Gen 2 is related to, but
  this is not confirmed for the headset.
- Whether eye tracking is present on Meta's next headset. Quest 3 has none.
- How skinned characters should be proxied (capsules or a box per body part).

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
