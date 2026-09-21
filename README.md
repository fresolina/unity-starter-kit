# Unity Starter Kit

A Unity Package Manager package, `com.lotecsoftware.starter-kit`, plus the Unity project that
demos it.

- `package/` — the package itself. See [package/README.md](package/README.md).
- `project-demo/` — the Unity project that consumes the package, based on
  [unity-template-empty](https://github.com/fresolina/unity-template-empty). Open this one in
  Unity; the package is referenced with `file:../../package`, so edits to the package show up in
  the open Editor straight away.
- `scripts/` — one-off developer setup.
- `Docs/` — the [implementation plan](Docs/PLAN.md) and the [developer guide](Docs/GUIDE.md).

Unity 6000.6 (Unity 6.6), URP.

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

## Releases

`main` is released by [release-please](https://github.com/googleapis/release-please). Every push to
`main` refreshes a release pull request holding the next version — derived from the conventional
commit messages (`feat:`, `fix:`, ...) since the last release — and its changelog entry. Merging
that pull request:

1. tags the release `v<version>` and creates the GitHub release;
2. bumps `version` in `package/package.json` and writes
   [package/CHANGELOG.md](package/CHANGELOG.md);
3. builds the demo for WebGL and publishes it to the preview site, under `versions/v<version>/` and
   `latest/`;
4. adds the play links to the GitHub release.

Consumers pin a release by tag:

```json
"com.lotecsoftware.starter-kit": "https://github.com/fresolina/unity-starter-kit.git?path=/package#v0.1.0"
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

`webgl-pages.yml` can also be run by hand from the Actions tab to publish an unreleased build.

## License

MIT — see [LICENSE](LICENSE).
