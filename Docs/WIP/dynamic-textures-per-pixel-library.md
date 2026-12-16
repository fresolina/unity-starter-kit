# Per pixel shaders for the rest of the Dynamic Textures library

Goal: every surface type of `com.acurati.dynamic-textures` has a per pixel shader as well as its baked textures, as the
package's [AGENTS.md](../../packages/dynamic-textures/AGENTS.md) says every new type must. Eighteen library types are baked
only; bricks, wood, tiles, rubble stone and hearth ash have one. A baked type goes soft when the camera comes close and
repeats every tile; a per pixel one does neither. The baked shaders stay (a Quest cannot afford per pixel, and a Template
bakes).

Start at P0, then take the next unchecked type in the order below. One type is one commit of its own (`feat: Dynamic
Textures: per pixel <name>`), with its documentation, so a release note says which types gained it. Not in this plan:
bricks, wood, tiles and rubble stone still read the shared `_Detail` texture; AGENTS.md says to rework one when next
touched. Remove this file when P5 is done, and fix incoming links.

## The steps every type goes through (T)

Copy these under the type, as written, when starting it. Hearth Ash is the model: `DynamicTexturesAshSurface.hlsl`,
`Ash Lit.shader`, `Ash Lit Baked GI.shader`, `AshGenerator.cs`.

- [ ] **T1 Read the baked shader** (`Runtime/Resources/DynamicTextures/<Name>.shader`) and the generator, and list what the
  surface is made of: layout (pieces and their borders), colour variation, grain, features at one size and features that
  scatter, the maps it writes (normal, smoothness, metal, emission, height). Decide for each part whether it is worked out
  exactly (layout), as filtered noise (grain), or left to fade to the mean colour from a distance.
- [ ] **T2 Surface function** in `ShaderLibrary/DynamicTextures<Name>Surface.hlsl`: `InitializeStandardLitSurfaceData` with UVs
  in tiles, `reach` from `ddx`/`ddy`, a `far` fade to `MeanColour` and the slope to nothing, the normal from `ddx`/`ddy` of the
  height. No texture, no table (`PixelShaderReadsDetail => false`). Use `DynamicTexturesFastNoise.hlsl` (`DtFast*`), never `sin`
  for random numbers. Work only where it shows (`[branch]`).
- [ ] **T3 Filter what is under a pixel:** every speck, pit, glint, thin line and periodic pattern is widened by `reach` and keeps
  its area, not its contrast (`DtFastDots`); relief too small to see becomes roughness, not a normal; a pattern with a pitch under
  two pixels fades to its mean (moire).
- [ ] **T4 Shaders and generator:** `<Name> Lit.shader` (optional Traced Surface GI SubShader first, then the plain one, with the
  values in `DT_MATERIAL_VALUES`), `<Name> Lit Baked GI.shader` (diff against the Traced one: only the package names differ),
  and in the generator `PixelShaderResource`, `PixelShaderReadsDetail => false`, `MeanColour`, and the values in `SetProperties`.
  Leave `Version` alone unless the baked result changes.
  Set `_perPixel: 1` on the type's ready types in `Runtime/Types`: a baked only type has it off.
- [ ] **T5 Check it compiles and is the same kind of surface:** the type's tests and `ThePerPixelShadersCompile`; the Gallery
  (a type with a per pixel shader is drawn per pixel by default) with **Cache textures** on and off, side by side, from 0.4 m,
  2 m and 10 m; **Baked GI** ticked once. Test without Traced Surface GI by changing its name in the shaders for a while.
