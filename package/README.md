# Lotec Starter Kit

`com.lotecsoftware.starter-kit`

Starter kit for Unity games. The package is currently an empty shell: the assembly definitions,
the manifest and the samples folder are in place so that code can be dropped in without any
further setup.

## Install

Add it to a project's `Packages/manifest.json`:

```json
"com.lotecsoftware.starter-kit": "https://github.com/fresolina/unity-starter-kit.git?path=/package"
```

Pin a release by appending `#v<version>`, for example `...?path=/package#v0.1.0`.

## Layout

- `Runtime/` — runtime code, assembly `Lotec.StarterKit`, namespace `Lotec.StarterKit`.
- `Editor/` — editor-only code, assembly `Lotec.StarterKit.Editor`, namespace
  `Lotec.StarterKit.Editor`. References the runtime assembly.
- `Samples~/Usage samples/` — sample scenes, prefabs and scripts, importable from the Package
  Manager window. Unity ignores a folder whose name ends in `~`, so nothing here is compiled as
  part of the package.

## Development

The demo project in `project-demo/` consumes this package through a `file:` reference, so an edit
here is picked up by the open Editor straight away. See the [repository README](../README.md).
