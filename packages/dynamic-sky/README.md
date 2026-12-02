# Dynamic Sky

A dynamic sky for URP: a physically based atmosphere cached in an atlas of look-up tables, two layers of moving
clouds, a sun, a moon with phases and moonlight, and stars, all a function of a clock, a place and a seed. It drives the sun
and moon lights and the ambient light, in nits. Fragment shaders only, so it runs on WebGL and Quest. See
[its design document](../../Docs/dynamic-sky/design.md).

## Use

1. Add the **Dynamic Sky** component (`Rendering/Dynamic Sky`) to a GameObject. It makes the skybox, a Sun and a Moon light
   as children, and sets the ambient light from the sky.
2. Set **Time Of Day**, **Day Of Year**, **Latitude** and the **Weather**; **Day Length Minutes** above 0 runs the day.
3. For a physically scaled scene, turn on **Use Exposure** in the URP global settings and add auto exposure and a tonemapper
   (the Traced Surface GI package's `TracedGiAutoExposure` with AgX): a day is 100,000 lux and a night 0.25.

The **Seed** drives the cloud shapes, the stars and the made-up weather (**Weather Mode** Procedural). The same seed and the same
`ClockSeconds`, `TimeOfDay` and `DayOfYear` give the same sky; `Evaluate()` applies changes at once.

One sky per scene: it sets global shader values.

## What changes cost

Nothing moves, nothing is drawn. The sun's table is drawn again when the sun has moved 0.1 degree, the air's tables
when the haze or the air settings change, the ambient probe when the sky changes and at most every 0.25 s.
