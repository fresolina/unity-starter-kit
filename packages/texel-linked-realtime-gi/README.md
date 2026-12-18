# Texel Linked Realtime GI

Diffuse global illumination for static scenes in URP, after Rasmus Barringer's light map radiosity. The bake stores, for
each light map texel, links to a hierarchy of the surfaces it sees; at runtime the light bounces along those links on the
GPU, a bounce per update, while lights move, switch and flicker, and doors swing.

Status: in development. The design is in [Docs/texel-linked-realtime-gi/design.md](../../Docs/texel-linked-realtime-gi/design.md)
and the steps to build it in [Docs/WIP/texel-linked-realtime-gi.md](../../Docs/WIP/texel-linked-realtime-gi.md).

## Use

1. Add a **Texel Linked GI Volume** (Component > Rendering) around the static geometry it lights.
2. Mark that geometry Contribute Global Illumination, with lightmap UVs (UV1), and give it the **Texel Linked GI/Lit** shader.
3. Press **Check Geometry** on the volume: it lists surfaces that leak light between rooms or waste texels, and changes
   nothing. **Cut At Rooms** beside one splits it into an object per room. Undo, or **Restore Uncut Surface** later, takes it back.
4. Save the scene and press **Bake** on the volume.

Requirements: URP 17.7, compute shaders.
