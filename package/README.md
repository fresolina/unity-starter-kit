# Package Name

`com.company.package-name`

Replace this with what the package does.

## Install

Add it to a project's `Packages/manifest.json`:

```json
"com.company.package-name": "https://github.com/your-name/your-repo.git?path=/package"
```

Pin a release by appending `#<version>`, for example `...?path=/package#1.0.0`.

Requires Unity 6000.6.

## Quick start

Import the **Usage samples** from the Package Manager window for working examples.

## Layout

- `Runtime/` — runtime code, assembly `Company.PackageName`, namespace `Company.PackageName`.
- `Editor/` — editor-only code, assembly `Company.PackageName.Editor`, namespace
  `Company.PackageName.Editor`. References the runtime assembly.
- `Tests/Editor/` — EditMode tests, assembly `Company.PackageName.Tests.Editor`.
- `Samples~/Usage samples/` — samples importable from the Package Manager window. Unity ignores a
  folder whose name ends in `~`, so nothing here is compiled as part of the package.

## Development

The demo project in `project-demo/` consumes this package through a `file:` reference, so an edit
here is picked up by the open Editor straight away. See the [repository README](../README.md).
