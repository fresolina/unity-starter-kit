# Procedural Materials performance log

Until 2026-12-19 the scene now called Playground was Playground 2, which the entries call it; their Playground is an older scene that is gone.

Ordered by measurement date, oldest first. Entries come from `scripts/compare-cost.sh` (see "Performance checks" in `AGENTS.md`). Earlier measurements are in
[the design document](design.md), Per pixel and On a Quest 3.

## 2026-12-13: summary of the first entries (rubble stone to moss)

The original entries had absolute times from separate sessions, with no before and after in one run and no saved script,
so they could not be compared or repeated. Only their ratios are kept, all on the dev laptop, Editor, Direct3D 12:

- A per pixel surface costs about 1.8 times a plain URP Lit in frame time (Cellar Stone 0.41, Red Brick 0.39, URP Lit
  0.22 ms a screen); baked surfaces cost about 1.1 times (0.25). Stone's own grain texture and noise-drawn grain added
  about 5 % to per pixel stone.
- Generating: Cellar Stone and Cellar Earth about the same as Red Brick at 2048 x 2048; the 1024 x 1024 types (clay
  chinking, plaid wool, linen, woven rug, moss) about 0.4 times Red Brick; Weathered Log (2048 x 1024) 0.8 times, Log End
  0.2 to 0.3 times.
- Memory: 2.7 MB compressed for a 1024 x 1024 type, 10.7 MB for a brick type, 5.3 MB for Weathered Log, 0.7 MB for Log End.

## 2026-12-15 10:30: metal and emission maps, and a library of surface types

Dev laptop (AMD Radeon integrated), Editor, Direct3D 12, "Desktop" quality level, build target Windows, 1920 x 1080, with
`scripts/TextureCost.cs`. One session, one run after another: the commit with the pottery surface (`a30de29`: the maps and
every ready type after them), the commit before the maps (`ee433f8`), and the first again. Only types that both have can
be compared.

_Frame:_ 4 and 24 wall-filling quads on top of each other, drawn back to front so that every layer is shaded, each with the
material. The time of `Camera.Render` and a one pixel readback, the difference divided by 20; the cases in random order,
median of 15 rounds. ms a screen:

|                         | After | Before | After again |
| ----------------------- | ----- | ------ | ----------- |
| URP Lit, no textures    | 0.54  | 0.50   | 0.51        |
| Red Brick, per pixel    | 1.37  | 1.30   | 1.32        |
| Red Brick, baked        | 0.85  | 0.82   | 0.84        |
| Cellar Stone, per pixel | 1.63  | 1.55   | 1.58        |
| Moss, baked             | 0.75  | 0.72   | 0.74        |

_Generating_ a type's baked textures all at once, then a one pixel readback to wait for the GPU; the types in random order,
best / median of 9 rounds after one to warm up. ms:

|              | After       | Before      | After again |
| ------------ | ----------- | ----------- | ----------- |
| Red Brick    | 73.9 / 82.0 | 79.0 / 81.5 | 72.0 / 79.7 |
| Moss         | 31.4 / 39.5 | 32.5 / 40.3 | 31.7 / 39.5 |
| Cellar Stone | 113 / 115   | 113 / 120   | 113 / 118   |

The types that existed before the maps cost what they did, in frame and in generating: the frame times differ by as much as
URP Lit's, which the package does not touch, and the generating times by less than the rounds do.

_A type with a map of its own_ generates in 11 to 17 ms more than one of the same size without (the third target, its
mipmaps and its BC7) and takes 1.3 MB more (4.0 MB against 2.7 MB for 1024 x 1024). Drawn, it costs a pixel no more: in a
run of its own, not interleaved with the above (URP Lit read 0.61 in it), Wrought Iron (a metal map) 0.86 ms a screen and
Hearth Ash (an emission map) 0.85, against 0.90 for Worn Leather and 0.89 for Red Brick baked.

_Generating the ready types of the library_, with their memory, compressed with mipmaps; Red Brick in the same runs 75 to
80 ms best (10.7 MB). All are baked only. ms, best / median of 7 or 9 rounds:

| Types                                                                                        | Texels      | MB   | ms, best / median      |
| -------------------------------------------------------------------------------------------- | ----------- | ---- | ---------------------- |
| Burlap Sacking, Sooty Stone, Aged Paper, Glazed Pottery (Terracotta, the same), Worn Leather | 1024 x 1024 | 2.7  | 32 / 36 to 41 / 45     |
| Wrought Iron, Rusty Iron (metal map), Charred Logs, Hearth Ash (emission map)                | 1024 x 1024 | 4.0  | 48 / 52 to 56 / 58     |
| Pine Bark, Spruce Bark, Birch Bark, Rotten Timber                                            | 1024 x 2048 | 5.3  | 50 / 54 to 64 / 73     |
| Snow, Dirt Path, Mud                                                                         | 2048 x 2048 | 10.7 | 85 / 93 to 106 / 115   |
| Forest Floor, Gravel, Rooted Earth, Flagstones                                               | 2048 x 2048 | 10.7 | 114 / 121 to 130 / 137 |
| Granite, Cave Rock                                                                           | 2048 x 2048 | 10.7 | 134 / 143 to 143 / 147 |
| Grass                                                                                        | 2048 x 2048 | 10.7 | 237 / 240              |

