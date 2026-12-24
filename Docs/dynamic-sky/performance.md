# Dynamic Sky performance log

Until 2026-12-19 the scene now called Playground was Playground 2, which the entries call it; their Playground is an older scene that is gone.

`scripts/SkyCost.cs` draws the skybox over a whole 1920 x 1080 half-float target and times it to a readback (how to run
it: its header), and `scripts/quest-sky-bench.ps1` measures on a headset. Not measured on the web.

The Unity Profiler separates the sky's offscreen work into `Dynamic Sky Transmittance`,
`Dynamic Sky Multi Scatter`, `Dynamic Sky Sun View`, `Dynamic Sky Moon View`,
`Dynamic Sky Air Map`, `Dynamic Sky Ambient` and `Dynamic Sky Reflection`.
The visible skybox is part of the renderer's skybox pass. Cached skybox timings below are historical measurements from before that mode was removed. For the complete Playground frame on
Quest, start a development build with `-demoScene Playground -playgroundBench`. It holds the
stereo camera at the spawn and tilts it up for a second view, runs the cases in forward and
reverse order, and logs `[PlaygroundBench]` windows for the headset's VrApi timings.

## 2026-12-02

2026-12-02, GeForce GTX 1080, Direct3D 12, best of 9 rounds, two runs agreeing within 0.01 ms (the first row of a pair is
what the second is to be read against):

| 1920 x 1080 of sky | ms | ns a pixel |
|---|---|---|
| a flat colour | 0.045 | 0.022 |
| a 1024 half-float cubemap skybox | 0.051 | 0.025 |
| day: air only | 0.088 | 0.042 |
| day: air and the cloud code, coverage 0 (a few wisps) | 0.208 | 0.101 |
| day: clear / fair / partly cloudy | 0.200 / 0.210 / 0.226 | 0.096 to 0.109 |
| day: overcast | 0.264 | 0.127 |
| day: partly cloudy, level view / looking down | 0.200 / 0.166 | 0.097 / 0.080 |
| night: moon's air / with stars / partly cloudy | 0.068 / 0.132 / 0.267 | 0.033 / 0.064 / 0.129 |

- Turning the clouds on costs 0.12 ms by day before there is any cloud to speak of: more than the air (0.09 ms), and
  more than an overcast adds on top (0.06 ms). That fixed part is the per-pixel work the cloud branch does everywhere:
  the cirrus's rotation, two fetches for the sky's light on the clouds and one transmittance for the sunlight above them
  (all three the same in every pixel), the cirrus and zone-map fetches and the phase functions. Its parts are not timed
  one by one.
- The stars cost 0.06 ms.
2026-12-02, same machine, after the per-frame work moved to the vertices (`DSkyFrame`), a cloud's phase function was
shared between the layers, and the air's lookup got a cheaper arc cosine; old and new interleaved in one run, best of 9.
The images differ from the old shader's by 0.016 % on average at most, 0.4 % in the worst pixel (12 states and views,
unexposed radiance):

| 1920 x 1080 of sky | old ms | per-frame work moved ms | and the cheaper arc cosine ms |
|---|---|---|---|
| day: air only | 0.089 | 0.088 | 0.083 |
| day: partly cloudy | 0.210 | 0.171 | 0.164 |
| day: overcast | 0.236 | 0.197 | 0.189 |
| day: partly cloudy, level view (half ground) | 0.188 | 0.171 | 0.160 |
| night: partly cloudy | 0.243 | 0.210 | 0.202 |
| night: moon's air and stars | 0.129 | 0.128 | 0.125 |

2026-12-02, same machine, the first round of the sky's optimizations: the changes that leave the image as
it is, and the air map; old and new skybox shader interleaved in one run, best of 9:

| 1920 x 1080 of sky | old ms | new ms |
|---|---|---|
| a flat colour | | 0.045 |
| day: air only | 0.083 | 0.059 |
| day: clear / fair | 0.157 / 0.160 | 0.101 / 0.105 |
| day: partly cloudy / overcast | 0.167 / 0.190 | 0.121 / 0.161 |
| day: partly cloudy, cumulus only / cirrus only | 0.157 / 0.143 | 0.105 / 0.098 |
| day: partly cloudy, level view (half ground) / looking down | 0.161 / 0.152 | 0.091 / 0.049 |
| night: moon's air / with stars / partly cloudy | 0.066 / 0.125 / 0.212 | 0.059 / 0.119 / 0.178 |

