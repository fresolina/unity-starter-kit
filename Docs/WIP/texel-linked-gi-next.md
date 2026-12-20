# Texel Linked Realtime GI: what is left

The package works, in Playground too, and its [design](../texel-linked-realtime-gi/design.md) says how. Below is what was left when its implementation plan was done and
removed (2026-12-19; the plan is in Git's history as `Docs/WIP/texel-linked-realtime-gi.md`). Nothing here has to be done for the package to be used. The numbers in brackets are that plan's steps, which the performance log also names.

**Before each item,** check that it is still valid, against the code, the design and what has been measured, and that it cannot be improved; correct it here first, then build it. Commit each on its own, Procedural
Materials and the demo in commits of their own. Record measured results in the [performance log](../texel-linked-realtime-gi/performance.md), and update the design as items land. "The clone" is the package's Rooms sample.

## Fewer GI systems

Done: two are left, this package and Baked GI.

- [x] **Precomputed Radiosity removed** (2026-12-19), with its 24 shaders in Procedural Materials. They are a template for the per pixel surfaces below, as both packages read their light almost alike: in Git's history,
  last in commit d79c7fa.
- [x] **Traced Surface GI removed** (2026-12-19), after these. The package, its samples, its design with its measurements, and the shadow leak sweep are in Git's history, last in commit d79c7fa. With it went the per pixel
  SubShaders that read its light in Procedural Materials; Baked GI's siblings stay.
  - [x] **This package is faster** (2026-12-19), the user's condition: on Quest 3 in every case, 75 to 90 FPS where Traced Surface GI has 33 to 89 (performance log, 15:09). On a PC not measured cleanly; the user decided that it is enough.
  - [x] **Auto exposure moved out** (2026-12-19), to Dynamic Sky as `SkyAutoExposure`, with its GUID. It no longer pauses in Traced Surface GI's Light view, as no package may refer to another.
  - [x] **Reflection probes captured by this package** (2026-12-19; the design, Reflection probes). Playground's three were empty with this GI chosen. Unlike Traced Surface GI's, a capture follows
    its own room's mean light, not a list of causes. In Playground its fast day calls for one every 5 s in all, at a sun step of 5 degrees; it is 15 now. What a capture costs on Quest 3: performance log, 2026-12-20.
  - [x] **The old Playground scene removed** (2026-12-19), the last scene lit by it but for its own samples.
  - Not needed for it: its room finder (Baked GI has one too; here rooms and openings are placed by hand), light saved solved, its per pixel surfaces (step 12). Its
    traced light is exact where this package's links are 14 % off, so a reference to compare with goes too.
- [x] **Playground 2 became Playground** (2026-12-19), with its GUIDs, and the first scene in the Demo Catalog again. Logs keep the old name.
- [x] **Baked GI baked again in Playground** (2026-12-19), after the cut.
- [x] **Simple GI removed** (2026-12-19), with the Sponza scene and its visual checks: far over the frame budget on Quest 3, and nothing used it. The only one that needed no bake, and the only one whose moving objects blocked
  and bounced light. In Git's history, last in commit d79c7fa.
- [x] **Comparison pictures for this package** (2026-12-20): `scripts/TexelLinkedGiShots.cs`, nine views of Playground by day with the doors shut and open, and by night, in about a minute. Each as a player sees it, in the
  game's exposure, and as light in nits, which is what it compares, as the exposure hides a change. Two sets of one commit differ by 0.3 % at most; without the limit on reflections, the window wall differs by 6 %.

## Faults in the light

Noted and not mended. Judge each one live, with the game's auto exposure, before mending it.

- [x] **A ball in Playground's north room was black** (mended 2026-12-19): its reflection probe was empty. With Baked GI it still is, as that package captures none.
- [ ] **Faces too close together in the light map** (looked into 2026-12-20). What it shows as in Playground by day: bright streaks and patches on the cabin's logs, a white wedge above the cellar's shut door, the bed's black side and the
  bookshelf's black frame, and dark gaps between the logs. A renderer's charts may lie closer in UV1 than a texel, a fourteenth to a seventh of one in `CabinBuilder`'s meshes and a third between a thin wall's two faces in Unity's cube, and the bake keeps
  renderers apart, not charts. Four faults follow, each shown by changing it alone:
  1. **A texel holds several faces** and has the mean of their place and light (`Rasterise`): the streaks. The moss wall behind the east logs gets 99 % of its light from one texel of `Outside Timber`, which fills 43 % of its view and holds both the
     trim beside that wall and trim on the sunlit south side. 2,040 of 19,709 texels hold faces more than 0.5 m apart.
  2. **Sunlight on a pixel that only copies a texel goes to that texel,** wherever it is (`MapPixels`, then `CSInject` through `_PixelTexels`): the patches. With that light dropped the logs read 11 nits in place of 160, and the streaks and the wedge stay.
  3. **The bilinear read blends in the chart beside:** the wedge, which is the outer face of its own wall, and the patch on the north wall, whose light belongs to a log of the east wall 3 m away.
  4. **A face whose texels are all buried shows black,** or a stranger's light: the moss wall seen through the seams between the logs, which cover it.

  Not the cause, each tested: the sun's shadow maps, gaps in the walls, sunlight that comes in by the window, a lamp, the reflections, UV1 as a channel, and a bake out of date (baked again unchanged, the pictures are the same within 0.3 %).

  **Tried** on copies of the scene, with the geometry, lights and code as they are: each chart on whole texels of its own, two texels from the next. Streaks, patches, wedge and the black furniture are gone. Without the space between, the wedge is worse
  than now. It takes 21,439 texels, 9 % more, and no time that can be measured on a PC (performance log, 2026-12-20 14:59). Faces without a texel then show black, twice as many black pixels in the cabin as now, unless their pixels copy the nearest
  texel in the world: then a third fewer. The pictures are in `VisualChecks/Texel Linked GI/target-islands`, which is not in Git.

  **The fix** belongs in the bake, so that no mesh has to change: Unity's cube cannot, and better margins in the others would have to follow every change of texel size. Traced Surface GI had it (its design at d79c7fa, Atlas), and so has Baked GI, whose
  `BakedGiBuilder` has the parts to take over: `FindCharts`, `SizeChart`, `PackAtlas`, `Padding` and `SeamFinder`. Unity's Enlighten repacked each renderer's charts for the same reason.
  - [ ] **Layout:** in `TexelLinkedGiBaker`, once the scene is read, each receiver's charts get whole texels of their own in its rect, two texels apart, each sized along U and along V by what it measures in the world, so that a stretched cube has square
    texels. A chart is what shares a vertex, or a place and a UV1. Everything after reads `Receiver.Uv1`, so it is replaced there. One UV a vertex goes into the baked data (version 12); no vertex is added.
  - [ ] **Nothing crosses a chart:** `MapPixels`, `Padding` and the hits' search (`HitTexel` and the GPU's) stay within one, by straight distance and not by steps, which mends the border below too. Direct light goes only to a texel of the chart it lands on.
  - [ ] **A chart without a texel** copies, a pixel at a time, the nearest texel in the world that faces much the same way, in the room the pixel looks into, and passes it no direct light. This should also mend the narrow outdoor faces below.
  - [ ] **Seams:** where two charts run on in one plane, the gutter copies the other's texel (`SeamFinder`), or the light shows a hard edge there.
  - [ ] **On the renderers** as a stream of UV1 (`additionalVertexStreams`; tried in Playground, the same pictures, 64 KB), in the Editor only while rendering, as Baked GI does, so that no scene is saved with it. Static batching drops it: warn. **First measure
    what a stream costs on Quest 3,** which nobody has. If it costs anything, a build writes the layout into copies of the meshes, as Baked GI's does for cut ones.
  - [ ] **Tests:** `TwoFacesCloseInUv1ShareNoTexel`; `LightOnAFaceWithoutATexelGoesToNoOther`; `AFaceWithoutATexelShowsTheNearestInTheWorld`; `LightRunsOnAcrossASeam`; `AStretchedCubeHasSquareTexels`; `TheStreamsAreGoneWithTheVolume`.
  - [ ] **Check:** Playground and the Rooms sample baked again; `scripts/TexelLinkedGiShots.cs` before and after, with a look for hard edges at seams; the update and the pixels on Quest 3, inside with the cabin's door swinging, where there is least to spare
    (0.05 to 0.08 ms more for the update expected). Then remove Check Geometry's warning of charts too close (`FromCharts`) and the cut tool's search for a margin (`LayOut`).