Grass takes twice as long as the next, once, when its textures are first asked for: each texel tests the blades of the
nine tufts round it. Not measured on a Quest or the web, and no frame time for the ready types other than the three
named above: they are drawn as any other baked texture.

## 2026-12-15 12:57 to 14:47: summary of the first entries of per pixel Hearth Ash

Six entries from one afternoon, each on a shader that has since changed, so only their ratios are kept. Dev laptop, Editor,
Direct3D 12, a layer that fills a 1920 x 1080 view, ms a screen, in the GPU state where URP Lit reads about 0.5:

- Reading a field texture (the lumps, mounds and hot patches) and the shared detail texture, it cost 3.95 ms: five times its
  baked textures (0.7) and two and a half times Cellar Stone per pixel (1.6). Without them, from a lookup table of random
  numbers, 5.5 ms; the table's slants showed, so it was replaced by a hash computed in the pixel, with specks and octaves of
  noise down to the size of a pixel: 10 ms (10.4 with four octaves of lumps, 9 with two octaves and each block's own random
  value). That entry said the test screen was far enough for the finest octaves to be left out: it is the closest view, see
  the entry of 16:27.
- Where the 10 ms went (a stage switched off at a time, the savings overlap): the block layout (Voronoi, lumps, edges) 4.6
  of 10.3 ms, the finest grain octaves 1.8, the second pass for the nearest border 1.3, the mounds 1.3, the embers 1.0, the
  noise of the lumps 0.9, the specks 0.9, the cloud noise 0.9, the charcoal's colour 0.4, the normal from `ddx` and `ddy`
  nothing.
- 10.3 to about 6 ms, one change at a time in one session: one integer round less in the hash and each noise cell
  wrapped once 8.6; a hash on floats, as a 32 bit integer multiply runs at a quarter of the rate on this GPU, 7.2; the block
  across the nearest border looked at only within 8.5 mm of it, 7.0; the pieces retuned to the same density, 6.0. A quality
  switch **Low** (the nearest border among the points already worked out, one octave of lumps, five of grain, two of cloud)
  was 8 % cheaper and was not kept: a switch and a second compiled variant for that.
- Against the plank types, all per pixel: 2.0 ms a screen, 1.9 to 2.05 whatever the finish, the paint or the beam layout
  (Oak Floor baked 0.7, Hearth Ash baked 0.7, URP Lit 0.5), so the ash, 7.2, was 3.5 times a plank floor, 4.3 times without
  what drawing any lit surface costs, and eleven times its baked textures. The cost follows the share of the screen a surface
  covers: a hearth that fills a tenth of the view about 0.7 ms, a floor that fills half of it about 1 ms. The script drew
  wood on a plain quad, which has no place in the material, so that every pixel was the same board; it now gives the quads of
  a solid material that place, and the planks cost 4 to 7 % more with it.

## 2026-12-15 16:27: per pixel Hearth Ash optimised toward the plank cost

AMD Radeon(TM) Graphics, Direct3D12, build target StandaloneWindows64, quality level Desktop, Quality 0, 2026-12-15, with
`scripts/compare-cost.sh` (`scripts/TextureCost.cs`). Commits: after `bc7587a` (the shader of `2ceaaef`), before `1e7ed18`,
run in the order after, before, after again. Between them, in the per pixel Hearth Ash shader alone: the nearest border of a
block is looked for among the nine points its nearest point was picked from (`c5a2230`); the lumps of charcoal are ten sine
waves, not three octaves of hashed noise (`7fb28ca`); the hash is two squarings of one number, not a hash of three
components (`8efbd71`); fields with cells of one size share a lattice of hashes (`8897f1b`); the finest octave of the
mottling is left out, a twentieth of its variance, which no pixel of a capture shows by more than 4 of 255 levels
(`2ceaaef`).

Method: *frame* is 4 and 24 wall-filling layers of the material, drawn back to front into 1920 x 1080: the time of
`Camera.Render` and a one pixel readback, the difference divided by 20, median of 15 rounds, cases in random order.
*Generating* is a type's baked textures all at once to a one pixel readback, best / median of 9 rounds. A case with `@` and
metres has its layers that far from the camera and the surface at its true size; the others show one tile of the surface
across the whole layer, so that a pixel is 0.4 to 0.7 mm of surface: the closest view there is, where the finest octaves of
the grain are worked out. (The entries before this said the pixels were about 5 mm across: that is the layer's size over
1920 in the world, and what `Hearth Ash@5` has. The planks' boards are always at their true size, as the place in the
material is in metres.)