- The images: against the shaders before, the changes without the air map differ by 0.0001 % on average (six states, five
  views, raw radiance; the reflections, the ambient probe and the lights the same, the camera's render within its own
  noise), the air map by 0.04 % on average and about 1 % in the worst pixels of a twilight.
- On the CPU, in the Editor: `Evaluate` with the sun standing went from about 105 to 31 us a frame (the transmittance
  kept), with the sun moving to 72 us; an ambient probe's projection from 446 to 73 us.

2026-12-02, Quest 3 (Vulkan, development build, "GI Mobile" quality, eye textures 1680 x 1760, 72 fps throughout), the
Sky sample's bench: the headset's own GPU time of the app, medians of 10 s cases, less the same view with no sky. Two
runs, without MSAA (GPU at 456 MHz, no sky 1.19 ms) and with 4x MSAA (492 MHz, no sky 1.39 ms):

| the view held 40 degrees up, ground hidden | live, 1x | cached, 1x | live, 4x | cached, 4x |
|---|---|---|---|---|
| day, no moon: air only | 1.40 | | 1.53 | |
| day, no moon: cloud code with hardly a cloud | 3.14 | | 3.35 | |
| day, no moon: partly cloudy | 3.33 | | 3.59 | |
| day, no moon: overcast | 3.56 | | 3.79 | |
| day, crescent moon up: air only | 2.0 to 2.3 | | 2.16 | |
| day, crescent moon up: partly cloudy | 4.08 | 1.21 | 4.36 | 1.27 |
| day, crescent moon up: overcast | 4.46 | 1.21 | 4.69 | 1.30 |
| night: partly cloudy | 4.21 | 2.20 | 4.47 | 2.28 |
| day, crescent moon up, partly cloudy, drifting, so the cache is redrawn | 4.08 | 1.20 | 4.36 | 1.29 |

- The two moon states come from a fault in the bench of these runs: the night cases changed the moon's phase and the day
  cases did not set it back, so the day of the first round (the scene's new moon) is "no moon", and the later rounds have
  a moon. The cached cases are the same with and without (the first round's agree within 0.04 ms). Fixed since.
- The cache saves 2.1 ms of the 13.9 ms a frame has at 72 Hz on a partly cloudy day with no moon (1x), 2.9 ms with a
  moon up, and 2.0 ms at night; drawing it again while the clouds drift does not show.
- Of the live day sky, the cloud code costs 1.7 ms before there is a cloud to speak of, and a moon up 0.7 ms.
- 4x MSAA: the frame with no sky went from 1.19 to 1.39 ms and the cached day sky's frame from 2.40 to 2.66 ms, at an
  8 % higher clock in the second run: at one clock about 0.5 ms more for that frame. The log does not show the eye
  buffers' sample count. MSAA does not smooth anything inside the sky: the skybox is shaded once a pixel.

- Not per pixel, CPU and GPU to a readback, medians over an empty wait of 0.12 ms: `Evaluate` with nothing changed 0.26 ms;
  with the sun's sky-view redrawn 0.52 ms; with every table redrawn 0.79 ms; the ambient probe's render 0.29 ms; its
  projection on the CPU 0.47 ms. These are at the method's resolution: read them as "under a millisecond".

## 2026-12-03

2026-12-03, dev PC (GTX 1080), the skybox before and after the smaller programs and the stars as quads, in one run, best
of 9 (the night with stars includes drawing their quads):

| 1920 x 1080 of sky, ms | before | after |
|---|---|---|
| day: air only | 0.058 | 0.048 |
| day: partly cloudy | 0.120 | 0.117 |
| night: moon's air only | 0.057 | 0.048 |
| night: moon's air and stars | 0.118 | 0.059 |
| night: partly cloudy | 0.177 | 0.126 |

A flat colour is 0.045 in the same run: a cloudless day's air is now next to it, and the stars cost 0.011 where they cost
0.061. A small step of the haze, which redrew every table in a frame, is now spread over four (not timed per frame).

Against Unity's `Default-Skybox` (its procedural sky: the air worked out in the vertices, a sun disc, a ground; no
clouds, moon or stars), same day and machine, one run, best of 9, drawn on a sphere of 180 x 90 segments:

| 1920 x 1080 of sky | ms | over the flat colour |
|---|---|---|
| a flat colour | 0.044 | |
| Unity `Default-Skybox`, looking up / level | 0.058 / 0.056 | 0.014 / 0.012 |
| Dynamic Sky, day: air only | 0.080 | 0.036 |
| Dynamic Sky, day: partly cloudy, looking up / level | 0.159 / 0.157 | 0.115 / 0.113 |
| Dynamic Sky, day: overcast | 0.182 | 0.138 |

2026-12-03, same machine, the skybox before and after the fixes to the stars, the discs and twilight (scaled tables,
the clouds' sunlight from their own height), old and new interleaved, two runs each, `scripts/SkyCost.cs`: every case
and the tables' and probe's work agree within the runs' own spread (day partly cloudy 0.132 and 0.133 ms before, 0.131
and 0.127 after). The extra redraws in a twilight, four sun views and air maps where there was one and up to four ambient
probes a second while time runs, were not timed over a running day; each is the row above for it. Not measured on a
headset.

The Sky sample's bench has a case for it too (`SkyBench`'s Compared Skybox); not yet run on a headset.

