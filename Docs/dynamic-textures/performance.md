# Dynamic Textures performance log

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
