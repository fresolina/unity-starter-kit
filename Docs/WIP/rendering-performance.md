# Rendering performance improvement plan

Start at R0. Take the next unchecked item within the chosen workstream. Keep the existing implementation
available for comparison until the candidate passes its checks. For an experiment, record an adoption
or rejection decision with measurements before checking it off. A rejected experiment leaves the
baseline in place. Skip conditional work only with a written reason.

The [Baked GI plan](baked-gi.md) owns bake throughput, incremental baking, disk encoding and door
variants. This file owns runtime memory, update scheduling and shading across the three packages.
[Sky optimization](sky-optimization.md) covers additional quality experiments.

## R0 Establish a comparable baseline

- [x] Inventory the two version 7 bakes at `13c8110`. The [historical counts](../baked-gi/performance.md#runtime-payload-inventory-at-13c8110) explain the estimates below. Recheck them against the current scenes.
- [x] Measure and reuse Editor surface fits and decoded Baked GI inputs on repeat Play. See [Playground2 timings](../baked-gi/performance.md#2026-12-15--playground2-play-mode-entry). Player streaming remains open.
- [ ] Capture current Rooms and Playground2 at spawn, in the cellar and facing the sky. Use the scripts and capture matrix below. Record the revision and the exact camera transforms. Separate first entry, warm entry and steady frames. Keep cached surfaces enabled on Mobile for the baseline.
- [ ] Use Quest 3 at 72 Hz as the primary target (13.89 ms per frame). Keep desktop and WebGPU results separate. Compare CPU and GPU critical paths separately. Repeat with the order reversed and report the run-to-run spread. If a target is unavailable, mark its check pending.
- [ ] Run `dotnet build project-demo/project-demo.slnx` after code changes. From project-demo run `unity command "test run" --mode editor --filter Acurati.BakedGi.Tests.Editor --filter-type Assembly` for GI. Substitute `Acurati.DynamicSky.Tests.Editor` or `Acurati.DynamicTextures.Tests.Editor` for the other packages. Run one assembly at a time with a graphics device and clean scenes.

Default order is R1 through R5. For a first-use hitch start at R3 after R0. For an outdoor GPU bottleneck start at R5.
For each step record the baseline, candidate and worst case in the affected package log. Keep changes only
when the target metric improves beyond noise without breaking the capture checks.

## R1 Baked GI loading and residency

### R1a Separate upload data from live state

- [ ] [BakedGiVolume.Load, CreateBuffers and CreateTextures](../../packages/baked-gi/Runtime/BakedGiVolume.cs) deserialize `_bake.bytes`, retain `_data`, upload each part variant and expand sparse AO into a full managed byte array. [BakedGiMasks](../../packages/baked-gi/Runtime/BakedGiMasks.cs) also retains the bake and uploads each stored tile separately. In Playground 2 that is 820 small tile uploads plus up to 47 light uploads. Try bounded contiguous staging chunks. Keep switch lists, SH, block IDs, weights and variant counts independently of pixel arrays. Release upload-only arrays on the player path after copying, preserving Editor previews, re-enable and device recreation. Count the managed arrays, native TextAsset and graphics allocations separately. The source bytes and decoded arrays can overlap during load.
- [ ] **Verify.** Count uploads and peak and settled bytes after load, disable, re-enable and device recreation. Compare decoded pixels, probes and all door states. Never mutate the shared Editor bake.

### R1b Keep only moving mask sources

- [ ] Initialize fixed tiles directly into the final atlas, retaining GPU source tiles only where doors can change them. That removes 256 and 656 tiles, **1.13 and 2.89 MiB**, independently of CPU retention. Also defer mask resources when disabled, with a tested first-enable path. The constructor runs at load even when the shader switch is off.
- [ ] **Verify.** In BakedGiMasks compare each fixed and switched tile against the original atlas at 0, 0.5 and 1 openness. Toggle masks off at load and on mid-frame. Require lower GPU bytes with no stale tile or missing shadow.

## R2 Contact occlusion

### R2a Make sparse AO stay sparse

- [ ] The version 7 baseline allocated 4096 × 7760 R8 in Playground 2 and a same-sized staging array. First test writing directly into texture CPU storage or clearing and scattering on GPU to remove staging. For residency, compare a platform-supported offline single-channel block format against paging. An 8-byte 4 × 4 format halves dense size but may lose thin contacts. A page per 8 × 8 light block holds 32 × 32 AO samples plus a one-sample gutter on each side. Default missing pages to fully open. Count every block intersecting the 3 × 3 light-pixel neighborhood of each stored AO location, clipped to bounds, so neighboring pages can filter across an edge. This yields 1,935 and 1,599 pages. At 1,156 bytes per page plus a 16-bit index per block, that is **2.15 and 1.82 MiB** before atlas padding. Copy gutters from actual neighbors, clamp at outer edges and compare subpixel pans. Test reusing the mask block lookup when present, preserving AO when masks are off. Keep dense mode if the extra indirection slows fill-bound views.
- [ ] **Verify.** Change CreateTextures and the sampling path in BakedGiLit.hlsl together. Test staging first, then compare each storage option independently. Report staging peak, final bytes and GPU time at full screen and at wall edges. Reject any new seam or contact loss. Sparse AO is already stored sparsely on disk.

## R3 Dynamic Textures streaming

[DynamicSurface](../../packages/dynamic-textures/Runtime/DynamicSurface.cs) uses built scene fits or stored prefab fits where available. It can otherwise collect renderers, copy meshes and fit at runtime. Per-pixel types can display procedural materials until a generated set is ready. [DynamicTextureCache](../../packages/dynamic-textures/Runtime/DynamicTextureCache.cs) shares generated maps by generator settings, size, compression and height, while material selection preserves the lighting template.

### R3a Budget peak bytes as well as cache bytes

- [ ] For a 2048² set, the half-float RGBA height intermediate alone is 32 MiB. Two four-byte color/normal targets with mips add about 42.67 MiB. That is roughly **74.67 MiB** before optional relief, encoder scratch and outputs, compared with about **10.67 MiB** for the compressed pair. Row slicing extends the lifetime of the full targets. The cache's byte estimate includes grains and estimated final sets. Eviction cannot free held materials. Track live, pending, reclaimable and temporary bytes independently. Try generating lower resolution first only when the extra pass beats showing procedural materials.
- [ ] **Verify.** Instrument acquisition through release. Capture peaks at 1024 and 2048 with two simultaneous generators. Verify counters return to baseline after cancellation and eviction of unheld sets.

### R3b Make the budget cover the whole job

- [ ] `TexelsPerFrame` defaults to zero, which drains generation immediately. With a positive budget, strips yield, but [TextureMips.Fill](../../packages/dynamic-textures/Runtime/TextureMips.cs) runs the mip chain together, height reduction is another whole pass, and finalization can compress several maps before returning. `Advance` charges work after submission. Split finalization by map and mip, charge different generators using measured cost, and cap simultaneous jobs by temporary bytes. Retain the immediate path behind a loading screen. Measure time to first useful material and to `Ready()` separately.
- [ ] **Verify.** Trace Advance, mip generation, compression and final swaps separately. Compare p95, p99, worst frame and total time to Ready under a material burst. Zero budget must still drain immediately.

### R3c Use a warm-hit fast path

- [ ] `Materials` acquires the procedural material before asking for the cached one even when the latter is ready. Look up a ready baked set first, preserving holder counts and template selection. Batch ready slot changes per renderer instead of fetching and assigning shared material arrays per slot. Handle overrides made while waiting. A cache toggle currently calls `Refresh`. Separate material rebinding from fitting when geometry and type layout did not change. Count runtime fit fallbacks, mesh copies and allocated bytes on repeated prefab spawns.
- [ ] **Verify.** Spawn, pool and despawn identical prefabs. Swap one material mid-generation. Verify slot overrides, holder counts and template parity, then compare GC bytes and mesh copies per spawn.

### R3d Bound WebGPU readbacks

- [ ] [TextureCompressor.CompressThroughCpu](../../packages/dynamic-textures/Runtime/TextureCompressor.cs) builds byte targets and requests readbacks per mip, then uploads compressed data. Compare a bounded queue by bytes with packing small mips into one transfer. Track callback time, peak outstanding bytes, failure fallback and final upload separately. Test actual browser adapters with and without supported compression. Desktop readback timings cannot settle this choice.
- [ ] **Verify.** Force one failed request and release a set while callbacks remain pending. Require a working fallback, no leaked buffers and smaller peak outstanding transfers on a browser adapter.

### R3e Optional admission and persistence experiments

- [ ] The current demo [quality controls](../../project-demo/Assets/Demo/Scripts/PlaygroundPerformance.cs) default to caching on Mobile. Keep that baseline. A more selective alternative ranks **sets** by observed screen coverage across all users, expected visible frames and measured procedural premium per pixel, divided by resident bytes. Include generation in the decision. For example, 50 ms divided by 0.20 ms per full screen gives roughly 250 screen-equivalent frames for stone on the laptop, or 1,000 frames at quarter coverage. This is a rough amortization example using different timing methods, not a shipping threshold. Validate on device with the same lighting path. Add hysteresis to avoid regenerating a set at each doorway.
- [ ] For repeat visits, consider a versioned local cache of compressed blocks keyed by generator and shader revision, parameters, quality, color space and GPU format. Compare cold generation, warm disk load and storage cost. Handle corrupt entries and storage limits by regenerating. This preserves runtime edits and avoids shipping every possible type. The [existing importer fallback](../dynamic-textures/design.md#alternatives-not-chosen) remains simpler for a fixed catalog. Neither alternative removes the need to test fitted UVs, close-up detail, distant shimmer, parallax and Baked GI shader parity.
- [ ] Compare immediate, selective and persistent caching over two visits to the same route. Report resident bytes, regenerations, first-ready time and worst frame. Reject regressions in visual parity or cache churn.

## R4 Baked GI runtime work

### R4a Skip unrelated work on change

- [ ] `ReadSources` already gates composition. Once triggered, `Compose` visits all parts and variants, calls mask composition even for a sky-only change and rebuilds all room SH when probes change. Masks depend on switch positions. After initialization, gate them on switch changes and index varying tiles and room values by switch. For large volumes, build layer and switch → parts → rooms lists. Re-sum only affected rooms from all their contributing parts to avoid accumulated numerical drift. Keep the existing block deduplication and [compute kernel](../../packages/baked-gi/Runtime/Resources/BakedGi/BakedGiCompose.compute) as the reference. It already skips zero-weight pixel reads. A door can change its mask even if the corresponding light weight is zero.
- [ ] **Verify.** Log parts visited, mask dispatches, probe rooms and dirty blocks for idle, sky-only, lamp-only and door-only frames. Compare the full atlas and probe values after a long sequence. Require zero sky-only mask dispatches after initialization.

### R4b Address recurring CPU spikes

- [ ] Every 30 updates `FindReaders` searches mesh renderers, rooms and bounce lights, reads material arrays, rebuilds collections and clears user values. With moving shadow layers active, `SortShadowCasters` periodically scans all renderers too. Plot markers by frame modulo 30. Reuse collections and material lists, update only changed user values, and track room and light membership via enable/disable. For ordinary renderers retain reconciliation for additive loads, spawned objects, material swaps and pooled objects. Preserve the last known room near walls. Avoid rewriting unchanged lamp shadow settings every frame.
- [ ] **Verify.** Trace at least ten reconciliation cycles. Compare scan-frame p99 and allocations. Spawn, pool and move a renderer through a door, swap its material and unload an additive scene. Verify its room and layer after each change.

### R4c Measure the reflection path separately

- [ ] Playground 2 enables reflections following light. [BakedGiLit.hlsl](../../packages/baked-gi/ShaderLibrary/BakedGiLit.hlsl) evaluates rough probe irradiance for normalization as well as glossy reflection. Test the switch with fixed sky and screen-space reflection settings. For sky-only environments try a low-order directional approximation of the *same reflection source* for the denominator. The clear ambient probe can differ from a cloudy cubemap and local probes, so keep the exact path there. Check dark interiors, shiny door edges and reflected highlights. When fill is active, test packing the room identifier alongside existing block metadata to save a lookup. Fill already switches off when all rooms are dark.
- [ ] **Verify.** Use matched HDR views with local and sky-only probes. Measure reflection GPU time with normalization held constant, then vary only the denominator. Preserve the exact path when the probe differs.

### R4d Avoid blanket shadow changes

- [ ] Historical 64-room Editor frames were 7.9 ms with masks, 21.5 with lamp shadow maps and 22.0 with both. Limit realtime maps to lights where moving shadows matter. Keep moving casters and the moving sun correct. Test stationary and carried lights independently.
- [ ] **Verify.** Capture lamp-only, sun-only and mixed cases with a moving caster. Compare shadow passes and leakage on both sides of a closed door before changing defaults.

## R5 Dynamic Sky

[DynamicSky.Update and Evaluate](../../packages/dynamic-sky/Runtime/DynamicSky.cs) separate clock-driven work, sky tables, direct lights, ambient SH and specular reflections. [SkyLuts](../../packages/dynamic-sky/Runtime/SkyLuts.cs) already reuses tables, spreads small haze changes and refreshes sky views more finely at twilight. A stationary clock still permits twinkling, probe blending and reflection steps. A paused benchmark with reflection and ambient disabled understates that case.

### R5a Optimize clouds by coverage

- [ ] [SkyRender.hlsl](../../packages/dynamic-sky/ShaderLibrary/SkyRender.hlsl) calculates noise and derivatives ahead of divergent branches and samples additional density toward sun and moon. Profile separate variants for cirrus, self-shadow taps and stars. Try one sun tap at small projected cloud detail or use a coarser mip for the second tap. Preserve derivative validity and match CPU cloud transmission for direct lights. Compare low sun, bright moon, thin horizon clouds and head motion. Super Cheap drops stars and a cloud layer. Offer it when the view warrants the quality loss.
- [ ] **Verify.** Use identical cloud seeds. Measure sky-pass time at full, window and zero sky coverage. Compare stereo motion and direct-light transmission at sunrise, noon and moonrise.

### R5b Measure refresh spikes separately from sky pixels

- [ ] [SkyReflection](../../packages/dynamic-sky/Runtime/SkyReflection.cs) keeps a source cube and two filtered cubes. At the 128 default, half-float RGBA with near-full mip chains is roughly 3 MiB total. Ordinary updates are sliced, but step 6 generates mips and copies six faces, and jumps rebuild all steps together. Record step index, full rebuilds and queue latency during time scrubs and weather changes. Test 64 for rough environments (about one quarter of those bytes), or keep the last complete cube while a replacement builds for noncritical jumps. Preserve immediate explicit refreshes. Watch for stale sunset reflections and repeated restarts during scrubbing.
- [ ] **Verify.** Report worst single refresh step, total work and time until a complete new reflection is visible. Check exposure and face boundaries after an abrupt clock jump.

### R5c Avoid repeated CPU state capture

- [ ] On an animated play frame with reflections enabled, `SyncReflection` and `StepReflection` can each call [SkySnapshot.Capture](../../packages/dynamic-sky/Runtime/SkySnapshot.cs), which reads 13 global vectors. Pass the evaluated snapshot through both, eventually building it from the values written by the sky. Invalidate for ownership changes, exact refreshes and table changes. These are CPU API calls, not texture readbacks. Measure before expanding the refactor.
- [ ] **Verify.** Count captures per update and time the CPU work. Compare output state through ownership swaps and forced refreshes. Drop the change if savings are within noise.

### R5d Protect the GI boundary

- [ ] Ambient sampling already excludes cloud drift, gates changes and normally reads 32 × 32 RGBA floats asynchronously (16 KiB). Count probe requests, published blend frames and resulting GI composes through twilight. A single target transition can traverse several GI thresholds. If costly, test publishing fewer intermediate SH states with a bounded error and exact endpoint. Compare windows and interior walls for visible stepping. GPU SH reduction would reduce transfer size but adds a dispatch and leaves readback latency. Pursue it only if projection or transfer measures high.
- [ ] **Verify.** Plot probe publications and GI compose bursts per second. Compare the final SH coefficients and twilight HDR sequence with the reference.

### R5e Alternative for expensive outdoor views

- [ ] Reuse only slow cloud transmittance in a low-resolution directional texture, keeping discs, stars and edges live. Compare against Full and Super Cheap including refresh cost, both eyes, sudden turns and wind. The removed whole-sky cache is a poor baseline for a new default. Start with the one-tap experiment.
- [ ] **Verify.** Attempt only if R5a still leaves a measured cloud bottleneck. Include texture memory, refresh spikes and stereo error. Reject lagging clouds or drifting highlights.

## R6 Combined validation and handoff

- [ ] Keep packages independent. Put coordinated experiments in the demo. Avoid scheduling a large texture finalization on the same frame as a nonurgent reflection refresh. Keep door response and direct light changes immediate. Only introduce scheduling if a trace shows overlapping bursts.
- [ ] Run the matrix below for affected rows. Attach results to the [GI log](../baked-gi/performance.md), [sky log](../dynamic-sky/performance.md) or [texture log](../dynamic-textures/performance.md). Update high-level design for adopted changes and remove the completed WIP plan and incoming links.

| Test | Capture | Decision |
|---|---|---|
| Cold start, warm restart, repeated scene unload and reload | Load-to-interactive, peak and settled managed/native/graphics bytes, upload calls, cache holders | Confirm memory is released and re-entry reproduces the same image. |
| Playground 2 spawn, full sky, cellar, moving candle and door | CPU and GPU p50/p95/p99, missed 72 Hz frames, compose blocks, mask tiles, scan frames, per-pass GPU time | Accept a memory optimization only after checking worst-view frame cost and shadow leakage. |
| Fixed noon, twilight, overcast, accelerated day, abrupt clock jump | LUT draws, reflection steps, probe publications, GI bursts, both-eye captures | Separate visible sky cost from reflections and indirect lighting. Check temporal stability. |
| New material burst, pooled prefabs, quality toggle, WebGPU cold and warm | Fit time, generation stages, compression queue, first visible and final material, GC allocation | Reject changes that move stalls to the final swap or create repeated churn. |
| 8/32/64 rooms and a junction with 3–5 doors | Bake phase timings, variant histogram, resident bytes, edits per second, exact image differences | Identify the crossover before adopting indexing or approximate variants. |

Start with [HouseCost](../../scripts/HouseCost.cs), [PlaygroundBench](../../project-demo/Assets/Demo/Scripts/PlaygroundBench.cs), [Quest sky](../../scripts/quest-sky-bench.ps1), [surface timing](../../scripts/quest-surface-bench.ps1) and [surface memory](../../scripts/quest-surface-memory.ps1). Extend their coverage where necessary. Record revision, graphics API, quality, resolution, MSAA, device clocks and thermal state. Interleave baseline and candidate in the same session using a temporary switch, reverse order and repeat. Use fixed clocks for attribution and free clocks for user experience. Include enough frames for multiple scan and reflection cycles. Save matched image pairs and absolute differences, especially at page boundaries, mixed-room blocks and moving door edges. Record new measurements in each package's performance log.


## Historical evidence for R0

These results predate the current work. Use them to choose experiments. The test matrix above determines whether a change ships.

| Workload | Observed result | Interpretation |
|---|---|---|
| Quest 3, Playground 2, Dec 10, after adding cache support for Baked GI | Spawn 11.21 ms procedural vs 9.12–9.15 ms cached in the same build. Cache counter 1.3 → 25.3 MiB. | A good exchange for large visible surfaces. The before/after builds also showed native heap 47 → 75 MB and graphics 369 → 400 MB. Attribute the extra heap with snapshots before claiming a leak. |
| Quest 3, Playground, Dec 6 | Spawn 14.45–15.30 → 9.85–10.07 ms. Frame interval p95 27.78 → 13.89 ms. | Cache generation was outside the window. Cached Traced GI surfaces have different lighting. Use Playground 2 for closer visual parity. |
| Quest 3, Playground 2, Dec 11, 545 MHz | Historical 10.39 → 9.46 ms holding compose, then 9.11 disabling fill, 8.80 disabling masks, 8.60 disabling extra light shadows. | Sequential switches, conditional deltas. About 0.8 ms versus the older build remained unexplained. Today's GI already avoids constant sun recomposition. |
| Same device and view, later rounds | Lights on/off 9.48 ms, cloud-free probe 9.48 ms, coarser steps 9.49 ms. Six logged seconds without composition for the latter two. | Fewer bursts did little for the median in still morning light. Test sunset and door motion separately. |
| Quest 3 sky-only, Dec 10, 492 MHz | Partly cloudy day 1.76 ms Full, 1.55 cumulus only, 1.06 Super Cheap. Overcast 1.94 / 1.75 / 1.12. Air alone 0.66 / — / 0.64. | Costs above a no-sky view. Clouds dominate the quality difference. A window-sized patch of sky cannot be credited with the full 0.70 ms. |
| AMD integrated GPU, D3D12 Editor, Dec 13 | Latest Cellar Stone 0.44 ms procedural vs 0.24–0.25 baked per 1080p screen. Generation 50–51 ms best of five. | Screen cost is a stacked-quad slope with CPU readback. Generation is a different operation. Neither is a headset prediction. |

Sources and methods appear in the [GI log](../baked-gi/performance.md), [sky log](../dynamic-sky/performance.md), [texture log](../dynamic-textures/performance.md) and [texture cache study](../dynamic-textures/design.md#caching-at-runtime). These runs use different revisions, clocks, cameras and counters. Do not add rows or infer current frame headroom from them. In particular, the Dec 6 sky comparison used changing clocks and included a sky cache since removed. It gave little whole-scene reason to lower global resolution.
