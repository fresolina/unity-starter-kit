# Dynamic Sky: design

Status: built in `packages/dynamic-sky/` (runtime, shaders, tests) and shown in the Sky sample and Playground demo scene. Measured on
the dev PC in the Editor (Direct3D 12). 2026-11-30. The Sky sample draws in a web player (WebGPU, 2026-12-04); not measured there. On a Quest 3 the
former Rooms Sky scene, with Traced Surface GI, took 10.2 ms of GPU time where Rooms without the sky took 6.0 ms (2026-12-02).

## Goal

A sky for URP that is cheap enough for Meta Quest 3 and WebGL and good enough to test lighting with: a day with a
physically based atmosphere, clouds that move, a sun, a moon with phases and moonlight, stars, and weather. It
lights the scene: it drives a sun and a moon light and the ambient light, in the nits the GI packages work in. It is
deterministic: every random choice takes a seed, and everything that moves is a function of a clock, so a test that
sets both gets the same sky on any frame rate. It is a package of its own (`com.acurati.dynamic-sky`, namespace
`Acurati.DynamicSky`) and depends on neither Simple GI, the radiosity package nor Traced Surface GI: they meet in
the ambient probe (`RenderSettings.ambientProbe`) and in ordinary lights.

## Rules

- **Fragment shaders only.** No compute: the sky must run on WebGL and on Quest's tiled GPU.
- **Draw nothing that did not change.** Every table has a cache key; a frame in which nothing moved submits no work.
- **Spend per pixel only on what is visible.** URP draws the skybox after the opaque objects, so only uncovered pixels are
  shaded; inside the shader each part (moon, clouds, ground) is skipped by a branch on a uniform, clouds and moon also
  by smaller programs, and the stars are quads that cover only their own few pixels.
- **One texture for the atmosphere.** The tables are packed in one atlas, so the sky binds one texture for the air.
- **Nits.** Radiance is in cd/m2; a light's intensity is its illuminance in lux divided by pi, the project's units: sun
  100,000 lux at the ground, full moon 0.25 lux. Pair it with auto exposure: the sky spans eighteen stops.
- **Deterministic.** See [Determinism](#determinism).

## Parts

### Astronomy (`SkyCalendar`)

The Sky sample and Playground instantiate the **Dynamic Sky** prefab from the Sky sample with their own time and weather settings.
The prefab includes the Sun and Moon lights. Each scene adds its own exposure or graphics controls to the instance.
When the scene sky returns from Prefab Mode, it rebinds its atmosphere atlas if the preview replaced it.

Clock Speed scales elapsed time for the solar and lunar calendar, cloud drift and procedural weather. Day Length Minutes
sets the calendar's cycle duration at speed 1. A zero day length holds the calendar while the weather clock can still advance.
At zero clock speed, automatic sky evaluation pauses. Manual edits, pending lookup tables, probe blending, reflections and
star twinkle can still update.

A pure function of day of year, local solar time, latitude and the moon's age at the start of the year. The sun is on the
ecliptic (its longitude from the day), the moon on an orbit 5.1 degrees inclined to it, one synodic month round,
so the phase is the moon's elongation from the sun, not a number: a full moon is opposite the sun and rises at sunset,
and a new moon stands beside it. Both are turned into the observer's horizon frame with the local sidereal angle (the
celestial pole stands at the latitude, in the north). World axes: x east,
y up, z north. Checked by tests: equinox and solstice noon elevations, sunrise in the east, the midnight sun, the
pole, the phases.

### Atmosphere (`SkyAtmosphere`, `SkyLuts`, `DynamicSkyLut.shader`)

Hillaire (2020), *A Scalable and Production Ready Sky and Atmosphere Rendering Technique*: Rayleigh scattering,
Mie scattering and absorption, ozone absorption, in km with Earth's constants, four tables, and the air map drawn from
them:

| Table | Size | Depends on |
|---|---|---|
| Transmittance (height, view angle) | 256 x 64 | the air |
| Multiple scattering (sun angle, height) | 32 x 32 | the air |
| Sky-view of the sun (angle above the horizon, angle round from the sun) | 192 x 96 | the air, the sun's elevation |
| Sky-view of the moon | 192 x 96 | the air, the moon's elevation |
| Air map (direction over the upper hemisphere) | 128 x 128 | the sky-views, the sun's and moon's direction and light, the night sky |

