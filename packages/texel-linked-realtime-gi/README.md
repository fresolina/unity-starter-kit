# Texel Linked Realtime GI

`com.acurati.texel-linked-realtime-gi`

Diffuse global illumination for static rooms in URP, after Rasmus Barringer's light map radiosity. The bake stores, for
each light map texel, links to a hierarchy of the surfaces it sees, never light. At runtime the light bounces along those links on the
GPU, a bounce per update, while lights move, switch and flicker and doors swing. While nothing changes, nothing is computed. See
[its design document](../../Docs/texel-linked-realtime-gi/design.md).

## Install

Add it to a project's `Packages/manifest.json`:

```json
"com.acurati.texel-linked-realtime-gi": "https://github.com/fresolina/unity-starter-kit.git?path=/packages/texel-linked-realtime-gi"
```

Requires Unity 6000.7, URP 17.7 with Forward or Forward+, and a platform with compute shaders.

## Quick start

1. **Static geometry.** Mark it **Contribute Global Illumination**, with lightmap UVs (UV1; they need no margins, as the bake moves the faces apart), and give it the shader **Texel Linked GI/Lit** (URP Lit, same properties).
   Leave **Batching Static** off, which would drop the bake's UVs.
2. **Volume.** Add a **Texel Linked GI Volume** (Component > Rendering) and size its box around the geometry.
3. **Rooms and openings.** Add a **Texel Linked GI Room** per room, its box fitted to the inside walls, and a **Texel Linked GI Opening** per doorway, window and passage.
   Uncovered space is the exterior.
4. **Doors.** Set an opening's **Kind** to **Door**, list the door's renderers under **Leaf**, and set its `Open` from 0 (shut) to 1 (open) from a script as it swings.
5. **Check Geometry** on the volume lists surfaces that leak light between rooms or waste texels, and changes
   nothing. **Cut At Rooms** beside one splits it into an object per room. Undo, or **Restore Uncut Surface** later, takes it back.
6. Save the scene and press **Bake** on the volume. Keep the `.texellinkedgi.bytes` file in source control.

Reflection probes in the volume of type **Custom** with no cubemap are rendered in Play mode, and again as the light changes.

Every directional, point and spot light with an **Indirect Multiplier** above 0 bounces, and can change at any time. Glowing surfaces bounce as baked; a **Texel Linked GI
Emission** scales a group of them. A **Texel Linked GI Steady Light** beside a flickering light keeps its bounce even, which then costs nothing. Objects that move take the light of the room they stand in, and on the sides that face an opening the light from beyond it. The
[level designer guide](../../Docs/GUIDE.md#texel-linked-gi) has the details, and the [scripting guide](../../Docs/SCRIPTING.md#texel-linked-gi) what game code has to set.

## Limits

Static geometry carries the light, and has to be baked again when it changes. Reflections are not traced. The bounce is as soft as its texels, 25 cm inside by default. At most 63 openings. One volume at a time.
Only materials with Texel Linked GI/Lit receive it.

The **Rooms** sample is a scene of seven rooms, two doors, three lamps, a sun and a flashlight.
