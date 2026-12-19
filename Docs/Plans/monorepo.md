# One repository for all packages

Status: carried out on 2026-12-02 and merged into `main`, after the starter kit's release 1.1.0. The Cabin's side is merged into its
branch `feature/gi-playgrounds`.

Precomputed Radiosity and Traced Surface GI, which this plan moved, were removed on 2026-12-19. What it says of them is history.

**Left to do:**

- Try the demo with the headset on: walking, the controllers and the menu. The smoke test ran all eight scenes on a Quest 3 without
  errors (README, Verified), but only looked at them from one place.
- Simple GI is too slow for the Quest: see its design document. Not a priority.
- Archive `simple-gi`, with a pointer here.

**Much later: CI, once Unity 6.7.0 is released.** Nothing to do before that; `scripts/build-web.ps1` builds the web version meanwhile.

- Check whether GameCI has an image for 6000.7.0f1 (`unityci/editor` on Docker Hub), or whether `unity/editor-base` works without a
  floating licence server by then (CI cannot build 6.7 yet, below).
- Move the demo and the packages to the release version.
- Add the `PAGES_DEPLOY_KEY` secret and set the repository variable `BUILD_WEB_IN_CI` to `true`.
- Make the web build smaller: its data file is 86 MB, and GitHub refuses files over 100 MB. Sponza is most of it.

**What turned out differently from the plan below:**

- *Quality levels instead of extra renderers.* The GI scenes keep their old pipeline assets, as the levels "GI Mobile" and "GI PC". MSAA
  and shadow map sizes are the asset's, not the renderer's, so extra renderers could not have kept the look. Opening a scene in the
  Editor switches to its level. Later, when every scene had moved to the GI levels, the other two were removed and these became the
  demo's only levels, "Mobile" and "Desktop".
- *Traced Surface GI had a second obstacle on WebGPU*: its compute shader did not compile there, as a barrier
  (`workgroupBarrier`) was not in uniform control flow. Fixed 2026-12-04 by unrolling the loop around it, so packing the buffers is what is left.
- *Android had no XR at all in this demo*; OpenXR was set up for Windows only.
- *Lotec.Utils went to The Cabin, not to the starter kit.* The kit uses none of it and The Cabin was its only user. It also held two shaders
  that 14 of the game's materials use, which the plan had missed.
- *The menu leaves out what a device cannot run*, and its tooltip gives the reason, rather than greying it out.

Move the packages of `simple-gi` (Simple GI, Precomputed Radiosity, Traced Surface GI, Dynamic Sky) into
this repository, next to the starter kit, with one demo project that tests them all on desktop, Quest 3
and the web. Take over what is still used of Lotec.Utils.

The goal is one set of project, URP and XR settings instead of one per repository, and every package
tested on every platform. It is not one big package: a game still installs only the packages it wants.

## Decisions

- **One repository and one demo project, separate packages.** No package refers to another. Unity
  cannot resolve a git dependency between packages, and a game that wants the sky should not get XRI
  and the netcode. Code that combines packages lives in the demo.
- **Everything is Acurati.** Lotec Software is the same owner's old name. The kit becomes
  `com.acurati.starter-kit` before the move (phase 0); the GI and sky packages have the name already.
  After that, package names, namespaces and GUIDs stay, so the move itself changes only paths.
- **Unity 6000.7**, which the GI and sky packages and The Cabin already need. The kit keeps
  `"unity": "6000.6"` only if it is still tested there; otherwise it becomes 6000.7 too.
- **The web build uses WebGPU only**, so compute shaders work. No WebGL 2 fallback: it would double the
  shader variants and show the GI scenes unlit. A browser without WebGPU gets a message.
- **XR is optional everywhere.** No GI or sky package depends on an XR package. Headset tests run only
  when a headset is found, and are reported as skipped, not failed, when none is.

## Layout

