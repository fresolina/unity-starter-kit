# Simple GI

`com.acurati.simple-gi`

Dynamic global illumination for URP, scalable from PC to Meta Quest with one quality setting.
Work in progress: see [its design document](../../Docs/simple-gi/design.md).

## Install

Add it to a project's `Packages/manifest.json`:

```json
"com.acurati.simple-gi": "https://github.com/fresolina/unity-starter-kit.git?path=/packages/simple-gi"
```

Pin a release by appending `#<version>`, for example `...?path=/packages/simple-gi#simple-gi-0.1.0`.

Requires Unity 6000.7, URP 17.7 and a platform with compute shaders.

## Quick start

1. Add **Rendering > Simple GI** (`SimpleGiSystem`) to any GameObject in the scene. Every mesh
   renderer on its **Layers** becomes a box; the sun is **Lighting > Sun Source**, or the brightest
   directional light.
2. Give the materials the shader **Simple GI/Lit**: select materials or folders in the Project
   window and choose **Assets > Simple GI > Switch Materials to Simple GI Lit**. It is URP Lit with
   Simple GI's light as its ambient light, with the same properties, so every setting carries over.
   Materials that keep URP Lit (and Shader Graph materials) get URP's ambient light only.
3. Moving, scaling and switching objects on and off is picked up automatically. After adding or
   removing objects, or changing their meshes or materials, call `SimpleGiSystem.Refresh()`. It keeps
   the light of everything else and takes a few milliseconds. `SimpleGiSystem.Rebuild()` starts all the
   light over. The light settles over a few frames; `SimpleGiSystem.Settle()` settles it at once, for a
   loading screen.

GI makes light levels vary much more than URP's flat ambient light: a sunlit courtyard and a shaded
arcade can be five stops apart. For an exposure that follows the view, add **Simple Auto Exposure** to
the URP renderer (**Add Renderer Feature > Simple Auto Exposure**) and a **Tonemapping** override to a
volume. It meters the centre of the HDR image on the GPU and needs HDR on; after a camera cut or a
teleport, call `SimpleAutoExposureFeature.Snap()` so the new view is exposed at once. Keep the sky in proportion to
the sun: light intensities in URP compare directly, so a sun of 10 wants a sky whose ambient light is
about 1-2 (a clear day's 5-10 to 1), several times Unity's default procedural sky.

Set **Debug View** to **Indirect light × albedo** to see the light each box face receives, drawn
over the scene. No renderer feature or URP setting is needed, and normal shader stripping keeps
everything Simple GI/Lit uses: a player build logs how many of its variants read Simple GI's light.

Each box face holds a grid of light texels of **Texel Size** (0.5 m by default), so light can vary
across a large wall or floor. The **Quality** settings are what a quality tier changes: the most
texels per face side, rays per update, texels per frame, how long light is averaged, and when
updating stops. Each one's tooltip explains it.

To judge a change to the lighting from the same places every time, create a **Visual Check Set**
(**Assets > Create > Simple GI > Visual Check Set**) with views (**Add Scene View Pose** adds the Scene
view's) and sun angles, and press **Render**. Every view is rendered with the scene's main camera under
the scene's own sun and each angle, as the Game view shows it (HDR, Simple GI settled, exposure snapped),
to a PNG each and a contact sheet with a row per sun, in `VisualChecks/<set name>/` beside the project's
`Assets` folder. The sun and the camera are put back afterwards. From code or the command line:
`Acurati.SimpleGi.Editor.VisualChecks.Render("Assets/.../Visual Checks.asset")`.

Import the **Usage samples** from the Package Manager window for two scenes: `SimpleGiDemo`, a
sunlit room with coloured walls and a moving box, and `SimpleGiTexturedRoom`, the same room in
brick, plaster and wood with a table and a crate, to judge the light on textured surfaces.

## Layout

- `Runtime/` — runtime code, assembly `Acurati.SimpleGi`, namespace `Acurati.SimpleGi`.
  `Runtime/Resources/SimpleGi/` holds the compute shaders, the debug view's shader and the auto
  exposure's shaders.
- `Shaders/` — `SimpleGiLit.shader`, a copy of URP Lit whose few changes are marked `Simple GI`.
- `ShaderLibrary/` — the HLSL shared by the shaders: the box layout and ray test
  (`SimpleGiBoxes.hlsl`), the compute tracing backend (`SimpleGiTrace.hlsl`), the per-pixel lookup
  (`SimpleGiSample.hlsl`) and its hook into Lit's pass code (`SimpleGiLit.hlsl`).
- `Editor/` — editor-only code, assembly `Acurati.SimpleGi.Editor`, namespace
  `Acurati.SimpleGi.Editor`. References the runtime assembly.
- `Tests/Editor/` — EditMode tests, assembly `Acurati.SimpleGi.Tests.Editor`.
- `Samples~/Usage samples/` — samples importable from the Package Manager window. Unity ignores a
  folder whose name ends in `~`, so nothing here is compiled as part of the package.

## Development

The demo project in `project-demo/` consumes this package through a `file:` reference, so an edit
here is picked up by the open Editor straight away. See the [repository README](../../README.md).
