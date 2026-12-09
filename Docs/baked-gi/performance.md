# Baked GI: performance log

Entries by date, oldest first. The dev laptop's GPU timings drift up to 2x within a session; compare versions interleaved.

## 2026-12-09, the Rooms sample (60 receivers, 7 rooms, 2 switches, 3 baked lights), first working version

| Step | Result |
| --- | --- |
| Build Geometry | 26 s (rooms 7.3 s, buried sample points 6.3 s, refined pixels 7.2 s); 7.8 MB, Editor only |
| Bake | 16.6 s, 1087 M rays at 16,384 per texel, 4 door states; 8 layers in 9 images of 512 x 1244 |
| Bake asset | 23.6 MB (a player holds this and nothing of the built geometry) |

The runtime compose pass and a lit frame are not measured yet.
