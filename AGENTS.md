# Agent instructions (simple-gi)

This repo is a **Unity Package Manager (UPM) package** (`com.acurati.simple-gi`) in the
directory `package`, and a demo project in the directory `project-demo`. Open `project-demo` in
Unity to run the demo. The package code is meant to be imported via Package Manager.

- **Unity**: 6000.6.0f1 (Unity 6.6). The demo project starts as only `Packages/manifest.json`,
  `ProjectSettings/ProjectVersion.txt` and a `Bootstrap` scene in the build settings; add to it
  only what the demo needs.

**To compile**: `dotnet build project-demo/project-demo.slnx`

## Repository layout

- `package/Runtime/` — runtime code, assembly `Acurati.SimpleGi`; its `Resources/SimpleGi/` holds the
  compute shader and the debug view's shader.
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
- `project-demo/` — the Unity project that consumes the package, via `file:../../package`.
- `.github/workflows/` — release-please, and the WebGL build published to the preview site.
- `scripts/` — developer setup.

**Samples link (important):** `project-demo/Assets/_Samples` links to
`../../package/Samples~`, created by `scripts/setup-samples-link.sh` (or the `.cmd` on Windows) and
not committed. Edit sample scripts/UI/scenes through the **package** path
(`package/Samples~/...`), not the demo copy.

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
