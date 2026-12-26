# Baked GI: design

`com.acurati.baked-gi` (`Acurati.BakedGi`) is the baked variant of Traced Surface GI, cut
down to what a bake needs. That package, which traced at runtime, was removed on 2026-12-19; it and its design are in Git's history, last in d79c7fa. The Editor traces the scene once, per light and per state of the doors, and the runtime only mixes
the results. Nothing is traced in a player: a lit frame costs one small compute pass when a light's strength or a door's
openness changes, and nothing otherwise.

## What it keeps from Traced Surface GI

- **Texel charts and one atlas.** One detail level: every surface is sampled at `_texelSize` (scaled by the renderer's Scale
  In Lightmap). The built geometry is the same, minus the coarser levels, the refinement hierarchy of records and the
  runtime update machinery. Each receiver's UV1 addresses the atlas. A receiver with unchanged topology uses
  an additional vertex stream. A cut receiver carries those coordinates in its generated mesh.
- **Light layers.** The light of the scene is a sum of layers: emission, the baked lights, and the sky's four
  spherical-harmonic patterns. Each is baked at unit strength. The runtime light texture is the sum of each layer times its
  multiplier (a baked light's strength while it is enabled, and nothing while it is off; the sky's current ambient probe; the emission scale), so
  switching a light off is changing a multiplier. For the same reason a bake holds every Mixed light, on or off, where it
  stands. The engine holds eight lights at once, so a bake runs them in groups; a scene may have any number.
- **Automatic rooms.** The room finder, the cells and the doorways are unchanged, except that a scene can state its rooms (**Baked
  GI Room**, a named box of empty space): the box's space is that room whatever the finder made of it, so two rooms joined by
  a wide opening stay two, and what is left of a found room around the boxes goes to the nearest. Boxes with one name are one
  room. A moving object reads the light of the room it is in, or of the room its renderer's Anchor Override is in. A thin one with no anchor, such as a door standing in the plane of a wall where no room is found, reads two rooms, the one just past each face (25 cm or two voxels, past a double wall of 10 cm), and each pixel takes the room its face looks into, so the dark side of a door is not lit by the outdoors' light, and no camera is involved. The value that carries them (`BakedGiVolume.ReaderValue`) holds the room of the front, the room of the back and the yaw the front faces; an edge face, whose normal has no front or back, goes by the side of the object's pivot it lies on. Thin is measured along the object's own axes, so a door swinging shut keeps both rooms all the way (no flash as it passes through the doorway's cells). A small object with no thin axis on a Rigidbody (a carried candle) reads the one room it is in; fixed to something (a lock plate) it faces along its own forward. The grid is the room finder's own labels over the volume's box, at its voxel size, doorways included, and a wall's voxels belong to the nearest room, so each side of a wall between rooms is its own room's (rooms fill before the outdoors, so an outer wall is its room's). A door hanging in a switch's doorway (and what is fixed to it) takes its two rooms from the doorway instead, and fades each face, by the switch's Open, to the room it swings into (the light by equal ratios, not amounts, or it would stay bright between daylight and a cellar until the last of the swing), lamps' shadow masks too, so nothing changes in one step as it swings and it keeps step with the rooms' own light. Stated boxes answer that first, as the
  baked room grid is coarse and knows no room close to a wall; an object there otherwise keeps the room it was last in. There is no grid of probes: each room has up to eight sample sites, chosen by farthest-point sampling over its empty
  voxels, and its probe is the SH the bake gathers at them (the exterior has its own). A probe keeps each colour's average and which way its light comes from, and the two are combined by Geomerics' non-linear L1 reconstruction, not added: added, a room lit mostly from one side, such as by a window, gives less than no light to whatever faces away, which shows as black.
- **Contact occlusion** at the build, finer than the texels.

## What it drops

The runtime tracer and its BVH, the per-frame updates and fades, the probe grid, the coarser levels, runtime reflection probe
capture, the flicker maps and the debug views. The Editor assembly still carries the engine that bakes, so the code the bake
needs is shared with nothing else in a build.

## Stored per room

