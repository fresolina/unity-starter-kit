# Unity Starter Kit

A Unity Package Manager package, `com.acurati.starter-kit`, plus the Unity project that
demos it.

- `packages/starter-kit/` — the package itself. See
  [packages/starter-kit/README.md](packages/starter-kit/README.md).
- `project-demo/` — the Unity project that consumes the package, based on
  [unity-template-empty](https://github.com/fresolina/unity-template-empty). Open this one in
  Unity; the package is referenced with `file:../../packages/starter-kit`, so edits to the package show up in
  the open Editor straight away.
- `server/` — the Rust game server for the network demo, and the client netcode the package loads
  as a native plugin. See [server/README.md](server/README.md).
- `scripts/` — one-off developer setup.
- `Docs/` — the [implementation plan](Docs/PLAN.md), the [level designer guide](Docs/GUIDE.md)
  and the [scripting guide](Docs/SCRIPTING.md).

Unity 6000.6 (Unity 6.6), URP.

## Getting started

```bash
scripts/setup-samples-link.sh
```

On Windows run `scripts\setup-samples-link.cmd` instead — it makes a directory junction, so it
needs neither Developer Mode nor an elevated shell.

That links `project-demo/Assets/_Samples/<package>` to each package's `Samples~`, so the demo project sees the
package's samples while Unity keeps ignoring the `~`-suffixed folder inside the package. **Edit
samples through `packages/<package>/Samples~/...`, never through the demo copy.** The link is not committed;
CI copies the same content in instead.

Then open `project-demo/` in Unity.

To compile from the command line:

```bash
dotnet build project-demo/project-demo.slnx
```

Unity generates the `.slnx` and `.csproj` files (gitignored); if they are missing, open the project
once or use **Edit > Preferences > External Tools > Regenerate project files**.

## Development

Two assemblies: `Acurati.StarterKit` (`packages/starter-kit/Runtime/`, all platforms) and
`Acurati.StarterKit.Editor` (`packages/starter-kit/Editor/`, Editor only). Editor-only code goes in the Editor
assembly, not behind `#if UNITY_EDITOR` in `Runtime/`, which drags editor types into player builds'
dependency graph.

EditMode tests are in `packages/starter-kit/Tests/Editor/`; the demo lists the package under `testables`, so
the Test Runner shows them. Settings tests swap in a `MemorySettingsStore` and never touch
PlayerPrefs. A component attached in a test must come from a runtime assembly — Unity refuses to
attach a MonoBehaviour defined in an Editor assembly — so the interaction tests use the kit's
`Grab`.

## Releases

`main` is released by [release-please](https://github.com/googleapis/release-please). Every push to
`main` refreshes a release pull request holding the next version — derived from the conventional
commit messages (`feat:`, `fix:`, ...) since the last release — and its changelog entry. Merging
that pull request:

1. tags the release `<version>` and creates the GitHub release;
2. bumps `version` in `packages/starter-kit/package.json` and writes
   [its changelog](packages/starter-kit/CHANGELOG.md);
3. builds the demo for WebGL and publishes it to the preview site, under `versions/<version>/` and
   `latest/`;
4. adds the play links to the GitHub release.

Consumers pin a release by tag:

```json
"com.acurati.starter-kit": "https://github.com/fresolina/unity-starter-kit.git?path=/packages/starter-kit#1.2.0"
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

`webgl-pages.yml` can also be run by hand from the Actions tab to publish an unreleased build. It
takes an optional git ref, a folder name under `versions/` and a label for the index page; left
empty they default to the selected branch and the date plus the short SHA.

If a CI build behaves as though it imported the wrong sources, bump `LIBRARY_CACHE_SALT` in
`webgl-pages.yml`. The Library cache falls back through `restore-keys` on a miss, which can build
against artifacts imported from different files; a new salt forces a cold Library.

## License

MIT — see [LICENSE](LICENSE).
