# Dynamic Sky

A dynamic sky for URP: a physically based atmosphere cached in an atlas of look-up tables, two layers of moving
clouds, a sun, a moon with phases and moonlight, and stars, all a function of a clock, a place and a seed. It drives the sun
and moon lights, the ambient light and the reflections, in nits. Fragment shaders only, so it runs on WebGL and Quest. See
[its design document](../../Docs/dynamic-sky/design.md).

## Use

1. Import the **Sky** sample in Package Manager and drag **Dynamic Sky** from the sample's **Prefabs** folder into the scene.
   The prefab includes the Dynamic Sky component
   and its Sun and Moon lights. To set up an existing GameObject, add the **Dynamic Sky** component (`Rendering/Dynamic Sky`).
2. Set **Time Of Day**, **Day Of Year**, **Latitude** and the **Weather**. **Day Length Minutes** sets the cycle duration at **Clock Speed** 1. Set **Clock Speed** to 2 for a day half as long and twice the cloud and weather speed. Set **Day Length Minutes** to 0 to hold the time of day while clouds and weather keep moving.
3. For a physically scaled scene, turn on **Use Exposure** in the URP global settings and add auto exposure and a tonemapper
   (**Rendering > Auto Exposure**, with AgX; see HDR and exposure): a day is 100,000 lux and a night 0.25.

The **Seed** drives the cloud shapes, the stars and the made-up weather (**Weather Mode** Procedural). The same seed and the same
`ClockSeconds`, `TimeOfDay` and `DayOfYear` give the same sky; `Evaluate()` applies changes at once.

One sky per scene: it sets global shader values.

## Cloud layers

**Cloud Layers** picks both layers (the default), only the low cumulus or only the high cirrus. One layer is somewhat
cheaper than two; weather with no cloud coverage at all is much cheaper still.

## Reflections

**Drive Reflections** (on) sets the environment reflections from the sky: a small cubemap drawn and blurred a step a
frame while the sky changes. A scene with a custom reflection cubemap of its own keeps it.

## HDR and exposure

The sky is in nits: URP's **Use Exposure** has to be on. The camera's HDR may be off, but highlights then clip before the
tonemapper.

**Rendering > Auto Exposure** (`SkyAutoExposure`) meters the main camera's view, favouring its middle, and sets URP's exposure, adapting like
an eye between its EV limits, with dark scenes kept a little dark. Below about 0.04 nits it fades colour to the bluish grey of rod vision (**Rod
Vision**, through the volume's Color Curves). Add a volume with **Tonemapping** set to **AgX**, HDR in the URP asset and post-processing on the
camera: without a tonemapper a window ten stops brighter than the room clips to white. It works without the sky too, for lights in nits: a light's
intensity is its illuminance in lux divided by pi, the sun about 31,800 and the full moon about 0.08. Call `Follow(seconds)` while something changes
the light quickly, such as a door opening onto daylight.

## Sample

Import **Sky** from the package's samples: the sky over a flat ground through a day of four minutes, exposed by a small
script (`SkyExposure`). `SkyBench` in the same scene measures what the sky costs on a device, a headset included
(`scripts/quest-sky-bench.ps1` in this repository).

## What changes cost

Nothing moves, nothing is drawn. The sun's table is drawn again when the sun has moved 0.1 degree, the air's tables
when the haze or the air settings change, the small map of the air the sky is drawn from when the sun or moon has moved
0.1 degree, the ambient probe when the sky changes and at most every 0.25 s.
