# Baked GI: performance log

Entries by date, oldest first. The dev laptop's GPU timings drift up to 2x within a session; compare versions interleaved.

## 2026-12-09, the Rooms sample (60 receivers, 7 rooms, 2 switches, 3 baked lights), first working version

| Step | Result |
| --- | --- |
| Build Geometry | 26 s (rooms 7.3 s, buried sample points 6.3 s, refined pixels 7.2 s); 7.8 MB, Editor only |
| Bake | 16.6 s, 1087 M rays at 16,384 per texel, 4 door states; 8 layers in 9 images of 512 x 1244 |
| Bake asset | 23.6 MB (a player holds this and nothing of the built geometry) |

## 2026-12-09, compose pass

`scripts/ComposeCost.cs` (`unity command "script run" --file ... --entry ComposeCost.Run --args "[200]"`), the open Rooms scene in the Editor on the dev laptop (Direct3D12): 200 back to back dispatches, then a readback to wait for the GPU.

| Step | Result |
| --- | --- |
| Compose, 512 x 1244, 8 terms | 0.55 to 0.64 ms per dispatch (three runs) |

It runs only when a light, the sky or a door changes, so a still scene pays nothing. A lit frame is not measured.

## 2026-12-10, 13:10 to 13:37, Quest 3: Playground 2 (Baked GI) against Playground (Traced Surface GI)

Development build, Vulkan, "Mobile" quality, 1680 x 1760 per eye, 72 Hz, the headset's own GPU time (13.9 ms a frame
available). `scripts/quest-playground-bench.ps1 -Runs 2`: the scenes in turn, a fixed view from the spawn point.

| Case | Playground | Playground 2 |
| --- | --- | --- |
| Cached surface textures (the default), spawn view | 9.16 ms, 72 FPS | 11.15 ms, 72 FPS |
| Cached surface textures, sky view | 8.69 ms, 72 FPS | 10.98 ms, 72 FPS |
| Per pixel surfaces, spawn view | 16.09 ms, 55 FPS | 11.13 ms, 72 FPS |
| Per pixel surfaces, sky view | 14.78 ms, 62 FPS | 10.98 ms, 72 FPS |
| App memory (PSS), two runs | 876 and 883 MB | 1121 and 1101 MB |
| of which graphics | 275 MB | 368 MB |

Playground 2's surfaces read Baked GI, and such surfaces never change to cached textures (`DynamicSurface`), so it is per
pixel in both rows: the setting does nothing there, and its textures stay at 1.3 MiB against Playground's 25.3 MiB.
Shadow cascades (one against four) and render scale (100 to 85 %) held 72 FPS in both scenes.

In the smoke tour (`scripts/quest-smoke.ps1`, each scene's own start view) the GPU times were: Playground 2 8.5 ms,
Playground 8.2 ms, the Rooms sample with Baked GI 8.9 ms and with Traced Surface GI 11.1 ms, all at 72 FPS. The compose
pass was not measured by itself on the headset.
