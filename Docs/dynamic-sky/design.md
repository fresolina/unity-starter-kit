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
  moon's light), and the full moon's 0.25 lux by default. The moon light is off while the sunlight is at least 1,000
  times the moonlight, both without clouds: it would add nothing, and costs shadows and a GI layer.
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
The probe is the clear sky's, without the clouds: skylight changes little with cloud cover, and a light baked
from the probe (Baked GI, Traced Surface GI) would otherwise be composed again every few seconds as clouds drift. It is
drawn again when the sky signature (the sun's and moon's height, the haze) moves by more than a threshold (the sun's
height by 0.1 of its sine, about 6 degrees, and half of that in a twilight, where the air reddens the sun and the sky
changes fastest; not at all while the sun is above 30 degrees) and the interval (0.25 s) has passed. In play mode the ambient light goes from one probe to the next over the time between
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

### Performance

See the [performance log](performance.md).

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
