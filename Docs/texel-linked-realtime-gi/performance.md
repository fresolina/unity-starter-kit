# Texel Linked Realtime GI: measured performance

Until 2026-12-19 the scene now called Playground was Playground 2, which the entries call it; their Playground is an older scene that is gone.

Measurements of the package, oldest first. The design is in [design.md](design.md); costs expected before anything was
measured are there too.

## 2026-12-17 18:55: the bake's rays on the GPU (step 2)

Dev laptop: AMD Ryzen AI 7 PRO 350 with its integrated Radeon 860M, 30 GB, Direct3D 12, Unity 6000.7.0f1, in the Editor.
`scripts/TexelLinkedGiBakeTime.cs`: copies of the Rooms sample side by side, 20 m apart, baked at 4,096 rays a texel without
writing anything. The rays are correlated multi-jittered, offset as Wächter and Binder, in coordinates relative to the
volume. Tracing is the GPU's dispatches and the records read back, 16 bytes a ray, in slices sized to about 100 ms; the rest
of the bake is still the CPU's, turning every ray's record into links.

| Scene | Triangles | Texels | Rays | Traced on | Tracing | Bake in all |
| --- | --- | --- | --- | --- | --- | --- |
| 1 copy (reference) | 1,476 | 11,838 | 48.5 million | CPU | | 12.0 s |
| 1 copy | 1,476 | 11,838 | 48.5 million | GPU | 0.68 s, 71 million a second | 6.2 s |
| 3 copies | 4,428 | 35,136 | 143.9 million | GPU | 2.27 s, 64 million a second | 19.6 s |
| 4 copies | 5,904 | 46,975 | 192.4 million | GPU | 3.25 s, 59 million a second | 25.5 s |

The one copy on the GPU, measured twice: 0.73 s and 0.68 s tracing. With its records 20 bytes a ray, turned into structures
on one thread, it took 2.6 s: the GPU's dispatches took 10 to 20 ms a slice of 2 million rays, and the rest was reading and
converting. The sample as it is saved (1,024 rays a texel, 12.1 million rays) bakes in 2.8 s, against 4.4 s on the CPU's
tree in step 1.

Step 2's target is met: 192 million rays, more than Playground 2's 184 million, trace in 3.25 s, under 5 s. The bake in all
is not: most of its 25.5 s is the CPU reading the records, which step 3 moves to the GPU. Not measured: the GPU's time alone,
a discrete GPU.

## 2026-12-17 21:28: filtered links, the filter on the GPU, the bake in the Editor's updates (step 3)

Dev laptop as above. `scripts/TexelLinkedGiBakeTime.cs`, now run in the Editor's updates, at 4,096 rays a texel; links held to
64 a texel. "GPU" is the dispatches of the trace and filter kernel with their results read back; "worker time" adds up the
time slices took on the CPU's worker threads (half its cores), merging candidates and holding them to the budget.

| Scene | Texels | Rays | GPU | Bake in all | Slowest stages |
| --- | --- | --- | --- | --- | --- |
| 1 copy | 11,838 | 48.5 million | 0.54 s | 3.2 s | links 1.84 s (worker time 2.33 s), buried sample points 0.62 s, texels 0.35 s |
| 3 copies | 35,136 | 143.9 million | 2.34 s | 10.6 s | links 6.46 s (worker time 7.60 s), buried sample points 2.14 s, texels 1.24 s |

Before the budget coarsened its links in batches, one at a time through a sorted set, the one copy took 5.8 s, 7.16 s of
it worker time; before the filter moved to the GPU, every ray's record came back to the CPU and the one copy took 6.2 s,
four copies 25.5 s (step 2, above). The Rooms sample, saved at 4,096 rays, bakes in 4.1 s with the Editor responsive
throughout. Step 4's targets, the clone under 5 s and three copies under 15 s, are met. Three copies hold 35,136 texels and
about 15,000 nodes; four would pass the 65,535 a volume holds until step 4 numbers nodes per room.

Links against the light along four times the rays (`TexelLinkedGiLinkError`, 56 s in the Editor's updates): a flashlight in
each of the Rooms sample's seven rooms, the error of its first bounce, the mean over rooms and the worst room.

| Budget | Smoothing | Links a texel | Error | Worst room |
| --- | --- | --- | --- | --- |
| no links | none | | 3.2 % | 3.7 % (Room 1) |
| 64 | 0.5 | 32.1 | 16.3 % | 19.6 % (Room 1) |
| 64 | 1 | 31.0 | 16.3 % | 19.3 % (Room 1) |
| 64 | 2 | 30.6 | 16.2 % | 19.0 % (Room 1) |
| 64 | 4 | 28.9 | 15.9 % | 19.0 % (Room 1) |
| 32 | 0.5 | 16.3 | 38.1 % | 59.1 % (Room 4) |
| 32 | 1 | 16.0 | 38.2 % | 58.6 % (Room 4) |
| 32 | 2 | 15.7 | 37.9 % | 59.4 % (Room 4) |
| 32 | 4 | 15.6 | 38.0 % | 59.7 % (Room 4) |
| 16 | 0.5 | 8.2 | 68.9 % | 85.4 % (Room 1) |
| 16 | 1 | 8.2 | 69.0 % | 85.4 % (Room 1) |
| 16 | 2 | 8.0 | 69.2 % | 85.3 % (Room 1) |
| 16 | 4 | 7.9 | 69.0 % | 85.3 % (Room 1) |

The rays' own noise is 3.2 %: the rest is the budget's coarsening, as the smoothing changes little. At a budget of 64, about
31 links a texel on average, the error is 16 %, short of step 3's 15 % at 32 links; a budget of 32 leaves 16 links on average
and 38 %. Not measured: the light on screen, Quest.

## 2026-12-17 21:45: step 4, the data format and probe sites

The bake with step 4's additions: the GPU's candidates compacted before they are read back, the probe sites (2,048 rays
each on the CPU, links with their directions, the sky, a 16 × 16 map of how far each sees), the room hashes, and the data
packed with deflate. Measured with `scripts/TexelLinkedGiBakeTime.cs` in the Editor's updates, 4,096 rays a texel, a budget of 64.
AMD Radeon 860M, Ryzen AI 7 PRO 350.

| Copies | Texels | Probe sites | GPU, dispatch to read back | Read back | Bake | Longest Editor update | Largest stages |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 1 | 11,838 | 222 | 0.80 s | 28 MB | 3.3 s | 0.18 s | links 1.54 s (worker time 1.88 s), buried sample points 0.72 s, probes and writing 0.50 s |
| 3 | 35,136 | 666 | 2.78 s | 89 MB | 10.8 s | 0.24 s | links 5.25 s (worker time 6.37 s), buried sample points 2.41 s, probes and writing 1.49 s |

Against step 3's entry above (3.2 s and 10.6 s), the probes add about 0.5 s a copy and the bake's time is otherwise the same.
Step 4's targets are met: the clone under 5 s, three copies under 15 s with under 200 MB read back, no Editor update over
0.5 s. The Rooms sample's data packs to 2.3 MB. A node is now a 20-bit index on the GPU, up to 1,048,575 a volume, so
more copies fit. Not measured: the bytes read back before the candidates were compacted, the file's size before packing.

## 2026-12-17 22:40: contact occlusion's pages (step 16)

The Rooms sample baked with contact occlusion at its default radius of 12 cm (4,096 rays a texel, 256 rays a subsample, 8 ×
8 subsamples a texel): occlusion on 5,579 of the light texture's 256 × 188 pixels, padding included, kept in 343 pages of
34 × 34 bytes, 387 KB on the GPU, against 752 KB for the dense texture of 4 × 4 values a pixel. The bake took 3.9 s in
all, against 3.3 s without it in the entry above. Not measured: its cost per pixel, on the laptop or on Quest (step 13).

## 2026-12-18 13:45: the update's dispatches and the frame on Quest 3 (part of steps 9b and 13b)

Quest 3, Vulkan, "Mobile" quality, 1680 × 1760 an eye, MSAA 4, foveation off, 90 Hz asked for, `debug.oculus.gpuLevel` left at 3: 640 MHz,
but for 6 s at 492 MHz in the first case's first round (nothing changing, shadows). `de7678a` with a GPU marker added per dispatch, a development build. `scripts/quest-texel-linked-gi-bench.ps1`: the Rooms
sample from its own camera, two rounds of 4 s a case, the second in reverse order. 9,478 texels, 13,392 nodes, 596,288 link slots,
7,016 padding pixels. Medians; both rounds where they differ.

The frame, without the markers recording, with the lights' realtime shadows and without:

| Case | GPU, shadows | GPU, no shadows | FPS, shadows / none |
| --- | --- | --- | --- |
| GI off (reference) | 13.6, 14.5 ms | 10.8, 10.7 ms | 62 / 82 |
| Nothing changing | 17.3, 16.9 ms | 13.1, 13.3 ms | 53 / 68 |
| A lamp flickering | 15.7, 17.0 ms | 13.2, 13.6 ms | 52 / 66 |
| The flashlight on, still | 17.6, 17.8 ms | 13.7, 13.7 ms | 51 / 65 |
| The flashlight turning | 16.5, 19.7 ms | 14.2, 14.1 ms | 49 / 63 |
| A door swinging | 19.5, 19.6 ms | 14.6, 16.0 ms | 46 / 56 |
| The sun turning | 18.8, 18.6 ms | 13.7, 12.7 ms | 52 / 65 |

The update's dispatches, in ms a frame, each by its own marker, with shadows (without, they are the same within 0.01 ms, the door's
whole update aside). A pyramid's levels are summed here; each is 0.003 to 0.011 ms:

| Dispatch | Lamp flickering | Flashlight turning | Sun turning | Door swinging (5 lights drawn) |
| --- | --- | --- | --- | --- |
| Drawing the lights' views | | 0.059 | 0.065 | 1.09 |
| Inject (scatter) | | 0.053 | 0.070 | 1.18 |
| Clear flux | | 0.010 | 0.010 | 0.049 |
| Push down, 5 levels | | 0.016 | 0.017 | 0.088 |
| Direct | | 0.006 | 0.007 | 0.031 |
| Clear direct | 0.006 | 0.012 | 0.012 | 0.036 |
| Add direct (a dispatch a light that is on) | 0.053 | 0.065 | 0.052 | 0.052 |
| Outgoing | 0.015 | 0.014 | 0.015 | 0.015 |
| Levels, 5 | 0.034 | 0.034 | 0.033 | 0.033 |
| Sky through the openings | | | | 0.011 |
| Gather | 0.136 | 0.131 | 0.131 | 0.128 |
| Filter | 0.018 | 0.018 | 0.018 | 0.018 |
| Padding | 0.012 | 0.012 | 0.012 | 0.013 |
| **The whole update** | **0.28** | **0.44** | **0.45** | **2.8, 3.4** |

The rooms' mean light adds 0.02 ms in the frames that read it back. While nothing changes nothing is dispatched. The whole
update's 95th percentile is 1.1 ms with the flashlight turning, where the single dispatches' is close to their median: probably the
compositor interrupting it.

The headset's own profiler (`scripts/quest-gpu-profile.ps1`, 3 to 4 frames a case; its times are higher, so compare them with each
other only) agrees: with the flashlight turning, compute 0.4 to 0.6 ms and the light's view 0.07 ms.

| Render pass | Nothing changing, shadows | No shadows | Flashlight turning, shadows | No shadows |
| --- | --- | --- | --- | --- |
| Eye texture | 18.4 to 19.6 ms | 15.1 to 16.2 ms | 20.4 ms | 15.5 to 16.7 ms |
| Sun's shadow map, 2048 × 2048 | 0.07 ms | | 0.08 ms | |
| Lamps' shadow atlas, 2048 × 1024 | 0.12 ms | | 0.13 ms | |

- **The update is cheap, reading the light is not.** GI on costs 2.4 ms a frame without shadows and 2.4 to 3.8 ms with them while nothing
  is dispatched: it is all in the eye texture's pixels, about five times the flashlight's whole update.
- **Realtime shadows** cost about 4 ms with GI on (2.8 to 3.8 ms with it off), of which drawing the maps is 0.2 ms: the rest is
  in the eye texture's pixels (hard shadows, as the entry below found).
- **A door** misses its 1 ms: every light in reach is drawn again, the flashlight too though it was off. Nearly all of it is the
  three lamps' six faces each.
- The gather reads 4.5 million link slots a millisecond, empty ones included.

Not measured: more copies of the Rooms, smaller link budgets and other link formats (the rest of step 9b); which part of the
pixel's cost is the light, the contact occlusion or Reflections Follow Light; the laptop. The first case's first round still had 38
bounces to settle in its window; the bench now waits before it. With no baseline in the session, no change is judged here.

## 2026-12-18 14:20: what reading the light costs per pixel on Quest 3 (part of step 13b)

As the entry above, with `debug.oculus.gpuLevel` pinned at 4 by hand: 640 MHz in every case below. Foveation off, the OVR Metrics overlay on.
`scripts/quest-texel-linked-gi-bench.ps1 -Bench Trace`: nothing changing, so nothing dispatched; a start of the app per case, 13 to
20 frames each under the headset's profiler, whose times are higher than without it. The shading is the eye texture's render
stages, without the compositor's interruptions. Instructions and texture reads are means a fragment, overlay and all.

| Case, with realtime shadows | Shading, median | Over GI off | ALU | Texture reads |
| --- | --- | --- | --- | --- |
| GI off (reference) | 14.48 ms | | 161 | 3.2 |
| The light only | 15.45 ms | 0.97 ms | 168 | 3.4 |
| The light and Reflections Follow Light | 15.91 ms | 1.44 ms | 169 | 3.5 |
| The light and contact occlusion | 16.33 ms | 1.86 ms | 172 | 3.5 |
| All | 16.77 ms | 2.30 ms | 175 | 3.7 |

| Case, no realtime shadows | Shading, median | Over GI off | ALU | Texture reads |
| --- | --- | --- | --- | --- |
| GI off (reference) | 11.06 ms | | 138 | 2.8 |
| The light only | 12.00 ms | 0.93 ms | 144 | 3.0 |
| The light and Reflections Follow Light | 12.39 ms | 1.33 ms | 147 | 3.2 |
| The light and contact occlusion | 13.16 ms | 2.10 ms | 149 | 3.1 |
| All | 13.43 ms | 2.37 ms | 152 | 3.3 |

- **Of the 2.3 ms** reading the light costs, the light itself is 0.9 to 1.0 ms, contact occlusion 0.9 to 1.2 ms and Reflections Follow
  Light 0.3 to 0.5 ms. Contact occlusion adds only 4 to 6 instructions and 0.1 to 0.2 texture reads a fragment, so its cost is
  probably waiting, for its table and then the page it names; not shown by these counters.
- **Realtime shadows** cost 3.3 to 3.4 ms of shading and 0.2 ms of shadow maps, with GI or without. Lights set to hard shadows measured the
  same (16.76 ms, the same instructions, the same picture): the build drops the Low soft shadow variants that the Mobile
  quality asks for, so these are all hard shadows, and what soft ones would cost is not measured.

