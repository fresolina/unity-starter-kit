# Baked GI implementation plan

The priority is predictable lighting in rooms with thin walls, doors and shared meshes. Spend time during baking to keep runtime selection simple and cheap. Keep existing projects usable while introducing explicit authoring. The [design](design.md) describes the implementation today. See the [performance log](performance.md), [storage experiments](performance.md#bake-storage), [rendering review](../rendering-performance-review.md) and [indoor lighting direction](../Plans/indoor-lighting.md) for evidence and context.

## Progress

The numbers below are the original step IDs. The checklist follows implementation order.

- [x] 3. Inspect ownership, charts, conflicts, sources, doors and shadow masks in the Scene view.
- [ ] Finish the wider leak regression matrix and display measured bake cost per source.
- [x] 1. Author explicit rooms and portals and resolve surface ownership in the builder.
- [x] 2. Give every chart and its padding one owner, including across shared meshes.
- [x] Install cut meshes in player scene copies and generate room-owned surfaces in Room Shell.
- [x] 6. Cache generated Baked GI previews in the Editor and restore source renderers.
- [ ] 4. Measure bake stages and implement a dedicated offline solver.
- [ ] 5. Bake only invalidated work.
- [ ] 7–10. Improve room-local storage, memory, runtime updates and bake size.
- [ ] 11–12. Reduce door combinations and investigate portal transport.

## Phase 1 — Correctness and simplicity

### 3. Inspect and validate ownership first

Inspect the last geometry build in the Scene view. Show rooms, assigned surfaces, charts, exterior, ambiguous samples, portal direction and texel density. Pick a sample to identify the receiver, chart, room and conflicts. Distinguish an intentional whole-scene trace from surface ownership. Diagnose weighted pixels with donors from different rooms, crossing charts and invalid or overlapping assignments. Do not hide a failure by relabeling it exterior. Separate physical gaps, wrong ownership, filtering and direct shadow leaks.

Extend inspection to a selected source, door dependencies, shadow masks and measured bake cost when corresponding data exists. The display must identify stale or missing data, avoid scene modifications and do no player work. Establish baselines in Rooms, the stone cellar and the cabin. Extend the sealed-room suite for shared floors, thin walls, door frames, copied buildings, L shapes, moving doors, both sides of walls and chart padding. Compare HDR views with doors open, closed and intermediate, a bright exterior, lamps toggled and MSAA on and off.

### 1. Explicit rooms and portals

Implemented as an opt-in layout in the [Rooms sample](../../packages/baked-gi/Samples~/Rooms/Rooms.unity).
The [authoring guide](../GUIDE.md#baked-gi-rooms-and-portals) covers migration. Box layouts support
quarter turns and up to 253 interiors. Automatic discovery remains available.

Give each authored room an identity independent of its display name. Allow connected volumes and independent prefab instances. Use one explicit exterior. A portal connects two different sides, either two interiors or an interior and exterior. Support permanent openings and openings controlled by a switch. Validate topology, direction, dimensions, overlaps and unresolved endpoints before tracing. Retain automatic discovery for existing scenes and as an authoring suggestion. Make migration explicit and reversible.

Resolve this information once in the builder. Lighting parts, masks, probes, room fill, door sides and inspection must agree. Moving objects normally use a single room chosen by position or anchor. Doors and attachments can use the portal pair and their opening fraction. Validate that duplicate names, renamed rooms, room boundaries and rotated or copied buildings never merge independent rooms.

### 2. Room-owned lighting charts

Implemented for explicit layouts. The builder cuts triangles before rasterisation and stores a single owner
per chart. The chart determines its texels, refinement and padding. Only affected receivers get a generated
render mesh. The source mesh stays intact. See [the design](design.md#explicit-layout) and
[measurements](performance.md). The shared-floor test checks triangle coverage, UVs and gutter donors.

The demo's [Room Shell generator](../GUIDE.md#generate-box-rooms-in-the-demo) now makes independent
surfaces at room and portal boundaries. The same explicit layout assigns their chart owners.
The general splitter remains available for imported meshes and surfaces shared across rooms.

Keep automatic discovery compatible. Before changing defaults, test a standalone player with fitted surfaces,
measure mesh memory and compare shared and separate floor meshes in larger scenes.

## Phase 2 — Development workflow

### 6. Editor-only generated asset cache

Implemented for Baked GI. The Inspector and volume share decoded data. Each volume owns its live
meshes, UV streams and GPU resources. The disposable [preview cache](design.md#editor-preview-cache)
holds only the extra geometry needed for cut receivers. Save, prefab editing and player builds use
authored references. Dynamic Textures owns its materials and fitting independently.

### 4. Dedicated offline solver

Measure geometry gathering, room finding, chart work, occlusion, tracing by source and door state, settling, harvest, masks, readbacks, packing and writes. Separate immutable GPU geometry from reusable workspace. Pass an exact active source mask to the solver, including sky and emission only when needed. Replace progressive display fades with a deterministic final resolve after convergence. Compare packed light, probes and masks against the existing solver. Pack occupied blocks on GPU and pipeline bounded readbacks without global waits. Preserve cancellation and GPU time budgets.

### 5. Incremental baking

Offer Bake Changes, Full Rebuild and Cancel with a preview of invalidated stages. A warm unchanged bake should do no tracing. Enabled state, time, weather and door openness use existing responses. For fixed source placement update stored strength for intensity or color edits. Moving or adding a lamp requires its response and affected masks, deleting one requires reranking shared mask slots. Recompute dependencies for door changes. Invalidate conservatively for geometry, reflectance, solver settings and indirect paths across rooms. Verify incremental output against a clean bake after every edit type.

## Phase 3 — Runtime efficiency

### 7. Room-local storage

Keep stable room, chart and block keys across unrelated edits. Group lighting, masks and probes into addressable chunks while sharing GPU atlases and materials. Evaluate streaming and per-room invalidation without increasing draw calls or sampling seams.

### 8. Memory

Compare dense, compressed and paged AO with filtering gutters. Reduce upload staging, batch uploads, release decoded pixels after upload and retain only changing mask sources. Verify device recreation, re-entry and peak and settled memory. Test combining room IDs with existing block metadata.

### 9. Runtime updates

Replace repeated global searches with registration and bounded reconciliation for ordinary renderers. Cache reader values and index affected parts, probe rooms and mask tiles by light and switch. Skip mask work for sky-only changes. Test additive loads, pooling, material replacements and door transitions.

### 10. Bake storage

Compare plain compression with reversible predictive coding and a versioned reader. Measure cold load, shipped bytes and decoding memory. Try adaptive block resolution, shared chroma, linked lights, fewer sky directions and reduced precision only against error bounds. Preserve exact mode and old bakes.

## Phase 4 — Scalability

### 11. Door interactions

Compare exact combinations with a base, signed single-door changes and significant higher-order corrections. Validate serial openings and joint effects missed by testing one door at a time. Keep exact results for complex junctions. Measure both planning effort and stored variants.

### 12. Portal transport research

Prototype precomputed directional transfer between connected rooms for secondary bounces. Retain detailed local responses. Compare multiple bounces, cyclic paths, local contrast, bake time and runtime graph cost with full tracing. Adopt only if runtime budgets and visual checks hold.

## Release checks

Keep per-stage results in the package performance log. Interleave old and new work on the same device, recording scene, graphics settings, clocks and frame distributions. Test desktop and Quest with WebGPU load checks. Rebuild and bake the affected samples when bake output changes. Keep tooling optional and player data self-contained.