What a layer gives a room is a **part**: the room's pixels of the light texture that the layer lights, kept as 8 x 8 blocks,
and the room's probe. A pixel belongs to one room (the exterior when it is in none), so the parts of a block sum to it
exactly. A layer is stored for a room only where it gives it more than 1/2000 of the brightest light it gives anywhere:
fainter light is not seen, and open doorways would otherwise carry every lamp to every room. A volume has no fixed number of
lamps, doors or rooms; its cost is what its parts take, which the bake logs per room.

The geometry build exposes one owner per surface texel in `RoomSurfaceIds`. A tracing cell only speeds up
ray traversal. Discarding that cell leaves the owner intact. Lighting blocks, shadow masks, room fill and
diagnostics use the saved assignment. A shared mesh can have different owners on opposite faces.

### Explicit layout

The volume's ordered room references define the interior IDs. The last slot is exterior. A component can
have several connected boxes. Only the listed components participate, even when two instances have identical
names. A rename changes the displayed label on the next geometry build and leaves the lighting valid.

`BakedGiLayout.RoomAt` first checks the bounds of each opening. Its plane selects one of the two authored
endpoints only there. Else the containing box wins, with uncovered space assigned to exterior.

Before rasterisation the builder clips triangles against room boxes, portal bounds and portal midplanes, the boxes
taken in the order of where they stand.
For faces coincident with a boundary it samples 1 mm toward the exposed side. It classifies each resulting
polygon using the same point lookup, then groups pieces by source chart and room. Triangles that remain in
one room stay intact. The same geometry feeds rendering, shadow masks and ray tracing.

**One chart owns its entire atlas rectangle**, including the gutter. The geometry file stores the room once
per chart (`CRM1`). The builder and loader derive texel owners by indexing through `RecordChart`. Refinement
and dilation stay within that chart. Seam padding may copy an adjacent chart only when both belong to
the same room. Light still travels through physical openings.

### Charts that run under a wall

Where something stands on a surface between two neighbouring texels, the light texture gets more pixels per texel there, up to
32 along an axis, so that filtering blends the two sides only under the thing. The scale is the whole chart's. So it goes past 4
only where the two sides look into different rooms, or a shut door parts them, whose light may differ greatly. Two sides
of one room, or both outdoors, or one in a nook that looks into no room, get at most 4, which can blend the light at the foot of
something thin over the width of a pixel (12 cm at 50 cm texels). A room is what the room finder takes for one: it counts a closet under
4 m³, a passage under a metre wide or a shed open on one side as part of the space beside it. If light shows along the foot of
such a one's thin wall, state it as a **Baked GI Room**. Without the rule a shed's corner boards made all of
Playground's ground 1920 × 960 pixels, three fifths of the geometry file ([measured](performance.md#2026-12-26--fewer-pixels-where-nothing-can-leak)).

There is one texel size for indoors and outdoors; **Scale In Lightmap** coarsens a surface by hand.

Only receivers that need separate vertices get a generated mesh (`CUT1` in Editor geometry).
New vertices interpolate local position, normals, tangents, colours and fitted texture coordinates from the
source triangle. Submesh slots, materials and transforms stay on the original renderer. The original mesh
and its UV1 remain untouched. Unity renders the generated copy with atlas UV1. In the Editor the volume swaps
meshes for the render context and restores them afterwards so saves and subsequent builds see the originals.

The scene build processor runs after mesh fitting. It reads matching built geometry directly, validates
the receivers and installs ordinary Unity meshes on the build copy's MeshFilters. Each cut receiver has
an empty UV slot in the lighting bake. In the player this selects the mesh's own atlas UV1 with no mesh
creation or swapping. Colliders and other references can still keep an original mesh in the build.
Version 8 omits the cut mesh payload. Version 7 bakes without embedded meshes remain readable.
Rebake any old layout with embedded meshes before building a player.

Free voxels supply probe sites. The player bake stores the same boxes and portal endpoints instead of the
voxel grid. Moving readers use the same point lookup. A switched door and its fittings use the baked endpoint
pair and the switch's open fraction. Permanent openings have no switch or extra variants. The optional
`LYT1` section in geometry and bake data distinguishes this path from automatic layouts.

### Automatic discovery

