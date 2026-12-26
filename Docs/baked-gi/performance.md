# Baked GI: performance log

Until 2026-12-19 the scene now called Playground was Playground 2, which the entries call it; their Playground is an older scene that is gone.

Entries by date, oldest first. The dev laptop's GPU timings drift up to 2x within a session; compare versions interleaved.

## 2026-12-09, the Rooms sample (60 receivers, 7 rooms, 2 switches, 3 baked lights), first working version

| Step           | Result                                                                                     |
| -------------- | ------------------------------------------------------------------------------------------ |
| Build Geometry | 26 s (rooms 7.3 s, buried sample points 6.3 s, refined pixels 7.2 s); 7.8 MB, Editor only  |
| Bake           | 16.6 s, 1087 M rays at 16,384 per texel, 4 door states; 8 layers in 9 images of 512 x 1244 |
| Bake asset     | 23.6 MB (a player holds this and nothing of the built geometry)                            |

## 2026-12-09, compose pass

`scripts/ComposeCost.cs` (`unity command "script run" --file ... --entry ComposeCost.Run --args "[200]"`), the open Rooms scene in the Editor on the dev laptop (Direct3D12): 200 back to back dispatches, then a readback to wait for the GPU.

| Step                         | Result                                    |
| ---------------------------- | ----------------------------------------- |
| Compose, 512 x 1244, 8 terms | 0.55 to 0.64 ms per dispatch (three runs) |

It runs only when a light, the sky or a door changes, so a still scene pays nothing. A lit frame is not measured.

## 2026-12-10, 13:10 to 13:37, Quest 3: Playground 2 (Baked GI) against Playground (Traced Surface GI)

Development build, Vulkan, "Mobile" quality, 1680 x 1760 per eye, 72 Hz, the headset's own GPU time (13.9 ms a frame
available). `scripts/quest-playground-bench.ps1 -Runs 2`: the scenes in turn, a fixed view from the spawn point.

| Case                                              | Playground       | Playground 2     |
| ------------------------------------------------- | ---------------- | ---------------- |
| Cached surface textures (the default), spawn view | 9.16 ms, 72 FPS  | 11.15 ms, 72 FPS |
| Cached surface textures, sky view                 | 8.69 ms, 72 FPS  | 10.98 ms, 72 FPS |
| Per pixel surfaces, spawn view                    | 16.09 ms, 55 FPS | 11.13 ms, 72 FPS |
| Per pixel surfaces, sky view                      | 14.78 ms, 62 FPS | 10.98 ms, 72 FPS |
| App memory (PSS), two runs                        | 876 and 883 MB   | 1121 and 1101 MB |
| of which graphics                                 | 275 MB           | 368 MB           |

Playground 2's surfaces read Baked GI, and such surfaces never change to cached textures (`ProceduralSurface`), so it is per
pixel in both rows: the setting does nothing there, and its textures stay at 1.3 MiB against Playground's 25.3 MiB.
Shadow cascades (one against four) and render scale (100 to 85 %) held 72 FPS in both scenes.

