# Traced Surface GI performance log

Per-stage GPU times from the samplers of `TracedGiProfiling` (set `Recording`; read the samplers' `gpuElapsedTime` a few frames later, which a script can
only do between Editor ticks). Measured on the dev laptop (AMD integrated GPU, whose timings drift up to 2x in a session: compare two versions only
interleaved in one session, here by stashing the change), in the Editor, on Rooms Sky after a restart of the volume, the default budget, averaged over
about a dozen readings while converging (the sun and sky layers tracing; the lamps' layers are baked). Milliseconds.

| Date | Change | Update | Schedule | Trace | Probe Trace | Fade | Compose | Pad | Refine |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 2026-12-01 | 98671cc (before) | 8.5 | 0.22-0.23 | 2.6 | 0.75-0.80 | 0.32 | 0.57-0.61 | 0.26 | 0.2-0.35 |
| 2026-12-01 | Layers published per cell; nearest cells first | 8.4 | 0.20 | 2.4-2.6 | 0.65 | 0.29 | 0.53 | 0.24 | 0.09-0.36 |

No measurable change in either stage the feature touches (Schedule gained a loop over 33 cell slots per record and three atomics; Fade a buffer read).
Add a row after each new feature or large change (Update and every stage, the same scene and camera, and the commit).

**Revised the same day: a level is published when all of it has solved, everywhere, not per cell.** Gated per cell, the rooms of the sun's layer
appeared one after another (in Rooms Sky after a restart, 1,028 of the sun layer's 16,223 texels shown at frame 2 and 4,869 at frame 30, room by room,
the exterior's 8,076 texels counting as one cell), which read as patches. `PUBLISH_CELL` in `TracedGiUpdate.compute` now maps every cell to one pending
count per layer and level: after a restart the sun layer's 50 cm level stays at 64 of its 4,162 records shown until the whole level has solved (about
250 frames at the default budget) and then appears at once (4,128 shown), the 1 m and 2 m levels showing meanwhile. The cells still order the work
(nearest the camera first), so what the cells nearest the camera need is solved first, but nothing is shown from a level until all of it is. Setting
`PUBLISH_CELL(cell)` to `cell` gives the per-cell publication back. The frame-by-frame patchiness of the light texture against the settled one (the
measure above) did not change (0.072, 0.074, 0.073, 0.088 at frames 3, 18, 39, 70 against 0.074, 0.075, 0.074, 0.089 per cell): what it measures is the
coarse levels and the sun arriving, not the order of the finest levels.

**Revised again (2026-12-01, found with the user's Scene view): publish per cell, when no record of the level wants more rays, and keep it published.**
Publishing at a first average, or at `RaysToConverge`, showed a level while its records were still taking rays for noise (up to `MAX_RAYS`), so
records of a published level kept changing their weights one by one, which read as patches. Now `_LevelPending` counts per layer, level and cell the
records that still want rays (the Schedule kernel's `wanting`: below `RaysToConverge`, or over the noise ceiling and not out of rays), a small `Publish`
kernel sets `_LevelPublished` for the levels with none, and the Fade kernel gives every record (top records and records with no parent included: they
faded in one by one by their own noise) the target 0 until its level is published. A level stays published when its light moves and its records are cut,
so a moved light keeps showing; the runtime clears the flags of a layer that starts again (fresh). `PUBLISH_CELL(cell)` is `cell`: per room again.
Checked in Rooms Sky (noon, the Scene view camera inside a room) by Scene-view screenshots after a volume restart: the committed code before this feature
showed vertical bands on the left wall at frame 161 (levels fading in in turn), the new code does not; blotches remain on the middle wall in the first
20 frames, while the sun's layer is not yet published.

**Baked layers are frozen (found 2026-12-01 with the user's Scene view, sky held still).** A ray serves every layer, so while any layer wanted a record (the
sun's), the baked layers' copies of it took new rays as well: after one frame 16,500 of the 21,952 records of every baked layer had more than their baked
`RaysToConverge`, their noise estimates jumped from the baked zero spread, and the layers' levels faded in and out for tens of frames, which was the
patchiness on the right wall in the first 20 frames after a restart (measured as the sample counts of the baked layers: `==conv 3,494, >conv 18,458` after
one frame, `==conv 21,952` for all of them now). A loaded baked layer is now frozen: not scheduled, not traced (`_frozen` in `TracedGiRuntime.Record`),
published at once (all its levels) and thawed when its light moves or it starts again; with only baked layers there is nothing to solve and the volume is
settled at once. A baked layer's first fade is no longer 1 but unset (-1), which the Fade kernel replaces with the weight the record should have, so it does
not show every record in full and then ease the hidden ones out.

Also added: `DynamicSky.UseTimeOfDay` (a checkbox, on by default): off, the clock (clouds, weather) and the time of day do not advance by themselves, so a light's
convergence can be looked at on a still sky; the sky tests set it off.

| Date | Change | Update | Schedule | Trace | Probe Trace | Fade | Compose | Pad | Refine |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 2026-12-01 | Baked layers frozen (noisy run: Update, Compose and Readers spiked in single readings) | 10.7 | 0.11 | 1.7-1.8 | 0.54-0.58 | 0.35-0.42 | 0.32 | 0.32-0.59 | 0.07-0.44 |

Fewer layers are traced (only the sun's here), so Schedule and Trace cost less than in the row before the feature (0.20 and 2.4-2.6).

**Dark EV 3 (2026-12-01, Room 7).** Room 7, a closed room lit by a 20 cm hole in the roof at noon, measured a scene average of 6.2 nits, which is what the
light gives (a 4,000 lm patch of sun, half of it bounced, over about 70 m² of surface: 30 lux, 5 nits), so the GI was not too bright; the auto exposure was.
With Dark EV at -2 the darkening only began 2 EV above the point where the exposure reached EV 2, so a dim room at EV 5.1 was exposed to middle grey, as a bright
one. At Dark EV 3 the darkening starts at EV 7 and is complete at EV 3: Room 7 is exposed 1.2 EV darker (EV 6.3, mean pixel 0.177 to 0.109), and 5 gave 2.5 EV
darker (0.052), too dark. Night is unchanged (it was fully darkened already), as are rooms at EV 7 and above.

**Partial adaptation as a power law, instead of Night Darkening and Dark EV (2026-12-01).** The two piecewise knobs (a darkening of up to 2.5 EV between two EVs,
set by eye for Room 7) are replaced by the eye's own compression: the shown average is middle grey times (luminance / Full Adaptation Nits) ^ (1 - Adaptation),
for a scene darker than Full Adaptation Nits (100), and middle grey above it. In EV: `target = sceneEv - log2(key) + (1 - Adaptation) * max(log2(FullAdaptationNits) - sceneEv, 0)`
with Adaptation 0.8. It costs one `pow` on a float per frame on the CPU, from the luminance the metering already reads back; rod vision is unchanged (it maps a display
value x to x * 2^EV nits whatever picked the EV). Measured in Rooms Sky in the Editor (exposure metered from the Scene view camera, settled), against the old
settings (Night Darkening 2.5, Dark EV -2) and Dark EV 3, with the scene's average in nits as the metering found it:

| View | Scene average | EV, old | EV, Dark EV 3 | EV, power law (measured) |
| --- | --- | --- | --- | --- |
| Room 7, noon | 12.8 nits | 6.15 | 6.68 | 6.75 |
| East room, noon | 5.6 nits | 4.97 | 6.24 | 5.80 |
| Lamp room, midnight | 1.2 nits | 2.77 | 5.27 | 4.05 |
| Outdoors, midnight | 0.12 nits | 1.03 | 1.91 | 1.36 |
| Outdoors, noon | 14,000 nits | 16 (the maximum) | 16 | 16 |

Bright scenes are unchanged; a dim room is darker by a graded amount and night is a little darker than it was (0.3 EV), not 0.9 as with Dark EV 3. In the Editor the exposure only
adapts while the editor runs player-loop updates (it did not while nothing was repainting), and it meters the Scene view's camera, not the main camera's, outside Play mode.


### 2026-12-07 16:05 CET, Playground priority room preview

Windows Editor Play Mode with the sky clock stopped. Measured from the immediate door state change to SH readback.
The 512-ray estimate arrived in 1.194 s for the first open transition, 0.354 s for closed, and 0.322 s for warm open.
Coarse surface GI was still pending in every case. The live RGB L0 coefficients were (48.71, 50.27, 58.01) in both
open runs and (0, 0, 0) in the closed run with the current light setup. These are end-to-end latencies including the
runtime restart, direct pass, and readback. The one-shot GPU marker did not provide a usable standalone timestamp.


### 2026-12-07 16:20 CET, Playground GPU room probes

Windows Editor Play Mode with the sky clock stopped. The same runtime remained active through both door switches.
There were four room results and zero active grid probes. The first nonzero surface preview weight was observed one
frame after the immediate state change in both cases: 0.029 s open and 0.017 s closed. The previous experiment above
waited for a CPU readback and restarted the volume; the current path does neither during a door switch. These are
end-to-end observations for one switch in each direction, not per-stage GPU timings. A diagnostic readback confirmed
cellar RGB L0 of (71.87, 70.68, 82.37) open and (0, 0, 0) closed with the current light setup.


### 2026-12-07 18:43 CET, same-detail moving-sun handoff

Playground Editor Play Mode, current Scene view camera, fixed EV 7, no light bake, sky clock speed 1.
With the earlier path the ceiling patches appeared after the first directional history cut, at around 60 s.
With the atlas held, the 60 s and 80 s captures retained the ceiling's pre-cut lighting. The first hold started at
53.676 s. The moved layers were ready at 104.723 s and the new atlas was published at 105.217 s. The next queued
move started at 105.231 s. This measures the indirect lighting delay and fade, not the added GPU frame cost.


### 2026-12-07 18:56 CET, camera-room readiness and roof-joint shadows

Playground Editor Play Mode, fixed camera in Room 1, EV 7, no light bake, sky clock speed 1. The scheduler
used the mapped camera cell first. For the first directional history cut at 58.306 s, the moved layers in
Room 1 stayed clear of pending trace work for the fade window at 102.669 s (44.365 s after the cut).
The volume-wide gate opened at 105.471 s (47.165 s after the cut). This compares readiness; display still
uses the volume-wide fade.

The speckles along the roof joint change with the sun's shadow filter. In one paired capture, 43 sampled
seam pixels were more than eight display levels brighter on High than on Low, with a peak difference
of about 74 on the 0–255 scale. Playground now overrides just the sun to Low. Its roof and walls overlap
by 2 cm at the joint. There was no patch split change in this comparison.

### 2026-12-08 01:05 CET, localized cellar-door invalidation

Playground Desktop Play Mode on AMD Radeon / D3D12, no lighting bake, fixed sun and
100 averaged rays per texel. Opening and closing each recomputed direct light over 143,052
sample points per light for the cellar and exterior, versus 166,664 for the full volume
(14.2% fewer candidates). The GPU sample histories dropped only in the two connected cells.
The room preview dispatched two probes instead of four. Four interleaved full and scoped
invalidation passes returned zero for the Clear, Direct and Room Preview GPU timers, so
these counts do not establish a GPU time delta.

### 2026-12-08, cellar ceiling room-filter boundary

Playground Desktop Scene view, fixed camera and the same solved atlas. Clearing only the
boundary flags restored the bright strip. Enabling them reduced display luminance at
pixel (315, 247) from 119.8 to 32.8 on a 0–255 scale. The adjacent ceiling at (340, 247)
stayed at 38.0. The flags covered 7,322 of 2,007,040 atlas pixels (0.36%). The runtime
reuses the room atlas and still uses hardware bilinear filtering away from flagged
pixels. The test measured lighting and atlas coverage without measuring GPU frame time.

### 2026-12-08, baked room seam padding

Playground Desktop Scene view at the cellar ceiling. On the rebuilt atlas, toggling
the legacy per-pixel seam filter on produced identical pixels in an 80,256-pixel
crop of the reported seam. With the filter off, steady-state surfaces made no
room-ID lookup. The atlas grew from 2048 × 980 to 2048 × 988 and the geometry asset
from 32,317,429 to 33,907,189 bytes. All four surface record counts stayed the same.
This comparison verifies the visual result and atlas size. GPU time was not measured.

### 2026-12-08 afternoon, convergence per record level, before and after leaving out the daytime Moon

Playground, Desktop quality, Windows Editor Play Mode on AMD Radeon integrated graphics, Game view maximized so that
there is one GI update per game frame. Camera at the player start (0, 1.73, -6), sky clock stopped, restarted from an
empty cache, no light bake. Target 6,144 rays per record, noise ceiling 2 %, cap 67,584. Buffers were read back every
6th frame. One run each. "Before" traces the Moon's layer (the Moon on, giving next to nothing); "after" has Dynamic
Sky switch it off by day and Traced GI leave switched-off lights out. Solve finished at 120.0 s before and 105.9 s
after (about 7,500 and 7,000 updates with work). In the after run one 25 cm record on the noise threshold read as noisy
to the probe; no rays were traced after 105.9 s.

Places and rays. Every ray starts at a sample point of a 25 cm texel, so a coarse record draws from all the points of
its island. Refined atlas pixels (1,048,064) send no rays.

| Level | Grid cells | Records (with island splits) | Ray origin points | Rays traced before | Rays traced after | Capped after |
|---|---|---|---|---|---|---|
| 2 m | 691 | 752 | 158,229 | 26.2 M | 23.9 M | 34 % |
| 1 m | 2,597 | 2,688 | 161,341 | 91.9 M | 83.8 M | 33 % |
| 50 cm | 10,361 | 10,390 | 163,437 | 349.2 M | 318.0 M | 32 % |
| 25 cm | 41,796 | 41,796 | 166,664 | 1,387.8 M | 1,269.4 M | 32 % |

Rays are counted once per ray, not once per layer it serves; total 1,855 M before, 1,695 M after.

| Level | Half / last have their rays, before | after | Half / last quiet or capped, before | after |
|---|---|---|---|---|
| 2 m | 1.7 / 89.5 s | 1.5 / 70.3 s | 6.1 / 106.9 s | 3.4 / 89.2 s |
| 1 m | 2.3 / 90.4 s | 2.2 / 73.8 s | 5.7 / 107.7 s | 3.5 / 90.0 s |
| 50 cm | 14.7 / 91.2 s | 11.5 / 74.6 s | 18.0 / 108.8 s | 16.0 / 90.8 s |
| 25 cm | 70.0 / 101.2 s | 62.3 / 88.8 s | 70.3 / 120.0 s | 62.7 / 105.9 s |

A level of a layer is published in a room once no record of it wants rays, so its last record decides when it shows.
The camera is outside, nearest Room 2:

| 2 m level | Has its rays, before / after | All quiet or capped, before / after |
|---|---|---|
| Room 2 and exterior | 1.7 / 1.5 s | 14.7 / 14.9 s |
| Room 3 | 82.4 / 70.2 s | 99.6 / 86.2 s |
| Room 1 | 89.5 / 70.3 s | 106.9 / 89.2 s |

Room 1 and Room 3 get no rays at all, at any level, until the nearer cells' records of every level fit the budget.
Records split into islands (112 of the 752 2 m records) were slower to quiet but did not decide when a room's last 2 m
record finished.

GPU per update while converging, after the change: Compose 1.2 ms, Trace 1.2 ms, Refine 1.1 ms, Fade 0.5 ms, Schedule
0.05 ms, Pad 0.03 ms; the whole update's marker 8.3 ms (9.0 ms before), more than the sum of its stages.

### 2026-12-08 evening, coarse levels first and fading in at half the rays or 10 % noise

Playground as in the entry above (Editor Play Mode, one GI update per frame, camera at the player start, Moon off), one
run each. "Before" orders cells before levels and shows light under 2 % noise; "after" orders levels before cells and
shows a record at 3,072 rays or 10 % noise. Times are when the last record of the level in a room reached half fade.

| Level | Room 1 / Room 2 / Room 3, before | after |
|---|---|---|
| 2 m | 90.5 / 15.3 / 88.3 s | 1.0 / 1.0 / 1.0 s |
| 1 m | 91.3 / 15.9 / 89.2 s | 1.5 / 1.5 / 1.5 s |
| 50 cm | 92.2 / 30.5 / 89.9 s | 18.4 / 17.5 / 18.4 s |
| 25 cm | never / 103.2 / 102.7 s | 86.8 / 74.7 / 78.3 s |

Before, some records never showed their own estimate and kept their parent's (579 at 1 m, 2,413 at 50 cm, 10,800 at
25 cm, among them all of Room 1's 25 cm level); after, all show. The room preview gave way to the 2 m lighting at 1.2 s
(15.4 s before). The whole solve took 109.8 s (107.8 s before) with about the same rays. GPU per update did not change
beyond noise (whole marker 8.6 ms in both). 50 cm and 25 cm wait while the coarser levels' records take rays beyond
their target for the 2 % noise ceiling.

### 2026-12-08 evening, fading in at 50 % of Rays Per Texel or 10 % noise: Playground

Same setup as the entry above, one run. The rule is now a share of Rays Per Texel (50 %, 2,048 rays) with noise judged
from the first rays, instead of 3,072 rays. Last record shown, Room 1 / Room 2 / Room 3: 2 m 0.7 s all, 1 m 1.3 s all,
50 cm 18.3 / 17.4 / 18.3 s, 25 cm 92.8 / 74.5 / 78.6 s. The 2 m lighting took over from the room preview at 0.9 s, the
whole solve took 111.6 s, and the whole GPU marker was 8.3 ms per update.

### 2026-12-08 evening, Rooms

The traced GI Rooms sample (point lamps only), Editor Play Mode, one GI update per frame, no baked light, Wait For
Parents on, Fade In Rays 50 %, Fade In Noise 10 %, one run. 22,322 records, 53,844 refined pixels.

| Level | Records | Ray origins | Rays | Last has its rays | Last shown | Last quiet or capped |
|---|---|---|---|---|---|---|
| 2 m | 380 | 59,369 | 12 M | 1.3 s | 0.6 s | 12.7 s |
| 1 m | 1,185 | 60,821 | 35 M | 2.3 s | 1.7 s | 14.0 s |
| 50 cm | 4,249 | 61,761 | 122 M | 4.5 s | 3.9 s | 16.5 s |
| 25 cm | 16,508 | 65,923 | 451 M | 25.1 s | 24.2 s | 37.0 s |

2 m and 1 m show at the same time in every room; 50 cm within 3.9 s; 25 cm between 8.8 s and 24.2 s. The 2 m lighting
took over from the room preview at 0.7 s. 25-31 % of each level's records reach the ray cap instead of the 2 % noise
ceiling. GPU per update: Trace 1.4 ms, Compose 0.4 ms, Fade 0.2 ms, Refine 0.08 ms, whole marker 4.4 ms.

### 2026-12-08 afternoon, the level count as a setting: Rooms with 4 and 3 levels

Rooms with its sun, Editor Play Mode, one run each, in one session. "Before" is the commit before the setting. The 3 and
4 level builds after are of a temporary copy of the scene, with a 2 m coarsest texel.

| | Before, 4 levels | After, 4 levels | After, 3 levels |
|---|---|---|---|
| Records | 22,322 | 22,322 | 6,406 |
| Finest level shown | | 30.1 s | 3.4 s |
| Solved (quiet or capped) | 44.9 s | 44.5 s | 13.6 s |
| Trace | 1.43 ms | 1.43 ms | 0.80 ms |
| Compose | 0.45 ms | 0.45 ms | 0.12 ms |
| Fade | 0.22 ms | 0.23 ms | 0.08 ms |
| Refine | 0.07 ms | 0.07 ms | 0.05 ms |
| Schedule | 0.01 ms | 0.02 ms | 0.02 ms |
| Whole marker, per update | 4.4 ms | 4.5 ms | 2.3 ms |

### 2026-12-08 night, a door between two rooms: Rooms

The first doorway between two interior rooms (Rooms 3 and 4), so there is no earlier version to compare with. Editor
Play Mode, 3 levels, one session, two closings and two openings, measured from the toggle until the volume settled
again. The new light had replaced the held picture after 1.6 s, and the volume settled after 9.2-9.9 s (about 627
updates).

| GPU per update | Mean | Largest |
|---|---|---|
| Trace | 0.90-1.02 ms | 2.6 ms |
| Compose | 0.24-0.26 ms | 0.5 ms |
| Fade | 0.15-0.16 ms | 0.3 ms |
| Schedule | 0.13-0.15 ms | 0.4 ms |
| Refine | 0.07 ms | 0.16 ms |
| Direct (one update) | | 0.36 ms |
| Room Preview | | 0.35 ms |
| Whole marker | 3.1-3.4 ms | 7.5 ms |

### 2026-12-08 night, room results from the surfaces' solved light: Rooms

A room's rays now read the light its surfaces send out instead of their direct light only, and the results are
recomputed every 8 updates while the light changes. Rooms, closing and opening the door between Rooms 3 and 4, Editor
Play Mode, before and after interleaved twice in one session. Time to settle (8.2-8.8 s before, 8.2 s after) and the
other stages are unchanged within the drift.

| GPU per update, during a door change | Before | After |
|---|---|---|
| Room Preview, mean | 0.001 ms | 0.08 ms |
| Room Preview, largest (all 8 rooms) | 0.36-0.47 ms | 0.77-0.85 ms |
| Whole marker, mean | 3.3-3.5 ms | 3.5 ms |

### 2026-12-08 night, several doorways: Rooms with a second door

Each traced ray now tests every closed door's box instead of one. The commit before cannot load data with two doorways,
so this compares the door between Rooms 3 and 4 changing with the door between Rooms 6 and 7 open (no other box) and
closed (one more box), in one session, interleaved twice. Editor Play Mode, with the added doorway and a ball in Room 4
in the geometry.

| GPU per update, during a door change | Other door open | Other door closed |
|---|---|---|
| Trace, mean | 1.06-1.10 ms | 1.03-1.11 ms |
| Room Preview, mean | 0.07-0.08 ms | 0.07-0.08 ms |
| Whole marker, mean | 3.56-3.66 ms | 3.48-3.67 ms |
| Time to settle | 8.7-9.0 s | 8.4-8.8 s |

A second closed door costs nothing measurable.

### 2026-12-08, shadow casting from both sides

The sun's shadow map draws front faces too (design.md, The backstop). Playground in Editor Play Mode on the dev PC
(AMD Radeon integrated), whole frames at 320 x 180 so that the shadow maps weigh most, batches of 100 with the GPU
waited for, back faces and both sides interleaved 15 times, run twice.

| Frame, median | Back faces only | Both sides |
|---|---|---|
| Run 1 | 2.27 ms | 2.24 ms |
| Run 2 | 1.88 ms | 1.98 ms |

No difference beyond the noise (about 0.4 ms between runs). Not measured per stage, on a headset, or in a scene with
many more triangles than Playground's.

### 2026-12-09, the sun's shadow pass alone

URP's `Draw Main Light Shadowmap` GPU time, back faces only (without the vertex shader's placement, as before the
backstop) against both sides, switched every 24 frames in Editor Play Mode on the dev PC (AMD Radeon integrated),
medians of 250 to 1,500 frames a side. Sponza has no volume: its materials were given Traced Surface GI/Lit and the
shadow state was set by hand (265,000 triangles). 2048 map, 4 cascades.

| Scene, view, quality | Back faces only | Both sides |
|---|---|---|
| Playground, player's start, Desktop | 0.30 ms | 0.32 ms |
| Playground, over the level, Desktop | 0.18 ms | 0.19 ms |
| Playground, over the level, Mobile (3 runs) | 0.12-0.13 ms | 0.14-0.17 ms |
| Sponza, start, Desktop (2 runs) | 2.83-3.17 ms | 2.91-3.18 ms |
| Sponza, start, Mobile | 2.27 ms | 2.27 ms |

At most 0.08 ms more, and nothing measurable in Sponza, whose pass is the larger one. Not measured on a headset, whose
tiled GPU may weigh vertices and fill differently.
