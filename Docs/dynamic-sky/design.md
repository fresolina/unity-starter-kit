# Dynamic Sky: design

Status: built in `packages/dynamic-sky/` (runtime, shaders, tests) and shown in the demo project's `Assets/Gi/RoomsSky` scene. Measured on
the dev PC in the Editor (Direct3D 12); not yet on the web. 2026-11-30. On a Quest 3 the
Rooms Sky scene, with Traced Surface GI, takes 10.2 ms of GPU time where Rooms without the sky takes 6.0 ms (2026-12-02).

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
  shaded; inside the shader each part (moon, stars, clouds, ground) is skipped by a branch on a uniform.
- **One texture for the atmosphere.** The tables are packed in one atlas, so the sky binds one texture for the air.
- **Nits.** Radiance is in cd/m2; a light's intensity is its illuminance in lux divided by pi, the project's units: sun
  100,000 lux at the ground, full moon 0.25 lux. Pair it with auto exposure: the sky spans eighteen stops.
- **Deterministic.** See [Determinism](#determinism).

## Parts

### Astronomy (`SkyCalendar`)

A pure function of day of year, local solar time, latitude and the moon's age at the start of the year. The sun is on the
ecliptic (its longitude from the day), the moon on an orbit 5.1 degrees inclined to it, one synodic month round,
so the phase is the moon's elongation from the sun, not a number: a full moon is opposite the sun and rises at sunset,
and a new moon stands beside it. Both are turned into the observer's horizon frame with the local sidereal angle, which
is also the matrix that turns the stars (the celestial pole stands at the latitude, in the north). World axes: x east,
y up, z north. Checked by tests: equinox and solstice noon elevations, sunrise in the east, the midnight sun, the
pole, the phases.

### Atmosphere (`SkyAtmosphere`, `SkyLuts`, `DynamicSkyLut.shader`)

Hillaire (2020), *A Scalable and Production Ready Sky and Atmosphere Rendering Technique*: Rayleigh scattering,
Mie scattering and absorption, ozone absorption, in km with Earth's constants, and four tables:

| Table | Size | Depends on |
|---|---|---|
| Transmittance (height, view angle) | 256 x 64 | the air |
| Multiple scattering (sun angle, height) | 32 x 32 | the air |
| Sky-view of the sun (angle above the horizon, angle round from the sun) | 192 x 96 | the air, the sun's elevation |
| Sky-view of the moon | 192 x 96 | the air, the moon's elevation |

Tables hold radiance **per unit of the light's irradiance**, so the sun's and moon's brightness, the weather's clouds and
the time of day's colour of the light cost no redraw: the skybox multiplies by lux. The sky-view is a function of the
angle round from the light and the elevation of the light only (the air is the same all round), so one table serves any
azimuth; its parameters are spent where the sky changes fastest: the angle above the horizon as `sqrt` and the angle from
the light as `sqrt`, so the aureole round the sun and the bright band at the horizon get the texels. The observer's height
is one value for the tables (`ObserverAltitude`); the sky is drawn for a point on the ground.

The planet's shadow is tested per sample, so twilight works: the sky is lit from above after the sun has set.

**Atlas.** The four tables sit in one 512 x 256 RGBA half texture (`SkyAtlasLayout`, mirrored by `SkyCommon.hlsl`);
fetches take half a texel in from the tile's edge, so bilinear filtering never reaches the next tile. A table is drawn
into a scratch target at its size and copied into its place (`CopyTexture`), because a pass reads the atlas and cannot
draw into it.

**Cache.** A table is drawn again only when what it depends on changes (`SkyLuts`):

- transmittance and multiple scattering when the air's `Signature` changes: the haze is rounded to 2 %, so a slowly
  changing weather rebuilds them in steps, not every frame;
- a light's sky-view when its elevation has moved a step (0.1 degree by default), not every frame; the table is
  then up to a step stale, which is invisible;
- the sun's table not at all while the sun is more than 20 degrees below the horizon, the moon's while it is down or
  new (no moonlight).

Tests assert each rule by counting redraws.

### Rendering (`DynamicSkybox.shader`, `SkyRender.hlsl`)

A fragment costs, at most: one atlas fetch for the sun's air and one for the moon's, a noise fetch for the cirrus and one
for the cumulus plus two taps towards the sun (and one towards the moon) for its shading, one transmittance fetch for
a disc's colour, and arithmetic. By day it is two fetches and the clouds; by night the moon's fetch and the stars.

- **Air:** the sky-view tiles, times each light's irradiance, plus a constant night sky (airglow).
- **Clouds:** two layers, a cumulus layer and a high cirrus layer, each a plane above the observer; a direction maps to the
  plane by `altitude / y`, faded out towards the horizon, where the plane's footprint grows without bound. One RGBA noise
texture serves both (below). The cumulus layer has two scales so that the sky has structure, not a uniform scatter:  a **zone map** (the noise's R channel, read several cumulus tiles to one, 3 by default, 1.8 to 5.5 by seed) says where  cloud masses are, and coverage sets how high the map must be to count (0.8 at coverage 0, 0.22 at 1), so a low  coverage leaves a few separate zones in a clear sky, possibly one big cloud, and a high one joins them into an  overcast. Inside a zone a threshold on the shape channel falls from the zone's edge to its core, so the core is one solid  cloud and the edge breaks into smaller ones, eroded by the billow channel (`DSkyCloudShape`, mirrored by  `SkyClouds.Shape`). Outside a zone the shape noise is not fetched. The map drifts with the same wind at its own scale,  so a big cloud crosses the sky as one. The seed also sets the clouds' size (0.6 to 1.7 times Cloud Tile Km) and  the zone size, scaled by **Cloud Variety**; with the zone map, no 10 km tile repeats in view. Opacity is  `1 - exp(-density x optical depth)`. Lit by
  the sun and moon: taps through the layer towards each light give a self-shadow (a thick cloud is dark underneath and its
  far side from the sun dim), a dual-lobe phase function the silver lining, plus the sky's own light from above. The
  layers are composited in order, cirrus behind cumulus, over the air and what is behind (stars, discs). Texture gradients are
  taken before the branches, so mip selection is right inside them.
- **Sun disc:** analytic, limb-darkened, the colour of the sun after the air (a transmittance fetch), capped
  (`SunDiscMaxRadiance`, 4e6 nits): the real 1.6e9 would overflow half floats after exposure.
- **Moon disc:** analytic. The phase is the sphere's shading: a normal on a disc, a dot with the sun's direction in the moon's
  frame, so the terminator is geometrically right; seas from the noise texture; limb darkening; a little earthshine; the
  colour of the air. Its radiance is the sun's irradiance times an albedo of 0.12 over pi, about 3,800 nits at full.
- **Stars:** no texture. The star field is a hashed cell grid on the six faces of a cube (warped by `atan` to even out
  the cells' sizes), at most one star per cell, placed in the cell's inner part; a star's disc is as wide as the pixel
  (0.55 of its footprint), so it never shimmers and never vanishes at any resolution or field of view; brightness a power of
  a hash (few bright, many dim), colour from blue-white to orange, a twinkle per star. Fixed in the celestial frame
  (`EquatorialToWorld`), so they turn with the hour. Hidden by the sky's own light (`exp(-sky luminance / 0.3 nits)`), by the
  clouds in front, and near the horizon, so they appear at dusk.
- **Ground:** below the horizon the sky blends into a ground colour, the albedo times the light on the ground (sun,
  moon and the ambient probe's upward light), so a view from outside a building has a horizon and a ground that follows the
  light; it is also what lights the lower half of the ambient probe.
- **Exposure:** the skybox multiplies by URP's pre-exposure when the pipeline's Use Exposure is on (`PRE_EXPOSE_SKY`,
  `_ExposureMultiplierTexture`), and not in the environment capture, as URP's own skyboxes.

### Noise (`SkyNoise`)

One tileable 256 x 256 RGBA8 texture per seed, generated on the CPU with integer hashes (rows in parallel, 91 ms on the dev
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
- `RenderSettings.sun` is set to whichever light is above the horizon's lower limit.

### Ambient light (`SkyAmbient`)

The sky, without the discs and stars, is drawn into a 32 x 32 octahedral map (`DynamicSkyProbe.shader`), read back
asynchronously (a few frames' latency, no stall) and projected into a `SphericalHarmonicsL2`, the scene's ambient probe
(`AmbientMode.Custom`), so everything that reads the probe sees the sky of the moment: URP's Lit, Simple GI, and Traced
Surface GI, whose sky layers take their multipliers from it every frame (a time of day is exact in the same frame, at the
cost of a compose). Unity's `AddDirectionalLight` is not normalised to a Lambert surface: a uniform field of 1 evaluates
to 1.88 and its direction argument is towards the light, so the projection is calibrated once against a uniform field
(a test: a uniform sky of L gives L from every normal; a sky over the upper hemisphere gives L up, 0 down, L/2 sideways).
The probe is drawn again when the sky signature (the sun's and moon's height, the weather, the sun's cloud
cover) moves by more than a threshold and the interval (0.25 s) has passed, and every 5 s while clouds drift.

Reflections: `DynamicGI.UpdateEnvironment()` every 2 s when a probe arrives and the scene reflects the skybox (off by
setting).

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

CPU, in the Editor, dev PC: generating a seed's noise 91 ms (once); `Evaluate` with nothing changed 0.05 ms; with the sun
moving 0.0075 degrees of hour angle a step 0.055 ms, with 7 sun-table redraws in 200 steps (the redraw step is 0.1 degree of elevation); submitting all the tables
after an air change 0.1 ms (their GPU time is not measured); a synchronous ambient update (two probe renders and
readbacks) 9 ms. The tables total 128 KB of atlas, the probe 8 KB, the noise 340 KB with mips. GPU time per frame of the
skybox shader, on the dev PC and on Quest, is not measured yet.

In the Rooms Sky scene (the L-shaped house of the Traced GI Rooms sample, lit by this sky): the east window of Room 3
throws a sun patch on the floor and the whole room is lit by the sky's
bounce; the same view with the sun off keeps the sky's bounce alone.

## Known limits and next steps

- A thin bright line shows at the corners and the foot of the walls where the sun's shadow map meets them in the Rooms Sky
  scene (it goes with the sun light off; bias 0 on both lights as the GI samples set them). It is the shadow map's resolution
  at a window's distance, not the sky; to look at with a cascade tuned for the house.
- Cloud shapes are two planes of noise: no volume, no parallax within a cloud, and a cloud's shape cannot change shape as it
  moves (it drifts rigidly; the weather changes coverage). A volumetric layer is not planned.
- The sky is drawn for one observer height. Aerial perspective on scene geometry is not done (URP's fog stays).
- Stars are not magnitude-calibrated, nor planets; no eclipse; the moon does not rotate with parallactic angle.
- Rain, lightning and fog are not modelled; `Haze` and `Overcast` give their sky.
- GPU timings on Quest and a WebGL build are to do; the ambient readback needs `AsyncGPUReadback` (WebGL 2 has none: there the
  probe would be computed on the CPU from the tables, not written).