With an empty explicit list the builder keeps the previous rules, taking the first of these that holds:

1. The stated room (**Baked GI Room**) whose box it is in or on, with a centimetre to spare.
2. The room it sees: open space a little way out, stopping at the first surface in the way (through a wall the first found
   is outdoors), straight out or, seeing nothing, at a slant.
3. The exterior, if that is what it sees.
4. Seeing neither, as under a rack, the room not stated whose found box holds it, the smallest first, with a voxel to
   spare: the box ends at whole voxels. A stated room's found box is left out, as its own boxes are its shape.
5. Else the exterior.

The exterior's light does not follow the doors to a room, so a room's surface filed as exterior glows once they are shut.
A found room's box comes after what a surface sees, since an L-shaped room's also holds outdoor ground. State such a room
as two boxes of one name that touch or overlap; boxes should reach through doorways to the next room's. Boxes of one name
that are apart are rooms of their own (the later ones numbered), at bake and at runtime, so that rooms named alike by a
tool, or in copies of a building, never share their light.

## Switches: lighting that follows the doors

A `BakedGiSwitch` is a door or doorway whose openness changes the light. The bake works out, per part, which switches change
it: the room's own light from that layer differs by more than 3 % between the switch open and shut
(`BakedGiBaker.Differs`). Judged against the room, a door keeps counting however large the building is. A part is baked once
for every combination of the switches it follows: behind one door two variants, behind two doors four. Each further door
doubles it, so a room that many doors change is dear; the log names the worst.