One cloud layer or two (**Cloud Layers**), same day and machine, one run, best of 9; a layer left out is skipped by a
branch on a uniform, and does not dim the sun and moon. With both, the images are the same as before the setting:

| 1920 x 1080 of sky, day, partly cloudy | ms |
|---|---|
| both layers | 0.165 |
| cumulus only | 0.153 |
| cirrus only | 0.141 |
| no clouds (air only) | 0.081 |

Either layer alone keeps most of the cloud code's cost: what the two share is the larger part. Not measured on a headset.

With the caches, same day and machine, before that change:

| 1920 x 1080 of sky | live ms | from the sky cache ms |
|---|---|---|
| day: partly cloudy | 0.205 | 0.055 |
| day: overcast | 0.260 | 0.056 |
| night: partly cloudy (stars live) | 0.259 | 0.118 |

Drawing the caches, CPU and GPU to a readback, medians over an empty wait of 0.18 ms: the sky cache (1024) and the
reflections (128) both drawn whole 1.3 ms; one frame's step of both while the clouds drift 0.31 ms. With the default
interval of 1 s a drawing takes 16 frames.

2026-12-03, Quest 3, same settings (4x MSAA, 72 fps, GPU clock level 3, 492 MHz on every line), with the atlas sampled
in full precision (the fix of the white sky) and the bench measuring every sky with each setting that changes its cost;
three rounds of 10 s. GPU time over the view with no sky (1.39 ms). The sunset is the sun 11 degrees down, seen towards
it: stars above, the glow along the horizon. Every case is screenshot, and the pictures were looked at:

| Quest 3, over no sky, ms | full | cumulus only | sky cache | Super Cheap |
|---|---|---|---|---|
| day: air only | 0.71 | | 0.76 | 0.68 |
| day: partly cloudy | 1.84 | 1.66 | 0.79 | 1.08 |
| day: overcast | 2.08 | 1.96 | 0.79 | 1.19 |
| sunset: air and stars | 0.79 | | 0.81 | 0.71 |
| sunset: partly cloudy | 1.72 | 1.53 | 0.83 | 1.05 |
| night: air and stars | 0.76 | | 0.80 | 0.68 |
| night: partly cloudy | 1.96 | 1.74 | 0.80 | 1.17 |

- A skybox of one colour 0.41, Unity `Default-Skybox` 0.40, the cloud code with hardly a cloud in a day sky 1.62; a
  partly cloudy day with the clouds drifting 1.85 live and 0.79 from the sky cache.
- The sky cache costs the same whatever the sky, 0.76 to 0.83 ms: it saves 1.05 ms of a partly cloudy day and 1.3 ms of
  an overcast one, and nothing where there are no clouds.
