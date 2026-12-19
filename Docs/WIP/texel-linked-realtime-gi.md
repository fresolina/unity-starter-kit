# Texel Linked Realtime GI: implementation plan

Builds the package described in [the design](../texel-linked-realtime-gi/design.md). Work down the file: each step depends on the ones above
it unless it says otherwise. Commit each step on its own, `feat:` for the package; Procedural Materials and the demo go in
commits of their own, as a commit counts for every package whose folder it touches. Check a box only when its tests pass.
Record measured results in `Docs/texel-linked-realtime-gi/performance.md`, update the design as steps land, and remove this plan and its
links when the package is done.

**Before each step,** check that its instructions are still valid, against the code, the design and what has been measured, and
that they cannot be improved; correct the step here first, then build it.

**Code to start from.** Copy it, never reference it: no package depends on another.

- Precomputed Radiosity (`packages/precomputed-radiosity`): `Editor/RadiosityBaker.cs` (sample points, buried and split
  texels, own-side neighbours, the check that a hit sees its texel, padding), `Editor/TriangleBvh.cs` (split by surface area,
  nearest branch first), `Runtime/RadiosityRuntime.cs` and `Runtime/Resources/Radiosity/RadiosityUpdate.compute` (the
  update's dispatches, URP's light attenuation in `DirectLight`), `Shaders/RadiosityLit.shader` and
  `ShaderLibrary/RadiosityLit.hlsl` (the Lit copy, the reflection scale), `Tests/Editor/RadiosityTests.cs` (the closed rooms).
- The hierarchy prototype on the branch `experiment/radiosity-adaptive-links`: its grouping of senders that see each other in
  `RadiosityBaker.cs`, and `scripts/RadiosityPatchTest.cs` (error against a link to every texel).
- Baked GI (`packages/baked-gi`): `Editor/GpuBvh.cs`, `ShaderLibrary/BakedGiTrace.hlsl` and the tracing in
  `Editor/Engine/BakedGiRuntime.cs` (rays on the GPU, in slices); `Editor/BakedGiBuilder.cs` (clipping at room boxes and
  openings, charts, `Albedo` and `TextureMean`); `Runtime/BakedGiRoom.cs`, `Runtime/BakedGiLayout.cs` (`RoomAt`),
  `Runtime/BakedGiSwitch.cs`, `Runtime/BakedGiVolume.cs` (`ReaderValue`, probe readers); `Runtime/BakedGiPacking.cs` (packed
  files); `Editor/BakedGiBakeCache.cs` (Bake Changes); `ShaderLibrary/BakedGiLit.hlsl` (`BakedGiProbeChannel`, Reflections
  Follow Light) and `Shaders/BakedGiLit.shader` (`centroid`).

**Tests:** `unity command "test run" --mode editor --filter Acurati.TexelLinkedGi.Tests.Editor --filter-type Assembly`, with
`com.acurati.texel-linked-realtime-gi` in the demo's `testables` while this plan runs. The GPU tests need a graphics device.

**The sample is a clone of the Rooms scene.** The package's sample and demo scene, `Samples~/Rooms`, is a copy of Baked GI's Rooms
sample (`packages/baked-gi/Samples~/Rooms`: the scene, its materials and its scripts), which is Traced Surface GI's Rooms
with its rooms stated: seven rooms and the exterior; doors between Rooms 3 and 4 and between Rooms 6 and 7; six passages;
windows in Rooms 3 and 4; a sun and three lamps; a table, a cabinet and balls. Its Baked GI components are replaced by this
package's, and its rooms were remade with the starter kit's Room Generator: the same insides, openings, lights and furniture,
but each room its own floor, ceiling and walls (5 cm a side, so that two make the original 10 cm), clean meshes with a UV1
chart per face. Its light can still be compared view for view with Baked GI's and Traced Surface GI's, but for the walls of
Rooms 2 to 4, all the cool colour now, and the small hatch in Room 7's ceiling, left out. Visual checks, side-by-side renders and measurements use it: one copy, or for
scale copies of it side by side (one is 9,478 texels, so five come to about Playground 2's 45,000, and four to 28 rooms). Unit tests may build
whatever geometry suits them; where a test below names one of the clone's rooms, that is a suggestion, not a rule.

Carried over from the Radiosity note it replaces (`radiosity-hierarchy.md`): the hierarchy of senders (step 3), portals and
doors (steps 1 and 9), and the faint bluish blotches seen on Precomputed Radiosity's Cabin chimney, cause unknown (step 3).

Lessons of Baked GI's optimization work (pull requests 63 and 64) are in steps 1, 3, 4, 5, 7, 8, 10, 13 and 17; the design
gives their measurements.

**Barringer first.** The package is his three posts built: steps 0 to 9 and 14, 15 and 18, with step 11 and 13 to run and
measure it. Contact occlusion (step 16), taken from the other packages, stays. The other improvements wait under Later, each taken up on its own, measured, and kept only
if it pays.

Step numbers stay as first given, and the file lists the steps in the order to do them: step 16 comes after step 5, and
steps 10, 11b, 12, 13b, 17, 19 and 20 are under Later.

## Phase 0: the package

### 0. Name and skeleton

- [x] **Name** decided: Texel Linked Realtime GI (`com.acurati.texel-linked-realtime-gi`, `Acurati.TexelLinkedGi`). Precomputed Radiosity stays at
  least until step 13.
- [x] **Skeleton.** `packages/texel-linked-realtime-gi/package.json` (as Precomputed Radiosity's: `unity` 6000.7, URP 17.7.0, a Rooms
  sample), `Runtime/Acurati.TexelLinkedGi.asmdef` (URP and Core runtime), `Editor/Acurati.TexelLinkedGi.Editor.asmdef`,
  `Tests/Editor/Acurati.TexelLinkedGi.Tests.Editor.asmdef`, `AssemblyInfo.cs` with `InternalsVisibleTo` for the Editor and tests,
  `README.md`, `CHANGELOG.md` and `LICENSE.md` as the other packages have them. Add the package to
  `project-demo/Packages/manifest.json` (dependency and `testables`), `.release-please-config.json` and
  `.release-please-manifest.json` (0.0.0), `*.texellinkedgi.bytes lfs` to the root `.gitattributes`, and create
  `Docs/texel-linked-realtime-gi/performance.md`.
- [x] **Done when** `dotnet build project-demo/project-demo.slnx` passes and the empty test assembly runs. Started as a renamed copy of
  Precomputed Radiosity's code (bake, runtime, Lit copy and its 15 tests, all passing), which the next steps turn into the
  design; the Rooms sample entry comes with step 1.

## Phase 1: the bake

### 1. Rooms, openings, charts and texels

- [x] **Components.** `Runtime/TexelLinkedGiVolume.cs` (box; texel size; rays per texel; link budget; smoothing; Reach; the baked
  asset), `Runtime/TexelLinkedGiRoom.cs` (named boxes, as `BakedGiRoom`), `Runtime/TexelLinkedGiOpening.cs` (a rectangle; Window or
  Door; `Open`; the leaf's renderers; its two rooms worked out from the rectangle's sides, as `BakedGiLayout.RoomAt`).
- [x] **Geometry** in `TexelLinkedGiBaker.cs`: receivers and blockers (Contribute Global Illumination, in the box, in hierarchy order); rooms
  per texel, by where its kept sample points are; the exterior's texel size; albedo (base colour times base map mean, linear, clamped to
  0.95) and emission. No face charts, as step 9 gives a shut leaf its bounce without them. The Rooms sample is made with the Room
  Generator, each room with its own floor and walls.
- **Dropped (2026-12-18): cutting meshes in the bake,** and with it atlas coordinates per vertex, generated meshes swapped in for rendering and
  out for saving, and whole texels per chart, which needed those coordinates. Rooms often have floors of their own anyway, so a surface
  shared by rooms is the exception. The bake never changes geometry: it says what is bad for the light (**Check Geometry**), and a tool
  cuts for good what the user chooses (**Cut At Rooms**).

**What was checked first,** on Playground 2, with the surfaces cut on temporary copies in the open Editor and the texels laid out as for a bake
(no rays traced, nothing saved, not looked at in Play mode):

