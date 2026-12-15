# Indoor lighting experiments

These are optional features. Keep the [Baked GI design](../baked-gi/design.md) as the reference
for current behavior. Use the existing room layout and portal endpoints for the lighting experiments.
The [Baked GI plan](baked-gi.md) owns authoring, chart validation and door variants.
The [rendering plan](rendering-performance.md#r4-baked-gi-runtime-work) owns optimization of
existing shaders. Test one feature at a time against the unchanged renderer.

## I1 Spatial lighting for moving objects

- [ ] Start with the probe sites in the geometry builder and the room SH read by BakedGiVolume. Prototype a grid inside each explicit room at roughly 0.5 m spacing. Store valid sites and assign buried sites a valid donor in the same room. Preserve the current room response as fallback for empty grids.
- [ ] In an experimental shader path, interpolate only valid samples belonging to the selected room. Use the existing portal pair and door openness to blend near openings. Leave surface charts and padding unchanged.
- [ ] Compare the same path with a character and furniture in the cellar, beside a thin partition and through a door. Require spatial variation within the room, no light through the closed partition and no discontinuity at open doorways. Record probe bytes, bake cost and Quest frame time. Reject the grid if the benefit does not justify the cost.

## I2 Refresh local reflections when room lighting changes

- [ ] First measure actual face capture and mip filtering on Quest with `scripts/quest-playground-bench.ps1 -Bench playgroundProbeBench`. Compare the same scene without captures. Check the test quality setting permits real-time probes. If capturing one face per frame misses 72 Hz, skip the live scheduler and test one baked cubemap per room with existing light-following normalization.
- [ ] For live capture, reuse the placement logic in Editor/BakedGiProbePlacer.cs and the demo's PlaygroundBench capture example. Use box projection for interiors and leave exterior reflections to the sky. Start with one capture per room. Compare stable room lighting against its last capture, ignoring carried lights and flicker. Queue a refresh after a roughly 25% change, after a door stops, or on explicit request for moved geometry.
- [ ] Prioritize the player's room, then connected open rooms. Process one face per frame with a two-second minimum interval per probe as a starting point. Show the previous complete cube until filtering finishes. Measure queue latency and peak bytes.
- [ ] Compare a shiny door edge, the adjacent room seen through it and a dark interior. Toggle lamps, change the sun and move a door. Verify idle rooms stop refreshing and check for stale reflections when only the neighbouring room changes. Tune thresholds or reject the experiment.

## I3 Optional direct sun visibility

- [ ] Only investigate if the [R4d shadow comparison](rendering-performance.md#r4d-avoid-blanket-shadow-changes) demonstrates remaining indoor sun leakage or excessive sun shadow cost. Test a room-to-opening ray check on a temporary variant. Include consecutive portals, closed doors and moving occluders. Retain the current sun shadows as reference and fallback.
- [ ] Compare cost as opening count increases and check both sides of each doorway at grazing sun angles.

## I4 Optional demo authoring tools

- [ ] If the level workflow requires surface tags, extend the demo's RoomShellEditor with a tag-to-SurfaceType mapping. Preserve material fallback for missing tags. Rebuild a shared opening and check fitted UVs and chart ownership. Keep all integration in the demo.
- [ ] If furniture placement is needed, start with a prefab library carrying lighting policy, footprint and clearance. Test manual placement first. For automatic placement, use a repeatable seed, protect door swings and preserve hand edits. Verify a repeated rebuild leaves room geometry and portal identities unchanged.

## Closeout

Record measured costs in the [GI log](../baked-gi/performance.md). Document adopted behavior in the appropriate design and retire this file and its incoming links. Optional ideas can be declined with a reason.