- Where there are no clouds the sky is about 0.1 ms dearer than in the runs below (day 0.60 to 0.71, Super Cheap 0.63 to
  0.68, night 0.68 to 0.76); with clouds it is within 0.03 ms. The same day's run with the atlas still read in half
  precision had the day at 0.59, so full precision sampling is the likely cause; the two were not compared in one run.

2026-12-03, Quest 3, same settings (4x MSAA, 72 fps, GPU clock level 3), with what the comparison below kept; three
rounds of 8 s. GPU time over the view with no sky (1.38 ms). The first column is the sky before the day's smaller
programs and quads (a run with the half precision code still in), the second before the changes of the comparison:

| Quest 3, over no sky, ms | start | before | now |
|---|---|---|---|
| a skybox of one colour / Unity `Default-Skybox` | 0.37 / 0.39 | 0.39 / 0.41 | 0.40 / 0.41 |
| day: air only | 1.09 | 0.79 | 0.60 |
| day: cloud code with hardly a cloud | 1.94 | 1.85 | 1.58 |
| day: partly cloudy / cumulus only | 2.30 / 2.00 | 2.19 / 1.91 | 1.83 / 1.67 |
| day: overcast | 2.63 | 2.51 | 2.09 |
| night: air and stars / partly cloudy | - / 3.36 | 0.84 / 2.26 | 0.68 / 1.95 |
| Super Cheap: day air only / partly cloudy | 1.02 / 1.36 | 0.91 / 1.40 | 0.63 / 1.08 |
| Super Cheap: day overcast / night partly cloudy | 1.47 / 1.36 | 1.48 / 1.40 | 1.16 / 1.16 |

- The air alone is 0.2 ms over a plain colour, in either quality.
- A partly cloudy day has gone from 2.30 to 1.83 ms, a partly cloudy night from 3.36 to 1.95, and Super Cheap's partly
  cloudy day from 1.36 to 1.08.

2026-12-03, Quest 3, same settings, one run of temporary variants side by side to choose what to keep (three rounds of
7 s, each variant a skybox material of its own; every round within 0.07 ms of its case's median):

| Quest 3, over no sky (1.39 ms) | ms |
|---|---|
| a skybox of one colour | 0.38 |
| full sky, no clouds | 0.79 |
| the same without the discs / without the ground / without either | 0.60 / 0.74 / 0.55 |
| full sky, partly cloudy | 2.20 |
| cloud noise at the hardware's mips | 2.05 |
| shadow taps at a mip level | 2.11 |
| the clouds' constants worked out on the CPU | 2.20 |
| without the discs | 2.00 |
| Super Cheap, no clouds / in full precision | 0.90 / 0.97 |
| Super Cheap, no clouds, without the moon / and in full precision | 0.80 / 0.88 |
| Super Cheap, partly cloudy / in full precision | 1.41 / 1.49 |

Kept: the hardware's mips, the taps at a level, the discs as quads and a Super Cheap program without moonlight (which
was the 0.1 ms between Super Cheap and the full sky). Not kept: constants from the CPU (nothing to gain: the driver
lifts them itself, presumably) and full precision in Super Cheap (slower). What the ground costs, 0.05 ms, stays.

2026-12-03, Quest 3, same settings (4x MSAA, 72 fps, GPU clock level 3), after the smaller programs and the stars as
quads; three rounds of 8 s. GPU time over the view with no sky (1.38 ms), beside the run below, which is the one before
these changes (it also had the half precision code since taken out, which made the full sky about 0.1 ms slower, and
a run apart, so differences of 0.1 ms say little):

| Quest 3, over no sky, ms | before | after |
|---|---|---|
| a skybox of one colour / Unity `Default-Skybox` | 0.37 / 0.39 | 0.39 / 0.41 |
| day: air only | 1.09 | 0.80 |
| day: cloud code with hardly a cloud | 1.94 | 1.81 |
| day: partly cloudy / cumulus only / drifting | 2.30 / 2.00 / - | 2.20 / 1.90 / 2.18 |
| day: overcast | 2.63 | 2.51 |
| night: air and stars | - | 0.83 |
| night: partly cloudy | 3.36 | 2.27 |
| Super Cheap: day air only / partly cloudy / overcast / night | 1.02 / 1.36 / 1.47 / 1.36 | 1.04 / 1.39 / 1.49 / 1.41 |

