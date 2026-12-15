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

## 2026-12-15 12:57: Hearth Ash per pixel

AMD Radeon(TM) Graphics, Direct3D12, build target StandaloneWindows64, quality level Desktop, Quality 0, with
`scripts/compare-cost.sh` (`scripts/TextureCost.cs`). Commits: after `b2b915a`, before `512085c` (where Hearth Ash was
baked only), in the order after, before, after again. Frame is 4 and 24 wall-filling layers of the material into 1920 x
1080, the difference divided by 20, median of 15 rounds; generating is a type's baked textures to a one pixel readback,
best / median of 9 rounds.

Frame, ms a screen:

| case             | after | before | after again |
| ---------------- | ----- | ------ | ----------- |
| URP Lit          | 0.53  | 0.48   | 0.51        |
| Red Brick        | 1.33  | 1.30   | 1.35        |
| Red Brick baked  | 0.84  | 0.83   | 0.88        |
| Cellar Stone     | 1.61  | 1.60   | 1.64        |
| Moss             | 0.73  | 0.73   | 0.74        |
| Hearth Ash       | 3.95  | 0.83 (baked) | 3.99  |
| Hearth Ash baked | 0.71  | 0.83   | 0.76        |

Generating, ms (best / median):

| type         | after   | before   | after again |
| ------------ | ------- | -------- | ----------- |
| Red Brick    | 82 / 86 | 74 / 82  | 75 / 82     |
| Moss         | 35 / 40 | 34 / 41  | 32 / 43     |
| Cellar Stone | 114 / 118 | 111 / 123 | 116 / 123 |
| Hearth Ash   | 61 / 65 | 58 / 63  | 57 / 64     |

Drift in this session, from URP Lit: +11 %. No regression: the existing types are within it and within the spread of the
rounds. Hearth Ash per pixel costs 3.95 ms a screen, five times its baked textures (0.7 ms) and two and a half times
Cellar Stone per pixel; the field it reads adds 0.35 MB where it is compressed, and takes a few milliseconds the first
time a surface of the type shows. Getting there, in the same session type (one screen each, drift not corrected):
worked out in full with the normal from three more evaluations of the height, 78 ms; with the lumps, mounds, hot patches
and flecks read from the field, the normal from the pixel's neighbours and the nearest border looked for among a cell's
eight neighbours, 4 to 5 ms. A cell wrap without division (compare and subtract) made baked generating 15 to 20 % slower
on this GPU, and was taken out again.

Not measured: Quest, the web.

## 2026-12-15 13:26: Hearth Ash per pixel without a field texture

Same setup and method as the entry above, commits after `79498f9`, before `512085c` (Hearth Ash baked only), in the order
after, before, after again. The per pixel shader no longer reads the field or the shared detail texture: its noise comes
from a lookup table, with fewer octaves.

Frame, ms a screen:

| case             | after | before       | after again |
| ---------------- | ----- | ------------ | ----------- |
| URP Lit          | 0.49  | 0.49         | 0.52        |
| Red Brick        | 1.31  | 1.33         | 1.35        |
| Red Brick baked  | 0.80  | 0.80         | 0.82        |
| Cellar Stone     | 1.59  | 1.60         | 1.59        |
| Moss             | 0.71  | 0.70         | 0.73        |
| Hearth Ash       | 5.54  | 0.83 (baked) | 5.55        |
| Hearth Ash baked | 0.69  | 0.81         | 0.72        |

Generating, ms (best / median): Red Brick 77 / 81, 77 / 81, 78 / 85; Moss 33 / 40, 33 / 39, 34 / 40; Cellar Stone
110 / 116, 110 / 115, 113 / 119; Hearth Ash 54 / 61, 53 / 60, 57 / 62.

Drift from URP Lit: +0 %. No regression for the existing types. Per pixel Hearth Ash is 5.5 ms a screen, a third more
than with the field texture (4.0 ms) and seven times its baked textures, three and a half times Cellar Stone per pixel.
It makes no texture of its own, and the shared detail texture is not made for it either. Not profiled by stage.

