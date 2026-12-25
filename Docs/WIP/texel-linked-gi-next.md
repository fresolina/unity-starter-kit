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
- [ ] **Objects outdoors are too light in the shade of a house** (measured 2026-12-24). But for some 3 m before an opening, where there are probe sites, they take URP's ambient light: the open sky's from above and an open, sunlit ground's from below, whatever
  stands round them. By day, in the shade a metre north of Playground's house, that gives an object's underside 8,800 nits where 600 arrive, and its side towards the wall 6,900 where 740 do. A part of it is Playground's own: Dynamic Sky's ground is lighter than its dark paving.
  At night its side towards that wall gets 0.035 nits where 0.0007 arrive, as the house hides the glow in the north that lights it.
  To try: sites over all of the volume outdoors, 2 or 3 m apart up to 3 m above the ground, which the runtime takes as it does those before the openings; the open sky's light then only at the volume's edge.
- [ ] **An opening's own wall hides nothing of it from an object at a slant** (worked out in a review, 2026-12-25). With the house lit at night, the side of an object that faces the doorway, 4 to 5 m along the wall from it, gets 0.006 to 0.013 of the
  rooms' light where 0.003 to 0.009 arrive, as the wall's thickness hides half of the doorway there. To try: take off what the jambs hide, by the opening's depth and where the object stands. A jamb is lit too, though: of the house's doorway the sites'
  rays bring nearly all at any slant, of the cabin's window a seventh past 60°.
- [ ] **What stands close to an object does not shade it** (measured 2026-12-24). The probes stand a metre apart and know neither the barrel beside a barrel nor an open door's leaf. By day, with Playground's cellar open, a barrel behind another one gets 95 to 120 nits on
  its sides towards the door where 4 to 6 arrive, much as before. The sides of the scene's small objects are 0.8 stops off on average with the doors open and 0.4 with them shut. To try, for those that never move: a probe of its own at each one's middle, traced at the
  bake with the object left out, which it then takes alone.
  - [x] **Playground's barrels and kegs have texels of their own** (2026-12-25; performance log). Their meshes lacked lightmap UVs and now have them, rolled out round the staves. Those of the stack are lit alike,
    where one was dark beside a bright one, and they shade and light each other. 1,160 texels more. Not looked at: the small objects that move, which still want the above.
  - [x] **Not for table legs, braces and door sills** (tried 2026-12-25): with every renderer of two texels' surface or more counted, 16 more get 149 texels, but it hardly shows, and a small piece in the sun is found by only some of
    a far texel's rays, which left a patch of light on the south room's wall.
- [ ] **A strip of the cabin's bed is black after some bakes** (seen 2026-12-25): the blanket's edge at the foot of the bed. It was so in the bake of 2026-12-25 03:55, is not in the next, and came back in one with a few more texels elsewhere, so it
  hangs on which rays a texel draws. Find why that texel takes no light.
- [ ] **Dark polished ground bounces too little** (measured 2026-12-24). Playground's stone tiles, albedo 0.077, send 3,400 nits in the sun and the volume says 2,200, as it bounces no shine and a surface's shine sends back 4 % whatever its colour. Rooms and objects that see much of it
  get up to a third too little. To try: some of the shine counted into the albedo at the bake, as Unity's own meta pass does.
- [ ] **A reflection probe's new picture replaces the old one at once,** when its room's light has changed by a quarter or the sun has turned by 15 degrees. In a short day the reflections on polished things may jump every few seconds, now that the light
  itself glides (read from the code, 2026-12-24, not looked at in play). To try: blend from the old picture to the new over a second.
- [ ] **Metal reflects too little by a fire.** By night the steel ball in Playground's north room is nearly black but for the flame's glint, while the wall it faces is lit by the fire (seen 2026-12-24). Probably because a reflection is
  scaled down where its probe holds more light than the bounce (`TexelLinkedGiLit.hlsl`), and the flame is in the probe but not in the bounce. By day a probe is not taken again when a fire is lit either, as the room's mean light then
  changes by less than the quarter it takes.
- [ ] **A sixth point light with shadows** in view gets none on the Quest and in a browser, and shines through walls: URP has 32 shadow maps there and a point light takes six. Playground's two fires and two burning candles are four, and
  the lamp, the stove's fire and the two lanterns make eight. Read from URP's code (17.7), not seen in a build.

## Cheaper on Quest 3 (13b)

- [ ] **Not measured there: Playground's fires with the light of real ones** (since 2026-12-24). The house's fire and the cabin's candle cast shadows now, and the fires reach 10 and 8 m instead of 6, the candles 5 instead of 2.5. Measure the
  north room with its fire lit, the same with the front door swinging, the cabin with its fire, candle and lantern on, the cellar with its lantern on, and a candle carried by hand. The stove's fire and the cellar's lantern cast shadows too since then, while they burn.
- [ ] **The update is 0.9 ms there,** against 0.6: the gather 0.35, the objects without texels 0.17, adding up the lights 0.12, the probes 0.10. Measured while the candles
  flickered, which no longer bounces: it is now paid only while a light moves or switches, a door swings, or the sun or the sky takes a step.
