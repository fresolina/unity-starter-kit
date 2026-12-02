# Agent instructions (simple-gi)

This repo is a **Unity Package Manager (UPM) package** (`com.acurati.simple-gi`) in the
directory `package`, and a demo project in the directory `project-demo`. Open `project-demo` in
Unity to run the demo. The package code is meant to be imported via Package Manager.

- **Unity**: 6000.7.0b11 (Unity 6.7), URP 17.7. The demo project starts as only `Packages/manifest.json`,
  `ProjectSettings/ProjectVersion.txt` and a `Bootstrap` scene in the build settings; add to it
  only what the demo needs.

**To compile**: `dotnet build project-demo/project-demo.slnx`

## Repository layout

- `package/Runtime/` — runtime code, assembly `Acurati.SimpleGi`; its `Resources/SimpleGi/` holds the
  compute shaders, the debug view's shader and the auto exposure's shaders.
- `package/Shaders/` — `SimpleGiLit.shader`, a copy of URP Lit (17.7) with Simple GI's light as its ambient
  light. Keep its diff from URP's `Lit.shader` to the lines marked `Simple GI`, and redo the copy on a URP upgrade,
  together with the copy of URP's eleven-argument `GlobalIllumination` in `ShaderLibrary/SimpleGiLit.hlsl` and its
  replacement of URP's `InitializeBakedGI`, which must keep its signature.
- `package/ShaderLibrary/` — HLSL shared by the shaders. `SimpleGiBoxes.hlsl` mirrors `GpuBox.cs` and
  `BoxRay.cs`: change them together.
- `package/Editor/` — editor-only code, assembly `Acurati.SimpleGi.Editor`.
- `package/Tests/Editor/` — EditMode tests, assembly `Acurati.SimpleGi.Tests.Editor`; the demo
  lists the package under `testables`. The GPU tests need a graphics device, so run them in the open
  Editor (`unity command "test run" --mode editor --filter Acurati.SimpleGi --filter-type Assembly`).
  `FaceCachePerformanceTests` is explicit: add `--include-explicit true` to measure.
- `docs/design.md` — the design, its rules and the current state with measured costs. Update it with
  any change to the design or a new measurement.
- `package/Samples~/Usage samples/` — the demo content (scenes, UI, sample scripts).
- `project-demo/` — the Unity project that consumes the package, via `file:../../package`. It is in linear colour
  space: material and light colours are sRGB and converted to linear for lighting, so code that reads a colour for
  lighting converts it with `.linear` when `QualitySettings.activeColorSpace` is linear, as URP does.
- `.github/workflows/` — release-please, and the WebGL build published to the preview site.
- `scripts/` — developer setup.

