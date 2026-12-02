# Agent instructions (unity-starter-kit)

This repo is a **Unity Package Manager (UPM) package** (`com.acurati.starter-kit`) in the
directory `packages/starter-kit`, and a demo project in the directory `project-demo`. Open `project-demo` in
Unity to run the demo. The package code is meant to be imported via Package Manager.

- **Unity**: 6000.6.0f1 (Unity 6.6), URP.

**To compile**: `dotnet build project-demo/project-demo.slnx`

**Implementation plan**: [Docs/PLAN.md](Docs/PLAN.md) — keep it updated when adding or changing
features; sub-plans go in `Docs/Plans/`.

**Level designer guide**: [Docs/GUIDE.md](Docs/GUIDE.md) — organised by domain; explains how to
set things up in the Unity Inspector and Editor at a high level. Keep it updated whenever a
component is updated.

**Scripting guide**: [Docs/SCRIPTING.md](Docs/SCRIPTING.md) — what the code cannot say for game
code using the kit: which type to start from, how to extend it, and rules that span several types.
Not an API reference: what a member does goes in its XML doc comment. Update the guide when an
entry point, an extension point or a cross-cutting rule changes; a member change needs only its
doc comment.

## Repository layout

- `packages/starter-kit/Runtime/` — runtime code, assembly `Acurati.StarterKit`.
- `packages/starter-kit/Editor/` — editor-only code, assembly `Acurati.StarterKit.Editor`.
- `packages/starter-kit/Tests/Editor/` — EditMode tests, assembly `Acurati.StarterKit.Tests.Editor`; the demo lists the
  package under `testables`.
- `packages/starter-kit/Samples~/Usage samples/` — the demo content (scenes, UI, sample scripts).
- `project-demo/` — the Unity project that consumes the package, via `file:../../packages/starter-kit`.
- `.github/workflows/` — release-please, and the WebGL build published to the preview site.
- `scripts/` — developer setup; `Docs/` — plan and guide.
- `server/` — the network game server and the client netcode, in Rust (`cargo test` and
  `cargo build --release` there). `server/build-plugin.ps1` builds the Unity plugin into
  `packages/starter-kit/Runtime/Network/Plugins`; rebuild and commit it whenever `server/net` or
  `server/plugin` changes, and bump `VERSION` in `server/net/src/protocol.rs` when the messages,
  the arena or the simulation rules change. See `server/README.md`.

**Samples link (important):** `project-demo/Assets/_Samples/<package>` links to
`packages/<package>/Samples~`, created by `scripts/setup-samples-link.sh` (or the `.cmd` on Windows) and
not committed. Edit sample scripts/UI/scenes through the **package** path
(`packages/starter-kit/Samples~/...`), not the demo copy.

## Namespaces & style

- Use namespace `Acurati.StarterKit` for runtime code, `Acurati.StarterKit.Editor` for editor code.
- Never name classes with two leading uppercase letters (e.g. use `SdfVolume`, not `SDFVolume`),
  except for enums and structs.
- Never write `private` on private methods or fields; it is implicit in C#.
- Private fields start with an underscore (`_`).
- Static fields start with `s_` (e.g. `s_myStaticField`).

## Scene objects

Logic and visuals live on separate GameObjects, so a model can be swapped for another prefab:
scripts, the `Rigidbody` and any trigger volume on the root (scale 1); `MeshFilter`,
`MeshRenderer` and solid colliders on a `Model` child. Never put scripts on the GameObject with
the Mesh Renderer and Box Collider, prototype primitives included. See the GUIDE's Interaction
section for examples.

## Commits

Conventional commits drive the release: `feat:` bumps the minor version, `fix:` the patch version,
anything else neither. The changelog is generated from these messages, so write them for a reader
of the release notes.
