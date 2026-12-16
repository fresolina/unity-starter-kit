# Baked GI verification

Use this temporary checklist with the [Baked GI plan](baked-gi.md). Re-run affected cases after
each change. Keep numeric benchmarks in
the [performance log](../baked-gi/performance.md).

## Run the checks

From the repository root run `dotnet build project-demo/project-demo.slnx` and inspect diagnostics.
From project-demo with clean scenes and a graphics device run
`unity command "test run" --mode editor --filter Acurati.BakedGi.Tests.Editor --filter-type Assembly --timeout 1200`.
Use the current command output. For generated rooms run
`unity command "script run" --file <absolute-path-to-scripts/RoomShellCheck.cs> --entry RoomShellCheck.Run --timeout 300`.
Require zero cuts and one room per chart for both layouts. See step 1 before testing grouped renderers. Use the existing shared-floor and padding
assertions in BakedGiRoomStorageTests as the reference for imported geometry.

## Remaining checks

- [x] From a clean checkout with samples linked, open Rooms and Playground2. Save matched HDR baselines in room 7, the stone cellar and cabin. Record camera transform, exposure, pipeline, MSAA, sun, lamps and door settings. Confirm unchanged captures are repeatable before comparing changes.
- [x] Add a combined regression in packages/baked-gi/Tests/Editor using two rotated copies with the same room names and separate switches. In BakedGiRoomStorageTests change just one switch and assert that the other copy's ownership and mask values remain stable.
- [x] Test moving door attachments crossing a thin frame. Sample both sides through the swing and assert no unrelated room contributes. Reuse the sealed-room fixtures. Investigate physical gaps, assignment, filtering and direct masks separately.
- [ ] Repeat each affected view with doors closed, halfway and open, a bright exterior, lamps toggled and MSAA off and on. Compare linear HDR differences and inspect edges in motion. If light leaks, check physical closure, chart ownership, filter donors and direct masks separately. Record a minimal reproducer and keep the case open until fixed.
Baselines: `scripts/BakedGiShots.cs` renders and compares the three views with doors closed, halfway and open, lamps on and off,
and MSAA 1 and 4 (usage in its header). It writes to `project-demo/VisualChecks/Baked GI/<set>/`, which is not committed, and `views.txt`
there records the cameras, doors, lamps, sun and pipeline. Post processing is off, so no exposure applies. Two renders of one commit
differ by 0 % in the cabin and room 7, and by at most 0.03 % (10 pixels) in the cellar. The set `before` is the state at this
branch's start. Edges in motion are not covered by the script: look at them in play mode.

## Release checks

- [ ] Run standalone desktop and Quest builds and a WebGPU load check. Run the built players through repeated scene entry, disable and re-enable. Verify fitted surfaces and moving door edges on device. Use the standalone comparison from step 2 for the same captures. Compare memory and frame times with the matching baseline. Record untested devices explicitly.
Record failures as regression tests and leave final cleanup to the parent plan.

Release checks, 2026-12-16: **not run**. A Windows development player with the Rooms and Playground2 scenes was still compiling
shader variants after more than 35 minutes and the build was cancelled, so no player has been run: desktop, Quest and WebGPU
are all untested, as are repeated scene entry, door edges in motion and the memory and frame-time comparison. The packed bake
has only been read in the Editor. The WIP files stay until these and the other open boxes are done.
