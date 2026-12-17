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

## 2026-12-17 21:28: filtered links, the filter on the GPU, the bake in the Editor's updates (step 3)

Dev laptop as above. `scripts/TexelLinkedGiBakeTime.cs`, now run in the Editor's updates, at 4,096 rays a texel; links held to
64 a texel. "GPU" is the dispatches of the trace and filter kernel with their results read back; "worker time" adds up the
time slices took on the CPU's worker threads (half its cores), merging candidates and holding them to the budget.

| Scene | Texels | Rays | GPU | Bake in all | Slowest stages |
| --- | --- | --- | --- | --- | --- |
| 1 copy | 11,838 | 48.5 million | 0.54 s | 3.2 s | links 1.84 s (worker time 2.33 s), buried sample points 0.62 s, texels 0.35 s |
| 3 copies | 35,136 | 143.9 million | 2.34 s | 10.6 s | links 6.46 s (worker time 7.60 s), buried sample points 2.14 s, texels 1.24 s |

Before the budget coarsened its links in batches, one at a time through a sorted set, the one copy took 5.8 s, 7.16 s of
it worker time; before the filter moved to the GPU, every ray's record came back to the CPU and the one copy took 6.2 s,
four copies 25.5 s (step 2, above). The Rooms sample, saved at 4,096 rays, bakes in 4.1 s with the Editor responsive
throughout. Step 4's targets, the clone under 5 s and three copies under 15 s, are met. Three copies hold 35,136 texels and
about 15,000 nodes; four would pass the 65,535 a volume holds until step 4 numbers nodes per room.

Links against the light along four times the rays (`TexelLinkedGiLinkError`, 56 s in the Editor's updates): a flashlight in
each of the Rooms sample's seven rooms, the error of its first bounce, the mean over rooms and the worst room.

| Budget | Smoothing | Links a texel | Error | Worst room |
| --- | --- | --- | --- | --- |
| no links | none | | 3.2 % | 3.7 % (Room 1) |
| 64 | 0.5 | 32.1 | 16.3 % | 19.6 % (Room 1) |
| 64 | 1 | 31.0 | 16.3 % | 19.3 % (Room 1) |
| 64 | 2 | 30.6 | 16.2 % | 19.0 % (Room 1) |
| 64 | 4 | 28.9 | 15.9 % | 19.0 % (Room 1) |
| 32 | 0.5 | 16.3 | 38.1 % | 59.1 % (Room 4) |
| 32 | 1 | 16.0 | 38.2 % | 58.6 % (Room 4) |
| 32 | 2 | 15.7 | 37.9 % | 59.4 % (Room 4) |
| 32 | 4 | 15.6 | 38.0 % | 59.7 % (Room 4) |
| 16 | 0.5 | 8.2 | 68.9 % | 85.4 % (Room 1) |
| 16 | 1 | 8.2 | 69.0 % | 85.4 % (Room 1) |
| 16 | 2 | 8.0 | 69.2 % | 85.3 % (Room 1) |
| 16 | 4 | 7.9 | 69.0 % | 85.3 % (Room 1) |

The rays' own noise is 3.2 %: the rest is the budget's coarsening, as the smoothing changes little. At a budget of 64, about
31 links a texel on average, the error is 16 %, short of step 3's 15 % at 32 links; a budget of 32 leaves 16 links on average
and 38 %. Not measured: the light on screen, Quest.

## 2026-12-17 21:45: step 4, the data format and probe sites

The bake with step 4's additions: the GPU's candidates compacted before they are read back, the probe sites (2,048 rays
each on the CPU, links with their directions, the sky, a 16 × 16 map of how far each sees), the room hashes, and the data
packed with deflate. Measured with `scripts/TexelLinkedGiBakeTime.cs` in the Editor's updates, 4,096 rays a texel, a budget of 64.
AMD Radeon 860M, Ryzen AI 7 PRO 350.

| Copies | Texels | Probe sites | GPU, dispatch to read back | Read back | Bake | Longest Editor update | Largest stages |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 1 | 11,838 | 222 | 0.80 s | 28 MB | 3.3 s | 0.18 s | links 1.54 s (worker time 1.88 s), buried sample points 0.72 s, probes and writing 0.50 s |
| 3 | 35,136 | 666 | 2.78 s | 89 MB | 10.8 s | 0.24 s | links 5.25 s (worker time 6.37 s), buried sample points 2.41 s, probes and writing 1.49 s |

Against step 3's entry above (3.2 s and 10.6 s), the probes add about 0.5 s a copy and the bake's time is otherwise the same.
Step 4's targets are met: the clone under 5 s, three copies under 15 s with under 200 MB read back, no Editor update over
0.5 s. The Rooms sample's data packs to 2.3 MB. A node is now a 20-bit index on the GPU, up to 1,048,575 a volume, so
more copies fit. Not measured: the bytes read back before the candidates were compacted, the file's size before packing.

## 2026-12-17 22:40: contact occlusion's pages (step 16)

The Rooms sample baked with contact occlusion at its default radius of 12 cm (4,096 rays a texel, 256 rays a subsample, 8 ×
8 subsamples a texel): occlusion on 5,579 of the light texture's 256 × 188 pixels, padding included, kept in 343 pages of
34 × 34 bytes, 387 KB on the GPU, against 752 KB for the dense texture of 4 × 4 values a pixel. The bake took 3.9 s in
all, against 3.3 s without it in the entry above. Not measured: its cost per pixel, on the laptop or on Quest (step 13).
