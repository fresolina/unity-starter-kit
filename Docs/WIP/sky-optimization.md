# Dynamic Sky optimization

## Execution order

Use [R0](rendering-performance.md#r0-establish-a-comparable-baseline) and [R5](rendering-performance.md#r5-dynamic-sky) for the shared baseline and sky experiments.
Use the remaining options below only when the corresponding cost is measured.

- [x] Implement the air lookup, cloud variants, quality controls and staged updates listed under Done.
- [ ] Profile seed changes in SkyRandom.cs and the consuming texture upload. Try preparing noise off the main thread. Retain the old clouds until the replacement is ready. Check rapid seed changes, cancellation and deterministic output.
- [ ] Isolate the clear-air and atlas cost in SkyRender.hlsl. Test targeted precision changes against Full at sunrise and noon. Reject banding, visible horizon drift or a slower pass.
- [ ] Test foveation and render scale separately in the demo. Compare stereo edge detail, text and total GPU time on Quest before changing quality settings.
- [ ] If the target is still missed, try the optional cloud fetch, dome and ray-step reductions one at a time. Compare matched HDR frames and worst GPU times against the same quality setting.
- [ ] Repeat the adopted variants on WebGPU. Move durable results to the sky performance log, update the high-level design and remove the WIP links and file.

## Historical context from 2026-12-03

See the [current design](../dynamic-sky/design.md) and [performance log](../dynamic-sky/performance.md).

## Where it stands

Quest 3, 4x MSAA, 72 fps, the view held 40 degrees up: GPU time over the same view with no sky (1.39 ms), of the 13.9 ms a
frame has.

| | ms | at the start of 2026-12-03 |
|---|---|---|
| a skybox of one colour / Unity `Default-Skybox` | 0.41 / 0.40 | |
| day: air only | 0.71 | 1.09 |
| day: partly cloudy / overcast | 1.84 / 2.08 | 2.30 / 2.63 |
| sunset: air and stars / partly cloudy | 0.79 / 1.72 | |
| night: air and stars / partly cloudy | 0.76 / 1.96 | - / 3.36 |
| Super Cheap: day air only / partly cloudy / overcast | 0.68 / 1.08 / 1.19 | 1.02 / 1.36 / 1.47 |

The run at the start of the day also had a half precision switch since taken out, which made the full sky about 0.1 ms
slower.

The clouds are the cost: the air is 0.3 ms over a plain colour, and the cloud code with hardly a cloud in the sky already
takes a day from 0.71 to 1.62 ms.

## Done

- **Per pixel:** the air from a small map of it; cloud light only where there is cloud; the ground from the air already read,
  and nothing else read well below the horizon; URP's pre-exposure and what is the same everywhere worked out in the vertices;
  smaller programs without clouds or moonlight; the cloud noise at the hardware's mips and the shadow taps at a mip level;
  the stars and the sun's and moon's discs as quads drawn after the skybox.
- **Choices:** one or two cloud layers and the Super Cheap quality.
- **Not per pixel:** the transmittance on the CPU kept until something changes; the ambient probe projected from a basis,
  without garbage; the reflections drawn in smaller steps; a small step of the haze redrawing one table a frame; a seed's
  noise made in under half the time.

## What is left

### Without visible loss

- **The noise off the main thread:** 25 ms on the dev PC for a new seed (longer on a headset, not measured there). Not done,
  because the sky would show without clouds until it is ready.
- **The atlas read in half precision where that is safe:** about 0.1 ms where there are no clouds, if full precision is
  what the sky got dearer by (not compared in one run). The tables stored scaled have to stay in full precision, or the
  Quest's sky turns white ([design.md](../dynamic-sky/design.md), Atmosphere).
- **Not looked into:** where the 0.2 ms of the air over a plain colour goes beyond the ground (0.05 ms), and variable rate
  shading for the sky alone.

### With some loss

| Idea | Gain on the Quest | What it costs |
|---|---|---|
| Super Cheap, there already | 0.75 ms, partly cloudy | no cirrus, no stars, clouds without their own shadow |
| Cumulus only, there already (**Cloud Layers**) | 0.16 ms, partly cloudy | no cirrus |
| Foveated rendering, or a lower render scale | not measured; helps the whole frame | sharpness towards the edges, or everywhere |
| Cloud shape from one fetch instead of two in Super Cheap | not measured | clouds group differently |
| The air in the vertices of a finer dome of our own | under 0.2 ms | a softer horizon and glow round the sun |
| Fewer ray steps in the sky views (16 instead of 24, a setting) | a view's redraw 0.057 to 0.039 ms on a GTX 1080 | 0.3 to 0.5 % in the tables, under 2 % in the worst 0.1 % |

At the time of this measurement the demo had the OpenXR feature off (the headset's log shows `Fov=0`), and URP's
skybox pass supports it.

### Not measured

- On a headset: what a frame of redrawing the tables, the reflections and the ambient probe costs by itself (clouds drifting
  did not show in the app's average).
- The web.

## Tried and dropped

| Idea | Result |
|---|---|
| Half precision in the full sky (Quest) | from 0.04 ms slower to 0.09 ms faster; whether the driver ran it in 16 bits was not checked |
| Full precision in Super Cheap (Quest) | 0.07 to 0.09 ms slower than its half precision |
| The clouds' per-frame constants worked out on the CPU (Quest) | no gain |
| The shadow taps' mip level corrected for anisotropy | further from the old image than the plain level |
| A cheaper phase function with reciprocal square roots (PC) | no change |
| Tidying the cloud setup: one pair of derivatives, uniform expressions in the vertices (PC) | no change |
| One self-shadow tap instead of two (PC) | 1.5 % cheaper, 20 % off in the worst 0.1 % of pixels |
| Fewer rays for the multiple scattering table, 36 x 14 instead of 64 x 20 | the table changes by 13 % |
| The air or the phase in the vertices of Unity's skybox mesh | about 750 vertices, 7 to 13 degrees apart: too coarse |

A PC result does not settle it for a headset: a computed mip level instead of given gradients was 8 % slower on the GTX 1080,
and reading the cloud noise without given gradients is among what paid off best on the Quest.

## How to measure

`scripts/quest-sky-bench.ps1` on a headset (worn or kept awake for the whole run, about 21 minutes), and
`scripts/SkyCost.cs` on the PC. Look at the bench's screenshots before believing its times.
Compare variants in one run: timings drift between runs, by about 0.1 ms on the Quest. To choose between ideas on the Quest,
the bench's cases can show a copy of the sky's material with a keyword of the variant's on, so that one build compares them
all.
