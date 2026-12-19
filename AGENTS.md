# Agent instructions (unity-starter-kit)

This repo holds eight **Unity Package Manager (UPM) packages** in `packages/` and one demo project,
`project-demo`, that consumes them all. Open `project-demo` in Unity to run the demo. The packages are
meant to be imported one by one via Package Manager.

| Package | Folder | Assembly and namespace |
| --- | --- | --- |
| `com.acurati.starter-kit` | `packages/starter-kit` | `Acurati.StarterKit` |
| `com.acurati.simple-gi` | `packages/simple-gi` | `Acurati.SimpleGi` |
| `com.acurati.precomputed-radiosity` | `packages/precomputed-radiosity` | `Acurati.Radiosity` |
| `com.acurati.traced-surface-gi` | `packages/traced-surface-gi` | `Acurati.TracedGi` |
| `com.acurati.baked-gi` | `packages/baked-gi` | `Acurati.BakedGi` |
| `com.acurati.texel-linked-realtime-gi` | `packages/texel-linked-realtime-gi` | `Acurati.TexelLinkedGi` |
| `com.acurati.dynamic-sky` | `packages/dynamic-sky` | `Acurati.DynamicSky` |
| `com.acurati.procedural-materials` | `packages/procedural-materials` | `Acurati.ProceduralMaterials` |

**No package depends on another**: each works alone, none lists another as a dependency, and no C# refers across
packages. The GI packages and the sky meet in `RenderSettings.ambientProbe` and in ordinary lights, and code that combines
packages belongs in the demo. A shader may support another package optionally, in a SubShader with
`PackageRequirements { "<package>" }` before a plain one: Procedural Materials' per pixel shaders read Traced Surface GI that
way. Only the starter kit may depend on XR packages.

**Optional SubShaders** (`PackageRequirements`): such a SubShader has no `HLSLINCLUDE`, as Unity hands a left-out
SubShader's one to the next, and every `#include` of the optional package is written in it, not behind an `#if` in a shared
file, which fails to compile without the package. Test without the package by changing its name in the shaders for a while.
The requirement names no version yet: once a release holds what such a SubShader uses, name that as the minimum.

**To compile**: `dotnet build project-demo/project-demo.slnx`

**To test**: in the open Editor, one package at a time:
`unity command "test run" --mode editor --filter <assembly>.Tests.Editor --filter-type Assembly`. The GI and sky
tests need a graphics device. Explicit performance tests need `--include-explicit true`.

**Tests switched off:** to keep test runs short, `testables` in `project-demo/Packages/manifest.json` lists only what the
current work on Playground2 needs: starter kit, Baked GI, Texel Linked Realtime GI, Dynamic Sky and Procedural Materials. Simple GI, Precomputed
Radiosity and Traced Surface GI are left out (Playground2 uses only Traced Surface GI's `TracedGiAutoExposure`, which has
no tests). Add a package back to `testables` before changing it.

**Implementation plan**: [Docs/PLAN.md](Docs/PLAN.md) — update it when a change adds, removes, or materially changes player-facing behavior or a design constraint. Describe the intended outcome in a few sentences. When editing a section, replace or remove outdated detail and keep permanent design and historical references separate from temporary work. Put Inspector setup in the guide and implementation details in code or API comments. How the packages came to share this repository:
[Docs/Plans/monorepo.md](Docs/Plans/monorepo.md).

**Temporary work** belongs in `Docs/WIP/`. Reuse an existing plan for the same goal. Write ordered Markdown checkboxes with the files or entry points, dependencies, concrete edits, test cases and acceptance criteria needed to implement each step. Check off work as it passes those checks. Keep verification notes here while needed. Record measured results in the package performance log. As changes land, update the package's `design.md` with the high-level behavior and constraints. Keep steps and test diaries out of the design. When the work is complete, remove its temporary plan and verification notes and fix incoming links.

**Level designer guide**: [Docs/GUIDE.md](Docs/GUIDE.md) — the starter kit's, organised by domain; explains how to
set things up in the Unity Inspector and Editor at a high level. Keep it updated whenever a
component is updated.