- **The bright lines hardly come from split texels,** as this plan had it: of 1,660 split texels the level's floor has 54 and the house's roof 1;
  731 are on the cabin's logs. The light texture's bilinear filter is the likely cause: it mixes texels side by side in one chart though a wall stands
  between them. To be confirmed by a bake of the cut surfaces. A 20 cm wall is thinner than a 25 cm texel, so the last texel inside and the first one outside touch. Such pairs of
  two different rooms (the outdoors counted as one):

  | | All | Roof | Floor | House's walls | Texels |
  | --- | --- | --- | --- | --- | --- |
  | As it is | 358 | 120 | 118 | the most of the rest | 43,199 |
  | Floor and roof cut | 120 | 0 | 0 | the same | 40,070 |
  | Walls cut too | 45 | 0 | 0 | 0 but the window sill's 5 | 40,727 |

- **The floor is the level's,** one slab of 30 × 30 m running on under the house, and it alone has 29,160 of the 43,199 texels: as part of it lies in
  rooms, all of it takes their 25 cm. Cut, its outdoor part should take 1 m, about 1,700 texels, and the scene come to about 15,000 (worked
  out, not run). It does not yet: `ReachesInto` has no tolerance, and slivers along the cut count as indoors. Room boxes 1 mm smaller
  end that (12 triangles, then none).
- **Procedural patterns go on unbroken across a cut,** on the floor's tiles and the roof's boards (UVs equal to four decimals), and those of other
  objects of the same surface stay, as long as every part is kept, the strips under the walls too. With those left out, the
  rooms' floors no longer touch, each is fitted by itself and the pattern jumps by up to half a tile, on a neighbouring brick wall as well.
- **The roof** can be cut on its underside alone: a ceiling per room (3 triangles each), and one piece with its top, sides and eaves (24).
  Faces are cut, not solids, so the pieces together are the same closed surface, for shadows and rays too.

**To build,** each a commit of its own, in this order:

- [x] **See the lines live first:** Play mode with auto exposure, at the house's ceiling edges, the foot of its front wall, and above its window and
  doorway; keep the views for comparing after the cut.
- [x] **The exterior's texel size beside a cut:** `TexelLinkedGiBaker.ReachesInto` takes the box 1 mm smaller on each side
  (`AFloorEndingAtARoomsWallsTakesTheExteriorTexelSize`).
- [x] **Check Geometry** (2026-12-18), a button on the volume, and the same check in every bake: `Editor/TexelLinkedGiGeometryCheck.cs`, from the texels laid
  out for a bake, without rays, on worker threads. It only warns. The Inspector lists the surfaces, worst first; a click shows one in the
  Scene view with its texels marked, and the volume stays selected:
  - **Light from another room,** counted in texels that show it, not in pairs as planned: a texel whose visible part reaches past its middle
    towards a pixel that holds, or copies, a texel of another room. So it also finds walls of up to about two texels, under which a row of
    texels copies one side, and two faces of one mesh too close in its UV1 (a wall's two sides). Not where only an open doorway
    lies between them, and not for what stands wholly in one room.
  - **Outdoor surface at a room's texel size,** when it wastes 5,000 texels or more (first 1,000; see Cut At Rooms).
  - Split texels are counted in one line, as a note.
  - A bake logs one line naming the worst, in place of `SplitWarning`. Nothing is cut, switched off or blocked by it.
  - **Found:** Playground 2, 20 surfaces in 6.5 s: the floor (133 texels, 26,853 wasted), the roof (119, and 3,562), the cabin's outside timber
    (169), and the walls (up to 22 each; most by their UV1). The Rooms sample, 1 surface with 4 texels, in 1.2 s.
  - 12 tests in `TexelLinkedGiGeometryTests.cs`. The log line at the end of a bake has not been seen in a scene yet.
- [x] **Cut At Rooms** (2026-12-18): `Editor/TexelLinkedGiCutter.cs`, `TexelLinkedGiCutter.Mesh.cs` and `TexelLinkedGiCutter.Faces.cs`. A button beside each warning, and GameObject > Texel
  Linked GI > Cut At Rooms and Restore Uncut Surface for what is selected. Never run by the bake. In this package and not in the starter kit, as
  it cuts at this package's rooms and openings.
  - **Where:** each face at the boxes of the rooms it looks into, up to 5 cm off them, and through an opening at its plane. What is left,
    outdoors and under the walls, is one more piece, "Outside". What stands wholly in one room is left alone.
  - **What it makes:** a child "Cut At Rooms" (`TexelLinkedGiCut`: Cut Again, Restore) with a piece per room. The original stays, with its
    colliders and scripts and its renderer off. Cut Again keeps the pieces' materials, by room name.
  - **Few triangles:** after cutting, the parts of a room that lie in one plane are joined again and get new triangles, without the corners nothing needs. Playground 2's
    floor and roof have 92, where 90 would be the fewest; without joining, 230, with 34 under 2 degrees. One hair-thin triangle is left on the west wall's outside.
  - **Meshes in the scene,** not in an asset as first planned: so one Undo step takes all of it back, and no file is left behind. Playground 2 grows from
    652 to 724 KB with the floor and roof cut, to 920 KB with the walls too (the first before the parts were joined).
  - **Originals,** not what Procedural Materials or the GI selector show: read while a copy of the scene is saved to Temp, for which
    they put them back (0.3 s). Anything else made by a script is refused; so are LOD Groups, prefabs and what is not static.
  - **A cut piece keeps the rooms' texel size outdoors** unless the exterior's saves 5,000 texels. At 1 m the walls' outside missed faces narrower than a
    texel: black strips at the house's corners, in the window's side and under the eaves.
  - 11 tests in `TexelLinkedGiCutTests.cs`, and by hand on a copy of Playground 2, baked as it was and cut, seen from the same places at the same fixed
    exposure: the lines at the ceiling and the front wall's foot and the patches above doorway and window are gone, patterns run on. The pictures' medians
    indoors are 5 to 17 % lower with all of it cut, 0 to 8 % with floor and roof only; why has not been looked into. 43,199 texels as it was, 17,434 with floor and roof cut, 19,655 with the
    walls too, with no warning left on any cut surface. Undo saves the scene byte for byte as before.
  - **Undo after a bake** takes the cut back, but not the baked file: the volume then names pieces that are gone, until the next bake.
  - **Not tried:** Play mode, a player build, the other GI solutions on cut surfaces, and the update's cost.
- [x] **Playground 2** (2026-12-18): the level's floor, the roof and the house's twelve walls cut and baked, 19,709 texels where there were 43,199, in 26 s.
- [x] **Measure** the update's cost on Playground 2, against the scene before the cut (performance log, 2026-12-19 00:05): 20 to 32 % less on a GTX 1080, 0.40 in place of 0.51 ms while the
  candles flicker and the sky changes. Measured as two bakes of one scene in the same rounds (`scripts/TexelLinkedGiCost.cs`, `Bakes`), not as two scenes, as only the static geometry differs.
- [ ] **The other GI solutions** need new bakes in Playground 2 after the cut. Wait until it is settled which of them stay: the user plans to remove two.
- [x] **The design:** Texels (no cutting in the bake, no atlas coordinates per vertex, no whole texels), Geometry that suits it (why a shared
  surface leaks: the filter), and the two tools.
- [x] **Buried, split and neighbouring texels** from `RadiosityBaker`, on the CPU tree for now.
- [x] **The Rooms sample** in `Samples~/Rooms`, the clone described above: Baked GI's Rooms copied; its Baked GI Volume, rooms
  and door switches replaced by this package's volume, its rooms (from the same boxes) and openings (the six passages, the
  two windows, and the two doors with their leaves); `RoomsDoor.cs` setting `Open`; a flashlight on F and the lamps on L,
  from Precomputed Radiosity's `FlashlightToggle.cs`. Converted and baked: 7 rooms, 8 openings, 11,837 texels, 4.4 s on the CPU;
  its light matches Baked GI's Rooms but for Room 7 behind its shut door (doors come in step 9), and the sun's bright line at
  a wall's foot, which Baked GI's shadow caster pass avoids (step 5).
