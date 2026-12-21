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
- [x] **Faces too close together in the light map** (mended 2026-12-20; the design, Texels). Bright streaks and patches on the cabin's logs, a white wedge above the cellar's shut door, black sides on the bed and the bookshelf,
  and dark gaps between the logs came from charts closer in UV1 than a texel. The bake now lays them out itself. In the pictures by day a third as many pixels of the cabin are near black.
  - [x] **Measured on Quest 3** (2026-12-20): the update takes 0.02 to 0.03 ms more, and the vertex streams nothing that shows, so builds need no copies of the meshes.
- [x] **The sun's view was coarse for thin trim** (mended 2026-12-20; the design, Direct light): the exterior's 1 m texels counted in the mean it takes its size from, so Playground got 256 pixels of 16 cm where its rooms call for 512. The sun's light
  per texel is now 0.5 to 2.5 % off a view of 2,048 pixels, from 1.6 to 17 %. A sun step takes 0.08 ms more on a PC (performance log). In the pictures it hardly shows: 2.3 % at most in one view.
  - [x] **Measured on Quest 3** (2026-12-20): a sun step takes 0.30 ms more, 0.26 of it adding its pixels to the texels, and as played, with two steps in 360 frames, the frame rate is what it was.
- [x] **Every room of Playground counted as changed since its bake** while the Editor was on another build target (mended 2026-12-20; the design, Baked data). Unity compiles the shaders that draw Procedural Materials' textures a little differently for
  Android, where a Quest build leaves the Editor: the mean colours of Dark Varnished Wood, Cellar Earth and Field Stone moved by up to 0.0002, and were hashed exactly. The bake now keeps the colours and compares them, allowing 0.002 and 2 %. Data version 13,
  both scenes baked again; no room counts as changed on Windows or Android.
- [x] **Two bakes of one scene differed in 1 % of their links** (mended 2026-12-20; the design, Repeatable). The rays were always the same; what a texel's table of 2,048 candidates on the GPU had no place for was dropped, and which that was followed the order
  its threads ran in. In Playground 3,750 texels lost 1.9 % of their view so. Now a texel overflows only when it has more candidates than places, and is then traced again on the CPU. Two bakes are the same to the last byte, in Playground and the Rooms sample.
- [ ] **A low outdoor face that stands alone can show black.** Narrow outdoor faces mostly did, at the exterior's 1 m; since the bake lays the charts out itself, each has a texel, and one whose sample points are all buried
  takes the light of the nearest surface within four texels that faces much the same way. Where none does, it still shows nothing. Checked 2026-12-20: in Playground, 2 of 99,489 outdoor points seen from 400 places outdoors,
  both on the chimney's stone at the roof. In a scene made for it, parts of two kerbs that stood 4 and 10 cm out of the ground; a 10 cm plank, a 10 cm post and a wall behind boards were all lit. Worth mending only if a scene has such kerbs:
  when all four sample points of an outdoor texel are buried, try more and keep those that are free, with the texel's area counting only the free part, so that the face gathers and bounces its own light. Outdoors only, as slivers indoors are
  rightly dropped; compare the bake before and after. Not by borrowing the light of the ground beside it: that sees the whole sky and the face about half, so it would often be too bright.
- [x] **The light texture's border copied across a wall** at a surface's outer corner (mended by the same change; checked 2026-12-20): a pixel now takes the nearest texel in a straight line. Of 17,966 such pixels in Playground
  straight beside a texel, 2 show another room than that texel, rightly: they lie on the other side of the cellar's doorway themselves.

- [x] **Playground's reflection probes were never rendered on Quest 3** (mended 2026-12-20): the Mobile quality level had Realtime Reflection Probes off, without which Unity renders none.

## Cheaper on Quest 3 (13b)

- [ ] **The update is 0.9 ms there,** against 0.6: the gather 0.35, the objects without texels 0.17, adding up the lights 0.12, the probes 0.10. Measured while the candles
  flickered, which no longer bounces: it is now paid only while a light moves or switches, a door swings, or the sun or the sky takes a step.
- [x] **The update runs once a frame** (2026-12-20), not once for every context that renders: auto exposure's metering camera made it run twice in every tenth frame. It ends those frames' double cost; the
  average hardly changes (performance log).
- [x] **The light settles while candles burn** (2026-12-20): their flicker no longer bounces, by the user's decision, as it never shows in the indirect light. `TexelLinkedGiSteadyLight` holds a flame's bounce at its mean; it is on
  Playground's three candles and two fireplaces. 58 bounces in 1,275 frames, from 1,178 in 1,246 (performance log). What is left is the sun, drawn again every 0.5 degrees, 1.7 s apart in the 20 minute day:
  5 % of the frames on a PC, and none when the day has its real length.
- [x] **A dim room could keep the light at work to the most allowed, 64 bounces** (mended 2026-12-20; the design, Settling): a bright texel in the cabin's doorway flipped by the last bit it is stored in, 0.1 % of its own
  light but 3 % of the room's mean. Found on a PC, where a sun step now settles within 8 bounces.
  - [x] **Confirmed on Quest 3** (2026-12-20): 6 to 7 % of Playground's frames bounce as played, from 31 to 48 %, and it runs within 1 FPS of nothing changing at all. A coarser sun step has nothing left to save.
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

Postponed with the lightmap slot's Procedural Materials step, below, for the same reasons. In Procedural Materials commits. Not needed if that step works out.