## 2026-12-15 14:00: Hearth Ash per pixel, computed hash, grain down to a pixel

Same setup and method as above, commits after `3c6d4e1`, before `512085c` (Hearth Ash baked only), in the order after,
before, after again. The 13:26 shader's lookup table is gone (its slants showed), the noise is a computed hash, the grain
is round specks, and the ash and charcoal get octaves of noise down to the size of a pixel, so that nothing looks
enlarged close up.

Frame, ms a screen: URP Lit 0.49, 0.49, 0.49; Red Brick 1.30, 1.33, 1.31; Red Brick baked 0.77, 0.85, 0.81; Cellar Stone
1.58, 1.58, 1.59; Moss 0.69, 0.69, 0.70; Hearth Ash 9.74, 0.83 (baked), 10.04; Hearth Ash baked 0.71, 0.81, 0.70.

No drift, no regression for the existing types. Per pixel Hearth Ash is about 10 ms a screen, twelve times its baked
textures. The screen in the test is far enough for the finest octaves to be left out, so close up costs more. On the way:
a first version with the specks and four octaves of lumps took 10.4 ms; two octaves of lumps with each block's own random
value brought it to 9 ms, and the octaves for the finest grain took that back up. Not profiled by stage.

## 2026-12-15 14:20: where per pixel Hearth Ash's 10 ms go

One session, the same frame test (4 and 24 layers, 9 rounds), a stage of the shader switched off at a time by a
temporary mask and the shader recompiled; URP Lit stayed at 0.50 to 0.57 throughout. The stages overlap in cost, so the
savings do not add up exactly. Baseline 10.3 to 10.7 ms; everything off 0.7 ms (what drawing the surface costs).

| stage switched off                                   | ms a screen | saved |
| ---------------------------------------------------- | ----------- | ----- |
| the whole block layout (Voronoi, lumps, edges)       | 5.7         | 4.6   |
| the second Voronoi pass (the nearest border)         | 9.0         | 1.3   |
| the lumps (their noise)                              | 9.5         | 0.9   |
| the fine grain octaves (to the size of a pixel)      | 8.5         | 1.8   |
| the specks (light, dark, flecks, pits)               | 9.5         | 0.9   |
| the mounds (four octaves)                            | 9.0         | 1.3   |
| the ash's cloud noise and the speck colour           | 9.5         | 0.9   |
| the charcoal's colour branch                         | 10.0        | 0.4   |
| the embers                                           | 9.3         | 1.0   |
| the normal from `ddx` and `ddy`                      | 10.9        | none  |

The block layout is nearly half: the first Voronoi pass and the setup around it are about 2.4 ms of it, the second pass
1.3, the lumps 0.9. Not profiled by instruction: the GPU's own counters were not read.

## 2026-12-15 14:37: Hearth Ash per pixel, optimised

Same setup and method, commits after `74502ee`, before `512085c`, in the order after, before, after again. This session's
GPU drifted (URP Lit 0.35, 0.37, 0.42); Hearth Ash is limited by arithmetic, and moved less than the drift in the
Alu-light rows, so read it as a range.

Frame, ms a screen: Red Brick 0.94, 1.04, 1.11; Red Brick baked 0.64, 0.64, 0.70; Cellar Stone 1.17, 1.23, 1.37; Moss
0.53, 0.55, 0.58; Hearth Ash 5.56, 0.63 (baked), 6.30; Hearth Ash baked 0.49, 0.62, 0.57. No regression for the existing
types.

Per pixel Hearth Ash went from about 10.3 ms to about 6 ms a screen, with the look kept (the pieces were retuned to the
same density). What gave it, measured one at a time in one session while the GPU was in a slow state (Hearth Ash only,
9 rounds; the first row is the old 10.3 in the faster state, so the rows below it are the ones to compare):