- [x] **Remade with the Room Generator** (the starter kit's, `RoomGenerator.Generate`): each room its own floor, ceiling and
  walls, 5 cm a side, the faces between walls back to back left out, UV1 a chart per face, the house's outside in a mesh of its own, which the bake gives the exterior's 1 m texels
  (a receiver none of whose faces looks into a room, `AHousesOutsideTakesTheExteriorTexelSize`): 9,478 texels (11,838
  before; inside now an even 25 cm, where Unity's cube had stretched them to 37 cm on average), 3.2 MB, 9.1 s. Room 7 stays brighter than Baked GI's: its shut door is open to the light until step 9.
- [x] **Tests of the rooms** (`TexelLinkedGiRoomTests`, on two rooms built in code, 9 tests): texels take the room they
  face, a floor running under a wall included; an opening finds its two rooms, and inside it its plane decides; touching boxes
  of one name are one room; the hierarchy's order changes no room's number; 5 km out works; albedo; the exterior's texel size.
- [x] **Done when** the tests pass, the check lists Playground 2's floor, roof and walls and nothing is cut without being asked for, and the surfaces the
  user chose to cut show no bright lines in Play mode.

## 2. Rays on the GPU

- [x] **Tracer** in `Editor/TexelLinkedGiTracer.cs` and `Editor/Resources/TexelLinkedGi/TexelLinkedGiTrace.compute`, from Baked GI's
  `GpuBvh.cs` and `BakedGiTrace.hlsl`: rays per texel from its sample points, cosine-weighted, by correlated multi-jittered
  sampling, offset as Wächter and Binder; per ray its hit (triangle, barycentrics, distance, back face) or its escape, and the
  openings it crossed (up to two, with where). In slices sized by their time (about 100 ms), as Baked GI's bake, so that
  Windows never resets the GPU. Every buffer is cleared before it is used, and each ray writes its own slot, so that the size
  of a slice never changes a result. Done: `Editor/TexelLinkedGiRays.cs` makes the rays on the CPU as the kernel does
  (Kensler's patterns, one per texel from a hash of where it is; the classification rays use them too); the whole bake works
  relative to the volume's centre, as the offset is 256 units in the last place, 12 cm at 5 km; a record is four words
  (barycentrics as 16-bit fractions; the openings by index, not where), read where the baker needs it; every slot of the
  records buffer is written before it is read, so it is not cleared. A second kernel traces rays given, for the probes of
  step 4. The CPU still turns the records into links (step 3 moves that to the GPU), and traces the visibility map's empty
  cells and the hit-to-texel checks on its tree.
- [x] **Tests:** `TheGpuTracerFindsTheCpuTreesHits` (a million rays from the clone's surfaces: the same hits and misses,
  distances within 0.1 mm, another triangle only at an equal distance, the check Precomputed Radiosity's tree passed);
  `ARayThroughTwoOpeningsRecordsBoth` (from Room 7 through its door, and on through the passage from Room 6 to Room 5);
  `ABakeIsTheSameTwice` (byte for byte); `TheSliceSizeDoesNotChangeTheBake` (slices an eighth the size give the same bytes).
  Written in `TexelLinkedGiTraceTests` on scenes built in code rather than the clone: a room of 60 boxes for the million rays
  (at most 1 in 100,000 may differ), the GPU's per-texel rays against the CPU's (`TheGpuMakesEachTexelsRaysAsTheCpuDoes`, at
  most 1 in 1,000: the GPU's sines are not the CPU's to the bit), and two openings in a row for the openings; all 29 of the
  package's tests pass.
- [x] **Done when** the tests pass and 4,096 rays per texel over three copies of the clone (about Playground 2's 45,000
  texels: 184 million rays) trace in under 5 s on the dev laptop. Four copies, 192 million rays, trace in 3.25 s
  (`scripts/TexelLinkedGiBakeTime.cs`; the performance log, 2026-12-17). The bake in all takes 25.5 s; step 4's target for
  three copies is 15 s.

### 3. The pyramid and filtered links

- [x] **Links** in `Editor/TexelLinkedGiLinks.cs`: a pyramid per chart; valid nodes (one room, texels that see each other 2 cm
  above the surface); a hit's texel through UV1, with the check that the hit sees it; the filter (ω, a, r, its clamp, L,
  overlapping levels, bilinear among valid nodes); the merges; the budget, keeping the strongest nearby links; the sky's four
  patterns, with escapes through openings listed per opening path; marked links (path, face cells crossed). Done: the
  pyramid in `Editor/TexelLinkedGiPyramid.cs` (blocks per receiver, chart and room; a block with one block below it is that
  block's node; neighbouring blocks joined only through neighbouring texels); links in fixed point, merged then coarsened
  weakest first, never more than 64 (`TexelLinkedGiBaker.MaxLinks`: what a Quest 3 gathers); marked links carry their path,
  not face cells, as step 9 does without face charts. The sky is still the share and summed directions per
  texel, all of it as if every door were open, and what came through openings listed apart (`TexelLinkedGiData.OpeningSky`).
  An opening's rectangle counts as standing between two points for the 2 cm check, so a texel lying across a doorway's
  plane keeps one room's side; the reveal's texels (a lintel's underside, a threshold) still lie across it unless their
  surface ends there or is cut there (step 1's Cut At Rooms). The runtime builds the pyramid level by level (`CSOutgoing`, `CSLevel`) in place of
  Precomputed Radiosity's clusters and parents, so the samples still render.
- [x] **The filter on the GPU,** after tracing: each hit's texel, level and bilinear weights, merged per texel in shared
  memory into candidate links and read back as packed words, never as floats; the merges and the budget on the CPU. The CPU
  filter above stays, for the tests. Done in `CSFilter`: a group of 128 threads per texel traces its rays and filters them
  into a table of 2,048 candidates; with its sky per path, its visibility map and how its rays ended. Atomics in the ray
  loop's branches lost the rays that found no texel on the dev laptop's GPU; counted in registers and added once, they
  agree with the CPU's. The bake runs in the Editor's updates (`TexelLinkedGiBaker.Job`, `StartBake`): a slice dispatched an
  update, its results read back asynchronously and finished on worker threads, the CPU's work on half its cores. A bake
  run in one call had kept every slice's readback memory until the call ended, half a gigabyte a bake, and a run of 18
  such bakes lost the GPU device on the laptop twice.
- [x] **A CPU solver** in `Tests/Editor/CpuSolver.cs` that bounces light along the baked links, to check the bake without the
  runtime. In `Editor/TexelLinkedGiCpuSolver.cs` instead, shared with the error measurement, with a spot light's direct light
  from the visibility maps as the runtime works it out.
- [x] **Tests,** after `RadiosityTests`, on the clone: `AClosedRoomGlowingEverywhereSettlesAtItsEmissionOverOneMinusItsAlbedo`
  (Room 7 with its door shut, every surface set in memory to albedo 0.5 and emission 0.1: 0.2 within 4 %), and in the wing,
  whose links are mostly coarse; `NoLinkLeavesAClosedRoom` (Room 7: every link out of it is marked with its door; with the
  door shut, its links sum to 1 within 2 % and its sky to under 0.5 %); `AFloorRunningOutUnderAWallKeepsItsTwoSidesApart`
  (`Room 5 6 Floor`: no node holds both sides, with the doors shut and open, which the prototype failed);
  `ASliverOfRoofOverhangingTheWallsLinksNothingOutsideToTheInside` (an overhang added in the test wing if the clone has none);
  `MergedLinksGiveTheLightOfTheirChildren` (the CPU solver's result changes by under 1 % with merges on);
  `TheGpuFilterMatchesTheCpuFilter` (10,000 of the clone's texels' candidate links, within rounding). Written on scenes built
  in code (`TestScene`): the glowing room and a 6 m hall (a third of the view through nodes of 1 m or more) on the GPU and
  the CPU solver; `NoLinkLeavesAClosedRoom` on two rooms and a door, the reveal's texels excepted (above);
  `MergedLinksGiveTheLightOfTheirChildren` as a unit test of the merges within 64 links, since a bake with merges off runs
  past 64; `TheGpuFilterMatchesTheCpuFilter` on the bake's results (ray fates, sky, visibility maps, and the light gathered,
  within 1 %); `TheStrongestLinksSurviveTheBudget`; `FarHitsGoHigherInThePyramid`.
- [x] **Error against the reference:** `scripts/TexelLinkedGiLinkError.cs`, from `RadiosityPatchTest.cs`: the clone with a
  flashlight as its only light, in each room in turn, against a link to every texel, for budgets of 64, 32 and 16 and
  smoothing from 0.5 to 4. In `Editor/TexelLinkedGiLinkError.cs` instead, run in the Editor's updates; the reference is the
  light along four times the rays, added up on the GPU with no links at all, as links past 64 are not wanted anywhere. The
  table is in the performance log (2026-12-17 21:28): 16 % at a budget of 64 (31 links a texel on average), 38 % at 32.
- [x] **Blotches:** Precomputed Radiosity's prototype showed faint bluish blotches on the Cabin's chimney, cause unknown.
  Look for any such on the clone, and find their cause if they show. None show on the clone's seven rooms, rendered beside
  Baked GI's Rooms; its light matches but for Room 7's door (step 9), the sun's line at a wall's foot (step 5) and the balls
  (probes, step 10).
- [x] **Done when** the tests pass and the error is at most 15 % at 32 links on average, which the prototype needed 64 for.
  Record the table in the performance log; if 15 % is out of reach, record the best and agree the budget with the user. The
  tests pass (33), the bake meets step 4's times; the error is 16 % at 31 links on average, a budget of 64, the most a texel
  may keep. Left to agree with the user: whether 16 % stands, or the coarsening is to be worked on further (it, not the
  filter or the rays, makes the error). Agreed with the user, 2026-12-17: 16 % stands.

### 4. Probe sites and the baked data

- [x] **Probe sites** in `Editor/TexelLinkedGiProbes.cs`: per room on a 1 m grid, dropped inside geometry; 2,048 rays over
  the sphere on the CPU's tree, filtered as a texel's; links with the mean direction of their rays, carried through the
  merges with the weights (`TexelLinkedGiLinks.Finish`'s moments); the sky's patterns and a 16 × 16 map of how far each site sees.
- [x] **Data** in `Runtime/TexelLinkedGiData.cs`, version 5: links per block of 64 texels, slot by slot, each 8 bytes (node,
  weight, opening path); child nodes with their shares; probes; packed with deflate behind a header ("TLGZ"). A hash per
  room and the exterior (`TexelLinkedGiBaker.RoomHashes`), and a warning in the volume naming the rooms whose scene no
  longer matches. Sections per room, and links per 8 × 8 tile delta-coded, are left to step 17 (Bake Changes), where they
  pay.
- [x] **Bake** in `Editor/TexelLinkedGiBaker.cs` and `Editor/TexelLinkedGiVolumeEditor.cs`: Bake in the Editor's updates
  (`TexelLinkedGiBakeJob.cs`) with Unity's progress bar and Cancel, the CPU's work on worker threads, half the cores, the
  time of each stage in the summary, the GPU's candidates compacted before they are read back.
- [x] **Publishing:** the inputs hashed when the bake starts and checked again before anything is written; the file written
  aside, read back and checked, then put in place (`WriteChecked`), so that a bake that fails keeps the last one.
- [x] **Editor cache** of decoded data across Play mode in `TexelLinkedGiVolume`, keyed by the asset's hash.
- [x] **Reference bakes:** `scripts/TexelLinkedGiBakeReference.cs`: a full bake written to `Logs/TexelLinkedGiReference/<scene>`,
  with its texels, links, file size, bytes read back and seconds by stage.
- [x] **Tests** in `Tests/Editor/TexelLinkedGiDataTests.cs`: `ADataFileReadsBackAsWritten`; `ACutOffFileIsRefused`;
  `AProbeInAGlowingClosedRoomSeesOnlyTheRoom` (a closed 3 m room glowing everywhere, on the CPU: L0 within 4 %, L1 under
  5 % of it); `AFailedWriteKeepsTheLastBake`; `ChangedInputsAreNotPublished`.
- [x] **Done when** the tests pass, the clone bakes in under 5 s and three copies of it in under 15 s with under 200 MB read
  back, and no Editor frame takes more than 0.5 s during a bake.

## Phase 2: the runtime

### 5. One layer on the GPU, and the Lit copy

- [x] **Runtime** in `Runtime/TexelLinkedGiRuntime.cs` and `Runtime/Resources/TexelLinkedGi/TexelLinkedGiUpdate.compute`: one
  layer's direct light (emission, sky, and the lights through the visibility maps until step 6), outgoing, pyramid, gather
  over each block's link slots (marked links at openness 1), straight into the light texture, padding. At most eight storage
  buffers per kernel. The decoded arrays are not kept once uploaded (the Editor keeps them across Play mode); a lost light
  texture is made again and cleared in the next update, whose gather fills it; nothing is allocated per update. Buffers
  per room come with step 17.
- [x] **Shader** `Shaders/TexelLinkedGiLit.shader` with `ShaderLibrary/TexelLinkedGiLit.hlsl`: URP Lit 17.7 copied, its changes
  marked `Texel Linked GI`; the keyword `_TEXEL_LINKED_GI`; `centroid` through `ShaderLibrary/TexelLinkedGiLitForwardPass.hlsl`
  (after Baked GI's); Reflections Follow Light, a volume setting, on by default.
- [x] **Tests** in `Tests/Editor/TexelLinkedGiRuntimeTests.cs` (GPU, on two rooms and a closed room rather than the clone,
  to keep them short): `TheGpuMatchesTheCpuSolver` (emission only, within 1 % after 30 updates); `EachUpdateAddsOneBounce`;
  `TheSkyLightsOnlyWhatSeesIt`; `TheLitCopyReadsTheLightTexture` (a view rendered at two lights, the difference read back);
  `ALostLightTextureComesBack`; `AnUpdateAllocatesNothing` (the update as recorded; the light search every 30 updates
  allocates its array).
- [x] **Done when** the tests pass and the clone, lit by its sky and glowing surfaces, renders in the Editor with
  `Texel Linked GI/Lit`.

### 16. Contact occlusion

Moved into the core; after step 5. The method from Traced Surface GI (`Editor/TracedGiContactOcclusion.compute` and its
design, Contact occlusion), the storage from Baked GI (`Editor/BakedGiContactOcclusion.compute`, `BakedGiAo` in
`ShaderLibrary/BakedGiLit.hlsl`, the pages in `Runtime/BakedGiVolume.cs`).

- [x] **Bake** (`Editor/TexelLinkedGiContactOcclusion.cs`, `CSOcclusion` in `TexelLinkedGiTrace.compute`): per texel 4 × 4
  values from 8 × 8 subsamples, 256 cosine-weighted rays each, as long as the Occlusion Radius (12 cm), a hit at distance t
  blocking by 1 − t / radius, on the GPU, 16,384 points an Editor update; buried subsamples left out, a value with no seen
  subsample taking the mean of its nearest seen ones; padding pixels stretch their texel's edge. The file holds a block per
  pixel with occlusion (as Baked GI's); the volume cuts them into pages, a page per 8 × 8 block of the light texture near any
  occlusion, and a table of a word per block (`Runtime/TexelLinkedGiOcclusion.cs`). Without the GPU the bake has none.
- [x] **Shader:** one table read and one bilinear fetch; Occlusion Strength (a power, 2); the GTAO paper's multi-bounce fit by
  albedo; multiplied into the surface's occlusion through a wrapper of URP's `CreateAmbientOcclusionFactor`, which then
  takes the smaller of it and URP's SSAO; Occlusion On Direct Light (0.5) through wrappers of `MainLightShadow` and
  `AdditionalLightShadow`; Contact Occlusion, a volume setting that switches it off and skips the fetch.
- [x] **Tests** in `Tests/Editor/TexelLinkedGiOcclusionTests.cs`: `TheFloorBesideAWallDarkensTowardsIt` (every floor point in
  front of a wall within 0.05 of an integral over the hemisphere at its distance); `PagedOcclusionReadsAsTheDenseTextureDoes`
  (Baked GI's); `AnOpenBlockTakesNoPage`; `ABrightCornerIsLighterThanADarkOne` (rendered, against the fit);
  `ProbeReadersAreNotDarkened`. `WithSsaoOnTheDarkerWins` is left out: URP sets its SSAO keyword per camera from its
  renderer feature, so a test cannot set the occlusion texture; the smaller of the two is URP's own code.
- [x] **Done when** the tests pass, the clone's corners and its table's legs show narrow contact shading at 12 cm and
  strength 2, and the pages' bytes are in the performance log. Its cost per pixel is measured in step 13, on Quest in step 13b.

### 6. Direct light drawn from each light

- [x] **Drawing:** the bake's GI mesh (`Editor/TexelLinkedGiGiMesh.cs`: static triangles with atlas pixel coordinates, a
  receiver flag and the triangle's normal, data version 7); `Runtime/Resources/TexelLinkedGi/TexelLinkedGiTexelId.shader`
  (a front face of a receiver writes its pixel, the light through it, the area it covers and where in its pixel it lands; a
  back face or a blocker writes none and still hides what lies behind); six cube faces of 128 × 128 for a point light, one
  view for a spot, an orthographic view of up to 2,048 for a directional light; URP's range fade and spot cone. Lights
  come from `Runtime/TexelLinkedGiLights.cs`' `Source`s, times the Indirect Multiplier. Cookies ignored.
- [x] **Scatter** (`CSInject`, `CSPushDown`, `CSDirect` in `TexelLinkedGiUpdate.compute`, `Runtime/TexelLinkedGiInjection.cs`):
  fixed-point atomic adds; at the texels' size split bilinearly over the four pixels around where it lands, only among
  texels on one side of anything standing on the surface, light on a split texel's other side to the texels there
  (`TexelLinkedGiData.TexelSides`); larger footprints to the pyramid node of their size, pushed down by area; divided by
  area, times the light's colour. The visibility maps stay in the data for the CPU solver's spot light only (leftover:
  remove them with it).
- [x] **Split texels reported:** the bake warns of texels straddling a wall standing on their surface, with where they are
  (since 2026-12-18 by step 1's Check Geometry); the design's Geometry that suits it says how to build for none.
- [x] **Tests** in `Tests/Editor/TexelLinkedGiInjectionTests.cs`, on small scenes rather than the clone:
  `APointLightInAClosedRoomInjectsAllItsLight` (within 1 % of 4π times the intensity); `ASpotSweptOverAFloorInjectsTheSameEveryFrame`
  (100 positions, under 1 %); `ALightBehindAWallInjectsNothingBeyondIt` (a closed room, and a single-sided wall);
  `NoLightCrossesAThinWallStandingOnATexelEdge` and `NoLightCrossesAThinWallThroughTexels` (each fails with its rule
  switched off); `AFloorRunningUnderAWallIsReported`; `InjectionMatchesUrpsLightOnAPlane` (2 %);
  `TheSunThroughAWindowLandsOnTheFloor`.
- [x] **Done when** the tests pass and the clone's lamps and sun bounce as Baked GI's Rooms shows them, judged on renders of
  the same views side by side: they do, except where its floors run under its walls (step 1, What was checked first); and a
  spot light on the camera bounces as in Traced Surface GI's Rooms, room for room.

### 7. Lights, sky and glow in one light map

Barringer's part 3, "cache the input of lights that are not moving": step 7 first built a layer per source, with the sky as
four patterns and switch fades, and was reworked to this, simpler and with one gather an update however many sources change.

- [x] **Light map** (`Runtime/TexelLinkedGiRuntime.cs`, `TexelLinkedGiUpdate.compute`): each light's direct light drawn in
  white when it is added or moves and kept (`DrawnLight`); their sum in their colours made again (`CSAddDirect`) when one is
  switched, dimmed or recoloured by more than 1 %; the sky read by the gather from the ambient probe; emission groups
  (`Runtime/TexelLinkedGiEmission.cs`, the top 16 bits of a texel's emission) scaled in `CSOutgoing`. Any change bounces the
  light again, a fixed 64 updates until step 8, and a settled light dispatches nothing. `TexelLinkedGiLights` reads the
  scene's lights into it. Texels lie in order of room, with each room's reach (`RoomFirst`, `RoomReach`), for step 8.
- [x] **Nothing baked of the light:** the runtime starts dark and bounces the light in over its first updates (data
  version 10; version 9 had stored a settled light, removed: this is realtime GI).
- [x] **Tests** in `Tests/Editor/TexelLinkedGiLightMapTests.cs`: `ASwitchedLightsBounceBuildsUpOverTheUpdates` (the first
  bounce at once, the rest over the updates, nothing drawn); `NothingIsDispatchedOnceSettled`; `TheSkysLightFollowsTheSky`;
  `AMovedLightIsDrawnAgain`; `TheLightConvergesWithinTwelveUpdatesOfLoading`.
- [x] **Done when** the tests pass: they do, with the rest of the suite (62). The Rooms sample, rebaked (2.3 MB), renders as
  at step 6, with fainter lines at its walls' feet.

## Phase 3: Barringer's part 3

### 8. Visible rooms first, and settling

His "update only the visible modules and their inputs; other modules at other rates, staggered", and a bounce that stops
once the light no longer changes, in place of step 7's fixed 64 bounces.

- [x] **Visible rooms** in `Runtime/TexelLinkedGiScheduler.cs` (which rooms gather) and `Runtime/TexelLinkedGiView.cs` (which rooms
  the cameras see: through open openings in the frustum, both eyes, several cameras together; walls are not tested). The volume
  keeps the rooms' boxes since this step: one baked before gathers every room until it is baked again. A room skipped keeps
  its last light, by a flag per room that the gather and the filter read.
- [x] **Changed from the step as first written:** the hidden rooms gather every fourth update only until the rooms in view have
  settled, then every update. At a quarter of the rate to the end they settled four times later, and the rooms in view were
  gathered all that while: 64 updates after a switch, against 20 with every room in every update.
- [x] **Settling:** each texel's change in its last gather, in the spare 16 bits of its incoming light, reduced per room by
  `CSRoomLight` with the room's mean and read back with it; a room under 0.5 % of its mean for two gathers in a row has settled.
  The mean counts as at least 1 % of the brightest the room has been since it last settled, as a light switched off fades by
  the same share for ever. `SettleBounces` stays as a ceiling.
- [x] **Tests** in `Tests/Editor/TexelLinkedGiSchedulerTests.cs`: the four first planned, and
  `AHiddenRoomHardlyProlongsTheBounce`, `TheRoomsARoomInViewGetsItsLightFromUpdateWithIt` and
  `ACameraSeesTheRoomsThroughOpenDoorsInItsView`.
- [x] **Done when** the tests pass (all 80), and in the sample the flashlight's bounce follows it in the rooms in view as it did at
  step 7: it is the same, to a hundredth of a percent. On the sample the visible rooms save little, as most rooms light one in
  view (performance log, 2026-12-18); settling saves most of the updates after a change.
  A budget of link reads and drawn faces per frame waits until step 13 shows it is needed.

### 9. Doors

His form factors per input module, modulated at runtime: here the links whose rays crossed an opening, read times its
openness. Checked against the code and the sample on 2026-12-18, after step 8; corrected below.

- [x] **Runtime:** openness per opening in a buffer, set from `TexelLinkedGiOpening.Open`; a marked link reads its sender times the
  openness of each opening it crossed, and the sky through an opening likewise; a door's leaf drawn into the lights' views as a
  blocker at every angle; a change of openness bounces the light again, by step 8's rules like any other change.
- [x] **Leaves lit by their rooms:** each room's mean bounce light read back from the GPU, and each leaf given it as its own
  light probe, each face its room's; without it a shut leaf glowed with the sky's ambient light in a dark room.
- [x] **Sample:** the Rooms sample's door script (`Samples~/Rooms/Scripts/RoomsDoor.cs`) sets `Open` as its door swings.
- [x] **Tests** in `TexelLinkedGiDoorTests.cs`, on rooms built in code: `AShutDoorKeepsALampsLightInItsRoom`,
  `AnOpenDoorChangesNothing`, `AHalfOpenDoorLiesBetweenShutAndOpen`, `LightThroughTwoDoorsNeedsBoth`,
  `AShutFrontDoorShutsOutTheSky`, `ADoorFadesTheLightThroughItsSwing`, and two of the leaves' light. Their bar for a shut door is
  2 %, not the 1 % first planned: about 1 % comes round it by reveal texels that straddle the door. The sample has none of
  it: each of its lights alone gives the room behind a shut door nothing.
- [x] **The sample's doors fade smoothly:** over the 0.8 s swing, leaf and all, the largest step of a room's mean light is 4.5 % of its
  brightest at 30 FPS and 2.0 % at 72. (An even fade at 30 FPS is 4.2 % a frame, so a faster door or a lower rate passes 5 %.)
- [x] **The shut leaf's bounce,** without the face charts first planned (step 1): `Runtime/TexelLinkedGiLeaves.cs`. A link that crossed
  a door of its own texel's room also reads, times 1 − openness, that room's mean light, direct and bounced, times the leaf's
  albedo. `CSRoomLight` works it out with the rooms' means, an opening a thread, into a table per room and opening that the gather reads
  in place of the openness (8 storage buffers each, WebGPU's limit). Two things differ from the step as corrected:
  - A ray through a front door ends at the sky, which is no node, so such texels get one link more when the data is loaded.
  - The leaf's albedo is worked out by the bake, its base map's mean included, and kept by the volume: one baked before sends
    nothing back until it is baked again.
  - Worked out anew for every gather it cost 0.017 to 0.026 ms, outside the noise; it now follows the rooms' light as that is read back, or
    every fourth gather, and the cost is within the noise (performance log, 2026-12-18).
  - Not covered: a second door's leaf seen through a first opening, and light falling unevenly on the leaf.
- [x] **Lights that are off are not drawn** until they are switched on.
- [x] **Tests:** `AShutDoorBouncesItsRoomsLight` (a door to a second room and one to the outside: the light near it within 5 % of a
  wall's in the doorway), `AnOpenLeafSendsNothing`, `ALightThatIsOffIsDrawnOnceItIsOn`.
- [x] **Done when** the new tests pass with the rest (84), and the swing in the sample still steps under 5 % at 30 FPS: 4.4 %.

### 9b. Quest 3: is it feasible? (done: yes)

The goal of this step was only to see whether the whole approach is feasible on a Quest 3 before building the rest of it.

- [x] **Measured** on the Rooms sample, one copy of 9,478 texels, with `scripts/quest-texel-linked-gi-bench.ps1` at 640 MHz
  ([performance log](../texel-linked-realtime-gi/performance.md), 2026-12-18): the flashlight's whole update takes 0.45 ms, under the
  0.6 ms it may take, of which the gather is 0.13 ms; nothing is dispatched while nothing changes.
- [x] **Decided** (2026-12-18): it is feasible, so the work goes on with the remaining steps. What still misses its target, a
  door's swing and the cost per pixel, is in step 13b. More copies and other link formats were not needed to decide: step 14b.

## Phase 4: run it and measure it on a PC

### 11. The Rooms sample in the demo

Checked against the demo and the three Rooms scenes on 2026-12-18, after step 9; corrected below. The package's sample and the script go
in commits of their own.

- [x] A Demo Catalog entry ("Rooms, texel linked GI"), first in the catalogue so the demo starts on it, then **Demo > Write
  Build Scene List**.
- [x] **Runs in Play mode** in the Editor with no errors logged, on its own: the lamps switched off, the flashlight on and both doors swung, the
  light settling after each. With the demo's player added (Bootstrap open beside it) it starts and settles without errors too.
- [x] **The flashlight follows the player:** `FlashlightToggle.cs` hangs it under the main camera, at the offset it has in the scene, also when
  another camera takes over, as the demo's player does. Checked in Play mode, beside Bootstrap and on its own: the player moved
  0.5 m and turned 40 degrees, the flashlight with it, drawn and bounced again. The Quest bench
  (`TexelLinkedGiBench.cs`) puts it back on the scene's own camera, so its cases stay those of the performance log; not run since.
- **Skipped (2026-12-19), by the user: the comparison** with Baked GI's and Traced Surface GI's Rooms, as two of the GI systems are to be removed. If one is wanted later: this sample's
  sun has intensity 3 and Indirect Multiplier 5, the other two 1 and 1, so set it to theirs first.

### 13. Costs on a PC

Checked against the code and what steps 8 and 9 measured on 2026-12-18; corrected below. The dev laptop was not at hand, so it ran on the desktop PC
(GTX 1080).

- [x] **Cost script** `scripts/TexelLinkedGiCost.cs`, which prints the log's entry: every stage by itself, the whole update in six cases,
  on one, two and four copies of the sample; per pixel the light, Reflections Follow Light and contact occlusion; and the CPU time of the
  volume's methods. Changed from the step as first written:
  - **Repeated, not marked:** a dispatch takes about 0.01 ms, so each stage is recorded many times and waited for, as in steps 8 and 9.
  - **The stages added since:** the sky through the openings, the rooms' mean light and doorways, the filter and the padding.
  - **Two rows to judge by:** a blit the package does not touch, for the drift, and a dispatch that does nothing, for the floor.
- [x] **Method:** one session, every other round in reverse order, the GPU's clock recorded. Given another commit's kernels, the script measures both
  in the same rounds; the same kernels against themselves differ by up to 7 %.
- [x] **Player check** on Windows, `scripts/TexelLinkedGiPlayerProbe.cs`, built in a disposable project of its own, as the open Editor builds
  for Android: the first enable, a disable and enable, a lost light texture, and the scene unloaded and loaded again give the same light and picture.
- [x] **Done when** the entries are in the performance log (2026-12-18 16:03), with what each stage costs while the flashlight moves (0.28 ms in all)
  and that nothing is dispatched while nothing changes. Quest 3 waits for step 13b, on another computer.

## Phase 5: Barringer's optimizations, kept if they pay

Each is measured with step 13's script and kept only if it pays.

### 14. Shared links (not kept)

Checked on 2026-12-18 by counting on the sample's bake before building anything: the step could not reach its own bar, so it was not built.

- [x] **Counted** with `scripts/TexelLinkedGiSharedLinks.cs`: groups of 2 × 2 texels sharing links that vary by less than τ. At τ = 20 % the links fall by
  9.5 %, not the 30 % asked for, and the slots a gather walks rise by 11.5 %; from 2 to 10 % it is 1.0 to 3.5 %. Seams were not looked for, as nothing was built.
- [x] **Decided:** not kept (performance log, 2026-12-18 16:15). Neighbours' links differ by the budget's coarsening, a texel at a time, and
  not by what they see, so a group coarsened together is the form worth trying: step 14b.
- [x] **Counted again on Playground 2** (step 11b), as one sample of small box rooms had decided it: 13.7 % fewer links at 20 %, and 8.7 % more slots. Still not
  kept. Count again on a scene of another kind, if one comes: `scripts/TexelLinkedGiSharedLinks.cs` takes any open scene's bake.
- [x] **Found on the way:** `TexelLinkedGiLinkError` had failed since step 7; mended, with a test. The links' error is 14 % now, 16 % when it was agreed.

### 14b. More texels, and the link format

Left from step 9b, for when a larger scene's update takes more than its 0.6 ms on Quest 3.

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

### 15. Projected receivers and proxies

- [ ] The second UV stream of **Projected** renderers, into their room's receivers; proxies never drawn. Measure the texels
  saved on the clone's table, cabinet and door and window trims, and compare the light on them. **Keep** if texels fall by a quarter with no visible change.

### 18. Far rooms

- [ ] Rooms beyond the camera room's input set gather at coarse levels only. **Keep** if the clone's exterior and farthest
  rooms update for less with no visible change.

## Phase 6: documentation

- [ ] `Docs/GUIDE.md`: a Texel Linked GI section (rooms, openings, doors, the volume, lights, emission groups, baking).
  `Docs/SCRIPTING.md`: setting `Open`, an emission group's `Scale`. The package's README.
- [ ] `AGENTS.md`: the package table, the files that mirror each other (the compute and its runtime, the Lit copy and its
  HLSL), the Lit copy's marked lines and the URP functions it replaces (`InitializeBakedGI`, `TransformLightmapUV`, the
  wrappers of `MainLightShadow` and `AdditionalLightShadow`), rebaking the samples. `README.md`: both tables.
  `Docs/PLAN.md`: what the player sees.
- [ ] The design's Current state brought up to date; the steps left in Later moved to a plan of their own, and this plan
  and its links removed.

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

## Later: improvements from the other packages, one at a time

Not part of the work above. Each is taken up on its own when asked for, after the steps above, measured, and kept only if
it pays.

### 10. Probes and moving objects

Checked against the code on 2026-12-18; corrected below.

- [x] **Sites' light on the GPU** (`CSProbes`, `Runtime/TexelLinkedGiProbesRuntime.cs`): SH L1 gathered through the links the bake had stored since step 4,
  after each bounce while anything reads them.
- [x] **Found in the check: the bake did not know which opening a site saw the sky through,** so a shut door would not have kept it out. That sky is now links of its own,
  to no node, with their openings (data version 11; both scenes baked again).
- [x] **Readers** (`Runtime/TexelLinkedGiReaders.cs`, `CSReaders`): renderers with `Texel Linked GI/Lit` without texels, skinned ones too, each the sites of its room around it, by
  distance and by whether they see it; its Anchor Override is used if it has one. Worked out again only when it moves or a door it stands beside does. Outdoors there are
  no sites, and it keeps URP's ambient probe.
- [x] **Changed: through an opening the two rooms are blended** over half a metre on each side, by how far its door stands open. A reader in one room or the
  other, as first written, would have jumped at the door.
- [x] **Shader:** the probe read by user value, with Geomerics' non-linear L1, which never goes below zero.
- [x] **Tests** in `Tests/Editor/TexelLinkedGiReaderTests.cs`: `AReaderInAGlowingRoomGetsTheRoomsLight`, `ALampedRoomsLightComesFromItsLitSide`,
  `AReaderCarriedThroughADoorChangesSmoothly` (no step over 5 % at a brisk walk), `AShutDoorKeepsTheOtherRoomsLightAndTheSkyFromAReader`,
  `AShutFrontDoorShutsTheSkyOutOfTheProbes`, `AnObjectIsFoundFollowedAndLetGo`, `NothingIsWorkedOutWhileNothingMoves`; and the shader's read in
  `TheLitCopyReadsTheLightTexture`.
- [x] **Done when** the tests pass (93), and Playground 2's objects take their rooms' light: they do, 113 of them from 384 sites. Costs: performance log, 2026-12-18 17:14.
- [ ] **Other shaders** (an animal's own) through `LightProbeUsage.CustomProvided`, read back, the L1 band scaled to stay non-negative. Nothing in the demo needs it yet:
  until then they keep URP's ambient probe.
- [ ] **Blockers** (optional): renderers on a chosen rendering layer drawn into the direct light's targets.

### 11b. Playground 2's GI Selector

A demo commit of its own. Playground 2 is where the GI packages are compared, through the GI Selector ([its plan](gi-selector.md)). Checked
against the code and the scene on 2026-12-18; corrected below.

- [x] **The choice:** `TexelLinkedGi` last in `GiSelector.Solution`, so that saved choices keep their numbers; its volume beside the other four;
  Baked GI stays the one the scene is saved with. **Demo > Add GI Selector** adds a missing solution to a selector that is there already.
- [x] **Without step 12:** procedural surfaces get generated textures with `Texel Linked GI/Lit`, as they do for Traced Surface GI. The per pixel
  shaders wait for step 12.
- [x] **Its own texel sizes,** 25 cm inside and 1 m outside, not the other solutions' 50 cm: at 50 cm the pillow, the cabin's chair and the cellar's
  posts got no texels, and the light at the walls' feet ran twice as wide.
- [x] **Rooms and openings** from the Room Shells (`RoomShellEditor.StateTexelLinked`, also a button), without making their walls again, so that no
  other bake goes stale; the cabin's are in its prefab. The house has no shell and is stated by hand: two rooms, the doorway between them, the
  window, and a front doorway of two halves, as its door fills only one.
- [x] **Doors:** `DoorOpening.cs` sets an opening's `Open` from the starter kit's `Door`, beside `RoomDoorLight`, for the cabin, the cellar and the house.
- [x] **Found and mended:** a receiver counted as outdoors by the middles of its triangles, so the floor that runs on under the house took the exterior's 1 m texels.
  Any part of a triangle in a room counts now (`AFloorRunningOnUnderARoomTakesTheRoomsTexelSize`).
- [x] **Done when** `scripts/CheckGiSelector.cs` passes for all six choices, and Play mode logs no errors with it selected: they do, and the cellar's light
  follows its door, 0.22 shut, 30 open and 0.22 shut again. Baked: 43,202 texels in 29.5 s (performance log, 2026-12-18 16:54).
- [ ] **Bake from the selector:** waits for the selector's own plan, section 2, as for the other solutions; until then, Bake on the volume.

**Problems seen there, noted and not fixed.** They were seen in renders at a fixed exposure, without the game's auto exposure, which makes bright parts look worse than in play:
judge each one live before mending it. The user sees light leaks live too, left for later.

- [x] **What has no texels was lit by the sky,** white in a dark room: everything that moves, static meshes without lightmap UVs (the barrels), and static ones too
  small for 2 × 2 texels. The probes of step 10 give it its room's light.
- [x] **Light leaks** along the house's ceiling edges, at the foot of its front wall and above its window and doorway: bright lines up to a texel wide, where
  the level's floor and the roof run on over or under its walls. Probably the light texture's filter mixing the texels on both sides of a wall (step 1, What was
  checked first). Mended by cutting the floor, roof and all the house's walls
  (Cut At Rooms): most of it gone in Play mode, by the user (2026-12-18).
- [x] **An open door,** white in renders at a fixed exposure, is not too bright in play with auto exposure (tested live by the user, 2026-12-18): nothing to mend now. For the record,
  a leaf's faces take the light of the two rooms by their direction alone, however far it has turned (`TexelLinkedGiDoors.Light`).
- [x] **White lines on a shut door between a dark room and daylight,** along the gaps between its boards and round its lock plate (the cellar door, seen by the user in Play mode). The cause is
  `TexelLinkedGiDoors.Probe`: a leaf's light goes from one room's to the other's in a straight line by the direction a surface faces. Read from the cellar door: 0.22 facing the cellar, 87 at 15 degrees
  off it, 2,555 sideways, 5,109 outdoors. So a normal map's slope in a gap, or a plate's side, takes hundreds to thousands of times the cellar's light. The house's front door has it too. Mended (2026-12-18): the Lit shader
  takes the light of the side of the leaf's middle plane a point is on, whichever way it faces (`_TexelLinkedGiLeaf`, `TexelLinkedGiDoors.PanelOf` and `MiddlePlane`). An open leaf's broad sides take what they
  took before. Pixels over ten times the picture's median at the cellar door, from inside: 2.7 %, then none.
- [x] **The web** (2026-12-18): a release web build of Playground 2 runs with Texel Linked GI in Chrome on a GTX 1080, without an error. It took two mends: the bake is
  unpacked in C# (`TexelLinkedGiInflate`), as `DeflateStream` traps there; and the build kept the GI Selector's unsaved materials, 269 of 285 renderers', which left
  them magenta (`GiMaterials`, `LostMaterials`). Not tried: a phone, walking through the house there, and the update's cost there.
- [ ] **Check Geometry misses faces of one room too close in UV1:** the wall above the house's window had two bright patches and no warning, as the light came from the
  window's own sunlit head, which counts as the same room. Cutting the wall ended them in Playground 2, as it lays UV1 out anew with more space.
- [ ] **Outdoor faces narrower than a texel show black** at the exterior's 1 m: a texel none of whose four sample points is free is dropped, and the nearest is too
  far to copy. Cut pieces are spared it (step 1); any other outdoor mesh with narrow faces is not.
- [ ] **The light texture's border copies across a wall** at a surface's outer corner: `MapPixels` takes the diagonal texel before the one straight beside it.
  One texel on each end of a wall that stands at the edge of the surface's rect.
- [ ] **A bright patch** on a log of the cabin's east wall, beside the bookshelf. Cause not looked for.
- [ ] **Dark gaps between the cabin's logs,** and a black side on its bed, where Baked GI has light. Cause not looked for.
- [x] **Objects without texels cost most of an update in Playground 2** (2026-12-19): each went through every site of its room twice, the second time for a room that counts only beside an opening. Left out
  where it has no share: 0.12 to 0.07 ms for 64 of them (performance log, 00:23). It still grows with the sites of a room; a grid to look the nearest up in would end that, if a larger room needs it.
- [ ] **The light hardly ever settles:** 4,234 bounces in 4,301 frames of Play mode with the doors shut. Probably the candles, which flicker every frame, and the sky.
  Every room then gathers at full cost, also those the flicker does not reach. Not measured.

### 12. Procedural Materials

Needs only the Lit copy (step 5); in Procedural Materials commits.

- [ ] **Siblings:** `<Name> Lit Texel Linked GI.shader` for every per pixel type, `Cached Lit Texel Linked GI.shader`, and
  `Surface Template{, Height, Maps} Texel Linked GI.mat`. `ProceduralSurface`'s Baked GI and Radiosity ticks become one choice
  (Traced GI, Baked GI, Radiosity, Texel Linked GI), with old scenes migrated; `ProceduralTextureCache` keyed by it;
  `packages/procedural-materials/AGENTS.md` and `Docs/procedural-materials/design.md` updated.
- [ ] **Tests:** `ThePerPixelShadersCompile` with the new siblings; a test that each sibling differs from its Baked GI one in
  the package only, as `TheBakedGiSiblingDiffersOnlyInThePackage`; `AnOldSurfaceKeepsItsGiChoice`.

### 13b. Quest 3

- [x] **Measured** with `scripts/quest-texel-linked-gi-bench.ps1`, the Rooms sample and, with `-Scene Playground2`, Playground 2 (performance log, 2026-12-18 and 2026-12-19 00:40). Beside
  Baked GI in Playground 2 too (2026-12-19 01:25). Not beside the other GI packages' Rooms: the user skips comparisons with what is to be removed. Beside Traced Surface GI it is still asked for, before that package goes (below, "Traced Surface GI can be removed after it").
- [x] **Edge pixels placed without `centroid`** (2026-12-19), in this package and Baked GI alike, on Vulkan only: 2 to 4 ms a frame less here, 5 to 7 in Baked GI (performance log, 04:25). Direct3D and the web keep `centroid`, so
  neither needs a higher shader target. Specular anti-aliasing was looked at too: the specks are not highlights.
- [ ] **Edge pixels without `centroid` on the web and the desktop** (asked by the user, 2026-12-19; for later). Both keep `centroid` now. The web first: WebGPU's `sample_mask` gives the same coverage and its four samples lie at
  the same places, but whether Unity translates `SV_Coverage` to it is not known; then the same picture, and the frame time in the Quest's browser and on a phone. Direct3D 12 needs shader target 5.0, and a PC
  probably pays little for `centroid`: measure, and change it only for a gain. Baked GI alike, and Procedural Materials' solid pass with it.
- **Baked GI's `centroid` is on `main` since pull request 58** (2026-12-14), so `main` gets the 5 to 7 ms back on Quest 3 when this branch is merged, or sooner if commit `5c47018` goes there by itself (not tried).
- [ ] **Playground 2 holds 72 Hz as played:** 85 FPS at the front door and 77 inside. A swinging cabin door takes it to 71 to 72 inside (its candle, below).
- [ ] **Baked GI's pixels cost 2.5 to 3 ms more than this package's,** its shadow masks and fill only about 1 ms of it. Not looked into; worth it if Baked GI stays.
- [ ] **The update is 0.87 ms there,** against 0.6: the gather 0.35, the objects without texels 0.17, adding up the lights 0.12, the probes 0.10. To try: every other frame while only candles flicker.
- [ ] **The update runs once for every context that renders, not once a frame** (`TexelLinkedGiVolume.OnBeginContextRendering`, whose comment says otherwise): auto exposure's metering camera,
  every 8 frames and the 3 its readback takes, makes it 12 times in 11 frames in Playground 2. Run it once a frame.
- [ ] **A ball in Playground 2's north room is black** on Quest 3, with Baked GI too. Probably its reflection probe, which nothing fills with this GI chosen (Reflection probes captured by this package).
- [ ] **URP's GTAO,** for comparison only, not part of the package: the clone on Quest 3 and the laptop with URP's Screen
  Space Ambient Occlusion in GTAO mode on and off, with and without the baked contact occlusion. Record its GPU time, and
  whether its temporal filter ghosts as the head moves.
- [ ] **Player checks** on Quest 3 and WebGPU, as step 13's on Windows.
- [x] **A door swing draws only what the door can change** (2026-12-19). Changed from the step as first written, which left lights out by their rooms: in Playground 2's cabin, the dearest case, every lamp stands
  in the door's own room. Instead each light keeps its light from outside the box the leaf moves in, and only that part of its views is drawn again (`Runtime/TexelLinkedGiRedraw.cs`), with the same light to the last
  bit. The cabin's door: 3.9 to 2.1 to 2.8 ms an update on Quest 3, 64 to 69 FPS inside and 72 to 78 at the start (performance log, 12:12).
- [x] **A light's view draws only the geometry in it** (2026-12-19; `Runtime/TexelLinkedGiBlocks.cs`). By blocks of triangles and the light's range, not by rooms as first planned: the cabin alone holds three fifths of Playground 2's triangles.
  The same light to the last bit. A quarter of a candle's drawing is left on a PC, but on Quest 3 nine tenths are (performance log, 13:07).
- [x] **A lamp's views in one render pass** (2026-12-19). Kept, but it is not why the cabin's candle is dear: 0.12 ms less an update while its door swings on Quest 3, 1.80 ms in place of 1.92 (performance log, 14:10).
- [ ] **The cabin's candle still costs its door 0.6 ms an update** on Quest 3, 0.48 of it drawing, and 4 to 5 FPS: 71 to 72 inside, 76 with its Indirect Multiplier at 0. Neither passes, geometry nor pixels explain it. If it matters: draw a lamp every other frame while
  a door swings, which halves it whatever the cause; or find the cause with the headset's profiler.
- [ ] **What else misses so far** (performance log, 2026-12-18): the frame misses 72 Hz, by the pixels and not the
  update. Reading the light takes 2.3 ms: contact occlusion 0.9 to 1.2 ms, the light 0.9 to 1.0 ms, Reflections Follow Light 0.3 to
  0.5 ms. Not optimized yet. The Quest build drops the Low soft shadow variants the Mobile
  quality asks for, so its shadows are hard; kept for now, to be fixed
  later ([rendering plan](rendering-performance.md), R4e).
- [ ] **Probes** (step 10) add 0.075 ms to a bounce on a PC with 112 objects and 222 sites, as much as 68 % of one that has none. On Quest 3 they add 0.13 ms there and 0.28 ms in
  Playground 2, a third of its update. To try: only the rooms that hold an object, or every other bounce.
- [ ] **On the CPU,** the rooms in view are found every frame, also while nothing changes and nothing reads them: more than half of the volume's
  0.07 ms then, on a PC (step 13).
- [ ] **Done when** the clone holds 72 Hz on Quest 3 with the flashlight moving, the GI costs at most 0.6 ms while it moves
  and nothing while nothing changes, and a door swing at most 1 ms a frame. Otherwise record what misses, and what a CPU version
  of the update (the design's alternatives) would save.

### 17. Bake Changes

- [ ] Room sections baked again when their hash changes, the cache keyed by the package's own source files too and a clean
  bake when they cannot be read (Baked GI's solver fingerprint, pull request 64); Preview Changes lists what would be traced.
  **Tests:** a change in one room bakes that room and the rooms linking into it, and nothing else; the result equals a full
  bake byte for byte; `AChangedBakerBakesClean`.

### 19. Unity's lightmap slot

Needs steps 5 and 7. Traced Surface GI tried this on its Rooms sample in the Editor (its design: Standard URP instead of the Lit
copy), and the light matched its Lit copy pixel for pixel; what is left is Vulkan, Quest and builds. The Procedural Materials
part is in Procedural Materials commits.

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

### 20. Occluders on moving objects

Needs steps 10 and 16.

- [ ] `Runtime/TexelLinkedGiOccluder.cs`: a capsule or up to four spheres on a moving object. Each frame the volume puts the
  occluders nearest the camera (at most 16) in a buffer, and sets a bit in the user value of the renderers within their
  reach; the Lit copy darkens those renderers' indirect light by (r / d)² · cos φ per sphere, a capsule counting as a sphere
  at its segment's nearest point, out to three radii.
- [ ] **Tests:** `ASphereAboveAFloorDarkensItAsItsShare` (within 5 % of (r / d)² · cos φ on a plane);
  `NothingBeyondThreeRadiiIsDarkened`; `RenderersOutOfReachSkipTheOccluders` (their bit clear); `AnOccluderMovingAwayClearsItsBits`.
- [ ] **Keep** if the clone's balls, and an animal added to it, read as standing on its floor, and four of them in view add
  under 0.2 ms to a frame on Quest 3 (measured as in step 13b).

