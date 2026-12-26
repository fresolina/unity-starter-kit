# Rendering performance improvement plan

Start at R0. Take the next unchecked item within the chosen workstream. Keep the existing implementation
available for comparison until the candidate passes its checks. For an experiment, record an adoption
or rejection decision with measurements before checking it off. A rejected experiment leaves the
baseline in place. Skip conditional work only with a written reason.

The [Baked GI plan](baked-gi.md) owns bake throughput, incremental baking, disk encoding and door
variants. This file owns runtime memory, update scheduling and shading across the three packages.
[Sky optimization](sky-optimization.md) covers additional quality experiments.

## R0 Establish a comparable baseline

- [x] Restore both pipeline assets, QualitySettings and ProjectSettings to 93fdd9f. Verified identical files for scaling, light cookies, LOD transitions and Windows API selection.
- [ ] Check a cookie light and an LOD transition after an Editor restart. Confirm the active API and rerun affected comparisons with settings identical.
- [ ] Capture Rooms at the door between interiors. In Playground capture spawn, the shed (the cellar of earlier captures), the cellar under the cabin and full sky. Reuse matching [GI validation captures](baked-gi-verification.md#remaining-checks) when the revision and settings agree. Use the scripts and capture matrix below. Record the revision and the exact camera transforms. Separate first entry, warm entry and steady frames. Keep cached surfaces enabled on Mobile for the baseline.
- [ ] Use Quest 3 at 72 Hz as the primary target (13.89 ms per frame). Keep desktop and WebGPU results separate. Compare CPU and GPU critical paths separately. Repeat with the order reversed and report the run-to-run spread. If a target is unavailable, mark its check pending.
- [ ] Run `dotnet build project-demo/project-demo.slnx` after code changes. From project-demo run `unity command "test run" --mode editor --filter Acurati.BakedGi.Tests.Editor --filter-type Assembly` for GI. Substitute `Acurati.DynamicSky.Tests.Editor` or `Acurati.ProceduralMaterials.Tests.Editor` for the other packages. Run one assembly at a time with a graphics device and clean scenes.

Default order is R1 through R5. For a first-use hitch start at R3 after R0. For an outdoor GPU bottleneck start at R5.
For each step record the baseline, candidate and worst case in the affected package log. Keep changes only
when the target metric improves beyond noise without breaking the capture checks.

## R1 Baked GI loading and residency

### R1a Separate upload data from live state

- [ ] Compare bounded contiguous uploads against the current per-variant uploads in [BakedGiVolume](../../packages/baked-gi/Runtime/BakedGiVolume.cs) and [BakedGiMasks](../../packages/baked-gi/Runtime/BakedGiMasks.cs). Count buffer writes and separate managed arrays, native TextAsset storage and graphics memory at peak. Retain the current path if staging increases peak memory without improving load time.
- [ ] **Verify.** Count uploads and peak and settled bytes after load, disable, re-enable and device recreation. Compare decoded pixels, probes and all door states. Never mutate the shared Editor bake.

Progress: upload-only arrays are dropped on the player path, occlusion is filled in the texture's own memory, and a lost
render texture makes the volume again. Open: bounded staging chunks (not tried), peak and settled bytes in a player, and
recovery of lost buffers on a real device.

### R1b Keep only moving mask sources

- [x] Initialize fixed tiles in the final atlas, keep GPU sources for varying tiles and defer mask resources until first enable.
- [x] **Verify.** In BakedGiMasks compare each fixed and switched tile against the original atlas at 0, 0.5 and 1 openness. Toggle masks off at load and on mid-frame. Require lower GPU bytes with no stale tile or missing shadow.
  Done: tiles checked against the bake's own, worked out on the CPU ([measured](../baked-gi/performance.md#2026-12-16--upload-arrays-and-fixed-mask-tiles)).
- [x] Compress just the mask tiles in players that start with masks disabled. Restore on first enable and release the payload. Verified identical raw and packed tiles and [measured CPU costs](../baked-gi/performance.md#2026-12-16-2352-stockholm--masks-disabled-at-load).
- [ ] Profile cold first enable including GPU upload on target hardware. Investigate the 136 ms Editor outlier before assuming a fixed frame budget.

## R2 Contact occlusion

### R2a Make sparse AO stay sparse

- [x] Fill texture storage directly. Count occupied pages and compare dense AO with 32 × 32 sample pages, including one-sample gutters copied from neighbours. Verify against dense samples with PagedOcclusionReadsAsTheDenseTextureDoes.
- [ ] On a target with a supported single-channel block format, compare offline compression with dense and paged AO. Check thin contacts, atlas padding, memory and GPU time. Evaluate sharing the mask lookup only if AO remains correct with masks disabled.
- [ ] **Verify.** Leave the shader unchanged for staging-only changes. For paging, change CreateTextures and the sampling path in BakedGiLit.hlsl together. Test staging first, then compare each storage option independently. Report staging peak, final bytes and GPU time at full screen and at wall edges. Reject any new seam or contact loss. Sparse AO is already stored sparsely on disk.
  Adopted pages: [measured](../baked-gi/performance.md#2026-12-16--contact-occlusion-in-pages). Open: GPU time on Quest and web, and subpixel pans.
  `BakedGiVolume.PagedOcclusion` keeps the dense texture for that comparison.

## R3 Procedural Materials streaming

- [x] Keep compression destinations and temporary normal maps alive while WebGPU readbacks are pending across scene changes. Both repeated player runs completed without readback exceptions. The cache still disposes results for released sets.

[ProceduralSurface](../../packages/procedural-materials/Runtime/ProceduralSurface.cs) uses built scene fits or stored prefab fits where available. It can otherwise collect renderers, copy meshes and fit at runtime. Per-pixel types can display procedural materials until a generated set is ready. [ProceduralTextureCache](../../packages/procedural-materials/Runtime/ProceduralTextureCache.cs) shares generated maps by generator settings, size, compression and height, while material selection preserves the lighting template.

### R3a Budget peak bytes as well as cache bytes

- [ ] For a 2048² set, the half-float RGBA height intermediate alone is 32 MiB. Two four-byte color/normal targets with mips add about 42.67 MiB. That is roughly **74.67 MiB** before optional relief, encoder scratch and outputs, compared with about **10.67 MiB** for the compressed pair. Row slicing extends the lifetime of the full targets. The cache's byte estimate includes grains and estimated final sets. Eviction cannot free held materials. Track live, pending, reclaimable and temporary bytes independently. Try generating lower resolution first only when the extra pass beats showing procedural materials.
- [ ] **Verify.** Instrument acquisition through release. Capture peaks at 1024 and 2048 with two simultaneous generators. Verify counters return to baseline after cancellation and eviction of unheld sets.

### R3b Make the budget cover the whole job

- [ ] `TexelsPerFrame` defaults to zero, which drains generation immediately. With a positive budget, strips yield, but [TextureMips.Fill](../../packages/procedural-materials/Runtime/TextureMips.cs) runs the mip chain together, height reduction is another whole pass, and finalization can compress several maps before returning. `Advance` charges work after submission. Split finalization by map and mip, charge different generators using measured cost, and cap simultaneous jobs by temporary bytes. Retain the immediate path behind a loading screen. Measure time to first useful material and to `Ready()` separately.
- [ ] **Verify.** Trace Advance, mip generation, compression and final swaps separately. Compare p95, p99, worst frame and total time to Ready under a material burst. Zero budget must still drain immediately.

### R3c Use a warm-hit fast path

- [ ] `Materials` acquires the procedural material before asking for the cached one even when the latter is ready. Look up a ready baked set first, preserving holder counts and template selection. Batch ready slot changes per renderer instead of fetching and assigning shared material arrays per slot. Handle overrides made while waiting. For player-spawned surfaces that lack a stored fit, measure whether changing the cache setting invokes FitMeshes. If it does, rebind only materials when geometry and type layout match. Leave the Editor CPU fit cache alone. Count runtime fit fallbacks, mesh copies and allocated bytes on repeated prefab spawns.
- [ ] **Verify.** Spawn, pool and despawn identical prefabs. Swap one material mid-generation. Verify slot overrides, holder counts and template parity, then compare GC bytes and mesh copies per spawn.

### R3d Bound WebGPU readbacks

- [ ] [TextureCompressor.CompressThroughCpu](../../packages/procedural-materials/Runtime/TextureCompressor.cs) builds byte targets and requests readbacks per mip, then uploads compressed data. Compare a bounded queue by bytes with packing small mips into one transfer. Track callback time, peak outstanding bytes, failure fallback and final upload separately. Test actual browser adapters with and without supported compression. Desktop readback timings cannot settle this choice.
- [ ] **Verify.** Force one failed request and release a set while callbacks remain pending. Require a working fallback, no leaked buffers and smaller peak outstanding transfers on a browser adapter.

### R3e Optional admission and persistence experiments

- [ ] The current demo [quality controls](../../project-demo/Assets/Demo/Scripts/PlaygroundPerformance.cs) default to caching on Mobile. Keep that baseline. A more selective alternative ranks **sets** by observed screen coverage across all users, expected visible frames and measured procedural premium per pixel, divided by resident bytes. Include generation in the decision. For example, 50 ms divided by 0.20 ms per full screen gives roughly 250 screen-equivalent frames for stone on the laptop, or 1,000 frames at quarter coverage. This is a rough amortization example using different timing methods, not a shipping threshold. Validate on device with the same lighting path. Add hysteresis to avoid regenerating a set at each doorway.
- [ ] For repeat visits, consider a versioned local cache of compressed blocks keyed by generator and shader revision, parameters, quality, color space and GPU format. Compare cold generation, warm disk load and storage cost. Handle corrupt entries and storage limits by regenerating. This preserves runtime edits and avoids shipping every possible type. The [existing importer fallback](../procedural-materials/design.md#alternatives-not-chosen) remains simpler for a fixed catalog. Neither alternative removes the need to test fitted UVs, close-up detail, distant shimmer, parallax and Baked GI shader parity.
- [ ] Compare immediate, selective and persistent caching over two visits to the same route. Report resident bytes, regenerations, first-ready time and worst frame. Reject regressions in visual parity or cache churn.

### R3f Shorten the first visit in a browser (later)

Later, by the user (2026-12-18): first two GI systems go, and some shaders with them. Measure again after that, before any of these steps.

Playground takes 20.5 s until it can be played on a first visit and 5.5 s on a return visit. 13.6 s of the first is the browser compiling
shaders, the slowest 2.4 s, the nine slowest over 60 % ([measured](../procedural-materials/performance.md), 2026-12-18 23:45). A shader costs this time only when the scene
draws with it: removing one that is in the build but not drawn with makes the download smaller and the build faster, not this wait shorter.

- [ ] Name the slowest shaders: Chrome's trace of `gpu.dawn` gives each pipeline's time but no name, so note the shader of each `createRenderPipeline` call in the page, in order.
  Probably the ones that draw the surfaces' textures, which is a guess.
- [ ] Find out whether Unity can make pipelines several at a time on WebGPU (`GraphicsStateCollection`, or the browser's `createRenderPipelineAsync`).
- [ ] Start before every surface is ready: wait only for those seen from the start, the others in their mean colour until drawn. Check how much it stutters while the rest compile.
- [ ] Simplify the slowest shaders, if they look the same after it.
- [ ] **Verify.** Release build, an empty browser profile for the first visit and the same one again for the return visit, two rounds each: the time until the loading screen goes, and the longest gap
  between frames. Also on a phone.

## R4 Baked GI runtime work

### R4a Skip unrelated work on change

- [x] Skip mask tile scans when switch positions are unchanged after initial composition. Keep the existing block and weight paths.
- [ ] **Verify.** Log parts visited, mask dispatches, probe rooms and dirty blocks for idle, sky-only, lamp-only and door-only frames. Compare the full atlas and probe values after a long sequence. Require zero tile visits as well as zero mask dispatches for sky-only updates after initialization. Test the first enable path from R1b.
  Mask scans and dispatches now happen only when a door moves (tested by tile visits). Rejected: layer and switch to part
  lists with per-room re-summing, as composing takes at most 0.11 ms median on Playground ([measured](../baked-gi/performance.md#2026-12-16--work-per-update)).

### R4b Address recurring CPU spikes

- [x] Reuse material lists and reader collections. Recompute probe associations on movement, door changes or a staggered refresh. Preserve the previous room across searches.
- [x] Release departed readers from both lookup tables even after Unity destroys the renderer. ReadersAndMasksFollowWhatMovesBetweenSearches verifies both counts across three spawn and destruction cycles.
- [ ] **Verify.** Trace at least ten reconciliation cycles. Compare scan-frame p99 and allocations. Spawn, pool and move a renderer through a door, swap its material and unload an additive scene. Verify its room and layer after each change.
  Done for probe readers: recomputed on movement or in turn, searches reuse their collections ([measured](../baked-gi/performance.md#2026-12-16--work-per-update)).
  Membership stays by search, so spawned and pooled renderers need nothing. Open: a player trace with p99 and allocations,
  and the shadow caster search (0.06 ms), left as it was.

### R4c Measure the reflection path separately

- [ ] Playground enables reflections following light. [BakedGiLit.hlsl](../../packages/baked-gi/ShaderLibrary/BakedGiLit.hlsl) evaluates rough probe irradiance for normalization as well as glossy reflection. Test the switch with fixed sky and screen-space reflection settings. For sky-only environments try a low-order directional approximation of the *same reflection source* for the denominator. The clear ambient probe can differ from a cloudy cubemap and local probes, so keep the exact path there. Check dark interiors, shiny door edges and reflected highlights. When fill is active, test packing the room identifier alongside existing block metadata to save a lookup. Fill already switches off when all rooms are dark.
- [ ] **Verify.** Use matched HDR views with local and sky-only probes. Measure reflection GPU time with normalization held constant, then vary only the denominator. Preserve the exact path when the probe differs.
  Open: Editor render times with the switch on and off overlap; the directional approximation was not tried and needs GPU
  timing on Quest to be judged.

### R4d Avoid blanket shadow changes

- [ ] Profile the existing Moving Shadow Layer with and without moving casters, a stationary lamp, a carried light and a moving sun. Check whether any static lamp still draws redundant realtime shadows. Change settings only for demonstrated duplicate work. Leave new portal visibility experiments to the indoor plan.
- [ ] **Verify.** Capture lamp-only, sun-only and mixed cases with a moving caster. Compare shadow passes and leakage on both sides of a closed door before changing defaults.
  Open: not profiled. Playground already has a moving shadow layer (107 casters).

### R4e Make the Quest's shadow softness a choice (later)

Quest builds draw hard realtime shadows by accident: URP keeps only the soft shadow variants of the quality level that is active during the build (Desktop, High), and the headset runs Mobile, which asks for Low. A build with Mobile active would turn them soft. Kept hard for now (decided 2026-12-18); the cost of hard shadows is in the [Texel Linked GI log](../texel-linked-realtime-gi/performance.md).

- [ ] Build the Quest player with Mobile as the active quality level in [DemoBuild.Quest](../../project-demo/Assets/Demo/Editor/DemoBuild.cs), putting the level back afterwards, so that the build no longer depends on the Editor's state. Then choose hard or Low soft shadows in the Mobile pipeline asset; it is shared with phone browsers.
- [ ] **Verify.** Compare hard and Low soft shadows on Quest 3 with `scripts/quest-texel-linked-gi-bench.ps1 -Bench Trace`, at one GPU clock: the pictures and instructions per fragment have to differ, which they did not on 2026-12-18. Check that the build leaves the active quality level and the pipeline assets as they were.

## R5 Dynamic Sky

[DynamicSky.Update and Evaluate](../../packages/dynamic-sky/Runtime/DynamicSky.cs) separate clock-driven work, sky tables, direct lights, ambient SH and specular reflections. [SkyLuts](../../packages/dynamic-sky/Runtime/SkyLuts.cs) already reuses tables, spreads small haze changes and refreshes sky views more finely at twilight. A stationary clock still permits twinkling, probe blending and reflection steps. A paused benchmark with reflection and ambient disabled understates that case.

### R5a Optimize clouds by coverage

- [ ] [SkyRender.hlsl](../../packages/dynamic-sky/ShaderLibrary/SkyRender.hlsl) calculates noise and derivatives ahead of divergent branches and samples additional density toward sun and moon. Profile separate variants for cirrus, self-shadow taps and stars. Test a distance-dependent second sun tap or a coarser mip for that tap. Avoid the previously rejected unconditional one-tap variant. Preserve derivative validity and match CPU cloud transmission for direct lights. Compare low sun, bright moon, thin horizon clouds and head motion. Super Cheap drops stars and a cloud layer. Offer it when the view warrants the quality loss.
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

- [ ] Reuse only slow cloud transmittance in a low-resolution directional texture, keeping discs, stars and edges live. Compare against Full and Super Cheap including refresh cost, both eyes, sudden turns and wind. Run only after the adaptive tap comparison in R5a.
- [ ] **Verify.** Attempt only if R5a still leaves a measured cloud bottleneck. Include texture memory, refresh spikes and stereo error. Reject lagging clouds or drifting highlights.

## R6 Combined validation and handoff

- [ ] Keep packages independent. Put coordinated experiments in the demo. Avoid scheduling a large texture finalization on the same frame as a nonurgent reflection refresh. Keep door response and direct light changes immediate. Only introduce scheduling if a trace shows overlapping bursts.
- [ ] Run the matrix below for affected rows. For the editor bake workload, use the results from Baked GI steps 4, 5 and 11. Attach results to the [GI log](../baked-gi/performance.md), [sky log](../dynamic-sky/performance.md) or [texture log](../procedural-materials/performance.md). Update high-level design for adopted changes and remove the completed WIP plan and incoming links.

| Test | Capture | Decision |
|---|---|---|
| Cold start, warm restart, repeated scene unload and reload | Load-to-interactive, peak and settled managed/native/graphics bytes, upload calls, cache holders | Confirm memory is released and re-entry reproduces the same image. |
| Playground spawn, full sky, shed, cellar, moving candle and door | CPU and GPU p50/p95/p99, missed 72 Hz frames, compose blocks, mask tiles, scan frames, per-pass GPU time | Accept a memory optimization only after checking worst-view frame cost and shadow leakage. |
| Fixed noon, twilight, overcast, accelerated day, abrupt clock jump | LUT draws, reflection steps, probe publications, GI bursts, both-eye captures | Separate visible sky cost from reflections and indirect lighting. Check temporal stability. |
| New material burst, pooled prefabs, quality toggle, WebGPU cold and warm | Fit time, generation stages, compression queue, first visible and final material, GC allocation | Reject changes that move stalls to the final swap or create repeated churn. |
| 8/32/64 rooms and a junction with 3–5 doors | Bake phase timings, variant histogram, resident bytes, edits per second, exact image differences | Identify the crossover before adopting indexing or approximate variants. |

Start with [HouseCost](../../scripts/HouseCost.cs), [PlaygroundBench](../../project-demo/Assets/Demo/Scripts/PlaygroundBench.cs), [Quest sky](../../scripts/quest-sky-bench.ps1), [surface timing](../../scripts/quest-surface-bench.ps1) and [surface memory](../../scripts/quest-surface-memory.ps1). Extend their coverage where necessary. Record revision, graphics API, quality, resolution, MSAA, device clocks and thermal state. Interleave baseline and candidate in the same session using a temporary switch, reverse order and repeat. Use fixed clocks for attribution and free clocks for user experience. Include enough frames for multiple scan and reflection cycles. Save matched image pairs and absolute differences, especially at page boundaries, mixed-room blocks and moving door edges. Record new measurements in each package's performance log. Let the Baked GI plan own the multi-door fixture and variant comparison. Reuse its fixtures for R4 scaling.