Frame, ms a screen:

| case | bc7587a | 1e7ed18 | bc7587a again |
| --- | --- | --- | --- |
| URP Lit | 0.49 | 0.51 | 0.51 |
| Red Brick | 1.30 | 1.29 | 1.34 |
| Red Brick baked | 0.83 | 0.80 | 0.82 |
| Cellar Stone | 1.59 | 1.57 | 1.58 |
| Moss | 0.72 | 0.70 | 0.70 |
| Hearth Ash | 3.80 | 5.83 | 3.59 |
| Hearth Ash baked | 0.68 | 0.69 | 0.70 |
| Oak Floor | 2.00 | 1.99 | 2.04 |
| Oak Floor baked | 0.76 | 0.74 | 0.74 |
| Hearth Ash@5 | 3.41 | 5.75 | 3.41 |
| Hearth Ash@2 | 3.54 | 5.71 | 3.36 |
| Hearth Ash@1 | 3.55 | 5.91 | 3.58 |
| Hearth Ash@0.4 | 3.84 | 6.09 | 3.77 |
| Oak Floor@2 | 2.04 | 2.04 | 2.05 |
| Oak Floor@0.4 | 1.86 | 1.83 | 1.81 |

Generating, ms (best / median):

| type | bc7587a | 1e7ed18 | bc7587a again |
| --- | --- | --- | --- |
| Red Brick | 76 / 81 | 87 / 94 | 75 / 81 |
| Moss | 33 / 38 | 39 / 43 | 32 / 39 |
| Cellar Stone | 112 / 116 | 128 / 131 | 112 / 116 |
| Hearth Ash | 56 / 59 | 66 / 69 | 58 / 63 |

Drift in this session, from URP Lit, which the package does not touch: -4 %. Verdict: per pixel Hearth Ash went from 5.83
to 3.6 to 3.8 ms a screen, 37 % less, beyond the drift and the spread of the rounds, and half of the 7.2 of the entry of 14:47
(the same GPU state). It is 1.8 times a per pixel plank floor (3.7 against 2.0; 2.1 times without the 0.5 of drawing any
lit surface; it was 3.5 and 4.3 times) and 5.4 times its baked textures (0.69). Nothing else moved: the other cases are
within 4 % across the three runs, which is the drift and the spread. Generating the baked types was 14 to 18 % slower in the
middle run, all of them alike, the ones this change cannot touch too (Red Brick 87 against 76 and 75, Moss 39 against 33
and 32, Hearth Ash 66 against 56 and 58): the GPU's state for that work, which URP Lit does not show, not a regression.

Distance: the ash costs about the same wherever it is seen from, 3.4 ms at 5 m, 3.5 at 2 m, 3.6 at 1 m and 3.8 at 0.4 m
(before: 5.75 to 6.09), against 2.0 for the planks at 2 m and 1.8 at 0.4 m: 1.7 to 2.1 times. The finer octaves of grain that come
with the camera add about 0.4 ms; the rest, the block layout, the lattices and the specks, is worked out at any distance.
Past a pixel of 12 mm (about 11 m at this view) the specks drop out, and from 15 mm the surface fades to its mean colour: those
distances were not measured.

Where the rest goes, from a session when the GPU was in a slower state (URP Lit 1.5 against 0.5 here; the ash, which is
arithmetic, moved less than that, from 3.7 to 4.6), a stage replaced by a constant at a time, the savings overlapping, ms a
screen of those 4.6: the grain 0.7, the lumps and the charcoal's work 0.55, the drifts and the embers' mask 0.45, the specks
0.3, the mottling 0.3 (before its finest octave was left out), the nearest border 0.3. With every stage replaced the shader
cost 2.3 (Oak Floor 2.9), which is drawing and lighting a surface with a normal map.

Tried without a gain beyond the ±0.15 ms between runs of a session: the octave loop of the grain unrolled, or with its first
octaves outside the loop and the finer ones behind one branch; the crack, the charcoal and the embers written without
branches; the cell wraps of the block layout done once an axis; every field with cells of one size on one lattice (three
and four values from a hash: 4.6 ms either way in that session). Not usable: sine waves for the mounds and the mottling, which show as
stripes, and the cheap hash for the finest octaves of the grain, whose lattices are past 640 cells across, where it repeats.

Not measured: the planks at 5 m and 1 m, the far fade, Quest, the web.

## 2026-12-15 17:10: per pixel hearth ash filters its specks

AMD Radeon(TM) Graphics, Direct3D12, build target StandaloneWindows64, quality level Desktop, Quality 0, 2026-12-15, with `scripts/compare-cost.sh` (`scripts/TextureCost.cs`). Commits: after `e56ea0e`, before `ca91df8`,
run in the order after, before, after again.

