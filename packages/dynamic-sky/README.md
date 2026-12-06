# Dynamic Sky

A dynamic sky for URP: a physically based atmosphere cached in an atlas of look-up tables, two layers of moving
clouds, a sun, a moon with phases and moonlight, and stars, all a function of a clock, a place and a seed. It drives the sun
and moon lights, the ambient light and the reflections, in nits. Fragment shaders only, so it runs on WebGL and Quest. See
[its design document](../../Docs/dynamic-sky/design.md).

## Use

1. Add the **Dynamic Sky** component (`Rendering/Dynamic Sky`) to a GameObject. It makes the skybox, a Sun and a Moon light
   as children, and sets the ambient light from the sky.
2. Set **Time Of Day**, **Day Of Year**, **Latitude** and the **Weather**. **Day Length Minutes** sets the cycle duration at **Clock Speed** 1. Set **Clock Speed** to 2 for a day half as long and twice the cloud and weather speed. Set **Day Length Minutes** to 0 to hold the time of day while clouds and weather keep moving.
3. For a physically scaled scene, turn on **Use Exposure** in the URP global settings and add auto exposure and a tonemapper
   (the Traced Surface GI package's `TracedGiAutoExposure` with AgX): a day is 100,000 lux and a night 0.25.

The **Seed** drives the cloud shapes, the stars and the made-up weather (**Weather Mode** Procedural). The same seed and the same
`ClockSeconds`, `TimeOfDay` and `DayOfYear` give the same sky; `Evaluate()` applies changes at once.

One sky per scene: it sets global shader values.

## Cloud layers

**Cloud Layers** picks both layers (the default), only the low cumulus or only the high cirrus. One layer is somewhat
cheaper than two; weather with no cloud coverage at all is much cheaper still.

## Reflections and the sky cache

**Drive Reflections** (on) sets the environment reflections from the sky: a small cubemap drawn and blurred a step a
frame while the sky changes. A scene with a custom reflection cubemap of its own keeps it.

**Use Sky Cache** (off) shows the air and the clouds from a cache drawn a tile a frame, which makes the skybox several
times cheaper per pixel by day, for 32 MB (at 1024) and softer clouds, stepped near the horizon. The stars, the sun and
moon discs and the ground stay live.

## HDR and exposure

The sky is in nits: URP's **Use Exposure** has to be on. The camera's HDR may be off, but highlights then clip before the
tonemapper.

## Sample

Import **Sky** from the package's samples: the sky over a flat ground through a day of four minutes, exposed by a small
script (`SkyExposure`). `SkyBench` in the same scene measures what the sky costs on a device, a headset included
(`scripts/quest-sky-bench.ps1` in this repository).

## What changes cost

Nothing moves, nothing is drawn. The sun's table is drawn again when the sun has moved 0.1 degree, the air's tables
when the haze or the air settings change, the small map of the air the sky is drawn from when the sun or moon has moved
0.1 degree, the ambient probe when the sky changes and at most every 0.25 s.
