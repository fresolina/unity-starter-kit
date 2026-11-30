# Simple GI

Dynamic global illumination for URP that runs from PC down to Meta Quest, with one quality setting
as the only difference between them. No lightmaps, no baked probes: the scene is described by one
box per mesh, rays are traced against those boxes, and the result is cached in probes that URP Lit
reads. See [docs/design.md](docs/design.md).

This is a Unity Package Manager package plus a minimal Unity project that demos it.

- `package/` — the package itself. See [package/README.md](package/README.md).
- `project-demo/` — the Unity project that consumes the package. Open this one in Unity; the
  package is referenced with `file:../../package`, so edits to the package show up in the open
  Editor straight away. It starts as nothing but `Packages/manifest.json`,
  `ProjectSettings/ProjectVersion.txt`, and `Assets/Scenes/Bootstrap.unity` (a camera, a light and
  the sample `GreeterSample` component) as the one scene in the build settings. Unity writes the
  rest of the project with default settings the first time it opens it; commit what the demo needs
  from that (the settings you change, `Packages/packages-lock.json`).
- `scripts/` — one-off developer setup.

Unity 6000.7 (Unity 6.7).

## Getting started

```bash
scripts/setup-samples-link.sh
```

On Windows run `scripts\setup-samples-link.cmd` instead — it makes a directory junction, so it
needs neither Developer Mode nor an elevated shell.

That links `project-demo/Assets/_Samples` to `package/Samples~`, so the demo project sees the
package's samples while Unity keeps ignoring the `~`-suffixed folder inside the package. **Edit
samples through `package/Samples~/...`, never through the demo copy.** The link is not committed;
CI copies the same content in instead.

Then open `project-demo/` in Unity.

To compile from the command line:

```bash
dotnet build project-demo/project-demo.slnx
```

Unity generates the `.slnx` and `.csproj` files (gitignored); if they are missing, open the project
once or use **Edit > Preferences > External Tools > Regenerate project files**.

## Development

Two assemblies: `Acurati.SimpleGi` (`package/Runtime/`, all platforms) and
`Acurati.SimpleGi.Editor` (`package/Editor/`, Editor only). Editor-only code goes in the Editor
assembly, not behind `#if UNITY_EDITOR` in `Runtime/`, which drags editor types into player builds'
dependency graph.

EditMode tests are in `package/Tests/Editor/`; the demo lists the package under `testables`, so
the Test Runner shows them.

## Releases

`main` is released by [release-please](https://github.com/googleapis/release-please). Every push to
`main` refreshes a release pull request holding the next version — derived from the conventional
commit messages (`feat:`, `fix:`, `change:`, ...) since the last release — and its changelog entry.
Merging that pull request:

1. tags the release `<version>` and creates the GitHub release;
2. bumps `version` in `package/package.json` and writes
   [package/CHANGELOG.md](package/CHANGELOG.md);
3. builds the demo for WebGL and publishes it to the preview site, under `versions/<version>/` and
   `latest/`, with each release's notes on the index page;
4. adds the play links to the GitHub release.

Consumers pin a release by tag:

```json
"com.acurati.simple-gi": "https://github.com/fresolina/simple-gi.git?path=/package#0.1.0"
```

### CI setup

The WebGL site is pushed to a separate public repository so this one can stay private. It needs,
under **Settings > Secrets and variables > Actions**:

| Name | Kind | Purpose |
| --- | --- | --- |
| `UNITY_LICENSE`, `UNITY_EMAIL`, `UNITY_PASSWORD` | secrets | Unity build licence |
| `PAGES_DEPLOY_KEY` | secret | SSH deploy key with write access on the site repository |
| `PAGES_REPOSITORY` | variable | `owner/repo` of the site repository; defaults to `<owner>/<repo>-Preview` |
| `SITE_TITLE` | variable | Name on the index page; defaults to the repository name with dashes as spaces |

Without them, releases are still tagged and the changelog written; only the WebGL build fails. The
build contains the scenes in the demo's build settings (**File > Build Profiles > Scene List**),
`Bootstrap` to begin with.

`webgl-pages.yml` can also be run by hand from the Actions tab to publish an unreleased build. It
takes an optional git ref, a folder name under `versions/` and a label for the index page; left
empty they default to the selected branch and the date plus the short SHA.

If a CI build behaves as though it imported the wrong sources, bump `LIBRARY_CACHE_SALT` in
`webgl-pages.yml`. The Library cache falls back through `restore-keys` on a miss, which can build
against artifacts imported from different files; a new salt forces a cold Library.

Dependabot keeps the workflow actions up to date.

## License

MIT — see [LICENSE](LICENSE).
