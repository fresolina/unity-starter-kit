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

The same method and machine as the entry above, two runs. *Weathered Log* (2048 x 1024, 5.3 MB compressed) generates in
61 and 60 ms and *Log End* (512 x 512, 0.7 MB) in 23 and 14 ms, best of 5; Red Brick in the same runs 75 and 78 ms. Both
are baked only and drawn as any other baked texture. Laying a mesh's own UVs only scales them. No frame time was
measured, and nothing on a Quest or the web.

## 2026-12-13: moss

The same method and machine as the entries above, two runs. *Moss* (1024 x 1024, 2.7 MB compressed) generates in 35 and
35 ms, best of 5; Red Brick in the same runs 82 and 80 ms. Baked only and drawn as any other baked texture, so no frame
time was measured. Nothing on a Quest or the web.

## 2026-12-15 — Playground2 Editor fitting

Unity 6000.7.0f1 on the development laptop. Stopwatch around each DynamicSurface.Refresh in
the open scene, one pass before and one with warm fit results. Cabin took 1,834 ms before and
26 ms warm. Barrels took 87 ms before and at most 5 ms warm. These are individual main-thread
samples including material refresh. The Editor profiler also attributed 1,999 ms to a single
DynamicSurface.OnEnable on returning to Edit Mode before the change. The cache is Editor-only.

Playground2, both reloads disabled. Stopwatch from ExitingEditMode to EnteredPlayMode.
Two profiled baseline entries took 6,948 and 5,671 ms. After reusing fits, four successive
unprofiled entries took 3,503, 1,683, 1,736 and 1,747 ms. The first entry after compilation
remained slower. These timings include Unity startup and XR, so compare the isolated refresh
above for the cost attributable to surface fitting.
