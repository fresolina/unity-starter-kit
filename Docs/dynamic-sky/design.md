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
`Acurati.DynamicSky`) and depends on no GI package: they meet in
the ambient probe (`RenderSettings.ambientProbe`) and in ordinary lights.

## Rules

- **Fragment shaders only.** No compute: the sky must run on WebGL and on Quest's tiled GPU.
- **Draw nothing that did not change.** Every table has a cache key; a frame in which nothing moved submits no work.
- **Spend per pixel only on what is visible.** URP draws the skybox after the opaque objects, so only uncovered pixels are
  shaded; inside the shader each part (moon, clouds, ground) is skipped by a branch on a uniform, clouds and moon also
  by smaller programs, and the stars are quads that cover only their own few pixels.
- **One texture for the atmosphere.** The tables are packed in one atlas, so the sky binds one texture for the air.
- **Nits.** Radiance is in cd/m2; a light's intensity is its illuminance in lux divided by pi, the project's units: sun
  100,000 lux at the ground, full moon 0.25 lux. Pair it with [auto exposure](#exposure): the sky spans eighteen stops.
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
- **A light that sets** fades out from 0.6 degrees above the horizon to 1.1 below, with the colour and the direction it has on the horizon. Until 2026-12-24 the sun's was cut off at the horizon, with
  over 1,000 lux left of it.
- **Clouds dim lights.** `SkyClouds.Transmittance` runs the shader's cloud function on the CPU along the light's direction
  (five taps over the disc), so a cloud drifting over the sun darkens the room. In play mode all of the light takes about two seconds to come or go, as long as a
  cloud's edge takes across the sun in a day of its real length: in one of 5 minutes the sun races past the clouds, and its light changed by up to 60 % within a tenth of a second. For the GI
  packages this is a light's colour or intensity changing, which costs them a compose, not rays.
- The integration through the air takes 64 steps: its result is kept until the elevation, the haze or the air change
  (`SkyTransmittanceMemo`), and the ground's light uses the sun's.
- `RenderSettings.sun` is set to whichever light is above the horizon's lower limit.

### Ambient light (`SkyAmbient`)

The sky, without the discs and stars, is drawn into a 32 x 32 octahedral map (`DynamicSkyProbe.shader`) of full floats, read back
as it is (a web player, 6000.7.0b11 on WebGPU, turned some texels of a half-float map into NaN and huge values while converting
them for the readback, and the ground's light, taken from the probe before, spread them until the view was white),
asynchronously (a few frames' latency, no stall) and projected into a `SphericalHarmonicsL2`, the scene's ambient probe
(`AmbientMode.Custom`), so everything that reads the probe sees the sky of the moment: URP's Lit and the GI packages. Unity's `AddDirectionalLight` is not normalised to a Lambert surface: a uniform field of 1 evaluates
to 1.88 and its direction argument is towards the light, so the projection is calibrated once against a uniform field
(a test: a uniform sky of L gives L from every normal; a sky over the upper hemisphere gives L up, 0 down, L/2 sideways).
What each texel adds to the nine coefficients is worked out once, with `AddDirectionalLight`, and a probe is the sum
(tested against adding every texel as a light); a probe makes no garbage.
The probe is the clear sky's, without the clouds: skylight changes little with cloud cover, and a light baked
from the probe (Baked GI) would otherwise be composed again every few seconds as clouds drift.

- **When it is drawn** (`SkyAmbientSteps`): with each step of the sky, and at most every 0.25 s. As the sun sets, a step is a third to a half of a stop of its light: 0.0075 of the sine of its height in a
  twilight, where the light halves with every degree or so, up to 0.1 for a higher sun, and none above 30 degrees. The moon's height counts once the sun no longer lights the sky, by 0.1 of its sine, which is more than that as a bright moon
  rises in a dark night; and the haze always.
  That makes 83 times in Playground's day, 68 of them in its two twilights.
- **From one to the next:** in play mode the light goes on from each drawing to the next while the sky takes its next step, and is there when that one is drawn. So it changes at an even rate at
  any speed of the clock. In a day of 5 minutes or longer the light from above is less than a stop behind the sky at dusk, in one of a minute 2 stops, and the ground's follows that. Until 2026-12-24 it was drawn half as often, 3 to 5 stops apart at dusk, and reached each drawing within a
  second: the light fell in bursts, with seconds of rest between them, and all that it lights with it. When the time is set, the light goes there within a second, and when the clock
  stops, so does what is left of the step.
- **The ground in it** is lit by the light from above that is shown when it is drawn. After the time is set that is another sky's light, so the sky is drawn twice: with a ground it does not light, and then
  with the light that this gave on the ground. A moonless night set at noon has 0.0006 nits from above and 0.0002 from below by that; with the noon's light on its ground it had 3.7 and
  849, until the moon had moved far enough for another drawing. The next step waits until that light is there. So does a scene that begins: its first light is shown at once, and the ground's part of it follows.
- **A jump** is a sky more than a step and a half further from one look to the next, or a sun that has turned by more than 5 degrees, be it as high as before: from an evening to the morning the bright side changes.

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

## Exposure

Real-world light varies by eighteen stops between sun and moon, and bounced light makes it vary within a scene too, so a fixed
exposure fits neither. It works with any lighting in nits, with or without this package's sky, and was Traced Surface GI's until 2026-12-19. `SkyAutoExposure` (**Rendering > Auto Exposure**) models the parts of human vision a
display needs: what the eye adapts to, how far it adapts in the dark, that it sees what is far brighter all the same, and rod vision at night. It
drives URP 6.7's pre-exposure: the Exposure volume's fixed EV, with Use Exposure on in the Graphics settings. URP then
shows a pixel times 2^-EV, multiplied in by each shader into its own lighting, which it sums in full float, so a sun
at 31,800 does not overflow half floats, and there is no full-screen pass of its own (Quest).

- **Units.** A light's intensity is its illuminance in lux divided by pi, so a white surface renders at its luminance
  in nits (URP's Lit has no 1/pi in its diffuse term): sun 31,831 (100,000 lux), full moon 0.080 (0.25 lux). A lamp's is its
  candelas divided by pi, and by the luminance of its linear colour, which takes light away: 0.43 for a fire's orange, 0.46 for a candle's.
  So a candle (1 cd) is 0.7, and a fire in a wide fireplace 32 (43 cd): small wood fires were measured at 4 to 20 cd, ones a metre wide at
  about 50 and over 100 at their peak (Medina-Alcaide et al. 2021, Hoare 2020). Skies by their luminance: a clear
  day's about 6,000 nits on average, a moonlit night's about 0.003, and the ambient probe taken from such a skybox is
  the sky's light. Emissive things are in nits too: a candle's flame is about 10,000, a wood fire's a few hundred.
- **Tonemapping.** The eye compresses highlights; a display clips them. Without a tonemapper everything above 1 after
  exposure clips to white. Pair the component with AgX in the scene's volume (its contrast 0.9 rather than 1.19 keeps a
  little more of the highlights), HDR on in the URP asset with **Grading Mode** set to High Dynamic Range (see Highlights),
  and post-processing on for the camera. Check
  that the renderer has post-processing at all: a URP renderer without post-process data runs none, silently (The
  Cabin's mobile renderer, so the tonemapping never ran on its Quest). On a tile-based GPU (Quest) use URP 17.7's
  On-Tile Post Processing renderer feature with Tile-Only mode instead of URP's post-processing: it reads the colour
  in the same render pass and resolves MSAA in the shader, covering tonemapping, the grading LUT with its curves,
  colour adjustments, vignette and film grain. Measured in The Cabin on a Quest 3: no cost against the final copy
  the frame makes anyway.
- **Metering picture.** Every 8 frames (Meter Interval) a hidden camera renders the main camera's view (its pose, field of
  view, culling and renderer) into a 64 x 64 HDR target of its own, already pre-exposed, which is read back
  asynchronously. It used to downsample the frame itself after transparents; on a Quest that read broke the render
  pass and wrote the 4x multisampled image out to memory to resolve it, 0.7 ms a frame, and Tile-Only mode forbids
  it. The camera costs the scene's draw calls and shadow map once more per measurement: 0.03 ms a frame measured on
  the Quest. In VR its pose is the centre eye's. URP draws a requested view with the volumes of the camera drawn last, so its light is
  worked out with that EV, not with the one just set.
- **What is not light is not metered.** URP exposes no UI and no unlit colour: they are drawn as bright at any exposure. A sign's
  dark panel then reads darker the more the exposure opens, and would open it for ever. So the metering leaves layers out
  (**Ignored Layers**, the UI layer by default); UI in the world belongs on one of them. The sign in Playground is a sunlit pine
  board to it. A black fade over the view belongs there too, as the starter kit's does: metered, a second of black opened the exposure by 6 stops, and waking up was blinding.
- **What the eye adapts to** (`SkyLightMeter`). The eye adapts to the light around what it looks at, within about half a degree (Vangorp et al.
  2015). What is bright elsewhere reaches it as light scattered in the eye, which veils a dim room somewhat, but does not black it out because a
  window or a flame comes into view. One exposure for the whole picture has to be the room's. It is taken from a log average, in which:
  - the darkest 30 % of the view do not count. A plain average was ruled by a moonlit room's black pixels and pinned the exposure at
    its limit;
  - what is too dark to see hardly counts, so a dark room stays dark. Of a pixel of luminance L the share L / (L + D) is seen and pulls the result towards its own light; the rest pulls it, a
    twentieth as hard, towards D, the light that **Dark EV** is right for (0.003 nits in Playground). In full dark the exposure rests at Dark EV, and faint light opens it by one or two EV more, not
    without end. Counted in full, the dark opened it to its limit: in a shut cellar, where whatever lit up next was blinding, and in an unlit room beside a fire-lit one, which was
    over-exposed by 4 EV through the doorway. Black pixels were left out before, but what is black depends on the exposure, so the same view could end at two of them, by where one came from. What is lit
    sets the exposure once it fills about a tenth of a view that is otherwise black; a room with bounced light is not;
  - what is more than 3 stops brighter than the result counts as 3 stops brighter (**Bright Limit EV**), so a bright thing pulls by how much of the view it fills, not by how bright
    it is. A window of 6,000 nits that fills 2, 5, 10 and 20 % of the view darkens Playground's rooms by 0.1, 0.2, 0.5 and 1.1 stops. Gilchrist's area rule for
    perceived lightness, a guide only, as it is known from plain fields of two tones, gives 0.1, 0.2, 0.3 and 0.7. From about a third of the view on the window takes
    over: then one is looking out;
  - what is more than 5 stops darker than the result counts as 5 stops darker and a quarter of the rest. A doorway into an unlit room that fills 45 % of a sunlit view brightens it by
    2 stops, and hardly at all when it fills a third. With none of the rest counted, the exposure would jump where a window comes to fill about half of the view;
  - the middle of the view counts up to twice as much (a Gaussian of a quarter of the view's width). The whole width is metered: with only
    the middle square, a window at the side came in at once, and in most of Playground's rooms the exposure moved more while looking about.

  It changes gradually with the view, on purpose. The rule before let the brightest 2 % of the view lie at most 1.5 stops
  above the average, and counted nothing as more than 3 stops below the 90th percentile, both against the sign above. A window that
  grew from 1.9 to 2.3 % of the view darkened the room by 5 stops, and a fire lit in a dark room by up to 14.
- **Adaptation.** The target EV puts that light at middle grey (0.18), and in a scene darker than 100 nits (Full Adaptation Nits) darker than that by a power
  law (Adaptation), so that dim rooms look dim and night stays dark. It moves at 1.5 EV a second while brightening and 3 while darkening, faster
  the further it is, between EV -2.5 and 16. How much the dark-adapted eye makes up for darkness is Dark EV's to say, 0 by default: it is set as an exposure, not as a luminance, so that it means
  the same at any Adaptation. It is a matter of looks, not of how dark the eye can see: at EV -8, the first lower limit, the exposure multiplied moonlight 256 times, and a moonlit table looked sunlit;
  at 1 one sees nothing of a candle-lit cabin with one's back to the candle.
- **Highlights** (`SkyEyeResponse`, **Keep Highlights**). Exposed for the room, a window is 7 to 10 stops brighter than middle grey, and AgX shows
  everything from 6.5 up as white; the eye sees the landscape, as it adapts to it by itself. So light is compressed before the tonemapper: from a stop
  over middle grey up its contrast is reduced such that **Brightest Nits** (12,000: a sunlit wall, a bright sky) lands 4 stops over it, at 0.89 of the display's range. That makes
  the outside pale, so it gets some of its colour back, up to 1.4 times in a dim room: the sky is blue, not grey. It
  depends on the exposure and on how light it is outdoors, not on what is in view, so it cannot flicker, has no halos and is the same in both eyes.
  - By night it changes nothing: there a flame or a lamp dazzles the eye, and compressed as if a daylit window could come into view, a flame was flat and yellow. The exposure does not tell day
    from night, as a room by a fire is as light as a dim one by day. The scene's lights do: the brightest there is outdoors is taken for 4 times what a white surface shows by the ambient light
    from above, or 0.35 times what it shows by the sun, whichever is more, and no more than that is made room for. From noon to dusk 0.1 to 5 % of what is seen outdoors in Playground is brighter, by the hour
    and the place, and up to a fifth towards a low sun. The ambient light's average would do worse, as it holds the ground, lit by the sky drawn before. A scene without a directional light that is switched on
    is taken for one by day.
  - The curve follows the daylight at half a stop a second, so that no change of it shows, or at once from 6 stops on: after a night's sleep.
  - Nor does it change anything where daylight does not get in, as in a cellar with a candle by day: there daylight would lie over 13.5 stops above middle grey, and from 12.5 on it fades out. Playground's
    daylit rooms have it 8 to 11 stops above, at any hour. A cellar with a bright lantern is taken for one of them, and the lantern looks flat by day; so is a shut room with a candle at dusk and dawn, for about
    two minutes of Playground's 20, and its flame is a little flatter then.
  - It is in the hidden volume's Color Curves (Master, Lum vs Sat), which URP bakes into its colour table every frame anyway, tonemapper included: no pass and
    nothing more per pixel, on the Quest's on-tile post-processing too. That needs **HDR grading**: in LDR the curves come after the tonemapper, when highlights are gone.
  - The table ends 8.35 stops over middle grey and cuts each channel off by itself, which turned a bright sky green. So Post Exposure darkens the
    picture by 2 stops before the table and Color Filter brightens it by as much inside. A scene's own values of these two, and of the curves the component uses, have no effect.
    Its Contrast has: URP applies it between the two, where it would cut the dark parts of a room off to black, so while it is set the picture is not darkened, and a bright sky loses its colour.
  - The reach of the curve is 9.5 stops over middle grey, where its last texel lies: 12,000 nits from EV 6.6 up, 4,000 at EV 5. In the darkest rooms by day the sky outside is one pale tone,
    whatever Brightest Nits is.
  - With a table of 32 the picture is within one step of 255 of the exact curve in the room, and within five in the highlights.
  - A curve that gives the outside a contrast of its own, out of the gap between it and the room, was tried: what lies in the gap, a window's reveal or an open door, went flat grey.
  - The kit's flame limits its own exposed brightness to 8, all channels alike: exposed for the room it lights, it would be cut off to white channel by channel, and so would its bloom.
  - The glow round a window or a flame is left to the scene's bloom, which the on-tile post-processing does not have. Its **Clamp** is best at that same 8: a window is 40 to 60 times as bright as white in
    the room, and at 20 it fogged its own bars and the wall around it.
- **Rod vision.** Below about 0.04 nits the eye sees with its rods: no colour, a shift towards blue. The share of rods
  at a luminance L is 0.04 / (0.04 + L) (Krawczyk et al. 2005), per pixel: the component's hidden volume carries Color
  Curves whose Lum vs Sat curve takes that share of the colour away and whose red, green and blue curves then tint
  the grey that is left by the same share. The curves are written again whenever the EV moves by 0.05, or the daylight changes them. A moonlit room is grey-blue while the
  part the fire lights keeps its colour; by day nothing visible changes. With HDR grading the curves see light, and the picture is within two steps of 255 of the formula by day,
  and by firelight within about four in its darkest tones. With LDR grading they see display values, where x is a luminance of about x * 2^EV (the tonemapper's toe is close to linear), and
  the table's first cell spans everything darker than 50 of 255. URP looks Lum vs Sat up half a texel lower than the other curves, and the component writes it so: before, whatever
  was shown darker than 20 of 255 had no colour, at noon too, and brown wood came out green. Playground sets 0.02 nits, by eye: at 0.04 the logs of its cabin are grey by the fire, at 0.01 bricks are
  red by moonlight.
- **Following a sudden change.** When a black cellar's door opens onto daylight, the view is 6 stops over-exposed, and at the
  usual rate and metering interval it dazzles for half a second. Game code that knows the light is changing quickly (a door
  swinging, a lamp switched on) calls `Follow(seconds)`: for that long the view is metered every other frame and shown
  at most 2 stops brighter than its target, the rest adapting as ever. The extra metering renders cost only then. Two
  frames of dazzle remain, the light's compose and the readback's delay. Not automatic: detecting the change would
  take that metering all the time.
- **Not modelled.** Contrast in the highlights: seen from a dim room, what is outside a window keeps a good third of its contrast. More of it
  needs a local tonemapper, which reads the picture around each pixel, as the Quest's Tile-Only mode forbids. The veil that light scattered in the eye lays over a dim room beside
  a window, but for the scene's bloom. Paint: the meter sees luminance, not light, so a black
  painted thing that fills half of a daylit view brightens the rest by 0.6 stops (tested on Playground's views; 0.3 with the rule before). Metering the light without the paint would need
  a variant of every lit shader. Nor the loss of acuity at night. MSAA averages its samples before the tonemapper, so a window's bars against daylight have harder edges than others.
- Playground's exposures, in the Editor (2026-12-24): by day 13.8 outdoors and 5.7 to 7 in its rooms, by a fire 2.6 to 4.7, by a candle about 1.3, in the yard by moonlight 0.2, in the dark 0.

## Determinism

- `Seed` (an int) drives the noise, the star field, the made-up weather and the clouds' starting offset. The hash is PCG's
  output function in C# (`SkyRandom`) and HLSL (`DSkyHash`), the same on both; there is no use of `UnityEngine.Random`.
- Weather (`SkyWeatherGenerator`) is a function of the seed and the clock: the weather of a period is a hash of the seed and
  the period's number, chosen among presets by odds and varied, eased from one period to the next. So the same seed and time
  give the same weather however the time was reached.
- Cloud drift is the wind's distance in the clock's time, closed-form (not an integral of frame times), so setting the
  clock gives the same clouds.
- `DynamicSky.ClockSeconds`, `TimeOfDay`, `DayOfYear`, `Seed`, `Weather` are settable and `Evaluate()` brings the sky up to
  date at once, so a test sets them and renders; the Play mode `Update` only advances them by `Time.deltaTime`.
- The same state gives a byte-identical image, going back in time gives the same sky back, another seed gives other clouds
  (tests).
- Not the clock's alone is what takes its time in Play mode, in seconds: `DynamicSky`'s twinkle, which goes by the clock in Edit mode; the sun's and the moon's light, which a cloud takes away or gives back over about two
  (Lights); and the ambient light, which goes from one drawing to the next, within one after the clock is set (Ambient light). In Edit mode all of it is the clock's at once.

## Measured

CPU, in the Editor, dev PC: generating a seed's noise 25 ms (once; 67 ms while every texel hashed its noise's cells for itself); `Evaluate` with nothing changed 0.05 ms; with the sun
moving 0.0075 degrees of hour angle a step 0.055 ms, with 7 sun-table redraws in 200 steps (the redraw step is 0.1 degree of elevation); submitting all the tables
after an air change 0.1 ms (their GPU time is not measured); a synchronous ambient update (two probe renders and
readbacks) 9 ms. The tables fill 424 KB of the 1 MB atlas and the air map 128 KB more; the probe 16 KB, the noise 340 KB with
mips.

### Performance

See the [performance log](performance.md).

## Known limits and next steps

- [Performance measurements](performance.md) cover rendering cost and quality choices.
- **Without URP's Use Exposure the sky is not usable**: it and its lights are in nits. With the camera's HDR off it works,
  since the shader applies the exposure itself, but what is over 1 clips before the tonemapper: the glow round a low sun
  turns yellow-grey. HDR display output is not tested.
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
