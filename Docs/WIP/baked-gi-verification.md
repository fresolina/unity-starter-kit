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

Review of 0221412 on 2026-12-16. The full room-storage fixture was cancelled after the CLI timeout and has no final result. Both BakedGiStorageTests passed separately. Four of five BakeChanges tests passed. The combined lamp case exceeded Unity's per-test timeout without reporting an equality failure.

- [ ] Split [BakeChangesTracesAMovedAnAddedAndADeletedLampAlone](../../packages/baked-gi/Tests/Editor/BakedGiRoomStorageTests.cs#L370) into independent move, add and delete cases. It took 219 seconds against a 180-second test limit. Seed deletion with the added lamp present in the warm cache. Preserve the sequence in a smaller fixture to catch stale state across successive edits. Rerun the five original scenarios and the room-storage fixture. Increasing the CLI timeout alone cannot fix this failure.
- [ ] Collect per-test durations for BakedGiRoomStorageTests. Separate fast key and planning assertions from full GPU bake comparisons. Preserve the full suite and verify that reduced fixtures still catch deliberately invalid cache hits.

- [x] Capture the local Editor reference for Rooms and Playground2. Save matched HDR baselines in room 7, the stone cellar and cabin. Record camera transform, exposure, pipeline, MSAA, sun, lamps and door settings. Confirm unchanged captures are repeatable before comparing changes.
- [x] Add a combined regression in packages/baked-gi/Tests/Editor using two rotated copies with the same room names and separate switches. In BakedGiRoomStorageTests change just one switch and assert that the other copy's ownership and mask values remain stable.
- [x] Test moving door attachments crossing a thin frame. Sample both sides through the swing and assert no unrelated room contributes. Reuse the sealed-room fixtures. Investigate physical gaps, assignment, filtering and direct masks separately.
- [ ] Reproduce the baseline from a clean checkout with linked samples. Record commit, settings and scene hashes alongside views.txt. Generate two independent sets with scripts/BakedGiShots.cs and compare them before comparing revisions. The local before folder is ignored and cannot identify the baseline on another machine.
- [ ] Repeat each affected view with doors closed, halfway and open, a bright exterior, lamps toggled and MSAA off and on. Compare linear HDR differences and inspect edges in motion. If light leaks, check physical closure, chart ownership, filter donors and direct masks separately. Record a minimal reproducer and keep the case open until fixed.
Baselines: `scripts/BakedGiShots.cs` renders and compares the three views with doors closed, halfway and open, lamps on and off,
and MSAA 1 and 4 (usage in its header). It writes to `project-demo/VisualChecks/Baked GI/<set>/`, which is not committed, and `views.txt`
there records the cameras, doors, lamps, sun and pipeline. Post processing is off, so no exposure applies. Two renders of one commit
differ by 0 % in the cabin and room 7, and by at most 0.03 % (10 pixels) in the cellar. The set `before` is the state at this
branch's start. Edges in motion are not covered by the script: look at them in play mode.

- [ ] Rebuild a RoomShell twice, undo and redo, then save and reopen the scene and regenerate the cabin prefab twice. Check MeshFilter references, chart counts and live mesh counts after clearing undo history in a disposable scene. RoomShellEditor creates scene meshes while CabinBuilder persists them by name. Exercise distinct materials with identical display names and verify that neither subasset is lost or swapped.
- [ ] Review the Unity 6000.7 deprecations in RoomShellEditor and RoomDoorLight before migrating occlusion culling. Compare visibility on both sides of moving doors with the existing portal setup on each target. Keep culling changes separate from GI ownership. Check the serialized FeaturePlaque.Section and SurfaceGallery.Sign fields against their assets before addressing the separate CS0649 warnings.

## Release checks

- [ ] Compare separate and grouped room faces on identical generated layouts. Rebuild both fixtures explicitly. Check UVs, normals, colliders, door anchors, chart coverage and zero unexpected cuts. Measure draw calls, mesh bytes and frame time on desktop and Quest.
- [ ] For the shared versus separate floor fixture in step 2, measure player load time and mesh bytes. Capture both wall faces and inspect UV continuity, triangle coverage and padding. Keep defaults unchanged unless the comparison supports a switch.
- [ ] Run standalone desktop and Quest builds and a WebGPU load check. Run the built players through repeated scene entry, disable and re-enable. Verify fitted surfaces and moving door edges on device. Use the standalone comparison from step 2 for the same captures. Compare memory and frame times with the matching baseline. Record untested devices explicitly.
Record failures as regression tests and leave final cleanup to the parent plan.

Release checks, 2026-12-16: **not run**. A Windows development player with the Rooms and Playground2 scenes was still compiling
shader variants after more than 35 minutes and the build was cancelled, so no player has been run: desktop, Quest and WebGPU
are all untested, as are repeated scene entry, door edges in motion and the memory and frame-time comparison. The packed bake
has only been read in the Editor. The WIP files stay until these and the other open boxes are done.