Without the profiler (`-Bench Pixel`), six rounds of 2.5 s, the mean GPU time of a round and the median over the rounds; a round
strays up to 1 ms from it. The first 2 s ran at 545 MHz, in one round of the first case, "All" with shadows:

| Case | Shadows | No shadows |
| --- | --- | --- |
| GI off (reference) | 14.8 ms, 61 FPS | 10.5 ms, 82 FPS |
| The light only | 15.4 ms | 11.9 ms |
| The light and Reflections Follow Light | 15.5 ms | 12.0 ms |
| The light and contact occlusion | 16.0 ms | 12.7 ms |
| All | 16.8 ms, 53 FPS | 13.0 ms, 67 FPS |

The dispatches again at level 4 (`-Bench Update`), 640 MHz throughout, agree with the entry above within 0.01 ms a dispatch: the
whole update 0.29 ms with a lamp flickering, 0.45 ms with the flashlight or the sun turning, and 2.8 ms with a door swinging (3.4 ms
with shadows, where the single dispatches still add up to 2.8 ms: probably the compositor interrupting the update).

The battery was at 45 C or so and fell from 49 % to 21 % on its charger over the runs. Not measured: soft shadows, other views, and
whether the light's own 0.9 ms is its fetch, its centroid interpolation or the light map variant it turns on.

## 2026-12-18 14:45: visible rooms first, and settling (step 8)

Windows, Editor, NVIDIA GeForce GTX 1080, Direct3D 12; the Rooms sample, 9,478 texels. The kernels of a61f39e and step 8's in one
session, through the same C#, no lights: 300 whole updates in a command buffer, waited for by a read back, 12 rounds, every other in
reverse order. A view is from the middle of a room, the camera turned one way.

| Case | Median an update | Range |
| --- | --- | --- |
| a61f39e's kernels (reference) | 0.120 ms | 0.108 to 0.134 |
| Step 8, every room every update | 0.126 ms | 0.110 to 0.137 |
| Step 8, by what is seen from each of the seven rooms | 0.113 to 0.125 ms | 0.105 to 0.179 |

- **No cost an update is shown to have changed:** every difference is within the spread. From the middle of the rooms, looking four
  ways, 55 to 100 % of the texels gather in an update, as most rooms light one in view.
- **Fewer updates:** after a lamp is switched in Play mode the bounce stops after 20 updates, where it took a fixed 64.
- **The flashlight** turning 4 degrees an update in each room: the light of the rooms in view differs by under 0.01 % from every room
  gathered every update.