Method: *frame* is 4 and 24 wall-filling layers of the material, drawn back to front into 1920 x 1080: the time of
`Camera.Render` and a one pixel readback, the difference divided by 20, median of 15 rounds, cases in random order.
*Generating* is a type's baked textures all at once to a one pixel readback, best / median of 9 rounds.

Frame, ms a screen:

| case | e56ea0e | ca91df8 | e56ea0e again |
| --- | --- | --- | --- |
| URP Lit | 0.49 | 0.50 | 0.50 |
| Red Brick | 1.31 | 1.32 | 1.31 |
| Red Brick baked | 0.82 | 0.81 | 0.80 |
| Cellar Stone | 1.57 | 1.59 | 1.57 |
| Moss | 0.71 | 0.72 | 0.71 |
| Hearth Ash | 3.67 | 3.63 | 3.64 |
| Hearth Ash baked | 0.68 | 0.70 | 0.68 |
| Oak Floor | 2.01 | 2.05 | 2.07 |
| Hearth Ash@2 | 3.48 | 3.43 | 3.45 |
| Hearth Ash@0.4 | 3.84 | 3.79 | 3.89 |

Generating, ms (best / median):

| type | e56ea0e | ca91df8 | e56ea0e again |
| --- | --- | --- | --- |
| Red Brick | 74 / 86 | 76 / 82 | 75 / 83 |
| Moss | 32 / 42 | 32 / 41 | 32 / 42 |
| Cellar Stone | 113 / 117 | 110 / 119 | 112 / 120 |

Drift in this session, from URP Lit, which the package does not touch: -2 %. Verdict: no change in cost. Per pixel Hearth Ash is 3.67 and 3.64 ms a screen after against 3.63 before, at 2 m 3.48 and 3.45 against 3.43, at 0.4 m 3.84 and 3.89 against 3.79: within the 0.15 ms between runs and the drift. Nothing else moved.

What the change was for, measured with `scripts/Shimmer.cs` (jittered renders; the variation of a pixel in steps of 0 to 255, over the region and on the charcoal alone; a plain colour measures 0.5): from 0.5 m 2.2 and 5.9 before, 1.4 and 2.7 after; from 1.7 m 3.6 and 6.6 before, 1.8 and 2.8 after; from 2.5 m 4.2 and 5.7 before, 2.6 and 3.5 after. The mean picture holds a third less detail at 1.7 m (3.1 against 4.7), mostly strength that specks under a pixel had too much of.

Not measured: Quest, the web.

## 2026-12-16 04:10: per pixel charred logs

AMD Radeon(TM) Graphics, Direct3D12, build target StandaloneWindows64, quality level Desktop, Quality 0, 2026-12-16, with `scripts/compare-cost.sh` (`scripts/TextureCost.cs`). Commits: after `eaa3bf9`, before `c055f55`,
run in the order after, before, after again.

Method: *frame* is 4 and 24 wall-filling layers of the material, drawn back to front into 1920 x 1080: the time of
`Camera.Render` and a one pixel readback, the difference divided by 20, median of 15 rounds, cases in random order.
*Generating* is a type's baked textures all at once to a one pixel readback, best / median of 9 rounds.

Frame, ms a screen:

| case | eaa3bf9 | c055f55 | eaa3bf9 again |
| --- | --- | --- | --- |
| URP Lit | 0.35 | 0.34 | 0.35 |
| Red Brick | 0.97 | 0.94 | 0.96 |
| Red Brick baked | 0.65 | 0.63 | 0.62 |
| Cellar Stone | 1.19 | 1.12 | 1.15 |
| Moss | 0.54 | 0.53 | 0.52 |
| Charred Logs | 2.98 | 0.59 | 2.87 |
| Charred Logs baked | 0.61 | 0.60 | 0.60 |
| Oak Floor | 1.58 | 1.52 | 1.51 |
| Hearth Ash | 2.94 | 2.78 | 2.85 |
| Charred Logs@2 | 2.80 | 0.52 | 2.70 |
| Charred Logs@0.4 | 2.96 | 0.60 | 2.90 |

Generating, ms (best / median):

| type | eaa3bf9 | c055f55 | eaa3bf9 again |
| --- | --- | --- | --- |
| Red Brick | 67 / 72 | 65 / 70 | 65 / 69 |
| Moss | 29 / 33 | 28 / 32 | 29 / 31 |
| Cellar Stone | 89 / 94 | 92 / 98 | 90 / 94 |