- [ ] **Not measured there: objects lit through openings** (since 2026-12-24). The GPU should pay a good part of the 0.17 ms less, as each object adds up ten sites and not its room's; the CPU more while things move, about 20 µs each in the Editor on a PC, and 0.10 to 0.24 ms a frame while a door swings, for the still objects whose light it changes; and the pixels of an object
  read nine vectors in place of three, and mix two probes on the sides that face an opening. Measure a candle carried by hand from the cellar to the yard, and twenty things thrown about in a room.
- [ ] **Not measured there: a sun and a sky that glide** (since 2026-12-24). By day about as many frames bounce as before, and the sun is drawn a quarter as often; but at dusk of the 20 minute day 53 % of the frames bounce on a PC, from 14 %
  (performance log), and nearly all around sunset and sunrise, so the light takes its 0.9 ms much of the time for a minute or two. If that is too much: let a slow change bounce every other update there, in steps twice as large.
  A door that swings by day has its leaf drawn in both of the sun's drawings, and at its first move both are drawn whole, in one frame. If that shows: the second of them a frame later.
- [ ] **The light on the walls round doors is summed in one thread a side,** one texel after the other, 253 on Playground's largest wall: 0.05 ms on an integrated GPU (performance log, 2026-12-24), as often as the rooms' light is read back. If it shows on the headset: 64 threads
  a side, as `CSRoomLight` has a lane an opening.
- [x] **The update runs once a frame** (2026-12-20), not once for every context that renders: auto exposure's metering camera made it run twice in every tenth frame. It ends those frames' double cost; the
  average hardly changes (performance log).
- [x] **The light settles while candles burn** (2026-12-20): their flicker no longer bounces, by the user's decision, as it never shows in the indirect light. `TexelLinkedGiSteadyLight` holds a flame's bounce at its mean; it is on
  Playground's three candles and two fireplaces. 58 bounces in 1,275 frames, from 1,178 in 1,246 (performance log). What is left is the sun and the sky, which bounce in small steps (the design, Slow changes):
  5 to 7 % of the frames by day in the 20 minute day on a PC, half of them and more at dusk and dawn, and next to none when the day has its real length.
- [x] **A dim room could keep the light at work to the most allowed, 64 bounces** (mended 2026-12-20; the design, Settling): a bright texel in the cabin's doorway flipped by the last bit it is stored in, 0.1 % of its own
  light but 3 % of the room's mean. Found on a PC, where a sun step now settles within 8 bounces.
  - [x] **Confirmed on Quest 3** (2026-12-20): 6 to 7 % of Playground's frames bounce as played, from 31 to 48 %, and it runs within 1 FPS of nothing changing at all. A coarser sun step has nothing left to save.
- [ ] **Probes** (step 10) add 0.075 ms to a bounce on a PC with 112 objects and 222 sites, as much as 68 % of one that has none. On Quest 3 they add 0.13 ms there and 0.28 ms in
  Playground, a third of its update; less since 2026-12-24, above. To try: only the rooms that hold an object, or every other bounce.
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

- [x] **Siblings are not needed** (2026-12-21): the per pixel shaders read the light through Unity's lightmap slot, below.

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
- [x] **Procedural Materials** (2026-12-21): their per pixel shaders had `LIGHTMAP_ON` already, so no variant was added. What was missing:
  - [x] **Reflections held to the light received,** in the shaders with a lightmap. With URP's own, Playground's closed rooms were up to a hundred times too bright, every wall mirroring the day. The check above did not show it, as it compared matte materials with
    reflections off. URP Lit and Shader Graph materials still do it; the guide says what to do.
  - [x] **A choice per renderer,** `ProceduralSurface.PerPixelRenderers`, as moving objects have no lightmap and need `Texel Linked GI/Lit`; and **Per Pixel Surfaces** on the demo's GI Selector, off by default, as contact occlusion is lost.
  - [x] **Checked:** every type's light is in proportion to its lightmap (`APerPixelSurfaceReadsItsLightmap`); 27 views of Playground against the textures: the mean light within 4 % but for the three of the window wall, up to 11 % darker, where the mortar is thinner per pixel; and a Windows player, where 117 of 120
    readers are per pixel. Cost: Procedural Materials' performance log.
  - [x] **In a web player** (WebGPU) alike, with the shaders that `WebSurfaceStripper` keeps. On Quest 3 textures are cached, so it draws what it did.
- [x] **Keep** (2026-12-21).

## Bake Changes (17)

- [x] **Dropped for a faster whole bake** (2026-12-21): Playground's rooms see each other through their openings, so a change in one would bake 72 to 100 % of the texels again. The whole bake now takes 12 to 14 s, from 43 (performance log).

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

Checked again on 2026-12-21, with 1, 2, 4 and 8 copies of the Rooms sample on a PC ([performance log](../texel-linked-realtime-gi/performance.md)). An update grows by less than its texels, 3.5 times for 8 times
as many, and is paid only while a light moves or switches, or a door swings: with a flashlight in hand, in every frame. What grows fastest is adding up the lights, every one that is on over every texel, which no step here covered. The gather, which most of them were
about, is 15 % of the update. 4 copies are 28 rooms with 14 lights on, about as large as a real house.

