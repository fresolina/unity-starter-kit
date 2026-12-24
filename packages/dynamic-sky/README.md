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
3. For a physically scaled scene, turn on **Use Exposure** in the URP global settings, set **Grading Mode** in the URP asset to High Dynamic
   Range, and add auto exposure and a tonemapper (**Rendering > Auto Exposure**, with AgX; see HDR and exposure): a day is 100,000 lux and a night 0.25.

The **Seed** drives the cloud shapes, the stars and the made-up weather (**Weather Mode** Procedural). The same seed and the same
`ClockSeconds`, `TimeOfDay` and `DayOfYear` give the same sky; `Evaluate()` applies changes at once. In Play mode only the light on the scene takes a second or two to follow, after the clock is set or when a
cloud passes the sun.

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

**Rendering > Auto Exposure** (`SkyAutoExposure`) meters the main camera's view and sets URP's exposure, adapting like
an eye between its EV limits, with dark scenes kept a little dark. Add a volume with **Tonemapping** set to **AgX**, HDR in the URP asset and post-processing on the
camera. It works without the sky too, for lights in nits: a light's
intensity is its illuminance in lux divided by pi, the sun about 31,800 and the full moon about 0.08. A lamp's is its candelas divided by pi and by the luminance of its
linear colour: about 0.7 for a candle, 32 for a fire in a fireplace. Call `Follow(seconds)` while something changes
the light quickly, such as a door opening onto daylight.

- **It adapts to the room, not to its window.** A window, a flame or a lamp seen from a dim room counts as at most **Bright Limit EV** brighter than the
  rest, so it darkens the room by how much of the view it fills. One that fills the view is adapted to.
- **A dark room stays dark.** With nothing to see the exposure rests at **Dark EV**, and light that is hardly seen there opens it only a little further. Lower it to let the eye get used to deeper
  darkness.
- **Keep Highlights** shows daylight that is far brighter than the scene all the same: the sky and the landscape outside a dim room's window. By night, and by a candle in a cellar, it changes nothing: a
  flame or a lamp dazzles. It needs **Grading Mode** in every URP asset in use set to **High Dynamic Range**; without it what is outside is white, and a warning says so. It uses the volume's Color Curves
  (Master, Lum vs Sat) and Color Adjustments (Post Exposure, Color Filter), so a scene's own values of these have no effect.
- **Day and night** are told by the scene's sun (**Sun Source** in Lighting > Environment, or else its brightest directional light) and its ambient light, in nits, as Dynamic Sky sets them. Without a directional
  light that is switched on it is always day, so set Sun Source if your game switches its sun off by night. In a level that daylight never reaches, switch Keep Highlights off, or its lamps look flat while the
  sun is up.
- **Bloom**: set its **Clamp** to about 8. A window is 40 to 60 times as bright as white in the room, and with more it fogs the wall around it.
- **A flame or a lamp of your own** in nits: limit its exposed light to about 8 in the shader, all channels alike, or it is white all through in a dark room, however orange.
- **UI in the world, and a fade over the view,** go on the UI layer, or another of **Ignored Layers**. They are drawn as bright at any exposure, so the meter would take a dark sign
  for a dark place and open the exposure in front of it, and a black screen for the night.
- **Rod Vision** fades colour to a bluish grey below about 0.04 nits (**Rod Luminance**), through the volume's Color Curves (Lum vs Sat, Red, Green, Blue). Lower it for a warmer look by candle and
  fire, and where they are dimmer than real ones, or the room they light turns grey.

## Sample

Import **Sky** from the package's samples: the sky over a flat ground through a day of four minutes, exposed by a small
script (`SkyExposure`). `SkyBench` in the same scene measures what the sky costs on a device, a headset included
(`scripts/quest-sky-bench.ps1` in this repository).

## What changes cost

Nothing moves, nothing is drawn. The sun's table is drawn again when the sun has moved 0.1 degree, the air's tables
when the haze or the air settings change, the small map of the air the sky is drawn from when the sun or moon has moved
0.1 degree, the ambient probe when the sky's light has changed by a third of a stop or so: about 80 times a day, most of them in its twilights, and at most every 0.25 s.