- The program without clouds takes a cloudless day from 1.09 to 0.80 ms, 0.41 over a plain colour.
- A partly cloudy night goes from 3.36 to 2.27 ms, and a clear night with its stars costs what a cloudless day does.
- Super Cheap, which had no smaller program in this run, cost more than the full sky on a cloudless day (1.04 against
  0.80). With one since, in a second run the same night, it is 0.91 ms (the full sky 0.79; on the PC 0.047 against 0.048
  before). Its other cases and the full sky's were within 0.04 ms of the first run. Why Super Cheap still costs 0.12 ms
  more than the full sky without clouds has not been found.

2026-12-03, Quest 3, same settings (4x MSAA, 492 MHz, 72 fps), with Super Cheap, half precision, and a skybox of one
colour; three rounds of 8 s. GPU time of the app, and less the 1.41 ms of the view with no sky (rounds two and three:
the first round's first three cases ran 0.4 ms high while the app was still starting):

| Quest 3, the view held 40 degrees up | GPU ms | over no sky |
|---|---|---|
| no sky | 1.41 | |
| a skybox of one colour | 1.78 | 0.37 |
| Unity `Default-Skybox` | 1.80 | 0.39 |
| Dynamic Sky, day: air only | 2.50 | 1.09 |
| day: cloud code with hardly a cloud | 3.35 | 1.94 |
| day: partly cloudy / cumulus only | 3.71 / 3.41 | 2.30 / 2.00 |
| day: overcast | 4.04 | 2.63 |
| night: partly cloudy | 4.77 | 3.36 |
| half precision: day air only / partly cloudy / overcast / night | 2.54 / 3.68 / 3.95 / 4.71 | 1.13 / 2.27 / 2.54 / 3.30 |
| Super Cheap: day air only / partly cloudy / overcast / night | 2.43 / 2.77 / 2.88 / 2.77 | 1.02 / 1.36 / 1.47 / 1.36 |

- Super Cheap takes a partly cloudy day from 2.30 to 1.36 ms and a night from 3.36 to 1.36 ms.
- The half precision switch was taken out again after this run. It gained next to nothing: from -0.04 ms (air only, slower) to 0.09 ms (overcast). Whether the driver ran it
  in 16 bits was not checked. The full sky here is also about 0.1 ms slower than in the run below, which had the same
  clock and baseline: the change that made room for half precision (the light exposed in the vertices, more values
  passed to the pixels) is the likely cause.
- Default-Skybox costs what a skybox of one colour does: the air of Dynamic Sky is 0.65 to 0.7 ms more than that even
  in Super Cheap.

2026-12-03, Quest 3, the same bench and build settings with 4x MSAA, after the live sky's changes of both days (the
per-frame work in the vertices, the air map, cloud light only where there is cloud, the ground and the exposure).
Against the 4x MSAA run below: the same view with no sky at 1.39 ms in both, the GPU at 492 MHz in both; three rounds
agreeing within 0.1 ms, all 72 fps.

| GPU ms over no sky, 4x MSAA | before | after |
|---|---|---|
| Unity `Default-Skybox` | | 0.40 |
| day, no moon: air only | 1.53 | 0.98 |
| day, no moon: cloud code with hardly a cloud | 3.35 | 1.84 |
| day, no moon: partly cloudy | 3.59 | 2.21 |
| day, no moon: overcast | 3.79 | 2.52 |
| day, partly cloudy, cumulus only / cirrus only | | 1.89 / 1.77 |
| night: partly cloudy | 4.47 | 3.30 |
| day, partly cloudy / overcast, from the sky cache | 1.27 / 1.30 | 1.02 / 1.02 |
| night: partly cloudy, from the sky cache | 2.28 | 2.12 |
| day, partly cloudy, drifting (live / from the sky cache) | 4.36 / 1.29 (a moon up) | 2.22 / 1.06 |