Not measured: Quest 3, single dispatches, the CPU time of finding the rooms in view, and larger scenes, where skipping rooms should
save more (step 14b's copies).

## 2026-12-18 15:45: a shut door's bounce (step 9)

Windows, Editor, NVIDIA GeForce GTX 1080, Direct3D 12; the Rooms sample, 9,478 texels, no lights. The kernels before and after in one
session, through the same C#: 300 whole updates in a command buffer, waited for by a read back, 20 rounds, every other in reverse
order; run twice.

| Case | Median an update, twice | Range over both |
| --- | --- | --- |
| Before, both doors shut (reference) | 0.118, 0.116 ms | 0.113 to 0.134 |
| After, both doors open | 0.119, 0.117 ms | 0.115 to 0.156 |
| After, both doors shut | 0.121, 0.119 ms | 0.116 to 0.140 |

- **No regression:** 2 to 3 % with the doors shut, within the spread of the rounds.
- **Two dearer versions** were not kept: the leaves' light in a pass of its own for every gather (0.135 ms against 0.110), and in one
  pass with the rooms' means for every gather (0.128 ms against 0.111).
- **The swing** of 0.8 s, leaf and lights and all: the largest step of a room's mean light is 4.4 % of its brightest at 30 FPS and 1.9 % at 72.

Not measured: Quest 3; a swing's cost, which now skips the flashlight while it is off; and a scene with a front door, whose
texels get a link more.

## 2026-12-18 16:03: what the update costs on a PC, stage by stage, and a player check (step 13)

NVIDIA GeForce GTX 1080, Direct3D 12, AMD Ryzen 9 3900X, Windows 11; Unity 6000.7.0f1, in the Editor, "Desktop" quality, MSAA 4; commit
bf9974c. `scripts/TexelLinkedGiCost.cs`, 15 rounds, every other in reverse order; the GPU at 1,885 to 1,898 MHz, its memory at 5,005 MHz
throughout. Each row is that work recorded over and over, about 30 ms of it, and waited for. Milliseconds a time, the median
and the range. The Rooms sample, and two and four copies of it side by side; every light on and every room gathering.

| Stage | 1 copy: 9,478 texels, 597,440 link slots | 2 copies: 19,019 and 1,219,776 | 4 copies: 38,231 and 2,451,648 |
| --- | --- | --- | --- |
| A blit of 1024 x 1024 pixels (reference) | 0.028 (0.027 to 0.030) | 0.030 (0.029 to 0.042) | 0.032 (0.031 to 0.034) |
| A dispatch that does nothing (the floor) | 0.007 (0.006 to 0.007) | 0.008 (0.008 to 0.021) | 0.010 (0.009 to 0.011) |
| Drawing the flashlight, 1 view | 0.017 (0.016 to 0.019) | 0.024 (0.024 to 0.035) | 0.036 (0.035 to 0.067) |
| Scattering the flashlight, 1 view | 0.019 (0.018 to 0.024) | 0.020 (0.019 to 0.042) | 0.025 (0.024 to 0.033) |
| Drawing a lamp, 6 views | 0.108 (0.102 to 0.152) | 0.145 (0.142 to 0.168) | 0.236 (0.226 to 0.253) |
| Scattering a lamp, 6 views | 0.082 (0.081 to 0.084) | 0.083 (0.082 to 0.085) | 0.093 (0.091 to 0.095) |
| Drawing the sun, 1 view | 0.020 (0.019 to 0.022) | 0.026 (0.025 to 0.027) | 0.042 (0.040 to 0.048) |
| Scattering the sun, 1 view | 0.026 (0.025 to 0.026) | 0.015 (0.015 to 0.017) | 0.024 (0.023 to 0.043) |
| Clearing a light's flux | 0.008 (0.007 to 0.008) | 0.009 (0.008 to 0.009) | 0.011 (0.011 to 0.012) |
| Pushing it down, all levels | 0.028 (0.028 to 0.054) | 0.030 (0.029 to 0.031) | 0.032 (0.032 to 0.063) |
| A light's direct light | 0.009 (0.009 to 0.018) | 0.010 (0.010 to 0.012) | 0.013 (0.012 to 0.017) |
| Summing the lights, 5, 8 and 14 on | 0.042 (0.041 to 0.043) | 0.069 (0.067 to 0.090) | 0.139 (0.137 to 0.148) |
| Sky through the openings | 0.009 (0.008 to 0.010) | 0.010 (0.009 to 0.031) | 0.013 (0.012 to 0.031) |
| The rooms' mean light and doorways | 0.012 (0.011 to 0.013) | 0.013 (0.013 to 0.036) | 0.020 (0.019 to 0.023) |
| Outgoing | 0.009 (0.008 to 0.015) | 0.010 (0.010 to 0.012) | 0.013 (0.013 to 0.055) |
| Pyramid, all levels | 0.031 (0.030 to 0.035) | 0.032 (0.032 to 0.055) | 0.035 (0.034 to 0.045) |
| Gather | 0.043 (0.042 to 0.066) | 0.056 (0.055 to 0.066) | 0.097 (0.094 to 0.135) |
| Filter | 0.012 (0.011 to 0.017) | 0.013 (0.013 to 0.039) | 0.019 (0.018 to 0.035) |
| Padding | 0.008 (0.008 to 0.012) | 0.010 (0.009 to 0.011) | 0.015 (0.014 to 0.067) |

| The whole update while | 1 copy | 2 copies | 4 copies |
| --- | --- | --- | --- |
| the light bounces on, no light changing | 0.111 (0.104 to 0.122) | 0.128 (0.124 to 0.201) | 0.246 (0.192 to 0.408) |
| a lamp flickers | 0.152 (0.147 to 0.172) | 0.195 (0.190 to 0.211) | 0.383 (0.334 to 0.601) |
| the sky changes | 0.111 (0.109 to 0.150) | 0.140 (0.138 to 0.162) | 0.288 (0.281 to 0.343) |
| the flashlight turns | 0.277 (0.272 to 0.389) | 0.343 (0.335 to 0.350) | 0.580 (0.565 to 0.634) |
| the sun turns | 0.282 (0.277 to 0.336) | 0.345 (0.341 to 0.359) | 0.598 (0.586 to 0.813) |
| a door swings | 1.314 (1.270 to 1.924) | 1.557 (1.525 to 1.808) | 2.337 (2.258 to 2.517) |

While nothing changed, 100 updates gathered and drew nothing, at every size. The reference drifted by 0.2, 4.0 and 2.5 % from the first
half of the rounds to the second. The whole run again a minute later gave every median within 8 %, but for three rows (by 12 to 18 %:
the scattering of one view on 2 and 4 copies, and the bounce alone on 4). The same kernels under another name, as a comparison
of two versions is made, differed by up to 2 % in most rows and 5 % in the worst, in two of three runs; in the third by 6.5 % in one row,
and the floor read 0.012 ms for one of them. So a change under about 7 % is not shown by one run.

- **The flashlight moving** takes 0.28 ms: 0.08 ms to draw and scatter it, 0.04 to sum the lights, 0.11 for the bounce, and the rest to clear its
  light and work out the rooms'. The gather is 0.04 ms of it. Four times the texels take twice the time.
- **The number of dispatches** costs more here than what they do: one that does nothing takes 0.007 ms, and the flashlight's update has
  about 25. It is why the five small stages of the bounce cost more than its gather.
- **A door swinging** takes 1.3 ms, nearly all of it drawing and scattering the lamps, six views each, as on Quest 3.
- **Links:** 573,306 of the 597,440 slots hold one, 60 a texel, where step 3 counted 31 at the same budget: the entry below tells why.

Reading the light, per pixel: a layer filling 1920 x 1080 with the sun as the only light that reaches it, the receiver with the most
texels across the screen, with its contact occlusion; 4 and 24 such layers, the difference divided by 20. Milliseconds a screen:

| Case | A screen | Over GI off |
| --- | --- | --- |
| URP Lit (reference) | 0.216 (0.188 to 0.233) | |
| Texel Linked GI/Lit, GI off | 0.216 (0.194 to 0.248) | |
| The light only | 0.249 (0.210 to 0.293) | 0.033 |
| The light and Reflections Follow Light | 0.299 (0.283 to 0.322) | 0.083 |
| The light and contact occlusion | 0.282 (0.264 to 0.301) | 0.067 |
| All | 0.329 (0.308 to 0.340) | 0.113 |

The light alone is within the spread of the rounds; Reflections Follow Light and contact occlusion are not.

The volume's CPU time a frame, 1 copy, in edit mode: 301 frames a case, each method timed by itself, without the render thread's work.
Milliseconds, the median and the 95th percentile:

| Case | Lights | Doors | Rooms in view | Recording the update | In all |
| --- | --- | --- | --- | --- | --- |
| Nothing changing | 0.017, 0.024 | 0.008, 0.011 | 0.038, 0.050 | 0.003, 0.004 | 0.066, 0.091 |
| Nothing changing, a frame that searches for lights (every 30th) | 0.024, 0.032 | 0.008, 0.011 | 0.039, 0.046 | 0.003, 0.004 | 0.074, 0.095 |
| A lamp flickering | 0.024, 0.030 | 0.023, 0.028 | 0.042, 0.051 | 0.028, 0.034 | 0.117, 0.140 |
| The flashlight turning | 0.022, 0.029 | 0.023, 0.030 | 0.042, 0.054 | 0.049, 0.062 | 0.138, 0.173 |
| The sun turning | 0.022, 0.027 | 0.023, 0.029 | 0.042, 0.051 | 0.051, 0.067 | 0.140, 0.176 |
| A door swinging | 0.023, 0.032 | 0.031, 0.046 | 0.042, 0.055 | 0.169, 0.221 | 0.266, 0.367 |

While nothing changes more than half of it is finding the rooms in view, which nothing then reads.

**In a player** (`scripts/TexelLinkedGiPlayerProbe.cs`, a Windows development build of the sample in a project of its own, Direct3D 12): the
first enable settles after 21 bounces; a disable and enable (60 ms), a lost light texture, and the scene unloaded and loaded again each
settle to the same light and the same picture, to under 0.001 %, with no errors logged. As a control, just after loading the light differs by
47 %, and with the volume off the picture by 20 %.

The copies took long to bake: 25 s for two and 51 s for four, where three took 11 s on the laptop at step 4, nearly all of it
finishing links on the CPU.

Not measured: Quest 3 (step 13b), the dev laptop's integrated GPU, WebGPU, the render thread's CPU time, and the pixels of a whole view of the sample.

## 2026-12-18 16:15: links that groups of texels could share, and the links' error again (step 14)

The Rooms sample's bake as committed (17642b7), 4,096 rays a texel, a budget of 64. Counts, not timings: `scripts/TexelLinkedGiSharedLinks.cs`. A
group is four texels under one node of the pyramid's first level (two or three at an edge); it shares a link that all of them
have, when the smallest of their weights is within the tolerance of the largest. A slot is what the gather walks: a block of 64 lists has
as many as its fullest. The light changed is the first bounce of a flashlight in each of the seven rooms, against the same links unshared.

| Tolerance | Links left | Fewer | Slots left | Fewer | Light changed | Worst room |
| --- | --- | --- | --- | --- | --- | --- |
| nothing shared (reference) | 573,306 | | 596,288 | | | |
| 2 % | 567,827 | 1.0 % | 622,336 | -4.4 % | 0.00 % | 0.00 % |
| 5 % | 563,628 | 1.7 % | 637,696 | -6.9 % | 0.01 % | 0.02 % |
| 10 % | 552,981 | 3.5 % | 656,000 | -10.0 % | 0.09 % | 0.11 % |
| 20 % | 518,993 | 9.5 % | 664,896 | -11.5 % | 0.56 % | 0.64 % |
| 50 % | 416,368 | 27.4 % | 620,992 | -4.1 % | 2.86 % | 3.41 % |
| 100 %: any weights | 332,386 | 42.0 % | 536,896 | 10.0 % | 8.28 % | 10.17 % |

- **Not built:** at 20 %, the widest tolerance the step allowed, 9.5 % fewer links, where it asked for 30 %; and more slots to walk, not fewer, as one
  texel in a block that shares little keeps the block long.
- **Why so few:** the budget coarsens each texel's weakest links by itself, so neighbours see the same wall through different nodes. A group of
  four has 244.5 links to 90.0 different nodes.
- **What there was to win:** the gather is 0.04 of the flashlight's 0.28 ms on a GTX 1080, and 0.13 of 0.44 ms on Quest 3. 30 % fewer links
  would have saved at most 0.01 and 0.04 ms.

The links' error, with `TexelLinkedGiLinkError` as in step 3, which had failed since step 7 and is mended: a smoothing of 1, against the light along four
times the rays. Smoothing from 0.5 to 4 changes it by at most 0.4 points.

| Budget | Links a texel | Error | Worst room | Step 3, 11,838 texels |
| --- | --- | --- | --- | --- |
| no links | | 2.4 % | 2.9 % (Room 1) | 3.2 % |
| 64 | 60.5 | 14.2 % | 17.3 % (Room 1) | 16.3 % |
| 32 | 30.3 | 29.3 % | 34.5 % (Room 1) | 38.2 % |
| 16 | 15.2 | 58.9 % | 71.1 % (Room 1) | 69.0 % |

**The links a texel** were never 31 inside the rooms: step 3's mean counted the house's outside, two thirds of the texels, with 10 to 15
links each. Those inside hold the full 64 in every bake since. With the outside's texels 1 m wide, 602 of 9,478, the mean is 60.5.

Not measured: a kernel that shares links, as none was built.

## 2026-12-18 16:54: Playground 2 baked, and its links that groups could share (steps 11b and 14)

Windows, Editor, GTX 1080, Ryzen 9 3900X. The demo's Playground 2: a house of two rooms, a cellar, a cabin and the ground around them, 98 receivers and 30
occluders, 25,902 triangles, 8 openings; 4,096 rays a texel, a budget of 64, 25 cm inside and 1 m outside. One bake: 43,202 texels and 17,360 nodes above
them, 6,924 texels inside the rooms; 177 million rays, 1.1 % lost; 24.1 links a texel, 62.1 inside; 5.7 MB of data, in 29.5 s.

`scripts/TexelLinkedGiSharedLinks.cs`, as in the entry above; a group of four has on average 82.0 links to 30.3 different nodes.

| Tolerance | Links left | Fewer | Slots left | Fewer | Light changed | Worst room |
| --- | --- | --- | --- | --- | --- | --- |
| nothing shared (reference) | 1,040,041 | | 1,471,808 | | | |
| 2 % | 1,016,872 | 2.2 % | 1,567,104 | -6.5 % | 0.01 % | 0.02 % |
| 5 % | 1,001,227 | 3.7 % | 1,587,904 | -7.9 % | 0.04 % | 0.09 % |
| 10 % | 969,603 | 6.8 % | 1,608,000 | -9.3 % | 0.18 % | 0.29 % |
| 20 % | 897,300 | 13.7 % | 1,599,488 | -8.7 % | 0.67 % | 0.82 % |
| 50 % | 728,255 | 30.0 % | 1,504,768 | -2.2 % | 3.46 % | 4.41 % |
| 100 %: any weights | 599,431 | 42.4 % | 1,346,112 | 8.5 % | 14.22 % | 19.11 % |

More than on the Rooms sample, and still less than half of the 30 % asked for at 20 %: step 14 stays as decided.

Most of the texels are the ground's, which is one floor with the house's and so takes the rooms' 25 cm everywhere.

Not measured: the update's cost on this scene, on a PC or on Quest 3.

## 2026-12-18 17:14: probes and the objects that read them (step 10)

Windows, Editor, NVIDIA GeForce GTX 1080 at 1,898 MHz, Direct3D 12; the Rooms sample, 9,478 texels, 222 probe sites, 5 lights on. `scripts/TexelLinkedGiCost.cs`,
15 rounds a run, three runs in a row: no object reading the probes, which then dispatches what it did before them; 16 in each of the seven rooms; and none again.
Milliseconds a whole update, the median and the range:

| The whole update while | No objects | 112 objects | No objects again |
| --- | --- | --- | --- |
| the light bounces on, no light changing | 0.115 (0.107 to 0.158) | 0.189 (0.183 to 0.229) | 0.111 (0.105 to 0.128) |
| a lamp flickers | 0.160 (0.150 to 0.200) | 0.238 (0.227 to 0.279) | 0.155 (0.149 to 0.183) |
| the sky changes | 0.116 (0.112 to 0.135) | 0.194 (0.190 to 0.239) | 0.113 (0.111 to 0.180) |
| the flashlight turns | 0.294 (0.289 to 0.357) | 0.369 (0.360 to 0.600) | 0.281 (0.275 to 0.339) |
| the sun turns | 0.287 (0.281 to 0.582) | 0.363 (0.358 to 0.447) | 0.283 (0.275 to 0.354) |
| a door swings | 1.379 (1.354 to 2.256) | 1.413 (1.374 to 2.303) | 1.328 (1.302 to 1.433) |

By itself the sites' light takes 0.033 ms (0.033 to 0.040) and the objects' 0.029 (0.028 to 0.037), of which 0.007 each is the floor, a dispatch that does nothing. The reference blit took
0.028 ms and drifted 0.2 %.

- **0.07 to 0.08 ms an update** while the light changes and something reads the probes: two thirds more for a bounce alone, a quarter to a third more while the flashlight or the sun turns,
  within the spread for a door. Nothing while nothing changes and nothing moves.
- **It is hardly the amount of work:** the sites read 2 to 3 % of the links the gather does. It is two more dispatches, each waiting for the one before.

The CPU, finding what moved, on Playground 2 with 113 objects in rooms, 301 frames a case, median and 95th percentile: 0.077 and 0.080 ms with all still, 0.083 and 0.116 ms with
one moving, 0.43 and 0.54 ms in the frame that searches the scene, every 30th. Before that was mended, one that moved had all after it worked out again: 0.31 ms.

Not measured: Quest 3, many objects moving at once, and the pixels' cost of reading a probe against URP's ambient one.

## 2026-12-19 00:05: Playground 2's update, with its house cut at the rooms and before

NVIDIA GeForce GTX 1080 at 1,898 to 1,911 MHz, Direct3D 12, AMD Ryzen 9 3900X, Windows 11; Unity 6000.7.0f1, in the Editor, "Desktop" quality, MSAA 4; commit e833652.
`scripts/TexelLinkedGiCost.cs`, `Bakes`, 15 rounds, every other in reverse order. The scene as it is now, with two bakes of it taking turns in the same rounds: now, and
the last one before the level's floor, the roof and the house's walls were cut (428ed44). Its lights, doors and rooms are the same for both. Five lights on (the sun, three
candles and a lantern), the doors as they stand, every room gathering, 64 objects reading the probes. Milliseconds a time, the median and the range.

| | Cut | Uncut |
| --- | --- | --- |
| Texels | 19,709 | 43,199 |
| Nodes | 29,030 | 60,555 |
| Link slots | 1,227,264 | 1,484,160 |

| The whole update while | Cut | Uncut | Cut again |
| --- | --- | --- | --- |
| the light bounces on, no light changing | 0.334 (0.323 to 0.467) | 0.436 (0.407 to 0.502) | 0.344 (0.321 to 0.439) |
| one candle flickers | 0.393 (0.370 to 0.417) | 0.510 (0.462 to 0.614) | 0.393 (0.367 to 0.429) |
| all three candles flicker | 0.400 (0.394 to 0.446) | 0.513 (0.495 to 0.736) | 0.398 (0.394 to 0.482) |
| the sky changes | 0.293 (0.286 to 0.332) | 0.434 (0.418 to 0.589) | 0.291 (0.286 to 0.297) |
| all three candles flicker and the sky changes | 0.402 (0.397 to 0.441) | 0.506 (0.497 to 0.650) | 0.403 (0.396 to 0.468) |
| the sun turns | 0.580 (0.573 to 0.661) | 0.744 (0.717 to 1.234) | 0.582 (0.568 to 0.710) |
| a door swings | 0.654 (0.641 to 0.746) | 0.922 (0.897 to 1.147) | 0.644 (0.633 to 0.659) |

| Stage | Cut | Uncut | Cut again |
| --- | --- | --- | --- |
| A blit of 1024 x 1024 pixels (reference) | 0.030 (0.028 to 0.035) | | |
| A dispatch that does nothing (the floor) | 0.008 (0.008 to 0.021) | 0.011 (0.010 to 0.012) | 0.008 (0.008 to 0.014) |
| Drawing a candle, 6 views | 0.288 (0.281 to 0.315) | 0.302 (0.292 to 0.343) | 0.285 (0.272 to 0.367) |
| Scattering a candle, 6 views | 0.065 (0.064 to 0.067) | 0.076 (0.074 to 0.080) | 0.064 (0.064 to 0.065) |
| Drawing the sun, 1 view | 0.048 (0.046 to 0.056) | 0.062 (0.059 to 0.091) | 0.047 (0.047 to 0.051) |
| Scattering the sun, 1 view | 0.023 (0.022 to 0.034) | 0.051 (0.050 to 0.052) | 0.022 (0.022 to 0.023) |
| Summing the lights, 5 on | 0.045 (0.045 to 0.050) | 0.061 (0.059 to 0.088) | 0.046 (0.045 to 0.058) |
| The rooms' mean light and doorways | 0.035 (0.035 to 0.038) | 0.039 (0.038 to 0.113) | 0.035 (0.035 to 0.111) |
| Pyramid, all levels | 0.033 (0.032 to 0.036) | 0.039 (0.037 to 0.042) | 0.033 (0.032 to 0.034) |
| Gather | 0.059 (0.058 to 0.060) | 0.080 (0.077 to 0.117) | 0.059 (0.058 to 0.076) |
| Filter | 0.014 (0.014 to 0.021) | 0.020 (0.019 to 0.021) | 0.014 (0.014 to 0.025) |
| Probes, 384 sites | 0.037 (0.037 to 0.038) | 0.060 (0.058 to 0.068) | 0.038 (0.037 to 0.040) |
| Their light to 64 readers | 0.120 (0.118 to 0.123) | 0.137 (0.133 to 0.187) | 0.120 (0.118 to 0.125) |

The stages left out take 0.01 to 0.03 ms each. The reference drifted by 5.0 %. A second run with the uncut bake first and last gave the cut one 20 to 32 % less in every row of the
whole update; its reference drifted by 0.8 %. While nothing changed, 100 updates gathered and drew nothing, with either bake.

- **The cut makes every update cheaper,** by 20 to 32 %: 0.40 in place of 0.51 ms in a frame as it is played, the candles flickering and the sky moving. Most of the texels it
  saved were ground outdoors, which have few links, so the cost fell less than the texels did (54 %).
- **The objects without texels cost most:** giving 64 of them the probes' light takes 0.12 ms, twice the gather, where 112 took 0.03 ms in the Rooms sample. Not looked into.

The script was changed for this; on the Rooms sample the old and the new one, two runs each in turn, agree within their spread.

Not measured: Quest 3, the rooms out of view, the CPU, and the pixels.

## 2026-12-19 00:23: the probes' light to the objects without texels, with one room where one will do

NVIDIA GeForce GTX 1080 at 1,898 MHz, Direct3D 12, AMD Ryzen 9 3900X, Windows 11; Unity 6000.7.0f1, in the Editor, "Desktop" quality, MSAA 4; commit a76ae1b with the change.
`scripts/TexelLinkedGiCost.cs`, `Bakes`, 15 rounds, every other in reverse order. Playground 2, its house cut: 19,709 texels, 384 probe sites in 4 rooms, five lights on, 64 objects, 16 in
each room and none beside an opening. The old and the new kernel take turns in the same rounds, each twice. Milliseconds a time, the median and the range.

| | Before | Now | Before again | Now again |
| --- | --- | --- | --- | --- |
| A blit of 1024 x 1024 pixels (reference) | 0.030 (0.028 to 0.036) | | | |
| Their light to 64 objects | 0.121 (0.117 to 0.141) | 0.068 (0.065 to 0.086) | 0.124 (0.118 to 0.149) | 0.068 (0.064 to 0.070) |
| Gather (not changed) | 0.061 (0.058 to 0.069) | 0.064 (0.058 to 0.078) | 0.066 (0.063 to 0.072) | 0.063 (0.061 to 0.069) |

| The whole update while | Before | Now | Before again | Now again |
| --- | --- | --- | --- | --- |
| the light bounces on, no light changing | 0.352 (0.322 to 0.385) | 0.301 (0.271 to 0.328) | 0.353 (0.322 to 0.385) | 0.300 (0.274 to 0.412) |
| one candle flickers | 0.405 (0.370 to 0.435) | 0.349 (0.317 to 0.433) | 0.410 (0.368 to 0.500) | 0.359 (0.317 to 0.398) |
| all three candles flicker | 0.434 (0.396 to 0.480) | 0.377 (0.337 to 0.421) | 0.430 (0.399 to 0.495) | 0.384 (0.347 to 0.394) |
| the sky changes | 0.306 (0.282 to 0.341) | 0.217 (0.197 to 0.294) | 0.307 (0.284 to 0.393) | 0.229 (0.209 to 0.315) |
| all three candles flicker and the sky changes | 0.434 (0.396 to 0.450) | 0.381 (0.344 to 0.420) | 0.425 (0.400 to 0.464) | 0.365 (0.344 to 0.429) |
| the sun turns | 0.618 (0.572 to 0.797) | 0.539 (0.509 to 0.579) | 0.614 (0.571 to 0.704) | 0.540 (0.514 to 0.649) |
| a door swings | 0.653 (0.638 to 0.782) | 0.588 (0.569 to 0.645) | 0.673 (0.633 to 0.903) | 0.605 (0.569 to 0.702) |

The reference drifted by 3.2 %. After 400 bounces the objects' light was the same to the last bit with both kernels.

- **The cause:** each object went through every site of its room, and did it twice, once for the room on the other side of an opening, which counts for nothing unless it stands beside one.
  Playground 2 has 96 sites a room on average, the Rooms sample 32. The second room is now left out where it has no share.
- **Every update is 0.05 to 0.09 ms cheaper,** 10 to 29 %.
- **Tried and not kept:** leaving out sites over 3 m away, which weigh nothing: 0.074 ms against 0.069 without it. Going through the list costs, not weighing the sites.

Not measured: Quest 3, objects beside openings, which still take both rooms, and rooms with more sites.

## 2026-12-19 00:40: Playground 2 on Quest 3, and the Rooms sample again (part of step 13b)

Quest 3, Vulkan, "Mobile" quality, 1680 × 1760 an eye, MSAA 4, foveation off, 90 Hz asked for; `debug.oculus.gpuLevel` pinned at 4 by hand: 640 MHz in every case, but for the first second of the
first case's first round (545 MHz). fe5c292 with the bench extended, a development build. `scripts/quest-texel-linked-gi-bench.ps1 -Scene Playground2`, then without it: two rounds of 4 s a case, the second in
reverse order; medians, both rounds where they differ. Hard shadows, as every Quest build here. Battery 32 to 37 °C.

Playground 2, its house cut: 19,709 texels, 29,030 nodes, 1,227,264 link slots, 15,780 padding pixels, the sun and four point lights on. From where the player starts, facing the front door, and from
inside the north room:

| Case | GPU, start | GPU, inside | FPS, start / inside | The update |
| --- | --- | --- | --- | --- |
| GI off (reference) | 8.9, 9.0 ms | 10.4, 10.6 ms | 90 / 78 | |
| Nothing changing | 11.1, 11.8 ms | 13.1, 13.1 ms | 76 / 63 | 0 |
| The candles flickering | 11.9, 12.0 ms | 14.0, 14.0 ms | 70 / 59 | 0.87 ms |
| The sky moving | 12.0, 11.9 ms | 13.1, 13.9 ms | 71 / 60 | 0.76 ms in about half of the frames |
| Both, as played | 12.1, 12.0 ms | 15.1, 13.9 ms | 69 / 59 | 0.88 ms |
| The front door swinging | 12.4, 12.5 ms | 14.5, 13.2 ms | 67 / 57 | 1.31 ms |

The update's dispatches, ms a frame, beside the Rooms sample's (9,478 texels, 597,440 link slots):

| Dispatch | Playground 2, candles | Playground 2, door (1 light drawn) | Rooms, a lamp | Rooms, flashlight turning | Rooms, door (4 lights drawn) |
| --- | --- | --- | --- | --- | --- |
| Drawing the lights' views | | 0.172 | | 0.058 | 1.03 |
| Inject (scatter) | | 0.084 | | 0.054 | 1.12 |
| Clear flux, push down, direct | | 0.051 | | 0.033 | 0.134 |
| Clear and add direct | 0.123 | 0.137 | 0.059 | 0.076 | 0.082 |
| Outgoing and levels | 0.074 | 0.070 | 0.050 | 0.049 | 0.048 |
| Gather | 0.348 | 0.342 | 0.132 | 0.130 | 0.129 |
| Filter and padding | 0.049 | 0.049 | 0.030 | 0.030 | 0.030 |
| Probes | 0.104 | 0.104 | 0.094 | 0.094 | 0.094 |
| Their light to objects without texels | 0.172 | 0.173 | 0.040 | 0.040 | 0.040 |
| The rooms' mean light | | 0.096 | | | 0.022 |
| **The whole update** | **0.87** | **1.31** | **0.42** | **0.58** | **2.77** |

The Rooms sample's frame, with the lights' realtime shadows and without:

| Case | GPU, shadows | GPU, no shadows | FPS, shadows / none |
| --- | --- | --- | --- |
| GI off (reference) | 14.3, 14.8 ms | 10.8, 10.9 ms | 61 / 81 |
| Nothing changing | 17.0, 17.2 ms | 12.2, 12.2 ms | 52 / 67 |
| A lamp flickering | 15.9, 17.5 ms | 13.5, 13.6 ms | 51 / 65 |
| The flashlight on, still | 17.8, 19.7 ms | 12.7, 13.8 ms | 50 / 65 |
| The flashlight turning | 20.4, 18.5 ms | 14.6, 14.5 ms | 48 / 62 |
| A door swinging | 19.8, 19.8 ms | 16.0, 16.1 ms | 45 / 55 |
| The sun turning | 19.2, 17.8 ms | 14.5, 13.9 ms | 50 / 64 |

- **Playground 2 runs, but misses 72 Hz with this GI:** 69 FPS at the door and 59 inside as it is played. Without GI it has 90 and 78.
- **Reading the light still costs more than working it out:** 2.1 to 2.8 ms a frame while nothing is dispatched, against 0.87 ms for the update. The same as in the Rooms sample (2.3 ms).
- **The update misses its 0.6 ms** in Playground 2, and runs nearly every frame there, as the candles never hold still. The gather is 40 % of it, the objects without texels and the probes 32 %.
- **A door costs half of the Rooms sample's,** one light being drawn for it in place of four, and still misses its 1 ms.
- **Since 2026-12-18 13:45,** at the same 640 MHz, the Rooms sample's update costs 0.14 ms more (0.28 to 0.42 with a lamp flickering, 0.44 to 0.58 with the flashlight turning): the probes and the
  light they give (step 10), 0.134 ms, which did not exist then. The other dispatches are within 0.01 ms, but for a door's drawing and scattering, 0.06 ms less each with one light fewer drawn. Another session, so the frames are not compared.
- **In Playground 2 the update ran 12 times in 11 frames.** The volume updates at every context that renders, and auto exposure's metering camera is one of its own. Not fixed.

Not measured: the flashlight and the sun turning in Playground 2, which part of the pixels' cost is what there, soft shadows, the CPU, and other rooms.

## 2026-12-19 01:25 to 02:36: Baked GI beside Texel Linked GI in Playground 2 on Quest 3, with and without `centroid` (part of step 13b)

Quest 3, Vulkan, "Mobile" quality, 1680 × 1760 an eye, MSAA 4, foveation off, 90 Hz asked for; `debug.oculus.gpuLevel` pinned at 4 by hand, 640 MHz unless said. Development builds of 2a5e2b8 with the bench of
ca1bd1b. One build held Playground 2 as it is and a copy of it lit by Baked GI, baked anew (`scripts/GiComparisonScene.cs`: 136 receivers, 50 cm texels, nothing stale); Baked GI and Texel Linked GI were run in turn, twice.
`scripts/quest-texel-linked-gi-bench.ps1 -Scene Playground2`, with `-Gi Baked` and without. The same views, cached surface textures in both, and nearly the same picture. Hard shadows. Battery 36 to 40 °C.

The frame as both are now, GPU ms, the median of each of the four rounds from lowest to highest:

| Case | Baked GI, start | Texel Linked GI, start | Baked GI, inside | Texel Linked GI, inside |
| --- | --- | --- | --- | --- |
| GI off | 9.8 to 11.0 | 8.6 to 9.0 | 12.1 to 12.4 | 10.3 to 10.5 |
| Nothing changing | 16.4 to 16.5 | 10.4 to 11.8 | 20.4 to 22.5 | 13.1 to 13.3 |
| As played: candles and sky | 16.5 | 11.9 to 12.1 | 18.3 to 22.9 | 14.0 to 15.3 |
| The cabin's door swinging | 16.8 to 18.6 | 13.4 to 14.3 | 20.8 to 23.4 | 16.3 to 16.5 |
| FPS as played | 52 | 69 | 42 | 59 |

What changes the light, ms a frame:

| | Baked GI | Texel Linked GI |
| --- | --- | --- |
| GPU, nothing changing | 0 | 0 |
| GPU, the candles flickering | 0: one colour a room, worked out on the CPU | 0.87 to 0.89 |
| GPU, the sky moving | 3.5 to 4.9 in the single frames that compose, 0 to 2 in 100 | 0.75 in 54 to 87 of 100 frames |
| GPU, the front door swinging | 0: its light does not follow that door, which has no switch | 1.30 |
| GPU, the cabin's door swinging | 0.79: the light 0.60, the shadow masks 0.19 | 3.8: drawing the lights' views 1.75, the rest of the update 2.1 |
| Main thread, nothing changing | 0.37 | 0.23 to 0.27 |
| Main thread, as played | 0.43 to 0.45 | 0.26 to 0.32 |
| Main thread, the cabin's door swinging | 2.1 to 2.3, of which finding the readers 1.6 | 0.47 to 0.51 |

`centroid`, with which both packages' Lit interpolates the position, the normal and the light's UV, so that edges show no white specks with MSAA, taken out of each in a build for the test. The eye texture's shading under the
headset's profiler, nothing changing, all eight at 640 MHz:

| | Baked GI | without `centroid` | Texel Linked GI | without `centroid` |
| --- | --- | --- | --- | --- |
| Start | 16.11 ms | 10.67 ms | 10.89 ms | 7.78 ms |
| Inside | 19.79 ms | 12.81 ms | 12.77 ms | 8.82 ms |

The whole frame without the profiler, six rounds of 2.5 s, each over the same build with GI off:

| | Baked GI | without `centroid` | Texel Linked GI | without `centroid` |
| --- | --- | --- | --- | --- |
| Start | 16.5 ms (+6.1) | 11.0 ms (+3.1) | 11.3 ms (+2.5) | 8.0 ms at 599 MHz |
| Inside | 19.6 ms (+7.8) | 13.0 ms (+4.9) | 12.9 ms (+2.8) | 8.8 ms |

Without it Texel Linked GI held 90 FPS, and the headset lowered its clock to 545 and 599 MHz in the cheaper cases, so what it adds over GI off is not given. At 640 MHz the 8.0 ms would be lower still.

- **`centroid` is the largest cost found in either package:** 3.1 and 4.0 ms of Texel Linked GI's shading, 5.4 and 7.0 ms of Baked GI's. It is paid with the GI off too. Why it costs that much was not looked into.
- **Baked GI's update is the cheaper one, its pixels the dearer.** With `centroid` or without, its shading takes 2.9 to 7.0 ms more. Its shadow masks and the bounce of lights that were not baked are 0.3 to 0.9 ms each of that; the
  rest is not explained. The profiler counts no more instructions or texture reads a pixel than for Texel Linked GI.
- As played, the update's 0.88 ms is less than that difference: Texel Linked GI has the cheaper frame here. Where doors swing much, or with a Baked GI whose pixels cost the same, it would be the other way round.

The two do not do the same: Baked GI's lamps have shadow masks, its candles light a room evenly, and its texels are 50 cm against 25.

Not measured: how the picture looks without `centroid` on the headset, soft shadows, other rooms, and the whole frame as played without it. The headset restarted once between builds; the CPU level, 0 before, was not set again for
the last build.

## 2026-12-19 03:00: `centroid` against placing edge pixels by their covered samples, on Quest 3 (part of step 13b)

Quest 3 as in the entry above, 640 MHz but for 5 of the 96 windows, at 599. Playground 2 with Texel Linked GI, nothing changing. One development build of 7bd9ba2 with the variants behind a keyword, switched as it ran: 16 cases in turn, six rounds of
2.5 s, every other in reverse order. Medians of the whole frame's GPU time, and the range. Test code, not kept.

| What is interpolated as `centroid` | Start | Inside |
| --- | --- | --- |
| Position, normal and light UV (as it is) | 11.06 (10.64 to 11.40) ms | 12.87 (12.14 to 13.35) ms |
| The light's UV only | 10.90 (10.74 to 11.40) | 12.95 (12.39 to 13.64) |
| The position only | 11.03 (10.55 to 11.68) | 12.82 (12.61 to 12.92) |
| The normal only | 11.04 (10.43 to 11.61) | 12.83 (12.48 to 13.21) |
| Nothing, but moved to the covered samples | **8.71 (8.03 to 8.89)** | **9.95 (9.68 to 10.15)** |
| Nothing | 7.98 (7.64 to 8.34) | 8.86 (8.67 to 9.36) |
| Nothing, nor the values sent twice | 8.09 (7.87 to 8.23) | 8.73 (8.63 to 9.09) |

Moved to the covered samples: `SV_Coverage` says which of the four a triangle covers, and their mean place is reached with the values' derivatives, each value divided by w first, so that the step is exact on steep surfaces too.
Without that division about half of the stray pixels were left (counted in another way, so not in the table).

Stray bright pixels that the shader as it is does not have, over 48 views of 900 × 600 from the middle of the four rooms with the sun as it is, at 8 and at 17 h, MSAA 4: brighter than a 3 × 3 supersampled picture is anywhere beside them.

| | Quest 3, Vulkan | GTX 1080, Vulkan | GTX 1080, Direct3D 12 |
| --- | --- | --- | --- |
| The same shader again (noise) | 0 | 4 | not counted |
| Moved to the covered samples | 18 | 12 | 11 |
| Nothing | 364 | 169 | 113 |

- **`centroid` costs its full price as soon as one value uses it:** 2.9 to 4.1 ms a frame. Leaving it on fewer values saves nothing.
- **Moving to the covered samples saves 2.4 ms at the start and 2.9 ms inside,** and leaves a twentieth of the stray pixels. It costs 0.7 to 1.1 ms more than no protection.
- Both chips have their four samples at the standard places, and their `centroid` is the first covered sample.

Not measured: Baked GI, whose `centroid` costs 5.4 to 7.0 ms; other sample counts; WebGPU; the cost on a PC.

## 2026-12-19 04:25 to 04:43: edge pixels placed by their covered samples in both packages, on Quest 3 (part of step 13b)

Quest 3 as in the entry of 01:25, `debug.oculus.gpuLevel` pinned at 4: 640 MHz in every row below, but for some seconds at 545 and 599 MHz in "GI off" and in "nothing changing" at the start. A development build of 73583cf
with the change in both packages; Baked GI and Texel Linked GI in turn, `scripts/quest-texel-linked-gi-bench.ps1`. "Before" is the entry of 01:25, another session. Whole frame, GPU ms, both rounds, and the headset's FPS.

| Case | Baked GI, before | Baked GI, now | Texel Linked GI, before | Texel Linked GI, now |
| --- | --- | --- | --- | --- |
| Start, nothing changing | 16.4 to 16.5 | 11.5, 11.1 | 10.4 to 11.8 | 8.6, 8.6 |
| Start, as played | 16.5, 52 FPS | 11.1, 10.5, 77 FPS | 11.9 to 12.1, 69 FPS | 9.6, 10.0, 85 FPS |
| Start, the cabin's door swinging | 16.8 to 18.6 | 11.1, 12.3, 74 FPS | 13.4 to 14.3, 58 FPS | 11.7, 11.1, 72 FPS |
| Inside, nothing changing | 20.4 to 22.5 | 13.3, 12.3 | 13.1 to 13.3 | 10.0, 9.9 |
| Inside, as played | 18.3 to 22.9, 42 FPS | 13.2, 13.2, 65 FPS | 14.0 to 15.3, 59 FPS | 10.8, 10.2, 77 FPS |
| Inside, the cabin's door swinging | 20.8 to 23.4 | 14.7, 13.6, 63 FPS | 16.3 to 16.5, 51 FPS | 13.1, 13.1, 64 FPS |

What the light costs over GI off in the same session, six rounds of 2.5 s: Baked GI 2.9 ms at the start and 4.3 ms inside, Texel Linked GI 0.5 and 1.4 ms (the last two a little understated, as the clock fell in some GI off rounds).

- **Both packages gain:** Baked GI 5 to 7 ms a frame, Texel Linked GI 2 to 4. As played, Texel Linked GI now holds 72 Hz in both views; Baked GI does at the start, not inside.
- **Texel Linked GI keeps the cheaper frame as played,** by 1 to 3 ms, its update of 0.87 ms included. With the cabin's door swinging the two are alike: its update then takes 3.8 ms, Baked GI's 0.8.
- **Baked GI's pixels are still the dearer ones,** by about 2.5 to 3 ms. Its shadow masks and the bounce of lights that were not baked are about 0.5 ms each; the rest is not explained.

Stray bright pixels under Vulkan on a GTX 1080, 16 views from the middle of Playground 2's rooms, MSAA 4: Texel Linked GI 270, and 55 more with the pixels left at their centres; Baked GI 85, and 94 more. Those that stay lie along thin
things, chair legs and gaps between planks. They are not highlights: without highlights and reflections there are as many (519 against 516), so specular anti-aliasing would not take them away; 8 samples in place of 4 took a third (364).

Not measured: WebGPU and Direct3D, which keep `centroid`, and what it costs them.

## 2026-12-19 12:12 to 12:31: a door swing draws only where its leaf moves, on Quest 3 and a PC (part of step 13b)

Each light keeps its flux from outside the box a leaf moves in, and only that part of its views is drawn and scattered again (design, Direct light: drawn from each light). The light is the same to the last bit, on Direct3D 12 and Vulkan
(`ASwingingLeafDrawnWhereItMovesGivesTheLightOfAllDrawn`).

Quest 3, Playground 2, `scripts/quest-texel-linked-gi-bench.ps1 -Scene Playground2`, two builds in turn: after, before (the code of c541e81), after again; two rounds a case in each. GPU level 4 at 640 MHz in every case below (545 and 599 for some seconds of "GI off" and "nothing changing").
Battery 35 to 39 C. The frame is the mean of a round, its range over the rounds; the update and its stages are medians.

| Case | | Frame | FPS | The update | Drawing | Scattering |
| --- | --- | --- | --- | --- | --- | --- |
| The cabin's door, from inside the house | before | 12.5 to 13.3 ms | 64 | 3.86 ms | 1.75 | 0.31 |
| | after | 11.7 to 12.4 | 69 | 2.14 | 0.94 | 0.10 |
| The cabin's door, from the start | before | 11.6 | 72 | 3.84 | 1.75 | 0.31 |
| | after | 10.6 to 10.8 | 78 | 2.2 to 2.8 | 0.95 | 0.10 |
| The front door, from inside the house | before | 10.8 to 11.1 | 75 | 1.30 | 0.17 | 0.08 |
| | after | 10.8 to 11.6 | 76 | 1.21 | 0.15 | 0.02 |
| As played, no door (reference) | before | 11.1 | 77 | 0.87 | | |
| | after | 10.5 to 11.3 | 77 | 0.87 | | |

PC, GTX 1080, Direct3D 12, `scripts/TexelLinkedGiCost.cs`, the door drawn in part and whole in the same 15 rounds (commit 1634b57 and this change). Milliseconds an update, the median and the range; the reference blit drifted by 0.1 and 1.5 %.

| A door swings | In part | Whole, as before |
| --- | --- | --- |
| The Rooms sample, between Rooms 6 and 7 | 0.825 (0.796 to 0.895) | 1.400 (1.348 to 1.448) |
| Playground 2, the front door | 0.577 (0.556 to 0.593) | 0.593 (0.590 to 0.711) |

- **The cabin's door costs 1.1 to 1.7 ms less an update** and gives 5 to 6 FPS. Inside the house it still misses 72.
- **The front door gains little,** 0.09 ms: only the sun reaches it, one view, and that is drawn over its whole target whatever part is asked for.
- **What is left is drawing a lamp's faces, and not their pixels:** on the PC a view costs the same at a candle's 128 x 128 (0.28 ms for six) as at the sun's far larger one (0.049 ms). Every view draws the whole scene's mesh, so probably its vertices.
  Splitting the mesh by room, and leaving out the rooms a view cannot hold, is worth trying.
- The main thread pays 0.01 ms more for it on Quest 3.

Not measured: the first swing of a door, which draws each light whole a few times while the box it moves in is found; the web.

## 2026-12-19 13:07 to 13:24: a light's view draws only the geometry in it, and a door swing without the candle's bounce, on Quest 3 and a PC (part of step 13b)

The scene's mesh is cut into blocks of triangles that lie together, and a view leaves out those outside it or beyond the light's range (design, Direct light: drawn from each light). Every one of the 12 lights of Playground 2 and the 5 of the
Rooms sample gives every texel the same direct light to the last bit as with all of the mesh drawn, on Direct3D 12 and Vulkan. Not by rooms, as first planned: the cabin holds about 16,000 of Playground 2's 26,122 triangles.

Quest 3, Playground 2, one build of 87843ed and this change, the cases in turn in one run and the run made twice, two rounds a case in each, `scripts/quest-texel-linked-gi-bench.ps1 -Scene Playground2`. GPU level 4 at 640 MHz in every case below (545 for some seconds of
"GI off" and "nothing changing"). Battery 35 to 40 C. The frame is the mean of a round, its range over the four; the update and its drawing are medians. The second run lost its log in its last two cases, neither of them below.

| Case | Frame | FPS | The update | Drawing | Main thread |
| --- | --- | --- | --- | --- | --- |
| Inside, the cabin's door, all of the mesh in every view | 11.7 to 12.2 ms | 70 | 2.04 to 2.08 ms | 0.85 | 0.31 ms |
| Inside, the cabin's door | 11.7 to 12.0 | 71 | 1.92 to 1.95 | 0.73 to 0.75 | 0.35 |
| **Inside, the cabin's door, its candle's Indirect Multiplier 0 (baseline)** | 10.6 to 11.4 | 76 | 1.15 to 1.17 | 0.12 to 0.14 | 0.30 |
| Inside, the front door, all of the mesh in every view | 11.1 to 11.6 | 75, 76 | 1.20 to 1.22 | 0.15 | 0.28 |
| Inside, the front door | 10.9 to 11.6 | 76 | 1.13 to 1.14 | 0.08 | 0.30 |
| Inside, as played, no door (reference) | 10.4 to 11.0 | 77 | 0.86 to 0.87 | | 0.20 |
| Start, the cabin's door, all of the mesh in every view | 10.6 to 11.0 | 79 | 2.05 to 2.08 | 0.85 | 0.31 |
| Start, the cabin's door | 10.4 to 10.6 | 80 | 1.96 to 2.60 | 0.74 to 0.76 | 0.35 |
| **Start, the cabin's door, its candle's Indirect Multiplier 0 (baseline)** | 9.8 to 9.9 | 85 | 1.16 to 1.17 | 0.12 to 0.14 | 0.31 |

PC, GTX 1080, Direct3D 12, `scripts/TexelLinkedGiCost.cs`, 15 rounds, the median:

| | Blocks | All of the mesh |
| --- | --- | --- |
| Playground 2, drawing a candle's six views (two sessions) | 0.068 ms | 0.284 ms |
| Playground 2, the front door swings | 0.572 | 0.555 |
| The Rooms sample, a door swings | 0.805 | 0.816 |
| The Rooms sample, the flashlight turns | 0.356 | 0.347 |

- **The candle alone costs the cabin's door about 0.8 ms an update and 5 FPS:** 71 to 76 inside. Without its bounce the door is 1 FPS from the frame with no door moving.
- **Leaving out geometry saves little on Quest 3,** 0.07 to 0.11 ms, with 0.04 ms more on the main thread. The entry above took the vertices for the cost, from the PC's times. On the PC they were, a quarter is left; on Quest 3 they are not.
- **What the candle's views cost on Quest 3 is therefore the views themselves,** about 0.6 ms for those the door moves in. Neither their 128 x 128 pixels nor the geometry explains it. Not shown yet: each view is a render pass of its own, which a tiled GPU
  starts, loads and stores by itself. Drawing a lamp's views side by side in one target, in one pass, would tell.
- A scene of few triangles gains nothing, and loses with blocks too small: at 64 triangles a block the Rooms sample's door took 5 % longer, at 256 the same.

## 2026-12-19 14:10 to 15:00: a lamp's views in one render pass, on Quest 3 and a PC (part of step 13b)

A point light's six views lie side by side in one target of 384 x 256 pixels and are drawn in one render pass, in place of six slices and a pass each. What a target held is no longer loaded, nor its depth stored, the sun's too. All 17 lights of Playground 2 and the Rooms sample
give the light they gave before within 0.001 % of it, on Direct3D 12 and Vulkan; the rest is rounding, as a view now lies elsewhere in its target.

Quest 3, Playground 2, two builds in turn: after, before (3cbe149), after again; two rounds a case in each, `scripts/quest-texel-linked-gi-bench.ps1 -Scene Playground2`. GPU level 4 at 640 MHz in every case below (545 and 599 for some seconds of "GI off" and "nothing changing"). Battery 39 to
41 C. The frame is the mean of a round, its range over the rounds; the update and its drawing are medians.

| Case | | Frame | FPS | The update | Drawing |
| --- | --- | --- | --- | --- | --- |
| Inside, the cabin's door | before | 11.9 to 12.4 ms | 71 | 1.91 to 1.92 ms | 0.71 to 0.72 |
| | after | 11.3 to 11.8 | 71, 72 | 1.79 to 1.81 | 0.59 to 0.61 |
| Inside, the same, all of the mesh in every view | before | 12.1 | 70 | 2.01 to 2.02 | 0.83 |
| | after | 11.7 to 12.3 | 70 | 2.00 to 2.02 | 0.81 |
| Inside, the same, its candle's Indirect Multiplier 0 (baseline) | before | 10.8 to 11.7 | 76 | 1.16 | 0.12 |
| | after | 10.9 to 11.6 | 76 | 1.16 to 1.17 | 0.12 |
| Start, the cabin's door | before | 10.4 to 10.7 | 79 | 1.94 to 1.95 | 0.72 to 0.73 |
| | after | 10.1 to 10.3 | 80, 81 | 1.82 to 1.83 | 0.60 to 0.61 |
| Inside, as played, no door (reference) | before | 10.9 to 11.0 | 77 | 0.87 | |
| | after | 10.6 to 11.0 | 76, 77 | 0.87 | |

PC, GTX 1080, Direct3D 12, `scripts/TexelLinkedGiCost.cs`, 15 rounds, the median. Before is the session of the entry above, 1.5 to 2 hours earlier, so only large differences count:

| | Before | After |
| --- | --- | --- |
| Playground 2, drawing a candle's six views | 0.068 ms | 0.039 ms |
| The Rooms sample, drawing a lamp's six views | 0.094 | 0.062 |
| The Rooms sample, a door swings | 0.805 | 0.754 |

- **Kept: 0.12 ms less an update while the cabin's door swings,** beyond the spread of 0.02, and at most one FPS.
- **The passes are not what makes the candle dear on Quest 3.** About 0.48 ms of its drawing is left over the baseline, where 0.6 ms was. The sun's drawing did not change, so loading and storing cost nothing there either.
- **Leaving out geometry now saves more,** 0.21 ms in place of 0.11. Even so, neither the passes, the geometry nor the 128 x 128 pixels explain what is left. Its cause is not known.
- The cabin's door is now at 71 to 72 FPS inside.

Not measured: what is left of the drawing, part by part; the web.

## 2026-12-19 15:09 to 15:56: beside Traced Surface GI, on Quest 3

Whether Traced Surface GI can go: the user's condition was that this package is faster in every case. On Quest 3 it is.

Playground 2, the scene as it is beside a copy lit by Traced Surface GI (`scripts/GiComparisonScene.cs`, `CreateTraced`): its geometry built anew, 26,122 triangles as here, 50 cm texels at 3 levels as the scene has it, where this package has 25 cm in the rooms and 1 m outdoors; sun and cellar
lamp baked, the candles not, as their Mode is Realtime. One build of 5cc0ece with both, run in turn: Traced, Texel Linked, Texel Linked, Traced, two rounds a case in each, `scripts/quest-texel-linked-gi-bench.ps1 -Scene Playground2`, with and without `-Gi Traced`. GPU level 4 at 640 MHz in every case below (545 and 599
for some seconds of "GI off" and "nothing changing"). Battery 35 to 40 C. The frame is the mean of a round, its range over the four.

| Case | Traced, frame | FPS | Texel Linked, frame | FPS |
| --- | --- | --- | --- | --- |
| Start, GI off (reference) | 7.6 to 7.9 ms | 91 | 7.9 to 8.2 ms | 90 |
| Start, nothing changing | 9.3 to 9.8 | 86 | 8.5 to 8.6 | 90 |
| Start, three candles flickering | 13.5 to 16.4 | 59 | 9.1 to 9.5 | 85 |
| Start, the sky moving | 16.3 to 23.2 | 51, 54 | 8.4 to 9.1 | 87, 88 |
| Start, as played: both | 15.2 to 21.1 | 51, 52 | 9.2 to 10.0 | 85 |
| Start, a flashlight turning | 23.2 to 24.5 | 35 | 9.9 to 10.3 | 84 |
| Inside, GI off (reference) | 8.2 to 8.4 | 90 | 7.9 to 8.2 | 90, 91 |
| Inside, nothing changing | 11.0 to 11.4 | 76 | 10.0 to 10.2 | 85 |
| Inside, three candles flickering | 15.8 to 17.7 | 52 | 10.5 to 10.8 | 77 |
| Inside, the sky moving | 17.0 to 24.4 | 47 | 9.9 to 10.9 | 79, 80 |
| Inside, as played: both | 16.6 to 21.9 | 40, 41 | 10.5 to 11.1 | 77 |
| Inside, a flashlight turning | 20.9 to 26.4 | 33 | 11.0 to 11.9 | 75 |

In the copy Traced Surface GI follows no door, as it cannot use its baked lights beside doors. So each package's own Rooms sample, one run of each after those above, two rounds a case; the rooms, lamps and doors are alike, the meshes are not:

| Case, without realtime shadows | Traced, frame | FPS | Texel Linked, frame | FPS |
| --- | --- | --- | --- | --- |
| GI off (reference) | 8.4 ms | 90 | 8.3 to 8.5 ms | 91 |
| Nothing changing | 9.7 to 10.4 | 89 | 8.8 | 91 |
| A lamp flickering | 13.0 to 13.6 | 68 | 9.3 | 90 |
| A flashlight turning | 12.8 to 14.4 | 71 | 9.4 to 10.0 | 90 |
| A door swinging | 12.1 | 73 | 9.8 to 10.1 | 90 |
| The sun turning | 11.1 to 13.0 | 75 | 9.3 to 9.5 | 90 |

With realtime shadows it is the faster one in every case too, by 13 to 23 FPS.

- **Faster in every case, by 0.6 ms with nothing changing and by 5 to 15 ms while the sky moves or a flashlight turns.** Reading the light costs less too.
- **A flickering lamp** was the doubtful case: Traced Surface GI gives two such lamps a light map of their own and computes nothing for them. On Quest 3 reading the extra map costs more than this package's update, and Playground 2 has three candles.
- **On a PC** (GTX 1080, the Editor's Play mode) only a first run was made, and its times are not to be used: the GPU changed its clock between cases, by up to three times. In it Traced Surface GI's update took 4.8 to 5.8 ms with a flashlight turning and 1.4 to 4.0 ms with the candles, this package's 1.2 and 0.3 to 1.0.
  With a single lamp flickering Traced Surface GI may be the faster one there, as it computes nothing. The user decided that this is enough (2026-12-19).

Not compared: the pictures, whose texels differ in size.

## 2026-12-20, about 01:00, Quest 3: rendering the reflection probes

What a capture costs a frame: Playground from where the player starts, the probes rendered one after another without a pause, a face a frame, against none. `scripts/quest-playground-bench.ps1 -Bench playgroundProbeBench -Runs 2`, two rounds
a case in each run, Mobile quality, Vulkan, 1680 x 1760 an eye, the volume's own captures off. GPU level 4 throughout, but its clock was seen at 545 and 640 MHz, so the times may not be compared with other entries; the cases took turns.

| Case | GPU, median | FPS |
| --- | --- | --- |
| No captures | 10.06 ms | 84 |
| Captures without a pause | 11.35 ms | 74 |
| No captures, the candle off | 10.02 ms | 84 |
| Captures without a pause, the candle off | 11.21 ms | 75 |

- **1.2 to 1.3 ms of GPU time in each frame that renders a probe,** and 10 FPS if it never stopped. 223 captures in 24 s, so about 8 frames each. In play there are three as the scene opens and then one now and then, so 8 frames at a time.
- **Not measured:** the CPU's part, and a frame in which all faces are rendered at once, which only a capture that failed asks for.

## 2026-12-20, Quest 3: reflections held to the light received

What the limit on rough surfaces' reflections costs a pixel (9652173). Playground, `scripts/quest-texel-linked-gi-bench.ps1 -Scene Playground -Bench Pixel`, in a build of its own in which a case could switch the limit off: six rounds, the cases in turn. Mobile quality,
Vulkan, 1680 x 1760 an eye, GPU level 4. Its clock was seen at 545, 599 and 640 MHz, so small differences say little.

| View | GI off | Without the limit | With it | Without Reflections Follow Light |
| --- | --- | --- | --- | --- |
| From the start | 7.95 ms | 8.59 (8.44 to 8.74) | 8.56 (8.45 to 8.80) | 8.35 |
| Inside | 8.20 ms | 9.73 (9.32 to 10.07) | 9.81 (9.48 to 10.22) | 9.49 |
| At the wall with the window | not measured | 9.53 (9.28 to 10.02) | 9.71 (9.24 to 10.37) | not measured |

- **No cost that can be told from the spread:** -0.03, 0.08 and 0.18 ms, where the rounds of one case differ by 0.3 to 1.1 ms. 91 and 87 FPS with it and without.
- The sheen around the window shows on the headset without the limit, and is gone with it.

## 2026-12-20 14:59: charts moved apart in the light map (an experiment)

What more texels cost the update, for the fix of light that passes between faces close together in UV1 (the plan, Faults in the light). NVIDIA GeForce GTX 1080 at 1,911 MHz, Direct3D 12, AMD Ryzen 9 3900X, Windows 11; Unity 6000.7.0f1, in the Editor,
"Desktop" quality, MSAA 4; commit f5425da. `scripts/TexelLinkedGiCost.cs`, `Bakes`, 25 rounds, every other in reverse order, three bakes of Playground taking turns: as it is, with every chart on whole texels of its own two texels from the next, and the
same with the faces that have no texel copying the nearest in the world. The last two came from copies of the scene and are not kept. Five lights on, every room gathering. Milliseconds a time, the median and the range.

| | As it is | Charts apart | And filled |
| --- | --- | --- | --- |
| Texels | 19,709 | 21,439 | 21,439 |
| Nodes | 29,030 | 32,086 | 32,086 |
| Link slots | 1,227,264 | 1,320,320 | 1,320,320 |
| Padding pixels | 15,780 | 35,021 | 40,919 |

| The whole update while | As it is | Charts apart | And filled |
| --- | --- | --- | --- |
| the light bounces on, no light changing | 0.312 (0.278 to 0.383) | 0.311 (0.280 to 0.445) | 0.308 (0.273 to 0.419) |
| all three candles flicker and the sky changes | 0.380 (0.344 to 0.424) | 0.381 (0.346 to 0.457) | 0.378 (0.342 to 0.405) |
| the sun turns | 0.561 (0.514 to 0.654) | 0.562 (0.513 to 0.610) | 0.563 (0.511 to 0.611) |
| a door swings | 0.612 (0.550 to 0.746) | 0.613 (0.558 to 0.734) | 0.610 (0.552 to 0.813) |

- **9 % more texels cost nothing that can be measured on a PC:** under 1 % in every row, where the reference drifted by 1.2 %. The gather alone read 0.071, 0.099 and 0.072 ms, though the last two bakes have the same links: noise.
- **On Quest 3 about 0.05 to 0.08 ms an update** would follow from its times per link, texel and padding pixel (2026-12-18 13:45 and 2026-12-19 00:40): an estimate. While nothing changes it is nothing.

Not measured: Quest 3, and what the changed UV1 costs the pixels when it is given to each renderer as a vertex stream.

## 2026-12-20: charts laid out by the bake, as built

Playground baked by the new code, against the experiment above, whose setup it shares. The older code's bake cannot be loaded beside it, so there is no pair in one session.

| | Before | The experiment, filled | As built |
| --- | --- | --- | --- |
| Texels | 19,709 | 21,439 | 20,914 |
| Nodes | 29,030 | 32,086 | 31,252 |
| Link slots | 1,227,264 | 1,320,320 | 1,287,872 |
| Padding pixels | 15,780 | 40,919 | 33,712 |
| Rays lost in the bake | 3.1 % | 1.9 % | 1.6 % |

- **The update with all three candles flickering and the sky changing: 0.372 ms** (0.359 to 0.461, 7 rounds), where the experiment read 0.380 before and 0.378 filled, in another session. No cost shows.
- The streams hold 8 bytes per vertex.
- A web build (WebGPU) shows the light through the streams, without warnings; its speed was not measured.

Not measured: Quest 3, neither the update nor the pixels.

## 2026-12-20: the update once a frame, and what keeps the light from settling

Counts, not times: what an update costs is as before. Playground from where the player starts, 13:00, doors shut, in Play mode in the Editor on the PC above, about 84 FPS, 15 s a case. The commit before (0b64e2f), then with the change, in
one session; counted per frame by the volume's own counters.

| Case | | Frames | Contexts | Bounces | Frames of two bounces |
| --- | --- | --- | --- | --- | --- |
| As it is, three candles | before | 1,256 | 1,398 | 1,218 | 122 |
| | once a frame | 1,246 | 1,385 | 1,178 | 0 |
| The flames' light held still | before | 1,288 | 1,431 | 79 | 7 |
| | once a frame | 1,284 | 1,426 | 64 | 0 |

- **No frame pays for two updates any longer;** every tenth did. The contexts beyond one a frame are all auto exposure's metering camera.
- **The average hardly changes:** other runs of the first case gave 1,159 bounces before, and 1,198 and 1,202 after. The light settles after a number of bounces, so those saved in one frame are mostly made in another.

What bounces the light, with the change and the flames held still, 15 s a case:

| Day | Frames | Bounces | Lights drawn again | Sky changes | Sun or moon recoloured |
| --- | --- | --- | --- | --- | --- |
| 20 minutes (Playground's), 13:00 | 1,311 | 64 | 8 | 0 | 0 |
| 20 minutes, 18:00 | 1,310 | 108 | 7 | 0 | 7 |
| 20 minutes, 00:00 | 1,243 | 186 | 7 | 84 | 15 |
| 2 hours, 13:00 | 1,291 | 8 | 1 | 0 | 0 |
| 24 hours, 13:00 | 1,295 | 0 | 0 | 0 | 0 |

- **The candles keep the light bouncing, not the sun:** 94 to 95 % of the frames with them, 5 % by day without.
- Each time the sun has turned half a degree it is drawn again, and the light settles about 8 bounces later.

Not measured: GPU times, and Quest 3.

## 2026-12-20: flames whose flicker does not bounce

Playground as in the entry above, in the same Editor, 15 s a case; its candles held steady by `TexelLinkedGiSteadyLight`. Counts, not times.

| Case | Frames | Bounces |
| --- | --- | --- |
| Three candles flickering, bounced (above) | 1,246 | 1,178 |
| Three candles flickering, held steady | 1,275 | 58 |
| The flames' light held still altogether | 1,253 | 64 |

- **The candles now cost no updates:** what is left is the sun's 8 steps. 95 % of the frames dispatch no bounce, where 5 % did not.

Not measured: GPU times, and Quest 3, where the update took 0.87 ms in a frame in which the candles flickered (2026-12-19).

## 2026-12-20: flames held steady, and the charts moved apart, on Quest 3

Quest 3, Vulkan, "Mobile" quality, 1680 x 1760 an eye; `debug.oculus.gpuLevel` pinned at 4 by hand. One development build of 2de634b, `scripts/quest-texel-linked-gi-bench.ps1 -Scene Playground`, then `-Bench Pixel`: two and six rounds.
Battery 35 to 40 °C. The clock was 640 MHz in every case below but those marked *, which hold 90 FPS and ran at 545 or 599 MHz in some rounds, so their times read too high. Playground: 20,914 texels, 31,252 nodes, 1,287,872 link slots, 33,712 padding pixels.

The frame, GPU mean of both rounds. "The flicker bounced" is as before the flames were held steady; "as played" has the candles burning and the sky moving:

| Case | From the start | FPS | Inside | FPS |
| --- | --- | --- | --- | --- |
| GI off | 7.70, 8.14 ms * | 90 | 7.90, 8.12 ms | 90 |
| Nothing changing | 8.75, 8.97 ms * | 91 | 10.27, 10.08 ms | 83 |
| The candles' flicker bounced, the sky still | 9.57, 9.54 ms | 86 | 11.14, 10.94 ms | 77 |
| As played, the flames held steady | 9.27, 9.24 ms | 88 | 10.39, 10.90 ms | 80 |
| The sky moving, the candles out of it | 9.14, 8.96 ms | 88 | 10.69, 10.94 ms | 79 |

Frames with a bounce: all of them while the flicker bounced, 31 to 36 % from the start and 41 to 48 % inside as played.

| The update | Median |
| --- | --- |
| The candles' flicker bounced | 0.89 to 0.90 ms |
| A door swings | 1.16 to 1.17 ms |
| The cabin's door swings | 1.84 to 1.86 ms |
| The flashlight turns | 1.12 to 1.19 ms |

- **Holding the flames steady gives 2 to 3 FPS** in play, where nothing changing at all would give 5 to 6.
- **The charts moved apart cost the update 0.02 to 0.03 ms:** 0.89 to 0.90 against 0.87 on 2026-12-19 00:40, less than the 0.05 to 0.08 estimated.

Per pixel, six rounds, against the same views earlier the same day, before the charts were moved apart and got their vertex streams (above, reflections held to the light received):

| View | | GI off | With it | The difference |
| --- | --- | --- | --- | --- |
| From the start | before | 7.95 ms | 8.56 ms | 0.61 |
| | now | 8.06 ms * | 8.60 ms | 0.55 |
| Inside | before | 8.20 ms | 9.81 ms | 1.61 |
| | now | 8.20 ms * | 9.87 ms | 1.67 |

- **The vertex streams cost nothing that can be told from the spread,** 0.3 to 0.8 ms between rounds of one case. Two builds in two sessions, so no more than that.

**The sun's steps keep the light at work far longer than on the PC.** From the start, two steps in a window of 4 s came with 108 to 147 bounces, and in many earlier runs with 143 to 145: about 72 a step, where the most after one change is 64
(`SettleBounces`). On the PC at the same hour, 13:00, 15 s of play: 1 to 12 bounces a step, but for one that took all 64. So the light often goes on to that most without being found settled, seldom on the PC and, by these counts,
at most steps on Quest 3. Inside it is more still, 134 to 190 with one or two steps. The cause is not known; per step it was counted on the PC only.

Not measured: the charts before and after in one session, and the steps one by one on Quest 3.

## 2026-12-20: a texel's last bit no longer keeps the light at work

Playground in Play mode in the Editor, on the PC of the entries above, 60 s a case from 13:00; bounces after each of the sun's steps, 39 a case. Counts, not times.

| View | | Steps that ran to 64 bounces | The others |
| --- | --- | --- | --- |
| From the start | before | 0 | 2 to 10 |
| | after | 0 | 5 to 8 |
| Inside | before | 2 | 5 to 10 |
| | after | 0 | 6 to 8 |

- **The cause in both:** every other room had settled after 9 bounces, while one to eight texels on the sides of the cabin's doorway, at 500 to 900 against a mean of 16, changed by one or two steps of a half at every bounce, 0.03 to 0.1 % of their own light.

Not measured: Quest 3, where most steps seemed to run to the most, and the cost of the test in the gather, a compare a texel.

## 2026-12-20: the light settles on Quest 3 too

The build of cab6c81 against that of 2de634b (above, flames held steady), hours apart, the same bench and headset; GPU level pinned at 4 by hand, 640 MHz in every case below but the start's "nothing changing", which was at 599 MHz in its first
round of both runs. Battery 35 to 39 °C. Two rounds of 4 s a case.

| Case | View | Bounces before | after | GPU mean before | after | FPS before | after |
| --- | --- | --- | --- | --- | --- | --- | --- |
| As played | start | 128, 108 of 352 frames | 22, 22 of 359 | 9.27, 9.24 ms | 8.67, 8.93 ms | 88 | 90 |
| As played | inside | 134, 152 of 320 | 24, 21 of 330 | 10.39, 10.90 ms | 10.16, 10.54 ms | 80 | 83 |
| The sky moving | start | 147, 131 of 352 | 21, 22 of 359 | 9.14, 8.96 ms | 8.86, 8.83 ms | 88 | 90 |
| The sky moving | inside | 154, 190 of 318 | 31, 45 of 328 | 10.69, 10.94 ms | 10.12, 10.25 ms | 79 | 82 |
| Nothing changing (reference) | start | 0 | 0 | 8.75, 8.97 ms | 8.54, 8.84 ms | 91 | 90 |
| Nothing changing (reference) | inside | 0 | 0 | 10.27, 10.08 ms | 9.83, 9.79 ms | 83 | 84 |

- **6 to 7 % of the frames bounce as played,** where 31 to 48 % did: about 11 bounces a step of the sun, not 72. The last bit was the cause here too.
- **2 to 3 FPS more as played,** within 1 of nothing changing at all. The reference drifted by 1 FPS, and by 0.1 to 0.4 ms.
- **The gather costs what it did:** 0.35 ms, the whole update 0.89 to 0.90 while a flicker is bounced.

## 2026-12-20 19:15: the sun's view at twice the pixels

NVIDIA GeForce GTX 1080, Direct3D12, AMD Ryzen 9 3900X 12-Core Processor, Windows 11  (10.0.26300); Unity 6000.7.0f1, in the Editor, "Desktop" quality, MSAA 4; commit cdfc876 with the change. `scripts/TexelLinkedGiCost.cs`, `Bakes`, 15 rounds, every
other in reverse order; both sizes in one session, the old one set by hand. Playground, 20,914 texels. Milliseconds a time, the median and the range.

| | 256 pixels, before | 512 pixels, now |
| --- | --- | --- |
| A blit of 1024 x 1024 pixels (reference) | 0.0315 (0.0296 to 0.0351) | |
| Drawing the sun, 1 view | 0.0477 (0.0463 to 0.0544) | 0.0537 (0.0522 to 0.0605) |
| Scattering the sun, 1 view | 0.0220 (0.0212 to 0.0700) | 0.0676 (0.0669 to 0.0869) |
| The whole update while the sun turns | 0.5124 (0.5011 to 0.5995) | 0.5897 (0.5725 to 0.6496) |
| while a door swings | 0.5554 (0.5425 to 0.8097) | 0.5643 (0.5568 to 0.6607) |
| while a door swings, its lights drawn whole | 0.5729 (0.5594 to 0.8154) | 0.6516 (0.6312 to 0.7174) |
| while the light bounces on, no light changing | 0.2843 (0.2703 to 0.3042) | 0.3003 (0.2830 to 0.3102) |

Drift of the reference: -1.3 %. **0.08 ms more for each step of the sun,** every 0.5 degrees, and nothing in the other frames; what the light bouncing on seems to cost is drift, as no stage of it changed. The view's target takes 5 MB, from 1.3.

**What it buys:** the sun's light with the lamps off and the doors as the scene has them, against a view of 2,048 pixels; 3,231 to 4,274 texels in the sun. A room's bounce is the worst room's mean difference.

| Hour | The sun's light off by: 256 | 512 | Texels under half or over 1.5 times theirs: 256 | 512 | Worst room's bounce off by: 256 | 512 |
| --- | --- | --- | --- | --- | --- | --- |
| 7:30 | 2.6 % | 1.1 % | 56 | 18 | 0.6 % | 0.1 % |
| 9:00 | 2.5 % | 0.8 % | 290 | 118 | 0.7 % | 0.2 % |
| 11:00 | 1.7 % | 0.5 % | 281 | 86 | 1.0 % | 0.6 % |
| 13:00 | 1.6 % | 0.5 % | 236 | 84 | 3.3 % | 1.3 % |
| 15:00 | 2.3 % | 0.8 % | 219 | 80 | 8.1 % | 1.7 % |
| 17:00 | 3.2 % | 1.7 % | 34 | 2 | 2.8 % | 2.6 % |
| 18:30 | 17.4 % | 2.5 % | 1,669 | 16 | 1.8 % | 2.1 % |

The total never changed. At 1,024 pixels the light is 0.2 to 0.9 % off, for four times the pixels again: not taken. Two runs of one size differ by up to 0.4 points in a room's bounce. In `scripts/TexelLinkedGiShots.cs`' pictures the two sizes
differ by 2.3 % at most, the cabin's bookshelf by day with the doors open.

Quest 3: the next entry.

## 2026-12-20: the sun's finer view on Quest 3

Playground from where the player starts, the sun turned 0.75 degrees every frame, so that each draws it; both sizes in one build (cb5c5ab, the old size set by the bench), taking turns in four rounds of 4 s. GPU level pinned at 4 by hand, 640 MHz in every
case; battery 38 to 39 °C. Milliseconds, the range of the rounds' medians.

| | 256 pixels, before | 512 pixels, now |
| --- | --- | --- |
| Drawing the sun | 0.169 to 0.170 | 0.209 to 0.212 |
| Scattering it | 0.083 to 0.084 | 0.342 to 0.346 |
| The gather (reference) | 0.344 to 0.345 | 0.344 to 0.345 |
| The whole update | 1.233 to 1.279 | 1.547 to 1.571 |
| FPS, a step in every frame | 81 | 79 |
| FPS, nothing changing | | 91 |

- **0.30 ms more for a step of the sun,** nearly all of it in scattering four times the pixels.
- **As played it does not show:** the whole bench on the finer view, against the build of "the light settles on Quest 3 too" above, hours apart, gives 90 FPS from the start and 83 inside in both; a front door swinging 85 and 75, the cabin's 80
  and 71, also the same. Two steps came in a window of some 360 frames. A swinging front door draws the sun again around its leaf: 0.079 to 0.095 ms, and 0.016 to 0.021 to scatter.

That longer run's clock was at 545 MHz for 12 of its 373 s. The bench now has the sun turning in Playground too (`sun-turning`).

## 2026-12-21: Unity's lightmap slot on Quest 3

Playground, the light texture given to Unity as a lightmap that 120 receivers point at, before the commit. GPU level pinned at 4 by hand; 640 MHz but for 7 to 15 s of each run at 599 or 545 MHz; battery 37 to 41 °C.

**GPU,** the frame's milliseconds with the receivers on the lightmap and off it, taking turns in one build, medians of the rounds; two runs:

| | On | Off | Difference | FPS, on and off |
| --- | --- | --- | --- | --- |
| Start, first run | 8.79 | 8.73 | +0.06 | 91, 91 |
| Start, second run | 8.68 | 8.67 | +0.01 | 91, 91 |
| Inside, first run | 9.99 | 9.89 | +0.10 | 87, 87 |
| Inside, second run | 9.57 | 9.71 | -0.14 | 86, 87 |

The rounds of one case spread over 0.3 to 0.9 ms: **no cost shows.** The receivers have the packages' own shaders, as played; what URP Lit or Shader Graph materials cost is not measured.

**CPU,** the median milliseconds of recording the update, in every frame. Before is the run of "the sun's finer view on Quest 3" above, in an earlier session; one round of each:

| | Before | The slot, first version | The slot, now |
| --- | --- | --- | --- |
| Nothing changing, start | 0.014 | 0.095 | 0.015 |
| Nothing changing, inside | 0.014 | 0.091 | 0.015 |
| Candles flickering, start | 0.037 | 0.120 | 0.038 |
| The cabin's door swinging, start | 0.146 | 0.225 | 0.151 |

**The first version cost 0.08 ms in every frame,** by asking for the light texture's native pointer, which waits for the render thread; now it is asked for only when the texture is made again. The last run was cut off in its second round,
after 22 of the first round's 24 cases.

## 2026-12-21: a faster bake

Playground, 26,122 triangles, 20,914 texels, 4,096 rays a texel, 85.7 million rays, 384 probe sites; baked in the Editor's updates without writing it (`TexelLinkedGiBaker.StartMeasuredBake`), one bake of each on one evening. Windows, Editor, GTX 1080, Ryzen 9 3900X,
Direct3D 12. The Editor in its Debug code mode, unless said. Seconds:

| | Before | Before, Release code mode | Burst merges the links | and traces the CPU's rays | and overflowing texels stay on the GPU |
| --- | --- | --- | --- | --- | --- |
| **In all** | 42.7 | 28.6 | 25.4 | 18.0 | **12.5 to 14.2** |
| Tracing, filtering and finishing links | 24.9 | 17.6 | 9.9 | 7.1 | 2.4 to 3.1 |
| Finding buried sample points | 6.6 | 4.6 | 6.4 | 2.0 | 1.9 |
| Writing the links, baking the probes | 4.4 | 2.0 | 2.4 | 2.1 | 2.0 to 2.3 |
| Laying out texels, the pyramid, the tree, uploading | 5.4 | 3.2 | 5.4 | 5.4 | 5.0 to 5.5 |

The GPU was busy for 1.2 s of the first; the rest of the tracing stage was the CPU's, half of it merging 12.7 million candidates in dictionaries, half tracing 2,767 texels again whose table had overflowed (since the bakes became repeatable). None of them overflows in four parts.

**The same bake:** merged by Burst, the file is the old one to the last byte. Traced by Burst, rays round differently in their last digit, and 2 more texels keep a sample point at the edge of being buried. The overflowing texels, traced on the GPU in place of the CPU, move 0.02 % of the
links' weight. The pictures of the two bakes differ by 0.15 % at most in the worst of 27 views. A bake made before stays valid.

## 2026-12-21 11:55: how the update grows with the scene

NVIDIA GeForce GTX 1080 at 1,898 to 1,911 MHz, Direct3D 12, AMD Ryzen 9 3900X, Windows 11; Unity 6000.7.0f1, in the Editor, "Desktop" quality, MSAA 4; commit d0c7e9c. `scripts/TexelLinkedGiCost.cs`, 15 rounds, every other in reverse order.
The Rooms sample and copies of it side by side, every light on, every room gathering. Milliseconds a time, the median and the range.

| | 1 copy | 2 copies | 4 copies | 8 copies |
| --- | --- | --- | --- | --- |
| Texels | 8,744 | 17,424 | 34,848 | 69,696 |
| Link slots | 548,224 | 1,108,288 | 2,230,656 | 4,456,960 |
| Lights on | 5 | 8 | 14 | 26 |
| A blit of 1024 x 1024 pixels (reference) | 0.028 (0.027 to 0.029) | 0.030 (0.029 to 0.032) | 0.032 (0.031 to 0.036) | 0.036 (0.035 to 0.077) |
| **Summing the lights** | 0.042 (0.041 to 0.045) | 0.068 (0.067 to 0.070) | 0.133 (0.131 to 0.181) | 0.408 (0.400 to 0.781) |
| Gather | 0.043 (0.042 to 0.044) | 0.054 (0.053 to 0.055) | 0.092 (0.090 to 0.107) | 0.189 (0.186 to 0.212) |
| Drawing and scattering the sun | 0.043 | 0.065 | 0.131 | 0.343 |
| Drawing and scattering the flashlight | 0.040 | 0.040 | 0.045 | 0.072 |
| The rooms' mean light and doorways | 0.012 (0.011 to 0.043) | 0.014 (0.014 to 0.015) | 0.022 (0.020 to 0.052) | 0.058 (0.057 to 0.119) |
| Outgoing, pyramid, filter and padding | 0.058 | 0.065 | 0.078 | 0.120 |

| The whole update while | 1 copy | 2 copies | 4 copies | 8 copies |
| --- | --- | --- | --- | --- |
| the light bounces on, no light changing | 0.183 (0.174 to 0.252) | 0.203 (0.189 to 0.285) | 0.274 (0.247 to 0.317) | 0.514 (0.398 to 0.727) |
| a lamp flickers | 0.229 (0.216 to 0.297) | 0.265 (0.259 to 0.287) | 0.411 (0.392 to 0.490) | 0.818 (0.787 to 1.691) |
| the flashlight turns | 0.359 (0.353 to 0.393) | 0.415 (0.405 to 0.509) | 0.611 (0.588 to 0.680) | 1.251 (1.222 to 2.039) |
| the sun turns | 0.360 (0.351 to 0.415) | 0.442 (0.436 to 0.473) | 0.697 (0.668 to 0.734) | 1.385 (1.360 to 1.641) |
| a door swings | 0.778 (0.757 to 0.916) | 0.878 (0.853 to 1.060) | 1.125 (1.088 to 1.372) | 2.125 (2.061 to 2.383) |

The reference drifted by 1.2 % at most within a size. It grows by itself with the size, 0.028 to 0.036 ms, as does an empty dispatch, 0.007 to 0.021 ms; not looked into. While nothing changed, nothing was dispatched, at every size.

What the ideas for larger scenes could save at best: kernels that do only the cheaper version's work, with the light left wrong, all sizes and kinds taking turns in one session of 15 rounds. Not kept; the reference drifted by 0.6 %.

| | 1 copy | 2 copies | 4 copies | 8 copies |
| --- | --- | --- | --- | --- |
| Gather, as it is (reference) | 0.046 (0.045 to 0.056) | 0.056 (0.055 to 0.109) | 0.088 (0.087 to 0.090) | 0.206 (0.199 to 0.365) |
| Links sorted by node | 0.043 (0.042 to 0.049) | 0.054 (0.053 to 0.087) | 0.089 (0.088 to 0.133) | 0.190 (0.186 to 0.194) |
| The doors' openness not read | 0.030 (0.029 to 0.081) | 0.045 (0.044 to 0.066) | 0.088 (0.085 to 0.091) | 0.186 (0.183 to 0.352) |
| A link in one word, no openness | 0.027 (0.026 to 0.042) | 0.032 (0.032 to 0.035) | 0.053 (0.052 to 0.091) | 0.115 (0.111 to 0.199) |
| One list of 64 nodes for four texels, no openness | 0.026 (0.025 to 0.059) | 0.027 (0.027 to 0.030) | 0.047 (0.046 to 0.054) | 0.089 (0.085 to 0.162) |
| 32 slots a texel | 0.025 (0.025 to 0.030) | 0.033 (0.032 to 0.035) | 0.066 (0.062 to 0.070) | 0.111 (0.108 to 0.115) |
| Only the rooms that light one in view, the others skipped, as now | 0.041 (0.040 to 0.050) | 0.044 (0.043 to 0.057) | 0.049 (0.048 to 0.084) | 0.065 (0.063 to 0.076) |
| Summing every light, as it is (reference) | 0.043 (0.041 to 0.052) | 0.069 (0.068 to 0.081) | 0.135 (0.132 to 0.202) | 0.390 (0.382 to 0.397) |
| Two passes in place of one a light | 0.015 (0.014 to 0.020) | 0.019 (0.016 to 0.028) | 0.024 (0.019 to 0.040) | 0.075 (0.044 to 0.130) |

- **Summing the lights grows fastest,** by lights times texels: 12 % of the flashlight's update at 1 copy, 22 % at 4 and 33 % at 8. Every light that is on is added again over every texel when one of them changes.
- **The gather grows with the texels,** and is 15 % of the flashlight's update at 4 and 8 copies. Skipping rooms already takes 44 % off it at 4 copies, but does not show in the whole update: 0.56 against 0.58 ms, within the spread.
- **The CPU** hardly grows: recording the flashlight's update takes 0.061, 0.067, 0.076 and 0.095 ms, a door's 0.32 to 0.37.

Trim in Playground, of its 20,914 texels: 842 on the 29 renderers no thicker than 25 cm in two directions, and about 2,800 more on log and timber walls.

Not measured: Quest 3, finding the rooms in view with more rooms, and the copies' pixels.

## 2026-12-21 12:25: a texel for what nobody can see

NVIDIA GeForce GTX 1080 at 1,911 MHz, Direct3D 12, AMD Ryzen 9 3900X, Windows 11; Unity 6000.7.0f1, in the Editor, "Desktop" quality, MSAA 4; bac033c with the change. `scripts/TexelLinkedGiCost.cs`, `Bakes`, 15 rounds, every other in reverse order, both bakes taking turns
in one session, and again with their places swapped. Playground, five lights on, every room gathering. Milliseconds a time, the median and the range.

| | Before | After |
| --- | --- | --- |
| Texels | 20,916 | 19,187 |
| Link slots | 1,287,872 | 1,225,664 |
| The bake, one run each | 13.7 s, 5.8 MB | 12.5 s, 5.7 MB |
| A blit of 1024 x 1024 pixels (reference) | 0.029 (0.028 to 0.057) | |
| Gather | 0.066 (0.065 to 0.070) | 0.059 (0.058 to 0.064) |
| Scattering the sun, 1 view | 0.064 (0.063 to 0.101) | 0.078 (0.076 to 0.103) |
| The whole update while the light bounces on | 0.294 (0.274 to 0.454) | 0.286 (0.266 to 0.314) |
| while a candle flickers | 0.340 (0.319 to 0.530) | 0.333 (0.313 to 0.397) |
| while the sun turns | 0.559 (0.551 to 0.651) | 0.566 (0.557 to 0.600) |
| while a door swings | 0.534 (0.530 to 0.620) | 0.521 (0.515 to 0.601) |

- **8 % fewer texels,** nearly all of them the underside of the ground's box, 900 m², and what lies hidden just below it. The Rooms sample has 8,555 from 8,744.
- **The gather costs 5 to 10 % less;** the whole update is the same within its spread.
- **Scattering the sun costs 0.015 ms more,** in both runs, paid when the sun takes a step. The cause was not found. The other stages that differed in one run did not in the other.
- **The light is the same:** `scripts/TexelLinkedGiShots.cs`' 27 pictures differ by 0.85 % at most, the cellar by day with the doors open.

The reference drifted by 0.9 and 1.4 %. Not measured: Quest 3, and a scene with a large ground, where half the ground's texels should go.

Later the same day Playground came to 19,910 texels: the cabin's ceiling, which ends where its room begins, had been taken for outdoors by a rounding and had texels of 1 m. It has the rooms' 25 cm now. The cabin's pictures differ by 2.2 % at most, the
others by under 0.1 %. The cost was not measured again.

## 2026-12-24 14:28: light on a door's leaf from its wall, and a sun and a sky that glide

AMD Radeon 860M (integrated), Direct3D 12, AMD Ryzen AI 7 PRO 350, Windows 11; Unity 6000.7.0f1, in the Editor, "Desktop" quality, MSAA 4; d84f621 against 360fc26 with the change. `scripts/TexelLinkedGiCost.cs`, `Bakes` and `Run`, 15 rounds,
every other in reverse order: after, before and after again in one session. Playground, its three lights that are on, every room gathering; 19,910 texels. Milliseconds a time, the median and the range.

| | Before | After | After, again |
| --- | --- | --- | --- |
| A blit of 1024 x 1024 pixels (reference) | 0.532 (0.510 to 0.823) | 0.543 (0.507 to 0.995) | 0.559 (0.503 to 0.630) |
| Summing the lights | 0.050 (0.045 to 0.089) | 0.049 (0.044 to 0.054) | 0.050 (0.042 to 0.062) |
| The rooms' mean light and doorways | 0.042 (0.034 to 0.089) | 0.037 (0.030 to 0.056) | 0.034 (0.027 to 0.040) |
| The light on 6 walls round doors, when the rooms' light is read back | | 0.066 (0.054 to 0.150) | 0.050 (0.042 to 0.064) |
| Gather | 0.417 (0.390 to 0.718) | 0.401 (0.376 to 0.469) | 0.433 (0.378 to 0.825) |
| The whole update while the light bounces on | 0.771 (0.671 to 1.046) | 0.764 (0.635 to 1.036) | 0.710 (0.634 to 1.033) |
| while the sun is drawn every time | 1.472 (1.399 to 1.758) | 1.656 (1.450 to 1.801) | 1.603 (1.445 to 2.067) |
| while the sun goes on its way, a step a time | | 0.859 (0.805 to 0.999) | 0.972 (0.782 to 1.722) |
| while a door swings, the sun at rest | 0.981 (0.916 to 1.283) | 1.086 (1.008 to 1.452) | 1.032 (0.945 to 1.857) |
| while a door swings and the sun goes on its way | | | 1.264 (1.107 to 3.314) |

How often it does so, as played, 8 seconds at each hour at about 33 FPS, the doors shut (13:14):

| Bounces, and drawings of the sun, a second | Day of 5 minutes, before | after | Day of 20 minutes, before | after |
| --- | --- | --- | --- | --- |
| 14:00 | 13.6, 1.9 | 8.2, 0.5 | 2.4, 0.5 | 2.4, 0.1 |
| 17:30 | 20.2, 2.0 | 7.2, 0.5 | 3.0, 0.4 | 1.7, 0.1 |
| dusk | 15.1, 1.9 | 30.8, 0.9 | 5.0, 0.5 | 18.7, 0.2 |

How evenly the light goes: how much a room's light changes within a tenth of a second beyond its course over a second, the worst of the rooms, in the same recordings.

| | Day of 5 minutes, before | after | Day of 20 minutes, before | after |
| --- | --- | --- | --- | --- |
| Dawn, from 4:34, a cloud passing the sun | 23 % | 1.5 % | | |
| 14:00 | 6.0 % | 0.4 % | 2.3 % | 0.2 % |
| 17:30 | 1.1 % | 0.4 % | 1.6 % | 0.3 % |
| Dusk, from 19:48; in the longer day from 20:12, 45 seconds | 23 % | 1.5 % | 50 % | 0.8 % |

How far ahead to draw the sun: its light in Playground against that of a sun drawn where it stands at every moment, over 20 degrees from 13:30 and from 17:30 on.

| | Off in a room's light, on average | In 95 % of the texels at most, by day | In the evening |
| --- | --- | --- | --- |
| Drawn where it stands every 0.5 degrees, as before | 2.0 % | 12.8 % | 24.6 % |
| 2 degrees ahead, mixed | 1.8 % | 10.9 % | 27.4 % |
| 4 degrees ahead, mixed | | 11.3 % | 39.8 % |

- **No stage and no whole update costs more** than a tenth or so, which is what the two runs of the change differ by. New is the light on the walls round doors.
- **A step of the sun costs little more than half of what a drawing does,** and there is one drawing where there were four.
- **A door that swings while the sun goes on its way costs 0.2 ms more,** as its leaf is drawn in both of the sun's drawings.
- **At dusk and dawn it works harder,** in nearly every frame of the short day and in 53 % of the long one's, from 14 %, as the sky's light now changes all the time and not in bursts.
- **On the CPU** a swinging door takes 0.05 to 0.07 ms in `TexelLinkedGiDoors`, from 0.03 to 0.04; everything else is the same.

Not measured: Quest 3, the web, and a scene with more doors.

## 2026-12-25 03:55: what is carried through a doorway, lit by the room each side faces

AMD Radeon 860M (integrated), Direct3D 12, AMD Ryzen AI 7 PRO 350, Windows 11; Unity 6000.7.0f1, in the Editor, "Desktop" quality, MSAA 4; 97b8e25 against it with the change, each with its own bake of Playground. `scripts/TexelLinkedGiCost.cs`, `Bakes`,
11 rounds, every other in reverse order: after, before and after again in one session. Three lights on, every room gathering; 384 probe sites before, and 474 after, 90 of them outdoors, with 1,090 openings seen in all. 80 objects: 16 in each room and
one on either side of each opening. Milliseconds a time, the median and the range.

| | Before | After | After, again |
| --- | --- | --- | --- |
| A blit of 1024 x 1024 pixels (reference) | 0.141 (0.095 to 0.153) | 0.114 (0.105 to 0.142) | 0.108 (0.101 to 0.134) |
| Gather (not changed) | 0.436 (0.392 to 0.775) | 0.402 (0.377 to 0.511) | 0.383 (0.357 to 0.419) |
| The light on 6 walls round doors | 0.057 (0.049 to 0.114) | 0.051 (0.046 to 0.100) | 0.045 (0.040 to 0.073) |
| Probes | 0.039 (0.027 to 0.051) | 0.032 (0.029 to 0.051) | 0.035 (0.031 to 0.044) |
| Their light to 80 objects | 0.119 (0.110 to 0.165) | 0.031 (0.028 to 0.050) | 0.031 (0.029 to 0.042) |
| The whole update while the light bounces on | 0.807 (0.720 to 1.161) | 0.645 (0.601 to 0.853) | 0.646 (0.557 to 0.745) |
| while the sun goes on its way, a step a time | 0.999 (0.902 to 1.159) | 0.824 (0.700 to 0.961) | 0.739 (0.689 to 0.771) |
| while a door swings, the sun at rest | 1.289 (1.124 to 1.829) | 1.154 (0.960 to 1.284) | 0.946 (0.890 to 1.017) |

Its pixels, by the same script's `Run` on the Rooms sample, 7 rounds, in the same order: a layer that fills 1920 x 1080, milliseconds, the median and the range. URP Lit, the reference, takes 1.158, 1.046 and 1.012.

| An object without texels | Before | After | After, again |
| --- | --- | --- | --- |
| Outdoors, with URP's ambient light | 1.907 (1.604 to 2.097) | 1.667 (1.590 to 1.854) | 1.767 (1.568 to 1.865) |
| In a room | 1.987 (1.645 to 2.484) | 1.621 (1.418 to 1.829) | 1.598 (1.540 to 1.821) |
| With an opening before it | 2.099 (1.729 to 2.146) | 1.909 (1.725 to 2.795) | 1.778 (1.748 to 1.936) |

The CPU, finding what moved, in the Editor's Mono: small balls that move 2 cm a frame through the front doorway, where each takes both rooms; microseconds a frame, the median and the 95th percentile.

| Of the objects in the scene | Before | After |
| --- | --- | --- |
| None moving | 16, 18 | 12, 12 |
| 1 moving | 24, 25 | 54, 59 |
| 10 moving | 34, 53 | 313, 385 |
| 50 moving | 89, 131 | 1016, 1487 |

While a door swings from shut to open in 72 frames and nothing else moves, the still objects whose light it changes take 109 µs a frame by the cabin's (29 of them), 104 by the house's (13) and 241 by the cellar's (83), and 302 at most in nineteen of twenty.

How far the light on six sides of a ball is from what reaches it there, added up from pictures of what stands round it: 13 places from 1.5 m in front of each opening to 2.5 m behind it, 1.2 m up, in Play mode with the light settled. In stops, on average and the most it is too light, before and after.

| | By day, 13:00 | after | At night, 23:00, a lamp and a fire in the north room, a lantern in the cellar | after |
| --- | --- | --- | --- | --- |
| Cellar's door, open | 2.0, 6.1 | 0.6, 1.0 | 1.4, 3.7 | 0.7, 1.8 |
| Front doorway, both halves open | 1.1, 3.4 | 1.2, 1.6 | 1.6, 4.0 | 0.7, 1.6 |
| Between the house's rooms | 0.8, 1.7 | 0.7, 1.5 | 0.7, 2.5 | 0.5, 1.0 |
| East window | 1.7, 8.1 | 0.7, 0.6 | 0.7, 1.7 | 0.5, 0.4 |
| Cabin's door, open | 1.1, 4.5 | 0.9, 0.7 | | |

Before the shut cellar door, outdoors and in its shade, the side of a ball that faces it gets 778 nits at 30 cm, where 659 arrive and it got 6,140.

The scene's own 118 small objects, where they stand, the same way, but for the cabin's outside pieces, whose middle lies inside it: 0.71 stops off on average before and 0.44 after with the doors shut, by day, and 1.12 and 0.76 with them open;
more than a stop off are 12 and 21 % of their sides now, from 22 and 38 %. A part of that is the cabin: each piece of its furniture without texels now takes its light in its own middle, and not all of them in one place in the middle of the room.

And how evenly it changes on the way through, the middle of each opening from 2.5 m in front to 5 m behind: the largest change of a side within 2 cm, of the brightest side there.

| | By day | after | At night | after |
| --- | --- | --- | --- | --- |
| Cellar's door | 17 % | 5 % | 60 % | 5 % |
| Front doorway | 10 % | 3 % | 58 % | 3 % |
| Between the house's rooms | 3 % | 2 % | 4 % | 4 % |
| East window | 10 % | 4 % | 27 % | 3 % |
| Cabin's door | 12 % | 3 % | 27 % | 7 % |

- **The objects' light costs a quarter of what it did,** as the GPU adds up the ten or so sites near each and no longer weighs its whole room's: 0.09 ms less a bounce, which the whole update shows.
- **The probes cost the same,** though there are a quarter more sites, and what comes through their openings is added up a second time.
- **A side that faces an opening costs about a tenth more a pixel,** as it reads and mixes two probes; every other side of an object no more than it did.
- **The CPU pays for it when things move,** about 20 µs for each object that moves in a doorway, in the Editor, and 0.10 to 0.24 ms a frame while a door swings, for the still objects whose light it changes. What they see and the sites near them are kept meanwhile. Nothing while neither does.
- **No side glows any more.** What is left is mostly the bounce itself: by day the front door's paving, dark and polished, sends half as much again as the volume says, which knows no shine, and the sides that see it are a stop too dark. The tops
  are too, as the pictures show the clouds and the ambient light is the clear sky's.
- **Earlier versions of this change** were each taken apart by a review, by ray tracing or by working the arithmetic through, and what these found are tests now. The first took the two largest openings of a wall together, the light beyond as one even brightness and shut doors as openings: jumps of 10 to 20 %
  where a third opening took the place of the second, a glow of 2 to 10 times the light before a shut door beside an open window, up to four fifths of the light lost before a door that begins to open. The second took a door's leaf as a part of what lies beyond as soon as the door moved, and an opening
  as large as the nearest site saw it: up to seven times what arrives along the wall outside at night, a metre and a half past a lit doorway, three times what arrives on the dark side of a thing before a wide doorway when the other half's door begins to move, a step of half the light at the
  wall's middle through a door half open. The third shared out the light of an opening among the sites near the object that see it: with openings in two walls, a step of up to 46 % within a centimetre round the corner of a house at night, the light of one opening switched off by another of the same size two
  metres from any site, and a dark band where a window fills half a hundredth to a hundredth of the view. The fourth let each half of a wide doorway fade by itself, so that its light ended a third nearer, and told of nothing where the sites near by are too far from
  an opening to have a probe for it: with the house lit at night, the side that faces its open doorway got under four fifths of that light at 399 of 1,654 places in the yard, and does so now at 71. (To let the openings of a wall count together without
  the last part showed the light of several small ones up to twice.)
- **In a copy of the arithmetic** with Playground's house, even light in each room and 1,500 places in and round it, the sides of an object outdoors within two metres of a site are 1.3 % of the brightest one off on average at night, from 15 to 18 % in the second version; indoors by day 3 to 4 %.
- **In a room with a doorway and a window either side** the sides that see them get 0.84 to 1.13 times what rays find, 0.91 on average, however far the door is open, and change by 4.3 % within 2 cm at most, 20 cm from the wall, as what they see does. Through a door 2 to 75 % open comes 2.0 to 75.7 % of the light half a metre before it.
- **What still changes fastest is right:** a side turned to the opening, in the last 30 cm before it. The cabin's 7 % is moonlight, 0.03 nits in all.

Not measured: Quest 3, the web, a player build, and the CPU there.
## 2026-12-25 22:10: barrels and kegs with texels of their own

AMD Radeon graphics of a Ryzen AI 7 PRO 350, Direct3D 12, Windows 11, in the Editor, Desktop quality. `scripts/TexelLinkedGiCost.cs`, `Bakes`, 15 rounds, every other in reverse order; three bakes of Playground taking turns: as it was, with texels on its nine barrels and
kegs, and on 16 pieces of small timber too, which was not kept. Milliseconds, the median.

| | before | barrels | and timber |
| --- | --- | --- | --- |
| Texels | 19,910 | 21,070 | 21,219 |
| Data, packed | 6.25 MB | 6.76 MB | 6.83 MB |
| The gather | 0.402 | 0.416 | 0.419 |
| Summing the lights, 3 on | 0.044 | 0.047 | 0.049 |
| Probes, 474 sites | 0.037 | 0.038 | 0.043 |
| The light bounces on, no light changing | 0.70 | 0.75 | 0.81 |
| One candle flickers | 0.74 | 0.81 | 0.88 |
| The sun turns on its way, a step a time | 0.82 | 0.88 | 0.90 |
| A door swings | 0.99 | 1.14 | 1.13 |

- **About 5 to 9 % more an update for 6 % more texels,** 15 % while a door swings; the ranges of the rounds overlap, and the reference drifted by 3.6 %. Nothing while nothing changes.
- **The barrels are lit alike and shade each other.** Before, each took the light of the probes near its middle, and the five of a stack were visibly brighter and darker than their neighbours.
- **More texels than their surface says,** 129 each and not 40: the hoops, rims and lids are charts of their own, and the kegs have twice the resolution.

Not measured: Quest 3, the web, a player build.
