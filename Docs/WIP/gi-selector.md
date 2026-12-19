# GI Selector for Playground2

Use one copy of Playground2 to try different GI solutions with the same geometry, lights, sky and gameplay.
Keep the integration in `project-demo/Assets/Demo` so each package still works on its own. Keep Baked GI as
the default for the demo.
Paths under `Scripts/` and `Editor/` below are relative to that demo folder. The
[level designer guide](../GUIDE.md#switching-gi-in-playground2) covers the current Inspector workflow.

## 1. Editor switching and materials

- [x] Add `Scripts/GiSelector.cs` and `Editor/GiSelectorEditor.cs`. Install **Global Illumination** in
  `Assets/Playground2/Playground2.unity`. Keep the existing Baked GI volume and add Simple GI, Precomputed
  Radiosity and Traced Surface GI. Select one system at a time, or URP with all four off.
- [x] Keep the materials out of the scene file. It holds the choice and the original materials: `Scripts/GiMaterials.cs` puts the chosen solution's on and takes
  them off, and `Editor/GiSelectorHooks.cs` calls it when a scene opens, is saved, enters or leaves Play mode or is loaded in it, and when scripts reload. A switch
  then changes two or three lines, where it had changed 5,800. A build's copy of the scene keeps them (`GiMaterials.Keep`).
- [x] Resolve Lit materials in `Scripts/GiMaterials.cs`. Share copies, preserve source assets
  and procedural material exceptions, and leave flame and unlit shaders alone. Simple GI and Traced Surface GI
  use generated textures with their own Lit templates. Refresh from the original assets on demand.
- [x] Bake Radiosity, build Traced Surface GI geometry and rebuild and fully rebake Baked GI. All three use
  50 cm texels in Playground2. Save and reopen with Baked GI selected. Verify that its 22 stale geometry
  inputs are gone and that neither its geometry nor its lighting reports stale inputs.
  Precomputed Radiosity was removed from the selector and the repository on 2026-12-19.
- [x] Run `scripts/CheckGiSelector.cs` in the saved scene. Check all five choices, material mappings,
  loaded data and Undo/Redo. Verify saving and reopening a non-default choice as well as the default.

- [x] Add Texel Linked GI as the sixth choice, with its own rooms, openings and 25 cm texels. What is still wrong with its light here is listed in
  [what is left of it](texel-linked-gi-next.md), Faults in the light.

**Open verification note.** The full Baked GI bake reported one block reached by more than four lamps.
The dimmest contribution is omitted there. Keep this separate from stale data when judging comparisons.
The current Editor checks do not cover player builds or Quest.

## 2. Bake management

- [ ] **Report readiness per solution.** Extend `GiSelectorEditor` with separate geometry and lighting
  status. Reuse the Baked GI and Traced GI builders' and bakers' `StaleReasons` checks through public
  Editor entry points. Check each system against its own material
  setup so switching alone never invalidates a bake. Distinguish missing, stale, current and unnecessary
  data. URP and Simple GI need no bake. Traced GI can run with geometry alone.
- [ ] **Bake each solution with its own materials on.** A volume can be selected and baked while another solution is chosen, and then reads that one's materials: Texel
  Linked GI baked under Baked GI took the procedural surfaces' estimated colours for their textures', up to 0.09 off, and every room was reported as changed once it was
  chosen (2026-12-18). Until then: choose the solution, then bake it.
- [ ] **Expose individual actions, then Bake All.** Use `TexelLinkedGiBaker`'s, `TracedGiBuildJob.Start`,
  `TracedGiBaker.Start`, `BakedGiBuildJob.Start` and `BakedGiBaker.Start` as applicable. Run one job at a
  time, wait for success before dependent work, and show progress and failures. Restore the original
  selection and materials on completion, cancellation or error. Preserve each solution's own output files.
- [ ] **Verify invalidation and recovery.** Extend `scripts/CheckGiSelector.cs` or add an Editor test fixture.
  Move a static wall, change a bounce material, move a Mixed light, then move a dynamic light. Check that
  only affected stages become stale. Test missing data and interruption between stages. After a successful
  run, save, reopen and switch through all solutions without another rebuild.

## 3. Player builds and runtime switching

- [ ] **Verify the ordinary build first.** Exercise `GiSelectorBuild.OnProcessScene` for each saved choice.
  Check that only the chosen solver and its data ship, URP has none, and inactive Baked GI volumes cannot
  install cut meshes. Inspect the build report and run each build with its expected shaders and materials.
- [ ] **Add an opt-in comparison build.** After readiness checks work, keep the selector and the required
  solvers, shader variants, original meshes, material mappings and baked data in this build. Prepare these
  references in the Editor. Check availability before disabling the active solution. Leave unavailable
  choices disabled with a reason. Keep the ordinary build's size and behaviour unchanged.
- [ ] **Switch in Play mode and on Quest.** The materials are switched by code that a player can run (`Scripts/GiMaterials.cs`); choosing the volume is still the
  Inspector's.
  Release the old solver's globals, keywords, buffers and vertex streams, restore meshes, apply materials,
  then activate the next solver. Wire the demo settings and `Scripts/PlaygroundPerformance.cs` to the active
  solution. Preserve camera, sky, lights and door state. Show which lights and doors affect each solver.
- [ ] **Stress the transition.** Cycle every pair of choices, including URP, with doors open and shut,
  texture caching on and off, and repeated Play sessions without domain reload. Check both eyes on Quest 3.
  Require correct lighting after settling, no missing shaders, no leftover meshes or double lighting,
  no growing resource counts and no console errors.

## 4. Visual comparisons

- [ ] **Capture a repeatable scene.** Reuse the view and contact-sheet workflow in
  `packages/simple-gi/Editor/VisualChecks.cs`. Start with Editor switching once step 2 passes. Save camera
  poses for the cabin, cellar and exterior. Fix exposure, time, sky, light intensities, door state, quality
  and resolution. Freeze flicker and wait for generated textures and each solver to settle.
- [ ] **Add Capture and Compare All.** Save full-resolution images and a sheet with one column per solution
  and one row per view and lighting case. Include daylight, sunset, night and fireplace cases. Label unsupported
  features and missing data. Compare repeat captures against themselves and restore all scene settings even
  when a capture fails. Check the same cases in the comparison player after step 3.

## 5. Quest 3 benchmarks

- [ ] **Automate matched runs.** Extend `Scripts/PlaygroundBench.cs` and `scripts/quest-playground-bench.ps1`
  after step 3. Use step 4's poses and lighting cases. Fix stereo resolution, quality and foveation. Warm up
  each solver and interleave rounds with URP as the reference. Record the actual procedural rendering path.
- [ ] **Separate steady-state cost from transitions.** Collect CPU and GPU frame times, per-stage GPU costs
  where supported, memory, baked data size and bake duration. Time first light and convergence after a light
  change. Measure switching separately. Cross-check memory and frame times in single-solution builds so
  resident comparison data does not distort the results.
- [ ] **Publish reproducible results.** Include device settings, revision, run order, reference drift, spread
  and unavailable counters. Keep measured results in the relevant package performance logs. Update
  [PLAN](../PLAN.md) and [GUIDE](../GUIDE.md) as features land. Remove this plan and repair incoming links
  after the remaining checks pass.