Tables hold radiance **per unit of the light's irradiance**, so the sun's and moon's brightness, the weather's clouds and
the time of day's colour of the light cost no redraw: the skybox multiplies by lux. The sky-view is a function of the
angle round from the light and the elevation of the light only (the air is the same all round), so one table serves any
azimuth; its parameters are spent where the sky changes fastest: the angle above the horizon as `sqrt` and the angle from
the light as `sqrt`, so the aureole round the sun and the bright band at the horizon get the texels. The observer's height
is one value for the tables (`ObserverAltitude`); the sky is drawn for a point on the ground.

The planet's shadow is tested per sample, so twilight works: the sky is lit from above after the sun has set. The multiple
scattering and the sky views are stored times 4096 (`DSKY_TABLE_SCALE`): per unit of the sun's irradiance a twilight is
down at 1e-7, where half floats as they are stepped through a few red and purple colours in blocks. Whatever reads them
must do so in full precision, so the atlas is declared `Texture2D<float4>`: read in a mobile GPU's half precision, the
Quest 3's compiler multiplied a stored value by the sun's irradiance before taking the scale off, past the largest half
float, which made the air map the largest value everywhere, the ambient probe NaN and, exposed by it, the view white.
The PC's tests cannot show this: look at the headset (the bench's screenshots).

**Atlas.** The tables and the air map sit in one 512 x 256 RGBA half texture (`SkyAtlasLayout`, mirrored by
`SkyCommon.hlsl`); fetches take half a texel in from the tile's edge, so bilinear filtering never reaches the next tile.
A table is drawn into a scratch target at its size and copied into its place (`CopyTexture`), because a pass reads the
atlas and cannot draw into it.

**Air map** (`DSkyAirMapUv`, pass 3 of `DynamicSkyLut.shader`). What the sky is drawn from: the air towards every
direction of the upper hemisphere, the sun's and moon's sky-views times their light plus the night sky, in nits. The
layout is an octahedron's upper half with the height replaced by its square root, which spends the texels near the
horizon; below the horizon a lookup reads the horizon. A pixel reads it with a square root, a divide and one fetch,
for both lights; reading the sky-views took two arc cosines (`DSkyAcos01`, a square root and a cubic), more square roots
and a fetch for each light. Against reading the views directly it differs by 0.04 % on average and by about 1 % in the
worst pixels of a twilight (a test holds it under 0.5 % on average). The air is smooth, so a map this small has no edges
to step.

**Cache.** A table is drawn again only when what it depends on changes (`SkyLuts`):

- transmittance and multiple scattering when the air's `Signature` changes: the haze is rounded to 2 %, so a slowly
  changing weather rebuilds them in steps, not every frame;
- a light's sky-view when its elevation has moved a step (0.1 degree by default; the sun's a quarter of it from 3
  degrees above the horizon to 17 below, where the brightness changes fastest), not every frame; the table is
  then up to a step stale, which is invisible;
- the sun's table not at all while the sun is more than 20 degrees below the horizon, the moon's while it is down or
  new (no moonlight);