- [ ] **The sun's view is coarse for thin trim:** 256 pixels over 40 m, 16 cm each, so a 9 cm board gets a whole pixel's light or none. At 13:00, 65 of 4,061 sunlit texels have more light than full sun, up to 1.9 times, and at other hours up to 7 times
  (2026-12-20). Some of it may be fault 2 above: look again once that is mended.
- [ ] **Every room of Playground counts as changed since its bake,** and only the mean colours of Dark Varnished Wood, Cellar Earth and Field Stone differ, by up to 0.001. Cause not looked for.
- [ ] **Outdoor faces narrower than a texel show black** at the exterior's 1 m: a texel none of whose four sample points is free is dropped, and the nearest is too
  far to copy. Cut pieces are spared it; any other outdoor mesh with narrow faces is not.
- [ ] **The light texture's border copies across a wall** at a surface's outer corner: `MapPixels` takes the diagonal texel before the one straight beside it.
  One texel on each end of a wall that stands at the edge of the surface's rect.

- [x] **Playground's reflection probes were never rendered on Quest 3** (mended 2026-12-20): the Mobile quality level had Realtime Reflection Probes off, without which Unity renders none.

## Cheaper on Quest 3 (13b)

- [ ] **The update is 0.87 ms there,** against 0.6: the gather 0.35, the objects without texels 0.17, adding up the lights 0.12, the probes 0.10. To try: every other frame while only candles flicker.
- [ ] **The update runs once for every context that renders, not once a frame** (`TexelLinkedGiVolume.OnBeginContextRendering`, whose comment says otherwise): auto exposure's metering camera,
  every 8 frames and the 3 its readback takes, makes it 12 times in 11 frames in Playground. Run it once a frame.