Drift in this session, from URP Lit, which the package does not touch: +3 %. Verdict: Charred Logs gained a per pixel shader, 2.98 and 2.87 ms a screen, 1.9 times the per pixel plank floor (Oak Floor) and near Hearth Ash; `c055f55` had none, so its Charred Logs rows are the baked texture. Its first form cost 3.45 ms: a second Voronoi scatter for the hairline splits was 0.5 ms of it, and a line to a cell from one hash replaced it. Nothing else moved: Hearth Ash, whose Voronoi search became a shared function on the way, is 2.94 and 2.85 against 2.78, within the drift and as much as the rows the change does not touch (Red Brick +2 %, Cellar Stone +4 %).

Not measured: Quest, the web.

## 2026-12-16 04:25: per pixel sooty stone, flagstones, granite and cave rock

AMD Radeon(TM) Graphics, Direct3D12, build target StandaloneWindows64, quality level Desktop, Quality 0, 2026-12-16, with `scripts/compare-cost.sh` (`scripts/TextureCost.cs`). Commits: after `f12235f`, before `8b5834c`,
run in the order after, before, after again.

Method: *frame* is 4 and 24 wall-filling layers of the material, drawn back to front into 1920 x 1080: the time of
`Camera.Render` and a one pixel readback, the difference divided by 20, median of 15 rounds, cases in random order.
*Generating* is a type's baked textures all at once to a one pixel readback, best / median of 9 rounds.

Frame, ms a screen:

| case | f12235f | 8b5834c | f12235f again |
| --- | --- | --- | --- |
| URP Lit | 0.36 | 0.36 | 0.35 |
| Red Brick | 1.00 | 0.96 | 0.96 |
| Red Brick baked | 0.65 | 0.65 | 0.62 |
| Cellar Stone | 1.19 | 1.16 | 1.15 |
| Moss | 0.56 | 0.53 | 0.53 |
| Sooty Stone | 3.11 | 0.51 | 3.00 |
| Flagstones | 2.93 | 0.64 | 2.88 |
| Granite | 2.82 | 0.63 | 2.70 |
| Cave Rock | 3.04 | 0.62 | 2.96 |
| Charred Logs | 3.02 | 2.92 | 2.90 |
| Hearth Ash | 2.92 | 2.86 | 2.79 |
| Oak Floor | 1.58 | 1.55 | 1.52 |
| Sooty Stone@2 | 3.02 | 0.59 | 2.94 |
| Flagstones@2 | 2.94 | 0.69 | 2.86 |
| Granite@2 | 2.67 | 0.59 | 2.58 |

Generating, ms (best / median):

| type | f12235f | 8b5834c | f12235f again |
| --- | --- | --- | --- |
| Red Brick | 66 / 72 | 69 / 70 | 66 / 68 |
| Moss | 30 / 36 | 29 / 33 | 27 / 30 |
| Cellar Stone | 91 / 96 | 91 / 95 | 92 / 96 |

Drift in this session, from URP Lit, which the package does not touch: +1 %. Verdict: Sooty Stone, Flagstones, Granite and Cave Rock gained per pixel shaders, at 3.11 and 3.00, 2.93 and 2.88, 2.82 and 2.70, and 3.04 and 2.96 ms a screen: 1.7 to 2.0 times the per pixel plank floor (Oak Floor), and about the same from 2 m; `8b5834c` had none, so its rows of these four are baked textures. Rock first cost 3.4 (Granite) and 3.9 ms (Cave Rock): a second layer of tilted planes was 0.6 ms a screen, and its cracks now open along the edges of the first. Nothing else moved: Charred Logs 3.02 and 2.90 against 2.92, Hearth Ash 2.92 and 2.79 against 2.86.

Not measured: Quest, the web.

## 2026-12-16 04:35: per pixel plaster, leather, pottery, iron and paper

AMD Radeon(TM) Graphics, Direct3D12, build target StandaloneWindows64, quality level Desktop, Quality 0, 2026-12-16, with `scripts/compare-cost.sh` (`scripts/TextureCost.cs`). Commits: after `3d518a4`, before `4aa4468`,
run in the order after, before, after again.

Method: *frame* is 4 and 24 wall-filling layers of the material, drawn back to front into 1920 x 1080: the time of
`Camera.Render` and a one pixel readback, the difference divided by 20, median of 15 rounds, cases in random order.
*Generating* is a type's baked textures all at once to a one pixel readback, best / median of 9 rounds.

Frame, ms a screen:

| case | 3d518a4 | 4aa4468 | 3d518a4 again |
| --- | --- | --- | --- |
| URP Lit | 0.35 | 0.36 | 0.34 |
| Red Brick | 0.99 | 0.97 | 0.94 |
| Red Brick baked | 0.66 | 0.64 | 0.65 |
| Cellar Stone | 1.18 | 1.17 | 1.14 |
| Moss | 0.55 | 0.55 | 0.52 |
| Clay Chinking | 2.00 | 0.53 | 1.94 |
| Worn Leather | 2.53 | 0.53 | 2.47 |
| Glazed Pottery | 2.54 | 0.51 | 2.49 |
| Terracotta | 2.19 | 0.50 | 2.10 |
| Wrought Iron | 2.60 | 0.60 | 2.49 |
| Rusty Iron | 2.77 | 0.62 | 2.65 |
| Aged Paper | 1.95 | 0.53 | 1.90 |
| Oak Floor | 1.57 | 1.57 | 1.52 |
| Clay Chinking@2 | 1.89 | 0.60 | 1.85 |
| Rusty Iron@2 | 2.64 | 0.59 | 2.64 |