- [ ] **Siblings:** `<Name> Lit Texel Linked GI.shader` for every per pixel type, `Cached Lit Texel Linked GI.shader`, and
  `Surface Template{, Height, Maps} Texel Linked GI.mat`. `ProceduralSurface`'s Baked GI tick becomes a choice
  (none, Baked GI, Texel Linked GI), with old scenes migrated; `ProceduralTextureCache` keyed by it;
  `packages/procedural-materials/AGENTS.md` and `Docs/procedural-materials/design.md` updated.
- [ ] **Tests:** `ThePerPixelShadersCompile` with the new siblings; a test that each sibling differs from its Baked GI one in
  the package only, as `TheBakedGiSiblingDiffersOnlyInThePackage`; `AnOldSurfaceKeepsItsGiChoice`.

## Unity's lightmap slot (19)

Traced Surface GI tried this on its Rooms sample in the Editor (its design: Standard URP instead of the Lit copy), and the light matched its Lit copy pixel for pixel; what is left is Vulkan, Quest and
builds. The Procedural Materials part is in Procedural Materials commits.

- [x] **Output** (2026-12-20; the design, Unity's lightmap slot): the light texture, already RGBA half, shared with Unity through `Texture2D.CreateExternalTexture` with no copy, and added to
  `LightmapSettings.lightmaps` after the scene's own, which stay; each receiver's `lightmapIndex` set to it and its `lightmapScaleOffset` to its rect, when the
  volume loads its bake, and both taken back when it unloads. Every loaded volume adds its own, so stock shaders read each volume's light, not only the active
  one's. The receivers keep the stream that holds their UV1 (`TexelLinkedGiStreams`), which stock shaders read as Texel Linked GI/Lit does; that shader keeps
  its own path. Checked in the Editor (2026-12-20): the shared texture reads as the light texture to the last bit on Direct3D 12 and on Vulkan, and so does a copy;
  setting the lightmap marks no scene changed, and a scene saved meanwhile holds none of it. Shared again when the light texture is made again.
  Sharing works in every player build tried, so no copy is needed.
- [x] **Settings the light needs in a build** (2026-12-20): lightmap encoding High (full HDR) on every target, as the texture holds light as it is: Android is Normal in the
  demo, whose decode would change it. Lightmap Modes stripping Custom, keeping Baked Non-Directional, as Automatic strips `LIGHTMAP_ON` from a build with no
  baked lightmaps; the other modes off, which Custom keeps ticked: with all of them a Quest build took 142 minutes. The demo set so; the volume's inspector says when either is not, and the guide says why.
- [x] **Check** (2026-12-21): URP Lit and a Shader Graph Lit material read the same light as `Texel Linked GI/Lit` within 1 % (contact
  occlusion and Reflections Follow Light off in both); after scene loads, Play mode and a domain reload; with the light following as it changes; in player builds on
  Windows, Quest 3 (Vulkan) and WebGPU. Stock shaders read no contact occlusion and no reflection scale: compare them with
  URP's GTAO on where it is affordable (step 13b). Probe readers are not part of this: other shaders on moving objects are (Moving objects, below).
  Statically batched receivers need nothing: they have no light of their own already (`TexelLinkedGiStreams` warns).
  - [x] **In the Editor** (2026-12-20, Direct3D 12): Playground with every receiver flat grey, 13:00, contact occlusion and Reflections Follow Light off, four views:
    URP Lit gives Texel Linked GI/Lit's light to the last digit, a Shader Graph Lit material (the core package's SG_SimpleLit) within 0.8 % of a view and 1.8 % of
    99 % of its pixels, and URP Lit without the lightmap differs by 100 % on at least 1 % of the pixels. One lightmap, all 120 receivers pointing at it, and no
    scene changed, in Edit mode, in Play mode, back and after a script reload; none left in an empty scene. Without MSAA: stock shaders do not keep edge pixels
    in their triangle.
  - [x] **In player builds** (2026-12-21) on Windows (Direct3D 12), Quest 3 (Vulkan) and WebGPU: the same four views, each material against Texel Linked GI/Lit
    rendered in the same frame. URP Lit within 0.02 % of a view, Shader Graph Lit within 0.7 %, URP Lit without the lightmap 11 % off or more. Repeat it with
    `-demoScene Playground -texelLinkedGiLightmapCheck` (`?scene=Playground&lightmapCheck` on the web). Cost on Quest 3: the performance log.
- [ ] **Procedural Materials,** postponed by the user (2026-12-21) until close-up sharpness, texture memory or load time is a problem: no light is missing, as with this GI the surfaces show
  generated textures on `Texel Linked GI/Lit`. Drawn per pixel through the slot they would be sharp at any distance and need no textures, but have no contact occlusion or Reflections Follow Light, and
  add shader variants. To do then: `#pragma multi_compile _ LIGHTMAP_ON` in the forward pass of every `<Name> Lit.shader` and
  `Cached Lit.shader`, through the lightmap path its setup already has for the Baked GI siblings. Tests:
  `ThePerPixelShadersCompile` with the new variant; a surface reads a lightmap texel's value. Measure with
  `scripts/compare-cost.sh`: build size, shader compile time, and the cost per pixel against the variant without.
- [ ] **Keep,** postponed with it: if the light matches on all three platforms, nothing resets, and Procedural Materials' per pixel cost does not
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
