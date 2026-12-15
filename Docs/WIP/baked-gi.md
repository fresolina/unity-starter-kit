# Baked GI improvement plan

Keep one surface owner from authoring through shading. Prefer extra bake work over per-frame cost.
Numbers are stable task IDs. Follow the sections in file order. Start with the open validation cases
in [verification](baked-gi-verification.md), then instrument step 4 before changing the solver.

Read [current behavior](../baked-gi/design.md), [authoring](../GUIDE.md#baked-gi-rooms-and-portals)
and the [performance log](../baked-gi/performance.md). Paths below are relative to
[packages/baked-gi](../../packages/baked-gi/). Follow the repository build and test commands in
[verification](baked-gi-verification.md). Commit each independently verified change separately.
Check a box only when its tests pass. Mark rejected experiments with the evidence and keep the reference path.

## Phase 1 — Correctness

### 3. Inspect and validate ownership

- [x] Show room, chart, exterior, density, conflicts, portal direction and picked samples in the Scene view.
- [x] Inspect individual source responses, mask channels, door dependencies and stored variant counts.
- [ ] Run the open checks in [verification](baked-gi-verification.md#remaining-checks). Diagnose gaps separately from wrong ownership, filtering and direct shadow leaks. Keep uncertain cases visible. Never assign exterior just to remove a warning.
- [ ] After step 4 instrumentation, connect measured source timings to Editor/BakedGiInspection.cs and BakedGiVolumeEditor.cs. Key by the matching bake and source identity. Show unavailable or stale when missing. Check picking and repaint do not dirty the scene or run in a player.

### 1. Explicit rooms and portals

- [x] Resolve authored room references and connected extensions in Editor/BakedGiAuthoring.cs, independent of names. Validate disjoint interiors, axis alignment, dimensions, portal direction and endpoints. Support permanent passages, doors and exterior.
- [x] Use that layout for lighting, masks, door sides, probes and moving readers. Keep automatic discovery when the explicit list is empty. The [Rooms sample](../../packages/baked-gi/Samples~/Rooms/Rooms.unity) opts in.
- [x] Generate explicit layouts and independent interior, exterior and reveal quads in the demo's [RoomShellEditor](../../project-demo/Assets/Demo/Editor/RoomShellEditor.cs).
- [ ] Profile renderer submission on identical layouts before batching. Group only by compatible room, material and renderer settings. Preserve independent chart islands, normals, texture coordinates, colliders and door anchors. Run RoomShellCheck and compare frame time, draw calls, mesh memory and cut count. Keep the original grouping if it wins.

### 2. Room-owned lighting charts

- [x] Split cross-room triangles before rasterization in Editor/BakedGiChartSplitter.cs. Use chart ownership for refinement, padding and sampling. Keep the original mesh intact and report affected receivers.
- [x] Move cut topology out of the player bake. Editor/BakedGiSceneMeshes.cs installs meshes in player scene copies after texture fitting. Verify submeshes, colors and fitted UVs.
- [ ] Before changing defaults, compare shared and separate floor meshes in a larger standalone scene with fitted surfaces. Check both wall faces, UV continuity, triangle coverage and padding. Record mesh bytes and load cost.

## Phase 2 — Editor workflow

### 6. Editor-only generated asset cache

- [x] Cache immutable bake and geometry inputs by revision. Reconstruct missing or damaged cut data in Library/BakedGI. Bind generated meshes and streams only while rendering and restore authored values.
- [x] Validate saves, cancellation, Play transitions, Prefab Mode, reload, invalidation and a player build without the directory. Reuse unchanged CPU inputs across Play. Dynamic Textures owns its own fit cache.

### 4. Dedicated offline solver

- [ ] **Instrument first.** Trace Editor/BakedGiBuilder.cs Gather, Prepare, room assignment, chart work, occlusion and Finish. In BakedGiBaker.cs time planning, each source and door state, settling, harvest, readback waits, packing and writes. Include BakedGiMaskBaker.cs buffer reads. Separate CPU elapsed time from GPU markers. Avoid double-counting nested stages.
- [ ] **Capture references.** Use Rooms and Playground2, then the 8, 32 and 64 room fixtures. Record source count, passes, variant histogram, occupied blocks, transferred bytes, peak memory and timings. Save decoded light blocks, probes and mask tiles from a full bake with fixed settings. Preserve one complete reference for step 5.
- [ ] **Reuse immutable inputs.** Trace BeginPass and Step into Editor/Engine/BakedGiRuntime.cs. Allocate geometry once per job and clear only mutable per-pass buffers. Pass an explicit active-source mask including sky and emission. Run A, B, A to catch stale state and compare both A outputs with isolated A.
- [ ] **Resolve once.** Replace progressive display fades in the offline path with a deterministic final resolve after convergence. Compare all stored layers, room SH and masks to the reference. Keep existing convergence criteria and cancellation points.
- [ ] **Bound transfers.** Pack occupied blocks on GPU in stable order. Start with two in-flight readbacks and cap bytes. Track job and pass identity through callbacks. Drain or discard cancelled results before releasing resources. Compare decoded values and wall time before raising concurrency.
- [ ] **Protect the last good bake.** Cancel during tracing, readback and writing. Check Editor responsiveness, buffer release and successful restart. Install output only after all passes validate. Require unchanged decoded output for exact changes, or document and review numerical differences before replacing the reference.

### 5. Incremental baking

- [ ] Add a dry-run invalidation report in BakedGiVolumeEditor. Build stable keys from geometry, reflectance, solver version, settings, source identity and door dependencies. Keep intermediate responses under Library. Missing, corrupt or incompatible entries fall back to a clean bake.
- [ ] Implement the rules below in the job planner before exposing **Bake Changes**, **Full Rebuild** and **Cancel**. Count traces, mask rebuilds and reused responses. Preserve a forced clean path.
- [ ] Add one EditMode case per row. Apply the edit to the same starting scene, run both modes and compare decoded layers, probe SH, door variants and mask rankings. Include cancellation followed by retry. An unchanged warm bake must dispatch zero traces.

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

- [ ] Prototype stable room, chart and block IDs in the writer and reader. Group lighting, probes and masks into addressable chunks while retaining shared atlases. Reorder unrelated rooms and verify untouched chunks retain their IDs and decoded values.
- [ ] Load and evict adjacent chunks at a doorway. Compare draw calls, seam captures, peak bytes and transition stalls with full residency. Keep full residency if streaming introduces visible gaps.

### 8. Memory

Follow [R1](rendering-performance.md#r1-baked-gi-loading-and-residency) and [R2](rendering-performance.md#r2-contact-occlusion) for upload staging, mask tiles, sparse AO and recovery tests. Track completion there.

### 9. Runtime updates

Follow [R4](rendering-performance.md#r4-baked-gi-runtime-work) for reader registration, dirty work, reflection normalization and shadows. Track completion there.

### 10. Bake storage

- [ ] Reproduce the [storage experiments](../baked-gi/performance.md#lossless-file-tests) on current bakes. Compare plain Deflate and Brotli with the lossless predictor on Quest, desktop and WebGPU. Check decoder availability and stream into final arrays where possible. Version the container in Runtime/BakedGiBake.cs. Retain the old reader and reject truncated payloads before allocating large buffers.
- [ ] Verify exact round trips and compare packed build bytes, decode latency and peak temporary memory. Evaluate adaptive resolution, shared chroma, linked lights, fewer sky directions and reduced precision one at a time only after defining image error limits. Keep exact mode available.

#### Storage experiment options

| Approach | How it would work | Main constraint or test |
|---|---|---|
| Adaptive block resolution | Bake full resolution, then try black, constant, bilinear corners, 4 × 4 and 8 × 8 representations. At four bytes per sample they cost 0, 4, 16, 64 and 256 bytes plus tags before compression. Pick the smallest passing an error bound. | Start with expansion at load. Keep AO and masks separate. Check filtering across blocks, room boundaries and final composed light over several source and door states. |
| Door differences | Store a base and sparse signed changes. For one door, interpolate as base + openness × (open − closed). | Exact arithmetic preserves the blend. The current unsigned pixel format cannot hold negative differences directly. Compare exact integer residuals and decode before composition. Measure against compressed variants since many entries do change. |
| Sparse door interactions | Add pair and higher-order corrections only where necessary. Eight influencing switches require 256 full combinations versus nine terms for a base plus independent effects. | Independent terms miss light passing through doors in series. Validate jointly open and shut states and partial openings. Keep exact variants where required. Measuring every combination still costs bake time. |
| Linked lamps | Bake one indirect layer for lamps with fixed relative strengths that always switch together. Keep direct lights and mask identities separate. | Provide explicit groups. Do not combine independent lights. Check per-room pruning, overlapping masks and switch behavior. |
| Shared block color | Store a four-byte reference color plus 64 one-byte intensities, about 68 bytes per block before tags. Fall back to RGB for colored gradients. | Compare against the already compressed reference. Test saturated lights, mixed materials and dim regions. |

## Phase 4 — Scalability experiments

### 11. Door interactions

- [ ] Bake a junction with three to five doors and a chain of doors. Enumerate every binary combination, including jointly closed doors missed by single-door tests. Record exact costs and compare intermediate openness.
- [ ] Compare base plus signed single-door deltas, then significant pairs and higher orders. Measure stored bytes, planning time, update time and HDR error. Use exact variants for any part exceeding the agreed limit or leaking across a closed door.

### 12. Portal transport research

- [ ] Retain exact local responses. Prototype directional transfer for secondary bounces through one opening, then chains and cycles. Compare against full tracing at several bounce counts and check energy, contrast, leak boundaries, bake time and per-frame graph cost.
- [ ] Record the adoption decision. Finish the [release checks](baked-gi-verification.md#remaining-checks), update only the shipped behavior in the design, retain measurements and tests, remove temporary links and delete both WIP files.