- A partly cloudy day is 1.4 ms cheaper of the 13.9 ms a frame has, a night 1.2 ms. The sky is still 5.5 times
  `Default-Skybox` (air only 2.5 times), and the sky cache now saves 1.2 ms of it by day, where it saved 2.3.
- A first run of this bench measured nothing: URP draws a camera's `Skybox` component even when it is disabled, so
  every case after the compared skybox drew no sky. The bench now adds the component for that case only, and the script
  warns of a case that costs nothing.

## 2026-12-06

2026-12-06, Playground on Quest 3, Vulkan, Mobile at 72 Hz, with surface texture caching on.
The table gives the range of the two six-second Unity XR app GPU medians, in ms. The GPU clock
varied between 492 and 640 MHz over the run.

| Sky | Dynamic reflections | Spawn | Looking up from spawn |
|---|---|---:|---:|
| Full | On | 9.85–10.07 | 10.01–10.14 |
| Cached | On | 10.09 | 10.06–10.56 |
| Super Cheap | On | 9.89–10.45 | 9.98–10.10 |
| Full | Off | 10.07–10.10 | 9.69–10.17 |
| Cached | Off | 10.08 | 9.64–10.00 |
| Super Cheap | Off | 9.70–9.81 | 9.54–9.93 |

All six held a 13.89 ms 95th-percentile frame interval in both views. Super Cheap with
reflections off had the lowest median, while changing the sky alone yielded little in this
scene. Full with reflections on keeps both cloud layers, stars and sky cubemap updates
with similar frame pacing. These are whole-application times, including scene rendering.

The follow-up `-demoScene Playground -playgroundScaleBench` kept cached surface textures,
Full sky and reflections while varying the eye resolution. It used the same two views,
timing windows and reverse-order repeat.

| Resolution scale | Per eye | Spawn GPU (ms) | Looking up GPU (ms) |
|---|---:|---:|---:|
| 100% | 1680 × 1760 | 9.47–10.32 | 10.01–10.35 |
| 95% | 1596 × 1672 | 9.79–10.27 | 9.87–10.13 |
| 90% | 1512 × 1584 | 9.49–9.88 | 9.90–10.21 |
| 85% | 1428 × 1496 | 9.73–10.00 | 9.80–9.99 |

The frame interval's 95th percentile was 13.89 ms at every scale. The median gains overlap
the variation between rounds, so the Mobile default keeps 100% resolution.

| Date and change | GTX 1080, D3D12 |
|---|---|
| 2026-12-06, paused updates and reflection cleanup after `2345f20` | With a settled sky and ambient and reflection updates disabled, median paused CPU update was 0.047 µs versus 32.907 µs for the former `Advance(0)` plus `Evaluate()` path, replayed in the same Editor session over eight alternating 4,000-call rounds. The updated 1920 × 1080 benchmark measured 0.139 ms Full and 0.076 ms Super Cheap for a partly cloudy day (best of nine rounds). Median CPU plus GPU to readback was 0.531 ms for a sun-view update, 0.923 ms for all tables, 0.310 ms for ambient probe rendering, 0.759 ms for the whole reflection cubemap and 0.329 ms for a reflection step. |
| 2026-12-06, removed the optional sky texture cache after `1e8ea64` | At 1920 × 1080, Full partly cloudy was 0.148 ms and Super Cheap was 0.080 ms (best of nine rounds). The reflection cubemap took 0.766 ms whole and 0.356 ms per sliced step (median CPU plus GPU to readback). Post-removal measurements only. |

## 2026-12-10

14:08, `scripts/quest-sky-bench.ps1` on Quest 3, development build, Vulkan, Mobile at 72 Hz, GPU at 492 MHz
throughout. The headset's own GPU time in ms, median of 18 samples, over a view that draws no sky (1.66 ms).

| Over no sky, ms | Full | Cumulus only | Super Cheap |
|---|---:|---:|---:|
| Day, air only | 0.66 | | 0.64 |
| Day, partly cloudy | 1.76 | 1.55 | 1.06 |
| Day, overcast | 1.94 | 1.75 | 1.12 |
| Sunset, partly cloudy | 1.78 | 1.56 | 1.07 |
| Night, partly cloudy | 1.90 | 1.62 | 1.13 |

