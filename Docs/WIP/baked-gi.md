# Baked GI improvement plan

Keep one surface owner from authoring through shading. Prefer extra bake work over per-frame cost.
Start with the two cache correctness tasks in [step 5](#5-incremental-baking), then [the outstanding validation cases](baked-gi-verification.md#remaining-checks).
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

- [x] Group generated faces by room and material. Check chart coverage and zero cuts with RoomShellCheck. Compare [Editor measurements](../baked-gi/performance.md#2026-12-16--generated-room-faces-grouped-by-material) on matching layouts. Existing prefabs keep separate quads until rebuilt.

### 2. Standalone chart comparison

- [x] Compare shared and separate floor meshes in the [Editor fixture](../baked-gi/performance.md#2026-12-16--one-floor-mesh-across-rooms-or-one-per-room). Both passed. Keep defaults unchanged pending [player validation](baked-gi-verification.md#release-checks).

## Phase 2 — Editor workflow

### 4. Dedicated offline solver

- [x] ([Stages and passes are logged](../baked-gi/performance.md#2026-12-16--full-reference-bakes) after each bake; GPU cost is under the command buffers' marker names.) **Instrument first.** Reuse Work.Begin and Work.Times in Editor/BakedGiBuilder.cs for the geometry breakdown. In BakedGiBaker.cs time planning, each source and door state, settling, harvest, readback waits, packing and writes. Include BakedGiMaskBaker.cs buffer reads. Separate CPU elapsed time from GPU markers. Avoid double-counting nested stages.
- [ ] (Shown in the Source view and the volume, kept under Library by bake hash. Tested: attribution, missing and stale text; the source view runs without errors and leaves the scene clean. Not checked by eye, and Shift-click picking not tried.) **Show measured source costs (step 3).** Connect the new timings to Editor/BakedGiInspection.cs and BakedGiVolumeEditor.cs. Key by bake and source identity. Show unavailable or stale when missing. Check picking and repaint keep the scene clean. Keep variant counts separate from elapsed time.
- [ ] (Rooms, Playground2, an 8-room chain and 32 rooms captured with `scripts/BakeReference.cs`; 64 skipped by the size limit. Peak memory is not measured. Bakes of one scene are now [byte for byte the same](../baked-gi/performance.md#2026-12-16--why-two-bakes-differed), so step 5 can compare them.) **Capture references.** Use Rooms and Playground2, then the 8, 32 and 64 room fixtures. Record source count, passes, variant histogram, occupied blocks, transferred bytes, peak memory and timings. Save decoded light blocks, probes and mask tiles from a full bake with fixed settings. Preserve one complete reference for step 5.
- [ ] (Deferred on evidence: engine setup, all that reuse could save, is 1.5 s of 53 s on Playground2 and 4 s of 244 s on an 8-room chain, against resetting the engine's state by hand. The pass mask for sky and emission is not done.) **Reuse immutable inputs.** Trace BeginPass and Step into Editor/Engine/BakedGiRuntime.cs. Allocate geometry once per job and clear only mutable per-pass buffers. Preserve existing lamp filtering. Replace unconditional SkyMask inclusion with an explicit pass mask. Include sky and emission only when requested. Verify tracing counters for a lamp-only pass. Run A, B, A to catch stale state and compare both A outputs with isolated A.
- [x] (The first source of a pass finishes the fades, each later one is composed once; [same bytes](../baked-gi/performance.md#2026-12-16--one-resolve-per-source).) **Resolve once.** Replace progressive display fades in the offline path with a deterministic final resolve after convergence. Compare all stored layers, room SH and masks to the reference. Keep existing convergence criteria and cancellation points.
- [ ] (Deferred on evidence: readback wait is 1.7 s of a 53 s Playground2 bake, so GPU packing can save little time; it would still cut the 750 MB read back.) (Light is now read back in its 4-byte words, [measured](../baked-gi/performance.md#2026-12-16--light-read-back-as-words-unpacking-without-powers). GPU packing of occupied blocks and in-flight readbacks remain.) **Bound transfers.** Pack occupied blocks on GPU in stable order. Start with two in-flight readbacks and cap bytes. Track job and pass identity through callbacks. Drain or discard cancelled results before releasing resources. Compare decoded values and wall time before raising concurrency.
- [x] Validate packed output before atomic replacement. Test a locked destination and a stopped in-memory bake followed by a clean retry. The longest [Editor pause](../baked-gi/performance.md#2026-12-16--editor-freezes-during-a-bake) remains at finalization.
- [ ] **Verify asynchronous cancellation.** Cancel the Editor job during tracing, pending readback and background packing. Assert no late write or leaked buffer, unchanged previous files and a byte-identical retry. Define the last cancellable point before synchronous replacement.

### 5. Incremental baking

- [ ] **Invalidate responses on solver changes.** In [GlobalKey](../../packages/baked-gi/Editor/BakedGiBakeCache.cs) resolve the assembly's package via PackageInfo.FindForAssembly and resolvedPath. The demo's file dependency lives outside project-demo/Packages, so the current Directory.Exists filter silently hashes zero sources. Hash sorted relative paths and length-delimited contents, bump the key version and disable reuse if inputs are missing. Test the demo layout and an embedded package. A solver or include edit must invalidate a warm cache even when geometry is unchanged.
- [ ] **Keep one input snapshot per job.** [Start and NewJob](../../packages/baked-gi/Editor/BakedGiBaker.cs) key the original build and sources, but BeginPass reads live settings and Finish hashes the current BuiltData and reads live lamps. Capture the build identity, bytes hash, settings, lamp and door inputs and target path at start. Use those inputs throughout. Abort on incompatible edits before publishing either file, including edits during background packing. Test a moved lamp, changed ray count and swapped build mid-job. Preserve both prior files and compare the retry with a clean bake.

- [x] Show planned sources, door states and lamps in Preview Changes. Store responses under Library and reject entries with a mismatched key or checksum.
- [ ] **Finish Preview Changes.** Report affected stages and mask blocks using the same planning path as Bake Changes. Label counts that need tracing as unknown. Compare predicted and actual work for an unchanged bake and a moved lamp.
- [x] ([Measured](../baked-gi/performance.md#2026-12-16--bake-changes). Kept per source and door state, and per mask tile and lamp, which a test showed to be exact.) Implement the rules below in the job planner before exposing **Bake Changes**. Use the existing full bake as the reference and route both paths through the existing Cancel control. Count traces, mask rebuilds and reused responses. Preserve a forced clean path.
- [x] Compare in-memory incremental and clean bakes for unchanged inputs, lamp colour and door movement. Check cancellation, corruption and a different supplied global key.
- [ ] Revalidate moving, adding and deleting lamps against clean bakes after [splitting the timed-out test](baked-gi-verification.md#remaining-checks). Check that moving one lamp reuses unaffected responses, adding traces the new source and deleting retraces nothing.
- [ ] **Exercise production keys.** The current tests supply a constant key. Run the disk cache through Start and Finish across Editor reloads. Change actual geometry, reflectance, portal connections and ray count separately. Check a full retrace and equality with a clean bake. For enable state, weather, clock and openness changes, require identical output with zero traces.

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

- [x] Prototype stable room, chart and block IDs in the writer and reader. Group lighting, probes and masks into addressable chunks while retaining shared atlases. Reorder the room list without changing hierarchy and verify untouched chunks retain their IDs and decoded values.
  Done as an offline prototype ([design](../baked-gi/design.md#room-chunks), [sizes](../baked-gi/performance.md#2026-12-16--room-chunks-prototype)):
  `BakedGiChunks` splits and joins a bake, byte for byte. Listing rooms in another order keeps every ID; the chart cutting
  now takes room boxes by position so that the light stays too. Hierarchy reorders repack the atlas, so block IDs change.
  The index holds AO and UVs of all rooms, the exterior chunk is half of Playground2's bake, and
  no reader in the player loads chunks.
- [x] Compare simulated room residency with full residency in Editor captures. Measure reconstruction time and payload sizes. Reject on visible gaps before adding file streaming. Draw calls and player I/O stalls remain unknown.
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

- [ ] Use the current streaming Deflate reader as the baseline. Compare Brotli and the [lossless predictor](../baked-gi/performance.md#lossless-file-tests) on desktop, Quest and WebGPU. Verify decoder availability, legacy reads and exact output on each target.
  Progress 2026-12-16: the bake is packed with Deflate and read as it decompresses ([measured](../baked-gi/performance.md#2026-12-16--packed-bakes)).
  Open: decoder and decode time on Quest and WebGPU.
- [ ] Compare packed build bytes, decode latency and peak temporary memory. Evaluate adaptive resolution, shared chroma, linked lights, fewer sky directions and reduced precision one at a time only after defining image error limits. Keep exact mode available.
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
- [ ] Before considering the single-door approximation, set an HDR error limit. Render the junction halfway open and inspect the dark pixels behind the door slab. Compare planning and GPU update time to exact variants. Keep exact responses wherever the limit or closed-door isolation fails.
  Done 2026-12-16 ([measured](../baked-gi/performance.md#2026-12-16--door-combinations)): residuals rejected (4–12 % smaller);
  all-open plus single-door changes is close to exact but not adopted. Open: an accepted error limit, a rendered comparison,
  GPU update time, and exact variants for parts over the limit.

### 12. Portal transport research

- [x] Compare the CPU portal prototype against full tracing for one opening, chains and loops. Record bounce cost, energy, contrast and leakage. Reject on accuracy before investing in runtime GPU integration.
  **Not adopted** (2026-12-16): the tested resolutions still exceeded the reference error. GPU cost was not measured. Numbers in
  [performance.md](../baked-gi/performance.md), "Portal transport prototype"; the reference path stays. Test:
  `BakedGiPortalExperiment` (explicit).
- [ ] Finish the [release checks](baked-gi-verification.md#release-checks), update only the shipped behavior in the design, retain measurements and tests, remove temporary links and delete both WIP files.