| Path | Comes from |
| --- | --- |
| `packages/starter-kit/` | `package/` |
| `packages/simple-gi/` | `simple-gi: package/` |
| `packages/precomputed-radiosity/` | `simple-gi: radiosity/package/` |
| `packages/traced-surface-gi/` | `simple-gi: traced-surface-gi/package/` |
| `packages/dynamic-sky/` | `simple-gi: sky/package/` |
| `project-demo/Assets/Gi/` | Sponza and Rooms Sky from `simple-gi: project-demo/Assets/` |
| `project-demo/Assets/_Samples/<package>/` | a local junction per package to its `Samples~`, not committed |
| `Docs/<package>/design.md` | each GI package's and the sky's `docs/design.md` |
| `scripts/LeakSweep.cs` | `simple-gi: scripts/` |
| `server/` | unchanged, except the plugin's output path |

## What a rehearsal showed

Done on 2026-12-02 in throwaway clones (since deleted): both histories laid out as above and merged, all
five packages added to this demo, opened in 6000.7.0b11 on Windows (Direct3D 12).

- The merge had no conflicts. The repositories share no asset GUIDs. `git log --follow` reaches back
  past the import.
- All packages compile together, with no C# errors or warnings, and the five EditMode test assemblies
  report no failures.
- **`Anime.shader` breaks on 6.7**: `undeclared identifier 'UseNormalMap'` in URP's
  `DepthNormalsPass.hlsl`. It also warns that `SurfaceInput.hlsl` is deprecated.
- **The GI bakes lost their LFS rule.** It is in nested `.gitattributes` files that the move leaves
  behind, so the rules must be in the root file *before* the merge.
- 6.7 upgrades the kit's sample materials (URP material version 10 to 11) when they are imported.

Not tried: play mode, how any scene looks, an Android or web build, and the headset.

## Known problems to solve

### WebGPU limits

WebGPU guarantees 8 storage buffers per shader stage. The browser on the development PC offers 16 (Chrome
156, NVIDIA Pascal). Counted from the shader source and what the C# code binds:

| Package | Storage buffers, largest pass | On WebGPU |
| --- | --- | --- |
| Precomputed Radiosity | 8 (inject) | Fits |
| Simple GI | 11 (trace) | Fits only where the browser offers more than 8 |
| Traced Surface GI | 20 (trace), 12 (schedule, compose, probe trace) | Trace does not fit, even on the development PC |
| Dynamic Sky | none, fragment shaders only | Fits |

The lit shaders' fragment stage has the same limit, shared with URP's own buffers. Count it from the
compiled shaders in phase 5.

**Traced GI can reach 8, and it is mostly mechanical.** Its buffers are many because each table has its
own, not because the passes need that much separate data. Three changes, in order:

1. **One buffer for the static tables.** The record, texel, chart, block, tile and cell tables are written
   once at load and only read after that. Put them one after the other in a single `uint` buffer, with an
   offset each in the constants, behind accessor functions. A `float2` is read with `asfloat`.
2. **One buffer for the static geometry.** The BVH nodes and triangles and the sample positions and
   normals are all 16 bytes an element: one `uint4` buffer.
3. **One buffer for Schedule's counters** (cells needed, layers wanting, levels pending, list counts), and
   the 33 cell ranks as constants.

| Pass | Now | After 1 | After 2 | After 3 |
| --- | --- | --- | --- | --- |
| Trace | 20 | 10 | 7 | 7 |
| Schedule | 12 | 10 | 10 | 6 |
| Compose | 12 | 7 | 7 | 7 |
| Probe trace | 12 | 7 | 6 | 6 |
| Fade | 9 | 5 | 5 | 5 |
| Direct | 8 | 7 | 4 | 4 |

Only Trace is over 16, so step 1 alone is enough for a browser that offers 16, and even for one that offers
10. All three steps reach the 8 that every browser with WebGPU has.

- Estimate: about a day for step 1, and two to four days for all three with tests and measurements.
- The baked files keep their format: the packing happens when the buffers are filled at load.
- Step 2 is the one that can cost speed, since the BVH walk is the hot loop. Measure it on the PC and the
  Quest 3 against the commit before, and log it in the design document's performance log.
