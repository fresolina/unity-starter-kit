# Developer guide

How to work on and tune the starter kit, organised by domain. Each component gets a section here
as it lands — what it does, and which knobs to turn for the things people actually want to change.

## Working on the package

The demo references the package with `file:../../package`, so the Editor compiles the package
sources directly: save a file in `package/Runtime/` and the open Editor recompiles it. There is no
copy step and no reimport to remember.

Two assemblies:

| Assembly | Folder | Platforms |
| --- | --- | --- |
| `Lotec.StarterKit` | `package/Runtime/` | all |
| `Lotec.StarterKit.Editor` | `package/Editor/` | Editor only; references the runtime assembly |

Editor-only code belongs in `package/Editor/`. Putting it in `Runtime/` behind `#if UNITY_EDITOR`
compiles, but it drags editor types into player builds' dependency graph — use the Editor assembly.

## Samples

Sample scenes, prefabs and scripts live in `package/Samples~/Usage samples/`. Unity ignores a
folder whose name ends in `~`, which is what keeps samples out of the package's compiled output
and lets the Package Manager offer them as an optional import.

`project-demo/Assets/_Samples` links to that folder; `scripts/setup-samples-link.sh` creates a
symlink, and `scripts\setup-samples-link.cmd` a directory junction (which is why the Windows script
needs neither Developer Mode nor elevation). Through the link the path no longer ends in `~`, so
the demo project does import and compile the samples.

**Edit samples through `package/Samples~/...`.** Editing `project-demo/Assets/_Samples/...` writes
through the same link and works, but it is easy to mistake for demo-local content and commit
confusion along with it.

The link is not committed, so:

- after cloning, run the setup script once;
- in CI, the `Import demo samples` step in `webgl-pages.yml` copies the folder in instead.

## Building

```bash
dotnet build project-demo/project-demo.slnx
```

Unity generates the `.slnx` and the `.csproj` files; they are gitignored. If they are missing, open
the project in Unity once, or use **Edit > Preferences > External Tools > Regenerate project
files**.

## Releasing

Write conventional commits: `feat:` for a minor bump, `fix:` for a patch bump, anything else for
neither. Pushing to `main` refreshes the release pull request; merging it tags `v<version>`, bumps
`package/package.json`, writes `package/CHANGELOG.md`, and publishes a WebGL build of the demo.

Never edit the `version` field or the changelog by hand — release-please owns both, and a manual
edit is overwritten on the next release.

## Publishing an unreleased build

Run the `webgl-pages` workflow from the Actions tab. It takes an optional git ref, a folder name
under `versions/`, and a label for the index page; left empty they default to the selected branch
and the date plus the short SHA.

If a build in CI behaves as though it imported the wrong sources, bump `LIBRARY_CACHE_SALT` in
`.github/workflows/webgl-pages.yml`. The Library cache falls back through `restore-keys` on a miss,
which is normally what you want but does let a run build against artifacts imported from different
files; bumping the salt forces a cold Library without deleting caches by hand.
