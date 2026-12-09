# Baked GI: design

`com.acurati.baked-gi` (`Acurati.BakedGi`) is the baked variant of [Traced Surface GI](../traced-surface-gi/design.md), cut
down to what a bake needs. The Editor traces the scene once, per light and per state of the doors, and the runtime only mixes
the results. Nothing is traced in a player: a lit frame costs one small compute pass when a light's strength or a door's
openness changes, and nothing otherwise.

## What it keeps from Traced Surface GI

- **Texel charts and one atlas.** One detail level: every surface is sampled at `_texelSize` (scaled by the renderer's Scale
  In Lightmap). The built geometry is the same, minus the coarser levels, the refinement hierarchy of records and the
  runtime update machinery. Each receiver's UV1 addresses the atlas through the mesh's additional vertex streams.
- **Light layers.** The light of the scene is a sum of layers: emission, up to eight baked lights, and the sky's four
  spherical-harmonic patterns. Each is baked once at unit strength. The runtime light texture is the sum of each layer times
  its multiplier (a light's colour, intensity and enabled state; the sky's current ambient probe; the emission scale), so
  switching a light off is changing a multiplier.
- **Rooms.** The room finder, the cells and the doorways are unchanged, and a moving object reads the light of the room it is
  in. There is no grid of probes: each room has up to eight sample sites, chosen by farthest-point sampling over its empty
  voxels, and its probe is the SH the bake gathers at them (the exterior has its own).
- **Contact occlusion** at the build, finer than the texels.

## What it drops

The runtime tracer and its BVH, the per-frame updates and fades, the probe grid, the coarser levels, runtime reflection probe
capture, the flicker maps and the debug views. The Editor assembly still carries the engine that bakes, so the code the bake
needs is shared with nothing else in a build.

## Switches: lighting that follows the doors

A `BakedGiSwitch` is a door or doorway whose openness changes the light. The bake works out, per layer, which switches
change it (`BakedGiBaker.DependsOn`: a layer baked with a switch open and shut that differs more than a tolerance depends on
it). A layer is then baked once for every combination of the switches it depends on: a light behind one door has two images,
a light two doors reach has four, and the sky and emission, which almost every door changes, have the full set. At most four
switches, so at most sixteen variants a layer.

At runtime a switch's `Open` (0 to 1) blends the variants: the layer's image is the multilinear blend of its variants by the
openness of each of its switches, so a swinging door fades the light through rather than popping it. A closed door is a slab
for the bake (`ClosedSlab`) and the builder separates the rooms on both sides of it as it does for a doorway in Traced Surface
GI (`WithShutDoors`).

Limits: the slab is axis aligned, and a door that is not a switch does not change the light.

## Baked data

Two assets next to the scene:

- **Built geometry** (`<Volume>.bakedgi.bytes`): everything the Editor traces against. It is Editor-only (the field exists
  under `UNITY_EDITOR`), so it never enters a player build.
- **Bake** (`<Volume> Bake.bakedgi.bytes`): what a player holds. The atlas size, each receiver's UV1, contact occlusion, the
  rooms, and per layer and variant a light image (R11G11B10, see `BakedGiPacking`) and the rooms' SH probes.

Both are in Git LFS (the root `.gitattributes`). A layer's images are uploaded as one `Texture2DArray`.

## Runtime

`BakedGiVolume.Compose` runs `BakedGiCompose.compute` over the terms (layer image index and weight, at most 128) into the
light `RenderTexture`, and sums the same weights over the rooms' SH. It runs when a term changed since the last frame, not
per frame. Materials with the `Baked GI/Lit` shader (a copy of URP's Lit, with its differences marked `Baked GI`) read the
light texture through UV1 and, if they belong to a moving object, the room SH selected by a user value.

## Costs

Measured in [performance.md](performance.md).
