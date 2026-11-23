# Simple GI

`com.acurati.simple-gi`

Dynamic global illumination for URP, scalable from PC to Meta Quest with one quality setting.
Work in progress: see the repository's `docs/design.md`.

## Install

Add it to a project's `Packages/manifest.json`:

```json
"com.acurati.simple-gi": "https://github.com/fresolina/simple-gi.git?path=/package"
```

Pin a release by appending `#<version>`, for example `...?path=/package#0.1.0`.

Requires Unity 6000.6, URP and a platform with compute shaders.

## Quick start

1. Add **Rendering > Simple GI** (`SimpleGiSystem`) to any GameObject in the scene. Every mesh
   renderer on its **Layers** becomes a box; the sun is **Lighting > Sun Source**, or the brightest
   directional light.
2. Set **Debug View** to **Indirect light × albedo** to see the light each box face receives,
   drawn over the scene. URP Lit does not use the light yet.
3. Moving, scaling and switching objects on and off is picked up automatically. After adding or
   removing objects or changing materials, call `SimpleGiSystem.Rebuild()`.

The **Quality** settings are what a quality tier changes: rays per update, faces per frame, how
long light is averaged, and when updating stops. Each one's tooltip explains it.

Import the **Usage samples** from the Package Manager window for the demo scene, a sunlit room
with coloured walls and a moving box.

## Layout

- `Runtime/` — runtime code, assembly `Acurati.SimpleGi`, namespace `Acurati.SimpleGi`.
  `Runtime/Resources/SimpleGi/` holds the compute shader and the debug view's shader.
- `ShaderLibrary/` — the HLSL shared by the shaders: the box layout and ray test
  (`SimpleGiBoxes.hlsl`) and the compute tracing backend (`SimpleGiTrace.hlsl`).
- `Editor/` — editor-only code, assembly `Acurati.SimpleGi.Editor`, namespace
  `Acurati.SimpleGi.Editor`. References the runtime assembly.
- `Tests/Editor/` — EditMode tests, assembly `Acurati.SimpleGi.Tests.Editor`.
- `Samples~/Usage samples/` — samples importable from the Package Manager window. Unity ignores a
  folder whose name ends in `~`, so nothing here is compiled as part of the package.

## Development

The demo project in `project-demo/` consumes this package through a `file:` reference, so an edit
here is picked up by the open Editor straight away. See the [repository README](../README.md).