A flat colour skybox cost 0.32 ms and the compared skybox 0.46 ms.

## 2026-12-23

23:54, `scripts/ExposureCost.cs`, AMD Radeon(TM) Graphics, Direct3D 12, in the Editor, colour table of 32: Auto Exposure adapts to the room and keeps highlights, after
`c5e7cf9`. Three runs one after the other; a row's times are the medians of 14 rounds, in which the rows take turns.

| An empty view, 3840 x 2160, over the same without post-processing | ms |
|---|---:|
| no post-processing (reference, by itself) | 2.06 / 2.10 / 2.06 |
| AgX, LDR grading, as before | 3.29 / 3.64 / 3.37 |
| AgX, HDR grading, highlights kept | 2.67 / 2.82 / 2.55 |

| On the CPU | before, µs | after, µs |
|---|---:|---:|
| what the eye adapts to, of 64 x 64 pixels, one frame in eight | 1,201 / 1,172 / 1,282 | 214 / 158 / 169 |
| the curves, when the exposure has moved 0.05 EV | 375 / 374 / 405 | 120 / 144 / 141 |

- **HDR grading costs less than LDR,** by 0.6 to 0.8 ms at this size: the tonemapper runs in the table's 32,768 texels instead of in every pixel. The Quest's on-tile pass and the web were not
  measured.
- **The metering camera's picture costs 0.35 to 0.67 ms more,** one frame in eight, as it covers the whole width of a wide screen instead of its middle square: 4.45 from 3.78 ms outdoors in Playground,
  5.14 from 4.79 in the cabin, the CPU's 0.25 to 0.37 ms included (medians of 34 rounds in turn). In a headset an eye's view is about square, so there it is the same picture as before.

## 2026-12-24

03:12 and 04:18, AMD Radeon(TM) Graphics, Direct3D 12, in the Editor, colour table of 32: the exposure rests in the dark, and highlights are kept by daylight only, after `d845b3b`.

| On the CPU | before, µs | after, µs |
|---|---:|---:|
| what the eye adapts to, of 64 x 64 pixels, one frame in eight | 39 / 47 | 51 / 66 |
| the curves, when the exposure has moved 0.05 EV | 65 / 56 | 66 / 57 |
| how light it is outdoors, every frame | | 0.5 / 0.6 |

The first two rows are of both versions in one script, their calls in turn: medians of 400 rounds, two runs. The last is from `scripts/ExposureCost.cs`.

| An empty view, 3840 x 2160, `scripts/ExposureCost.cs`, after / before / after | ms |
|---|---:|
| no post-processing (reference) | 2.20 / 2.18 / 2.08 |
| AgX, HDR grading, highlights kept, over the reference | 2.68 / 2.70 / 2.17 |

- **The metering takes 12 to 19 µs more,** one frame in eight, as it also weighs how well each pixel is seen. The curves and the GPU's part cost the same.
- The GPU was slower than on 2026-12-23 in all rows. Not measured: the Quest and the web.

13:40, AMD Radeon(TM) Graphics, in the Editor: the ambient light goes evenly from one drawing to the next, after `360fc26`.

| | before | after |
|---|---:|---:|
| Drawings of the ambient light in Playground's day (day 150) | 49 | 83, of them 68 in the twilights |
| Within a drawing: 32 x 32 pixels, read back and added up on the CPU, µs | 80 | the same |
| A frame's step from one drawing to the next, on the CPU, µs | 0.4, for up to a second after each | 0.4, all day |

- **What reads the ambient light has more to do,** as it changes in every frame of a short day's dusk and dawn: for Texel Linked GI a bounce ([its log](../texel-linked-realtime-gi/performance.md), the same day).
- After the time is set the light is drawn twice, 3 frames apart. Not measured: the GPU, whose work for a drawing is the same.

## Scene context

In the Rooms Sky scene (the L-shaped house of the Traced GI Rooms sample, lit by this sky): the east window of Room 3
throws a sun patch on the floor and the whole room is lit by the sky's
bounce; the same view with the sun off keeps the sky's bounce alone.