**Scripting guide**: [Docs/SCRIPTING.md](Docs/SCRIPTING.md) — what the code cannot say for game
code using the kit: which type to start from, how to extend it, and rules that span several types.
Not an API reference: what a member does goes in its XML doc comment. Update the guide when an
entry point, an extension point or a cross-cutting rule changes; a member change needs only its
doc comment.

**Procedural Materials** has its own [packages/procedural-materials/AGENTS.md](packages/procedural-materials/AGENTS.md): how to make a
surface type (always with a per pixel shader as well as baked textures), keep a per pixel shader cheap, and keep what it
draws from shimmering. Read it before adding or changing a type.

**Design documents** of the GI packages and the sky: `Docs/<package>/design.md` — each one's design, rules, current
state and measured costs. Update it with changes to the design. Keep measured results in a separate performance log.

## Repository layout

- `packages/<package>/Runtime/`, `Editor/`, `Tests/Editor/` — runtime code, editor-only code, EditMode tests;
  the demo's `testables` says whose tests run (see **Tests switched off**).
- `packages/<package>/Shaders/`, `ShaderLibrary/`, `Runtime/Resources/` — shaders, shared HLSL, and the compute
  shaders and style sheets loaded by name.
- `packages/<package>/Samples~/` — sample content (scenes, UI, sample scripts).
- `project-demo/` — the Unity project that consumes the packages, via `file:../../packages/<package>`. Its own scenes
  for the GI packages and the sky are in `Assets/Gi/`.
- `.github/workflows/` — release-please, and the web build published to the preview site.
- `scripts/` — developer setup and measuring scripts; `Docs/` — plans, guides and design documents.
- `server/` — the network game server and the client netcode, in Rust (`cargo test` and
  `cargo build --release` there). `server/build-plugin.ps1` builds the Unity plugin into
  `packages/starter-kit/Runtime/Network/Plugins`; rebuild and commit it whenever `server/net` or
  `server/plugin` changes, and bump `VERSION` in `server/net/src/protocol.rs` when the messages,
  the arena or the simulation rules change. See `server/README.md`.

**Samples links (important):** `project-demo/Assets/_Samples/<package>` links to
`packages/<package>/Samples~`, created by `scripts/setup-samples-link.sh` (or the `.cmd` on Windows) and
not committed. Edit sample scripts/UI/scenes through the **package** path
(`packages/<package>/Samples~/...`), not the demo copy.

**The demo's scenes** are listed in `project-demo/Assets/Demo/Demo Catalog.asset`: name, scene, who plays it, and what it needs of
the device. A new demo scene is an entry there, then **Demo > Write Build Scene List**.

**Quality levels:** "Mobile" and "Desktop", each with its pipeline and renderer asset in `project-demo/Assets/Settings`, shared by all
scenes. "Desktop" is the one to commit as `m_CurrentQuality`.

## Namespaces & style

- Use the package's namespace from the table for runtime code, and the same with `.Editor` for editor code.
- Never name classes with two leading uppercase letters (e.g. use `SdfVolume`, not `SDFVolume`),
  except for enums and structs.
- Never write `private` on private methods or fields; it is implicit in C#.
- Private fields start with an underscore (`_`).
- Static fields start with `s_` (e.g. `s_myStaticField`).
- **Statics are reset by default** (the demo enters play mode without a domain reload): put `[AutoStaticsCleanup]` on a
  type with statics and make it, and the types around it, `partial`. Mark what must outlive a play session with
  `[NoAutoStaticsCleanup]` on the field, and say why. A type where everything is kept needs only the field attributes.
  Unity resets on entering and on leaving play mode: after `OnDisable` and `OnDestroy`, and before
  `SubsystemRegistration`. It does not destroy `UnityEngine.Object`s a reset field refers to, and leaves readonly arrays
  as they are. Under `[AutoStaticsCleanup]`, a readonly static without `Clear()` must be marked as kept: otherwise the
  compiler warns (UAL0011) and **nothing in the whole assembly is reset**.

## Scene objects