**Judging a lighting change:** render the Sponza demo's visual checks and read the contact sheet, a row per sun
(the scene's, sunrise, low across) and a column per view, before and after the change:
`unity command "script eval" --code 'return Acurati.SimpleGi.Editor.VisualChecks.Render("Assets/Sponza/Sponza Visual Checks.asset");'`
writes `project-demo/VisualChecks/Sponza Visual Checks/Contact sheet.png` and an image per sun and view (about 15 s).
It opens Sponza first, and refuses while another scene has unsaved changes. Captures for HDR or exposure must use an
HDR target: URP renders a camera whose target is an 8-bit render texture in 8 bits throughout.

**Samples link (important):** `project-demo/Assets/_Samples` links to
`../../package/Samples~`, created by `scripts/setup-samples-link.sh` (or the `.cmd` on Windows) and
not committed. Edit sample scripts/UI/scenes through the **package** path
(`package/Samples~/...`), not the demo copy.

## Precomputed radiosity (`radiosity/`)

A second package, `com.acurati.precomputed-radiosity`, kept in a folder of its own to move to its own repository
later: nothing in it refers to Simple GI, and nothing in Simple GI to it. Keep it that way.

- `radiosity/package/` — the package: `Runtime/`, `Shaders/`, `ShaderLibrary/`, `Editor/`, `Tests/Editor/` and the
  `Samples~/Cabin` sample, namespaces `Acurati.Radiosity` and `Acurati.Radiosity.Editor`. `Shaders/RadiosityLit.shader`
  is a copy of URP Lit (17.7) whose changes are marked `Precomputed Radiosity`: redo it on a URP upgrade, together
  with `ShaderLibrary/RadiosityLit.hlsl`'s replacements of URP's `InitializeBakedGI` and `TransformLightmapUV`, which
  must keep their signatures.
  `ShaderLibrary/RadiosityCommon.hlsl` mirrors `RadiosityData.cs` and `HemiOct.cs`: change them together.
- `radiosity/docs/design.md` — its design, current state and measurements. Update it with any change to the design
  or a new measurement.
- The demo references it as `file:../../radiosity/package` and lists it under `testables`. Run its tests with
  `unity command "test run" --mode editor --filter Acurati.Radiosity --filter-type Assembly`.
- `project-demo/Assets/_SamplesRadiosity` links to `radiosity/package/Samples~`, made by the same setup scripts. Edit
  the cabin through the package path.
- Baked data (`*.radiosity.bytes`) is in Git LFS (`radiosity/.gitattributes`). After a change to the bake, rebake the
  cabin: open `Assets/_SamplesRadiosity/Cabin/Cabin.unity`, press **Bake** on its Radiosity Volume, save the scene.

## Traced surface GI (`traced-surface-gi/`)

A third package, `com.acurati.traced-surface-gi`, kept apart the same way: nothing in it refers to Simple GI or the
radiosity package, nor they to it.

- `traced-surface-gi/package/` — `Runtime/`, `Shaders/`, `ShaderLibrary/`, `Editor/`, `Tests/Editor/` and the
  `Samples~/Rooms` sample, namespaces `Acurati.TracedGi` and `Acurati.TracedGi.Editor`. `Shaders/TracedGiLit.shader`
  is a copy of URP Lit (17.7) whose changes are marked `Traced Surface GI`: redo it on a URP upgrade, together with
  the copy of URP's eleven-argument `GlobalIllumination` in `ShaderLibrary/TracedGiLit.hlsl`, its replacements of
  URP's `InitializeBakedGI` and `TransformLightmapUV`, and its wrappers of URP's `MainLightShadow` and
  `AdditionalLightShadow`, which must keep their signatures.
  `Runtime/Resources/TracedGi/TracedGiCompose.compute` mirrors `TracedGiRuntime.cs`.
- `traced-surface-gi/docs/design.md` — its design, plan, current state and measurements. Update it with any change.
- The demo references it as `file:../../traced-surface-gi/package` and lists it under `testables`. Run its tests with
  `unity command "test run" --mode editor --filter Acurati.TracedGi --filter-type Assembly`.
- `project-demo/Assets/_SamplesTracedGi` links to `traced-surface-gi/package/Samples~`, made by the same setup
  scripts. Edit the Rooms sample through the package path.
- Built data (`*.tracedgi.bytes`) is in Git LFS (`traced-surface-gi/.gitattributes`). After a change to the build,
  rebuild the sample: open `Assets/_SamplesTracedGi/Rooms/Rooms.unity`, press **Build Geometry** on its volume, save the scene.

## Dynamic sky (`sky/`)

A fourth package, `com.acurati.dynamic-sky`, kept apart the same way: nothing in it refers to the other packages nor
they to it. It meets the GI packages in `RenderSettings.ambientProbe` and in ordinary lights.

- `sky/package/` — `Runtime/` (`DynamicSky` and its parts; `Resources/DynamicSky/` holds the three shaders), `ShaderLibrary/`,
  `Tests/Editor/`, namespace `Acurati.DynamicSky`. `ShaderLibrary/SkyCommon.hlsl` mirrors `SkyLuts.cs`' `SkyAtlasLayout` and
  `SkyRandom.cs`' hash; `SkyRender.hlsl`'s cloud shapes mirror `SkyClouds.cs`: change them together.
- `sky/docs/design.md` — its design, caches, determinism and measurements. Update it with any change.
- The demo references it as `file:../../sky/package` and lists it under `testables`. Run its tests with
  `unity command "test run" --mode editor --filter Acurati.DynamicSky --filter-type Assembly`.
- `project-demo/Assets/RoomsSky/Rooms Sky.unity` is the Traced GI Rooms sample copied (it reuses the sample's built and baked
  data by GUID) with a Dynamic Sky, auto exposure and a tonemapper added, for light through the windows. It does not follow
  changes to the Rooms sample's geometry: copy the scene again then.

## Namespaces & style

- Use namespace `Acurati.SimpleGi` for runtime code, `Acurati.SimpleGi.Editor` for editor
  code.
- Never name classes with two leading uppercase letters (e.g. use `SdfVolume`, not `SDFVolume`),
  except for enums and structs.
- Never write `private` on private methods or fields; it is implicit in C#.
- Private fields start with an underscore (`_`).
- Static fields start with `s_` (e.g. `s_myStaticField`).

## Commits

Conventional commits drive the release: `feat:` bumps the minor version, `fix:` the patch version,
anything else neither; `change:` is listed under "Changed". The changelog is generated from these
messages, so write them for a reader of the release notes.

## Performance checks

After every new feature or large change to a package's runtime, measure its per-stage GPU cost and add a row to the package's
performance log (`traced-surface-gi/docs/design.md`, Performance log), against the commit before it. GPU timings on the dev laptop
drift up to 2x within a session: compare versions interleaved in one session (stash the change, measure, restore).

## Shadow leak sweep

`scripts/LeakSweep.cs` measures the sun's shadow leaks in the Rooms Sky scene: after any change to shadows (the caster pass, a light's
or the sky's shadow settings, the URP asset's cascades, resolution or soft shadow quality) run it and compare the total, in the open Editor:
`unity command "script run" --file C:/path/to/scripts/LeakSweep.cs --entry LeakSweep.RunWithReference --args "[1.93]" --timeout 900`
(`Run` calibrates its own reference and prints it; give the same reference to compare two settings; `RunOne` takes a view, an elevation
and an azimuth). Tick the Editor (`set_auto_tick`) and let it settle for a few seconds after changing the pipeline asset, and expect about
+-100 pixels of noise in the total. It takes about 20 seconds and blocks the Editor meanwhile. How it works: its header and docs/design.md,
The bright line along a wall's base.
