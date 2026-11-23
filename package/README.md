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

Requires Unity 6000.6.

## Quick start

Import the **Usage samples** from the Package Manager window for working examples.

## Layout

- `Runtime/` — runtime code, assembly `Acurati.SimpleGi`, namespace `Acurati.SimpleGi`.
- `Editor/` — editor-only code, assembly `Acurati.SimpleGi.Editor`, namespace
  `Acurati.SimpleGi.Editor`. References the runtime assembly.
- `Tests/Editor/` — EditMode tests, assembly `Acurati.SimpleGi.Tests.Editor`.
- `Samples~/Usage samples/` — samples importable from the Package Manager window. Unity ignores a
  folder whose name ends in `~`, so nothing here is compiled as part of the package.

## Development

The demo project in `project-demo/` consumes this package through a `file:` reference, so an edit
here is picked up by the open Editor straight away. See the [repository README](../README.md).
