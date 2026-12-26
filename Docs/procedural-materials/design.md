# Procedural Materials: design

Status: milestones 1 and 2 of the [plan](#plan) are built in `packages/procedural-materials/`: bricks and wood, chosen per object, with
walls fitted together across objects, and baked textures compressed on Direct3D and on a Quest (part of milestone 3). Every surface type can also be drawn [per pixel](#per-pixel),
which is the default. Baked bricks can have a [height map](#height-map). What exists is under [Current state](#current-state);
the rest of this document is the design. Items marked **(unverified)** come from documentation, source code or reasoning
and have not been tested here. 2026-12-03.

## Goal

A level designer gives an object a surface type, such as bricks or wood, and it looks right: the texture is generated,
at the right scale, and laid out to fit the object. There are no texture files in the project and no UVs to make by hand.

- **Fitted, not just tiled.** A brick wall starts with a brick at its end, not with a slice of one. Courses (the rows of
  bricks) run level round the corner, and the bricks interlock there. Floorboards run along the room.
- **Generated once, then read as any other texture.** The generator may be slow and detailed, because it runs once. The
  game draws with ordinary compressed textures with mipmaps.
- **The type is a choice.** Bricks and wood are built first, together, so that nothing is made for bricks alone. Adding a
  third type must not touch the code that fits, caches or applies textures.
- **PC, Quest 3 and the web (WebGPU)**, with texture size as the quality setting.

A package of its own: `com.acurati.procedural-materials`, in `packages/procedural-materials`, assembly and namespace
`Acurati.ProceduralMaterials`, depending only on URP. It refers to no other package here.

## Decisions

1. **A baked result is ordinary.** A mesh with UVs, and a material whose `_BaseMap` and `_BumpMap` are textures. So it works
   with URP Lit and with the three GI packages' copies of it, and no shader or package has to know about this one.
   Every surface may also be drawn [per pixel](#per-pixel), with a shader of this package's own.
2. **One repeating texture per type, shared by every object of that type.** The fitting is in the UVs, not in the texture:
   each wall shifts and slightly stretches the same texture until bricks meet its ends. A texture per wall would cost
   memory by the square metre; this costs nothing per wall.
3. **No atlas for repeating textures; one for what does not repeat.** See [Atlas](#atlas).
4. **Compressed on the GPU after generating.** Uncompressed textures would take four times the memory, and on Quest the
   memory traffic costs frame time too.
5. **Everything is in metres.** A brick is 215 mm on any object, whatever the object's scale.
6. **Deterministic.** The same type and seed give the same texture. Random numbers come from hashes of integers (of floats
   made of products and fractions, in the per pixel hearth ash), not from `sin`, which differs between GPUs.

## How it is used

1. Add a **Procedural Surface** component to the object's root (not to the GameObject with the Mesh Renderer, as everywhere
   in this repository).
2. Pick a **Type**: an asset, such as _Red Brick_ or _Pine Floor_. The package ships a few, and a game makes its own with
   **Create > Procedural Materials > Surface Type**.

It covers every Mesh Renderer below it, except those below another Procedural Surface, and shows the result at once in the
Scene view. So a house has one on its root set to bricks, and its floor, a child, has its own set to wood.

| Field      | What it does                                                                                                                                                                                              |
| ---------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Type       | The surface type, for everything below the component.                                                                                                                                                     |
| Exceptions | Optional, a list of material and type: where a renderer had that material, it gets that type instead. An imported house in one piece gets bricks on its _Wall_ material and wood on its _Floor_ this way. |
| Direction  | Which way courses or boards run. Automatic: courses are level; boards follow the face's longest side. Or along the object's X, Y or Z.                                                                    |
| Template   | The material to copy, which decides the shader: the package's URP Lit one, or one using a GI package's Lit.                                                                                               |
| Per Pixel Renderers | Optional, with a Template: renderers drawn per pixel all the same, such as those that read a lightmap. The others, and all where textures are cached, get the Template. |

### Choosing a type

A surface type asset holds one generator and its settings. The generator is picked from a dropdown of every generator
there is, and the Inspector then shows that generator's fields:

```
Red Brick (Surface Type)                  Pine Floor (Surface Type)
  Generator   [ Bricks      v ]             Generator   [ Wood        v ]
  Seed        1                             Seed        1
  Bond        Running                       Layout      Boards
  Brick       215 x 102.5 x 65 mm           Board       140 mm wide, 2.24 m long
  Joint       10 mm                         End Joints  Staggered
  Colours     (gradient), Burnt 10 %        Species     Pine (rings, colours, knots)
  Wear        0.3                           Finish      Oiled
```

Changing Generator from Bricks to Wood changes every object that uses the asset. The dropdown is a `[SerializeReference]`
field filled from all subclasses of `SurfaceGenerator`, so a game's own generator appears in it without registration.

### From code

```csharp
var surface = house.AddComponent<ProceduralSurface>();
surface.Type = pineFloor;       // a SurfaceType asset, or one made in code
surface.Refresh();              // after changing meshes, scales or children below it
ProceduralTextureCache.TexelsPerFrame = 262144; // spread generating over frames, a placeholder until ready
await ProceduralTextureCache.Ready();         // everything asked for has been generated: a loading screen waits for this
```

## Parts

```
SurfaceType (asset) --> SurfaceGenerator (Bricks | Wood | ...)
     |                        |  describes the pattern      |  draws it
     v                        v                             v
ProceduralSurface -------> SurfaceFitter                ProceduralTextureCache --> TextureCompressor
(on the root)           (faces, runs, UVs)           (one set per type)      (BC7, ASTC, ...)
     |                        |                             |
     +------ the renderer gets a mesh with UVs and a shared material ------+
```

| Part                  | Job                                                                                            |
| --------------------- | ---------------------------------------------------------------------------------------------- |
| `SurfaceType`         | Asset: a generator and its settings.                                                           |
| `SurfaceGenerator`    | Abstract. What the pattern is (`SurfacePattern`) and how to draw it (a shader and its values). |
| `ProceduralSurface`      | Component: which renderers get which type.                                                     |
| `SurfaceFitter`       | Meshes and a pattern in, UVs and tangents out. Pure C#, no GPU, tested without a scene.        |
| `ProceduralTextureCache` | Generates each texture set once, keeps it while used, and hands out the shared materials.      |
| `TextureCompressor`   | Turns a generated texture into a compressed one.                                               |
| `FittedMeshes`        | The copies of meshes with fitted UVs: one for all fits that come out the same.                 |

### What a generator provides

This is the line between "a type" and the rest, and the reason to build two types at once. The fitter must never ask "is
this bricks?"; it reads the pattern.

```csharp
[Serializable]
public abstract class SurfaceGenerator {
    public int Seed;
    /// <summary>Raise when the shader or the maths changes the result, so cached textures are made again.</summary>
    public abstract int Version { get; }
    /// <summary>The layout the fitter lays on meshes.</summary>
    public abstract SurfacePattern Pattern { get; }
    /// <summary>The generating shader in Resources: pass 0 draws the height, pass 1 colour and normal.</summary>
    public abstract string ShaderResource { get; }
    /// <summary>The shader's own values.</summary>
    public abstract void SetProperties(Material material);
    /// <summary>A map drawn besides colour, smoothness and normal: none, metal or emission. Pass 1 writes it to target 2.</summary>
    public virtual ExtraMap ExtraMap => ExtraMap.None;
    /// <summary>How many times as bright as its emission map a surface glows.</summary>
    public virtual float Glow => 1f;
}

public struct SurfacePattern {
    public Vector2 TileSize;      // metres covered by the texture before it repeats
    public Vector2Int TileTexels; // at full quality; a lower quality halves it
    public Vector2 Step;          // metres: where the pattern may start or end, across and up; 0 anywhere
    public float Gap;             // metres: the joint between two pieces, centred on a step
    public Vector2 Period;        // metres a random offset may move without changing the phase: a brick, two courses
    public Vector2 MaxStretch;    // how much a piece may be stretched to fit, per axis, e.g. 0.04
    public CutRule CutAcross;     // when it does not fit: Centre, AtEnd, Free
    public CutRule CutUp;
    public PatternUp Up;          // Level (courses), AlongLongest (boards, beams)
    public bool Alternates;       // every other row is shifted by one step: bricks interlock at corners
    public bool Solid;            // the material goes through a thin object: its vertices get their place in it
}
```

The cache's key is the generator's class, `Version` and its serialized fields (`JsonUtility`), so a new setting cannot be
forgotten in it.

**A map of its own.** A generator that overrides `ExtraMap` with `Metallic` (URP's metal map: red is how much of the
surface is bare metal) or `Emission` (the colour a surface gives off by itself, in linear light, which `Glow` multiplies)
writes it with `DtWriteExtra` in place of `DtWrite`, to a third target. The set then has a third texture, compressed like the
colour and counted with the others ([textures of a set](#textures-of-a-set)), black until it is drawn. Its materials are
copies of *Surface Template Maps* (and *Surface Template Maps Baked GI*), which have URP's metal map and emission on; a
template of a game's own needs the same, and the cache warns once when it has not. A surface with a map of its own has no
[height map](#height-map): the templates have the one or the other. Iron and corrugated sheets have a metal map;
charred wood and ash have emission.

How the two types, and later ones, fill it in:

| Type                                  | Step                                       | Gap             | Alternates  | Cut                                   | Up                     |
| ------------------------------------- | ------------------------------------------ | --------------- | ----------- | ------------------------------------- | ---------------------- |
| **Bricks**, running bond              | half a brick (112.5 mm) x a course (75 mm) | 10 mm           | yes         | centred, equal at both ends           | level                  |
| **Wood**, boards                      | a board's width across; none along         | 2 mm            | no          | centred across; cut at the end along  | along the longest side |
| **Wood**, solid (a beam, a table leg) | none                                       | none            | no          | free: starts at a random board's edge | along the longest side |
| **Ceramic tiles**                     | a tile x a tile, or half a tile across     | the grout, 3 mm | when offset | centred                               | level                  |
| **Plaster and clay**, **woven cloth** | none                                       | none            | no          | free                                  | level                  |
| **Logs**                              | none                                       | none            | no          | not fitted                            | the mesh's own UVs     |
| **Moss**                              | none                                       | none            | no          | free                                  | level, or own UVs      |
| **The [library](#the-library-for-woods-cellars-and-cabins)**: earth, rock, bark, iron, leather, ash and the rest | none | none | no | free | level, or own UVs for a shaped mesh |
| Concrete (later)                      | none                                       | none            | no          | free                                  | level                  |

## The two types

Both work the same way. The generator first draws a **height map**, in metres, with an id and a random value per piece.
A second pass, shared by all types, turns the height into normals and occlusion; the colour and smoothness come from the
height, the ids and more noise. Colour, dents and shadowed joints therefore always agree, as they do in a real surface.
All noise repeats with the tile, so the texture has no seam.

### Bricks

- **Size.** The default is a common brick, 215 x 102.5 x 65 mm with 10 mm joints. Brick plus joint is 225 x 75 mm, and half
  a brick plus its joint is exactly a brick's short side plus its joint (112.5 mm). That is why bricks interlock at a
  corner, and the fitter depends on it. For other sizes, the Inspector warns when length + joint is not 2 x (width + joint).
- **Tile.** 8 bricks x 24 courses is 1.8 x 1.8 m: 2048 x 2048 texels on PC (1,138 per metre, 0.9 mm each) and
  1024 x 1024 on Quest (569 per metre).
- **Layout.** Running bond first (every course shifted half a brick), and stack bond, which needs nothing more. English and
  Flemish bond need different pieces at corners, and come later.
- **Height.** Per brick: a rounded box, a little smaller, turned, tilted and pushed in or out at random; chipped edges;
  fine grain and pits. Between them mortar, set back by an adjustable depth, with sand in it.
- **Colour.** Per brick, from a gradient by its random value, with a share of burnt, darker ones; uneven within the
  brick; the mortar its own colour. Dirt gathers in the joints.

### Wood

- **Cut from a trunk.** The grain is not drawn as lines. A trunk is a solid: growth rings round a pith, with knots where
  branches pushed the rings aside. A board is a flat cut through it (`DtSawnCut`). About 45 % are cut from the trunk's
  side and show nearly straight lines; the others near its middle. A trunk narrows, so along a board the cut comes
  steadily closer to the pith or further from it, which draws arches that all open one way. Only a slight wander is
  added, and a piece of wood without ends swings slowly instead. Each board's rings are wider or narrower.
- **One solid through a thin object** (per pixel). An object no thicker than 0.3 m, a plank, a wall of planks, a floor or
  a beam, is one piece of the trunk all through: the boards are laid on its broadest face, and every other face cuts
  through the same boards. So a dark ring that reaches an edge goes on over it, as wide there as the ring is where that
  face cuts it, and **ends show rings** because they are cuts across the boards, darker and duller, with pores. Each
  vertex carries its place in the wood (across, deeper in, along) in **UV3**; UV1 stays free for lightmaps and GI. A
  broader box is no single piece of wood: each of its faces is planked by itself. A long box shows many boards on one
  face either way. A project that turns on _Optimize Mesh Data_ might strip UV3 from built meshes **(unverified)**.
  Baked textures have no inside: each face shows long grain of its own.
- **Rings differ from year to year**, in strength, and in width from about half to several times the mean.
- **Layouts.** _Boards_: floors, panelled walls, doors, crates, with a gap between boards and end joints that are staggered or
  absent. _Solid_: one piece of wood, for beams, legs and frames: the same texture without gaps, where each face gets
  its own random place.
- **Tile.** 8 boards of 140 mm x 2 of 2.24 m is 1.12 x 4.48 m: 1024 x 2048 texels on PC (914 per metre across the grain, 457
  along it, where wood changes slowly), 512 x 1024 on Quest.
- **Height.** Rounded board edges, the harder late wood of each ring standing up slightly, pores and fibres along the
  grain, boards a little uneven.
- **Colour and finish.** Early and late wood, knots, and a shift per board, from the species. Finish sets the smoothness and
  darkening: raw, oiled, varnished, painted (the paint covers the colour and leaves the height).

### Ceramic tiles

The third type (`TileGenerator`), added without touching the fitter, the cache or the component.

- **Layout:** a grid, or every other row shifted half a tile, which interlocks at corners as bricks do. Tiles are centred
  on a wall both ways, with equal cuts where they cannot be stretched by 4 %.
- **Look:** a shade per tile between two colours, **Gloss** from unglazed clay to glaze, **Unevenness** (tilted tiles,
  chipped edges), **Speckle** for clay and stone, and the grout's own colour and width.
- **Per pixel and baked**, as the others.
- **Ready types:** _White Wall Tiles_, _Blue Subway Tiles_, _Terracotta Floor Tiles_, _Dark Stone Tiles_, _Pale Stone
  Tiles_.
- **Measured** 2026-12-03, as under [Per pixel](#per-pixel), one run, a screen of white tiles: URP Lit without textures
  0.76 ms, per pixel 1.17, baked compressed 1.40, baked uncompressed 3.29.

### Rubble stone

The fourth type (`StoneGenerator`, 2026-12-13), for cellars and other walls of rough stone in mortar, again without
touching the fitter, the cache or the component.

- **Layout:** courses of one height (0.24 m). Every course has a joint at each module (0.48 m), shifted half a module in
  every other course, so walls end with a stone and corners interlock, as bricks do. Between two such joints lies one
  stone, two side by side, or one beside two on top of each other. The layout is shared by the baked and per pixel
  shaders (`ProceduralMaterialsStoneLayout.hlsl`).
- **Look:** outlines bent by noise, rounded shoulders into the mortar, humps, greys with a share of a warm rock
  (**Warm Share**), **Roughness** and dark **Damp** patches.
- **Grain** of its own (`ProceduralMaterialsStoneGrain.hlsl`): grit from noise at every size down to the texel, creases
  where the rock split, and light and dark flecks. No cells: a first version of Voronoi grains looked like polygons up
  close. Compared by eye with _Free Texture Stone Wall (22817933)_ on Wikimedia Commons (C Avery, CC BY 3.0), 2026-12-13;
  ochre patches and a dark crevice beside some stones come from the same comparison. A generator names such a texture
  with `GrainShaderResource`; it is made as the shared detail texture is, over the same 0.4 m (2,560 texels a metre,
  1.4 MB more), and only per pixel surfaces of that kind use it. Each stone reads its own place of it. The baked
  textures draw the same grain.
- **Per pixel and baked**, as the others, with a height range for **Height Map**. Per pixel reads the shared detail
  texture at three larger scales for its outlines and humps, so those differ from the baked ones. Stretched like that it
  is soft, which is why the grain is a texture of its own.
- **Ready type:** _Cellar Stone_, shown in the _Gallery_'s stone bay as a three sided corner lit by a lantern, and on the
  walls of the cellar in the demo's _Playground_.
- **Uneven walls:** with **Own UVs** it is laid by a mesh's UVs in metres (U along the wall, V up from 0 at its foot), for welded,
  smooth-shaded walls that have no flat faces to fit. Its stones then meet at a corner only as the UVs say.
- **Limits:** courses are level and of one height; there is no random rubble without courses, and no dressed quoins.

### Packed earth

The fifth type (`EarthGenerator`, 2026-12-13), a cellar's floor: trodden soil with pale dry patches, grit, pebbles of three
sizes pressed into it, loose straws and damp patches.

- **No layout:** no joints or courses, so a face starts anywhere in the texture, which covers 2.4 m.
- **Baked,** at about 850 texels a metre the grit stays sharp enough, and a floor costs a pixel no more than other
  baked types; per pixel it stays sharp at any distance.
- **Ready type:** _Cellar Earth_, on the floor of the cellar in the demo's _Playground_. With **Gravel**, **Puddles** and
  **Roots** it also makes the [library](#the-library-for-woods-cellars-and-cabins)'s _Dirt Path_, _Mud_, _Gravel_ and
  _Rooted Earth_.
- **A freshly dug wall:** **Spade** cuts it in overlapping strokes that run down it, 12 to 18 cm wide and 20 to 30 cm tall: shallow
  scoops, smoother and slightly glossier than the soil, with crumbs at their lower ends. The deepest cut at a place is the one
  that shows, so strokes meet in ridges and not in steps. **Stones** buries larger grey stones in it, 3 to 12 cm across. Both
  are 0 unless set, as the ready type _Dug Earth_ has them, on the bare wall of Playground's cellar. With **Own UVs** it follows an uneven mesh with UVs in metres, V up the wall.

### Plaster and clay

The sixth type (`PlasterGenerator`), for clay chinking between a log house's logs and for plastered walls: trowelled
lumps, grit, pits, hairline **Cracks**, darker stains and pieces of straw. No pieces, so nothing is fitted. A 1.2 m
tile of 1024 x 1024 texels. **Ready type:** _Clay Chinking_.

### Woven cloth

The seventh type (`WeaveGenerator`): warp and weft threads over and under each other, plain, or a plaid of a broad stripe
and a thin line both ways, with uneven threads and worn patches. The tile is two repeats of the plaid, 1024 x 1024
texels, with an even count of threads of at least 4 texels each, so that over and under meet at the tile's edge.
**Ready types:** _Plaid Wool_, _Linen_, _Woven Rug_.

### Logs

The eighth type (`LogGenerator`): a weathered round log, with grain parting round knots, drying cracks, silvered wood
and ridged patches of bark over a rim of inner bark (**Bark Amount**); or with **Cut End** its sawn end, with rings,
splits from the pith and a rim of bark. Compared by eye with The Cabin's log wall texture and photographs of log cabins.

- **Laid by the mesh's own UVs** (`PatternUp.Mesh`): fitting flat faces cannot follow a round log, so whoever makes the
  mesh unwraps it in metres, along the log and round it, with tangents to match. The fitter only scales them to tiles.
  An end is unwrapped from its middle, which lies at half the tile, with a radius of 0.1 m. A shifted start for each log
  keeps them from repeating. A mesh not unwrapped like this, such as Unity's cylinder, shows one tile to a UV unit,
  stretched.
- **Tiles:** 2.4 x 1.2 m at 2048 x 1024 for the side, 0.24 m square at 512 x 512 for an end.
- **Ready types:** *Weathered Log*, *Log End*.

### Moss

The ninth type (`MossGenerator`): clumps of short curved shoots, green where alive and brown where dried, with pale old
tips. For the moss packed between a log house's logs, as such houses are sealed, and for damp stones and ground.

- **No pieces**, so it is laid without fitting. With **Own UVs** it is laid by a shaped mesh's UVs in metres instead, as
  logs are: the shape of a packed groove, tufted and bulging, is the mesh's, not the texture's.
- **The relief is shallow** (about 5 mm between shoots and hollows): sharper normals did not survive ASTC, which gave
  26 dB against the 32 the tests ask for.
- **Ready types:** *Moss*, and *Chinking Moss* with Own UVs.

### The library for woods, cellars and cabins

2026-12-15. Surfaces for a cabin in the woods with a cellar and tunnels under it, built one at a time: each a generator, a
shader and ready types. All their generators are also **per pixel** (below); all are laid without fitting (**free**, level), and take **Own UVs** where a mesh
is shaped and its UVs are in metres. The fitter, the cache and the compressor did not change for them; only the
[map of its own](#what-a-generator-provides) that iron, corrugated sheets, charred wood and ash use added to them. Their shaders share
`ProceduralMaterialsShapes.hlsl`: the cells of a Voronoi scatter with their borders, a value for each cell and the way to the
nearest border, line segments and rotation. The *Gallery* shows them in two more bays, *Forest* and *Cellar and cabin*, on
walls, floors, trunks, a boulder, a sack, a pot and logs.

| Generator                                       | Ready types                        | Draws                                                                                        |
| ----------------------------------------------- | ---------------------------------- | -------------------------------------------------------------------------------------------- |
| `ForestFloorGenerator`                          | Forest Floor                       | Soil under needles and leaves, twigs, cones and moss                                         |
| `GrassGenerator`                                | Grass                              | Tufts of curved blades from above, dry ones, clover, thin soil                               |
| `SnowGenerator`                                 | Snow                               | Drifts, wind ripples, a crust that glints, what fell from the trees                          |
| `EarthGenerator`, with Gravel, Puddles, Roots, Spade, Stones | Dirt Path, Mud, Gravel, Rooted Earth, Dug Earth | Trodden soil, standing water, loose stones, roots hanging in a dug wall, spade cuts with stones |
| `RockGenerator`                                 | Granite, Cave Rock                 | Rock broken along planes: boulders, outcrops, the walls of caves and tunnels                 |
| `BarkGenerator`, `BirchBarkGenerator`           | Pine Bark, Spruce Bark, Birch Bark | Plates parted by furrows, with lichen; white paper with lenticels and peeling strips         |
| `FlagstoneGenerator`                            | Flagstones                         | Split slabs worn flat, grit in the joints, damp and moss                                     |
| `WoodGenerator`, with Rot and Mould             | Rotten Timber                      | Soft dark wood in small blocks, beetle holes and pale mould; baked, since per pixel knows no decay |
| `WeaveGenerator`, with Gaps, Hairs and Own UVs  | Burlap Sacking                     | Sacking with open gaps and loose fibres, on a sack's own UVs                                 |
| `IronGenerator`                                 | Wrought Iron, Rusty Iron           | Forged iron with hammer marks, to iron that rust has all but taken, with a **metal map**     |
| `CorrugatedGenerator`                           | Corrugated Iron                    | Old zinc sheets gone rusty, for a shed's roof or wall: waves, laps, nails, with a **metal map** |
| `LeatherGenerator`                              | Worn Leather                       | A pebbled grain, folds where the hide bends, tops rubbed pale                                |
| `CharGenerator`                                 | Charred Logs                       | Charcoal cracked into blocks, ash, embers in the cracks, with an **emission map**            |
| `AshGenerator`                                  | Hearth Ash                         | A bed of ash with charcoal and glowing embers, with an **emission map**                      |
| `SootGenerator`                                 | Sooty Stone                        | Stonework blackened by smoke, trails up the wall, glossy creosote                            |
| `PaperGenerator`                                | Aged Paper                         | A yellowed, folded, stained sheet written on, on a mesh's UVs from 0 to 1                    |
| `PotteryGenerator`                              | Glazed Pottery, Terracotta         | Throwing rings, glaze thin on their crests and pooling in the grooves, drips, crazing, iron specks |

- **Hearth ash is also per pixel** (2026-12-15): the blocks of charcoal, their edges and cracks
  stay sharp close up, and the grain keeps getting finer as the camera comes closer, so it never looks like an enlarged
  image. It reads **no texture**, not the shared detail one either (`PixelShaderReadsDetail`), and makes none: a low
  resolution texture of the lumps or the grain would look soft, and a lookup table of random numbers showed its slants.
  Everything is computed in the pixel (`ProceduralMaterialsFastNoise.hlsl`): a hash on floats (the cell, the salt and the
  seed make one number, which two squarings spread; a float cannot tell cells apart past about 640 across, where the
  finest octaves of the grain use a second hash, `DtFast1Fine`, at twice the cost), value noise, round specks from one
  hash a cell, and noise with as many octaves as the eye can tell apart, `DtFastFbmReach`, which leaves out the octaves
  under two pixels. Fields with cells of one size take their values from one lattice of hashes (`DtFastNoise2`). The
  lumps of charcoal are ten sine waves with a whole number of cycles across the tile (`AshWaves`), as smooth as noise
  and cheaper; a sum of waves shows as stripes in a finer field, so the mounds and the mottling stay noise. The layout is
  of the same kind as the baked one, not the same: the blocks are a Voronoi scatter, and the nearest border of a block is
  looked for among the nine points its nearest point was picked from. The normal is the slope of the height from the
  pixel's neighbours (`ddx`, `ddy`), so edges are two pixels soft. It costs about 3.7 ms a screen at any distance, 1.8
  times a plank floor and five times its baked textures ([performance log](performance.md)), so a hearth wants **Per
  Pixel** only where it is seen close.
  What is smaller than a pixel is filtered by hand, as mipmaps would do for a texture, or it shimmers as the camera moves:
  a speck narrower than a pixel is spread over about a pixel and keeps its area, not its contrast, and the pits that tilt
  the normal and the glints that raise the smoothness are kept small, since on the black charcoal they sparkled. The
  outlines of the pieces and the cracks, a pixel or two wide, still crawl a little; only temporal anti-aliasing, a
  setting of the camera and not of this package, would average them.
- **Charred logs are also per pixel** (2026-12-16): the blocks are a stretched Voronoi scatter moved by noise, with hairline
  splits only where a pixel is fine enough to show them. Cracks are filtered lines (`ProceduralMaterialsFastShapes.hlsl`): one
  thinner than a pixel glows dimmer, in the colour of its profile's average, and the slope flattens as a pixel grows, as a
  normal map does in its mipmaps. From 0.7 m to 3 m it shimmers no more than the baked textures do.
- **Sooty stone is also per pixel** (2026-12-16): one scatter of rounded stones, moved by noise so that their outlines wander,
  with the soot, its trails and the creosote glaze from noise stretched up the wall. A stone's shoulder is a square root, as
  the baked one is, softened by a pixel, and the glaze smooths the grain under it, which would sparkle.
- **Flagstones are also per pixel** (2026-12-16): the same scatter at half a metre, some flags split in two, with cracks as
  filtered lines along the zero of a broad noise, moss worked out only near a joint, and a grain that is strongest in its
  finest sizes with flecks of a light and a dark mineral.
- **Granite and cave rock are also per pixel** (2026-12-16): the broad planes are one lower envelope, the smaller breaks the
  folds of a noise, and the cracks open along the edges between the planes, which costs nothing more: a second layer of
  planes was 0.6 ms a screen. Its grains of mineral are round specks, not the baked rock's cells.
- **Plaster, leather, pottery, iron and paper are per pixel too** (2026-12-16). What they share: a scatter of thin strokes (straw,
  scuffs, scratches) is one to a cell and kept inside it, so that one hash draws it; lines a pixel cannot hold (writing, a pot's
  rings) fade to their mean, the rings' relief first, which would make a moire; iron writes its metal from the rust.

- **Woven cloth is per pixel too** (2026-12-16): the checker of warp over and under weft is box filtered over the pixel's
  width along each thread's direction, so that it fades to its mean without a moire, and the thread's slope flattens as the
  threads get small. The normal, not the colour, was most of its shimmer.
- **Logs and bark are per pixel too** (2026-12-16): plates and blocks are a Voronoi scatter moved by noise; a furrow's side
  rises over a pixel at least, so that its edge does not turn dotted. Spruce's round scales are steps, and flatten sooner
  than other relief.
- **Moss, snow and grass are per pixel too** (2026-12-16). Moss is round cushions of dots; snow's fallen litter is one to a
  cell. Grass is strands (`DtFastStrands`): a turned grid of long cells with one blade in each, a few layers at different
  angles and moved by noise, which fills the ground for one hash a layer. Strands do not repeat with the tile.
- **The forest floor and earth are per pixel too** (2026-12-16): needles are strands; leaves, cones, twigs, pebbles, straws
  and roots are one to a cell; gravel is a Voronoi scatter of rounded stones with small pebbles between them. Gravel, water,
  roots, spade cuts and buried stones each have their own branch, so that a plain path pays for none of them. The baked dug
  face's roots fork; these are long wandering ones without forks.
- **Corrugated sheets are per pixel too** (2026-12-26). The waves run along V, so they go down a pitched roof and stand upright
  on a wall, and rust runs towards smaller V. On a flat roof they lie across its longest side. Their slope is worked out from the sine, not from the pixel's neighbours,
  and fades with the pixel's width across the waves, before it is half a wave, so that they make no moire and still show on a
  roof seen along them. The large rust patches, the dents, the missing nails and the sheets' tones do not repeat with the tile, as
  they would show in rows on a roof; the sheets and rows of nails do. The waves are shading only: a roof whose edge is seen
  needs them in its mesh, with **Own UVs**.
- **Every surface type has a per pixel shader** (a rule of 2026-12-15, in the package's
  [AGENTS.md](../../packages/procedural-materials/AGENTS.md)). Two ready types are baked on purpose: _Red Brick Relief_,
  whose height needs a texture, and _Rotten Timber_, since per pixel knows no decay.

- **Sizes:** 2048 x 2048 for ground and rock (10.7 MB each), 1024 x 2048 for bark and timber (5.3 MB) and corrugated sheets (8 MB with their metal map), 1024 x 1024 for the
  rest (2.7 MB, or 4.0 MB with a map of its own). The costs of generating are in the
  [performance log](performance.md).
- **The compression tests set how strong a contrast may be.** Light blocks on dark ones at the scale of a stone, or a gloss
  that comes and goes from block to block, came to about 30 dB at the coarse mips, under the 32 dB that the tests ask
  for, as the encoders cannot keep them. The fix was less contrast in the type, not a looser test.
- **Left out:** fur, as asked, and claw marks and tracks, which are decals on a surface and not surfaces.

### More types

Each of these is a generator and nothing else. Dressed stone blocks, roof tiles and concrete fit the pattern
above. Rock and anything else on rounded shapes that nobody unwraps needs [Baked surfaces](#baked-surfaces)
as well.
Faces, characters, signs and labels are not surfaces of a material: they stay ordinary textures.

## Fitting: UVs without anyone making them

The fitter runs per Procedural Surface, on the CPU, in metres (the renderer's scale applied).

1. **Faces.** Triangles of a mesh that touch and lie in one plane make a face. A cube has six.
2. **Runs.** Faces of one type in one plane that touch, across objects, make a run: a wall built of four boxes round a
   window is one run, so its pattern continues across the seams. (Touching is judged by the faces' bounding rectangles
   in the plane.)
3. **Directions.** Each run gets an "up" from the pattern: level courses for bricks, the longest side for boards. Floors
   and ceilings have no level, and use their longest side, or Direction.
4. **Walls** are upright runs with level courses. Where a wall's end lies up to 0.6 m behind another wall that stands
   out from it and faces the rest of it, the visible wall ends there: boxes run into each other at inner corners. A
   wall's right end that meets another's left end is a corner, inner or outer by which side the other comes out.
5. **Fit** each wall along its visible length, and every other run along both axes (below).
6. **Write** UV0 and the tangents.

### A wall that starts and ends with a brick

Say a run is `L` long, the step (half a brick) is `h` and the joint is `g`. A wall with a free end or an outer corner at
both ends has one joint less than it has bricks; one between two inner corners has one joint more:

```
L = N x h + (a + b) x g / 2        a, b: -1 at a free end or outer corner, +1 at an inner corner
```

These are the bricklayer's own three cases (brick only, brick plus one joint, brick plus two joints). The fitter takes the
nearest whole `N` and stretches the pattern to make it exact, with the texture placed so that the wall's edge falls at the
brick's edge, not in the middle of the joint.

_Example:_ a 4.00 m wall with two outer corners. (4.00 + 0.01) / 0.1125 = 35.6, so N = 36, which is 4.04 m of bricks: each
is drawn 1 % shorter. Nobody sees that.

- **The stretch is at most half a step over the length**, 56 mm, so with a limit of 4 % every wall longer than 1.4 m fits by
  stretching alone.
- **Shorter walls** may not fit. They keep true size and get a cut brick of the same size at both ends, as a bricklayer or a
  tiler does it, never one sliver.
- **Upwards:** courses start at the foot of the lowest wall of that type below the component and are shared by all of it,
  so they meet at every corner. They are stretched to end with a whole course at the top where all those walls reach the
  same height and the limit allows it, else the top course is cut.

### Corners

In running bond the brick that ends a course on one wall shows its short side on the next. So where wall A's even courses
end with a whole brick, wall B's even courses start with a half, and the other way round:

```
phase(B) = (phase(A) + N(A) + 1) mod 2     phase: 0 = the even courses start with a whole brick, 1 = with a half
```

The fitter walks from wall to wall round the building. Round a closed building with `k` corners this only comes out right
when the sum of all `N` plus `k` is even. When it is odd, it gives one wall one step more or less: the one where that
stretches least. A plain rectangular house always comes out right, as opposite walls are equal.

The two visible sides of a corner brick come from different places in the texture, so they differ a little in colour.
Accepted: a texture per corner is what it would cost.

### Boards

- **One piece:** a face narrower than a board shows the middle of one, and one up to 1.5 boards wide shows one, widened:
  a post is not two slivers with a joint between them.
- **Across:** a whole number of boards, stretched within 5 %, else the first and last are cut equally. _Example:_ a 5 m wide room
  takes 36 boards, each 0.8 % narrower.
- **Along:** nothing is fitted. Boards start at the wall and the last is cut, as in a real floor.
- **Doors, crates, table tops** use End Joints: None, so that no board ends in the middle of them.

### Openings

Windows and doors do not move the pattern: their edges cut bricks wherever they stand. Two aids:

- Built: the component's gizmo draws each wall's courses and steps, with a red dot where an edge inside a wall cuts
  through a brick, and the Inspector lists them by how much ("Front Left: 40 mm"), so a designer can move the window to
  a joint, as an architect would. Edges within 0.3 m of a wall's end are not listed.
- Later: cutting the mesh at the openings' edges and fitting each piece between them separately.

### Repetition

The texture repeats every 1.8 m. Two things hide it without a shader of our own:

- Each run starts at a random whole brick of the texture that has the right phase, so walls are not copies of each
  other. This is free.
- On PC, the template uses URP Lit's detail map (`_DETAIL_MULX2`) with a soft, neutral noise at a much lower frequency, so
  large walls are unevenly light and dark. It is one generated texture shared by all types. It costs three
  more fetches (URP also reads the detail mask and the detail normal) and is off on Quest.

### Meshes

- **The renderer gets a copy of its mesh with new UV0 and tangents.** Positions, normals, UV1 and the vertex order stay as
  they were, and so does the mesh's name.
- **Equal copies are one mesh** (`FittedMeshes`, 2026-12-05). The fit depends on where a renderer stands among the others
  of its Procedural Surface, so walls get meshes of their own. But a surface's random offsets are numbered within it, so
  copies of an object, each with a surface of its own, come out the same and share one mesh, also in a built scene. Two
  fits are one when the source mesh and what is in it are the same and their UVs, tangents and places in the solid agree
  within 0.0002 tiles, 0.001 and 0.4 mm, which allows for rounding at different places. Each copy is still fitted: only
  the meshes are shared. A mesh is destroyed with its last user. Shared copies look the same, down to each knot. Copies
  turned differently may or may not come out alike, since some directions are chosen by the world's axes.
- **Sharing is not instancing:** URP's SRP Batcher still draws each renderer. It is what instancing would need first.
- **Not `additionalVertexStreams`.** It would avoid the copy, but Baked GI uses that slot for its UV1.
- **Vertices are not split.** A GI package's bake no longer fits an object whose vertex count changed. Faces of hard-edged
  models already have their own vertices. Where two faces share vertices (a rounded model), the face cannot be
  fitted: the Inspector says so, and the object needs [Baked surfaces](#baked-surfaces).
- **Not Batching Static.** Static batching merges meshes before any scene processing runs, in Play mode and in builds,
  whatever the callback's order (tried both ways). Fitting the merged mesh drew the house four times too large, so a
  batched renderer is left alone with a warning, and the Inspector offers to turn Batching Static off. The SRP Batcher
  draws the objects cheaply anyway.
- **When:**
    - _Editing:_ live, on the open scene. While the scene or a prefab is saved, and while Play mode starts or stops, the
      originals are put back. What the component changed is kept in memory and found by a short key that it stores, so
      that a duplicate of the object can put the originals back, and a prefab made from a surfaced object is repaired
      when it is imported in the same session. The list itself is not stored: Unity keeps a prefab instance's overrides
      for the entries of a list after it is emptied, and after a script reload saved them into the scene. A saved scene
      with an instance of a surfaced prefab has no overrides for it.
    - _Editor:_ repeated fits reuse CPU results across saves and Play transitions. The key covers the ordered
      vertices, original UVs and tangents, submesh triangles and groups, transforms in metres, run axis and
      pattern parameters. The cache holds up to 64 results with a combined 32 MiB vertex budget. Mesh and
      material lifetimes are independent of these arrays. Building a player always fits from source.
    - _Player and Play mode:_ a scene's own objects are fitted as Unity processes the scene for the build or for Play
      mode (`OnProcessScene`), and the fitted meshes become the built scene's: no readable meshes and no fitting at load.
      At load the component only makes the materials. Changing such a surface's type at runtime keeps the fit it was built
      with.
    - _At runtime:_ objects created by code or spawned from prefabs are fitted as they are enabled, and their meshes must
      be readable, unless the prefab brings a [stored fit](#a-fit-stored-in-a-prefab).

### A fit stored in a prefab

A Procedural Surface's **Fit In Prefab** (off by default; 2026-12-05) stores the fitted meshes for objects spawned while the
game runs: no readable meshes, no fitting, and all copies share the meshes. The prefab keeps its own meshes, so editing is
as without it; the component notes for each renderer what its fit was made from and which mesh came out.

- **Where:** the meshes are inside an asset beside the prefab, _`<name>` Fit.asset_ (`SurfaceFitAsset`), to be committed
  with it. The prefab gets the label `ProceduralSurfaceFit`, by which it is found again.
- **When it is made** (`PrefabBake`): as the prefab is imported, and for all labelled prefabs before Play mode and before a
  build, since models and surface types change without the prefab. Nothing is written when nothing has changed; meshes are
  written over, so that references to them hold. Another machine's rounding may write them anew **(unverified)**.
- **When it is used:** in Play mode and players, if for every covered renderer the source mesh (and its vertex count), the
  surface types and their patterns, the direction and the renderer's place beside the surface, scale included, are as
  stored. These can be checked without reading a mesh. All renderers or none, since their fits depend on each other. A
  copy may be moved anywhere. With level courses it may be turned only round the vertical; boards allow any turn. A copy
  turned that way shows the prefab's fit, which a fit made on the spot might have chosen otherwise.
- **Otherwise** the object is fitted on the spot, as without it, and warns if a mesh is not readable. So a copy spawned
  at another size needs Read/Write.
- **Scene objects** do not use it in a build: their own fit takes its place, and the stored meshes stay out unless a
  prefab is in the build too. The source meshes are still in the build, beside the fitted ones.

## Generating and caching

### Textures of a set

| Map                                                                      | Content                                | PC  | Quest, mobile web |
| ------------------------------------------------------------------------ | -------------------------------------- | --- | ----------------- |
| `_BaseMap`                                                               | colour, sRGB; smoothness in alpha      | BC7 | ASTC 4x4          |
| `_BumpMap`                                                               | normal                                 | BC5 | ASTC 4x4          |
| `_OcclusionMap`, only at the highest quality                             | occlusion                              | BC7 | not used          |
| `_ParallaxMap`, only where the type asks for a [height map](#height-map) | height, a quarter of the size each way | BC7 | ASTC 4x4          |
| `_MetallicGlossMap` or `_EmissionMap`, only for a generator with a [map of its own](#what-a-generator-provides) | metal in red, or the colour it glows (sRGB) | BC7 | ASTC 4x4 |

Two fetches per pixel, as an ordinary normal-mapped material, three with a map of its own. Smoothness in the colour's alpha is a stock URP Lit option
(`_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A`). Without an occlusion map, a third of the occlusion is multiplied into the colour,
which keeps the joints dark. A normal map is stored differently per platform; the pass that writes it tests the same shader
defines as URP's `UnpackNormalScale`, which reads it.

### Steps

1. Height and ids, into a half-float target.
2. Colour with smoothness, and normal with occlusion, into two targets in one pass, or three where the generator has a
   [map of its own](#what-a-generator-provides).
3. Mipmaps, made by our own passes (`TextureMips`): colour is averaged as light; where the normals under a texel disagree,
   the mean normal comes out short, and the smoothness goes down by as much (Toksvig), or distant bumps would glitter.
   A map of its own gets Unity's own (`GenerateMips`).
4. Compression of every mip, and copying into the final `Texture2D`. A map of its own is compressed as the colour is.
5. The targets are released.

All are fragment passes, not compute, as in Dynamic Sky, so they run on every platform.

**Spread over frames:** with `ProceduralTextureCache.TexelsPerFrame` set, steps 1 and 2 are drawn a strip of rows at a time,
the height all before the surface, and mipmaps with compression take one frame more: 33 frames for a 2048 x 2048 set at
262,144 texels a frame (seen in Play mode). The budget is in texels, not milliseconds, since the GPU's time cannot be
read back without waiting for it. It is 0, everything at once, unless a game sets it; outside Play mode, spread work is
finished at once.

**Until a set is ready**, its material shows a 1 x 1 texture of the type's mean colour, worked out from its settings
(`SurfaceGenerator.MeanColour`), and the template's flat normal map. So bounced light in a GI package, which reads a base
map's mean, is about right and does not jump.

### Cache

- **Key:** the generator's class and `Version`, its serialized fields (the seed among them), the size and, once there is
  compression, the format. Two types with
  the same settings share a set. Materials are keyed by set and template.
- **Lifetime:** in memory, counted by the Procedural Surfaces using it. An unused set stays until the cache is over its memory
  budget, and then the longest unused goes first, so that reloading a scene generates nothing.
- **Not on disk.** Generating is meant to be fast enough. If Quest's load times say otherwise, the compressed blocks can be written to
  `Application.persistentDataPath` under the same key: a cache that may be deleted, not content. Built only if measured to be needed.
- **Statics:** the cache is static and is kept when Play mode starts and stops: it owns GPU objects, which resetting the
  fields would leak. It clears itself before a script reload.
- **A lost GPU device** loses textures that only the GPU has written. The cache must notice and generate again.
  **(unverified)**: how Unity reports it for a `Texture2D`.

### Compression

Unity compresses textures when it imports them, not ones made while the game runs, and Unity's `Texture2D.Compress`
works on the CPU with older formats. So the compressor (`TextureCompressor`) is our own: it draws each 4 x 4 block as
one pixel of a 128-bit integer target and copies that into a compressed texture with `CopyTexture`.

**Built for Direct3D 11 and 12** (tested on 12)**, for Vulkan devices that sample ASTC** (tested on a Quest 3) **and for
WebGPU** ([through the CPU](#through-the-cpu)). Mipmaps
stop at the last that is a whole block across. Elsewhere textures stay RGBA8, and the log says so once.
`ProceduralTextureCache.Compression` switches it off.

- **BC** (Direct3D): colour with smoothness is BC7, using one of its modes (6: one line through the block's colours and
  alpha, found by principal axis and one least-squares refit); normals are BC5.
- **ASTC 4x4** (Vulkan), our own encoder, one partition and a weight for every texel:
    - Colour with smoothness: RGBA endpoints (mode 12) of 192 levels, eight steps between them, found as for BC7 with two
      refits. The levels are coded as trits, which the shader looks up in two small tables made in C#.
    - Normals, where the platform stores them in alpha and green (`UNITY_ASTC_NORMALMAP_ENCODING`): luminance and alpha
      endpoints of 256 levels with two weight planes, so that each channel has its own, of four steps. Where a platform
      stores normals otherwise, they are encoded as colour, which keeps any layout (not tried on a device).
    - The tests decode its blocks with Unity's own ASTC decoder on the PC; that they can be copied into a texture is only
      seen on a device.

Measured 2026-12-03 on the dev laptop (AMD Radeon integrated), Editor, Direct3D 12:

|                                                                               | uncompressed   | compressed     |
| ----------------------------------------------------------------------------- | -------------- | -------------- |
| Memory, bricks / a wood                                                       | 42.7 / 21.3 MB | 10.7 / 5.3 MB  |
| Generating, bricks / a wood, CPU time to a GPU fence, best of 5               | 96 / 32 ms     | 90 / 40 ms     |
| A screen of baked bricks, as measured under [Per pixel](#per-pixel), two runs | 2.2 to 2.3 ms  | 1.4 to 1.5 ms  |
| Quality against uncompressed, mip 0: bricks colour / normal                   |                | 50.5 / 43.6 dB |
| the same for wood                                                             |                | 48.5 / 50.0 dB |

The lowest mip measured was the bricks' colour at 64 x 64, 32.8 dB: there a block holds both brick and mortar, which one
line cannot follow. The test asks for more than 32 dB. BC7's two-subset modes would raise it.

Per platform:

|                | Format                                      | Copy into the texture                              |
| -------------- | ------------------------------------------- | -------------------------------------------------- |
| Windows        | BC7, BC5                                    | `CopyTexture`: built, works on Direct3D 12         |
| Quest (Vulkan) | ASTC 4x4                                    | `CopyTexture`: built, works on a Quest 3           |
| Web (WebGPU)   | BC7 and BC5 on desktops, ASTC 4x4 on phones | [through the CPU](#through-the-cpu)                |
| Anything else  | RGBA8                                       | none; at present full size, with a note in the log |

- `Texture2D.Compress` is no way out: it takes about 100 ms of the main thread for one 2048 x 2048 texture without mipmaps.

#### Through the CPU

WebGPU does not copy between an integer target and a compressed texture. So there the blocks are drawn again as bytes into
an RGBA8 target four times as wide (`AsyncGPUReadback` refuses `RGBA32_UInt`), read back, and uploaded with
`SetPixelData`. A set is shown uncompressed until its maps have arrived, one after the other, and is then swapped;
`ProceduralTextureCache.Ready` waits for that too, and `Unfinished` and `Undrawn` count it down for a loading screen. WebGPU has no synchronous readback, which is why generating does not wait.

Tried 2026-12-04 in a desktop browser, in a web build with the generic texture compression setting: every set of the
Gallery was swapped to BC7 and BC5 (the height map to BC7), a map 1 to 4 frames after the one before it. **Not tried:** a
build with the ASTC setting, and a phone browser.

The format is what the browser's device samples: BC on desktops, ASTC on phones, BC where it samples both.

A normal map must also match how the build's shaders unpack normals, which the build's texture compression setting
decides. Only the plain encoding (neither `UNITY_ASTC_NORMALMAP_ENCODING` nor `UNITY_NO_DXT5nm`) reads x and y where BC5
keeps them. The compressor asks the GPU once, with a pass compiled like every other shader of the build, on Direct3D too.
With another encoding a normal map is ASTC where the device samples it, and else BC7, which holds all four channels, at a
lower quality than BC5 (not measured).

Quality of ASTC against uncompressed, PSNR in dB, 2026-12-03. On the PC, from the tests: full size, decoded by Unity, with
BC7 and BC5 on the same textures beside it. On a Quest 3: half size, sampled on the headset, by a check that is not kept.

|                          | PC, colour: ASTC / BC7 | PC, normal: ASTC / BC5 | Quest, colour: mip 0 / lowest of mips 0 to 5 | Quest, normal: the same |
| ------------------------ | ---------------------- | ---------------------- | -------------------------------------------- | ----------------------- |
| Red brick                | 49.0 / 50.6            | 39.0 / 43.5            | 45.7 / 33.3                                  | 37.5 / 35.3             |
| Wood (Quest: pine floor) | 47.4 / 50.0            | 45.8 / 50.3            | 47.3 / 44.2                                  | 48.0 / 47.2             |
| Ceramic tiles            | 50.1 / 51.2            | 48.9 / 53.9            |                                              |                         |

The PC columns are mip 0. The brick's normals fare worst: four steps a channel across an edge between brick and mortar.
Five steps (a weight of a quint) would fit the block with the same endpoints, if it ever shows.

### Height map

A surface type's **Height Map** (off by default) bakes the generator's height as a third texture, which URP Lit's parallax
shifts the others by, according to the angle the surface is seen from: joints look sunk behind the bricks. The mesh is
not changed, so silhouettes and corners stay flat, and the surface casts no shadows on itself.

- **Off** per type (the field), or everywhere by `ProceduralTextureCache.HeightMaps`, for a low quality setting. Without it
  nothing is generated, stored or read.
- **Generators** opt in with `HeightRange`, the heights that the map's black and white stand for. Bricks do. Wood's
  and tiles' heights have not been given a range.
- **The bricks' faces lie on the mesh** (2026-12-04): URP's parallax leaves mid grey where it is, so the bricks' range
  has their nominal face in its middle, and only the mortar looks sunk, as in a wall whose surface is the brick. A first
  version put the middle between face and mortar, and the faces seemed to stand out and slid with the view. The upper
  half of the range holds only the bricks that stand out through wear.
- **Softened, a quarter of the size** (`Height.shader`: a tent two of its texels wide on each side). URP's parallax
  takes a single step, and with a full size map each brick's edge showed a second time, shifted into the face. Softened,
  that does not show at a **Height Scale** of 1; at 3 faint smears show along the edges seen at a low angle.
- **The effect is modest** at true depth: a joint is 6 mm deep. Height Scale exaggerates it. Deeper relief would take a
  shader of our own that marches through the height map (parallax occlusion mapping).
- **Per pixel surfaces have none**: the type must be baked (Per Pixel off, or a Template).
- **Templates.** The package's own is a second one, _Surface Template Height_, with URP's `_PARALLAXMAP` on, so that a
  build has the shader variant. A game's template must have it too (any texture in its Height Map); otherwise its
  surfaces get no height map, and the log says so. The keyword is never switched on from code. The GI packages' copies of
  Lit have parallax as Lit does **(unverified:** not run with a height map).
- **Ready type:** _Red Brick Relief_, _Red Brick_ baked with a height map. The _Gallery_ shows it in the brick bay,
  beside _Red Brick_, as the sample's own _Gallery Brick Relief_, which is per pixel, and so flat, until textures are cached.

**Measured** 2026-12-03, dev laptop (AMD Radeon integrated), Editor, Direct3D 12, the "PC" pipeline, 1920 x 1080, 4 and
24 coplanar quads, with and without interleaved in random order, median of 14 rounds, two runs. The absolute times
differed between the runs, and from the table under [Per pixel](#per-pixel):

| Baked red bricks, compressed                        | without    | with a height map |
| --------------------------------------------------- | ---------- | ----------------- |
| One screen full, ms                                 | 1.02, 1.47 | 1.33, 1.60        |
| Generating, ms, best of 5, CPU time until read back | 115, 114   | 148, 159          |
| Textures, MB                                        | 10.7       | 11.0              |

Not measured or seen on a Quest.

### Atlas

An atlas would put many types in one texture, to have fewer materials. For the repeating textures it is the wrong trade:

- The hardware repeats a whole texture, not a region of one. Inside an atlas, repeating takes a `frac` in the shader, gradients
  handed to every fetch, and padding for the mipmaps. That means our own copy of each Lit shader, and a slower read.
- It would save little: URP's SRP Batcher already draws different materials of one shader cheaply.

A **texture array** (equal-sized layers, each repeating by itself) has none of the filtering problems, and is the way to go if one
mesh must mix types without a draw call for each, such as terrain. It needs a shader that reads arrays, and all types in one
size and format. Not in the first version; the cache's key and the fitter's UVs would not change.

**Baked surfaces do not repeat, and do go in an atlas.**

### Baked surfaces

For rounded or irregular shapes there is no face to lay a pattern on. Wood and rock are solids, though, so the generator can be
asked for the material at a point in space: the mesh is drawn into its own unfolded UVs (UV1, the non-overlapping set
Unity makes on import with Generate Lightmap UVs), and every texel gets the material where it lies on the object. No seams in the
pattern, and the grain runs through the object: a carved bowl, a log with its rings, a boulder.

- One bake per mesh and type, shared by all copies of the object, several in each 2048 x 2048 atlas page, which is one material.
- It costs memory by area: 1 m2 at 512 texels per metre is 0.35 MB per map, compressed. For props, not for buildings.
- A generator opts in with a second shader pass that takes a 3D position. Wood's trunk is one already; bricks have none.

This comes last. It does not change the parts above: it is a second way to produce UVs and a texture set.

## Look

2026-12-03: compared by eye with photographs on Wikimedia Commons (a public domain stretcher bond wall, _A Red Brick
Wall.JPG_, and end grain close ups).

- **Bricks:** the wall in the photograph has no two classes of brick: every brick has its own shade, and the dark ones
  differ by degrees. So each brick now varies in brightness and a little in hue, burnt ones are burnt by 35 to 100 %,
  and per pixel adds weather: patches some tens of centimetres across that darken bricks and mortar, scaled by **Wear**.
  It costs one more fetch, which did not show in the timings (1.4 to 1.6 ms a screen, as before within their noise).
- **Wood:** end grain and one solid through a thin object (above). Making the wood solid cost nothing that showed: a
  screen of it took 2.07 ms against 2.03 before at 2 m, and 2.47 against 2.53 at 8 m, the two interleaved. A Windows build
  showed a beam as the Editor does. A first version had strong closed ovals along most boards, since the cut wandered in and out
  of the trunk. Compared with a photograph of flat sawn pine (Wikimedia Commons, _Pine plank fence 2019 G1_): many thin
  lines, open arches pointing one way, rings round knots, moderate contrast. The cut now tapers steadily, many boards
  are straight grained, late wood is narrower and fainter, and plank ends show end grain.
- **Ready types:** _Red Brick_, _Old Brick_, _Yellow Brick_, _Dark Brick_, _White Painted Brick_; _Pine Floor_, _Pine
  Beam_, _Oak Floor_, _Dark Varnished Wood_, _White Painted Boards_, _Weathered Boards_. The _Gallery_ scene of the
  sample shows them side by side.
- **Not done:** weather on baked textures and on wood, end grain baked, and anyone's judgement but the author's: this
  milestone is done when the look is agreed.

## Current state

Milestones 1 and 2, and the parts of 3 that need no headset, 2026-12-03, Unity 6000.7.0b11, Direct3D 12.

- The library, 2026-12-15: [twenty-four ready types](#the-library-for-woods-cellars-and-cabins) for woods, cellars and
  cabins, and [metal and emission maps](#what-a-generator-provides). Each has the generator tests, and was looked at in
  the Gallery's two new bays on the desktop. Measured on the laptop only, in the [performance log](performance.md):
  nothing on a Quest or the web. Their per pixel shaders came on 2026-12-16.

- Milestone 3: our own mipmaps and generating spread over frames. They add about 10 ms to generating the bricks
  (101 ms compressed, 112 ms not, CPU time to a GPU fence). [ASTC compression](#compression) on a Quest 3.
- Quest 3, 2026-12-03: both sample scenes run in the demo at the headset's 72 Hz, 5.4 ms of GPU time in the house
  (per pixel) and 3.7 ms in the gallery (half per pixel, half baked, floor baked; 6.2 ms when it was all per pixel and
  smaller), `scripts/quest-smoke.ps1`. Costs and load times are [measured](#on-a-quest-3).
  The first run found that **every baked mip after the first level was black on Vulkan**: the averaging pass asked its
  source for its size (`GetDimensions`) and then wrote black; the script now says the size. Direct3D never showed it, so
  run the tests with `-force-vulkan` as well after touching a generating shader.

- Milestone 2: runs across objects, shared courses, interlocking corners (inner and outer), hidden ends trimmed, the
  gizmo and the list of missed openings, fitting as scenes are built. A Windows build of the former brick house
  sample matched the Editor and fitted a mesh without Read/Write.
- Not verified: houses with walls that are not upright or square to each other, and non-box models with openings.

- Built: `SurfaceType` with the Generator dropdown, `BrickGenerator` and `WoodGenerator` with their shaders,
  `SurfaceFitter`, `ProceduralTextureCache` with its budget, the `ProceduralSurface` component, a URP Lit
  template material and three initial types (_Red Brick_, _Pine Floor_, _Pine Beam_).
- Baked textures have Unity's own mipmaps, are generated all at once when first asked for, and are
  [compressed](#compression) on Direct3D, Vulkan with ASTC and WebGPU: at full size 10.7 MB for the bricks and 5.3 MB for a wood.
  Elsewhere they are RGBA8, four times that.
- Bricks and wood [per pixel](#per-pixel).
- A surface type's **Resolution** halves or doubles its baked textures against the generator's size, before the
  platform's `ProceduralTextureCache.Quality`: Double on a headset is the desktop's Full. It is the type's, not a surface's,
  so a type still has one texture set.
- A [height map](#height-map) for baked bricks, 2026-12-03.
- Copies of an object [share their fitted mesh](#meshes), 2026-12-05: seen in tests, and in Play mode with a mesh
  without Read/Write. Not tried in a player build, and the saving in memory is not measured.
- A [fit stored in a prefab](#a-fit-stored-in-a-prefab), 2026-12-05: tried in a Windows development build, where two
  spawned copies of a mesh without Read/Write, one turned 30 degrees round the vertical, showed the stored mesh and the
  per pixel material, read from the player's log. Not looked at on screen, and not tried with baked textures there, a
  surface over several renderers, or a prefab variant or nested prefab.
- Tests (EditMode, 217 on 2026-12-15): the fitter, every generator's seams and seeds, the colours, compression, the per pixel shader, the cache, and that saving, duplicating and making a
  prefab keep the original meshes and materials.
- Seen in the Editor's sample scene, in Edit mode and after starting and stopping Play mode, which left the scene
  unchanged.
- The _Gallery_ scene shows one wall of each ready type and its floor, per pixel, in a bay each round the viewer (stone behind, brick,
  wood, tiles). Its `SurfaceGallery` component uses world-space UI Toolkit panels for the signs and a screen-space UI
  Toolkit **Cache textures** toggle. Baking is spread over frames (131,072 texels a frame), and each wall changes over
  when its textures are ready ([caching at runtime](#caching-at-runtime)).
  The sample camera enables post-processing so the demo's Mobile renderer can finish the frame on-tile.
- Not verified: phone browsers, and the samples walked through by a person, on the desktop or in the headset.
- Not built: cutting at openings, compression for Android without Vulkan,
  weather and end grain for baked textures, baked surfaces.

## Per pixel

A baked texture is soft up close: 1,138 texels per metre are stretched once the eye is closer than about 0.8 m at
1080p, and the baked grain stops at about 3 mm, so a larger texture alone would not help. A pattern of separate pieces
can instead be worked out in every pixel, much as a vector drawing is:

- **The layout is computed:** which brick a point is in, its distance to the brick's edge, the brick's colour and tilt.
  Joints, edges and bevels are sharp at any distance.
- **The grain is read** from one small detail texture that all types share: 1024 x 1024 over 0.4 m (2,560 texels per
  metre), 1.4 MB compressed to BC7 (5.6 MB where it is not), holding the slope of a rough surface and two noises. Each brick reads its own place of it.
- **Far away the shapes fade by hand,** which mipmaps would otherwise do: a pixel wider than a joint shows the share of
  itself that bricks cover, and one wider than a brick the bricks' mean colour.
- **Nothing repeats:** every place on a wall has a brick of its own, where a baked texture comes round every 1.8 m.
- **UVs are the baked ones,** in tiles, so the fitter does not know the difference.

A generator offers it with `PixelShaderResource`; the surface type's **Per Pixel** switches it (on by default). It is
used only where the Procedural Surface has no **Template**: a template, such as one of a GI package's Lit, gets baked
textures. With Baked GI installed they have siblings that read its light
([With the other packages](#with-the-other-packages)). Every generator of the package has one, and every new surface
type gets one.

### Caching at runtime

`ProceduralTextureCache.CacheTextures` (2026-12-05, off by default) swaps per pixel materials for baked ones while the game
runs. A Procedural Surface notices the switch in its Update and takes both materials: it shows the per pixel one until the
baked textures are generated, then swaps and gives it back. So no placeholder colour shows. Switched off, it takes per
pixel materials again, and the sets made for caching are destroyed as their last holder lets go, half made ones too, so
switching on again generates them again. A set that something also took with `Acquire` is kept by the budget's rules,
and materials taken that way are left as they are. Switching fits the surface's meshes again, except in a scene fitted as it was loaded or built.

The Unity Profiler marks CPU surface refreshes as `Procedural Surface.Refresh` and separates
the texture-generation draws into `Procedural Materials Generate`, `Procedural Materials Detail`,
`Procedural Materials Height`, `Procedural Materials Mips` and `Procedural Materials Compress`. The cost of
shading the resulting materials is part of the renderer's opaque passes.

2026-12-06, Playground on Quest 3, Vulkan, Mobile, 72 Hz, 1680 × 1760 per eye and 4× MSAA.
Two six-second windows per case and view, forward then reverse order, with time for the cache
and view to settle. Ranges are the two Unity XR app GPU medians. Both runs use Full sky and
dynamic reflections.

| View                  |     Procedural | Cached textures |
| --------------------- | -------------: | --------------: |
| Spawn                 | 14.45–15.30 ms |   9.85–10.07 ms |
| Looking up from spawn | 12.04–12.13 ms |  10.01–10.14 ms |

The 95th-percentile frame interval was 27.78 ms with procedural shading and 13.89 ms with
cached textures in both views. The texture cache reported 25.3 MiB while baked surfaces
were shown and 1.3 MiB with procedural shading. Cache generation was outside the timed windows.
Playground now defaults to caching on Mobile quality. Cached surfaces use the package's
baked URP Lit templates.
Surfaces with Baked GI get templates that still read it (Per pixel with Baked GI, below).

**Wood** computes the board a point is in, its place in the trunk, the rings, knots and gaps. The trunk is the baked
one's, with differences: the fibres, pores and the grain's small wanderings come from the detail texture drawn out along
the board, its slower wanderings from noise along a line, and there are three places per piece where a knot may be, of
which a pixel works out only the nearest third. Rings narrower than a pixel fade to their mean.

Which way a face cuts the boards (an end, or a face the boards are laid on, with rounded edges) comes from its normal in
the wood, the cross product of the screen derivatives of the point's place. Comparing how large a pixel is along each
axis instead depends on the view: until 2026-12-05, a floor seen at a shallow angle across its boards passed for an end
in a dark triangle that followed the camera.

**The shaders** (`Procedural Materials/Bricks Lit` and `Wood Lit`) are URP's own forward, shadow and depth passes with the surface function
replaced (`ProceduralMaterialsBricks.hlsl`, `ProceduralMaterialsWood.hlsl`), not copies of Lit. Two things tie them to URP's
version: the keyword list is copied from Lit (`ProceduralMaterialsLitKeywords.hlsl`), and their material values enter URP's material buffer by taking the place of
`UNITY_TEXTURE_STREAMING_DEBUG_VARS`, which keeps it in the SRP Batcher **(unverified:** the batcher was not inspected).

**Not done:** the GI packages' lighting (their scenes bake), the bevels and grain in the depth-normals pass, dirt in
patches, and a measurement on the web.

**Measured** 2026-12-03, dev laptop (AMD Radeon integrated), Editor, Direct3D 12, 1920 x 1080 without MSAA, the "PC"
pipeline: 4 and 24 wall-filling quads on top of each other, the difference divided by 20. The time is the CPU's for
`Camera.Render` to a GPU fence; cases in random order, median of 11 rounds, three runs (two for the compressed case):

| One screen full of                         | ms           | over URP Lit without textures |
| ------------------------------------------ | ------------ | ----------------------------- |
| URP Unlit                                  | 0.30 to 0.32 |                               |
| URP Lit, no textures                       | 0.72 to 0.78 | 0                             |
| Baked bricks uncompressed (RGBA8, aniso 8) | 2.2 to 2.5   | 1.5                           |
| Baked bricks compressed (BC7 and BC5)      | 1.4 to 1.5   | 0.7                           |
| Bricks per pixel                           | 1.6 to 1.8   | 0.9                           |

So per pixel costs a little more than compressed baked textures (0.2 ms a screen), and less than uncompressed ones. A
first measurement of this page timed the whole render of the sample scene (about 11 and 12.5 ms), which says nothing
about the wall. Earlier, in a bare shader without lighting, over a flat colour, a hybrid like this took 0.5 ms and the
uncompressed baked fetches 1.0 ms, and the baking generator itself run in every pixel 41 to 45 ms.

**Wood**, measured the same way (compressed baked textures are half the bricks' size), three runs, then two after the
knots were made cheaper:

| One screen full of    | ms                               | over URP Lit without textures |
| --------------------- | -------------------------------- | ----------------------------- |
| Baked wood compressed | 1.1 to 1.2                       | 0.4                           |
| Wood per pixel        | 2.0 to 2.25 (2.3 to 2.45 before) | 1.3 to 1.5                    |

Wood costs about twice what its baked textures do, a screen: it is computing the rings, knots and wanderings, where
bricks compute a rectangle.

### Optimization pass

2026-12-03, the same method, old and new shaders as cases of the same runs, a wall 2.1 m and 10.3 m wide filling the
screen. In ms a screen:

| Change                                                                                                                              | Bricks              | Wood                         | Kept                                                                                 |
| ----------------------------------------------------------------------------------------------------------------------------------- | ------------------- | ---------------------------- | ------------------------------------------------------------------------------------ |
| Fewer and cheaper hashes (a value spread into three; a one-value hash for noise along a line), the far-away coverage only where far | none (within 0.1)   | 2.05 to 1.81 close, none far | yes                                                                                  |
| The detail texture compressed to BC7                                                                                                | 0.2 close, none far | 0.1 to 0.2                   | yes: also a quarter of the memory; pixels differ by 1.4 / 255 on bricks, 0.2 on wood |
| Specular highlights and environment reflections off                                                                                 | 0.3 to 0.4          | 0.25 to 0.35                 | **no**: it changes the look (3.5 / 255 head on, more at a low angle)                 |
| Anisotropy 2 instead of 8 on the detail                                                                                             | nothing, head on    | nothing, head on             | no: head on says nothing about it                                                    |

The hashes changed which tone each board has. Not tried: half precision, which a PC does not show, and anything on
Quest.

### On a Quest 3

2026-12-03, `scripts/quest-surface-bench.ps1`: the demo's development build, Vulkan, the "Mobile" quality level, textures
at half size. A wall fills both eyes' views, 1.2 m or 4 m away; the headset's own GPU time,
median of 18 samples over three rounds, all at GPU level 3 (492 MHz). A frame at 72 Hz is 13.9 ms.

| One view full of, ms of GPU time over URP Lit without textures (3.1 to 3.2 ms) | 1.2 m     | 4 m       |
| ------------------------------------------------------------------------------ | --------- | --------- |
| Red Brick, per pixel                                                           | 3.2       | 3.6       |
| Red Brick, baked ASTC (uncompressed)                                           | 0.8 (0.8) | 0.8 (1.2) |
| Oak Floor, per pixel                                                           | 6.1       | 6.3       |
| Oak Floor, baked ASTC (uncompressed)                                           | 0.7 (0.5) | 1.2 (1.6) |
| White Wall Tiles, per pixel                                                    | 2.1       | 2.5       |
| White Wall Tiles, baked ASTC (uncompressed)                                    | 0.5 (0.5) | 0.7 (0.5) |

The uncompressed figures are from an earlier run the same day, not interleaved with the compressed one. Compressed,
the bricks and the wood at 4 m cost 0.4 ms less; the other differences are 0.2 ms or less, both ways.

So on the headset per pixel costs far more than baked, unlike on the laptop: a view full of per pixel wood takes 9.2 ms
of the 13.9. Baking compressed takes 38 ms for the bricks, 19 ms for the wood and 33 ms for the tiles, when first asked
for (all at once; CPU time to a GPU fence), and 2.7, 1.3 and 2.7 MB. An earlier run read 250 to 330 ms uncompressed,
before the bench waited for the gallery's own baking to end: do not use those.

**How much it holds.** 2026-12-03, `scripts/quest-surface-memory.ps1`: the Procedural materials scene, then one more red
brick of its own seed every 3 s, baked at 2048 x 2048 (resolution "Double" on a headset), each on a small wall in view
so that none is freed. The headset reports 7756 MB of memory.

Compressed to ASTC, 60 sets, where the run was set to stop:

| Sets of 2048 x 2048 | Textures, MB | The app, MB (total PSS) | Available on the device, MB |
| ------------------- | ------------ | ----------------------- | --------------------------- |
| 0                   |              | 547                     | 3268                        |
| 1                   | 12           | 608                     | 3208                        |
| 10                  | 108          | 749                     | 3039                        |
| 20                  | 215          | 858                     | 2861                        |
| 30                  | 321          | 968                     | 2779                        |
| 40                  | 428          | 1077                    | 2631                        |
| 50                  | 535          | 1187                    | 2398                        |
| 60                  | 641          | 1334                    | 2132                        |

A set is about 10.7 MB and took 96 to 101 ms (the first 302 ms; CPU time to a GPU fence). The headset drew 72 to 73
frames a second at the end, 5.6 ms of GPU. How many it holds before it warns was not measured.

Uncompressed, before there was an ASTC encoder:

| Sets of 2048 x 2048 | Textures, MB | The app, MB (total PSS) | Available on the device, MB |
| ------------------- | ------------ | ----------------------- | --------------------------- |
| 0                   |              | 558                     | 3152                        |
| 1                   | 48           | 620                     | 3088                        |
| 10                  | 432          | 1049                    | 2603                        |
| 20                  | 859          | 1479                    | 2187                        |
| 30                  | 1285         | 1907                    | 1696                        |
| 40                  | 1712         | 2293                    | 1183                        |
| 50                  | 2139         | 2719                    | 1085                        |
| 57                  | 2437         | 3006                    | 789                         |

- After set 57 the system killed nine background processes, then warned the app of low memory, where the run stopped.
  That is the ceiling of an app doing nothing else, not what a game should plan for.
- A set is about 43 MB (colour and normal, with mipmaps) and took 110 to 133 ms each time (CPU time to a GPU fence),
  one at a time.
- The headset still drew 72 to 73 frames a second (5.8 ms of GPU) at the end, with the walls small in view: this says
  nothing about the cost of drawing large ones.

2026-12-10, the same bench rerun on a newer build (GPU level 3, 492 to 545 MHz, not interleaved with the 2026-12-03
run), over URP Lit without textures (5.2 ms), at 1.2 m and 4 m: bricks per pixel 3.2 and 3.5 ms, baked 0.4 and 0.5;
oak per pixel 5.3 and 5.5, baked 0.4 and 0.7; tiles per pixel 2.2 and 2.5, baked 0.5 and 0.5. The memory run to 60
compressed sets matched too: 641 MB of textures, the app 1429 MB, 2303 MB available, 73 frames a second. (Its logged
texture size and time per set are no longer meaningful: generating spread over frames shows a 1 x 1 placeholder first.)

**Open:** whether Quest should bake by default.

## What it costs

### What has been tried

2026-12-03, dev laptop (AMD Radeon integrated graphics), Unity 6000.7.0b11, Direct3D 12, in the Editor, with shaders compiled from a
string outside the project. One brick and one wood generator (boards) as described above, without the fitting, the caching, end grain or our own
mipmaps. Times are the best of 7 rounds of 10 draws; two runs agreed within 3 %.

| ms on the GPU       | height | colour and normal | both |
| ------------------- | ------ | ----------------- | ---- |
| Bricks, 2048 x 2048 | 21.2   | 16.5              | 37.5 |
| Wood, 1024 x 2048   | 4.5    | 6.7               | 11.3 |
| Bricks, 1024 x 1024 | 5.2    | 4.0               | 9.1  |
| Wood, 512 x 1024    | 1.1    | 1.7               | 2.7  |

- **The generators draw the features described above**: interlocked bricks with chips, pits and burnt ones, and boards with arches and
  knots from the trunk's rings. Nobody has judged them next to photographs.
- **BC7 on the GPU works**, `RGBA32_UInt` target to `BC7` texture with `CopyTexture`: 1.3 ms for 2048 x 2048 with mipmaps, with the
  simplest encoder possible (one mode, the colours' bounding box). Its quality was 34.8 dB at full size, which is
  usable but not good, and 24.6 dB for the 256 x 256 mip, which is not; whether that is the encoder or the test was not
  looked into. A proper encoder is part of milestone 3.
- Twenty types like the bricks would take about 0.8 s at load on this laptop. Quest has not been measured.

### Memory per type, with mipmaps

|               | uncompressed | compressed |
| ------------- | ------------ | ---------- |
| Bricks, PC    | 43 MB        | 11 MB      |
| Wood, PC      | 21 MB        | 5 MB       |
| Bricks, Quest | 11 MB        | 2.7 MB     |
| Wood, Quest   | 5 MB         | 1.3 MB     |

The [library](#the-library-for-woods-cellars-and-cabins)'s types take 10.7 MB on PC for ground and rock, 5.3 MB for bark and
timber and 2.7 MB for the rest, and 4.0 MB with a map of its own (a third more, for 1024 x 1024); corrugated sheets take 8 MB, being
both 1024 x 2048 and with a map.

While a 2048 x 2048 type is generated, its targets take about 80 MB more. One type is generated at a time, so this is once, not per type.

### Budgets

|                                     | PC                                      | Quest 3      |
| ----------------------------------- | --------------------------------------- | ------------ |
| Per pixel                           | as URP Lit with a base and a normal map | the same     |
| Per frame when nothing is generated | 0                                       | 0            |
| Generating during play              | 2 ms a frame                            | 1 ms a frame |
| Loading 10 types                    | 0.5 s                                   | 2 s          |
| Textures of 10 types                | 100 MB                                  | 25 MB        |

## With the other packages

They meet in the material and the mesh, never in C#. The demo's Playground runs this package with each of the GI packages.

- **Per pixel with Baked GI.** Each per pixel shader has a sibling, `<name> Baked GI.shader`, with a SubShader for [Baked GI](../baked-gi/design.md) before the plain one (`PackageRequirements { "com.acurati.baked-gi" }`, `BakedGiLit.hlsl`, the tag `"BakedGi" = "Lit"`, which has the package light moving objects from its probes). Its shadow pass takes culling and bias from globals the package sets while a volume lights the scene. Without the package Unity leaves that SubShader out, and the plain one, lit as URP's Lit, is used. It is a shader of its own, not a SubShader of the first: Unity takes the first SubShader whose package is installed, so with two such GI packages in a project (the demo) one shader could serve only one of them. A Procedural Surface chooses with **Baked GI** (`ProceduralSurface.BakedGi`); `ProceduralTextureCache` keeps those materials apart. `CacheTextures` swaps such a surface for baked textures as it does any other (since 2026-12-10), and its baked material still reads Baked GI: the templates `Surface Template Baked GI` (and `Height`) use `Cached Lit Baked GI.shader`: `Baked GI/Lit`'s passes with only the templates' features, or URP Lit's without the package. The passes are written out: a first version took them with `UsePass`, which rendered in the Editor but had no program in a Quest build. A type that is not per pixel gets the same material. Baked GI reads the surface's mean colour for its bounces.
- **An optional SubShader holds all it needs inside its passes** (found 2026-12-05, Unity 6000.7.0b11): Unity hands a
  left-out SubShader's `HLSLINCLUDE` to the next one, and an `#include` of the missing package fails even behind an `#if`
  in a file both include.
- **Per pixel with a lightmap** (2026-12-21): the per pixel shaders read lightmaps as URP's Lit does, Unity's own or [Texel Linked GI](../texel-linked-realtime-gi/design.md)'s light in Unity's lightmap slot, so that package needs no siblings. Two things follow.
  - **Reflections are held to the lightmap's light** (`ProceduralMaterialsLightmapReflections.hlsl`, a copy of URP's `GlobalIllumination` with the rule of the GI packages' Reflections Follow Light). URP reflects the sky's probe wherever no other stands, and
    nothing occludes it: Playground's closed rooms came out up to a hundred times too bright, every wall mirroring the day outside.
  - **What moves has no lightmap,** and needs the Template of a GI package that gives it light. One surface may cover both, a house and its doors, so **Per Pixel Renderers** names those that go per pixel.
- **Not done:** the requirement names no minimum version of Baked GI, so a project with an older one gets the
  optional SubShader and compile errors. Name the first release with these globals once there is one. Not tried: a player
  build without the package, and the GPU cost on a headset.
- **Texel Linked Realtime GI** takes a template with its Lit, and reads the materials' mean colour for its bounces as it bakes.
- **Template per lighting.** A material's keywords decide which shader variants are in a build, so a keyword switched on only by code at
  runtime would be missing from the player. The template is therefore a material asset with its keywords on, and the code only sets
  textures. This package ships one for URP Lit. The demo, which may know all packages, has one for each GI package's Lit.
- **Baked GI** builds from the meshes, their UV1 and the materials' mean colour. Changing a type changes the colour, so it
  will say the build is out of date, as with any material. So does giving an object its first type, which replaces its mesh by a
  copy: build after that. Fitting again changes only UV0 and tangents, which it does not look at.
  Splitting off end grain changes the triangle order, which it does.

## Alternatives not chosen

| Alternative                                                                                              | Why not                                                                                                                                                                                                                                        |
| -------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Run the baking generator in the pixel shader                                                             | Dozens of noise lookups per pixel: 41 to 45 ms for a screen of it. [Per pixel](#per-pixel) computes only the layout                                                                                                                            |
| Place textures in the shader by world position (triplanar)                                               | No UVs needed, but up to three times the fetches, the pattern starts at the world's origin and not at the wall's end, and it slides over moving objects                                                                                        |
| A texture of its own for every wall                                                                      | Every brick could be unique, at about 3.5 MB per square metre of wall on PC. Streaming virtual textures would make it possible, as a far larger system                                                                                         |
| Generate when importing: a custom importer turns the type into ordinary compressed textures in `Library` | The **fallback** if compressing or generating on Quest or the web fails. No textures in the project, offline quality, no load time, but they are in the build, and types cannot change at runtime. It would use the same generators and fitter |
| Custom Render Textures                                                                                   | Generate on the GPU too, but cannot be compressed                                                                                                                                                                                              |
| Textures through `MaterialPropertyBlock`s                                                                | Takes the renderer out of the SRP Batcher                                                                                                                                                                                                      |

## Tests

- **Fitter** (no GPU): walls of many lengths end at a brick's edge; rectangular and L-shaped houses interlock at every corner; courses
  meet round them; walls of boxes end where they are seen to; a wall of four boxes equals one of one box; scaled cubes get true sizes.
- **Every generator there is**, found as the dropdown finds them, so a new type is tested without writing a test: opposite edges of
  the tile match; the same seed gives the same pixels and another does not; the key changes when a field does; and, once there is a
  placeholder, the mean colour is the one stored.
- **Cache:** two objects of one type generate once; changing the type from Bricks to Wood and back generates nothing the second time;
  everything is released at the end.
- **Compression:** over 32 dB against the uncompressed texture, per format and for every mip down to 16 x 16, for the map
  of its own as well.
- **Saving a scene** with a Procedural Surface leaves its file without generated meshes or materials.
- **By eye:** a scene in the demo with a brick house (corners, windows, a short pier, a wall of several boxes) and a wooden room (floor,
  panelling, beams, a door, a crate), rendered from fixed views before and after a change.

## Plan

Each milestone ends with something to look at, and is measured.

| #                | Milestone                                                                                                                                                                    | Done when                                                                                                                                                                  |
| ---------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 1 (built)        | **Two types to choose from.** The package, `SurfaceType` with the generator dropdown, Bricks and Wood, the cache uncompressed, the component with each face fitted by itself | In the demo, a cube of any size is switched between _Red Brick_ and _Pine Floor_ in the Inspector, at true scale and starting at its edges, and the scene file stays clean |
| 2 (built)        | **Fit buildings.** Runs across objects, shared courses, corners, cut rules, the gizmo, the fit stored in builds                                                              | The brick house interlocks at every corner; a Windows build shows what the Editor shows                                                                                    |
| 3 (partly)       | **Compression, and Quest.** The encoders, first ASTC in Vulkan on a Quest 3; our own mipmaps; generating within a budget                                                     | The budgets above, measured on a headset. **If ASTC on the GPU fails, Quest takes the importer fallback**                                                                  |
| 4                | **Web**, through the CPU path, with the same fallback                                                                                                                        | The demo's WebGPU build shows the house                                                                                                                                    |
| 5 (to be agreed) | **Look.** Both types next to photographs, the low-frequency variation, finishes, end grain, a set of ready types                                                             | Agreed by looking at it                                                                                                                                                    |
| 6 (built)        | **A third type** (ceramic tiles or plaster)                                                                                                                                  | Nothing outside its own generator and shader had to change                                                                                                                 |
| 7                | **Baked surfaces** with the atlas, for wood first                                                                                                                            | A log and a carved prop without seams                                                                                                                                      |

Each milestone updates this document, as for the other packages. Milestone 1 also adds the package to the tables in `AGENTS.md`
and the README, and to the demo's `testables`.

## Open questions

Each has a default, so none holds up milestone 1.

1. **Are types in a build acceptable where generating at runtime does not work?** Default: yes, for Quest or the web only, by the
   importer fallback. The project still has no texture files.
2. **How much may bricks stretch?** Default 4 %. Less means more walls with cut bricks.
3. **Should a wall's two sides have different types** (bricks outside, plaster inside) without being two objects? Default: not at first. It
   would be a direction on each entry of the component, and a second material on the mesh.
4. **Must generated textures be stored on disk, because a big scene cannot keep them all in memory?** Default: no.
    - Texture memory grows with the number of **types** in use, not with the size of the scene: every wall of a type reads the
      same set. A town of one brick costs what a hut of it does. Only the mesh copies grow with the objects that are fitted
      differently.
    - Compressed, a type with mipmaps takes 5 to 11 MB on PC and 1.3 to 2.7 MB on Quest
      ([Memory per type](#memory-per-type-with-mipmaps)), so 30 types are about 250 MB and 60 MB. Uncompressed, as the first
      milestone keeps them, it is four times that, which 30 types would not fit on Quest.
    - A disk cache would not lower this: a texture read back from disk takes the same memory. It only saves generating it
      again. What lowers memory is releasing sets nobody uses (the cache's budget), a smaller size, and loading small mips
      first for far surfaces.
    - So disk storage is worth building if generating again is too slow when sets come and go (a large world, a Quest), and
      only after measuring that. It would be the cache described under [Cache](#cache), which can be deleted at any time.
    - **Baked surfaces are different:** their memory grows with area, and a scene full of them may not fit. That milestone has
      to answer this again, with streaming or a smaller size.

## Sources

- Brick sizes, and the three cases of setting out a wall: Brick Development Association,
  [Designing to Brickwork Dimensions](https://www.taylormaxwell.co.uk/uploads/files/Designing-to-Brickwork-Dimensions.pdf).
- Copying between formats: Unity's [Graphics.CopyTexture](https://docs.unity.com/en-us/engine/6000.7/script-reference/unityengine/graphics/copytexture),
  which leaves formats of equal size to the graphics API.
- Processing scenes for builds and Play mode: Unity's
  [OnProcessScene](https://docs.unity.com/en-us/engine/6000.6/script-reference/unityeditor/build/iprocessscenewithreport/onprocessscene).
- An example of block encoders as compute shaders: [Betsy](https://godotengine.org/article/betsy-gpu-texture-compressor/) (BC1, 3 to 6,
  ETC1, ETC2 and EAC; not ASTC or BC7).
- The material's inputs: URP 17.7's `LitInput.hlsl` and `Shaders/Utils/`, and the core package's `Packing.hlsl`.