Logic and visuals live on separate GameObjects, so a model can be swapped for another prefab:
scripts, the `Rigidbody` and any trigger volume on the root (scale 1); `MeshFilter`,
`MeshRenderer` and solid colliders on a `Model` child. Never put scripts on the GameObject with
the Mesh Renderer and Box Collider, prototype primitives included. See the GUIDE's Interaction
section for examples.

## GI and sky packages

**Copies of URP's Lit.** `SimpleGiLit.shader`, `RadiosityLit.shader`, `TracedGiLit.shader`, `BakedGiLit.shader` and `TexelLinkedGiLit.shader` are copies of URP Lit
(17.7). Keep each one's diff from URP's `Lit.shader` to the lines marked with its package's name (`Simple GI`,
`Precomputed Radiosity`, `Traced Surface GI`, `Baked GI`, `Texel Linked GI`), and redo the copies on a URP upgrade, together with the replacements of
URP functions in `ShaderLibrary/`, which must keep URP's signatures:

- `SimpleGiLit.hlsl`: the eleven-argument `GlobalIllumination`, and `InitializeBakedGI`.
- `RadiosityLit.hlsl`: `InitializeBakedGI` and `TransformLightmapUV`.
- `TracedGiLit.hlsl`: the eleven-argument `GlobalIllumination`, `InitializeBakedGI`, `TransformLightmapUV`, and wrappers of
  `MainLightShadow` and `AdditionalLightShadow`.
- `BakedGiLit.hlsl`: the eleven-argument `GlobalIllumination`, `InitializeBakedGI`, `TransformLightmapUV`, and wrappers of
  `MainLightShadow` and `AdditionalLightShadow`; `BakedGiLit.shader` follows `TracedGiLit.shader`, less what a bake does not use.
- `TexelLinkedGiLit.hlsl`: the eleven-argument `GlobalIllumination`, `InitializeBakedGI`, `TransformLightmapUV`, and wrappers of
  `MainLightShadow`, `AdditionalLightShadow` and `CreateAmbientOcclusionFactor`.
- `BakedGiLitForwardPass.hlsl` and `TexelLinkedGiLitForwardPass.hlsl`: the outputs of `LitPassFragment`.

**Files that mirror each other: change them together.**

- Simple GI: `ShaderLibrary/SimpleGiBoxes.hlsl` and `GpuBox.cs`, `BoxRay.cs`.
- Radiosity: `ShaderLibrary/RadiosityCommon.hlsl` and `RadiosityData.cs`, `HemiOct.cs`.
- Traced GI: `Runtime/Resources/TracedGi/TracedGiUpdate.compute` and `TracedGiRuntime.cs`; `ShaderLibrary/TracedGiTrace.hlsl`
  and `GpuBvh.cs`.
- Traced GI and Procedural Materials: the shadow caster pass of `Shaders/TracedGiLit.shader` and the one of the optional
  SubShaders of `Runtime/Resources/ProceduralMaterials/* Lit.shader`, which share `TracedGiVolume.BindShadowState`'s state and
  `ShaderLibrary/TracedGiShadowPass.hlsl`; their forward pass and tag follow `TracedGiLit.shader` too.