Generating, ms (best / median):

| type | 3d518a4 | 4aa4468 | 3d518a4 again |
| --- | --- | --- | --- |
| Red Brick | 69 / 72 | 67 / 73 | 65 / 71 |
| Moss | 31 / 35 | 30 / 34 | 30 / 34 |
| Cellar Stone | 89 / 100 | 91 / 96 | 93 / 96 |

Drift in this session, from URP Lit, which the package does not touch: -1 %. Verdict: the plaster and prop types, now per pixel, cost 1.9 to 2.8 ms a screen where their baked textures cost 0.5 to 0.6: 1.2 to
1.8 times the per pixel plank floor, within the budget of twice it. The types the change does not touch are unchanged within the
spread of the rounds.

Not measured: Quest, the web.

## 2026-12-16 05:08: per pixel cloth, logs, bark and ground

AMD Radeon(TM) Graphics, Direct3D12, build target StandaloneWindows64, quality level Desktop, Quality 0, 2026-12-16, with `scripts/compare-cost.sh` (`scripts/TextureCost.cs`). Commits: after `75527d4`, before `16cd790`,
run in the order after, before, after again.

Method: *frame* is 4 and 24 wall-filling layers of the material, drawn back to front into 1920 x 1080: the time of
`Camera.Render` and a one pixel readback, the difference divided by 20, median of 15 rounds, cases in random order.
*Generating* is a type's baked textures all at once to a one pixel readback, best / median of 9 rounds.

Frame, ms a screen:

| case | 75527d4 | 16cd790 | 75527d4 again |
| --- | --- | --- | --- |
| URP Lit | 0.34 | 0.35 | 0.34 |
| Red Brick | 0.92 | 0.95 | 0.94 |
| Red Brick baked | 0.61 | 0.63 | 0.62 |
| Cellar Stone | 1.15 | 1.13 | 1.13 |
| Moss | 2.31 | 0.53 | 2.30 |
| Linen | 1.16 | 0.52 | 1.18 |
| Plaid Wool | 1.14 | 0.51 | 1.17 |
| Woven Rug | 1.16 | 0.51 | 1.16 |
| Burlap Sacking | 1.51 | 0.52 | 1.49 |
| Weathered Log | 2.80 | 0.57 | 2.77 |
| Log End | 1.47 | 0.46 | 1.46 |
| Pine Bark | 2.83 | 0.57 | 2.85 |
| Spruce Bark | 2.93 | 0.58 | 2.93 |
| Birch Bark | 2.82 | 0.56 | 2.83 |
| Chinking Moss | 2.34 | 0.53 | 2.31 |
| Snow | 1.96 | 0.60 | 1.97 |
| Grass | 2.92 | 0.64 | 2.99 |
| Forest Floor | 2.48 | 0.66 | 2.54 |
| Dirt Path | 2.57 | 0.63 | 2.58 |
| Mud | 2.81 | 0.61 | 2.80 |
| Gravel | 3.03 | 0.62 | 3.05 |
| Rooted Earth | 3.22 | 0.64 | 3.18 |
| Cellar Earth | 2.59 | 0.63 | 2.58 |
| Oak Floor | 1.49 | 1.52 | 1.51 |
| Grass@2 | 2.95 | 0.59 | 2.94 |
| Forest Floor@2 | 2.52 | 0.59 | 2.55 |
| Gravel@2 | 3.01 | 0.71 | 3.05 |
| Rooted Earth@2 | 3.17 | 0.72 | 3.21 |

Generating, ms (best / median):

| type | 75527d4 | 16cd790 | 75527d4 again |
| --- | --- | --- | --- |
| Red Brick | 63 / 66 | 64 / 68 | 64 / 67 |
| Moss | 28 / 31 | 29 / 31 | 27 / 29 |
| Cellar Stone | 89 / 92 | 91 / 98 | 92 / 95 |

Drift in this session, from URP Lit, which the package does not touch: -5 %. Verdict: the cloth, log, bark, moss, snow and ground types, now per pixel, cost 1.1 to 3.2 ms a screen where their baked textures cost 0.5 to 0.7. Against the per pixel plank floor (1.5) the cloth is at or under it, most of the rest 1.3 to 2.0 times it, and Gravel (2.0) and Rooted Earth (2.1) at or just over the budget of twice it. 2 m away they cost the same as close up. The cases the change does not touch are unchanged within the spread of the rounds.

