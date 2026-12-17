# Traced Surface GI

`com.acurati.traced-surface-gi`

Diffuse global illumination for static scenes lit by dynamic lights, for URP. Light lives on the static surfaces, in
texels laid out by their lightmap UVs, and rays are traced at runtime against the static triangles: no light leaks
through walls, and lights can move. Static lights can also be baked in the Editor in seconds, and load converged.
Work in progress: see [its design document](../../Docs/traced-surface-gi/design.md).

## Install

Add it to a project's `Packages/manifest.json`:

```json
"com.acurati.traced-surface-gi": "https://github.com/fresolina/unity-starter-kit.git?path=/packages/traced-surface-gi"
```

Requires Unity 6000.7, URP 17.7 and a platform with compute shaders.

## Quick start

1. **Static geometry.** Renderers with the static flag **Contribute Global Illumination** are built. Those with
   lightmap UVs (UV1: **Generate Lightmap UVs** in the model importer, or Unity's own primitives) get texels; the rest
   only block light. **Scale In Lightmap** scales a renderer's texel density. Transparent materials neither block nor
   hold light. Margins between UV charts don't matter: each chart gets a place of its own in the light texture.
2. **Shader.** Give the receivers' materials the shader **Traced Surface GI/Lit**: URP Lit with the traced light as
   its ambient light, with the same properties. Other materials keep URP's ambient light. A shader of your own can read
   the light too: build its forward pass as that shader's is (`TracedGiLit.hlsl`), and give its SubShader the tag
   `"TracedSurfaceGi" = "Lit"`, so that moving objects get light from the probes. To cast shadows as its own shader does
   while a volume lights the scene, give its ShadowCaster pass `Cull [_TracedGiShadowCull]` and
   `Offset [_TracedGiShadowSlope], [_TracedGiShadowUnits]`, without declaring those as properties.
   [Procedural Materials](../procedural-materials/README.md)' per pixel shaders do all this by themselves.
3. **Volume.** Add **Rendering > Traced Surface GI Volume** to a GameObject and size its box around the area. Save the
   scene and press **Build Geometry**. It runs in the background, with its stage and progress in the inspector and in
   Unity's background tasks, and a Cancel button; the inspector then lists what the built geometry holds (triangles,
   the BVH, charts, records per level, the light texture, probes, contact occlusion, and the data's size by part). The
   build writes `<volume name>.tracedgi.bytes` into a folder named after the
   scene, holding nothing but what the static geometry decides: no light. Build again after changing static geometry:
   the inspector warns when the build is out of date, and names what changed (a renderer moved, its mesh or materials
   changed, one added or removed, or the volume's box, texel size or occlusion radius).
4. **Ambient occlusion.** The build also traces contact occlusion, four times finer than the texels: the dark lines
   where surfaces meet, which the texels are too coarse to show. **Ambient Occlusion** on the volume switches it;
   **Occlusion Radius** sets how far it reaches (build again after changing it), **Occlusion Strength** how dark it is,
   and **Occlusion On Direct Light** how much it also darkens the lights' direct light (Forward and Forward+).
5. **Solving.** In Play mode the light is always solved. In the Editor, **Resolve In Editor** says whether it is solved
   there too; off, the light keeps what it last held. **Wait For Parents** makes each level start only from a converged
   coarser one (2 m first, then 1 m, 50 cm and 25 cm) instead of overlapping them; changing it restarts the light.
   **Rays Per Texel** sets the most rays each texel takes at runtime: more is less noisy and slower to finish.
6. **Baking.** Set a light's Mode to **Mixed** to make it static, then press **Bake** on the volume. The bake converges
   the sky, emission and every Mixed light in the background, with **Bake Rays Per Texel**, and writes
   `<volume name> Bake.tracedgi.bytes` next to the built data. Those layers then load converged and trace nothing;
   Realtime lights still converge at runtime. A baked light can still be switched, dimmed and recoloured, and one
   that moves converges again from its baked light. The inspector warns when the bake is out of date and says why.
   A Mixed light under an inactive GameObject is baked too, so lighting scenarios that switch a sun and a moon by
   activating them (day and night) load each one converged when it comes on.
7. **Rooms (analysis).** **Find Rooms** on the volume finds the rooms in the static geometry, the openings between them
   and to the outside, and the hidden cavities (the inside of a hollow wall, the space under the terrain), and shows
   them in the inspector and, while the volume is selected, as boxes in the Scene view. **Split Into Rooms**
   (experimental, build again after changing it) makes each room a cell: a ray traces its own room's geometry first and
   the rest of the scene only when it leaves through an opening. The light is the same; the inspector lists the cells.
8. **Reflection probes.** Add a Reflection Probe in the volume's box, set its **Type** to **Custom** and leave its
   **Cubemap** empty. The volume renders it into memory once the light shows at its coarsest level, and again after the
   light has changed: nothing to bake and no file. As a sun moves, the probes are captured again every few degrees near
   the horizon and seldom with it high (**Probe Sun Step**, degrees moved by elevation), a face a frame. Put the probe's
   own position where the picture should be taken from, such as the middle of a room at head height, and fit its box to
   the walls. After moving objects or changing materials, toggle the volume off and on (or call
   `RecaptureReflectionProbes`). A probe with a cubemap of its own is left alone, and **Capture Reflection Probes** on
   the volume switches the whole thing off.
   **Place Reflection Probes** (under Rooms) adds such a probe to every enclosed room that has none; a space open to
   the sky counts as outside. Move, resize or delete them as you like. Turn on **Box Projection** and **Probe
   Blending** in the URP asset. For a mesh running through more than two rooms, such as one floor slab, use Forward+:
   Forward gives a renderer two probes at most.
9. **Debug.** The volume's **View** shows, in place of the light, each texel's albedo or a colour per record, at the
   chosen **Level** (25 cm, 50 cm, 1 m or 2 m): the coarse levels split into islands where something stands on a
   surface, such as a wall on a floor that runs on under it.
10. **Exposure.** For light at real-world levels (a light's intensity its illuminance in lux divided by pi: the sun
   about 31,800, the full moon about 0.08), turn on **Use Exposure** in the Graphics settings (URP 6.7's pre-exposure)
   and add **Rendering > Traced Surface GI Auto Exposure** to the scene. It meters the main camera's frame, favouring
   the middle of the view, and sets the exposure, adapting like an eye between its EV limits, with dark scenes kept a
   little dark; below about 0.04 nits it fades colour to the bluish grey of rod vision (**Rod Vision**, through the
   volume's Color Curves). Every URP Lit and Unlit shader, the skybox and Traced Surface GI/Lit apply the exposure
   themselves. Also add a volume with **Tonemapping** set to **AgX**, turn on HDR in the URP asset and post-processing
   on the camera: the eye compresses highlights, and without a tonemapper a window ten stops brighter than the room
   clips to white. The sky's light is the ambient probe, so a physically bright skybox gives physically bright sky
   light.

The **Rooms** sample is an L-shaped house of six rooms, and Room 7 on one floor slab, with doorways between them and some furniture, for lighting from the inside and from the sun: the west room, Room 5 and the far-west Room 6 have a lamp and no window (inside light only), Rooms 3 and 4 a window and no lamp (sun only), with a door between them to open and close (E or the button in play), which relights both. Room 7 is a room with a 20 cm hole in its roof and no lamp, lit only through it while its door to Room 6, closed at the start, stays closed (R or the button opens it). Each room has a number drawn in the Scene view (`RoomLabel`). The
**Cabin** sample is the precomputed radiosity package's cabin, the same meshes, lights and camera, lit by traced
surface GI instead, to compare the two. Both samples' lights are Mixed and baked.
