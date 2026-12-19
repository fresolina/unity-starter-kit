# Unity Starter Kit

Unity Package Manager packages for games, each installed on its own, and one Unity project that demos and tests
them all on desktop, VR and the web.

| Package | What it is |
| --- | --- |
| [`com.acurati.starter-kit`](packages/starter-kit/README.md) | A player for desktop, VR and point and click, settings with a generated menu, interaction, dialogue, saved games and networking |
| [`com.acurati.simple-gi`](packages/simple-gi/README.md) | Dynamic global illumination traced against one box per mesh, without baking |
| [`com.acurati.precomputed-radiosity`](packages/precomputed-radiosity/README.md) | Global illumination for static interiors with dynamic lights, from a bake of how surfaces see each other |
| [`com.acurati.traced-surface-gi`](packages/traced-surface-gi/README.md) | Global illumination for static scenes with dynamic lights, traced against the triangles at runtime |
| [`com.acurati.baked-gi`](packages/baked-gi/README.md) | Global illumination for static interiors baked in the Editor, with lights and doors that switch the baked light on and off |
| [`com.acurati.texel-linked-realtime-gi`](packages/texel-linked-realtime-gi/README.md) | Global illumination for static rooms with lights that move and doors that swing, from a bake of how surfaces see each other; nothing to compute while nothing changes |
| [`com.acurati.dynamic-sky`](packages/dynamic-sky/README.md) | A day and night sky with clouds, sun, moon and stars that lights the scene |
| [`com.acurati.procedural-materials`](packages/procedural-materials/README.md) | Brick, wood, tile, stone and earth surfaces generated for objects, with UVs laid out by themselves |

No package needs another. The five GI packages are alternatives: use one at a time.

