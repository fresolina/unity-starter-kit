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
