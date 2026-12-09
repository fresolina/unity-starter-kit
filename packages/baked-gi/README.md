# Baked GI

`com.acurati.baked-gi`

Global illumination for static interiors, baked in the Editor and played back by the player without tracing a ray. The
light is baked per light and per state of the doors, so lights switch on and off and doors open and close at runtime, and
the light follows. It is [Traced Surface GI](../traced-surface-gi/README.md) cut down to what a bake needs: one detail
level, one probe per room, nothing traced at runtime. See [its design document](../../Docs/baked-gi/design.md).

## Install

Add it to a project's `Packages/manifest.json`:

```json
"com.acurati.baked-gi": "https://github.com/fresolina/unity-starter-kit.git?path=/packages/baked-gi"
```

Requires Unity 6000.7, URP 17.7 and a platform with compute shaders.

## Quick start

1. **Static geometry.** Renderers with the static flag **Contribute Global Illumination** and lightmap UVs get texels, at
   the volume's **Texel Size** times each renderer's **Scale In Lightmap**. Give the receivers' materials the shader
   **Baked GI/Lit** (URP Lit, same properties).
2. **Volume.** Add a **Baked GI Volume** to a GameObject and size its box around the area. **Build Geometry** (in the
   background), then set the lights to bake to Mode **Mixed** and press **Bake**. Both write assets next to the scene.
3. **Doors.** For a door that changes the light, add a **Baked GI Switch** where it stands (its opening, and a point inside
   the room behind it), press **Find Switches** on the volume, then Build Geometry and Bake again. Drive `Open` from 0
   (closed) to 1 (open) from your door's script: the light blends between the two baked states.
4. **Lights.** A baked light's enabled state, colour and intensity are read every frame: change them freely.

The **Rooms** sample is a scene of seven rooms, two doors and three lamps.