Not measured: Quest, the web.

## 2026-12-16 05:12: every ready type per pixel, and the Gallery

AMD Radeon(TM) Graphics, Direct3D12, build target StandaloneWindows64, quality level Desktop, Quality 0, 2026-12-16, at
`75527d4`. One session: `TextureCost.Frame` (`scripts/TextureCost.cs`) on every ready type that has **Per Pixel** on, each 2 m
away at its true size beside its own baked textures, 9 rounds, ms a screen as above. _Red Brick Relief_ and _Rotten Timber_
are baked on purpose and left out. URP Lit, the reference: 0.34.

| type | per pixel | baked |
| --- | --- | --- |
| Aged Paper | 1.53 | 0.46 |
| Birch Bark | 2.88 | 0.57 |
| Blue Subway Tiles | 0.78 | 0.58 |
| Burlap Sacking | 1.44 | 0.48 |
| Cave Rock | 2.75 | 0.57 |
| Cellar Earth | 2.63 | 0.68 |
| Cellar Stone | 1.11 | 0.55 |
| Charred Logs | 2.73 | 0.52 |
| Chinking Moss | 2.37 | 0.50 |
| Clay Chinking | 1.83 | 0.58 |
| Dark Brick | 0.88 | 0.55 |
| Dark Stone Tiles | 0.74 | 0.56 |
| Dark Varnished Wood | 1.52 | 0.52 |
| Dirt Path | 2.64 | 0.72 |
| Field Stone | 1.09 | 0.58 |
| Flagstones | 2.89 | 0.67 |
| Forest Floor | 2.54 | 0.58 |
| Glazed Pottery | 2.35 | 0.46 |
| Granite | 2.60 | 0.58 |
| Grass | 2.92 | 0.59 |
| Gravel | 3.05 | 0.71 |
| Hearth Ash | 2.65 | 0.55 |
| Linen | 1.22 | 0.48 |
| Log End | 1.48 | 0.47 |
| Moss | 2.37 | 0.49 |
| Mud | 2.81 | 0.69 |
| Oak Floor | 1.48 | 0.57 |
| Old Brick | 0.89 | 0.55 |
| Pale Stone Tiles | 0.76 | 0.57 |
| Pine Bark | 2.85 | 0.58 |
| Pine Beam | 1.50 | 0.52 |
| Pine Floor | 1.49 | 0.52 |
| Plaid Wool | 1.15 | 0.50 |
| Red Brick | 0.87 | 0.56 |
| Rooted Earth | 3.20 | 0.70 |
| Rough Dark Boards | 1.47 | 0.53 |
| Rusty Iron | 2.56 | 0.55 |
| Snow | 1.97 | 0.64 |
| Sooty Stone | 2.93 | 0.56 |
| Spruce Bark | 2.95 | 0.57 |
| Terracotta Floor Tiles | 0.76 | 0.57 |
| Terracotta | 1.98 | 0.49 |
| Weathered Boards | 1.53 | 0.51 |
| Weathered Log | 2.83 | 0.70 |
| White Painted Boards | 1.48 | 0.50 |
| White Painted Brick | 0.89 | 0.56 |
| White Wall Tiles | 0.74 | 0.54 |
| Worn Leather | 2.11 | 0.46 |
| Woven Rug | 1.18 | 0.51 |
| Wrought Iron | 2.41 | 0.56 |
| Yellow Brick | 0.88 | 0.54 |

Per pixel is 0.7 to 3.2 ms a screen and baked 0.5 to 0.7. Bricks, tiles and stones (0.7 to 1.1) cost least, planks, cloth and
sawn ends about as much as a plank floor (1.5), and the natural surfaces 2 to 3 ms; only Rooted Earth (3.2) and Gravel (3.0)
reach twice the plank floor.

The Gallery from the viewer's place, six ways round at 1920 x 1080, as it is and in turns with each surface replaced by a plain URP
Lit material, median of 54 (`Camera.Render` and a one pixel readback, four renders at a time):

| Gallery | ms a frame (min to max) |
| --- | --- |
| as it is, every surface per pixel | 3.19 (2.59 to 3.85) |
| plain URP Lit materials | 2.13 (1.86 to 2.77) |

Not measured: Quest, the web.

## 2026-12-16 05:15: Playground 2 with the ready types switched to per pixel

AMD Radeon(TM) Graphics, Direct3D12, quality level Desktop, at `0949b21`. One session in the Editor, `Camera.Render` into
1920 x 1080 and a one pixel readback, three states of the same scene taken in turns, median of 9 rounds (four ways round
in the cabin and the cellar), ms a frame (min to max). _Newly switched cached_ has Playground 2's logs, moss, cloth and
earth on baked textures and the rest per pixel, as before the types got per pixel shaders.

