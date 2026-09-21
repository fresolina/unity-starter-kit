# Implementation plan

The plan of record for `com.lotecsoftware.starter-kit`. It should be possible to recreate the
package and its demo by reading this document. Sub-plans live in [Plans/](Plans/) as separate
markdown files; break a section out into one when it grows too large.

## Goal

A starter kit package: the pieces a new Unity game needs on day one, packaged so a project can
take them with one Package Manager entry instead of copying files between repositories.

## Status

**Scaffolding only.** The repository, the package shell and the demo project exist; the package
contains no code yet.

## Repository shape

| Path | What it is |
| --- | --- |
| `package/` | The UPM package. `Runtime/` and `Editor/` each hold an assembly definition; `Samples~/Usage samples/` holds importable sample content. |
| `project-demo/` | The Unity project that consumes the package through `file:../../package`. Based on the `main` branch of `unity-template-empty`. |
| `.github/workflows/` | `release-please.yml` keeps the release pull request current; `webgl-release.yml` builds and publishes the demo when that pull request is merged, through the reusable `webgl-pages.yml`. |
| `Docs/` | This plan and the [developer guide](GUIDE.md). |

Decisions worth keeping in mind:

- The package folder is a plain directory, not a Unity project. Only `project-demo` opens in Unity.
- `project-demo/Assets/_Samples` is a local symlink to `package/Samples~`, so sample content has
  exactly one copy. CI copies it in rather than relying on the link.
- Versions are driven by conventional commits. release-please owns `package/package.json`'s
  `version` field and `package/CHANGELOG.md`; neither is edited by hand.

## Next steps

1. Decide what belongs in the kit and write it down here before writing code.
2. Add the first runtime component under `package/Runtime/`, with a sample that exercises it in
   `package/Samples~/Usage samples/`.
3. Point the demo's Bootstrap scene at that sample so the published WebGL build shows something.
4. Document each component in [GUIDE.md](GUIDE.md) as it lands.