- [ ] **The light hardly ever settles:** 4,234 bounces in 4,301 frames of Play mode with the doors shut. Probably the candles, which flicker every frame, and the sky.
  Every room then gathers at full cost, also those the flicker does not reach. Not measured.
- [ ] **Probes** (step 10) add 0.075 ms to a bounce on a PC with 112 objects and 222 sites, as much as 68 % of one that has none. On Quest 3 they add 0.13 ms there and 0.28 ms in
  Playground, a third of its update. To try: only the rooms that hold an object, or every other bounce.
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
  `Surface Template{, Height, Maps} Texel Linked GI.mat`. `ProceduralSurface`'s Baked GI tick becomes a choice
  (none, Baked GI, Texel Linked GI), with old scenes migrated; `ProceduralTextureCache` keyed by it;
  `packages/procedural-materials/AGENTS.md` and `Docs/procedural-materials/design.md` updated.
- [ ] **Tests:** `ThePerPixelShadersCompile` with the new siblings; a test that each sibling differs from its Baked GI one in
  the package only, as `TheBakedGiSiblingDiffersOnlyInThePackage`; `AnOldSurfaceKeepsItsGiChoice`.

## Unity's lightmap slot (19)

Traced Surface GI tried this on its Rooms sample in the Editor (its design: Standard URP instead of the Lit copy), and the light matched its Lit copy pixel for pixel; what is left is Vulkan, Quest and
builds. The Procedural Materials part is in Procedural Materials commits.

- [ ] **Output:** the light texture as RGBA half (a `Texture2D` cannot be R11G11B10), shared with Unity through
  `Texture2D.CreateExternalTexture`, with no copy, and registered in `LightmapSettings.lightmaps`; each receiver's
  `lightmapIndex` assigned, and its `lightmapScaleOffset` set to its rect, which the shader now applies to UV1 itself, in
  `OnEnable`, as an index set in code is not saved with the scene; probe readers through `LightProbeUsage.CustomProvided`.
  Android's lightmap encoding set to High, or compose divided by the Low encoding's decode factor (about 4.59); Lightmap
  Modes set to Custom, keeping Baked Non-Directional, so that builds keep the light map variant. If sharing fails on a
  platform, copy with `Graphics.CopyTexture` on frames the light changed (the same image in Traced Surface GI's test).
  UV1 stays the channel for this: stock URP and Shader Graph read a light map only there. UV2 is Enlighten's, which Unity 6.7 calls obsolete and whose texture a script cannot supply. Where a scene has Unity's own light maps
  too, the package's shader reads their shadow mask at the wrong place, and Subtractive mode takes the main light out of this light (read in the code, not tried).
- [ ] **Check,** on the clone: URP Lit and a Shader Graph Lit material read the same light as `Texel Linked GI/Lit` within 1 % (contact
  occlusion and Reflections Follow Light off in both); after scene loads, Play mode and a domain reload; in player builds on
  Windows, Quest 3 (Vulkan) and WebGPU, with the shared texture following the light as it changes; statically batched
  receivers reading the right texels. Stock shaders read no contact occlusion and no reflection scale: compare them with
  URP's GTAO on where it is affordable (step 13b).
- [ ] **Procedural Materials:** `#pragma multi_compile _ LIGHTMAP_ON` in the forward pass of every `<Name> Lit.shader` and
  `Cached Lit.shader`, through the lightmap path its setup already has for the Baked GI siblings. Tests:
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