The bake runs with all doors open, then with each door shut alone, for the layers that light a room beside it, then the
combinations that parts need. A door that matters only together with another, and not alone, is missed, and so are several
doors that each change a room's light by under 3 %
and together by more: 1.8 % with four doors around one room
([measured](performance.md#2026-12-16--door-combinations)).

At runtime a switch's `Open` (0 to 1) blends the variants: a part is the multilinear blend of its variants by the openness
of each of its switches, so a swinging door fades the light through rather than popping it. A closed door is a slab for the
bake (`ClosedSlab`) and the builder separates the rooms on both sides of it as it does for a doorway in Traced Surface GI
(`WithShutDoors`).

Limits: the slab is axis aligned, and a door that is not a switch does not change the light.

A bake is repeatable: the same scene gives the same bytes on the same machine. The engine clears its buffers, traces a fixed
number of records per frame and takes lamps in an order set by name and place. A frame over half a second halves the budget
to spare the driver, and that bake is not repeatable.

**Bake Changes** reuses the last bake: per source and door state its light per room, and per shadow mask tile and lamp what
it saw. That is exact because a source's light does not depend on which others are traced with it, so only the missing
ones are traced, and the result is a full bake's. A source is keyed by where and how it shines and by the shut doors'
boxes. Colour and intensity are applied afterwards. Geometry, ray count, GPU, colour space, Unity version and solver
sources identify the cache. Missing source directories disable reuse. The baker checks the checksum before reuse and
checks the original scene inputs again before publishing the bake and its cache.

## Shadow masks

URP lights a surface with a baked lamp directly; the mask says how much of the lamp the surface sees, so lamps cast shadows
without shadow maps and their light stops at walls and shut doors. Point and spot lamps have masks; suns and moons do not.
A sun's mask was built and dropped again: moving objects need its realtime shadows anyway, which then cost per pixel with or
without the mask, a day cycle turns it away from a baked shadow, and objects without texels were shaded only roughly.

- **Resolution.** A mask texel is a quarter of a light texture pixel (about 6 cm at 25 cm texels).
- **Per block, four lamps.** Each 8 x 8 block of the light texture (2 x 2 m) lists the up to four lamps seen from it, and a
  tile of their visibility, or one value each where it is the same all over. A lamp not listed is dark there. More than four
  keeps the four that light it most and the bake logs an error. There is no limit on lamps in a scene.
- **Bake.** 16 rays per texel and lamp to points on a 5 cm ball around the lamp, from points spread over the texel's
  square, the same for every door state. A texel that no surface covers, or that lies inside something, takes the darkest
  neighbour, so that filtering blends towards shadow.
- **Objects without texels** take one value per lamp for the room they are in: twice the share of the room's surfaces facing
  the lamp that see it, at most one. They are not shadowed by furniture.
- **Realtime shadows** still apply on top, for moving casters. A masked lamp needs none for the static scene.
- **Moving Shadow Layer** (optional, needs URP's Light Layers, takes effect in play mode): the baked lamps' shadow maps
  draw only the renderers that are not in the bake, which the volume puts on that rendering layer itself. Suns and lights not
  in the bake, such as a flashlight, draw everything. Each light that casts shadows still costs its shadow lookups per
  pixel, however few objects it draws.

Not done: mip maps (distant shadow edges may shimmer), finer detail than the mask texel, soft shadows by lamp size.

## Bounce of a carried light

A light that was not baked gets bounced light from a `BakedGiBounceLight` component: one even colour for the room it is
in, added to the baked light of that room's surfaces and objects. It is what the light's bounces would give a closed room:
what the light sends out, times `r / (1 - r)` over the room's surface area, `r` the surfaces' mean albedo. URP's range
fade is taken at half the side of a cube of that area, at most 0.6 of the range. The outdoors gets none.

- It cannot leak: only its own room reads it. Nothing spills through an open door, and it has no direction or shadow.
- A room's fill settles over about 0.1 s, so a light carried through a doorway does not step.
- The bake stores per room its area and albedo, and per block of the light texture the room of its pixels (per pixel where
  a block holds several).

## Baked data

Two assets next to the scene:

- **Built geometry** (`<Volume>.bakedgi.bytes`): everything the Editor traces against. It is Editor-only (the field exists
  under `UNITY_EDITOR`), so it never enters a player build.
- **Bake** (`<Volume> Bake.bakedgi.bytes`): what a player holds. The atlas size, uncut receivers' UV1, contact occlusion, the
  rooms with their surface areas and colours, the layers, the parts (per part its blocks, R11G11B10, see `BakedGiPacking`, and SH probe, in each variant), and the
  shadow masks.

Both are in Git LFS (the root `.gitattributes`).

The geometry records what it was built from, so that the Inspector can say what has changed since: placements, meshes and settings by
a hash, materials by their colours, which may differ by 0.002 and 2 %, as a texture's mean colour does between build targets.
Renderers are matched by name, and those that differ from their namesakes then by placement, mesh and materials: renaming one,
giving it another parent in the same place or changing the order leaves the build current. One replaced by its equal does not, as the volume
lights the renderers it was built with.
Colours are compared only while the volume is active. While it is off, another lighting solution may show the renderers with
materials of its own; for the same reason a volume that is off cannot be built.

The bake is written **packed**: the data deflated, behind a header with the container's version, the codec and both
lengths, so that a cut off file is refused before anything is allocated. It is decompressed as it is read, and the data
without the container still reads. Deflate was chosen over Brotli, whose best setting is a third smaller but takes two
minutes a bake for Playground, and over a predictor on the light pixels, which saves a sixth to a quarter more but
triples the decode time.

A web player inflates the file with the package's own C# decompressor, and keeps the mask tiles it stores for later
uncompressed: in a release web build `DeflateStream` stops the player with a WebAssembly trap, compressing and
decompressing alike (Unity 6000.7).

## Room chunks

A prototype of room-local storage (`Runtime/BakedGiChunks.cs`). The volume does not load it: the one bake file is what
ships. It splits a bake into an **index**, which stays resident (everything but parts and masks, and the directory), and
**chunks**: per room its parts, room fill and the mask blocks of its pixels. The light and mask textures stay shared. A
mask block with pixels of several interior rooms goes into a chunk for that set of rooms, needed while any of them is
resident; the exterior beside one room counts as that room's.

IDs do not follow the order anything is listed in. A room's is its boxes to the millimetre (without an explicit layout,
its name, which must then be its own), a chart's its texels' positions and normals, and a block's the charts that reach
into it and where. Within a chunk, blocks are named by ID. Charts are cut in the order of the room boxes' positions, so
listing the rooms in another order leaves the atlas, the rays and every ID as they were; the light then differs only by
rounding. Reordering objects in the hierarchy still changes the order of the charts: chart IDs hold, but the atlas is
packed anew and with it the block IDs and the rays' noise.

**The volume keeps everything resident.** Loading only the rooms near the camera was tried on the Rooms sample
([measured](performance.md#2026-12-16--room-chunk-residency-at-doorways)): with the neighbours alone, rooms seen through
two doorways render black, and nothing differs only once almost every room is resident, while the light, contact
occlusion and mask textures hardly shrink.

## Runtime

The blocks are one GPU buffer, and each block of the light texture lists its terms: a stored block and a weight. When a
switch has moved, a baked light has been switched on or off, or the sky's ambient probe is more than 1 % from what was last
composed (the four patterns against the largest of them), `BakedGiVolume.Compose` updates the weights and runs
`BakedGiCompose.compute` over only the blocks of the parts whose weights did, so a lamp switched off costs the rooms it lights.
A baked light's colour and intensity are not read: the bake stores its strength, and it is on at that strength or off. A sun
that clouds dim, or that Dynamic Sky reddens towards sunset, keeps its baked bounce light, which costs nothing per frame.
The rooms' probes are summed on the CPU into a texture of three texels a room. Materials with the `Baked GI/Lit` shader (a
copy of URP's Lit, with its differences marked `Baked GI`) read the light texture through UV1 and, if they belong to a moving
object, the room's probe selected by a user value. They read the shadow masks the same way, per additional light, so masks
work in Forward and Forward+, not Deferred, and only on materials with this shader (or one that includes its library).

The forward pass takes the position, the normal and the light texture's UV at a point inside the triangle. With multisampling, a pixel
a triangle only partly covers is otherwise shaded outside the triangle: past an inside corner that point is within the next
wall, which the sun's shadow map reads as lit, and the light texture's UV reads whatever lies beside the surface's patch.
Both show as white specks in a dark room. On Vulkan the point is moved to the middle of the samples that the triangle covers, with the
values' derivatives; `BakedGiEdgePixels` tells the shader where the camera's samples lie. Elsewhere the values are interpolated as
`centroid`, which shows the same and on a Quest 3 cost 5 to 7 ms a frame. Neither helps where a surface runs through another, as the point can
be hidden behind it: what passes through a door leaf (a lock plate, the sides of its opening) reads the far side's light
there, so it ends at the leaf's faces or is covered on the dark side.

Fixed mask tiles go straight into the atlas. Only tiles changed by doors need GPU source data. A player starting with
masks disabled keeps a compressed copy of just the tiles until first enable. This saves CPU memory and avoids decoding
the entire bake when masks turn on. The atlas then stays available until unload. A player drops decoded upload arrays
after use and reloads the bake on re-enable or loss of a render texture.

Contact occlusion is stored sparsely and held in pages: one per block of the light texture that holds some or lies within a
pixel of some, 34 occlusion texels a side with its neighbours' around it, found through a table with a word per block. A
block without a page is open. It reads as the dense texture did ([measured](performance.md#2026-12-16--contact-occlusion-in-pages)).

The volume looks for probe readers every 30 frames. Between searches it works a reader's room out again when the reader,
its anchor or any door has moved, and otherwise in turn, so that each is worked out once between two searches. Composing
goes over the mask tiles only when a door has moved.

## Editor preview cache

The Editor shares decoded bake data between the Inspector and the volume. It can reuse this data
across Play transitions while the imported assets match. Rebuilding geometry invalidates incompatible
lighting. Each volume owns its live rendering resources and restores authored renderer state after
drawing. Prefab editing leaves scene lighting off.

The local preview cache is disposable. Cut meshes can always be reconstructed from matching tracked
geometry. Other receivers use the lighting bake's UVs. A player build uses the tracked inputs directly.

## Inspecting room ownership

Editor overlays show the last built room assignments, chart boundaries, refinement, portals and
conflicts. With a matching bake they also show light responses, door dependencies and shadow masks.
A surface can belong to one room even when tracing uses the entire scene. The overlays distinguish
these cases and leave the scene unchanged. See the [authoring guide](../GUIDE.md#baked-gi-rooms-and-portals).

## Costs

Measured in [performance.md](performance.md).
