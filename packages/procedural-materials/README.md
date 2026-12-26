# Procedural Materials

Materials generated for objects instead of made by hand, for URP: give an object a surface type, such as bricks, wood, tiles, rubble stone,clay or cloth, or packed earth,
and its texture is drawn once on the GPU, with UVs laid out at true scale that start at the object's edges. No texture
files and no UV mapping. See [its design document](../../Docs/procedural-materials/design.md), which also says what is not
built yet. Baked textures are compressed on Windows (Direct3D, BC7 and BC5), on Vulkan devices with ASTC, such as
Quest, and on the web (WebGPU, some frames after they first show); elsewhere they take four times the memory.

## Use

1. Add the **Procedural Surface** component (`Rendering/Procedural Surface`) to an object's root, not to the GameObject with
   the Mesh Renderer.
2. Pick a **Type** from the package (red, old, yellow, dark and white painted brick; pine, oak, dark varnished, white
   painted and weathered wood; white, blue subway, terracotta and stone tiles; rubble stone for cellars and field stone, and packed earth; rough dark boards; clay chinking, moss, plaid wool, linen and a woven rug; weathered logs and their sawn ends, for meshes unwrapped in metres, which **Log**'s generator describes; the *Gallery* scene of the sample shows a wall of many of them, per pixel, and baked with its **Cache textures** checkbox), or your own from **Create > Procedural Materials >
   Surface Type**.

   **For woods, cellars and cabins**, drawn per pixel but for rotten timber, which is baked: forest floor, grass, snow, dirt path, mud, gravel, rooted and freshly dug earth,
   granite and cave rock; pine, spruce and birch bark, for trunks unwrapped in metres; flagstones, rotten timber, burlap
   sacking, wrought and rusty iron, corrugated iron for a shed's roof, worn leather, charred logs and hearth ash (which glow), sooty stone, aged paper,
   glazed pottery and terracotta. A generator's own description says what it draws and which meshes need **Own UVs**.
   Earth and rubble stone take them too, for uneven walls unwrapped in metres; **Spade** and **Stones** make earth look freshly dug.
   The *Gallery* shows them in its *Forest* and *Cellar and cabin* bays.

A building takes one component on its root: walls then run on across its objects, courses meet round it and bricks
interlock at the corners. Selected, it draws its courses in the Scene view, and its Inspector lists window and door edges
that cut through bricks.

It covers every Mesh Renderer below it, except those below another Procedural Surface, and shows at once in the Scene view.
The scene file keeps the objects' own meshes and materials.

Copies of an object, such as crates, each with a Procedural Surface of its own, share one fitted mesh when they have the
same size and face the same way, and so look alike. Under one surface for all of them, each gets a mesh and a look of its
own.

**Prefabs spawned while the game runs** would be fitted then, which needs **Read/Write** on their meshes. Turn on **Fit In
Prefab** on the prefab's Procedural Surface instead: the fitted meshes are made in the Editor, kept in a _`<name>` Fit_
asset beside the prefab (commit it too), and made again when the prefab is saved and before Play mode and builds. A copy
uses them when it is spawned at the prefab's size, anywhere, and turned any way for boards, or only round the vertical
for bricks and tiles. Changed from that, or with another type, it is fitted while the game runs, as without the option.

| Field      | What it does                                                                                                                                                       |
| ---------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| Type       | The surface type.                                                                                                                                                  |
| Exceptions | Optional: where a renderer has a given material, it gets another type.                                                                                             |
| Direction  | Which way courses or boards run. Automatic: courses are level, boards follow each face's longest side.                                                             |
| Template   | The material to copy, which decides the shader. Empty: URP Lit. A template needs **Normal Map** assigned and **Source** of the smoothness set to **Albedo Alpha**. |
| Per Pixel Renderers | Optional, with a Template: renderers drawn per pixel all the same, such as those with a lightmap. |

A surface type's **Generator** dropdown picks the kind of surface, and the Inspector shows its settings.

Some kinds of surface also draw a **metal map** (iron, corrugated sheets) or an **emission map** (charred logs and ash, which glow, brighter
or dimmer with their **Brightness**). The package's own template for them, *Surface Template Maps*, has URP's metal map
and emission switched on; a **Template** of your own needs **Metallic Map** or **Emission** on, which the console says once
if it is not. Such a surface has no height map.

**Per Pixel** (on by default) works the surface out in every pixel instead of baking a texture: sharp up close,
without repeats, and one small shared texture (1.4 MB; rubble stone has a grain texture of its own, 1.4 MB more) instead of 11 MB a brick type. Wood costs about twice the GPU time of its baked textures. It uses the package's own lit shader, so a Dynamic
Surface with a **Template** (a GI package's Lit, say) bakes instead. For [Baked GI](../baked-gi/README.md), tick **Baked GI** on the Procedural Surface: its materials read the baked light, per pixel and with baked or cached textures.

A game can also switch per pixel surfaces to baked textures while it runs, with `ProceduralTextureCache.CacheTextures`
(below): the _Gallery_'s **Cache textures** checkbox does. To edit its world-space UI Toolkit signs, select the
**Gallery** object in the sample scene and edit **Signs** on its **Surface Gallery** component.

A surface type's **Resolution** (Double, Full, Half, Quarter) sizes its baked textures, and the Inspector says what that
comes to in texels and memory. Phones and headsets halve it again, unless the game sets `ProceduralTextureCache.Quality`.

**Height Map** (bricks, off by default) also bakes the surface's height, which shifts the textures with the angle of view,
so that joints look sunk in; the mesh stays flat. **Height Scale** exaggerates it; above 2 or so, edges start to smear. It
needs baked textures: turn **Per Pixel** off, as the ready type _Red Brick Relief_ has it. A **Template** of your own
needs a texture in its **Height Map** slot, any one. `ProceduralTextureCache.HeightMaps = false` turns height maps off
everywhere, for materials acquired afterwards.

All objects of
a baked type share one texture. The same settings and **Seed** give the same texture.

## From code

```csharp
ProceduralTextureCache.TexelsPerFrame = 262144;  // generate baked textures over frames, a plain colour until ready
await ProceduralTextureCache.Ready();            // for a loading screen
ProceduralTextureCache.CacheTextures = true;     // per pixel surfaces bake, and change over as their textures are ready
```

`CacheTextures` (off by default) is for every Procedural Surface that shows per pixel, and may be switched at any time. On,
each stays per pixel until its textures are ready; set `TexelsPerFrame` too, or they are all generated in one frame. Off,
they are per pixel again, and the textures made for the cache are destroyed (those that something else asked for stay).
A type with **Height Map** on gets its height map when cached.

## Limits

- Flat faces with vertices of their own, as on boxes and hard-edged models. Rounded shapes keep their own UVs, and the
  Inspector says how many faces that is.
- Objects must not be **Batching Static**: the Inspector says which are and turns it off.
- Meshes made or loaded at runtime need **Read/Write**; a scene's own do not, nor do spawned prefabs with **Fit In
  Prefab**.

## Own kinds of surface

Subclass `SurfaceGenerator`: its `Pattern` tells how the texture may be laid on a face, its shader draws it, and its
serialized fields are its settings. It appears in the dropdown by itself. `BrickGenerator` and `WoodGenerator`, with
their shaders in `Runtime/Resources/ProceduralMaterials/`, are the examples. Override `ExtraMap` to draw a metal or an emission
map besides the others, which the shader writes with `DtWriteExtra` (`IronGenerator` and `CharGenerator` do).