- `packages/` — the packages.
- `project-demo/` — the Unity project that consumes them, based on
  [unity-template-empty](https://github.com/fresolina/unity-template-empty). Open this one in
  Unity; the packages are referenced with `file:` paths, so edits to a package show up in
  the open Editor straight away.
- `server/` — the Rust game server for the network demo, and the client netcode the starter kit loads
  as a native plugin. See [server/README.md](server/README.md).
- `scripts/` — developer setup and measuring scripts.
- `Docs/` — the [implementation plan](Docs/PLAN.md), the starter kit's [level designer guide](Docs/GUIDE.md)
  and [scripting guide](Docs/SCRIPTING.md), and a design document for each GI package, the sky and the procedural materials.

## Verified

As of 2026-12-02, on Unity 6000.7.0b11; Texel Linked Realtime GI as of 2026-12-19, on 6000.7.0f1. The network demo's scene was opened without a server.

| Package | Windows Editor | Web (WebGPU, Chrome) | Quest 3 |
| --- | --- | --- | --- |
| Starter kit | tests, played | played | runs, 3.8 ms |
| Procedural Materials | tests, seen | not checked | runs, 3.7 to 5.4 ms |
| Dynamic Sky | tests, played | not checked: the only scene with it also needs Traced Surface GI | runs with Traced Surface GI, 10.2 ms |
| Simple GI | tests, played, looks as before the move | played | runs, but too slow: 16 ms in a box room, 88 ms in Sponza |
| Precomputed Radiosity | tests, played, looks as before the move | played | runs, 6.1 ms |
| Traced Surface GI | tests, played, looks as before the move | compiles, but does not run: too many storage buffers | runs, 6.0 to 7.2 ms |
| Texel Linked Realtime GI | tests, played | Playground 2 runs, not walked through; on a phone not tried | runs, 9.3 to 11.0 ms in Playground 2 |

Quest 3: `scripts/quest-smoke.ps1`, each scene seen from one place for 16 seconds, both eyes right and no errors logged. The times are the
headset's own GPU times at the clocks it chose; a frame at its 72 Hz is 13.9 ms. Walking about, the controllers and the menu have not been
tried on it.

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

Each package has a runtime assembly (`Runtime/`, all platforms) and, where it needs one, an editor assembly
(`Editor/`, Editor only). Editor-only code goes in the Editor
assembly, not behind `#if UNITY_EDITOR` in `Runtime/`, which drags editor types into player builds'
dependency graph.

EditMode tests are in each package's `Tests/Editor/`; the Test Runner shows those of the packages the demo
lists under `testables` (see [AGENTS.md](AGENTS.md) for which are switched off). The starter kit's settings tests swap in a `MemorySettingsStore` and never touch
PlayerPrefs. A component attached in a test must come from a runtime assembly — Unity refuses to
attach a MonoBehaviour defined in an Editor assembly — so the interaction tests use the kit's
`Grab`.

## Building the demo

```powershell
scripts\build-web.ps1 -Serve
```

builds the web version and serves it on http://localhost:8080. A scene can be asked for in the address: `?scene=Sponza,+Simple+GI`.

The script builds with the "Web - Desktop - Release" build profile; `-BuildProfile` names another one in
`project-demo/Assets/Settings/Build Profiles`. The web profiles use the `AcuratiPwa` web template, whose loading screen stays up until the first scene is set up
(`LoadingScreen.cs` tells it the steps), and which asks returning visitors whether
to download a newer build, so deploy a build made with one of them.

The template also works around a Unity error on touch devices. After a build the script taps it in a headless Chrome or Edge with the
workaround blocked, and fails once the error is gone, so that the workaround gets removed.

```powershell
scripts\quest-smoke.ps1
```

builds for the Quest, lets the demo visit every scene on a connected headset, and saves screenshots, frame times and the log. Without
a headset it says so and succeeds. Close the Editor before either.

`scripts\quest-surface-bench.ps1` and `scripts\quest-sky-bench.ps1` measure on a connected headset what Procedural Materials and Dynamic
Sky cost, and `scripts\quest-surface-memory.ps1` how many large baked textures it holds.

A build rewrites a few pipeline and XR settings files in `project-demo`: discard those changes.

## Releases

`main` is released by [release-please](https://github.com/googleapis/release-please). Every push to
`main` refreshes a release pull request holding the next version of every package that changed — derived from
the conventional commit messages (`feat:`, `fix:`, ...) that touched its folder since its last release — and its
changelog entry. Merging that pull request:

1. tags the releases and creates the GitHub releases: the starter kit's tag is its bare version (`2.0.0`), the others'
   have the package's name in front (`dynamic-sky-0.1.0`);
2. bumps `version` in each package's `package.json` and writes its `CHANGELOG.md`;
3. when the starter kit is among them, builds the demo for the web and publishes it to the preview site, under
   `versions/<version>/` and `latest/`, with the release notes on the index page, and adds the play links to the GitHub
   release. This step is off until the repository variable `BUILD_WEB_IN_CI` is `true`, as there is no build image for
   the demo's Unity version yet.

Consumers pin a release by tag:

```json
"com.acurati.starter-kit": "https://github.com/fresolina/unity-starter-kit.git?path=/packages/starter-kit#2.0.0",
"com.acurati.dynamic-sky": "https://github.com/fresolina/unity-starter-kit.git?path=/packages/dynamic-sky#dynamic-sky-0.1.0"
```

### CI setup

The WebGL site is pushed to a separate public repository so this one can stay private. It needs,
under **Settings > Secrets and variables > Actions**:

| Name | Kind | Purpose |
| --- | --- | --- |
| `UNITY_LICENSE`, `UNITY_EMAIL`, `UNITY_PASSWORD` | secrets | Unity build licence |
| `PAGES_DEPLOY_KEY` | secret | SSH deploy key with write access on the site repository |
| `PAGES_REPOSITORY` | variable | `owner/repo` of the site repository; defaults to `<owner>/<repo>-Preview` |
| `BUILD_WEB_IN_CI` | variable | `true` to build and publish the web demo on a release |
| `SITE_TITLE` | variable | Name on the index page; defaults to the repository name with dashes as spaces |

`webgl-pages.yml` can also be run by hand from the Actions tab to publish an unreleased build. It
takes an optional git ref, a folder name under `versions/` and a label for the index page; left
empty they default to the selected branch and the date plus the short SHA.

If a CI build behaves as though it imported the wrong sources, bump `LIBRARY_CACHE_SALT` in
`webgl-pages.yml`. The Library cache falls back through `restore-keys` on a miss, which can build
against artifacts imported from different files; a new salt forces a cold Library.

## License

MIT — see [LICENSE](LICENSE).
