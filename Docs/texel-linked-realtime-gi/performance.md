# Texel Linked Realtime GI: measured performance

Measurements of the package, oldest first. The design is in [design.md](design.md); costs expected before anything was
measured are there too.

## 2026-12-17 18:55: the bake's rays on the GPU (step 2)

Dev laptop: AMD Ryzen AI 7 PRO 350 with its integrated Radeon 860M, 30 GB, Direct3D 12, Unity 6000.7.0f1, in the Editor.
`scripts/TexelLinkedGiBakeTime.cs`: copies of the Rooms sample side by side, 20 m apart, baked at 4,096 rays a texel without
writing anything. The rays are correlated multi-jittered, offset as Wächter and Binder, in coordinates relative to the
volume. Tracing is the GPU's dispatches and the records read back, 16 bytes a ray, in slices sized to about 100 ms; the rest
of the bake is still the CPU's, turning every ray's record into links.

| Scene | Triangles | Texels | Rays | Traced on | Tracing | Bake in all |
| --- | --- | --- | --- | --- | --- | --- |
| 1 copy (reference) | 1,476 | 11,838 | 48.5 million | CPU | | 12.0 s |
| 1 copy | 1,476 | 11,838 | 48.5 million | GPU | 0.68 s, 71 million a second | 6.2 s |
| 3 copies | 4,428 | 35,136 | 143.9 million | GPU | 2.27 s, 64 million a second | 19.6 s |
| 4 copies | 5,904 | 46,975 | 192.4 million | GPU | 3.25 s, 59 million a second | 25.5 s |

The one copy on the GPU, measured twice: 0.73 s and 0.68 s tracing. With its records 20 bytes a ray, turned into structures
on one thread, it took 2.6 s: the GPU's dispatches took 10 to 20 ms a slice of 2 million rays, and the rest was reading and
converting. The sample as it is saved (1,024 rays a texel, 12.1 million rays) bakes in 2.8 s, against 4.4 s on the CPU's
tree in step 1.

Step 2's target is met: 192 million rays, more than Playground 2's 184 million, trace in 3.25 s, under 5 s. The bake in all
is not: most of its 25.5 s is the CPU reading the records, which step 3 moves to the GPU. Not measured: the GPU's time alone,
a discrete GPU.