| change                                                              | ms a screen |
| ------------------------------------------------------------------- | ----------- |
| the integer hash with five multiplies, as above                     | about 10.3  |
| one fewer integer round in the hash, and each noise cell wrapped once | 8.6        |
| a hash on floats: a 32 bit integer multiply runs at a quarter rate on this GPU | 7.2 |
| the block across the nearest border looked at only within 8.5 mm of it, the one distance it can change anything from | 7.0 |
| fewer pieces by retuning the threshold (the float hash drew fewer), then back to the same density | 6.0 |

A quality switch was tried and dropped: **Low**, which looked for the nearest border among the points already worked out,
and used one octave of lumps, five of grain and two of cloud, was 8 % cheaper (6.5 against 7.1 ms), which is not worth a
switch and a second compiled variant. The second pass for the nearest border alone is 0.4 ms. What is left is mostly
noise evaluations (about 30 of them) and the block layout, about half of the total.

## 2026-12-15 14:47: per pixel Hearth Ash against the plank types

AMD Radeon(TM) Graphics, Direct3D12, build target StandaloneWindows64, quality level Desktop, Quality 0, with
`scripts/TextureCost.cs` (`Frame`, 9 rounds, three runs one after the other in one session; no two commits compared, so not
from `compare-cost.sh`). Code of `6335648`. Frame is the cost of one layer that fills a 1920 x 1080 view, pixels about 5 mm
across, ms a screen (the median of the rounds of each run):

| case                      | run 1 | run 2 | run 3 |
| ------------------------- | ----- | ----- | ----- |
| URP Lit (reference)       | 0.52  | 0.47  | 0.46  |
| Hearth Ash, per pixel     | 7.20  | 7.18  | 7.17  |
| Hearth Ash baked          | 0.66  | 0.66  | 0.68  |
| Oak Floor, per pixel      | 2.05  | 2.06  | 2.02  |
| Oak Floor baked           | 0.75  | 0.71  | 0.72  |
| Pine Floor                | 2.04  | 2.04  | 2.00  |
| Weathered Boards          | 1.97  | 1.98  | 1.94  |
| Rough Dark Boards         | 1.95  | 1.98  | 1.94  |
| White Painted Boards      | 2.00  | 1.95  | 1.98  |
| Pine Beam                 | 1.90  | 1.89  | 1.91  |
| Cellar Stone              | 1.55  | 1.56  | 1.55  |

Per pixel Hearth Ash costs 3.5 times a per pixel plank floor (7.2 against 2.0 ms a screen). Take away what drawing any lit
surface costs (URP Lit, 0.47) and what the surface itself adds is 6.7 against 1.6 ms, 4.3 times. All plank types cost the
same within the noise, 1.9 to 2.05 ms: the finish, the paint and the beam layout make no difference. Against their own baked
textures the planks cost 2.8 times and the ash 11 times. The cost follows the share of the screen a surface covers: a hearth
that fills a tenth of the view costs about 0.7 ms, a floor that fills half of it about 1 ms.

The GPU was in its slow state throughout (URP Lit 0.46 to 0.52, against 0.35 to 0.40 in its fast one). The ash is limited
by arithmetic and moved from 5.6 to 6.3 ms in the fast state to 7.2 here; how the planks, which fetch the detail texture
twice, move between the states was not measured, so the ratio holds for this state: say three to four times.

The script drew wood on a plain quad, which has no place in the material (the fourth UV that a fitted mesh carries): every
pixel was the same board, with the same texels and the same branches. It now gives the quads of a solid material that place,
a floor seen from above with the boards running up the screen. The planks cost 4 to 7 % more with it (Oak Floor 1.87 to 1.94
ms before, 2.02 to 2.06 now); Cellar Stone, which has no place to read, did not change (1.56 and 1.55).

Not measured: what the planks' own stages cost (no profile), other distances (one view), Quest, the web.