In the smoke tour (`scripts/quest-smoke.ps1`, each scene's own start view) the GPU times were: Playground 2 8.5 ms,
Playground 8.2 ms, the Rooms sample with Baked GI 8.9 ms and with Traced Surface GI 11.1 ms, all at 72 FPS. The compose
pass was not measured by itself on the headset.

## 2026-12-10, 15:38 to 15:55, Quest 3: Playground 2 with cached surface textures

Surfaces with Baked GI now change over to cached textures. Same build settings and bench as above, the builds before and
after installed in turn, two rounds of each.

| Case                                              | Before             | After              |
| ------------------------------------------------- | ------------------ | ------------------ |
| Cached surface textures (the default), spawn view | 11.17 and 11.14 ms | 9.12 and 9.15 ms   |
| Cached surface textures, sky view                 | 10.96 and 10.96 ms | 8.75 and 8.75 ms   |
| Per pixel surfaces, spawn view                    | 11.14 and 11.12 ms | 11.21 and 11.21 ms |
| Surface textures                                  | 1.3 MiB            | 25.3 MiB           |
| App memory (PSS), 40 s after the start            | 1132 and 1158 MB   | 1214 and 1222 MB   |
| of which graphics, and native heap                | 369 and 47 MB      | 400 and 75 MB      |

All cases held 72 FPS. Playground, in the same session with the new build, took 9.19 ms (spawn) and 9.05 ms (sky) with
cached textures. Its cached surfaces do not read surface light, so the two scenes are not lit alike there. Why the native
heap grows by about as much as the graphics memory was not looked into.

## 2026-12-10 16:24 to 16:30, how costs grow with the number of rooms

`scripts/HouseCost.cs`: a generated house of 4 x 4 m rooms on one floor, in one volume, with 8 baked lights (the sun and 7
lamps), 2 door switches and 4,096 rays per texel at every size. Editor on the dev laptop (Direct3D12). Build and bake
once per size; the frame timings are the range of three passes over all four sizes.

| Rooms                              | 8                 | 16                | 32                | 64                |
| ---------------------------------- | ----------------- | ----------------- | ----------------- | ----------------- |
| Rooms that got a room of their own | 8                 | 16                | 31                | 31                |
| Build Geometry                     | 20 s              | 33 s              | 62 s              | 130 s             |
| Bake                               | 7 s               | 13 s              | 27 s              | 52 s              |
| Light texture                      | 512 x 160         | 512 x 280         | 1024 x 264        | 1024 x 476        |
| Layer images                       | 36                | 27                | 26                | 26                |
| Bake asset                         | 11.8 MB           | 15.6 MB           | 28.5 MB           | 51.4 MB           |
| GPU memory (computed from sizes)   | 13 MB             | 18 MB             | 32 MB             | 58 MB             |
| `Update`, nothing changing (CPU)   | 0.020 to 0.030 ms | 0.020 to 0.031 ms | 0.052 to 0.065 ms | 0.063 to 0.072 ms |
| A door moving, CPU and GPU         | 0.22 to 0.24 ms   | 0.32 to 0.34 ms   | 0.57 to 0.60 ms   | 1.06 to 1.19 ms   |

- Build, bake, memory and the compose of a change grow about in line with the house. A still frame does little work at
  any size. The average includes the search for moving objects every 30th frame; its own spike is not measured.
- From 32 rooms, only 31 get a room: the moving objects in the others find none, and would be lit as outdoors.
- Fewer images in the larger houses is not a saving: the sky follows the two doors at 8 rooms and none from 16 rooms
  (the bake's log). A door counts for a layer only when it changes it by 3 % of the layer's light over the whole volume,
  which is the likely cause. The doors' effect on the sky was not compared pixel by pixel.
- Not measured: rendering a frame, Quest, and more than 8 lights or 4 doors.

## 2026-12-10, the same houses with realistic surface colours

The houses above had white surfaces, which give back all the light. Painted (walls about 70 %, floor and furniture darker)
and built and baked again, one run each:

| Rooms | 8 | 16 | 32 | 64 |
| --- | --- | --- | --- | --- |
| Layer images | 21 | 21 | 21 | 21 |
| Bake asset | 7.1 MB | 12.4 MB | 23.3 MB | 42.1 MB |
| GPU memory (computed from sizes) | 8 MB | 14 MB | 27 MB | 48 MB |
| A door moving, CPU and GPU | 0.18 ms | 0.29 ms | 0.55 ms | 1.11 ms |

- Growth with the number of rooms is as before.
- The sky now follows no door at any size, 8 rooms included. So the entry above, where it stopped between 8 and 16 rooms,
  shows only that the share of a door falls near the 3 % line: with these colours its effect on the sky is below the line
  in the smallest house already. A share taken over the whole volume still shrinks as the building grows.

## 2026-12-10 23:23, light stored per room

The painted houses on Unity 6000.7.0f1, before (1e93804) and after per-room storage, built, baked and measured in one
session, one run each. Both with the sun and seven lamps (the most the old version holds) and two doors:

| Rooms | 8 | 16 | 32 | 64 |
| --- | --- | --- | --- | --- |
| Rooms with no room of their own, before | 0 | 0 | 1 | 33 |
| Rooms with no room of their own, after | 0 | 0 | 0 | 0 |
| Bake asset, before (MB) | 7.1 | 12.4 | 23.3 | 42.1 |
| Bake asset, after (MB) | 7.9 | 11.5 | 18.5 | 32.4 |
| GPU memory (computed from sizes), before (MB) | 8 | 14 | 27 | 48 |
| GPU memory (computed from sizes), after (MB) | 9 | 14 | 22 | 39 |
| A door moving, CPU and GPU, before (ms) | 0.18 | 0.29 | 0.61 | 0.91 |
| A door moving, CPU and GPU, after (ms) | 0.29 | 0.43 | 0.57 | 0.89 |
| A door moving, CPU alone, before (ms) | 0.02 | 0.05 | 0.06 | 0.08 |
| A door moving, CPU alone, after (ms) | 0.07 | 0.14 | 0.12 | 0.14 |
| Nothing changing, CPU, before (ms) | 0.012 | 0.030 | 0.076 | 0.052 |
| Nothing changing, CPU, after (ms) | 0.007 | 0.016 | 0.014 | 0.012 |
| Bake time, before (s) | 6 | 12 | 24 | 51 |
| Bake time, after (s) | 7 | 12 | 24 | 46 |

After, with every lamp on (one a room and the sun), which the old version cannot bake:

| Rooms | 8 | 16 | 32 | 64 |
| --- | --- | --- | --- | --- |
| Baked lights | 9 | 17 | 33 | 65 |
| Bake asset (MB) | 7.9 | 14.2 | 27.0 | 51.7 |
| GPU memory (computed from sizes, MB) | 9 | 16 | 31 | 59 |
| A door moving, CPU and GPU (ms) | 0.26 | 0.49 | 0.84 | 1.59 |
| A lamp changing, CPU and GPU (ms) | 0.25 | 0.36 | 0.59 | 0.87 |
| Bake time (s) | 6 | 16 | 59 | 221 |

- A door moving is dearer than before in the small houses (about 0.1 to 0.15 ms), where it reaches most of the house:
  the CPU now goes through the parts and sums the probes, and a block has a term per source and variant that lights it.
  By 32 rooms it costs the same or less.
- Eight times the lamps in the 64-room house take 1.2 times the memory the old version took for seven.
- Not measured: the frame's rendering, a Quest, and houses where more than two doorways have a switch. A lamp changing
  was not measured before; the old version composed the whole texture for it.

## 2026-12-11 00:15, shadow masks

Houses 16 and 64 with every lamp (point lamps, range 6 m), the Desktop quality level at 1920 x 1080, one camera, the four
setups taken in turn in one session; the middle of seven rounds of 40 frames. A frame is CPU and GPU together, in the
Editor on the development laptop.

| Frame (ms) | House 16 | House 64 |
| --- | --- | --- |
| No shadows at all (light goes through walls) | 5.8 | 7.5 |
| Shadow masks, no shadow maps | 6.3 | 7.9 |
| Unity's lamp shadow maps, no masks | 11.8 | 21.5 |
| Both | 12.4 | 22.0 |

What the masks take, with the houses built and baked again on the same day (bake times of different sessions are not
comparable to the entry above):

| Rooms | 8 | 16 | 32 | 64 |
| --- | --- | --- | --- | --- |
| Blocks with a tile | 326 | 495 | 916 | 1750 |
| Tiles stored, with the doors' variants | 466 | 637 | 1054 | 1882 |
| Bake asset, without masks / with (MB) | 7.9 / 10.0 | 14.2 / 16.8 | 27.0 / 31.4 | 51.7 / 57.9 |
| Mask GPU memory (computed from sizes, MB) | 4 | 5 | 9 | 17 |

- About half of the GPU memory is the stored tiles, kept for the doors to compose from; a tile that follows no door is
  not composed again, so it could be dropped from that buffer.
- House 64 has 15 blocks that more than four lamps reach; the bake reports them.
- Not measured: a Quest, the compose of mask tiles when a door moves apart from the light's, and Mobile quality.

## 2026-12-11, shadow masks for the sun

The same houses, whose sun is Mixed, built and baked again with the sun's mask added; the setups of a frame as in the entry
above, taken in turn in one session. "No shadow maps" now covers the sun as well as the lamps.

| Frame (ms) | House 16 | House 64 |
| --- | --- | --- |
| No shadows at all | 4.5 | 5.5 |
| Masks for lamps and sun, no shadow maps | 5.1 | 6.5 |
| Masks, and the sun's shadow maps | 6.4 | 8.1 |
| Unity's shadow maps for lamps and sun, no masks | 11.4 | 19.8 |

| Rooms | 8 | 16 | 32 | 64 |
| --- | --- | --- | --- | --- |
| Tiles stored, lamps alone (entry above) | 466 | 637 | 1054 | 1882 |
| Tiles stored, lamps and sun | 573 | 821 | 1225 | 2286 |
| All mask data in the bake asset (MB) | 2.5 | 3.6 | 5.4 | 10.1 |

- A mask texel's rays now start spread over its square; without that the sun's patch on a floor had a stair-stepped edge.
  It is softer than the shadow map's.
- Not measured: a Quest, Mobile quality, and the bake time of the sun's rays by themselves.

## 2026-12-11, Mixed suns in Playground 2 and the Rooms sample

Each scene baked twice, as copies: with its suns Realtime, as they were, and with them Mixed. The Desktop quality level at
1920 x 1080, one camera, the setups taken in turn; the middle of seven rounds of 40 frames, CPU and GPU together, in the
Editor on the development laptop. Playground 2 has a sun and a moon, the sample a sun.

| Frame (ms), middle (lowest to highest) | Playground 2 | Rooms |
| --- | --- | --- |
| Suns Realtime, the scene's shadow maps | 5.4 (5.2 to 5.9) | 7.0 (6.5 to 7.6) |
| Suns Mixed, the same shadow maps | 5.6 (5.5 to 6.0) | 6.6 (6.1 to 6.8) |
| Suns Mixed, no shadow maps for the sun | 5.3 (4.5 to 5.5) | 5.6 (5.3 to 5.9) |
| Suns Mixed, no shadow maps at all | 4.9 (4.8 to 5.3) | 3.3 (3.2 to 3.6) |

| Bake asset (MB) | Playground 2 | Rooms |
| --- | --- | --- |
| Suns Realtime | 21.1 | 9.9 |
| Suns Mixed | 29.6 | 11.4 |

- Making a sun Mixed costs no frame time that these runs can tell; turning its shadow maps off is what saves it.
- Correction: the black outdoor shadows seen with the suns Realtime came from rendering without the sky's ambient light
  being set. With it, shaded ground gets about a sixth of the sunlit ground's light.

## 2026-12-11, static sun shadows in Playground 2 and the Rooms sample

The entry above measured again, now that a turned sun keeps its mask. Playground 2 as committed has no shadow maps for its
sun and moon. This session ran about 1 ms slower than the one above, so compare within it.

| Frame (ms), middle (lowest to highest) | Playground 2 | Rooms |
| --- | --- | --- |
| Suns Realtime, the scene's shadow maps | 6.2 (6.0 to 6.7) | 8.4 (8.1 to 9.2) |
| Suns Mixed, the same shadow maps | 6.6 (6.1 to 6.8) | 8.4 (8.1 to 8.6) |
| Suns Mixed, no shadow maps for the sun | 5.5 (5.3 to 5.8) | 7.2 (7.1 to 7.8) |
| Suns Mixed, no shadow maps at all | 5.8 (5.4 to 6.5) | 4.4 (4.1 to 5.1) |

Playground 2 with its clock running (a 20 minute day at 60 frames a second), each frame advancing the sky and updating the
volume; the middle of seven rounds of 120 frames:

| Frame (ms) | Clock held | Clock running |
| --- | --- | --- |
| Suns Realtime, with shadow maps | 5.9 (5.8 to 6.2) | 6.6 (6.5 to 6.7) |
| Suns Mixed, static shadows | 5.4 (5.2 to 5.8) | 6.8 (6.6 to 7.3) |

- With the clock running, a Mixed sun's changing brightness makes the volume compose its bounce light again, which costs
  about what its shadow maps did.

## 2026-12-11, shadow maps of moving objects only

Desktop quality at 1920 x 1080, Light Layers on, one camera, the setups taken in turn; the middle of seven rounds of 40
frames, CPU and GPU together, in the Editor on the development laptop. In the houses every light casts soft shadows where
it casts any, and the only things not in the bake are one ball per room.

| Frame (ms) | House 16 (17 lights) | House 64 (65 lights) |
| --- | --- | --- |
| No shadow maps | 5.6 | 6.4 |
| Moving objects only | 12.2 | 16.1 |
| Everything | 15.3 | 23.6 |

In a second session (its "moving objects only" was 12.6 and 16.3 ms):

| Frame (ms), moving objects only | House 16 | House 64 |
| --- | --- | --- |
| Hard shadows | 9.1 | 13.0 |
| Soft shadows for the sun, none for the lamps | 7.2 | 7.9 |

Playground 2 at 16:00, whose sun and a few lamps cast: 5.2 ms without shadow maps, 5.5 with moving objects only, 5.8 with
everything; the ranges overlap.

- Leaving the baked geometry out saves its draw calls, not the shadow lookups each shadowed light costs per pixel.
- Not measured: Light Layers on against off, a Quest, and Mobile quality.

## 2026-12-11, Playground 2, every setup in one run

Desktop quality at 1920 x 1080, one camera, the setups taken in turn; the middle of seven rounds of 120 frames, CPU and GPU
together, in the Editor on the development laptop. Held: the clock at 13:00. Running: a 20 minute day at 60 frames a second.
The original is the scene with its sun and moon Realtime, baked as a copy.

| Frame (ms), middle (lowest to highest) | Clock held | Clock running |
| --- | --- | --- |
| Original, Light Layers off | 5.6 (5.5 to 6.0) | 6.6 (6.3 to 7.2) |
| Original, Light Layers on | 5.7 (5.6 to 6.1) | 6.4 (6.1 to 7.0) |
| Mixed, sun and moon without shadow maps | 5.4 (5.0 to 5.6) | 6.6 (6.3 to 7.1) |
| Mixed, shadow maps of moving objects only (as committed) | 5.5 (5.4 to 5.6) | 6.8 (6.7 to 7.8) |
| Mixed, shadow maps of everything | 5.8 (5.7 to 7.0) | 7.0 (6.9 to 7.8) |

- The setups differ by about as much as one setup does between rounds. Light Layers costs nothing these runs can tell.

## 2026-12-11, Playground 2's costliest views

A sweep of 604 views through the volume at 13:00 (12 frames each, so only good for picking candidates), then six of them
before (the sun and moon Realtime, Light Layers off) and after (as committed), each with and without shadow maps, in turn;
the middle of seven rounds of 60 frames. A view is the camera's position and yaw, pitched 10 degrees down (40 from above).

| Frame (ms) | Before, no maps | Before | After, no maps | After |
| --- | --- | --- | --- | --- |
| (-2.5, 1.6, 4.5) 120, indoors, the costliest frame | 6.2 | 6.6 | 6.6 | 7.3 |
| (3.5, 1.6, 4.5) 180 | 5.4 | 6.2 | 6.0 | 6.2 |
| (3.5, 1.6, 7.5) 240, along the house's wall | 4.7 | 5.4 | 5.0 | 5.8 |
| (-11.3, 12, 9.3) 135, from above | 4.7 | 5.1 | 4.8 | 5.0 |
| (3.5, 1.6, -16.5) 300 | 4.3 | 4.7 | 4.6 | 4.6 |
| (9.5, 1.6, -4.5) 180 | 4.0 | 4.3 | 4.2 | 4.5 |

- The shadow maps add 0.8 ms at most, before and after.
- Without them, every view is 0.1 to 0.6 ms slower after than before: the new setup has a small fixed cost here, which these
  runs do not split into its parts.
- Correction: that fixed cost was a measuring error, see the last entry.

## 2026-12-11, the sun's shadow mask dropped

Playground 2 as committed (sun and moon Mixed for bounce light, their shadow maps drawing everything, lamps' maps moving
objects only) against the original (Realtime sun, Light Layers off), three indoor views, the order turned each round; the
middle of ten rounds of 60 frames.

| Frame (ms) | (-2.5, 1.6, 4.5) 120 | (3.5, 1.6, 4.5) 180 | (-2.5, 1.6, 4.5) 300 |
| --- | --- | --- | --- |
| Original | 6.1 | 5.8 | 5.2 |
| Now | 6.8 | 6.0 | 5.3 |
| Difference, round by round | +0.9 | +0.5 | +0.5 |

- The extra cost against the original remains without the sun's mask, so the mask was not its cause. Switching Light Layers
  or the lamps' masks off did not account for it either; the cause is not found.
  Correction: it was a measuring error, see the last entry.
- Playground 2's bake: 31 MB with the sun's and moon's masks, 25 MB without.

## 2026-12-11, Playground 2's sun and moon Realtime again

As the entry above, with the sun and moon back to Realtime and out of the bake; the middle of fourteen rounds. In
brackets, the difference from the original round by round; "again" is the original a second time, for the error.

| Frame (ms) | (-2.5, 1.6, 4.5) 120 | (3.5, 1.6, 4.5) 180 | (-2.5, 1.6, 4.5) 300 |
| --- | --- | --- | --- |
| Original | 6.06 | 5.43 | 4.70 |
| Original again | 5.99 (+0.09) | 5.49 (+0.06) | 4.70 (-0.01) |
| Now | 6.07 (+0.07) | 5.53 (+0.08) | 4.67 (-0.02) |
| Now, Light Layers off | 6.07 (+0.14) | 5.50 (+0.09) | 4.68 (-0.03) |

- The extra cost is gone, so it came with the sun and moon being Mixed. Which part of that costs, the light's mode or its
  baked light, was not separated.
- Playground 2's bake: 20 MB.

## 2026-12-11, the Mixed suns' extra cost was a measuring error

A scene opened by a script has no sky ambient light until `DynamicSky.UpdateAmbientNow` is called, and the runs behind
the extra cost did not call it. Playground 2 with the suns out of the bake against with them in it, the same views and
method as the two entries above, the middle of fourteen rounds; the difference round by round.

| With minus without the suns (ms) | (-2.5, 1.6, 4.5) 120 | (3.5, 1.6, 4.5) 180 | (-2.5, 1.6, 4.5) 300 |
| --- | --- | --- | --- |
| No sky light, as before | +0.68 | +0.49 | +0.65 |
| Sky light set | +0.02 | +0.01 | -0.03 |
| The same scene twice, sky light set | +0.09 | +0.04 | -0.03 |

- With the sky's light set, a still Mixed sun costs no frame time. The conclusion of the entry above is wrong: setting the
  suns Realtime removed nothing that a player would see. Without sky light the version without the suns draws more black,
  which presumably is cheaper.
- A light's Mode has no cost of its own: Baked GI does not mark lights as baked for Unity, so URP draws a Mixed and a
  Realtime light alike. One bake with its lit point lamp Mixed or Realtime gave identical pixels, at 4.54 and 4.57 ms.
- A running clock is another matter: a baked sun that changes brightness is composed again.

## 2026-12-11, a carried candle's light and shadows

Two box rooms of the demo's Room Shell tool with a shut door between them, the sample candle's point light (Realtime,
intensity 0.15, range 2.5 m). Desktop quality at 1920 x 1080, one camera in the candle's room, in the Editor on the
development laptop, CPU and GPU together; the setups taken in turn, the middle of sixteen rounds of 100 frames.

| The candle's light | Frame (ms) | Added, round by round (middle half) |
| --- | --- | --- |
| Off | 3.34 | |
| No shadows | 3.92 | +0.56 (+0.45 to +0.74) |
| Hard shadows | 5.07 | +1.67 (+1.56 to +1.89) |
| Soft shadows | 5.62 | +2.31 (+2.20 to +2.42) |

- The brightest pixel it gave the room beyond the wall and door, with the lamp off: 0.13 to 0.35 without shadows, exactly 0
  with hard or soft ones, in five places including both corners and 12 cm from the wall.
- Not measured: a Quest, Mobile quality, and a spot light.

## 2026-12-11, the carried candle's bounce

The same rooms and camera as the entry above, the candle's light with soft shadows, with and without Baked GI Bounce Light,
and without it a second time as a control. The middle of eighteen rounds of 100 frames, CPU and GPU together.

| Bounce | Frame (ms) | Against the first, round by round (middle half) |
| --- | --- | --- |
| Without | 5.86 | |
| With | 5.75 | +0.02 (-0.16 to +0.17) |
| Without again | 5.66 | -0.05 (-0.30 to +0.04) |

- The cost is within the noise. In a room without a fill the shader reads nothing for it.
- Strength, against the bounce the bake finds for the rooms' own lamp in its room: 0.46 from the fill, 0.40 baked (1.14 x).
- Bakes are version 6. Added per light texture block one int, and 64 values for a block of several rooms: Rooms sample
  9.8 to 10.7 MB (739 of 9,984 blocks), Playground 2 27.6 to 27.9 MB (573 of 31,104).

## 2026-12-11, Playground 2's candle with hard shadows and bounce

Playground 2 at its saved 13:00, Desktop quality at 1920 x 1080, one camera 1.8 m from the candle, CPU and GPU together.
The candle as it was (no shadows, no bounce) against hard shadows and Baked GI Bounce Light, the middle of fourteen rounds
of 60 frames.

| Candle | Frame (ms) | Against the first, round by round (middle half) |
| --- | --- | --- |
| As it was | 6.06 | |
| Shadows and bounce | 7.32 | +1.12 (+1.02 to +1.28) |
| As it was, again | 6.03 | -0.06 (-0.10 to +0.06) |

- The fill is hardly visible there: a large room (192 m2) of dark surfaces (albedo about 0.2) and a light of intensity 0.15.

## 2026-12-11, a reflection probe face

What capturing probes while playing would cost; the capture itself is not built. Playground 2 at 13:00, a camera of type
Reflection (90 degrees, 256 pixels) rendering the six faces from each of its three probes' places, in the Editor on the
development laptop, Desktop quality. The setups taken in turn, the middle of twelve rounds of 54 faces; two runs.

| A face | All (ms) | Of which until Render returns (ms) |
| --- | --- | --- |
| The sun's and the one shadowed lamp's shadows | 2.21 and 2.03 | 1.14 and 1.11 |
| The sun's shadows only | 1.72 and 1.62 | 1.07 and 1.01 |
| No shadows | 1.11 and 1.08 | 0.75 and 0.73 |
| Nothing to draw (the camera alone) | 0.36 and 0.34 | 0.34 and 0.32 |

- A probe is six faces, so about 12 ms of work, spread over six frames.
- Not measured: the mip filtering after the faces, `ReflectionProbe.RenderProbe` itself, a player build and a Quest.

## 2026-12-11, 15:27 to 16:15, Quest 3: before and after shadow masks, per-room storage and the candle

`73acbc4` (before) against `bd9286f` (after). Development builds, Vulkan, "Mobile" quality, 1680 x 1760 per eye, 72 Hz,
the headset's own GPU time. Playground 2 with `scripts/quest-playground-bench.ps1`, the two builds installed in turn,
two runs of each.

| Playground 2, view and case                       | Before           | After                     |
| ------------------------------------------------- | ---------------- | ------------------------- |
| Cached surface textures (the default), spawn view | 9.26 and 9.25 ms | 10.41 and 10.48 ms        |
| Cached surface textures, sky view                 | 8.90 and 8.98 ms | 10.07 and 10.18 ms        |
| Per pixel surfaces, spawn view                    | 11.22 and 11.17 ms | 13.69 and 13.23 ms, 66 FPS |
| Per pixel surfaces, sky view                      | 11.03 and 11.01 ms | 12.54 and 12.64 ms        |

All other cases held 72 FPS.

The smoke tour (`scripts/quest-smoke.ps1`, each scene's own start view), one run before and two after:

| Scene                    | Before  | After                |
| ------------------------ | ------- | -------------------- |
| Playground 2             | 8.6 ms  | 10.4 and 10.4 ms     |
| Playground               | 9.2 ms  | 9.5 and 9.4 ms       |
| Procedural materials gallery | 8.0 ms  | 8.6 and 8.6 ms       |
| Starter kit              | 5.7 ms  | 6.2 and 6.1 ms       |
| Sky                      | 4.7 ms  | 4.8 and 4.8 ms       |
| Rooms                    | 10.4 ms | 12.7 and 12.5 ms     |
| Rooms, baked GI          | 9.3 ms  | 13.0 and 13.0 ms     |
| Cabin, traced            | 11.8 ms | 16.9 and 16.4 ms     |
| Cabin, radiosity         | 8.8 ms  | 10.5 and 10.3 ms     |

After, Cabin, traced misses 72 Hz (18.2 to 19.0 ms a frame) and Rooms, baked GI does at times (14.2 to 14.3 ms).

Playground 2's candle after, from beside it:

| Candle                  | GPU      |
| ----------------------- | -------- |
| Off                     | 10.38 ms |
| Light only              | 10.52 ms |
| Hard shadows            | 10.71 ms |
| Bounce                  | 11.03 ms |
| Hard shadows and bounce | 11.20 ms |
| Soft shadows and bounce | 11.20 ms |

- Scenes without Baked GI slowed too. "Mobile" quality changed in two ways between the builds: point and spot lights
  may cast shadows, and Light Layers are on. The next entry tests both.
- Both builds log "Adding the final blit pass when Tile-Only Mode is on" for about 4 s after every start.

## 2026-12-11, Quest 3: what the two "Mobile" quality changes cost

`bd9286f` built with each change switched off, against it as committed and `73acbc4`. Each scene's own start view, as in
the smoke tour, the five builds installed in turn over three rounds. The middle of the three.

| Build                                       | Playground 2 | Rooms, baked GI  |
| ------------------------------------------- | ------------ | ---------------- |
| `73acbc4`                                   | 8.69 ms      | 9.36 ms          |
| `bd9286f` as committed                      | 10.44 ms     | 13.00 ms, 71 FPS |
| Without point and spot light shadows        | 10.75 ms     | 10.45 ms         |
| Without Light Layers                        | 10.36 ms     | 12.76 ms         |
| Without either                              | 10.62 ms     | 10.61 ms         |

- Rooms: point and spot light shadows cost about 2.5 ms of the 3.6 ms added. Light Layers cost little or nothing.
- Playground 2: neither setting explains the 1.75 ms added. What does is not isolated.
- With the shadows, the Rooms view gains a cast shadow under the sphere, and also jagged patches on the
  sphere's underside and dark lines along wall corners that are absent without them.

## 2026-12-11, Quest 3: profiling Playground 2's added time

`scripts/quest-gpu-profile.ps1` (the headset's `ovrgpuprofiler`) on `73acbc4` and `bd9286f`, the start view.

| Per frame, under the profiler | `73acbc4`, at 492 MHz | `bd9286f`, at 545 MHz |
| ----------------------------- | --------------------- | --------------------- |
| Eye texture pass              | 10.09 ms              | 10.43 ms              |
| Compute                       | none in 5 frames      | 1.23 ms, every frame  |
| Textures per fragment         | 3.6                   | 4.7                   |

- The compute is Baked GI composing its light. By the counters added for this (`BakedGiVolume.Counts`, logged with
  `-bakedGiProfile`), it ran in 72 of 73 frames, over about 9,300 of 30,976 blocks, because the sun's light had changed.
  The sun is in the new bake and was not in the old one. Probably the drifting clouds change its intensity each frame.
- Both builds also compose when the sky's ambient light is updated.

Start view without the profiler, three rounds, the builds and switches in turn. The switches were temporary: composing
held after 12 s, and the shadow masks off.

| Case                              | GPU time | GPU clock       |
| --------------------------------- | -------- | --------------- |
| `73acbc4`                         | 8.70 ms  | 492 MHz         |
| `bd9286f`                         | 10.47 ms | 545 MHz         |
| Composing held                    | 10.55 ms | 492 MHz, mostly |
| Composing held, no shadow masks   | 10.15 ms | 492 MHz         |

- Composing every frame is load enough to raise the clock a step. Times at different clocks do not compare, so the
  table below pins it.
- The entry on the two "Mobile" quality changes did not record clocks, so its Playground 2 column may hide differences.

The same view with the GPU clock pinned at 545 MHz (`debug.oculus.gpuLevel 4`), three rounds, each switch added to the
ones before. The middle of the three.

| Case                                  | GPU time | Saved by the switch |
| ------------------------------------- | -------- | ------------------- |
| `73acbc4`                             | 7.77 ms  |                     |
| `bd9286f`                             | 10.39 ms |                     |
| Composing held                        | 9.46 ms  | 0.93 ms             |
| and no room fill (the candle's bounce) | 9.11 ms  | 0.35 ms             |
| and no shadow masks                   | 8.80 ms  | 0.31 ms             |
| and no point and spot light shadows   | 8.60 ms  | 0.20 ms             |

- Of the 2.6 ms added, 0.8 ms is left with all four off. Scene content and shader code that no switch turns off are
  candidates; neither was tested.

## 2026-12-11, Quest 3: composing only a change of more than 1 %

Playground 2's start view, `bd9286f` with and without the change, against `73acbc4`; the builds in turn. Three rounds with
the clock pinned at 545 MHz, two with it free.

| Build       | Pinned   | Free, GPU time and clock | Composes a second |
| ----------- | -------- | ------------------------ | ----------------- |
| `73acbc4`   | 7.84 ms  | 8.72 ms at 492 MHz       | not counted       |
| `bd9286f`   | 10.46 ms | 10.48 ms at 545 MHz      | about 70          |
| With 1 %    | 9.57 ms  | 10.54 ms at 492 MHz      | 0 to 6, the sky   |

- Saves 0.9 ms. With a free clock the headset takes it as a lower clock, so the GPU time reads the same.
- The sun no longer composed the light in any second logged.

## 2026-12-11, Quest 3: a sun composes only after a 10 % change

Playground 2's start view for 40 s with the 10 % threshold for a sun, with Dynamic Sky's Cloud Shadows on and off.

- The sun's multiplier fell about 0.015 % a second as the clock ran, and no second logged a compose by the sun, with or
  without cloud shadows. No cloud crossed the sun in the view, so a cloud's own effect is not measured.
- The composes that remain, 0 to 4 a second, are the sky's ambient probe.

## 2026-12-11, Quest 3: baked lights on or off, at the baked strength

Playground 2's start view, the four builds in turn: `73acbc4`, `bd9286f`, `bd9286f` with the 1 % change, and with lights on
or off only. Three rounds with the clock pinned at 545 MHz, two with it free.

| Build            | Pinned   | Free, GPU time and clock |
| ---------------- | -------- | ------------------------ |
| `73acbc4`        | 7.77 ms  | 8.63 ms at 492 MHz       |
| `bd9286f`        | 10.36 ms | 10.35 ms at 545 MHz      |
| With 1 %         | 9.46 ms  | 10.44 ms at 492 MHz      |
| Lights on or off | 9.47 ms  | 10.47 ms at 492 MHz      |

- No difference from the 1 % change in this view: the sun composed nothing there with either. The gain is that a cloud
  across the sun, or a sunset, no longer composes the rooms; it was not measured.
- The composes that remain, 0 to 5 a second, are the sky's ambient probe.

## 2026-12-11, Quest 3: Dynamic Sky's ambient light without clouds

Playground 2's start view, three rounds with the clock pinned at 545 MHz, in turn: `73acbc4`, lights on or off only
(above), and the same with a Dynamic Sky whose ambient probe holds no clouds (redrawn by the sun's height, the moon and the
haze only; a step of 0.01 of the sine in the normal range and 0.002 in a twilight).

| Build                 | GPU time | Composes a second |
| --------------------- | -------- | ----------------- |
| `73acbc4`             | 7.79 ms  | not counted       |
| Lights on or off      | 9.48 ms  | 0 to 5, the sky   |
| Probe without clouds  | 9.49 ms  | 0 in all six logged seconds |

- The remaining composes were gone. The GPU time did not move: the composes were short bursts, and what was left of the cost
  is the candle's bounce, the shadow masks and the point and spot lights' shadows.
- A step of 0.1 in the normal range, 0.05 in a twilight and no redraw with the sun above 30 degrees came after, and was not measured.

## 2026-12-11, Quest 3: the probe's steps of 0.1 and 0.05

The same view and rounds as above, with the probe redrawn at 0.1 of the sun's height's sine in the normal range, 0.05 in a
twilight, and not at all with the sun above 30 degrees.

| Build                      | GPU time | Composes a second     |
| -------------------------- | -------- | --------------------- |
| `73acbc4`                  | 7.76 ms  | not counted           |
| Lights on or off           | 9.48 ms  | 0 to 5, the sky       |
| Probe without clouds       | 9.48 ms  | 0 in six seconds      |
| Probe with the new steps   | 9.49 ms  | 0 in six seconds      |

- The same as the probe without clouds, as the view stands still in a morning's light.

<a id="bake-storage"></a>
## 2026-12-13, bake storage

**Try lossless compression first.** On the stone-cellar Playground 2 bake, plain Brotli reduced 29.92 MiB to 3.09 MiB. A reversible lighting encoding before Brotli brought it to 2.48 MiB. That last step saves another 0.61 MiB and adds a custom decoder. Measure its load time and temporary memory before committing to a new format.

The runtime inventory below covers an earlier Playground 2 bake at `13c8110`. These disk tests use the later stone cellar at `3a1f26b`. Both files were read in memory. The tests used the version 7 **Bake** files consumed by the player, excluding Editor-only geometry. No Unity builds, visual comparisons or runtime timing runs were made.

### Lossless file tests

Node.js 26.4.0, one stream per file, sizes in bytes. Each codec was decoded and checked against the original. Deflate used raw streams. Zstandard used the Node default.

| Representation | Rooms | Playground 2 |
|---|---:|---:|
| Original | 11,264,927 | 31,372,256 |
| Deflate level 1 | 2,077,860 | 4,669,799 |
| Deflate default | 1,766,909 | 3,862,628 |
| Zstandard default | 1,857,174 | 4,193,225 |
| Brotli quality 5 | 1,516,988 | 3,242,437 |
| Predictive encoding alone | 8,548,801 | 21,069,808 |
| Predictive encoding then Brotli quality 5 | 1,200,858 | 2,605,496 |

The predictive transform also round-tripped byte for byte. It reduced the Brotli result by 20.8% in Rooms and 19.6% in Playground 2. The table excludes any future container header. It measures the source asset on disk. Check final player, download and installed sizes separately because a build may already compress the asset. A disk-only decoder can keep the existing GPU layout and shader. That leaves GPU storage unchanged.

### How to reproduce the transform

Read the two sample files with the layout in [BakedGiBake.cs](../../packages/baked-gi/Runtime/BakedGiBake.cs). Leave all bytes except the packed pixel arrays unchanged, including room probes, shadow masks and contact occlusion. Playground 2 has 5,632,512 stored light pixels across all part variants, of which 1,811,007 are zero. Rooms has 1,601,216 pixels, of which 446,299 are zero.

1. For each part variant in file order, write one occupancy bit per pixel, low bit first, eight bytes per 8 × 8 block. Skip zero words in the following streams.
2. Extract the unsigned R11G11B10 bit fields as integers before float conversion. Write three separate streams in order, containing G, R − G and B − floor(G / 2). Blue has one fewer mantissa bit.
3. In each stream subtract the previous value, starting from zero per variant and continuing across blocks. Zigzag encode the signed differences and write unsigned base-128 varints, low group first.
4. Reverse the transform using the occupancy count to delimit each channel stream. Verify identical packed words and file bytes, then compare whole-file compression with the same codec settings.

The largest remaining target is lighting. Compressed independently with Brotli quality 5, Playground 2's original lamp pixels took 1,610,554 bytes, sky pixels 1,165,994, sparse contact occlusion 261,893 and the mask section 52,875. These separate streams exclude other fields and do not sum to the whole-file result. The dense AO allocation discussed in the review is created at load time.

### What constraints could save

These are **size simulations** using modified copies of the pixel arrays, then the same predictor and Brotli quality 5. Values in MiB use 1,048,576 bytes per MiB. The tests retained metadata and probe coefficients. They estimate storage without implementing a new baker or measuring image error.

| Lighting representation | Rooms | Playground 2 |
|---|---:|---:|
| All capabilities, lossless reference | 1.15 | 2.48 |
| Four mantissa bits per channel | 0.85 | 1.78 |
| Uniform and vertical sky | 0.80 | 2.06 |
| Uniform sky only | 0.64 | 1.85 |
| Fixed doors | 0.85 | 1.95 |
| Uniform and vertical sky plus four mantissa bits | 0.63 | 1.50 |

- **Precision.** Round each packed red and green field to a multiple of four and blue to a multiple of two, clamping to the largest finite representable value at that precision. Keep the five exponent bits. Inspect dark gradients, exposure changes, colored bounce and door fades. Approximation error may be amplified when sky terms cancel.
- **Sky.** The current patterns are 1, 1 + x, 1 + y and 1 + z. The test zeroed the horizontal responses, then all directional responses for the uniform case. An implementation must also drop the corresponding directional terms from the constant multiplier in [SkyMultipliers](../../packages/baked-gi/Runtime/BakedGiVolume.cs). Keep realtime direct sun and moon. Compare opposite windows at sunrise and sunset. A clear ambient probe can still have strong horizontal directionality.
- **Doors.** Keep variant zero and zero the other pixel and mask tile arrays. This estimates the value of giving up door-dependent lighting. Treat it as a comparison point for scenes with permanently fixed openings. Moving doors would lose their change in bounce and baked visibility.

### Runtime payload inventory at `13c8110`

On 13 December 2026 the review decoded the two version 7 **Bake** files using [BakedGiBake.FromBytes](../../packages/baked-gi/Runtime/BakedGiBake.cs) as the layout, excluding the Editor geometry. Both reads ended exactly at file length. The numbers include exterior room entries. MiB means 1,048,576 bytes.

| Quantity | Rooms | Playground 2 |
|---|---:|---:|
| Serialized bytes | 11,264,927 | 28,938,423 |
| Atlas and allocated 8 × 8 blocks | 512 × 1244, 9,984 | 1024 × 1940, 31,104 |
| Receivers / room entries / switches | 60 / 8 / 2 | 33 / 4 / 1 |
| Layers / parts / part variants | 8 / 44 / 71 | 11 / 37 / 47 |
| Block references before / after variants | 16,617 / 25,019 | 78,041 / 85,730 |
| Stored light pixels, 256 bytes per block variant | 6.11 MiB | 20.93 MiB |
| Composed light, packed 4 bytes per pixel | 2.43 MiB | 7.58 MiB |
| Dense R8 contact occlusion | 9.72 MiB | 30.31 MiB |
| Stored AO locations / occupied 8 × 8 blocks | 59,025 / 1,729 | 47,252 / 1,331 |
| Tiled masks / those with variants / total stored tiles | 315 / 59 / 374 | 738 / 82 / 820 |
| Stored mask pixels, 34 × 34 × 4 bytes each | 1.65 MiB | 3.62 MiB |
| Distinct blocks touched by any sky part | 2,833 | 9,457 |
| Distinct blocks per switch in file order | 2,335 and 400 | 3,951 |

For reproduction, sum each part's block count multiplied by two raised to its switch count. Union block IDs separately for each switch and for source Sky. These unions bound affected blocks, since zero weights or unchanged sources may leave fewer dirty. Round each atlas dimension up independently for block counts. The composed texture doubles in size on the half-float fallback. The table excludes the composed mask atlas, indexes, term buffers, room data, CPU objects and temporary allocations.

## 2026-12-14, a probe that never goes below zero

The probe's two terms are combined by the non-linear L1 reconstruction instead of added, which costs a few operations and a
`pow` per colour in the pixels lit by a probe. Playground 2 in the Editor on the dev laptop (Direct3D12), the cabin's door
filling a 3840 x 2160 HDR camera, 100 renders then a readback, the median of five such runs, old and new formula interleaved:

| Round | Added | Non-linear |
| --- | --- | --- |
| 1 | 23.6 ms per render | 22.4 ms |
| 2 | 19.2 ms | 13.7 ms |

The render times drift far more than the change can cost, so it is not measured apart from the noise; only that no slowdown
shows. Not measured: a Quest, Mobile quality.

## 2026-12-14, Phase 1 ownership baseline

The [room diagnostics](design.md#inspecting-room-ownership) scanned both saved geometry files at `b116b2a` without
rebuilding. These are counts of potential issues. Neither the visibility of these pixels nor a frame cost was measured.

| Geometry | Texels | Charts spanning owners / all charts | Refined pixels blending owners | Unresolved assignments |
|---|---:|---:|---:|---:|
| Playground 2 with cellar and cabin | 14,940 | 15 / 1,652 | 2,222 | 0 |
| Rooms | 16,580 | 18 / 361 | 6,781 | 16 |

All seven Rooms cells have probe sites. Its 16 unresolved texels have owner ID zero. The current builder writes
one-based cell IDs or 65534 for exterior. Compare a fresh build before attributing these legacy values to current
geometry processing. Only nonzero donor weights count toward mixing. A chart spanning two owners can have zero
mixed pixels, and a mixed pixel hidden inside a wall need not produce a visible leak.

## 2026-12-14 19:14 Stockholm, Rooms with explicit ownership

The sample now lists seven interiors, two switches and six permanent openings including two windows.
Compared with the saved Rooms assets at `fb39e59`, the geometry still has 16,580 texels on 361 charts.
Charts spanning owners fell from 18 to 16. Refined pixels blending owners fell from 6,781 to zero and
unresolved assignments from 16 to zero. A fresh build replaces old IDs too, so the change in unresolved
assignments cannot be attributed solely to explicit authoring. These counts do not measure visible leaks.

Geometry took 28.6 s including 8.8 s for rooms. The final bake took 25.8 s with three lamps, four passes and
16,384 rays per texel. The player asset went from 11,264,927 to 10,404,687 bytes (−7.6%). Explicit layouts
replace the player voxel grid with boxes and links. Source and variant counts also affect size. A preceding
run produced 10,320,983 bytes, so this is a sample comparison rather than an isolated codec saving.

The Editor replayed the previous and final bakes using the same runtime and unchanged compute shader.
Five interleaved pairs, 24 updates per pass, first ten discarded, first door alternating between 0.2 and
0.8. Best GPU time in milliseconds per pass for the light atlas compose dispatch follows.

| Bake | Pair 1 | Pair 2 | Pair 3 | Pair 4 | Pair 5 |
|---|---:|---:|---:|---:|---:|
| Previous | 0.088 | 0.086 | 0.088 | 0.088 | 0.086 |
| Explicit | 0.109 | 0.111 | 0.111 | 0.109 | 0.111 |

Budget about 0.023 ms more for this door change on this machine. Check dirty blocks and terms after chart
splitting. This comparison measures the effect of the saved data. It excludes the separate mask dispatch,
CPU reader lookup and scene rendering. The installed SRP sampler already returns milliseconds. The volume's
timing accessor now returns that value directly.

All 36 Baked GI EditMode tests passed. A fixed HDR view from Room 7 toward Room 6 looked similar with
the previous and explicit bakes at 0%, 50% and 100% open. With the door shut a small bright patch on the
floor remained in both views. The ceiling has a 20 cm opening and the patch disappeared when the directional
light was disabled. This was a spot check of one doorway.

## 2026-12-14 23:50 Stockholm, room-owned charts

Rooms with the same seven explicit interiors, three lamps, two switches and 16,384 rays per texel.
The baseline is the saved sample at `62a8a4a`. Geometry and bake times are individual runs at different
times. They indicate the cost on this scene. Only the GPU dispatch measurements below were interleaved.

| Metric | Previous explicit layout | Room-owned charts |
|---|---:|---:|
| Triangles | 1,476 | 2,266 |
| Charts spanning rooms / total | 16 / 361 | 0 / 445 |
| Mixed refined pixels / unresolved texels | 0 / 0 | 0 / 0 |
| Surface texels | 16,580 | 16,141 |
| Light atlas | 512 × 1,244 | 512 × 232 |
| Stored response blocks | 28,405 | 10,424 |
| Player bake bytes | 10,404,687 | 4,266,495 |
| Geometry build | 28.6 s | 21.7 s |
| Light bake | 25.8 s | 8.2 s |

Splitting alone initially increased the bake to 12,977 KiB. A single Wing Floor chart occupied 261,120
pixels because contact with no measurable gap requested 32× on both axes. With rooms already separated,
the new 4× rule for those contacts brought that chart to 4,080 pixels. The combined changes saved 59% of
the player asset. Refined pixel generation took 0.5 s in the final build. Measured gaps retain the old rule.

46 of 60 receivers needed render meshes. Their topology and vertex payload added 147,528 bytes to the
bake. These meshes replace 1,104 source vertices with 2,688 vertices and 4,026 indices. Raw generated
buffers including atlas UVs and 16-bit indices total about 155 KiB, excluding Unity overhead and the
original meshes. The runtime drops the decoded mesh payload after upload.

The previous and new bakes were replayed in the same Editor session using the same compose kernel.
Five alternating pairs, 24 updates per pass, first ten discarded, first door alternating between 0.2
and 0.8. Best light atlas compose GPU times in ms for each pass follow.

| Bake | Pair 1 | Pair 2 | Pair 3 | Pair 4 | Pair 5 |
|---|---:|---:|---:|---:|---:|
| Previous | 1.030 | 1.008 | 0.987 | 1.010 | 0.989 |
| Room-owned charts | 0.453 | 0.453 | 0.444 | 0.446 | 0.428 |

The best dispatch was 57% cheaper in this comparison. Absolute times drifted considerably from the earlier
session. The sampler excludes masks, scene rendering, mesh upload and Editor mesh swaps. HDR comparisons
from rooms 4 and 7 at 0%, 50% and 100% door openness showed similar lighting and no obvious new bright
seam. These views do not cover every contact or a standalone player.

## 2026-12-15 00:23 — Rooms player scene meshes

The version 8 Rooms bake takes 4,173,387 bytes, down from 4,266,495 on the previous bake. The
geometry file stayed identical. The player bake omits 147,528 bytes of mesh data and 21,504 bytes
of atlas UVs. Recomputing lighting also changes compressed sizes, so the file delta differs from
the omitted payload. The disposable Editor cache takes 169,216 bytes.

These are bake file sizes. The player scene also stores generated geometry, so the file delta
cannot predict the APK delta.

## 2026-12-15 — Rooms preview setup and render cost

Unity Editor 6000.7.0f1, Rooms sample, 46 cut receivers and 14 ordinary UV streams.
Elapsed main-thread time in milliseconds, measured with Stopwatch. The median setup time fell
by **104.25 ms (66%)** with the disk entry present. One disk hit took 180.55 ms, so the cache
did not make every load faster.

| Operation | Median ms | Min ms | Max ms |
|---|---:|---:|---:|
| Enable volume, no preview file or decoded data | 157.74 | 114.40 | 249.23 |
| Enable volume, preview file present, no decoded data | 53.49 | 48.09 | 180.55 |
| Enable volume, preview file and decoded bake in memory | 34.48 | 28.61 | 63.88 |
| Apply and restore all 60 previews once | 0.258 | 0.253 | 0.322 |

[PreviewCost.Run](../../scripts/PreviewCost.cs) discards one warm-up round, then alternates the
order of file hits and misses over 12 rounds. The memory case runs last each round. Each enable
includes decoding as needed, mesh creation, GPU resource setup and initial composition submission.
The timer excludes disabling, cache eviction and scene opening. OS file caches remain warm.
The binding row is the median of 12 batches of 100 callback pairs, divided by 100. It excludes
drawing and GPU execution. These are cache-state comparisons on the same revision, with no
measurement of the previous implementation.

## 2026-12-15 10:45 Stockholm — Two generated rooms

| Wall thicknesses | Renderers | Generate layout, median ms (range) | Compute geometry, median ms (range) |
|---|---:|---:|---:|
| 10 and 10 cm | 98 | 10.04 (9.58–10.91) | 4,491.85 (4,332.16–4,731.39) |
| 10 and 20 cm | 106 | 10.75 (10.13–16.09) | 4,411.42 (4,322.44–4,575.56) |

[RoomShellCheck.Run](../../scripts/RoomShellCheck.cs) warms up once per layout and measures
six pairs in alternating order. Both layouts contain a door, passage and exterior window.
The first timer covers RebuildLayout. The second covers BakedGiBuilder.Compute including
contact occlusion, excluding file writes and lighting bake. Geometry computation accounted
for over 99% of the combined time in both cases. The overlapping ranges give no clear evidence
that the extra eight faces changed build time. Renderer submission cost remains unmeasured.

Run either script from project-demo with
`unity command "script run" --file <absolute-script-path> --entry <class>.Run --timeout 300`.
PreviewCost regenerates the disposable Rooms preview file.

## 2026-12-15 — Playground2 Play Mode entry

Unity 6000.7.0f1 on the development laptop with scene and domain reload disabled.
One isolated volume reload took 814 ms cold. Separately decoding the 86,011,819-byte bake
took 275 ms, hashing the 45,097,967-byte geometry took 180 ms and enabling the volume with
those results cached took 365 ms. The [surface fitting measurements](../procedural-materials/performance.md)
cover the larger source of repeated work.

Stopwatch from ExitingEditMode to EnteredPlayMode, in milliseconds. Four successive entries
after recompilation took 4,176, 1,128, 1,075 and 1,115 ms. The same decoded bake survived
all four round trips. The first entry remained slower even with that data available.

| Same session, alternating pair order | Pair 1 | Pair 2 | Pair 3 | Median |
|---|---:|---:|---:|---:|
| Fit results and decoded GI entries cleared before Play | 3,737 | 3,755 | 3,746 | 3,746 |
| Entries retained | 2,229 | 1,194 | 1,181 | 1,194 |

The retained case ran first in pairs 1 and 3. Median entry time dropped by 2,552 ms (68%).
Both rows use the updated code. Clearing the caches still allows reuse within a transition.
The [earlier profiled runs](../procedural-materials/performance.md) include profiler overhead.
These timings exclude compilation and time from EnteredPlayMode to the first interactive frame.

## 2026-12-16 — Generated room faces grouped by material

Unity 6000.7 on the development laptop (AMD Radeon integrated graphics, D3D12), Desktop_RPAsset
with the SRP Batcher on and the GPU Resident Drawer off. Before: one renderer per generated face,
all sharing a quad. After: one mesh per room and material. Edit-mode `Camera.Render` at 960×540,
7 rounds of 100 renders alternating between the two. CPU milliseconds per render, median (range).

| Rooms | Faces | Renderers | Mesh data | Charts | Texels | Build |
|---|---|---:|---:|---:|---:|---:|
| 8 | separate | 318 | 3 KB | 318 | 17,236 | 13.4 s |
| 8 | grouped | 16 | 98 KB | 318 | 17,236 | 12.8 s |
| 32 | separate | 1,326 | 3 KB | 1,326 | 63,892 | 55.1 s |
| 32 | grouped | 64 | 405 KB | 1,326 | 63,892 | 55.7 s |

| Rooms | View | Faces | Submit | Submit and GPU wait |
|---|---|---|---:|---:|
| 8 | inside | separate | 1.233 (1.094–1.432) | 2.113 |
| 8 | inside | grouped | 0.814 (0.801–1.208) | 1.590 |
| 8 | overhead | separate | 1.075 (1.057–1.239) | 1.584 |
| 8 | overhead | grouped | 0.760 (0.738–0.819) | 1.229 |
| 32 | inside | separate | 1.858 (1.736–2.308) | 2.826 |
| 32 | inside | grouped | 0.857 (0.824–1.231) | 1.636 |
| 32 | overhead | separate | 1.731 (1.698–1.756) | 2.383 |
| 32 | overhead | grouped | 0.806 (0.767–0.828) | 1.228 |

Chart count, sampled surface area, cuts (none) and wrong-owner samples (none) were identical.
Grouping is adopted: submission is about a third faster in the 8-room layout and over twice as
fast in the 32-room one, for under 0.5 MB of mesh data. Not measured: draw call counts, GPU time
per stage, Play Mode, Quest.

## 2026-12-16 — One floor mesh across rooms or one per room

`scripts/FloorCompare.cs`: 8 explicit rooms of 4 × 4 × 2.5 m in a row joined by 1 m passages, with
fitted Flagstones floors and ceiling and Granite walls. Partition and long walls are the same in
both. Only the floor differs: one box across all rooms, or a box per room. Geometry build only,
Unity 6000.7 on the development laptop.

| Floor | Receivers (cut) | Triangles | Vertices | Charts | Texels | Mesh data | Bundle | Load, median (range) |
|---|---|---:|---:|---:|---:|---:|---:|---|
| shared | 27 (25) | 1,026 | 2,060 | 229 | 17,840 | 121,516 B | 148,336 B | 1.43 ms (1.23–1.78) |
| per room | 34 (32) | 1,152 | 2,312 | 271 | 17,860 | 136,384 B | 167,104 B | 1.41 ms (1.26–2.00) |

Both: surface area within 0.0002 m² of the source per renderer, fitted UVs within 0.00002 of the
source triangle's across the cuts, no wrong chart owner on any exposed face (both sides of every
partition), no gutter overlap and no padding from another room. Mesh data is vertex and index
buffers. Load is `AssetBundle.LoadFromFile` and `LoadAllAssets` of an uncompressed Windows bundle
in the Editor, 7 times, so it is a stand-in for a player's, not a measurement of one.

The shared floor is no worse: about 11 % less mesh data and the same load time. No default changes.
Not measured: draw calls and frame time, a built player, Quest, captures.

## 2026-12-16 — Full reference bakes

`scripts/BakeReference.cs` runs a full bake through `BakeNow`, which writes to no scene and no
committed bake, and keeps the whole result in `VisualChecks/Baked GI references/` (not committed).
Unity 6000.7 on the development laptop (AMD Radeon integrated graphics). The fixtures are
generated 4 m rooms with a Mixed point lamp each and doors between neighbours in a row. The 8-room
one is a single row, so seven doors in a chain; the 32-room one is eight rows of four.

| Scene | Sources | Passes | Rooms | Parts (by doors followed) | Light blocks over all variants | Mask blocks / tiles | Bake file | Read back | Time |
|---|---:|---:|---:|---|---:|---|---:|---:|---:|
| Rooms | 8 | 4 | 8 | 43 (0: 15, 1: 19, 2: 9) | 10,863 | 322 / 217 | 4.2 MB | 57 MB | 8.5 s |
| Playground2 | 14 | 7 | 6 | 52 (0: 25, 1: 18, 2: 9) | 280,754 | 5,516 / 2,327 | 90 MB | 2,949 MB | 132 s |
| 8-room chain | 13 | 128 | 9 | 68 (0: 4, 1: 2, 2: 10, 3: 14, 4: 12, 5: 8, 6: 7, 7: 11) | 161,016 | 360 / 580 | 44 MB | 659 MB | 277 s |
| 32 rooms, rows of 4 | 37 | 60 | 33 | 132 (0: 4, 1: 25, 2: 41, 3: 62) | 50,594 | 1,344 / 1,778 | 22 MB | 910 MB | 559 s |

CPU seconds by stage, the largest first. Stages do not overlap.

- Rooms: trace wait 5.0, packing 1.1, readback wait 0.6, plan 0.4, mask prepare 0.4, trace submit 0.4.
- Playground2: packing 57.0, plan 26.9, trace wait 17.9, mask plan 7.2, mask raster 6.8, mask prepare 6.6, readback wait 4.7, engine setup 2.0.
- 8-room chain: trace wait 232.7, readback wait 14.4, trace submit 12.7, packing 9.7, engine setup 3.9.
- 32 rooms: trace wait 501.0, readback wait 19.0, trace submit 14.5, packing 10.1, engine setup 5.8, mask prepare 5.3. Geometry built in 42 s before the bake.

Two full bakes of Rooms with no change between them differ: the second had 10,720 light blocks,
one part fewer following no door and one more following one, and a 4.17 MB file. A later
comparison of bakes cannot ask for equal bytes until this is explained. Not measured: peak memory,
GPU time per dispatch, a 64-room layout.

## 2026-12-16 — Light read back as words, unpacking without powers

The bake now reads the light texture in its own B10G11R11 format rather than as four floats that
it packed again, and `BakedGiPacking.Unpack` builds a float's bits instead of calling `Mathf.Pow`.
Playground2 full bake through `scripts/BakeReference.cs`, run as before, after, in one session.
CPU seconds.

| Code | Total | Packing | Plan | Trace wait | Readback wait | Read back | Light blocks |
|---|---:|---:|---:|---:|---:|---:|---:|
| before | 125.1 | 54.8 | 25.6 | 15.7 | 4.0 | 2,764 MB | 268,215 |
| after | 69.0 | 16.8 | 8.3 | 15.8 | 3.2 | 830 MB | 272,591 |

The mask stages, unchanged by this, were 7.3, 6.8 and 6.6 s in both. Block counts differ between
runs of one version too (268,215 to 286,166 for Playground2 across four bakes), so these say
nothing about the change. A test compares the words read with the words written. The float
readback it replaces returned values below 2⁻¹⁴ wrongly on this machine (a stored 1 as 32),
by at most 0.00003. Not measured: the other scenes, peak memory.

## 2026-12-16 — Why two bakes differed

Three causes, now fixed, in the order found:

- The engine's new GPU buffers were not zeroed. Some are read before all of them is written, so a
  pass could pick up an earlier pass's memory. It added light, mostly to the pass with all doors
  open, which made rooms seem to follow doors that hardly change them.
- The ray budget followed how long frames took, which changed what each record's rays read of the
  others. It is now a full frame of records, halved only when a frame takes over 500 ms.
- Lamps of one name were ordered as Unity returned them, which moved their layers and pass groups.

With all three, four bakes of Rooms and three of Playground2 were byte for byte the same.

The reference table above was measured with the fault, and is too high where doors are counted:

| Scene | Parts by doors followed, before | after | Light blocks after | Time after |
|---|---|---|---:|---:|
| Rooms | 0: 15, 1: 19, 2: 9 | 0: 17, 1: 26 | | |
| Playground2 | 0: 25, 1: 18, 2: 9 | 0: 32, 1: 20 | 218,636 | 64.6 s |
| 8-room chain | 0: 4, 1: 2, 2: 10, 3: 14, 4: 12, 5: 8, 6: 7, 7: 11 | 0: 4, 1: 2, 2: 10, 3: 14, 4: 12, 5: 10, 6: 7, 7: 9 | 148,440 | 244 s |

Committed bakes made before this still hold the stray light until baked again.

## 2026-12-16 — One resolve per source

A pass composed every source 24 times to finish the fades. Now only its first source does, and
each later one is composed once. Bake files are byte for byte the same for Rooms and Playground2.
Playground2 took 64.6 s before and 63.0 s after, single runs; readback wait 3.0 and 1.7 s.

## 2026-12-16 — Splitting and door planning on all cores

Splitting each composed image into rooms and judging which doors matter now use every core.
Bake files are byte for byte the same for Rooms and Playground2. Playground2, single runs, one
session, seconds:

| Code | Total | Packing | Door planning |
|---|---:|---:|---:|
| before | 63.0 | 15.5 | 8.2 |
| after | 52.8 | 12.5 | 1.0 |

The largest CPU costs left on Playground2 are the image splitting (12.5 s) and setting up the
shadow masks (mask plan, raster and prepare, about 7 s each), each of which blocks the Editor.

## 2026-12-16 — Editor freezes during a bake

The CPU work between passes and after the last (splitting light into rooms, door planning, shadow
mask setup, assembly) now runs on other threads; GPU and Unity calls stay on the main thread.
Playground2 baked through the volume's own bake, timing every gap between Editor updates. One
session, after then before, then after the last fix. Bake files are byte for byte the same.

| Code | Longest gap | Gaps over 0.25 s | Their sum | Whole bake |
|---|---:|---:|---:|---:|
| before | 15.4 s | 8 | 32.6 s | 62.8 s |
| all but the room block lists | 3.0 s | 6 | 5.3 s | 62.0 s |
| after | 1.1 s | 7 | 3.1 s | 65.3 s |

Single runs: the whole bake's time differs by no more than such runs do. The longest gap left is
the last, when the 74 MB bake file is written, imported and loaded. Starting a bake takes 0.5 s.

## 2026-12-16 — Bake Changes

Playground2, one session. Every result of Bake Changes was byte for byte that of a full bake of the same scene.

Baked in memory, without writing the bake:

| Bake | Source states traced / reused | Mask tiles traced / reused | Time |
|---|---:|---:|---:|
| full, filling the cache | 38 / 0 | 23,345 / 0 | 55.1 s |
| nothing changed | 0 / 38 | 0 / 23,345 | 4.5 s |
| one lamp moved | 3 / 35 | 3,722 / 19,704 | 14.7 s |
| full, the moved scene | 38 / 0 | 23,426 / 0 | 54.2 s |

Through the volume's buttons, with the files written:

| Button | Time | Longest gap between Editor updates |
|---|---:|---:|
| Bake | 68.8 s | 1.5 s |
| Bake Changes, nothing changed | 10.4 s | 0.7 s |

The cache is 22 MB on disk (775 MB before compression, which takes 4.6 s on another thread).

## 2026-12-16 — Room chunks (prototype)

The two committed bakes, split by room (`BakedGiChunks`); the textures are not split. Playground2's rooms are found by the
build, not authored. Sizes are of the data; nothing loads it yet, so no frame, memory or stall was measured.

| | Rooms sample | Playground2 |
|---|---:|---:|
| Bake file | 3.64 MB | 86.0 MB |
| Index (always resident) | 0.40 MB | 6.99 MB |
| Room chunks | 2.96 MB (8) | 78.99 MB (6) |
| Shared mask chunks | 0.32 MB (22) | 1.00 MB (11) |
| Exterior chunk | 0.61 MB | 44.68 MB |
| Index, one room and its shared chunks | 0.57–1.06 MB | 6.8–22.6 MB |
| Splitting | 0.16 s | 0.84 s |

The third row includes the exterior chunk. The last but one row's low end for Playground2 is a room with almost no
chunk of its own. One shared chunk for all mixed blocks, instead of one per set of rooms, held 56 % of a three-room test
scene's chunk bytes.

## 2026-12-16 — Room chunk residency at doorways

`scripts/RoomStreamingShots.cs`, Rooms sample (7 rooms and the exterior; 2 doors and 6 permanent openings), one session,
in the Editor. 42 views at 960 x 540: both sides of every opening and four directions from each room's middle. Resident:
the camera's room, the rooms up to n openings away, and the exterior. A pixel differs when off the full bake's by more
than 2 % + 0.002; two captures of the full bake differ in none.

| Openings away | Rooms resident, mean | Views differing, doors open / shut | Over 1 % of the image | Worst view |
|---|---:|---:|---:|---:|
| 1 | 3.7 of 8 | 12 / 10 | 10 / 8 | 1.9 % |
| 2 | 5.2 of 8 | 5 / 4 | 0 / 0 | 0.6 % |
| 3 | 6.3 of 8 | 0 / 0 | 0 / 0 | 0.0 % |
| all | 8 | reference | | |

A room that is not resident renders black through the doorways.

| Openings away | Index and chunks | GPU buffers, largest room | GPU textures, largest room | Loaded at a crossing, most | Held while crossing, most |
|---|---:|---:|---:|---:|---:|
| 1 | 1.58–2.45 MB | 2.11 MB | 5.53 MB | 0.64 MB | 2.91 MB |
| 2 | 1.98–3.25 MB | 2.91 MB | 5.66 MB | 0.61 MB | 3.42 MB |
| all | 3.73 MB | 3.39 MB | 5.66 MB | 0 | 3.73 MB |

Changing what is resident made everything on the GPU again: median 13–14 ms (max 27), against 14 ms for the full bake;
joining the chunks, 1 ms (max 39), with no file read. Draw calls were not measured: the renderers are the same. No player,
Quest or web build was measured.

## 2026-12-16 — Upload arrays and fixed mask tiles

Playground2 (light texture 2048 x 1980), one Editor session: after, before, after.

| | Before | After |
|---|---:|---:|
| Mask tile source buffer | 10.76 MB | 3.25 MB |
| GPU buffers of the volume and its masks | 82.35 MB | 74.83 MB |
| Contact occlusion's managed copy while loading | 64.9 MB | 0 |
| Volume reload, median of 5 (min–max) | 249 ms (161–310) | 291 and 280 ms (242–447) |

A player also drops the decoded light (67.6 MB), occlusion and mask tiles after uploading them (not measured in a player:
the sizes are those of the arrays). Reload times overlap; no difference is claimed. The 90 light uploads were not changed.

## 2026-12-16 — Contact occlusion in pages

`scripts/OcclusionPages.cs`, one Editor session on the laptop, dense and paged in turn.

| | Rooms sample | Playground2 |
|---|---:|---:|
| Dense texture | 1.90 MB | 64.88 MB |
| Pages and table | 0.91 MB | 6.67 MB |
| Views compared | 2 | 3 |
| Dense view 0, 2560 x 1440, median of 6, ms a render (min–max) | 10.51 (9.70–10.60) | 11.20 (10.84–11.50) |
| Paged, the same | 10.24 (9.78–10.67) | 10.92 (10.76–11.26) |

Mean image difference 0.002 % at most. The only pixels off by over 2 % were a candle's flame, which moves between
captures. Occlusion changes 4,075 and 12,888 pixels of the views it was checked on, so the views hold some. The times are
of whole camera renders in the Editor, CPU included, and earlier runs ordered the two either way: no cost is visible there,
which says little about a fill-bound mobile GPU. Quest and web were not measured. A BC4 texture, half the dense size, was
not tried: Quest has no BC4, and pages save ten times as much on Playground2.

## 2026-12-16 — Work per update

`scripts/UpdateCost.cs`, one Editor session on the laptop: CPU time of the volume's own methods, median of 101 calls.
Playground2 has 113 probe readers, 1,976 mask tiles and 52 parts.

| Playground2 | Before | After |
|---|---:|---:|
| Probe readers, a frame between searches | 0.68 ms | 0.06 ms |
| Probe readers, a frame with a search | 0.93 ms | 0.23 ms |
| Compose, sky only | 0.13 ms | 0.10 ms |
| Compose, one lamp switched | 0.09 ms | 0.06 ms |
| Compose, one door moved | 0.09 ms | 0.11 ms |
| Shadow caster search (every 30 frames) | 0.05 ms | 0.06 ms |

A frame in which a door moves still works every reader out, about 0.7 ms. The compose figures moved within what such
runs do; single calls reached 2–15 ms in both, which garbage collection would explain but was not traced. The Rooms sample
(4 readers) stays under 0.03 ms throughout.

Reflections Follow Light, whole camera renders of one Playground2 view at 2560 x 1440, 10 rounds in turn: off 14.10 ms
(13.24–15.20), on 14.72 ms (14.10–15.87). The ranges overlap; this is not a GPU time and no conclusion is drawn.

## 2026-12-16 — Packed bakes

The two committed player bakes, in one Editor session on the laptop. Every codec round-tripped exactly. Sizes in bytes;
times are .NET decompression into one array, median of 5. Brotli is at .NET's two levels only.

| | Rooms, 3,689,671 B | unpack | Playground2, 86,011,819 B | unpack |
|---|---:|---:|---:|---:|
| Deflate optimal | 514,774 | 7 ms | 8,497,885 | 141 ms |
| Brotli fastest | 634,017 | 10 ms | 11,336,698 | 191 ms |
| Brotli optimal | 380,321 | 9 ms | 5,508,368 | 161 ms |
| Predictor, then Deflate | 385,324 | 6 ms + 8 ms | 7,077,894 | 116 ms + 473 ms |
| Predictor, then Brotli optimal | 298,161 | 7 ms + 8 ms | 4,790,764 | 115 ms + 473 ms |

Packing took 1.5 s with Deflate and 125 s with Brotli optimal for Playground2. Deflate is what ships.

Reading the whole bake (`BakedGiBake.FromBytes`, median of 7, the two forms in turn): Rooms 1 ms unpacked, 8 ms packed;
Playground2 212 ms unpacked, 404 ms packed. The time to read the file from storage is not in either figure. The array that
holds the file while it is read shrinks from 86.0 to 8.5 MB. Not measured: Quest, WebGPU, a built player's size (which
compresses its assets itself, so the saving there is smaller than on disk).

## 2026-12-16 — Door combinations

An offline experiment (`BakedGiDoorExperiment.cs`, an Explicit test; nothing at runtime uses it). Every combination of the
doors is traced at 4096 rays, so that every part follows every door, and cheaper schemes are compared with that. Two test
scenes: a room with four doors to four rooms (a lamp in each of the five), and four rooms in a row with three doors.

Error is the difference in composed luminance over the lit light texture pixels, every source at unit strength, as a share
of the exact value or of a tenth of the mean, whichever is larger. The states are all open and shut combinations. "As it
ships" follows the doors that change a part by over 3 % on their own. "Singles" adds each shut door's own change to the
all-open light; "pairs" also what two doors add together. Bytes are the light pixels deflated.

| Junction, 16 states | Stored pixels | Bytes | p99 | Max | p99, exact not black |
|---|---:|---:|---:|---:|---:|
| Exact | 70,934,528 | 8,623,909 | 0 | 0 | 0 |
| Exact, as residuals on singles | 70,934,528 | 8,267,565 | 0 | 0 | 0 |
| As it ships | 15,843,200 | 1,915,709 | 24.6 % | 600 % | 5.0 % |
| Singles | 22,167,040 | 4,009,311 | 1.4 % | 23 % | 1.4 % |
| Singles and pairs | 48,547,840 | 9,663,461 | 1.8 % | 37 % | 1.6 % |
| Singles and pairs over 3 % | 24,509,056 | 4,564,773 | 1.4 % | 23 % | 1.4 % |
| Up to threes | 66,135,040 | 13,691,418 | 0.2 % | 22 % | 0.2 % |

| Chain, 8 states | Stored pixels | Bytes | p99 | Max | p99, exact not black |
|---|---:|---:|---:|---:|---:|
| Exact | 1,654,784 | 408,245 | 0 | 0 | 0 |
| Exact, as residuals on singles | 1,654,784 | 360,306 | 0 | 0 | 0 |
| As it ships | 898,048 | 245,752 | 0.5 % | 2 % | 0.5 % |
| Singles | 827,392 | 249,996 | 1.3 % | 4 % | 1.3 % |
| Singles and pairs | 1,342,720 | 447,827 | 2.2 % | 4 % | 0.9 % |
| Singles and pairs over 3 % | 1,021,824 | 344,739 | 1.9 % | 4 % | 1.4 % |

- **Residuals** save 4 % and 12 % of the bytes. Rejected.
- **As it ships, junction.** Each lamp's light in its own room follows no door: each door alone changes it by under 3 %, all
  four together by 1.8 %. 0.49 % of pixels get over 5 % of the mean light where the exact value is under 2 % of it, and
  0.48 % are exactly black there, most likely inside a shut door's slab (not checked in a render). Eight states with the
  doors part open: p99 24 %, against 1.1 % for singles. Those buried pixels are no longer exactly black when blended, so
  they are probably much of that; not checked.
- **Singles** remove the junction's errors, with no added light in dark places. They store 40 % more pixels than ships today
  and twice the bytes, and read three terms per exact one, against one for a standing door today. In the chain they are
  slightly worse than what ships. Not adopted: it needs an accepted error limit, a rendered comparison and GPU timing.
- **Pairs** add storage and no accuracy worth having.

Bake time: junction 73 s as it ships and 76 s exact, chain 7 s and 8 s. The terms are a count, not a measured update time.

## 2026-12-16 — Portal transport prototype

A CPU prototype (`BakedGiPortalExperiment.cs`, an Explicit test; nothing at runtime uses it) of carrying bounced light
between rooms through their doorways. Rooms are empty 2 x 2.4 x 2 m boxes with walls of no thickness, diffuse, albedo 0.7,
one lamp. Each room keeps its exact local response; what passes a doorway is held as radiance per place in the doorway and
per direction, traced once one room on, so doors open and shut without another bake. It is compared with full ray tracing
of the same scene, direct light exact in both, after 24 bounces. p99 is over wall patches, of direct and indirect light
together. "Noise" is full tracing against itself with other rays.

| p99 error | 1 place, 1 direction | 2 x 4, 2 x 4 | 4 x 8, 4 x 8 | 8 x 16, 8 x 16 | Noise |
|---|---:|---:|---:|---:|---:|
| One opening | 14.1 % | 12.5 % | 5.4 % | | 2.5 % |
| Chain of four | 34.0 % | 33.9 % | 23.7 % | 13.7 % | 6.5 % |
| Loop of four | 20.9 % | 20.2 % | 10.1 % | | 3.5 % |
| Loop, one door shut | 24.6 % | 27.8 % | 11.9 % | | 4.3 % |

| Loop of four | Elements | Values in the graph, read each bounce | Values from them to surfaces |
|---|---:|---:|---:|
| 1 place, 1 direction | 8 | 3,871 | 4,480 |
| 2 x 4, 2 x 4 | 512 | 50,448 | 54,595 |
| 4 x 8, 4 x 8 | 8,192 | 287,316 | 225,491 |

- **Energy** per room is within 3 % in the loop and with one opening. The far room of the chain is 29 % short at the coarsest
  and 8 % at 4 x 8: light down aligned doorways is a narrow beam, which direction bins spread.
- **Leaks:** a shut door passes nothing, and a room that no open way reaches stays black, at every setting.
- **Bounces:** the error is largest after one bounce (p99 16–29 % at 4 x 8) and falls as bounces even it out.
- **Cost:** tracing each scheme took 1–2 s and a bounce 1–3 ms on the CPU at these sizes, which are tiny: a game's rooms
  have far more surface values, and shipped bounce light would be composed on the GPU. Neither was measured there.

**Not adopted.** Down to 4 x 8 places and directions the error stays above what the exact variants give (none) and what
single-door changes give (p99 about 1 %, above), at thousands of elements per doorway side. Not tried: a smoother basis
than boxes of places and directions, thick walls, furniture (which makes a room's own visibility matter) and coloured light.

## 2026-12-16 23:52 Stockholm — Masks disabled at load

Unity Editor, CPU timings for the player reader. Playground2 used the committed packed file already in memory.
Each group ran deferred, eager, eager, deferred. The eager path keeps decoded tiles as before. Another Unity process
was building shaders, so the load numbers include contention. No GPU work changed or was timed here.

| Scene | Decoded tile bytes | Retained compressed bytes | Restore CPU time |
|---|---:|---:|---:|
| Rooms, raw | 1,003,408 | 15,947 | 1.62 ms |
| Rooms, packed | 1,003,408 | 15,947 | 1.44 ms |
| Playground2, packed | 10,760,048 | 150,189 | 136.35, 13.53, 14.29, 14.65 ms |

These are payload bytes. Both paths keep the block metadata and tile references. The deferred path discards compressed
bytes after restoring the tiles. Playground2 load times in run order were 416, 476, 496, 529 ms and 449, 610, 585, 449 ms.
An earlier prototype held 44,128 bytes of offsets but replayed the full stream at first enable (142–311 ms). Rejected.
The Rooms tests compare every restored tile and the reserialized bake exactly. First-enable timings exclude GPU uploads.

## 2026-12-17 — Player load checks

The [development player probe](../../scripts/GiPlayerProbe.cs) alternated Rooms and Playground2 twice.
On each visit it disabled the volume, re-enabled it without masks, timed the ShadowMasks setter, moved the doors,
released the light texture and checked recovery. Every visit restored the same number of tiles, 189 in Rooms and
1,976 in Playground2. Times include CPU submission of uploads. They exclude subsequent GPU execution.

| Target and run order | Rooms first enable, ms | Playground2 first enable, ms |
|---|---:|---:|
| Windows D3D12, Dec 16 23:59 Stockholm | 2.91, 1.74 | 23.44, 23.49 |
| Quest 3 Vulkan, Dec 17 13:02 | 5.03, 2.14 | 36.27, 34.05 |
| Headless WebGPU, Dec 17 13:03 | 3.90, 3.00 | 25.90, 25.50 |
| Headless WebGPU, Dec 17 13:05 | 5.20, 2.90 | 26.50, 44.60 |
| Quest 3 Vulkan, Dec 17 13:08, splash off | 2.77, 2.50 | 30.21, 37.83 |

These isolated builds retained one graphics variant per pass and compiler platform. They kept the compute kernels.
They establish load and recovery behavior only. The first Quest build reported a tile-only renderer assertion during
startup before the probe began (334 occurrences). With the Unity splash disabled the Quest rerun logged zero Unity
errors. Windows used desktop mode after OpenXR reported no headset. The WebGPU runs above
include the Procedural Materials readback fix. The exposure meter warned about a delayed reading during initial load.

The full-shader Desktop Editor captures at ae44a98 used two sets of 21 views. Room 7 and the cabin matched exactly.
The cellar varied by at most 0.031% in the HDR comparison and up to 13 pixels exceeded the comparison threshold.
These are repeat captures on one revision.

## 2026-12-19, Quest 3: Playground 2 beside Texel Linked GI, and what `centroid` costs

Measured at 640 MHz with a bake made after the house was cut. The tables and the setup are in Texel Linked Realtime GI's
[performance log](../texel-linked-realtime-gi/performance.md), 2026-12-19 01:25.

- **A frame takes 16.5 ms at the start view and 19.6 ms inside the house,** 6.1 and 7.8 ms of it for the GI. Texel Linked GI takes
  11.3 and 12.9 ms.
- **`centroid` in the forward pass costs 5.4 and 7.0 ms of that.** Without it the frame is 11.0 and 13.0 ms. It came in on
  2026-12-14 against white specks along edges, and was not measured then. The start view took 9.5 ms on 2026-12-11, at 545 MHz.
- **The update is cheap:** nothing while candles flicker, 0.79 ms while a door swings (the light 0.60, the shadow masks 0.19). A change
  of the sky composes everything in one frame, 3.5 to 4.9 ms.
- **The main thread** takes 0.37 ms while nothing changes, and 2.2 ms while a door swings, of which finding the readers is 1.6 ms.

## 2026-12-19, Quest 3: edge pixels placed by their covered samples in place of `centroid`

The same scene and views as above. The tables are in Texel Linked Realtime GI's
[performance log](../texel-linked-realtime-gi/performance.md), 2026-12-19 04:25.

- **As played the start view went from 16.5 to 11 ms (52 to 77 FPS) and the house from about 20 to 13 ms (42 to 65 FPS).**
- The light still costs 2.9 ms at the start and 4.3 ms inside over the same scene without it, against 0.5 and 1.4 ms for Texel Linked
  GI. The shadow masks and the bounce of lights that were not baked are about 0.5 ms each of that; the rest is not explained.

## 2026-12-26 — Fewer pixels where nothing can leak

Playground at 50 cm texels, Desktop Editor, D3D12 on the laptop's integrated GPU. Before is the commit before, whose build was not
timed; its time is that of a build with the first, narrower version of the rule, which still refined the ground as before.

| | Before | After |
|---|---:|---:|
| Refined pixels | 2,612,656 | 105,304 |
| Of them the ground outdoors | 1,854,736 | 59,536 |
| Light texture | 2048 × 1548 | 1024 × 452 |
| Built geometry file (Editor only) | 103.4 MB | 18.2 MB |
| Bake file (what a player loads) | 11.8 MB | 2.1 MB |
| Building the geometry | about 300 s | 87 to 91 s |

Of the 103.4 MB, 89 were refined pixels: 62.7 which texels each one blends, 16.0 their contact occlusion and 10.2 the texel a ray reads
there. The texels were never many: 17,434, of them 9,622 outdoors.

`scripts/BakedGiShots.cs` before and after, 42 views of Playground and 7 of Rooms: Rooms' did not change, Playground's differ by at most
0.10 % of their light (the cabin with its doors shut), outdoors by at most 0.007 %. Not measured: the frame time, and memory in a player.