- [x] **Scaling scene.** Done on a PC. How much fits in 0.6 ms on Quest 3 is not measured with copies; Playground's 20,914 texels already take 0.9 ms there.
- [ ] **Add up only the lights that change.** Keep the sum of the lights that stay as they are in a buffer of its own; an update then adds the ones that moved or changed colour to it, in one pass over the texels. Made again when a light
  joins or leaves those that change. Files: `TexelLinkedGiRuntime.cs` (`RecordCombine`), `TexelLinkedGiInjection.cs`, `TexelLinkedGiUpdate.compute` (`CSAddDirect`). It should save about 0.11 of the flashlight's 0.6 ms at 4 copies and 0.3 of 1.2 ms at 8,
  measured as two passes in place of one a light, and cost 16 bytes a texel. By the cost of a light and a texel in the Rooms sample there, it would be about 0.5 ms on Quest 3 at 4 copies; an estimate, to be measured. **Tests:** the sum equals the old one after a light moves, dims, is switched,
  added and removed, and a door swings. **Keep** if the flashlight's update at 4 copies falls by more than the spread, 1 copy costs no more, and Quest 3 agrees.
- [ ] **A link in one word** (node in 20 bits, weight in 12), the paths in a list of their own: at best 0.035 of 0.6 ms at 4 copies, with 40 % off the gather. It halves the links' memory, 18 MB at 4 copies. A Quest 3 optimization above all, where the gather
  is a third of the update, so it waits with the others there (Cheaper on Quest 3).

- [x] **A texel for what nobody can see** (2026-12-21): the ground's underside, and what lies hidden below it, no longer take as many texels as the side that shows. Playground has 8 % fewer, 19,187 from 20,916; a large box as ground should take half as many.
- [x] **Ground that runs on under a house** (2026-12-21; the user: the usual scene has one ground, and a floor of its own in each room, just above it). It keeps the outdoors' large texels, also where the rooms' boxes reach down to it: a surface counts as in a
  room only where someone in the room could see it. A hut of 6 × 6 m on 30 × 30 m of ground took 14,351 texels for the ground before, 900 now.
- [x] **The walls' feet over such ground** (2026-12-21). It showed: with a floor whose top is 9 to 19 cm above the ground, the lowest strip of every wall was black, up to 16 cm high, as its texels gathered in the gap under the floor. A texel partly in sight now
  gathers there. Left: a strip narrower than about 3 cm, between a texel's edge and its outermost sample point, can still be black.
- [ ] **Ground that gets coarser with distance** (asked by the user, 2026-12-21; for when a scene has a large outdoors). Outdoors every texel is 1 m, so 200 × 200 m of ground takes 40,000, twice all of Playground. By hand, today: make the ground of
  several objects, and lower **Scale In Lightmap** on the far ones.

  Not with **Cut At Rooms** (the user, 2026-12-21): it is for a surface that rooms share, as Playground's floor was, which ran on as its ground. Ground is an object of its own, runs on under the house and stays whole. Pieces of different
  texel sizes would also show seams. It keeps its large texels there already.
  1. **A ground mesh with a UV1 of its own.** A plane has four corners, so its texels cannot change size across it. A mesh with rows and columns of vertices where the size changes can: UV1 gives the outer ones less room. It stays one
     object and one chart, so the light has no seam. A tool of its own makes it from a flat ground object, around what the user names as its middle (the house): 1 m texels up to 8 m from it, then 2, 4 and 8 m. Far texels beside the house's
     rows are long and narrow; for a house of 10 × 10 m it comes to about 58 × 58, 3,400 texels.
  2. **The bake keeps such a UV1.** It sizes a chart by the mean metres its UV1 measures (`Measure`, `LayOutCharts`, `TexelLinkedGiCharts.cs`), which would make the near texels too coarse: it must go by the finest part. `TexelsPerMetre` is per
     triangle already; check the links, `Seams` and the injection's footprint with texels eight times as long as wide.
  3. **The sun's view** covers the whole volume in at most 2,048 pixels, 14 cm each at 200 m: check that window trims in the house keep their sun, or draw the far ground apart.

  **Tests:** the texels' sizes at each distance; a plane's light, near and far, against the same plane at 1 m throughout. **Before and after,** in a copy of Playground with 200 m of ground: texels, the bake's time and size, the flashlight's and
  the sun's update (`scripts/TexelLinkedGiCost.cs`), and pictures from the door and from outside. **Keep** if it takes under a tenth of the texels and the rooms' light changes by under 1 %.

**Dropped,** as they no longer pay:

- **Links sorted by node, and a flag for links with no path:** nothing beyond the spread at 4 copies.
- **One list of nodes a group:** at best 0.006 ms less than a link in one word at 4 copies, for coarser light.
- **Projected renderers:** thin trim holds 4 % of Playground's texels, and with all its log and timber walls about 17 %, where the step asked for a quarter.
- **Hidden rooms at coarse levels only:** they gather in every fourth update until they settle, so at most 0.01 ms an update is left to save at 4 copies.
