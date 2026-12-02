# Precomputed Radiosity

`com.acurati.precomputed-radiosity`

Diffuse global illumination for static interiors lit by fully dynamic lights, for URP. The bake stores how the static
surfaces see each other, the sky and every direction around them, and never any light. Every frame the GPU bounces the
light between the surfaces, so every light can move, flicker, change colour or switch off. Work in progress: see
[its design document](../../Docs/precomputed-radiosity/design.md).

## Install

Add it to a project's `Packages/manifest.json`:

```json
"com.acurati.precomputed-radiosity": "https://github.com/fresolina/unity-starter-kit.git?path=/packages/precomputed-radiosity"
```

Requires Unity 6000.7, URP 17.7 and a platform with compute shaders.

## Quick start

1. **Static geometry.** Renderers with the static flag **Contribute Global Illumination** are baked. Those with
   lightmap UVs (UV1: **Generate Lightmap UVs** in the model importer) receive the light; the rest only block it.
   **Scale In Lightmap** scales a renderer's texel density. Transparent materials neither block nor receive.
2. **Shader.** Give the receivers' materials the shader **Precomputed Radiosity/Lit**: URP Lit with the radiosity as
   its ambient light, with the same properties. The bounce takes its colour from **Base Color**, and its glow from
   **Emission Color** when **Emission** is on; textures don't colour the bounce yet. Other materials keep URP's
   ambient light.
3. **Volume.** Add **Rendering > Precomputed Radiosity Volume** to a GameObject and size its box around the area.
   Save the scene and press **Bake**. The bake writes `<volume name>.radiosity.bytes` into a folder named after the
   scene, beside it, and reports what it made. The cabin sample takes 9 s. Bake again after changing the static
   geometry or its materials.
4. **Lights.** Up to 8 enabled directional, point and spot lights bounce, each at colour × intensity × **Indirect
   Multiplier**; an Indirect Multiplier of 0 leaves a light out. Everything about them can change at runtime. The sky
   is the scene's ambient light (**Lighting > Environment**). The walls always stop the bounce, but URP's own direct
   light needs shadows to stay inside: a point or spot light with **Shadow Type** off, or a URP asset with
   **Lighting > Additional Lights > Cast Shadows** off, lights through walls.

The volume's settings: **Size**, the box; **Texel Size**, the size of a light texel on a surface (25 cm); and **Rays
Per Texel** (1,024), fewer for a faster bake with noisier light.

The light texture holds indirect light only. URP's lights still add the direct light per pixel, with their own
shadows.

Import the **Cabin** sample from the Package Manager window: a log cabin at night, with moonlight through a window,
a flickering fire, a candle on the table and snow outside. It was made in a linear project whose renderer adapts the
exposure to the image, and its Cabin Post-processing profile darkens that by 1.5 EV (Color Adjustments, Post
Exposure) so the room reads as night. In a project without auto exposure, raise Post Exposure until the room shows.

## Limits

- Static geometry only. Moving objects keep URP's ambient light: probes for them are designed but not built.
- Diffuse light only.
- A renderer too small for 4 × 4 texels (a candle) only blocks light and keeps URP's ambient light, unless it glows.
- A light's visibility is blended over the few degrees around its direction (a visibility-map cell, 5–10°). A light
  just behind an edge can light a surface a little, and one just above geometry, like a fire over its logs, is partly
  hidden from it.

## Layout

- `Runtime/` — runtime code, assembly `Acurati.Radiosity`, namespace `Acurati.Radiosity`. The volume, the light's
  buffers and textures on the GPU, the lights, and the baked data's format. `Runtime/Resources/Radiosity/` holds the
  compute shader of an update.
- `Shaders/` — `RadiosityLit.shader`, a copy of URP Lit whose changes are marked `Precomputed Radiosity`.
- `ShaderLibrary/` — HLSL shared by the shaders: the data layout and directions (`RadiosityCommon.hlsl`) and the Lit
  copy's hook (`RadiosityLit.hlsl`).
- `Editor/` — the bake, its ray hierarchy and the volume's inspector; assembly `Acurati.Radiosity.Editor`.
- `Tests/Editor/` — EditMode tests, assembly `Acurati.Radiosity.Tests.Editor`. The GPU tests need a graphics device.
- `Samples~/Cabin/` — the Cabin sample.
