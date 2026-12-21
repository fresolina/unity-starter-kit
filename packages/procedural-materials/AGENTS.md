# Agent instructions: Procedural Materials (`com.acurati.procedural-materials`)

For work on this package's generators and shaders: how to add a surface type, and how to make it cheap. The repository's
[AGENTS.md](../../AGENTS.md) holds here too (style, statics, commits, how to measure and log performance, the shaders that
mirror other packages'). The design, with its reasons, is in [design.md](../../Docs/procedural-materials/design.md); what
things cost, measured, in [performance.md](../../Docs/procedural-materials/performance.md).

## Every surface type has a per pixel shader

A type is drawn two ways: **baked** into textures (`SurfaceGenerator.ShaderResource`) and **per pixel**, worked out in every
pixel (`PixelShaderResource`). **Always write both, and the per pixel one in the same change as the generator.** A generator
without one is unfinished: its baked texture goes soft when the camera comes close and repeats every tile, which a per pixel
surface does not. Keep the baked shader as well. A headset cannot afford per pixel (on a Quest 3 a view of per pixel bricks,
wood or tiles cost four to nine times the baked textures), so a game there bakes with `ProceduralTextureCache.CacheTextures`,
and a Procedural Surface with a **Template** is baked too.

What a per pixel shader is made of, in the shape of Hearth Ash's (read it first: it applies every rule below):

- `ShaderLibrary/ProceduralMaterials<Name>Surface.hlsl`: the surface function
  `InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface)`, with UVs in tiles of `Pattern.TileSize`, as the
  baked texture has them.
- `Runtime/Resources/ProceduralMaterials/<Name> Lit.shader` and `<Name> Lit Baked GI.shader`. `ProceduralTextureCache` loads the
  second by that name when **Baked GI** is ticked, and throws when it is missing. The second is the first with an optional
  SubShader before the plain one, which reads Baked GI's light, as the repository's AGENTS.md says. Diff the `Ash` ones to see what differs, and change the two together. The values a shader reads are declared in
  `DT_MATERIAL_VALUES`, or the SRP Batcher leaves its materials out.
- In the generator: `PixelShaderResource`, `PixelShaderReadsDetail => false`, `MeanColour` (what the surface fades to from
  afar) and the values both shaders read, set in `SetProperties`. `Version` is for the baked texture: raise it when the baked
  result changes, not for a change to the per pixel shader alone.
- `ProceduralMaterialsLightmapReflections.hlsl` holds a copy of URP's `GlobalIllumination`, for surfaces with a lightmap: redo it on a URP upgrade, together with the keywords in
  `ProceduralMaterialsLitKeywords.hlsl`. Its rule is Texel Linked GI's, in `TexelLinkedGiLit.hlsl`: change the two together.
- The same look as the baked texture in kind, not in every pixel: the pieces, edges and colours the surface is known for, sharp
  at any distance. The Gallery's **Cache textures** checkbox shows the same wall baked: look at both.

Switch **Per Pixel** on on the new type's ready types in `Runtime/Types`, or the shader is not seen.

## A per pixel shader reads no texture

Work everything out in the pixel: no detail or grain texture (`PixelShaderReadsDetail => false`, no `GrainShaderResource`), no
table of random numbers, no field texture baked from the generator. A texture there is a low resolution picture that goes
blurry as the camera comes closer, and a table's slants show; both were tried on Hearth Ash and thrown out. Gradients and
lerps between computed values are fine. Detail that looks like a zoomed in image up close is not: it has to go on, down to the
size of a pixel (`DtFastFbmReach` and `DtFastDots` below).

Do not run the baked generator's shader in the pixel: 41 to 45 ms a screen. A per pixel shader is written for the pixel. It
works out the layout (which piece, how far to its edge, its colour and tilt) and adds grain with a few cheap octaves.

Bricks, wood, tiles and rubble stone are older and do not follow this yet: they read the shared `_Detail` texture (the stone
its `_Grain` as well) and use the baked textures' noise. Rework one in the way below when you next change it.

## A per pixel shader filters its own detail

A texture is filtered by its mipmaps. A surface worked out in the pixel is sampled once per pixel, so a feature smaller than about two
pixels blinks as it crosses the pixel centres when the camera moves: it **shimmers**. The shader has to do what the mipmaps would, with
`reach`, the metres across a pixel (from `ddx` and `ddy` of the position in metres, as the ash does):

- **Widen a feature by the pixel and keep its area, not its contrast.** A speck far smaller than a pixel fades with its area and spreads
  over about a pixel: it does not stay at full strength as a point. That is `DtFastDots` (a blur of 0.8 pixel). Specks sampled as points
  were the main source of the ash's shimmer: it halved, 3.6 to 1.8, with this.
- **Relief too small to see is roughness, not a normal.** Pits that tilt the normal by 45 degrees and glints that raise the smoothness
  are sparkles on a dark surface, where the specular is most of what the eye sees. Before the specks were filtered, a constant
  smoothness took 40 % off the charcoal's shimmer and a flat normal 60 %. Their strength now follows the filtered specks, and what is
  left of them is halved (relief 0.0008 to 0.0004 m, the glints' smoothness 0.3 to 0.15): from 0.5 m that took the charcoal's shimmer from
  3.8 to 2.7 on its own.
- **Octaves of noise fade out by their size in pixels** (`DtFastFbmReach`: dropped under a cell of a pixel and a half, in full from
  four). They made no difference to the ash's shimmer at the distances tried.
- **Edges still crawl:** a piece's outline, a thin glowing crack, an ember. A ramp one or two pixels wide moves over the pixels by 10 to
  30 levels, and ramps of two and three times as wide did not lower the measure, nor did taking the specks' heights out of the slope.
  A flat normal took half off what was left on the charcoal (3.0 to 1.6), so its slope (from `ddx` of the height, which is the same for
  each 2 x 2 pixels) is a part of it: an analytic slope at a piece's edge, from the direction to the border, is the next thing to try. MSAA does
  not help, as it smooths only the edges of triangles. Temporal anti-aliasing (URP's camera option, in place of MSAA) averages them as
  the test below does; it was not tried here.

What the library's later types taught:

- **A regular pattern is box filtered, not faded late.** Weave's checker is integrated over the pixel's width, each axis by its
  own width, and then holds its mean at any distance with no moire. Rings and writing fade to their mean well before two
  pixels a line, their relief first.
- **A normal from `ddx` and `ddy` is the first suspect** where features are a few pixels wide (threads, needles, blades,
  gravel): flatten the slope sooner, `/ (1 + k * max(reach - r0, 0))` with a large `k`, and sooner still for steps (scales,
  plates).
- **Fine clutter shimmers less when covered wider and pulled toward the mean:** grass and needles are filtered over 1.1 to 1.7
  pixels, not 0.8, and their colour goes to the mean as the pixel grows.

Measure it with `scripts/Shimmer.cs` (its header says how): it renders a pose of the gallery several times with the projection shifted by a
fraction of a pixel, and reports how much each pixel varies, the *shimmer*, and how much the mean picture holds, the *detail*. Run it from about
0.5 m, 1.7 m and 2.5 m, over a region inside the surface, before and after. **Switch the stages off one at a time** to find the one that
shimmers: the first guess, the finest octaves of grain, was wrong. Look at the picture of the variation it writes before you read the
numbers: the first version of the script measured the wrong part of the picture, and the picture showed it. A plain colour on a flat
normal measures 0.5, which is the floor to read a surface against. What the filtering did to Hearth Ash, shimmer over the region and on
the charcoal alone, before and after:

| from | before | after |
| --- | --- | --- |
| 0.5 m | 2.2, charcoal 5.9 | 1.4, charcoal 2.7 |
| 1.7 m | 3.6, charcoal 6.6 | 1.8, charcoal 2.8 |
| 2.5 m | 4.2, charcoal 5.7 | 2.6, charcoal 3.5 |

Filtering costs detail: the mean picture of the ash holds a third less (3.1 against 4.7 at 1.7 m), mostly strength that sub pixel
specks had too much of. Specks a few pixels across look as before, and the cost did not move (3.64 against 3.63 ms a screen).

## Making it cheap

Hearth Ash, the dearest per pixel surface so far, went from 10.3 ms a screen to 3.7 (1080p, the dev laptop's AMD integrated
GPU, where URP Lit is 0.5 and a per pixel plank floor 2.0) by the steps below. Aim at the plank floor's cost. The steps and
their numbers are in the performance log, 2026-12-15.

1. **Find where the time goes before you cut.** Replace one stage at a time by a constant, in one session, and read the
   saving (the savings overlap). On the ash the layout (Voronoi, lumps, edges) was 4.6 of the 10.3 ms, the finest octaves of
   grain 1.8, the mounds 1.3, the embers 1.0 and the specks 0.9; the normal from `ddx` and `ddy` cost nothing. With every stage
   replaced by a constant it still cost 2.3: drawing and lighting a surface with a normal map is the floor.
2. **Hash on floats.** On the laptop's GPU a 32 bit integer multiply runs at a quarter of the rate of a float one. Use
   `ProceduralMaterialsFastNoise.hlsl` (`DtFast*`), not `ProceduralMaterialsNoise.hlsl`, which is the baked textures' and hashes
   integers. `DtFastChain` (the cell, salt and seed make one number, which two squarings spread) was a tenth cheaper than a hash
   of three components and is as even up to 640 cells across. Past that a float cannot tell cells apart: use `DtFast1Fine` and
   `DtFastNoiseFine`. Never `sin` for random numbers: it differs between GPUs.
3. **One hash, several values; one lattice, several fields.** `DtFast2` and `DtFast3` spread one hash into two and three values.
   Fields with cells of one size (the mottling and a second field) take their values from one lattice, `DtFastNoise2`:
   hashing a noise's four corners is most of its cost. Wrap a cell once, by a compare (`DtWrapOnce`), not with `%`.
4. **Large smooth fields from a few sine waves, not octaves of noise.** Ten waves with a whole number of cycles over the tile
   (so that it repeats), spread in direction and size, gave the ash's lumps for less than three octaves of hashed noise
   (`AshWaves`). A sum of waves shows as stripes in a finer field: use noise for those.
5. **A Voronoi layout in one pass over nine points.** Keep the nine points round the pixel (their places, values and
   distances), take the nearest, and the nearest border is the closest bisector to another of the same nine: a border near the
   pixel is always to one of them. A second search around the nearest point hashes cells again, costs more and can miss a
   border. What lies across a border matters only near it (within a few millimetres and a pixel): look only there.
   A second scatter for fine cracks is not worth it: charred wood's hairline splits cost 0.5 ms as one, and nothing to speak
   of as a tapered line to a cell, placed by one hash and kept inside its cell.
6. **Octaves as far as the eye can tell.** `DtFastFbmReach` stops where a cell is under a pixel and a half and fades the octave
   before it in, so that there is detail at the size of a pixel and a far view costs less. `DtFastDots` makes round specks from
   one hash a cell, kept inside the cell so that no neighbour is read, and filtered as described above: use it for grain that noise
   makes soft. Leave out an octave you cannot see: the ash's finest octave of mottling went, 4 % cheaper.
7. **The normal from the slope of the height** across the pixel's neighbours (`ddx`, `ddy`, as `ProceduralMaterialsAshSurface.hlsl`
   does) is free, where three evaluations of the height are not. Its edges are two pixels soft. Where a pixel is wider than the
   pieces, fade the surface to its mean colour and the slope to nothing (`far` in the ash).
8. **Work only where it shows,** behind `[branch]`: a crack's width where two pieces of charcoal meet, the charcoal's noise where
   there is charcoal, the embers where something glows, the specks while the pixel is small. A branch that no pixel of a wave
   takes costs nothing, and one that some take costs its whole body for all of them: put no branch round work most pixels need.

What the natural surfaces (ground, bark, moss, cloth) taught:

- **One thing to a cell, kept inside it,** costs one hash. Every layer that reads neighbouring cells, and every further Voronoi
  scatter, is about 0.5 ms a screen.
- **Dense strands (grass, needles) from turned grids** (`DtFastStrands`): long cells with one blade in each, a few layers at
  different angles, moved by noise. They do not repeat with the tile.
- **A feature behind a switch goes behind its own `[branch]`** (gravel, water, roots), so that a type without it pays nothing.
- **The budget:** most types are at or under twice the plank floor a screen. A surface made of thousands of small objects
  lands near 3 ms; the performance log says which.

If it cannot be made cheaper without losing quality, offer a **Quality** High/Low setting rather than lower the look for
everyone. Hearth Ash's Low (fewer octaves, the nearest border among the points already worked out) was only 8 % cheaper, so it
was not kept: a second compiled variant and a setting for 8 % is not worth it.

### What did not pay

Tried on the ash, each within the 0.15 ms by which runs of a session differ, so do not spend time on them again: the grain's
octave loop unrolled, or with its first octaves outside the loop and the finer ones behind one branch; the crack, the charcoal
and the embers written without branches; the cell wraps of the layout done once an axis; more than two fields on one lattice.
Not possible: `ddx_fine` and `ddy_fine`, a slope for each row and column and not for each 2 x 2 pixels, do not compile under the
shaders' `#pragma target 3.5`.

What helps one path can hurt another. A compare and a subtraction for the cell wrap helped the per pixel shader and made the
baked textures slower, so the baked noise went back to a division. After a change to `ProceduralMaterialsNoise.hlsl` or
`ProceduralMaterialsShapes.hlsl`, which the baked generators share, read the generating costs too: `scripts/compare-cost.sh` prints
both.

## Measuring

As in the repository's AGENTS.md, Performance checks: `scripts/compare-cost.sh <commit-before> "<what changed>"` measures the
current commit, the one before and the current again in one session, and prints the entry for the log. What is particular to
surfaces:

- **Keep the references in the run:** URP Lit, which shows the GPU's drift (the same GPU read it 0.5 and 1.5 in one day), a per
  pixel plank floor (`Oak Floor`) and the type's own baked textures. Add the type's cases with `EXTRA_FRAME` and `EXTRA_GEN`.
- **A surface fills the screen,** and `TextureCost` throws if a pixel is left over. Cost follows the share of the view a surface
  covers: a hearth that fills a tenth of it costs about a tenth of what a whole screen of it does.
- **Measure close and far.** A case name alone shows one tile across the whole screen, 0.4 to 0.7 mm a pixel: the closest view,
  where every octave is worked out. `Name@2` shows the surface at its true size 2 m away. The ash cost 3.4 to 3.8 ms from 5 m to
  0.4 m: nearly the same.
- **Runs of a session differ by about 0.15 ms and the GPU drifts by up to a factor of two.** Only before, after and before again
  in one session counts, and the references must not have moved. A change that is not beyond both is not a result: say so, and
  keep no restructuring for it.
- **Check what the benchmark does before you explain a number.** A finding that a branch nobody takes still costs was wrong: the
  pixels were 0.7 mm across and did take the finer octaves.
- **A script that reads the GPU back must not hold a full-size readback per measurement.** An `AsyncGPUReadback.Request` of the
  1080p target keeps its 8 MB until the script returns: 1,920 of them filled the GPU's 16 GB, Direct3D 12 removed the device and
  the Editor crashed. `TextureCost.Wait` blits to one pixel first. Do likewise.

## Checking the look

An optimization that changes the look is not an optimization. Render the same views before and after (close, over and from
above, the same sun) and diff them: **under 1/255 on average, with no pixel more than 16 levels off and 3 to 4 at worst,** is
not visible, which is how the ash's finest octave of mottling went. A change that moves the random numbers (another hash or
salts) puts every piece somewhere else, so the pictures cannot be compared pixel by pixel: compare the shares of dark pixels and
of embers, the mean and the spread, and look. And look at it moving: a change to the detail or the gloss is also run through
`scripts/Shimmer.cs`.

While iterating, run only the type's own tests (`unity command "test run" --mode editor --filter AshGenerator`); run the
package's whole assembly before the commit (`--filter Acurati.ProceduralMaterials.Tests.Editor --filter-type Assembly`). The tests
`ThePerPixelShadersCompile` compiles each generator's per pixel shader and its Baked GI sibling, and fails for a new generator without
one; `TheBakedGiSiblingDiffersOnlyInThePackage` holds the two files together.

To look at a type on its own, and at its baked textures the same way, `scripts/Shimmer.cs`, `Shimmer.Type("<name>", metres, ...)`, draws
a floor of it in an empty scene and saves the picture and the variation.

## When a type is added or changed

Update the library's table in design.md and, for a change of design, the section it belongs to; the lists of types in
README.md; the Gallery; the cost script's cases (`scripts/TextureCost.cs`) when a stage or a case is new; and the log, with a
measurement, in the same series of commits. A change to this package is a commit of its own, apart from other packages'.
