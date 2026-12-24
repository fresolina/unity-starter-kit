# Baked GI verification

Use this temporary checklist with the [Baked GI plan](baked-gi.md). Re-run affected cases after
each change. Keep numeric benchmarks in
the [performance log](../baked-gi/performance.md).

## Run the checks

From the repository root run `dotnet build project-demo/project-demo.slnx` and inspect diagnostics.
From project-demo with clean scenes and a graphics device run
`unity command "test run" --mode editor --filter Acurati.BakedGi.Tests.Editor --filter-type Assembly --timeout 3600`.
The room-storage fixture alone exceeded 20 minutes during review. If the CLI times out, check Logs/Editor.log for the matching run's completion before retrying. A timeout does not establish a pass or failure. For generated rooms run
`unity command "script run" --file <absolute-path-to-scripts/RoomShellCheck.cs> --entry RoomShellCheck.Run --timeout 300`.
Require zero cuts and one room per chart for both layouts. Count charts independently of renderers for grouped meshes. Use the existing shared-floor and padding
assertions in BakedGiRoomStorageTests as the reference for imported geometry.

## Remaining checks

- [x] Split the lamp edits into independent tests and retain the sequence in one room. All eight BakeChanges cases passed without changing the per-test timeout. The sequence took 5.3 seconds and the longest case took 139 seconds.
- [x] Run the complete room-storage fixture with the extended CLI timeout. All 39 passed. All five storage tests passed separately. RoomShellCheck reported zero cuts with 98 and 106 charts.

- [x] Capture the local Editor reference for Rooms and Playground. Save matched HDR baselines in room 7, the stone cellar and cabin. Record camera transform, exposure, pipeline, MSAA, sun, lamps and door settings. Confirm unchanged captures are repeatable before comparing changes.
- [x] Add a combined regression in packages/baked-gi/Tests/Editor using two rotated copies with the same room names and separate switches. In BakedGiRoomStorageTests change just one switch and assert that the other copy's ownership and mask values remain stable.
- [x] Test moving door attachments crossing a thin frame. Sample both sides through the swing and assert no unrelated room contributes. Reuse the sealed-room fixtures. Investigate physical gaps, assignment, filtering and direct masks separately.
- [x] Capture and compare two local HDR sets on the clean ae44a98 revision with linked samples. Record commit, scene and pipeline hashes in revision.txt next to views.txt. The ignored sets are ae44a98-a and ae44a98-b.
- [ ] Repeat each affected view with doors closed, halfway and open, a bright exterior, lamps toggled and MSAA off and on. Compare linear HDR differences and inspect edges in motion. If light leaks, check physical closure, chart ownership, filter donors and direct masks separately. Record a minimal reproducer and keep the case open until fixed.
Baselines: `scripts/BakedGiShots.cs` renders and compares the three views with doors closed, halfway and open, lamps on and off,
and MSAA 1 and 4 (usage in its header). It writes to `project-demo/VisualChecks/Baked GI/<set>/`, which is not committed, and `views.txt`
there records the cameras, doors, lamps, sun and pipeline. Post processing is off, so no exposure applies. The two sets establish repeatability on one revision. Capture the same matrix on both sides of any lighting change. Inspect moving edges in Play Mode.

- [ ] Rebuild a RoomShell twice, undo and redo, then save and reopen the scene and regenerate the cabin prefab twice. Check MeshFilter references, chart counts and live mesh counts after clearing undo history in a disposable scene. RoomShellEditor creates scene meshes while CabinBuilder persists them by name. Exercise distinct materials with identical display names and verify that neither subasset is lost or swapped.
- [ ] Playground has one block of the light texture that five lamps reach since its fires have the light of real ones (2026-12-24), so the bake leaves the dimmest out there and reports it. No range mends it: the block mixes small pieces of
  the cabin and of the house. To try: when the light texture is laid out, keep small charts of rooms with different lamps out of one block.
- [ ] Review the Unity 6000.7 deprecations in RoomShellEditor and RoomDoorLight before migrating occlusion culling. Compare visibility on both sides of moving doors with the existing portal setup on each target. Keep culling changes separate from GI ownership. The CS0649 fields in FeaturePlaque.Section and SurfaceGallery.Sign are populated by Playground and Gallery scene serialization. Preserve the serialized names.

## Release checks

- [ ] Compare separate and grouped room faces on identical generated layouts. Rebuild both fixtures explicitly. Check UVs, normals, colliders, door anchors, chart coverage and zero unexpected cuts. Measure draw calls, mesh bytes and frame time on desktop and Quest.
- [ ] For the shared versus separate floor fixture in step 2, measure player load time and mesh bytes. Capture both wall faces and inspect UV continuity, triangle coverage and padding. Keep defaults unchanged unless the comparison supports a switch.
- [x] Run the [development player probe](../../scripts/GiPlayerProbe.cs) on Windows D3D12, Quest 3 Vulkan and WebGPU. Each loaded Rooms and Playground twice, disabled and enabled the volume, enabled masks late, changed doors and recovered from a released light texture. Check the [timings](../baked-gi/performance.md#2026-12-17--player-load-checks). Only the isolated validation build limited graphics shader variants. The compute kernels were unchanged.
- [ ] Repeat on release configurations with full graphics shader variants. Verify fitted surfaces, inspect moving door edges and compare peak memory and frame times with matching baselines. Reuse the standalone comparison from step 2.
- [ ] In the browser check whether the auto exposure's meter gets a valid reading after a cold Playground load. The short WebGPU test logged a warning after five seconds with just one camera view rendered. Record time to first reading separately from Baked GI load.
Record failures as regression tests and leave final cleanup to the parent plan.