| view | every surface per pixel | newly switched cached | all cached |
| --- | --- | --- | --- |
| spawn, outside | 5.62 (5.31 to 6.42) | 5.87 (5.32 to 6.62) | 4.68 (4.48 to 5.32) |
| in the cabin | 12.02 (10.89 to 13.36) | 7.58 (6.46 to 9.23) | 6.51 (5.76 to 8.51) |
| in the cellar | 6.20 (5.38 to 7.57) | 6.08 (5.34 to 8.51) | 5.17 (4.51 to 6.86) |

Verdict: inside the cabin, whose walls are logs sealed with moss, the newly switched types add 4.4 ms a frame on this GPU;
the spawn and the cellar are unchanged within the spread. Playground 2 caches its surfaces on the Mobile quality level by
default, and has **Cache surface textures** in its settings for the others.

Not measured: a player build, Quest, the web.

## 2026-12-17 13:05 Stockholm — WebGPU scene transitions

Headless WebGPU development player, Rooms and Playground2 twice per run, reduced graphics shader variants.
Before protecting temporary textures, two runs each logged 18 null-reference exceptions from GPU readback callbacks
during scene changes. Both reruns logged zero. No shader or dispatch change. This measures callback failures only.
Traced GI auto exposure separately warned about waiting for a meter reading on the first Playground2 visit.

## 2026-12-18 23:45 Stockholm — starting in a browser

Playground 2, 22 sets, WebGPU in headless Chrome, NVIDIA GeForce GTX 1080. A first visit has an empty browser cache; a return visit has the shaders the browser compiled.
Seconds until the loading screen is gone.

| | First visit | Return visits |
| --- | --- | --- |
| Release build | 20.5 | 5.5, 5.5 |
| Development build, two rounds | 19.8, 19.6 | 4.5, 4.0, 4.6, 4.0 |
| The same with each target copied to an empty uploaded texture first, as before | 19.8, 20.1 | 4.8, 4.3, 4.8, 4.3 |

- **A first visit is the browser compiling shaders:** of some 17 s of its graphics process, 13.6 s went to making 77 render pipelines, up to 2.4 s each. While it does, no page is drawn.
- **Drawn all in the frame that asks for them,** the sets held the page for 12 s in one go; with `TexelsPerFrame` at 1,048,576 the longest hold is 2.5 s.
- **Leaving out the copy** saves 0.3 s of a return visit, and nothing that shows in a first one.

Not measured: a phone, other browsers, and a build without the sets.

## 2026-12-21 03:43: reflections held to the lightmap's light

NVIDIA GeForce GTX 1080, Direct3D12, build target StandaloneWindows64, quality level Desktop, Quality 0, 2026-12-21, with `scripts/compare-cost.sh` (`scripts/TextureCost.cs`). Commits: after `f8dcce9`, before `4a7acdb`,
run in the order after, before, after again.

Method: *frame* is 4 and 24 wall-filling layers of the material, drawn back to front into 1920 x 1080: the time of
`Camera.Render` and a one pixel readback, the difference divided by 20, median of 15 rounds, cases in random order.
*Generating* is a type's baked textures all at once to a one pixel readback, best / median of 9 rounds.

Frame, ms a screen:

| case | f8dcce9 | 4a7acdb | f8dcce9 again |
| --- | --- | --- | --- |
| URP Lit | 0.23 | 0.23 | 0.22 |
| Red Brick | 0.40 | 0.40 | 0.40 |
| Red Brick baked | 0.23 | 0.23 | 0.23 |
| Cellar Stone | 0.44 | 0.45 | 0.46 |
| Moss | 0.99 | 0.99 | 1.00 |
| URP Lit, lightmapped | 0.21 | 0.20 | 0.21 |
| Red Brick, lightmapped | 0.42 | 0.37 | 0.42 |
| Red Brick@2, lightmapped | 0.41 | 0.39 | 0.41 |
| Cellar Stone, lightmapped | 0.46 | 0.42 | 0.47 |

Generating, ms (best / median):

| type | f8dcce9 | 4a7acdb | f8dcce9 again |
| --- | --- | --- | --- |
| Red Brick | 34 / 36 | 34 / 35 | 34 / 36 |
| Moss | 21 / 25 | 20 / 25 | 21 / 25 |
| Cellar Stone | 43 / 45 | 43 / 45 | 43 / 44 |

Drift in this session, from URP Lit, which the package does not touch: +0 %. Verdict: a per pixel surface with a lightmap takes 0.02 to 0.05 ms a screen more, 5 to 13 %, for the light of the reflection probes behind it; without a lightmap nothing changed.

Compared with URP Lit, whose reflections do not follow the light: 0.21 ms with a lightmap. Not measured: Quest, where textures are cached and these shaders are not drawn, and the web.