- the air map when a sky-view was drawn again, the sun or the moon has moved a step (round or up), a light's brightness
  changed (the moon's by 1 %, which its phase takes hours to), or the night sky did.

In play mode a small step of the haze (up to 0.1, as a changing weather takes) is drawn **over four frames**, so that no
frame pays for all the tables: the transmittance, then the multiple scattering (the dearest), then the sun's view, then
the moon's, each followed by the air map. For those frames the tables are of two hazes 0.02 apart or so, which does not
show. The first drawing, a larger step, other air and anything outside play mode are drawn at once.

Tests assert each rule by counting redraws.

### Rendering (`DynamicSkybox.shader`, `SkyRender.hlsl`)

What is the same in every direction (`DSkyFrame`: the sky's own light on the clouds, the sun's light above them, the
cosine and sine that turn the cirrus) is worked out in the skybox's vertices and passed to the
pixels unchanged; the reflection and probe passes work it out in their pixels. URP's pre-exposure is read there too, once a
vertex instead of from its texture in every pixel.

A fragment costs, at most: one atlas fetch for the air, a noise fetch for the cirrus and two for the cumulus (the zone
map and the shape) plus two taps towards the sun (and one towards the moon) for its shading, and arithmetic. More than 7
degrees below the horizon it is the ground's colour, after the clouds' three fetches while there are clouds: those are
read at the hardware's own mips, which on the Quest are far cheaper than gradients given to the fetch, and that has to
happen before any branch on which pixels differ. The taps towards a light are read at a mip level worked out from the
point's footprint, without the anisotropy: their shading differs a little where the footprint is stretched, near the
horizon (a few percent in the worst 0.1 % of pixels).

While there is no cloud, and while the moon neither shows nor lights anything, the skybox runs a program built without
them (keywords `DSKY_NO_CLOUDS`, which Super Cheap's skybox has too, and `DSKY_NO_MOON`, set by `DynamicSky` from the same conditions as the flags the whole
program branches on; the image is the same). A player builds all of them; the first use of one on a device may take a
moment while its pipeline is made.

- **Air:** the air map: the sky-views times each light's irradiance, plus a constant night sky (airglow).
- **Clouds:** two layers, a cumulus layer and a high cirrus layer, each a plane above the observer; a direction maps to the
  plane by `altitude / y`, faded out towards the horizon, where the plane's footprint grows without bound. One RGBA noise
texture serves both (below). The cumulus layer has two scales so that the sky has structure, not a uniform scatter:  a **zone map** (the noise's R channel, read several cumulus tiles to one, 3 by default, 1.8 to 5.5 by seed) says where  cloud masses are, and coverage sets how high the map must be to count (0.8 at coverage 0, 0.22 at 1), so a low  coverage leaves a few separate zones in a clear sky, possibly one big cloud, and a high one joins them into an  overcast. Inside a zone a threshold on the shape channel falls from the zone's edge to its core, so the core is one solid  cloud and the edge breaks into smaller ones, eroded by the billow channel (`DSkyCloudShape`, mirrored by  `SkyClouds.Shape`). Outside a zone the shape noise is not fetched. The map drifts with the same wind at its own scale,  so a big cloud crosses the sky as one. The seed also sets the clouds' size (0.6 to 1.7 times Cloud Tile Km) and  the zone size, scaled by **Cloud Variety**; with the zone map, no 10 km tile repeats in view. Opacity is  `1 - exp(-density x optical depth)`. Lit by
  the sun and moon: taps through the layer towards each light give a self-shadow (a thick cloud is dark underneath and its
  far side from the sun dim), a dual-lobe phase function the silver lining, plus the sky's own light from above. The
  layers are composited in order, cirrus behind cumulus, over the air. Where a view
  meets a level plane, and how that moves from pixel to pixel (`DSkyCloudPlane`), is taken before any branch that differs
  between pixels, as are the two layers' fetches; the light on them (the phase functions, the taps, the fade) is worked
  out only in pixels that have some cloud. The sun lights them from the cumulus' height: until it is below their
  horizon, a degree or two under the ground's, where its light fades out.
- **Discs** (`SkyDiscQuads`, `DynamicSkyDiscs.shader`): not part of the skybox but a small quad each, drawn after it and
  added to it, as the stars are, so that only the pixels round a disc pay for one, and for both qualities. A disc's
  pixels read the clouds in front of it as the skybox does and fade it into the ground below the horizon; the result is
  that of drawing it in the skybox. A quad reaches a pixel or so past its disc, and the disc's edge is smoothed over that
  pixel in the shader (MSAA does not reach inside a quad). The sun is thousands of times over white, where a plain share of
  it for a half-covered pixel is as white as the disc; so with exposure on, the share is taken of what a tonemapper makes
  of the light (x / (1 + x), near enough). Both the discs' and the stars' programs take URP's exposure by its
  `_EXPOSURE` keyword: `PRE_EXPOSE_SKY`, the skybox's, is on only while URP draws the skybox, and with it they were not
  exposed at all (a thin crescent's earthshine showed as a second sun). A camera that shows the skybox some other way (a reflection or lighting bake) gets
  no discs, which are lights anyway.
- **Sun disc:** analytic, limb-darkened, the colour of the sun after the air (a transmittance fetch), capped
  (`SunDiscMaxRadiance`, 4e6 nits): the real 1.6e9 would overflow half floats after exposure.
- **Moon disc:** analytic. The phase is the sphere's shading: a normal on a disc, a dot with the sun's direction in the moon's
  frame, so the terminator is geometrically right; seas from the noise texture; limb darkening; earthshine (1e-4 of the sun, as the real one); the
  colour of the air. Its radiance is the sun's irradiance times an albedo of 0.12 over pi, about 3,800 nits at full.
- **Stars** (`SkyStarField`, `DynamicSkyStars.shader`): not part of the skybox but a small quad each, drawn after it,
  first of the transparents, added to it at the far plane, so only the pixels round a star pay for one. The star field is
  a hashed cell grid on the six faces of a cube (warped by `atan` to even out the cells' sizes), at most one star per
  cell, placed in the cell's inner part, made into a mesh on the CPU once per seed and density (about 3,000 stars);
  brightness a power of a hash (few bright, many dim), colour from blue-white to orange. They stand still in
  the world: turned with the hour as the real sky is, they raced across it in a day a few minutes long. About one in three
  twinkles (**Twinkle** is how deep), by two waves that do not repeat together; in Play mode also while the sky stands
  still. The vertex shader places a quad, as wide as 3.5 of
  the star's sigmas, which are 0.55 of the angle a pixel spans there, so it never shimmers and never vanishes at any
  resolution or field of view; it hides it by the sky's own light (`exp(-sky luminance / 0.3 nits)`), by the clouds in
  front (the same layers as the skybox's, read once at the star, so a star fades as a whole at a cloud's edge) and near
  the horizon, so they appear at dusk. They are drawn for each camera that clears to this skybox (not for overlay
  cameras, material previews, or the reflections and the ambient probe). Being transparents, they are not in the
  pipeline's opaque texture, which what refracts the background reads. Against computing
  them in every pixel of the skybox, their light in a night view differs by under 3 %.
- **Ground:** below the horizon the sky blends into a ground colour, the albedo times the light on the ground (sun,
  moon and the ambient probe's upward light), so a view from outside a building has a horizon and a ground that follows the
  light; it is also what lights the lower half of the ambient probe. The haze it blends from is the air already read (a
  lookup below the horizon reads the horizon's), and from `DSKY_GROUND_FADE` (the sine, 0.12) down the pixel returns
  the ground's colour before reading anything else.
- **Exposure:** the skybox multiplies by URP's pre-exposure when the pipeline's Use Exposure is on (`PRE_EXPOSE_SKY`,
  `_ExposureMultiplierTexture`), and not in the environment capture, as URP's own skyboxes.

### Noise (`SkyNoise`)

One tileable 256 x 256 RGBA8 texture per seed, generated on the CPU with integer hashes (rows in parallel, except in a web player, where `Parallel.For` never returned; 25 ms on the dev
PC, once per seed and cached): R a smooth Perlin map of where the clouds are (the zone map, read at a scale several tiles to one); G the
shape, Perlin noise filled out with Worley noise; B Worley billows at 8, 16 and 32 cells; A Perlin streaks stretched along u for cirrus.
Each channel is stretched to a mean of 0.5, so
a given coverage covers the same share of sky whatever the seed. The four noises share a texture, so a cloud costs one fetch
instead of four. The CPU keeps the pixels: `SkyClouds` reads them to dim the sun and moon (below).

### Lights (`DynamicSky`)

- **Sun and moon lights** are directional lights, made as children if not given. Colour and illuminance are the
  atmosphere's transmittance along the light's direction, integrated on the CPU with the same medium the tables use
  (`SkyAtmosphere.Transmittance`), so a low sun is orange and dim; intensity is the brightest colour in lux over pi. The
  moon is the sun's light reflected, warm, scaled by the phase (`illumination^3`: a half moon gives an eighth of a full
  moon's light), and the full moon's 0.25 lux by default.
- **Clouds dim lights.** `SkyClouds.Transmittance` runs the shader's cloud function on the CPU along the light's direction
  (five taps over the disc), so a cloud drifting over the sun darkens the room, in the same frame it shades the sky. For the GI
  packages this is a light's colour or intensity changing, which costs them a compose, not rays.
- The integration through the air takes 64 steps: its result is kept until the elevation, the haze or the air change
  (`SkyTransmittanceMemo`), and the ground's light uses the sun's.
- `RenderSettings.sun` is set to whichever light is above the horizon's lower limit.

### Ambient light (`SkyAmbient`)

The sky, without the discs and stars, is drawn into a 32 x 32 octahedral map (`DynamicSkyProbe.shader`) of full floats, read back
as it is (a web player, 6000.7.0b11 on WebGPU, turned some texels of a half-float map into NaN and huge values while converting
them for the readback, and the ground's light, taken from the probe before, spread them until the view was white),
asynchronously (a few frames' latency, no stall) and projected into a `SphericalHarmonicsL2`, the scene's ambient probe
(`AmbientMode.Custom`), so everything that reads the probe sees the sky of the moment: URP's Lit, Simple GI, and Traced
Surface GI, whose sky layers take their multipliers from it every frame (a time of day is exact in the same frame, at the
cost of a compose). Unity's `AddDirectionalLight` is not normalised to a Lambert surface: a uniform field of 1 evaluates
to 1.88 and its direction argument is towards the light, so the projection is calibrated once against a uniform field
(a test: a uniform sky of L gives L from every normal; a sky over the upper hemisphere gives L up, 0 down, L/2 sideways).
What each texel adds to the nine coefficients is worked out once, with `AddDirectionalLight`, and a probe is the sum
(tested against adding every texel as a light); a probe makes no garbage.
The probe is drawn again when the sky signature (the sun's and moon's height, the weather, the sun's cloud
cover) moves by more than a threshold (the sun's a fifth as large in a twilight) and the interval (0.25 s) has passed,
and every 5 s while clouds drift. In play mode the ambient light goes from one probe to the next over the time between
them, so that neither it nor an exposure that follows it (the Sky sample's) steps.
With Drive Ambient enabled, the sky saves the scene's ambient mode and probe before taking control. Turning the option
off or disabling the component restores both. A readback from before the release cannot replace the restored probe.

### Reflections (`SkyReflection`, `DynamicSkyReflection.shader`)

The reflection cubemap has a front that is shown and a back that is drawn **a step a frame** from one
snapshot of the sky's shader values (`SkySnapshot`), then swapped to the front. A new back is started at most every
interval (sooner if the sun has moved 0.25 degrees) and not at all while the sky stands still. A **jump** (the time or the
weather set by hand, another seed, the sun moved 5 degrees, the clouds about 3 degrees) draws the front whole at once. In
play mode the steps run in `Update`; in Edit mode `Evaluate` draws the whole cubemap. Tools can call
`UpdateReflectionsNow()` to finish the cubemap for the evaluated sky.

**Reflections** (`Drive Reflections`, on). The sky without discs and stars is drawn into a cubemap (128 a face), one face a
frame; its mips are made and the sharpest copied into a second cubemap; then that one's mips are filtered from the
first, with GGX importance sampling at the roughness URP reads from each mip: mip 1 a face a frame, mips 2 to 6 a mip a
frame, 18 steps in all. URP reads no mip past 6, and the second cubemap has none. The finished cubemap becomes
`RenderSettings.customReflectionTexture` (mode Custom), unless the scene has a custom cubemap of its own; the scene's
setting comes back when the sky is disabled. This replaces `DynamicGI.UpdateEnvironment()`, which did not change what
was reflected. Checked with a mirror sphere against the sky in seven directions at noon and sunset: blue within about
10 %.

## Determinism

- `Seed` (an int) drives the noise, the star field, the made-up weather and the clouds' starting offset. The hash is PCG's
  output function in C# (`SkyRandom`) and HLSL (`DSkyHash`), the same on both; there is no use of `UnityEngine.Random`.
- Weather (`SkyWeatherGenerator`) is a function of the seed and the clock: the weather of a period is a hash of the seed and
  the period's number, chosen among presets by odds and varied, eased from one period to the next. So the same seed and time
  give the same weather however the time was reached.
- Cloud drift is the wind's distance in the clock's time, closed-form (not an integral of frame times), so setting the
  clock gives the same clouds.
- `DynamicSky.ClockSeconds`, `TimeOfDay`, `DayOfYear`, `Seed`, `Weather` are settable and `Evaluate()` brings everything up to
  date at once, so a test sets them and renders; the Play mode `Update` only advances them by `Time.deltaTime`.
- The same state gives a byte-identical image, going back in time gives the same sky back, another seed gives other clouds
  (tests).
- The one exception is `DynamicSky`'s twinkle's time, which is the frame time in Play mode and the clock in Edit mode.

## Measured

CPU, in the Editor, dev PC: generating a seed's noise 25 ms (once; 67 ms while every texel hashed its noise's cells for itself); `Evaluate` with nothing changed 0.05 ms; with the sun
moving 0.0075 degrees of hour angle a step 0.055 ms, with 7 sun-table redraws in 200 steps (the redraw step is 0.1 degree of elevation); submitting all the tables
after an air change 0.1 ms (their GPU time is not measured); a synchronous ambient update (two probe renders and
readbacks) 9 ms. The tables fill 424 KB of the 1 MB atlas and the air map 128 KB more; the probe 16 KB, the noise 340 KB with
mips.

### Performance log

| Date and change | GTX 1080, D3D12 |
|---|---|
| 2026-12-06, paused updates and reflection cleanup after `2345f20` | With a settled sky and ambient and reflection updates disabled, median paused CPU update was 0.047 µs versus 32.907 µs for the former `Advance(0)` plus `Evaluate()` path, replayed in the same Editor session over eight alternating 4,000-call rounds. The updated 1920 × 1080 benchmark measured 0.139 ms Full and 0.076 ms Super Cheap for a partly cloudy day (best of nine rounds). Median CPU plus GPU to readback was 0.531 ms for a sun-view update, 0.923 ms for all tables, 0.310 ms for ambient probe rendering, 0.759 ms for the whole reflection cubemap and 0.329 ms for a reflection step. |
| 2026-12-06, removed the optional sky texture cache after `1e8ea64` | At 1920 × 1080, Full partly cloudy was 0.148 ms and Super Cheap was 0.080 ms (best of nine rounds). The reflection cubemap took 0.766 ms whole and 0.356 ms per sliced step (median CPU plus GPU to readback). Post-removal measurements only. |

`scripts/SkyCost.cs` draws the skybox over a whole 1920 x 1080 half-float target and times it to a readback (how to run
it: its header), and `scripts/quest-sky-bench.ps1` measures on a headset. Not measured on the web.

The Unity Profiler separates the sky's offscreen work into `Dynamic Sky Transmittance`,
`Dynamic Sky Multi Scatter`, `Dynamic Sky Sun View`, `Dynamic Sky Moon View`,
`Dynamic Sky Air Map`, `Dynamic Sky Ambient` and `Dynamic Sky Reflection`.
The visible skybox is part of the renderer's skybox pass. Cached skybox timings below are historical measurements from before that mode was removed. For the complete Playground frame on
Quest, start a development build with `-demoScene Playground -playgroundBench`. It holds the
stereo camera at the spawn and tilts it up for a second view, runs the cases in forward and
reverse order, and logs `[PlaygroundBench]` windows for the headset's VrApi timings.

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

In the Rooms Sky scene (the L-shaped house of the Traced GI Rooms sample, lit by this sky): the east window of Room 3
throws a sun patch on the floor and the whole room is lit by the sky's
bounce; the same view with the sun off keeps the sky's bounce alone.

## Known limits and next steps

- **Optimizing:** [Docs/Plans/sky-optimization.md](../Plans/sky-optimization.md) says where the cost stands, what could
  still make the sky cheaper and what was tried and dropped.
- **Without URP's Use Exposure the sky is not usable**: it and its lights are in nits. With the camera's HDR off it works,
  since the shader applies the exposure itself, but what is over 1 clips before the tonemapper: the glow round a low sun
  turns yellow-grey. HDR display output is not tested.
- A sky that stands still and jumps far, as from day to deep twilight, gets one ambient probe, drawn with the ground still
  lit as before the jump: on the Quest the light from above, which the sample exposes by, stayed hundreds of times too
  bright until the sky was evaluated again. Neither is a change made while a probe is being read asked for again.
  `UpdateAmbientNow`, twice and a few frames after the change, settles it, as the bench does.

- A thin bright line shows at the corners and the foot of the walls where the sun's shadow map meets them in the Rooms Sky
  scene (it goes with the sun light off; bias 0 on both lights as the GI samples set them). It is the shadow map's resolution
  at a window's distance, not the sky; to look at with a cascade tuned for the house.
- Cloud shapes are two planes of noise: no volume, no parallax within a cloud, and a cloud's shape cannot change shape as it
  moves (it drifts rigidly; the weather changes coverage). A volumetric layer is not planned.
- The sky is drawn for one observer height. Aerial perspective on scene geometry is not done (URP's fog stays).
- Stars are not magnitude-calibrated, nor planets; no eclipse; the moon does not rotate with parallactic angle.
- Rain, lightning and fog are not modelled; `Haze` and `Overcast` give their sky.
- GPU timings on the web (a WebGL build) are to do; the ambient readback needs `AsyncGPUReadback` (WebGL 2 has none: there the
  probe would be computed on the CPU from the tables, not written).
