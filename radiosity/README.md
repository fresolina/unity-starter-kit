# Precomputed Radiosity

Diffuse global illumination for static interiors lit by fully dynamic lights, for URP, cheap enough for Meta Quest.
The bake stores how surfaces see each other, and the light bounces between them on the GPU every frame.

- [`package/`](package/README.md) — the Unity package `com.acurati.precomputed-radiosity`: install, quick start,
  limits.
- [`docs/design.md`](docs/design.md) — the design, the current state and what has been measured.

For now this folder lives in the Simple GI repository and will move to a repository of its own; nothing in it depends
on Simple GI. The Simple GI repository's demo project (`project-demo/`) references the package with a `file:` path,
runs its tests, and links its Cabin sample in as `Assets/_SamplesRadiosity`.
