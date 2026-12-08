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