- [ ] **T6 Cost:** add the type's cases to `scripts/TextureCost.cs` if they are not there, then
  `EXTRA_FRAME='"<Name>","<Name> baked","Oak Floor","<Name>@2","<Name>@0.4"' scripts/compare-cost.sh <commit-before> "<what>"`.
  Budget: **at most twice the plank floor** (about 4 ms a screen on the dev laptop's GPU, 1080p). Over it: profile by replacing one
  stage at a time by a constant, apply the AGENTS.md rules, and if it still does not fit, offer a Quality High/Low flag, or record
  in design.md why the type is dear and where it should be used. Log the entry with its verdict sentence.
- [ ] **T7 Shimmer:** `scripts/Shimmer.cs` (`Shimmer.Type`) from 0.7 m, 1.7 m and 3 m; read the picture of the
  variation first. Accept when the variation is no more than the baked textures' (`"<Name> baked"`) at each distance. Fix what shimmers by T3 before moving on.
- [ ] **T8 Documents:** the type's row in design.md's library table and, when a design rule came out of it, the section it
  belongs to; the list of types in the package's README.md; remove the type from the list of baked only types in AGENTS.md
  and from `LegacyBakedOnly` in P0.4; the performance log; commit with the tests of the whole assembly passing.

## P0 Shared groundwork (before the first type)

- [x] **P0.1 The Voronoi layout as a library function.** The ash's nine point scatter with its nearest border is in
  `DynamicTexturesAshSurface.hlsl`. Move it into `ShaderLibrary/DynamicTexturesFastShapes.hlsl` when the second type needs
  it (Char), parameterised by cell size and a stretch. Done when Ash looks the same (the diff in AGENTS.md's Checking the
  look) and `compare-cost.sh` shows no change for Hearth Ash.
- [ ] **P0.2 Other shared pieces, written by the first type that needs them, kept in `DynamicTexturesFastShapes.hlsl`:** the
  slope of a border from the direction to it (an analytic normal at a piece's edge, instead of `ddx` of the height: the
  one open idea for the ash's remaining outline shimmer; **declined for now, 2026-12-16**); periodic lines and rings filtered by `reach` (Pottery, Weave, Log); oriented
  scattered objects, one per cell (needles, leaves, blades, hairs: Forest Floor, Grass, Weave).
- [x] **P0.3 A test that the Baked GI sibling exists and differs from the Traced Surface GI SubShader only in the package
  names**, so that eighteen more pairs cannot drift. `DynamicTextureCache` throws when a sibling is missing, and
  `ThePerPixelShadersCompile` does not compile it.
- [x] **P0.4 `LegacyBakedOnly` in the tests:** a list of the generators without a per pixel shader (the eighteen at the start).
  `ThePerPixelShadersCompile` stops passing for a generator without `PixelShaderResource` that is not on the list, so a new
  type cannot be added baked only. Each type below removes its name; the list is empty at the end, and goes.
- [x] **P0.5 The cost and shimmer cases:** `scripts/TextureCost.cs` takes a type's name for its per pixel and baked cases;
  `scripts/Shimmer.cs` has `Shimmer.Type(name, metres, ...)`, a floor of any type on its own, baked too, so no pose per type is
  needed.

## The order, and what is particular to each type

Easy and valuable first; each phase teaches what the next one uses.

### P1 Pieces with borders (the ash's layout)

- [x] **Charred Logs** (`CharGenerator`, 99 lines). Closest to the ash: charcoal cracked into blocks, ash, embers in the cracks,
  with an emission map. Reuse the ash's blocks, cracks and embers. Size S. Sets P0.1. Done 2026-12-16; cost in the log.
- [x] **Sooty Stone** (`SootGenerator`, 90). Stonework blackened by smoke, trails up the wall, glossy creosote. Take the block
  layout of the rubble stone's per pixel shader and put the soot over it; the gloss of creosote is a smoothness that
  must not sparkle (T3). Size S.
- [x] **Flagstones** (`FlagstoneGenerator`, 140). Split slabs worn flat, grit in the joints, damp and moss. A Voronoi layout
  with joints; moss as filtered noise. Size M.
- [x] **Granite, Cave Rock** (`RockGenerator`, 164, height range of 10 cm). Rock broken along planes: boulders, outcrops. Planes
  as cell borders with ridged noise; the relief is large, so the slope from `ddx` carries it, and the far fade must keep
  the silhouette of the planes. Takes **Own UVs**. Size M.

### P2 Walls and props, little structure

- [x] **Plaster** (`PlasterGenerator`, 93). Wall plaster, cracks and stains. Thin cracks are the shimmer risk: widen by `reach` and
  dim by coverage. Size S.
- [x] **Worn Leather** (`LeatherGenerator`, 125). A pebbled grain (cells of a millimetre or two: under a pixel from 1 m, so the
  grain fades to its mean), folds where the hide bends, tops rubbed pale. Own UVs. Size M.
- [x] **Glazed Pottery, Terracotta** (`PotteryGenerator`, 118). Throwing rings along U (periodic: filter by `reach`), glaze that
  pools in the grooves, drips, crazing (thin lines), iron specks. Own UVs. Size M.
- [x] **Wrought Iron, Rusty Iron** (`IronGenerator`, 178). The one with a **metal map**: the shader writes `surface.metallic`,
  and bare metal against rust must not flicker in the specular (smoothness filtered, T3). Hammer marks, rust patches. Size M.
- [x] **Aged Paper** (`PaperGenerator`, 138). One sheet on a mesh's UVs from 0 to 1, with folds, stains and lines of ink. Ink
  lines under a pixel fade to a grey; the sheet does not repeat, so `far` needs no tiling. Own UVs. Size M.

### P3 Periodic and stretched structure (moire and shimmer are the risk)

- [x] **Burlap Sacking** (`WeaveGenerator`, 126). Threads over and under, open gaps, loose fibres. Threads are periodic: from
  two pixels a thread they must fade to the weave's mean, or the surface moires. Hairs are the scattered, oriented objects of
  P0.2. Own UVs. Size M.
- [x] **Logs** (`LogGenerator`, 184). Cut end with rings, side with grain, bark edge; two layouts
  (`CutEnd`). Rings are periodic in the distance from the centre: filter as the pottery's. Size L.
- [x] **Pine Bark, Spruce Bark** (`BarkGenerator`, 159, height ±1.5 cm). Plates parted by furrows, lichen: Voronoi cells
  stretched along the grain, furrows as borders, lichen as filtered dots. Size M.
- [x] **Birch Bark** (`BirchBarkGenerator`, 153). White paper with lenticels (short dark dashes: scattered oriented objects) and
  peeling strips. Size M.

### P4 Ground: many small objects, the dearest

These cover the most screen and are seen close, so they gain most, and they are the likeliest to miss the budget (T6): plan a
Quality flag for them from the start, and measure each at 0.4 m and 2 m.

- [x] **Moss** (`MossGenerator`, 93, Own UVs). Cushions of dots over noise. Size S.
- [x] **Snow** (`SnowGenerator`, 123, ±4 cm). Drifts, wind ripples, a crust that glints (the glints are exactly what shimmered on the
  charcoal: filtered, and as roughness), what fell from the trees. Size M.
- [ ] **Dirt Path, Mud, Gravel, Rooted Earth** (`EarthGenerator`, 288). Four features behind switches: trodden soil, standing water
  (a smooth, flat, dark surface), loose stones, roots. One `[branch]` for each, so a plain path pays for none. Size L.
- [ ] **Grass** (`GrassGenerator`, 202). Tufts of curved blades from above, dry blades, clover. Thin objects: the worst case for
  shimmer; blades are scattered oriented objects with coverage filtered by `reach`, fading to the mean colour early. Size L.
- [ ] **Forest Floor** (`ForestFloorGenerator`, 300). Soil under needles, leaves, twigs, cones and moss: layers of scattered
  oriented objects. The dearest: layers get their own `[branch]`, and a Quality flag is likely. Size L.

## P5 Close

- [ ] Every name is off `LegacyBakedOnly`, which is deleted; `ThePerPixelShadersCompile` has no "only baked" pass left.
- [ ] AGENTS.md of the package: the sentence about types that predate the rule is gone; what the later types taught (the
  filters that worked, the budget they met or missed, the Quality flags) is added to Making it cheap and Filtering.
- [ ] design.md says every surface type has a per pixel shader; `Docs/GUIDE.md` and `Docs/PLAN.md` are checked for Per Pixel and
  for "baked only" statements; the Gallery's bays show every type per pixel.
- [ ] One measurement of all types together in the performance log: each type per pixel, at 2 m, next to the plank floor and
  its own baked textures; the Gallery's frame time with every bay per pixel.
- [ ] The whole assembly's tests pass; this file is deleted and links to it are fixed.

## Decisions to make on the way (record each in design.md)

- A type that cannot meet the budget even with a Quality flag: ship it per pixel with the cost written down, or leave the type
  baked only with the reason (the rule says always; an exception needs a sentence and a name on the list).
- Whether the ash's analytic border slope (P0.2) becomes the rule for all layouts, once measured on two types.
- Whether bricks, wood, tiles and rubble stone are reworked to read no texture after this, for the same quality up close.