- Baked GI: `ShaderLibrary/BakedGiTrace.hlsl` (Editor-only use, the bake's slab globals) and `Editor/Resources/BakedGi/BakedGiUpdate.compute`
  with `Editor/Engine/BakedGiRuntime.cs`; `Runtime/Resources/BakedGi/BakedGiCompose.compute` and `BakedGiVolume.cs`, `BakedGiPacking.cs`;
  the shadow masks: `Editor/Resources/BakedGi/BakedGiMask.compute` and `Editor/BakedGiMaskBaker.cs`, `Runtime/Resources/BakedGi/BakedGiComposeMask.compute`,
  `ShaderLibrary/BakedGiLit.hlsl` and `BakedGiBake.cs`, `BakedGiMasks.cs`.
- Baked GI and Procedural Materials: the shadow caster pass and forward pass of `Shaders/BakedGiLit.shader` and the ones of `Runtime/Resources/ProceduralMaterials/* Lit Baked GI.shader` (`Cached Lit Baked GI.shader` among them), which share `BakedGiVolume.BindShadowState`'s state and
  `ShaderLibrary/BakedGiShadowPass.hlsl`; the SubShaders of `* Lit.shader` (Traced Surface GI) and `* Lit Baked GI.shader` differ in the package only.
- Baked GI and Texel Linked GI: `BakedGiInflate.cs` and `TexelLinkedGiInflate.cs`, and `BakedGiEdgePixels.cs` and `TexelLinkedGiEdgePixels.cs`, the same but for their names;
  `ShaderLibrary/BakedGiLitForwardPass.hlsl` and `TexelLinkedGiLitForwardPass.hlsl`, the same but for Baked GI's geometric gate.
- Texel Linked GI: `Runtime/Resources/TexelLinkedGi/TexelLinkedGiUpdate.compute` and `TexelLinkedGiRuntime.cs` with its other parts (`TexelLinkedGiInjection.cs`, `TexelLinkedGiRedraw.cs`, `TexelLinkedGiDoorsRuntime.cs`,
  `TexelLinkedGiLeaves.cs`, `TexelLinkedGiProbesRuntime.cs`, `TexelLinkedGiScheduler.cs`), and `TexelLinkedGiCpuSolver.cs`, the same bounces on the CPU; `ShaderLibrary/TexelLinkedGiCommon.hlsl` and `TexelLinkedGiData.cs`, `HemiOct.cs`;
  `Editor/Resources/TexelLinkedGi/TexelLinkedGiTrace.compute` and `GpuBvh.cs`, `TexelLinkedGiRays.cs`, `TexelLinkedGiTracer.cs`, `TexelLinkedGiLinks.cs`, `TexelLinkedGiPyramid.cs`.
- Radiosity and Procedural Materials: `ShaderLibrary/RadiosityLit.hlsl` and `Runtime/Resources/ProceduralMaterials/* Lit Radiosity.shader` (`Cached Lit Radiosity.shader` among them); the forward pass follows `RadiosityLit.shader`.
- Sky: `ShaderLibrary/SkyCommon.hlsl` and `SkyLuts.cs`' `SkyAtlasLayout`, `SkyRandom.cs`' hash; `SkyRender.hlsl`'s cloud shapes
  and `SkyClouds.cs`; `SkyRender.hlsl`'s mapping of the cloud layers and `SkySnapshot.cs`' `ShiftTo`.

**Colour.** The demo is in linear colour space: material and light colours are sRGB and converted to linear for lighting, so
code that reads a colour for lighting converts it with `.linear` when `QualitySettings.activeColorSpace` is linear, as URP does.

**Baked data** (`*.radiosity.bytes`, `*.tracedgi.bytes`, `*.bakedgi.bytes`, `*.texellinkedgi.bytes`) is in Git LFS, by the root `.gitattributes` (Git's `lfs` macro does not work in
a nested one). After a change to the bake, rebake the samples: open `Assets/_Samples/precomputed-radiosity/Cabin/Cabin.unity` and
press **Bake** on its Radiosity Volume, or `Assets/_Samples/traced-surface-gi/Rooms/Rooms.unity` and **Build Geometry** on its volume,
and save the scene. Baked GI's: open `Assets/_Samples/baked-gi/Rooms/Rooms.unity`, **Build Geometry** then **Bake** on its volume, and save. Texel Linked GI's: open
`Assets/_Samples/texel-linked-realtime-gi/Rooms/Rooms.unity`, **Bake** on its volume, and save.

**Playground 2** (`Assets/Playground2/Playground2.unity`) is the scene the demo starts in, lit by Texel Linked GI; its GI Selector switches to the other solutions. After a change to its static geometry, rooms, openings or
static materials, press **Bake** on its Texel Linked GI Volume and save the scene. Lights and doors need no bake. The others' bakes there are from before its house was cut into rooms.

**Playground** (`Assets/Playground/Playground.unity`) is the starter kit's PlayerDemo copied, with generated surfaces, a Dynamic Sky and
traced surface GI. It does not follow changes to PlayerDemo, and is edited in place. Its point lights are Mixed and baked (the sun stays dynamic: the probes follow it). After a
change to its static geometry, its surface types or its point lights, press **Build Geometry** on its Traced GI Volume, then **Bake**, and save the scene.

### Judging a lighting change

Render the Sponza scene's visual checks and read the contact sheet, a row per sun (the scene's, sunrise, low across) and a column per view,
before and after the change:
`unity command "script eval" --code 'return Acurati.SimpleGi.Editor.VisualChecks.Render("Assets/Gi/Sponza/Sponza Visual Checks.asset");'`
writes `project-demo/VisualChecks/Sponza Visual Checks/Contact sheet.png` and an image per sun and view (about 15 s).
It opens Sponza first, and refuses while another scene has unsaved changes. Identical code gives identical images only from the same
start: switch to the "Desktop" quality level and open an empty scene before each render, or they differ by up to 1 %. Captures for HDR or exposure must use an
HDR target: URP renders a camera whose target is an 8-bit render texture in 8 bits throughout. The demo's renderers have no
Simple Auto Exposure: add the feature to `Desktop_Renderer` for the render if the comparison needs it, and don't commit it.

