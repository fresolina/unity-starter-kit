# Texel Linked Realtime GI: what is left

The package works, in Playground 2 too, and its [design](../texel-linked-realtime-gi/design.md) says how. Below is what was left when its implementation plan was done and
removed (2026-12-19; the plan is in Git's history as `Docs/WIP/texel-linked-realtime-gi.md`). Nothing here has to be done for the package to be used. The numbers in brackets are that plan's steps, which the performance log also names.

**Before each item,** check that it is still valid, against the code, the design and what has been measured, and that it cannot be improved; correct it here first, then build it. Commit each on its own, Procedural
Materials and the demo in commits of their own. Record measured results in the [performance log](../texel-linked-realtime-gi/performance.md), and update the design as items land. "The clone" is the package's Rooms sample.

## Fewer GI systems

In this order. The user plans to remove two of them.

- [ ] **Precomputed Radiosity can be removed** (compared 2026-12-19; the user's plan is to remove two GI systems). All it has that this package lacks is the 24
  `<Name> Lit Radiosity.shader` of Procedural Materials, the per pixel surfaces (step 12), which can wait: they stay in Git as a template, as both packages
  read their light almost alike. It also moves a light without drawing the scene from it, at most 8 lights, which has not been measured against this package. Remove with
  it: those shaders and the Radiosity switch of Procedural Surface, the GI Selector's choice and Playground 2's Radiosity Volume and bake, its sample, demo scene entries,
  docs and release-please entries. First copy from its design what this one only refers to.
- [ ] **Traced Surface GI can be removed after it** (compared 2026-12-19), once these are done, in this order:
  - [ ] **Only when this package is certain to be faster** (the user's condition, 2026-12-19). Not shown yet: 13 ms of compute a frame for Traced Surface GI, later about 8, was Playground on
    Quest 3, and 0.44 ms with the flashlight moving for this package the smaller Rooms. Measure both on the same scene, in one session at one GPU clock, on Quest 3 and a PC: the update with nothing
    changing, a lamp flickering, the flashlight moving, the sun moving and a door swinging, and the light's cost per pixel. Faster in every case, by more than the drift, or it stays.
  - [ ] **Auto exposure moved out:** `TracedGiAutoExposure.cs` has nothing to do with the tracing, and Playground 2 uses it whichever GI is chosen. To a package that stays,
    which one is to be decided; keep the script's GUID, or the scene loses it.
  - [ ] **Reflection probes captured by this package:** Playground 2's three are of type Custom without a cubemap, which Traced Surface GI fills in Play mode
    (`TracedGiReflectionCaptures.cs`; its design, Captured probes) and nothing found here does. Check first what they reflect with this GI chosen, then copy it.
  - [ ] **The old Playground scene removed** (below), the last scene lit by it but for its own samples.
  - Not needed for it: its room finder (Baked GI has one too; here rooms and openings are placed by hand), light saved solved, its per pixel surfaces (step 12). Its
    traced light is exact where this package's links are 14 % off, so a reference to compare with goes too.
- [ ] **Playground 2 becomes Playground** (the user's plan, 2026-12-19): the old `Assets/Playground` is removed, then `Assets/Playground2` renamed, with `git mv` and its `.meta` files, so that
  GUIDs stay. Its name is also in the Demo Catalog, the build profiles' scene lists, the baked files' folder, `AGENTS.md`, the docs and the scripts. Logs keep the old name, with a line saying so.
- [ ] **The other GI solutions** need new bakes in Playground 2 after the cut. Wait until it is settled which of them stay: the user plans to remove two.

## Faults in the light

Noted and not mended. Judge each one live, with the game's auto exposure, before mending it.

- [ ] **A ball in Playground 2's north room is black** on Quest 3, with Baked GI too. Probably its reflection probe, which nothing fills with this GI chosen (Reflection probes captured by this package, above).
- [ ] **A bright patch** on a log of the cabin's east wall, beside the bookshelf. Cause not looked for.
- [ ] **Dark gaps between the cabin's logs,** and a black side on its bed, where Baked GI has light. Cause not looked for.
- [ ] **Check Geometry misses faces of one room too close in UV1:** the wall above the house's window had two bright patches and no warning, as the light came from the
  window's own sunlit head, which counts as the same room. Cutting the wall ended them in Playground 2, as it lays UV1 out anew with more space.
- [ ] **Outdoor faces narrower than a texel show black** at the exterior's 1 m: a texel none of whose four sample points is free is dropped, and the nearest is too
  far to copy. Cut pieces are spared it; any other outdoor mesh with narrow faces is not.
- [ ] **The light texture's border copies across a wall** at a surface's outer corner: `MapPixels` takes the diagonal texel before the one straight beside it.
  One texel on each end of a wall that stands at the edge of the surface's rect.

## Cheaper on Quest 3 (13b)

- [ ] **The update is 0.87 ms there,** against 0.6: the gather 0.35, the objects without texels 0.17, adding up the lights 0.12, the probes 0.10. To try: every other frame while only candles flicker.
- [ ] **The update runs once for every context that renders, not once a frame** (`TexelLinkedGiVolume.OnBeginContextRendering`, whose comment says otherwise): auto exposure's metering camera,
  every 8 frames and the 3 its readback takes, makes it 12 times in 11 frames in Playground 2. Run it once a frame.
- [ ] **The light hardly ever settles:** 4,234 bounces in 4,301 frames of Play mode with the doors shut. Probably the candles, which flicker every frame, and the sky.
  Every room then gathers at full cost, also those the flicker does not reach. Not measured.
- [ ] **Probes** (step 10) add 0.075 ms to a bounce on a PC with 112 objects and 222 sites, as much as 68 % of one that has none. On Quest 3 they add 0.13 ms there and 0.28 ms in
  Playground 2, a third of its update. To try: only the rooms that hold an object, or every other bounce.
- [ ] **The cabin's candle still costs its door 0.6 ms an update** on Quest 3, 0.48 of it drawing, and 4 to 5 FPS: 71 to 72 inside, 76 with its Indirect Multiplier at 0. Neither passes, geometry nor pixels explain it. If it matters: draw a lamp every other frame while
  a door swings, which halves it whatever the cause; or find the cause with the headset's profiler.
- [ ] **What else misses so far** (performance log, 2026-12-18): the frame misses 72 Hz, by the pixels and not the
  update. Reading the light takes 2.3 ms: contact occlusion 0.9 to 1.2 ms, the light 0.9 to 1.0 ms, Reflections Follow Light 0.3 to
  0.5 ms. Not optimized yet. The Quest build drops the Low soft shadow variants the Mobile
  quality asks for, so its shadows are hard; kept for now, to be fixed
  later ([rendering plan](rendering-performance.md), R4e).
- [ ] **On the CPU,** the rooms in view are found every frame, also while nothing changes and nothing reads them: more than half of the volume's
  0.07 ms then, on a PC (step 13).
- [ ] **Baked GI's pixels cost 2.5 to 3 ms more than this package's,** its shadow masks and fill only about 1 ms of it. Not looked into; worth it if Baked GI stays.
- [ ] **URP's GTAO,** for comparison only, not part of the package: the clone on Quest 3 and the laptop with URP's Screen
  Space Ambient Occlusion in GTAO mode on and off, with and without the baked contact occlusion. Record its GPU time, and
  whether its temporal filter ghosts as the head moves.
- [ ] **Player checks** on Quest 3 and WebGPU, as step 13's on Windows.
- [ ] **Edge pixels without `centroid` on the web and the desktop** (asked by the user, 2026-12-19; for later). Both keep `centroid` now. The web first: WebGPU's `sample_mask` gives the same coverage and its four samples lie at
  the same places, but whether Unity translates `SV_Coverage` to it is not known; then the same picture, and the frame time in the Quest's browser and on a phone. Direct3D 12 needs shader target 5.0, and a PC
  probably pays little for `centroid`: measure, and change it only for a gain. Baked GI alike, and Procedural Materials' solid pass with it.

## Per pixel procedural surfaces (12)

In Procedural Materials commits. Not needed if Unity's lightmap slot, below, works out.

- [ ] **Siblings:** `<Name> Lit Texel Linked GI.shader` for every per pixel type, `Cached Lit Texel Linked GI.shader`, and
  `Surface Template{, Height, Maps} Texel Linked GI.mat`. `ProceduralSurface`'s Baked GI and Radiosity ticks become one choice
  (Traced GI, Baked GI, Radiosity, Texel Linked GI), with old scenes migrated; `ProceduralTextureCache` keyed by it;
  `packages/procedural-materials/AGENTS.md` and `Docs/procedural-materials/design.md` updated.
- [ ] **Tests:** `ThePerPixelShadersCompile` with the new siblings; a test that each sibling differs from its Baked GI one in
  the package only, as `TheBakedGiSiblingDiffersOnlyInThePackage`; `AnOldSurfaceKeepsItsGiChoice`.

## Unity's lightmap slot (19)

Traced Surface GI tried this on its Rooms sample in the Editor (its design: Standard URP instead of the Lit copy), and the light matched its Lit copy pixel for pixel; what is left is Vulkan, Quest and
builds. The Procedural Materials part is in Procedural Materials commits.

- [ ] **Output:** the light texture as RGBA half (a `Texture2D` cannot be R11G11B10), shared with Unity through
  `Texture2D.CreateExternalTexture`, with no copy, and registered in `LightmapSettings.lightmaps`; each receiver's
  `lightmapIndex` assigned, and its `lightmapScaleOffset` set to (1, 1, 0, 0) since its UV1 holds atlas coordinates, in
  `OnEnable`, as an index set in code is not saved with the scene; probe readers through `LightProbeUsage.CustomProvided`.
  Android's lightmap encoding set to High, or compose divided by the Low encoding's decode factor (about 4.59); Lightmap
  Modes set to Custom, keeping Baked Non-Directional, so that builds keep the light map variant. If sharing fails on a
  platform, copy with `Graphics.CopyTexture` on frames the light changed (the same image in Traced Surface GI's test).
- [ ] **Check,** on the clone: URP Lit and a Shader Graph Lit material read the same light as `Texel Linked GI/Lit` within 1 % (contact
  occlusion and Reflections Follow Light off in both); after scene loads, Play mode and a domain reload; in player builds on
  Windows, Quest 3 (Vulkan) and WebGPU, with the shared texture following the light as it changes; statically batched
  receivers reading the right texels. Stock shaders read no contact occlusion and no reflection scale: compare them with
  URP's GTAO on where it is affordable (step 13b).
- [ ] **Procedural Materials:** `#pragma multi_compile _ LIGHTMAP_ON` in the forward pass of every `<Name> Lit.shader` and
  `Cached Lit.shader`, through the lightmap path its setup already has for the Baked GI and Radiosity siblings. Tests:
  `ThePerPixelShadersCompile` with the new variant; a surface reads a lightmap texel's value. Measure with
  `scripts/compare-cost.sh`: build size, shader compile time, and the cost per pixel against the variant without.
- [ ] **Keep** if the light matches on all three platforms, nothing resets, and Procedural Materials' per pixel cost does not
  rise beyond the drift. Then the Texel Linked GI siblings of step 12 are not needed; record the decision in the design.
  Procedural Materials' surfaces would also read Unity's own baked lightmaps.

## Bake Changes (17)

- [ ] Room sections baked again when their hash changes, the cache keyed by the package's own source files too and a clean
  bake when they cannot be read (Baked GI's solver fingerprint, pull request 64); Preview Changes lists what would be traced.
  **Tests:** a change in one room bakes that room and the rooms linking into it, and nothing else; the result equals a full
  bake byte for byte; `AChangedBakerBakesClean`.

## Moving objects (10, 20)

- [ ] **Other shaders** (an animal's own) through `LightProbeUsage.CustomProvided`, read back, the L1 band scaled to stay non-negative. Nothing in the demo needs it yet:
  until then they keep URP's ambient probe.
- [ ] **Blockers** (optional): renderers on a chosen rendering layer drawn into the direct light's targets.
- [ ] `Runtime/TexelLinkedGiOccluder.cs`: a capsule or up to four spheres on a moving object. Each frame the volume puts the
  occluders nearest the camera (at most 16) in a buffer, and sets a bit in the user value of the renderers within their
  reach; the Lit copy darkens those renderers' indirect light by (r / d)² · cos φ per sphere, a capsule counting as a sphere
  at its segment's nearest point, out to three radii.
- [ ] **Tests:** `ASphereAboveAFloorDarkensItAsItsShare` (within 5 % of (r / d)² · cos φ on a plane);
  `NothingBeyondThreeRadiiIsDarkened`; `RenderersOutOfReachSkipTheOccluders` (their bit clear); `AnOccluderMovingAwayClearsItsBits`.
- [ ] **Keep** if the clone's balls, and an animal added to it, read as standing on its floor, and four of them in view add
  under 0.2 ms to a frame on Quest 3 (measured as in step 13b).

## Larger scenes (14b, 15, 18)

Barringer's optimizations that are left, for when a scene needs more texels. Each is measured with `scripts/TexelLinkedGiCost.cs` and kept only if it pays.

- [ ] **Scaling scene:** copies of the Rooms sample side by side, baked at 1, 2, 4 and 8 copies (about 9,500 texels each),
  and the link budget at 16, 32 and 64; GPU time against texels and against link slots read, at one GPU clock. **Result:** how many
  texels and links fit in 0.6 ms.
- [ ] **Link format:** try, each measured against the one before in the same session: a link in one word (node in 20 bits,
  weight in 12) with the paths in a short list of their own, as few links cross openings; weights as halves; the openness
  multiply skipped for links with no path (a flag bit) against reading it for all; links sorted by node within a block for
  the cache. **Keep** what saves more than the drift.
- [ ] **One list of nodes a group,** from step 14: the 2 × 2 texels under a first level node held to the budget together, so that they link to the
  same nodes through the same openings, each with a weight of its own. Today four texels have 244.5 links to 90.0 different nodes; with 64 for the group, a link
  for four texels takes 12 bytes in place of 32, and its node's light is read once. Nothing is carried from texel to texel, so no seams; the
  coarser choice may cost error, 14.2 % now (`TexelLinkedGiLinkError`). **Keep** if the gather on Quest 3 falls by more than the drift and
  the error stays under 16 %.
- [ ] The second UV stream of **Projected** renderers, into their room's receivers; proxies never drawn. Measure the texels
  saved on the clone's table, cabinet and door and window trims, and compare the light on them. **Keep** if texels fall by a quarter with no visible change.
- [ ] Rooms beyond the camera room's input set gather at coarse levels only. **Keep** if the clone's exterior and farthest
  rooms update for less with no visible change.
