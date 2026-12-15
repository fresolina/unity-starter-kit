# Dynamic Textures performance log

Ordered by measurement date, oldest first. Earlier measurements are in [the design document](design.md), Per pixel and
On a Quest 3.

## 2026-12-13: rubble stone

Dev laptop (AMD Radeon integrated), Editor, Direct3D 12, "Desktop" quality level, build target Android, 1920 x 1080.
The CPU's time for `Camera.Render` and a one pixel readback, 4 and 24 wall-filling quads on top of each other, the
difference divided by 20; cases in random order, median of 15 rounds, two runs. ms a screen:

|                         | Run 1 | Run 2 |
| ----------------------- | ----- | ----- |
| URP Lit, no textures    | 0.22  | 0.23  |
| Cellar Stone, per pixel | 0.41  | 0.41  |
| Cellar Stone, baked     | 0.25  | 0.25  |
| Red Brick, per pixel    | 0.39  | 0.39  |
| Red Brick, baked        | 0.25  | 0.24  |

Generating, best of 5: Cellar Stone 49 and 46 ms, Red Brick 43 and 43 ms. The commit before had no stone, so bricks in the
same run are the reference. These absolute times are far below the design document's for the same kind of page, which
was measured another way: compare only within this table. Not measured on a Quest or the web.

## 2026-12-13: rubble stone's own grain

The same method and machine as above, later the same day, two runs. Per pixel stone now reads a grain texture of its own
in place of one of its reads of the shared one, and one more read for the mortar. The entry above is the one before it,
not interleaved with these. ms a screen:

|                         | Run 1 | Run 2 |
| ----------------------- | ----- | ----- |
| URP Lit, no textures    | 0.23  | 0.23  |
| Cellar Stone, per pixel | 0.42  | 0.43  |
| Cellar Stone, baked     | 0.25  | 0.25  |
| Red Brick, per pixel    | 0.38  | 0.38  |
| Red Brick, baked        | 0.25  | 0.24  |

Generating, best of 5: Cellar Stone 54 and 56 ms (49 and 46 before), Red Brick 45 and 46 ms. The grain texture is 1.4 MB
compressed. Not measured on a Quest or the web.

## 2026-12-13: rubble stone's grain from noise

The same method and machine, later again, two runs: the grain texture is drawn from noise instead of cells, and per
pixel adds ochre patches and a crevice beside the stones, without new texture reads. ms a screen: Cellar Stone per pixel
0.44 and 0.44 (0.42 and 0.43 before, not interleaved), baked 0.24 and 0.25; Red Brick per pixel 0.38 and 0.38. Generating,
best of 5: Cellar Stone 50 and 51 ms. Not measured on a Quest or the web.

## 2026-12-13: packed earth

Generating a type's baked textures, best of 5 in the Editor on the same laptop, Direct3D 12, two runs: Cellar Earth 44 and
44 ms, Cellar Stone 47 and 47 ms, Red Brick 36 and 37 ms. Earth is only baked, so a pixel of it costs what one of any
baked type does; that was not measured again, and neither was Playground 2's frame with the rebuilt cellar.

## 2026-12-13: plaster and woven cloth

Dev laptop (AMD Radeon integrated), Editor, Direct3D 12, two runs. Generating a type's baked textures, then drawing one
into a 1 x 1 target and waiting for its readback, best of 5: Clay Chinking 33 and 30 ms, Plaid Wool 27 and 46 ms, Linen
29 and 29 ms, Woven Rug 28 and 27 ms; Red Brick in the same runs 87 and 83 ms. Each of the new types takes 2.7 MB
compressed (1024 x 1024), a brick type 10.7 MB. They have no per pixel shader and change no existing one, so no frame time was measured: they are drawn as any
other baked texture. Not measured on a Quest or the web.

## 2026-12-13: log sides and ends

The same method and machine as the entry above, two runs. _Weathered Log_ (2048 x 1024, 5.3 MB compressed) generates in
61 and 60 ms and _Log End_ (512 x 512, 0.7 MB) in 23 and 14 ms, best of 5; Red Brick in the same runs 75 and 78 ms. Both
are baked only and drawn as any other baked texture. Laying a mesh's own UVs only scales them. No frame time was
measured, and nothing on a Quest or the web.

## 2026-12-13: moss

The same method and machine as the entries above, two runs. _Moss_ (1024 x 1024, 2.7 MB compressed) generates in 35 and
35 ms, best of 5; Red Brick in the same runs 82 and 80 ms. Baked only and drawn as any other baked texture, so no frame
time was measured. Nothing on a Quest or the web.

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
