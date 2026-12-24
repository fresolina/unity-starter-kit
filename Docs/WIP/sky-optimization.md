# Additional Dynamic Sky experiments

Start with the [rendering baseline](rendering-performance.md#r0-establish-a-comparable-baseline).
[R5](rendering-performance.md#r5-dynamic-sky) owns cloud lighting, reflection scheduling, state capture,
ambient updates and directional caching. This file covers distinct follow-ups. Consult the
[design](../dynamic-sky/design.md) and [previous trials](../dynamic-sky/performance.md) before choosing a variant.

## S0 What follows the sun in ticks, or not at all

- [ ] The sun's and the moon's lights turn by a sixth of a degree at a time, so the edges of their shadows move in ticks: about twice a second in the 20 minute day, by 8 mm on a surface 3 m from what
  casts them (`DynamicSky.LightTurn`; until 2026-12-24 by accident, as `Quaternion.Angle` gives 0 for less). Turned in every frame instead, the edges crawl: outdoors at 15:00, in 8 seconds of the 20 minute day, the pixels an edge passed
  went to and fro by 7.5 stops beyond what they changed, about 5 % a frame, against 0.5 in ticks; in a day of 5 minutes 2.1 against 0.6. To try: a shadow map whose pixels stay where they are while the light turns, or ticks as
  small as one of its pixels.
- [ ] By day the ambient light's bright side does not follow the sun: above 30 degrees nothing draws it anew, so in Playground there is one drawing between 6:43 and 17:59, in which the sun goes round by some 200 degrees
  (worked out from `SkyAmbientSteps`, 2026-12-24; the same before). To try: count the sun's direction as steps too, 20 degrees each, which makes about ten more drawings a day.

## S0b What auto exposure still takes for light

Noted on 2026-12-23, while it was made to adapt to the room; found by reading the code, not seen in play.

- [ ] **VR panels that are not interactive** (`VrPanelSurface`) are on their owner's layer, not on UI, and drawn unexposed when no compositor layer is used.
- [ ] **Another panel on the UI layer blocks the VR menu** (not an exposure fault, but the UI layer is where the meter wants world UI): while a `VrPanelSurface` holds the controllers' rays they see that layer
  only, and a UI Document in front of the menu, within about 1.6 m, catches them with the trigger collider that Unity gives it. Playground's sign has none (Collider Update Mode Keep). To try: the rays ignore UI
  Documents' triggers while the surface holds them.
- [ ] **A camera that clears to a colour** is metered as if the colour were light, but URP does not expose it, so it reads brighter the more the exposure closes. Playground's cameras clear to the sky. To try: the
  metering camera clears to black instead.

## S1 Seed-change stalls

- [ ] Measure a cache miss in Runtime/SkyNoise.cs from SkyNoise.Get through Generate and first texture upload. Separate CPU work, main-thread waiting and upload. Compare changing seed with repeated requests for the same seed. The rows already use Parallel.For where supported.
- [ ] If the synchronous wait is significant, prepare the CPU data asynchronously on supported platforms. Keep Unity texture operations on the main thread. Retain the current sky until the complete replacement is ready and discard superseded results. Preserve synchronous behavior on unsupported platforms.
- [ ] Switch A → B → A before B finishes, then disable and re-enable the sky. Compare final texture data with synchronous generation. Require no blank frame, stale result or retained temporary buffer. Report worst frame and total latency.

## S2 Optional quality tradeoffs

- [ ] Only if R5 leaves a measured bottleneck, isolate clear-air shading from the cloud pass. Compare a finer dome against the current lookup at the horizon, sunrise and noon. Reject banding or loss of glow. Do not repeat the rejected full-sky half-precision or coarse skybox vertex trials.
- [ ] In the demo compare foveation and render scale independently against the same fixed sky quality. Check headset support, stereo edges, text and total GPU time. Keep these whole-frame results separate from shader costs.
- [ ] If cloud shape sampling remains expensive, test a single shape fetch within Super Cheap. Keep the existing lighting taps fixed. Compare cloud distribution, motion and distant shimmer. Reject any visible regression outside the agreed quality target.
- [ ] Use scripts/SkyCost.cs on desktop and scripts/quest-sky-bench.ps1 on Quest. Repeat applicable shader changes on WebGPU. Record matched views, settings, per-pass costs and decisions in the sky log. Update the design for adopted behavior and remove this file and incoming links.