- Step 3 touches what the runtime reads back and clears (`_layerWanting`, the list counts for the indirect
  arguments), so it is the one that can go wrong in logic rather than in indexing.
- A packed buffer must stay under WebGPU's default of 128 MB for one storage buffer binding. Check the size
  for a large scene.
- Not checked: whether the shaders compile for WebGPU, and whether the atomics and the light texture's
  format work there.

It is a project of its own and **does not block the migration**. Until then Traced GI must detect the limit,
log one clear warning and stay off, and its scenes are left out of the web build. Simple GI's trace (11) can
be brought to 8 the same way: five of its tables are `uint2` and can share a buffer.

WebGPU also has no synchronous readback. Simple GI's `BoxCoverage.Capture` calls `GetData` when boxes are
collected, so it needs an asynchronous path. `DynamicSky.UpdateAmbientNow` waits too, but is only for
tests and tools.

### CI cannot build 6.7 yet

There is no GameCI image for any 6000.7 version (Docker Hub, 2026-12-02); 6000.6.0f1 has one. Moving the
demo to 6.7 therefore stops `webgl-pages.yml` until there is another way to build it.

**Unity's own image, `unity/editor-base`** (public beta,
[announcement](https://discussions.unity.com/t/build-unity-projects-in-docker-with-the-new-unity-editor-base-image-beta-now-available/1742375),
[manual](https://docs.unity.com/en-us/engine/6000.7/manual/building-and-publishing/docker)) cannot replace
GameCI here yet:

| | What it gives | For this repository |
| --- | --- | --- |
| Versions | 6000.7 and later | Right. The manual's examples use 6000.7.0f1; beta Editors are not mentioned |
| Platforms | Web, Android, Linux, and Windows and macOS with CoreCLR | Right |
| Contents | Ubuntu and the Unity CLI; the Editor is installed when you build your own image | An image to build and store, 6 GB or more |
| Licence | A floating licence server; the manual rules out named users and serials | **Blocks it.** The repository's secrets are a licence file and an account |
| Runner | The manual covers self-hosted runners only, and asks for 8 cores and 16 GB | The workflow runs on GitHub's own runners |

Unity staff say in the thread that Personal licences are fine with the image, but the question of how a
Personal user gets a floating licence had no answer when this was written.

What to do instead, in this order:

1. **Build on the development PC for now.** It has the Editor and a working licence. A script builds the web
   version and pushes it to the preview site. To start it by itself on a release, the same PC can be a
   self-hosted GitHub runner.
2. **When GameCI has a 6000.7 image**, go back to the present workflow; only the version changes.
3. **Look at `unity/editor-base` again** when Unity documents it for licences without a licence server.

The site cannot be published from CI today in any case: the repository has no `PAGES_DEPLOY_KEY` secret.

### Exposure is one setting for the whole project

`simple-gi`'s demo has URP's **Use Exposure** on and lights in physical units; this demo has it off. One
project has one value. Turn it on, since The Cabin and the sky need it, then:

- `FlameVolume` already follows it. `Anime.shader` does not and must.
- The kit's sample scenes must be checked, and given a fixed exposure or relit if they change.

### Different pipeline settings

| | Kit, PC | Simple GI, desktop |
| --- | --- | --- |
| Rendering path | Forward+ | Forward |
| MSAA | off | 4x |
| Extra renderer features | SSAO | Simple Auto Exposure |

Keep the kit's two quality levels (Mobile, PC) as the project's. Bring the GI renderers in as extra
renderers on those pipeline assets, picked by the cameras of the GI scenes, so a feature of one package
never runs in another's scene. Only one GI package may be active at a time.

## Phases

Each phase is a pull request that leaves `main` working. Phases 5 to 7 are independent of each other.

### 0. Clear the way

- Merge the open release pull request (1.1.0), so the kit's history up to here is released under the old
  layout.
- Merge `rename-to-acurati`, and change The Cabin with it: the package name in its manifest, and the
  namespace in the scripts that use the kit. It points at this working folder, so it breaks as soon as the
  rename is checked out here.
- Leave `baked-shadows-design` in `simple-gi` unmerged. It is one commit that adds 84 lines to Traced GI's
  design document, and can be picked up after phase 2 (below).
- Start no new branches in `simple-gi` from here until phase 2 is merged.

**Done when** neither repository has unmerged work that touches the folders to be moved, except that commit.

### 1. This repository, in its new shape

Still only the starter kit, still 6.6.

- `git mv package packages/starter-kit`.
- Follow the path in `Packages/manifest.json`, the build scene list, `server/build-plugin.ps1`,
  `scripts/setup-samples-link.*`, the workflows, `.release-please-config.json`, and the docs (`AGENTS.md`,
  `README.md`, `PLAN.md`, `networking.md`, `server/README.md`, the package's own README).
- The samples scripts make `Assets/_Samples/<package>` for each folder in `packages/` that has a
  `Samples~`, so a new package needs no change there. CI copies the same way.
- release-please: the component `.` becomes `packages/starter-kit`, without a component in its tag, so
  tags go on as `1.2.0`. `webgl-release.yml` reads the version under `"."`: change it with the rest.
- Add `*.radiosity.bytes` and `*.tracedgi.bytes` to the LFS rules in the root `.gitattributes`.
- Update The Cabin's `file:` path to the kit.

**Done when** the tests pass, the demo plays, and the release pull request that follows proposes the right
version and no old changes.

### 2. Import simple-gi with its history

1. In a clone of `simple-gi`, on a branch: `git mv` everything to the layout above, and remove what this
   repository already has (project settings, workflows, root files, the nested `.gitattributes`). `docs`
   and `Docs` are the same folder on Windows, so move through a temporary name.
2. Run `git lfs fetch --all` there. In this repository, add the clone as a remote, fetch its LFS objects,
   and merge with `--allow-unrelated-histories`.
3. Check that `git lfs ls-files` lists the five baked files and that they are not pointer text on disk.
4. Merge `simple-gi`'s `AGENTS.md` into this one: the mirrored files, the rules for the URP Lit copies, the
   performance checks and the leak sweep.
5. Take `simple-gi`'s versions of the Pages scripts. They add release notes to the site, and fix
   `tr '-_'`, which fails in this repository's `webgl-pages.yml`.
6. Add the four packages to release-please as components with their name in the tag
   (`dynamic-sky-0.1.0`). Its commits are attributed by the paths they touch, so the imported history,
   which touches the old paths, should add nothing to the changelogs. Check that in the release pull request.

**The baked shadows design** can come in at any later time. Fetch its branch from `simple-gi`, then
`git cherry-pick fc314ba`: Git finds the document at its new path, since the import keeps the history. Tried
on 2026-12-02 in a clone with the document moved, without conflicts. The old repository keeps the branch when
it is archived.

**Merge this pull request with a merge commit, not a squash**, or the history is lost. Keep the old
repository: archive it with a pointer here once phase 4 is done.

**Done when** the packages are in `packages/`, not yet in the demo's manifest, and the kit still works.

### 3. One demo project on Unity 6.7

- Upgrade the demo to 6000.7 with the package versions The Cabin uses on it (Input System 6.7.0, uGUI
  2.7.0, OpenXR 1.19.0, Composition Layers 2.6.1, Test Framework 1.9.0, Pipeline 1.0.1). Commit the
  upgraded materials separately.
- Fix `Anime.shader`, both the error and the deprecated include.
- Add the four packages and Sponza to the manifest, and the packages to `testables`.
- Settle exposure and the pipeline settings as described above.
- Render Simple GI's visual checks in the old project first, then here, and compare the contact sheets.
  Do the same by eye for the kit's samples, the Rooms and the cabins.

**Done when** there are no errors or warnings, all tests pass, and every scene looks as it did in its old
project or the difference is explained.

### 4. One way into every scene

- A scene list in the demo's Bootstrap scene, made from the build scene list, that opens any sample: the
  kit's, the network demo, Simple GI, Sponza, Radiosity, Traced GI and Rooms Sky.
- The kit's Player prefab in each, added by the demo rather than the sample scenes, so the GI packages'
  samples still work without the kit. It brings desktop, VR and point and click at once.
- A scene says what it needs (compute shaders, a number of storage buffers). The list greys out what the
  device cannot run, with the reason.

**Done when** every scene can be opened and walked through on the desktop from one start.

### 5. Web build with WebGPU

- Install the Web module for 6000.7. It is not on this machine (6000.6 has it).
- Set WebGPU as the only graphics API for the Web platform.
- Set compression to Gzip with the decompression fallback. GitHub Pages sends no Brotli headers, and the
  demo is set to Brotli without the fallback.
- Make Simple GI's coverage readback asynchronous, and have each GI package check the storage buffer limit
  before it starts.
- Count the storage buffers of every compiled compute and lit shader for WebGPU, and replace the table
  above with the result.
- Check that the Rust plugin (`liblsk_plugin.a`) still links with 6.7's toolchain; rebuild it if not.

**Done when** the kit, sky, Radiosity and Simple GI scenes run in Chrome with a clean console, and Traced
GI's are greyed out with the reason.

### 6. Quest 3

- `scripts/quest-smoke.ps1`: finds `adb` and a headset, builds, installs, opens each scene in turn, and
  saves a screenshot, the log and the frame times. **With no headset it prints "skipped: no headset" and
  exits with success.** It is run by hand, never by CI or the EditMode tests.
- A test that needs a running XR display calls `Assert.Ignore` without one.
- Look at each scene in both eyes. Traced GI has been measured on a Quest 3 in The Cabin. Simple GI,
  Radiosity and the sky have not been run on one, as far as their design documents say.
- The network demo has no Android plugin (only Windows and Web), so it is greyed out on the headset. Building
  one is separate work.

**Done when** each package's README says what was verified where, in this table:

| Package | Windows | Quest 3 | Web (WebGPU) |
| --- | --- | --- | --- |
| Starter kit | | | |
| Dynamic Sky | | | |
| Simple GI | | | |
| Precomputed Radiosity | | | |
| Traced Surface GI | | | not until its buffers are packed |

### 7. Lotec.Utils

Not imported as a package. Its interaction system (`Interactable`, `Interaction`, `Grab`, the managers) is
what the kit's replaced. What The Cabin still uses:

| Part | Goes to |
| --- | --- |
| `NotNull` and the other attributes, `MonoBehaviour2`, the interface drawers | the starter kit |
| Triggers (`Condition`, the action types) | the starter kit, if its own conditions and actions cannot replace them; otherwise The Cabin is ported to those |
| Lighting scenarios | The Cabin, its only user |

- Move the scripts with their `.meta` files, so scenes keep their references. Types stored through
  `[SerializeReference]` also record their assembly and namespace: give those `[MovedFrom]`.
- First sort out the main checkout, `_packages/Lotec.Utils`. It is on `feat-VolumetricLighting` with 36
  uncommitted changes, and `dev` is 55 commits ahead of `master`. Nothing there is deleted by this plan.
- "Break in room" still uses the old interaction system, so the repository stays available, archived.

**Done when** The Cabin has no `com.lotecsoftware.utils` in its manifest and plays as before.

## The Cabin along the way

Its manifest points at absolute paths in both repositories. Phase 1 changes the kit's path, phase 2 Traced
GI's, and phase 7 removes Lotec.Utils. Change each in the same sitting as the phase, and open the game once
to check.

## Going back

Phases 1 and 3 to 7 are ordinary commits and can be reverted. `simple-gi` is left untouched until it is
archived, so before that, undoing phase 2 is reverting its merge and pointing The Cabin at the old path.
If a package ever needs its own repository again, its folder can be split out with its history.

## To decide

- **The repository's name.** `unity-starter-kit` becomes one of five packages. Renaming is optional; GitHub
  redirects the old address.
- **The prefix `lsk`**, for Lotec Starter Kit, is still in the USS classes and variables (`.lsk-ui`), the
  native plugin and the server's crates. Changing it breaks games' own skins and needs the plugin rebuilt.