### Performance checks

After every new feature or large change to a package's runtime, measure its per-stage GPU cost against the commit before it. Record the results in the package's own `Docs/<package>/performance.md` file. Keep performance logs out of the implementation plan, sub-plans, and design documents. Order entries by measurement date and time, oldest first. Record the time when known and keep related before/after measurements together. If no time was recorded, preserve the known run order. GPU timings on the dev laptop
drift up to 2x within a session: compare versions interleaved in one session (stash the change, measure, restore).

**Logging a measurement.** A package's cost script prints the log entry itself, so that every entry has the same shape and
can be compared later. Procedural Materials has one: `scripts/compare-cost.sh <commit-before> "<what changed>"` measures the
current commit, the one before and the current again in one session, and prints the entry (setup line, tables with a
reference row, drift) for `Docs/procedural-materials/performance.md`. Use it for a change to that package, and add the
verdict sentence it leaves open: a regression is a change beyond the drift of the reference row and the spread of the
rounds. When a change adds a stage, a feature or a case worth measuring, **update the script** (`scripts/TextureCost.cs`)
in the same commit, so that the next entry covers it. Not logged: a number from one session with nothing to compare it to.
Replace obsolete entries by a short summary of their ratios. A new package's script follows the same output (a setup line,
a table per measurement in the order run, a reference row the change does not touch, and what was not measured).
Extra cases go in `EXTRA_GEN` and `EXTRA_FRAME` as quoted names (`EXTRA_FRAME='"Hearth Ash","Oak Floor"'`). A case name alone
puts one tile of the surface across the whole screen, the closest view, where a procedural surface costs most; with `@` and
metres (`"Hearth Ash@2"`) the surface has its true size at that distance. Measure a surface that works out finer detail as
the camera nears at both.

### Shadow leak sweep

`scripts/LeakSweep.cs` uses camera poses calibrated for the former Rooms Sky scene. To reproduce the measurements,
use a checkout that includes that scene and run this command in the open Editor:
`unity command "script run" --file C:/path/to/scripts/LeakSweep.cs --entry LeakSweep.RunWithReference --args "[1.93]" --timeout 900`
(`Run` calibrates its own reference and prints it; give the same reference to compare two settings; `RunOne` takes a view, an elevation
and an azimuth). Tick the Editor (`set_auto_tick`) and let it settle for a few seconds after changing the pipeline asset, and expect about
+-100 pixels of noise in the total. It takes about 20 seconds and blocks the Editor meanwhile. How it works: its header and
`Docs/traced-surface-gi/design.md`, The bright line along a wall's base.

## Commits

Conventional commits drive the releases: `feat:` bumps the minor version, `fix:` the patch version,
anything else neither; `change:` is listed under "Changed". **A commit counts for every package whose folder it
touches**, so keep a change to one package in a commit of its own. The changelogs are generated from these
messages, so write them for a reader of the release notes.
