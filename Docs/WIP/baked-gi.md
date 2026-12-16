# Baked GI improvement plan

Keep one surface owner from authoring through shading. Prefer extra bake work over per-frame cost.
Start with [the outstanding validation cases](baked-gi-verification.md#remaining-checks).
The task numbers preserve the original IDs. Work down the file. The rendering plan owns
runtime memory, update scheduling and shading. The [indoor plan](indoor-lighting.md) owns
optional new lighting features. Do not change runtime defaults to perform an offline experiment.

Read [current behavior](../baked-gi/design.md), [authoring](../GUIDE.md#baked-gi-rooms-and-portals)
and the [performance log](../baked-gi/performance.md). Paths below are relative to
[packages/baked-gi](../../packages/baked-gi/). Follow the repository build and test commands in
[verification](baked-gi-verification.md). Commit each independently verified change separately.
Check a box only when its tests pass. Mark rejected experiments with the evidence and keep the reference path.

## Phase 1 — Correctness

### 1. Generated room submission

- [x] (Grouped per room and material, [measured](../baked-gi/performance.md#2026-12-16--generated-room-faces-grouped-by-material); draw calls and Quest not measured. Playground2 and the committed cabin prefab keep separate quads until rebuilt.) Profile renderer submission on identical layouts before batching. Group only by compatible room, material and renderer settings. Preserve independent chart islands, normals, texture coordinates, colliders and door anchors. Run RoomShellCheck before changing grouping. Its one-chart-per-renderer assertion and face-name checks assume separate quads. Before testing batching, assert ownership and coverage per chart using sample positions, retaining the zero-cut requirement. Compare frame time, draw calls, mesh memory and cut count. Keep the original grouping if it wins.

### 2. Standalone chart comparison

- [x] (Both pass, shared is no worse, defaults unchanged: [measured](../baked-gi/performance.md#2026-12-16--one-floor-mesh-across-rooms-or-one-per-room). Player load and captures are left to the release checks.) Before changing defaults, compare shared and separate floor meshes in a larger standalone scene with fitted surfaces. Check both wall faces, UV continuity, triangle coverage and padding. Record mesh bytes and load cost.

## Phase 2 — Editor workflow

### 4. Dedicated offline solver

- [x] ([Stages and passes are logged](../baked-gi/performance.md#2026-12-16--full-reference-bakes) after each bake; GPU cost is under the command buffers' marker names.) **Instrument first.** Reuse Work.Begin and Work.Times in Editor/BakedGiBuilder.cs for the geometry breakdown. In BakedGiBaker.cs time planning, each source and door state, settling, harvest, readback waits, packing and writes. Include BakedGiMaskBaker.cs buffer reads. Separate CPU elapsed time from GPU markers. Avoid double-counting nested stages.
- [ ] (Shown in the Source view and the volume, kept under Library by bake hash. Tested: attribution, missing and stale text; the source view runs without errors and leaves the scene clean. Not checked by eye, and Shift-click picking not tried.) **Show measured source costs (step 3).** Connect the new timings to Editor/BakedGiInspection.cs and BakedGiVolumeEditor.cs. Key by bake and source identity. Show unavailable or stale when missing. Check picking and repaint keep the scene clean. Keep variant counts separate from elapsed time.
- [ ] (Rooms, Playground2, an 8-room chain and 32 rooms captured with `scripts/BakeReference.cs`; 64 skipped by the size limit. Peak memory is not measured. Bakes of one scene are now [byte for byte the same](../baked-gi/performance.md#2026-12-16--why-two-bakes-differed), so step 5 can compare them.) **Capture references.** Use Rooms and Playground2, then the 8, 32 and 64 room fixtures. Record source count, passes, variant histogram, occupied blocks, transferred bytes, peak memory and timings. Save decoded light blocks, probes and mask tiles from a full bake with fixed settings. Preserve one complete reference for step 5.
- [ ] (Deferred on evidence: engine setup, all that reuse could save, is 1.5 s of 53 s on Playground2 and 4 s of 244 s on an 8-room chain, against resetting the engine's state by hand. The pass mask for sky and emission is not done.) **Reuse immutable inputs.** Trace BeginPass and Step into Editor/Engine/BakedGiRuntime.cs. Allocate geometry once per job and clear only mutable per-pass buffers. Preserve existing lamp filtering. Replace unconditional SkyMask inclusion with an explicit pass mask. Include sky and emission only when requested. Verify tracing counters for a lamp-only pass. Run A, B, A to catch stale state and compare both A outputs with isolated A.
- [x] (The first source of a pass finishes the fades, each later one is composed once; [same bytes](../baked-gi/performance.md#2026-12-16--one-resolve-per-source).) **Resolve once.** Replace progressive display fades in the offline path with a deterministic final resolve after convergence. Compare all stored layers, room SH and masks to the reference. Keep existing convergence criteria and cancellation points.
- [ ] (Deferred on evidence: readback wait is 1.7 s of a 53 s Playground2 bake, so GPU packing can save little time; it would still cut the 750 MB read back.) (Light is now read back in its 4-byte words, [measured](../baked-gi/performance.md#2026-12-16--light-read-back-as-words-unpacking-without-powers). GPU packing of occupied blocks and in-flight readbacks remain.) **Bound transfers.** Pack occupied blocks on GPU in stable order. Start with two in-flight readbacks and cap bytes. Track job and pass identity through callbacks. Drain or discard cancelled results before releasing resources. Compare decoded values and wall time before raising concurrency.
- [x] (The new file replaces the old in one step after it reads back, a failed readback stops the bake, and stopping part way leaves the next bake unchanged. The CPU work runs on other threads; the longest freeze on Playground2 is [1.1 s](../baked-gi/performance.md#2026-12-16--editor-freezes-during-a-bake), at the end.) **Protect the last good bake.** Cancel during tracing, readback and writing. Check Editor responsiveness, buffer release and successful restart. Install output only after all passes validate. Require unchanged decoded output for exact changes, or document and review numerical differences before replacing the reference.

### 5. Incremental baking

- [x] (**Preview Changes** lists sources, door states and lamps to retrace; which doors matter is known only once a changed source is traced, and mask blocks are not counted.) Extend the existing StaleReasons display in BakedGiVolumeEditor with a dry run listing affected stages, sources and mask blocks. Build stable keys from geometry, reflectance, solver version, settings, source identity and door dependencies. Keep intermediate responses under Library. Missing, corrupt or incompatible entries fall back to a clean bake.
- [x] ([Measured](../baked-gi/performance.md#2026-12-16--bake-changes). Kept per source and door state, and per mask tile and lamp, which a test showed to be exact.) Implement the rules below in the job planner before exposing **Bake Changes**. Use the existing full bake as the reference and route both paths through the existing Cancel control. Count traces, mask rebuilds and reused responses. Preserve a forced clean path.
- [x] (Cases: nothing changed, colour and intensity, moved, added and deleted lamp, moved door, stop and retry, damage and another build, which is what rebuilt geometry is. Each compares whole bakes with a full one.) Add one EditMode case per row. Apply the edit to the same starting scene, run both modes and compare decoded layers, probe SH, door variants and mask rankings. Include cancellation followed by retry. An unchanged warm bake must dispatch zero traces.

| Edit | Expected work |
|---|---|
| No input change, enabled state, weather, clock or current openness | Reuse responses. Runtime values may change. |
| Fixed lamp intensity or color | Update stored strength if unit responses remain valid. Recheck mask rankings. |
| Add or move a lamp | Trace that source and affected door states. Recompute affected masks including displaced lamps. |
| Delete a lamp | Drop its responses, remap references and rerank four slots per affected block. |
| Change door geometry or connections | Recompute affected dependencies and joint states. Fall back to full if reachability is uncertain. |
| Geometry, reflectance or solver changes | Invalidate all potentially affected indirect paths. Use full rebuild until narrower bounds are proven. |

## Phase 3 — Runtime and storage

### 7. Room-local storage

- [x] Prototype stable room, chart and block IDs in the writer and reader. Group lighting, probes and masks into addressable chunks while retaining shared atlases. Reorder unrelated rooms and verify untouched chunks retain their IDs and decoded values.
  Done as an offline prototype ([design](../baked-gi/design.md#room-chunks), [sizes](../baked-gi/performance.md#2026-12-16--room-chunks-prototype)):
  `BakedGiChunks` splits and joins a bake, byte for byte. Listing rooms in another order keeps every ID; the chart cutting
  now takes room boxes by position so that the light stays too. Hierarchy reorders repack the atlas, so block IDs change.
  Open for the next step: the index holds AO and UVs of all rooms, the exterior chunk is half of Playground2's bake, and
  no reader in the player loads chunks.
- [x] Load and evict adjacent chunks at a doorway. Compare draw calls, seam captures, peak bytes and transition stalls with full residency. Keep full residency if streaming introduces visible gaps.
  Rejected: full residency stays ([measured](../baked-gi/performance.md#2026-12-16--room-chunk-residency-at-doorways)). Neighbour residency leaves
  black rooms beyond doorways. Residency by what the openings let the camera see was not tried; it would need the atlases split
  too before it saved much on the GPU.

### 8. Memory

Follow [R1](rendering-performance.md#r1-baked-gi-loading-and-residency) and [R2](rendering-performance.md#r2-contact-occlusion) for upload staging, mask tiles, sparse AO and recovery tests. Track completion there.

Done on 2026-12-16: fixed mask tiles, occlusion pages, deferred masks, dropped upload arrays and recovery from a lost
texture. Open there: bounded staging chunks, player memory peaks, lost buffers and GPU time on Quest.

### 9. Runtime updates

Follow [R4](rendering-performance.md#r4-baked-gi-runtime-work) for reader registration, dirty work, reflection normalization and shadows. Track completion there.

Done on 2026-12-16: the probe reader pass and idle mask scans. Open there: reflection normalization and shadow profiling,
which need GPU timing on Quest, and a player trace.

### 10. Bake storage

- [ ] Reproduce the [storage experiments](../baked-gi/performance.md#lossless-file-tests) on current bakes. Compare plain Deflate and Brotli with the lossless predictor on Quest, desktop and WebGPU. Check decoder availability and stream into final arrays where possible. Version the container in Runtime/BakedGiBake.cs. Retain the old reader and reject truncated payloads before allocating large buffers.
  Progress 2026-12-16: the bake is packed with Deflate and read as it decompresses ([measured](../baked-gi/performance.md#2026-12-16--packed-bakes)).
  Open: decoder and decode time on Quest and WebGPU.
- [ ] Verify exact round trips and compare packed build bytes, decode latency and peak temporary memory. Evaluate adaptive resolution, shared chroma, linked lights, fewer sky directions and reduced precision one at a time only after defining image error limits. Keep exact mode available.
  Done for the container: exact round trips. Open: packed build bytes and peak memory in a player. The lossy reductions were
  not evaluated, as they wait for image error limits.

#### Storage experiment options

| Approach | How it would work | Main constraint or test |
|---|---|---|
| Adaptive block resolution | Bake full resolution, then try black, constant, bilinear corners, 4 × 4 and 8 × 8 representations. At four bytes per sample they cost 0, 4, 16, 64 and 256 bytes plus tags before compression. Pick the smallest passing an error bound. | Start with expansion at load. Keep AO and masks separate. Check filtering across blocks, room boundaries and final composed light over several source and door states. |

| Linked lamps | Bake one indirect layer for lamps with fixed relative strengths that always switch together. Keep direct lights and mask identities separate. | Provide explicit groups. Do not combine independent lights. Check per-room pruning, overlapping masks and switch behavior. |
| Shared block color | Store a four-byte reference color plus 64 one-byte intensities, about 68 bytes per block before tags. Fall back to RGB for colored gradients. | Compare against the already compressed reference. Test saturated lights, mixed materials and dim regions. |

## Phase 4 — Scalability experiments

### 11. Door interactions

- [x] Bake a junction with three to five doors and a chain of doors. Enumerate every binary combination, including jointly closed doors missed by single-door tests. Record exact costs and compare intermediate openness.
- [ ] Test lossless signed residuals decoded before composition because packed light is unsigned. Compare a base plus signed single-door deltas, then significant pairs and higher orders. Measure stored bytes, planning time, update time and HDR error. Use exact variants for any part exceeding the agreed limit or leaking across a closed door.
  Done 2026-12-16 ([measured](../baked-gi/performance.md#2026-12-16--door-combinations)): residuals rejected (4–12 % smaller);
  all-open plus single-door changes is close to exact but not adopted. Open: an accepted error limit, a rendered comparison,
  GPU update time, and exact variants for parts over the limit.

### 12. Portal transport research

- [x] Retain exact local responses. Prototype directional transfer for secondary bounces through one opening, then chains and cycles. Compare against full tracing at several bounce counts and check energy, contrast, leak boundaries, bake time and per-frame graph cost.
  **Not adopted** (2026-12-16): portals converge to full tracing only at resolutions whose graph is too costly. Numbers in
  [performance.md](../baked-gi/performance.md), "Portal transport prototype"; the reference path stays. Test:
  `BakedGiPortalExperiment` (explicit).
- [ ] Record the adoption decision. Finish the [release checks](baked-gi-verification.md#release-checks), update only the shipped behavior in the design, retain measurements and tests, remove temporary links and delete both WIP files.
