# Dynamic Sky: optimization plan

What could make the sky cheaper, with what each idea measured on temporary shader variants. 2026-12-02. **Done the same
day:** the changes that leave the image as it is (cloud light only where there is cloud, the ground fix and early return,
the exposure in the vertices, the probe's basis, kept transmittances and no garbage, the reflection mips) and the air
map; what they came to is in [design.md](../dynamic-sky/design.md), Performance log. Still open: a Quest measurement,
and everything below the first two points of the suggested order.

## How it was measured

GeForce GTX 1080, Direct3D 12, 1920 x 1080 of sky into a half-float target, best of 9 to 11 rounds with the variants
interleaved. Absolute times drift between runs, so compare only within a row. "Image" is the difference from today's sky
in unexposed radiance: the mean, and the worst 0.1 % of pixels. **None of it is measured on a Quest**, whose GPU may
rank these differently.

## Where the pixel time goes

Day, partly cloudy, looking up:

| | ms |
|---|---|
| air only (clouds switched off) | 0.064 |
| the cloud code with both layers off: mapping the planes, derivatives, phase functions, compositing | 0.103 |
| cirrus only | 0.113 |
| cumulus only | 0.124 |
| both layers | 0.134 |

The largest part of the clouds is what runs in every pixel before any layer is read.

## Measured wins

| Idea | Case | ms: now, with it | Image |
|---|---|---|---|
| **Light the clouds only where there is cloud**: read both layers first, then the phase functions and light in one branch | clear / fair | 0.134 to 0.106 / 0.133 to 0.108 | unchanged |
| | partly cloudy / overcast | 0.138 to 0.121 / 0.153 to 0.151 | unchanged |
| **The ground reuses the air**: `DSkyGround` looks the air up a second time below the horizon, and gets what `DSkyAir` already returned | looking down / level | 0.148 to 0.109 / 0.157 to 0.141 | unchanged |
| ... and returns early more than 7 degrees below the horizon, where only the ground colour shows (derivatives must be taken before the branch) | looking down / level | 0.148 to 0.047 / 0.157 to 0.119 | unchanged looking down |
| **Air map**: see below | day, air, looking up | 0.080 to 0.048 | 0.06 %, 0.5 % |
| | level, with the ground fix | 0.102 to 0.048 | 0.04 %, 0.4 % |
| | towards the sun at noon / at the horizon, with the ground fix | 0.178 to 0.128 / 0.235 to 0.140 | 0.05 %, 0.5 % / 0.19 %, 1.3 % |
| | towards the moon | 0.138 to 0.125 | 0.00 %, 0.4 % |
| Read URP's pre-exposure once a vertex, not from its texture in every pixel | with exposure on | 0.084 to 0.082 | unchanged |
| Warp the star grid with a quadratic instead of two `atan` | night | 0.124 to 0.113 | stars move a little |

**Together** (cloud light only where there is cloud, ground reuses the air, air map at 128, pixel angle only when stars
are out):

| 1920 x 1080 of sky | ms: now | ms: together | Image |
|---|---|---|---|
| day, clear | 0.157 | 0.093 | 0.06 %, 0.5 % |
| day, partly cloudy | 0.167 | 0.112 | 0.05 %, 0.4 % |
| day, overcast | 0.192 | 0.152 | 0.02 %, 0.2 % |
| day, partly cloudy, level view | 0.159 | 0.095 | 0.03 %, 0.4 % |
| sunset | 0.162 | 0.102 | 0.16 %, 0.8 % |
| night, partly cloudy | 0.208 | 0.176 | 0.05 %, 0.5 % |

For scale, filling the same target with one colour takes about 0.045 ms.

### The air map

A small map of the air's radiance over directions (sun, moon and airglow added up, in nits), drawn again only when the
sun or moon moves. A pixel reads it with a square root, a divide and one fetch, where today it takes two arc cosine
approximations, four square roots and a fetch for each light. The mapping is the hemi-octahedral one with the height
replaced by its square root, which puts the resolution at the horizon:

    s = sqrt(saturate(d.y));  p = d.xz / (abs(d.x) + abs(d.z) + s);  uv = (p.x + p.y, p.x - p.y) * 0.5 + 0.5

Below the horizon it reads the horizon, which is what the ground fades from. 128 x 128 half floats (128 KB) were enough;
192 halves the already small error. Drawing it takes 0.013 ms. The air is smooth, so this cache has no edges to step, as
the visible-sky cache's clouds did.

### Stars as geometry (not prototyped)

At night with the air map, the stars are 0.048 of 0.095 ms: every sky pixel finds its cell and hashes it. About 3,000
small quads drawn after the skybox would cost next to nothing, with each star's cloud cover worked out in its vertices.

## Tried and not worth it on this PC

| Idea | Result |
|---|---|
| A cheaper phase function (reciprocal square roots) | no change |
| Tidying the cloud setup: one pair of derivatives, uniform expressions moved to the vertices, one explicit mip level | no change |
| `SampleLevel` with a computed mip level instead of `SampleGrad` | 8 % slower (0.141 to 0.153); may differ on a Quest |
| Pixel angle only when stars are out | no change by itself, and inside the condition it came out larger on Direct3D: bigger stars |
| One self-shadow tap instead of two | 1.5 % cheaper, 20 % off in the worst 0.1 % of pixels |
| Fewer rays for the multiple-scattering table (36 x 14 instead of 64 x 20) | the table changes by 13 % |
| The air or the phase per vertex | Unity's skybox mesh has about 750 vertices, 7 to 13 degrees apart: too coarse |

## Not per pixel

Editor on the dev PC (Mono), so read the CPU times as ratios.

- **`Evaluate`, about 105 us a frame** while time passes. Half is `SkyAtmosphere.Transmittance`, 18 us a call, three
  times: for the sun light, the moon light, and the sun again in `UpdateGround`. Keep the results until the elevation or
  the haze changes.
- **Ambient probe:** `SkyAmbient.Project` takes 446 us (1,024 `AddDirectionalLight` calls); summing a basis worked out
  once a texel takes 86 us and agrees to 7e-7. `ApplyProbe` also copies the readback into a new 16 KB array each time,
  and `SkyAmbient.Evaluate` allocates two arrays.
- **Table redraws, GPU:** transmittance 0.031 ms, multiple scattering 0.29 ms, a sky view 0.057 ms. A change of haze
  redraws all of them at once, and made-up weather changes the haze in 2 % steps: spread the redraw over frames. A sky
  view with 16 ray steps instead of 24 takes 0.039 ms and differs by 0.3 to 0.5 % (worst 0.1 % under 2 %).
- **Reflections:** a source face 0.015 ms; filtering all mips 0.38 ms a cycle. Mip 0 is a plain copy that is drawn
  (0.044 ms), mip 7 is not read by URP, and a large mip's six faces could take a frame each.
- **Cloud noise:** 98 ms on the first frame and for each new seed; generate it off the main thread.

## For the Quest only, unmeasured

- **Half precision** for the colour and shape math: tried on 2026-12-03, gained at most 0.09 ms, and was taken out.
  Not checked: whether the driver ran it in 16 bits.
- **Foveated rendering** is off in the demo (the OpenXR feature is disabled, and the headset's log shows `Fov=0`). URP's
  skybox pass supports it, and it would help the whole frame.
- **Shader variants** for what is switched off (clouds, stars, moon) in place of branches on uniforms: on the PC an
  air-only sky was 6 % cheaper with the cloud code compiled out.
- Variable rate shading for the sky: not looked into.

## What is left, with and without loss

On the Quest 3, after everything below that is done (design.md, Performance log): the air alone 0.60 ms over no sky
against 0.40 for a plain colour, a partly cloudy day 1.83, Super Cheap 1.08.

Quest 3 on 2026-12-03 (design.md, Performance log): a skybox of one colour costs 0.37 ms over no sky, Dynamic Sky's air
1.09, a partly cloudy day 2.30, Super Cheap 1.36. Half precision was tried, gave next to nothing and was taken out.

Without visible loss:

- Done: smaller programs without clouds or moon; stars as small quads drawn after the sky (design.md, Performance log);
  a small step of the haze drawn a table a frame.
- On the Quest the smaller programs took the air from 0.7 to 0.41 ms over a plain colour, and a partly cloudy night from
  3.36 to 2.27 ms over no sky.
- Done: Super Cheap without its cloud code while there is no cloud, and without moonlight while there is none.
- Done: the cloud noise at the hardware's mips, the shadow taps at a mip level (a small difference near the horizon),
  and the sun's and moon's discs as quads (design.md, Performance log).
- Done: a seed's noise made in 25 ms instead of 67 on the dev PC. Making it off the main thread is not done: the sky
  would show without clouds until it is ready.
- Measured and dropped: the clouds' per-frame constants from the CPU (no gain), full precision in Super Cheap (slower).

With some loss:

- No cirrus (about 0.3 ms on a partly cloudy day).
- Clouds without their own shadow, and no stars (Super Cheap).
- Cloud shape from one fetch instead of two in Super Cheap (the zone map read with the shape), changing how clouds group.
- The air in the vertices of a finer dome of our own, softening the horizon and the glow round the sun.
- For the whole frame: foveated rendering, a lower render scale, or a lower shading rate for the sky.

## Suggested order

1. Changes that leave the image as it is: cloud light only where there is cloud; the ground fix and early return;
   exposure in the vertices; the probe basis, kept transmittances and no garbage; the reflection mips.
2. The air map.
3. Measure on the Quest. Then try foveated rendering there.
4. If needed: stars as geometry; tables redrawn over frames.
