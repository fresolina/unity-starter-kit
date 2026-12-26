# Texel Linked Realtime GI: design

Status: built and in use, in the package's Rooms sample and the demo's Playground. What is not built is said where it is described, and listed under [Current state](#current-state).
What is left to do: [Docs/WIP/texel-linked-gi-next.md](../WIP/texel-linked-gi-next.md). 2026-12-19.

`com.acurati.texel-linked-realtime-gi` (`Acurati.TexelLinkedGi`; Texel Linked GI for short in shaders and menus): realtime diffuse global illumination after Rasmus Barringer's
light map radiosity (three blog posts, 2016), with what this project learnt building Precomputed
Radiosity and Traced Surface GI (both removed on 2026-12-19, as this package does the same, faster; last in d79c7fa) and [Baked
GI](../baked-gi/design.md). The bake stores how the static surfaces see each other, as links from each texel to a hierarchy
of senders. The runtime moves light along those links, a bounce per update, and does nothing while nothing changes.

## Goal

Diffuse global illumination for static scenes lit by lights that move, switch and flicker, in URP, at a cost Meta Quest 3
carries at 72 Hz. The reference is the game's: a cabin in the woods with a cellar and maybe tunnels, mostly at night.

- A carried flashlight bounces light where it points, every frame, without strobing as it moves.
- Lamps, a fire and candles switch, dim and flicker at no cost per frame.
- Doors and shutters change the bounced light as they swing, smoothly.
- The sun, the moon and Dynamic Sky's sky change over the day, and the bounce follows.
- Moving objects (animals, the player's body) get the light of the room they are in, and on their way through a doorway each side that of the room it faces.
- Nothing is computed while nothing changes; a light that changes costs only where its light goes.
- No limit on lights, rooms or doors other than memory and a budget per frame.

Not goals: glossy GI (reflections stay reflection probes), moving geometry in the light transport, open worlds.

## Where the ideas come from

### Barringer's three posts

The posts describe one system in his own engine, run on one core of an old Core 2 Duo laptop. Each of his ideas, and where
this design uses it:

| Part | His idea | Here |
| --- | --- | --- |
| 1 | Patches are light map texels, not tessellated geometry | [Texels](#texels) |
| 1 | Form factors from rays: samples spread over each texel's clipped triangles, cosine-weighted directions, each hit worth 1/N to the texel it lands on | [Rays](#rays) |
| 1 | A gather every frame from the previous frame's light: a bounce per frame, and over time all of them | [The update](#the-update) |
| 1 | Emissive surfaces by putting light in their texels | [Light sources](#light-sources) |
| 1 | Direct light by drawing texel IDs from the light (six cube faces for a point light, a frustum for a spot) and adding each pixel's light to its texel. Every pixel's light lands somewhere, so the total holds as a light moves and 128 × 128 faces are enough; dividing by texel area gives irradiance. Tracing from texels and reading shadow maps needed many samples and popped. | [Direct light](#direct-light-drawn-from-each-light) |
| 2 | Ray-traced form factors are noisy, even at 6,400 rays a texel. A mip hierarchy over each UV island's texels, light filtered as radiance weighted by the texels' areas | [Senders](#senders-a-pyramid-per-chart) |
| 2 | Each sample is put in at the level whose size matches the sample density where it hit: from the ray's angle, its length and the hit surface's slope, capped so that no filter reaches behind the receiving texel | [Filtering](#filtering-rays-into-links) |
| 2 | Overlapping levels, so that links do not jump from one level to the next | [Filtering](#filtering-rays-into-links) |
| 2 | The filter compresses: 76 %, 15 % and 3 % of the form factors kept at densities 0.001, 0.01 and 0.1; 0.01 looked best, less noisy than no filter | [Filtering](#filtering-rays-into-links) |
| 2 | A texel's triangles found by conservative rasterisation in UV space and clipped to the texel; samples by correlated multi-jittered sampling | [Texels](#texels), [Rays](#rays) |
| 2 | Direct light put in at the hierarchy level that matches its footprint | [Direct light](#direct-light-drawn-from-each-light) |
| 2 | Listed, not built: merge neighbouring form factors of similar weight; drop a coarse one whose finer ones are all there; delta-encode neighbouring texels' lists; split a sample over four texels and two levels instead of taking the nearest | [Filtering](#filtering-rays-into-links), [Baked data](#baked-data) |
| 2 | Partial texels along chart edges hurt quality | [Texels](#texels) |
| 3 | Shared links: a form factor that varies little across a group of texels is gathered once for the group. 27 down to 16 per texel in his test scene, 13 in his game. Upsampling the group's light with a bilinear filter left seams. | [Shared links](#shared-links) |
| 3 | Modules exchange light with a set of input modules, through a form factor set per input, which can be modulated, replaced or animated at runtime: doors | [Rooms and openings](#rooms-and-openings) |
| 3 | Update only the visible modules and their inputs; other modules at other rates, staggered | [The update](#the-update) |
| 3 | Cache the input of lights that are not moving | [Light sources](#light-sources) |
| 3 | Bake once per set of close neighbours a module can have; reuse a module's bake where the layout repeats | [Baked data](#baked-data) |
| 3 | One coarse radiosity mesh with the detailed geometry projected into it; baked ambient occlusion for detail | [Projected receivers](#projected-receivers), [Ambient occlusion](#ambient-occlusion) |
| 3 | LOD: gather at higher levels further away | [The update](#the-update) |
| 3 | About 8,000 texels a frame on one 2.4 GHz core: 1.8 ms to draw the cube map and put in the direct light, 0.4 ms to propagate (not optimised), 0.1 ms to assemble the light map | [Costs](#costs) |

He cites Martin and Einarsson's talk on Enlighten (SIGGRAPH 2010): low-resolution light maps, light computed on simple meshes
and projected onto the detailed ones, and light probes for moving objects. All three are here too.

### This project

- **Precomputed Radiosity** is the same method with fixed senders (1 m clusters, 4 m parents), 64 links per texel and baked
  visibility maps for direct light. What carries over: texels on UV1 charts, links traced from texels, its leak rules (rays leave a texel only
  into its own hemisphere, against real triangles; a hit must see the texel it reads; nothing is averaged across a chart's edge or the foot of a wall), a
  bounce per update in compute before the first camera, the light texture read by a copy of URP Lit, and the reflection
  scale. What it taught:
  - With a flashlight as the only light, its bounce differs by 27 % from a link to every texel; it was 57 % before 32 of
    the 64 links were kept for the strongest nearby clusters.
  - A hierarchy of senders after Barringer, prototyped on the branch `experiment/radiosity-adaptive-links` (with
    `scripts/RadiosityPatchTest.cs` there), gave 15 % at 64 links, 26–28 % at 32 and 39–44 % at 16. It first grouped
    surfaces that could not see each other, and light leaked through walls. Grouping only surfaces that see each other
    stopped closed rooms leaking, but openings could still, and a floor running under a wall in an open room failed.
  - Its CPU bake of Playground 3 (46 million rays) took 128.5 s, and 22.5 s with a tree split by surface area and searched
    nearest branch first.
  - Its visibility maps take 512 bytes a texel, most of Playground 3's 36.6 MB.
  - Its Cabin sample ran at 72 Hz on Quest 3, at 6.1 to 10.5 ms a frame over December's runs; the GI's own share was not
    measured.
- **Baked GI:** rooms stated as boxes, and an exterior; surfaces cut at room boundaries, so that a chart belongs to one
  room; layers at unit strength, the sky as four non-negative patterns; a probe per room, reconstructed with Geomerics'
  non-linear L1; reflections scaled to the light received; `centroid` interpolation against specks with MSAA; bounce colour
  as the base colour times the base map's mean; contact occlusion finer than the texels; packed, repeatable bakes and Bake
  Changes. On Quest, composing only after a change of more than 1 % saved 0.9 ms a frame. Its [door
  experiments](../baked-gi/performance.md#2026-12-16--door-combinations) and [portal transport
  prototype](../baked-gi/performance.md#2026-12-16--portal-transport-prototype) shaped the openings below.
- **Baked GI's optimization work** (pull request 63, measured in its [performance log](../baked-gi/performance.md)): bakes
  became repeatable once new GPU buffers were cleared, the work per slice stopped following frame times and lamps were
  sorted; reading the light back as its own packed words instead of floats took Playground's bake from 125 to 69 s; its CPU
  stages moved to other threads, so that the Editor froze for 1 s instead of 15 s; Bake Changes rebuilt an unchanged scene in
  4.5 s instead of 55 s; room-owned charts made a bake 59 % smaller and its compose 57 % cheaper; deflate shrank the shipped
  bake tenfold; moving objects' rooms are worked out only when something moves; and loading only the rooms near the camera
  was measured and rejected. Each is used below.
- **Traced Surface GI:** a layer per light, so that switching, dimming and flickering are exact in the same frame; its
  leak rules for rays (an offset scaled to the origin, a hit that must see the texel it reads).
- **The discussion behind this design:** links through openings marked, so that a shut door is read through the same links;
  no emissive openings and no second baked set per door (both below); the flashlight's light drawn rather than looked up.

## Overview

1. **Texels.** Static surfaces hold light in texels of 25 cm (coarser outdoors), on UV1 charts, each chart in one room.
2. **Senders.** Each chart's texels form a pyramid: 25 cm, 50 cm, 1 m, 2 m, 4 m. A node sends the mean light of its texels.
   No node spans two rooms or both sides of something standing on its surface.
3. **Links.** The bake traces thousands of rays per texel and filters each hit into the pyramid at the level its sample
   density supports. A texel keeps a few dozen links: fine where its light comes from nearby, coarse where from far away.
4. **Rooms and openings.** Links stay within their room except through openings: windows, doorways and hatches. A link
   through an opening is marked with it, and reads the door instead of the far room as the door shuts.
5. **One light map** (Barringer's): every light, the sky and the glowing surfaces light it together.
6. **Direct light** is drawn from each light into texel IDs, conserving its energy, and kept: drawn again only when the
   light moves, while a switch or a flicker changes only the colour it is summed in.
7. **The update** gathers a bounce from the last while anything changed, until the light settles, visible rooms first.
8. **The light texture** holds what the bounce gathers; a copy of URP Lit reads it as its ambient light. Moving objects
   read probes per room.
9. **Ambient occlusion** finer than the texels is baked; moving objects can carry occluders; screen-space GTAO is URP's.

## Rooms and openings

**Rooms.** A `TexelLinkedGiRoom` states a room as boxes of empty space, as Baked GI's room does; boxes of one name are one room.
What no box holds is the exterior, a room of its own. The bake cuts triangles at room boxes and at openings' planes, so that
a chart, its texels and its senders belong to one room (as in Baked GI's explicit layout). Each room has its own texel size:
25 cm inside by default, 1 m for the exterior.

**Openings.** A `TexelLinkedGiOpening` is a rectangle in a wall between two rooms: a window, a doorway or a hatch. Rays and light
pass through it. A door is an opening with an openness, `Open` from 0 to 1, set by game code (in the demo, by a door script,
as `RoomDoorLight` sets Baked GI's switch), and the renderers of its leaf. Shutters are doors. Window glass is not in the
bake: it neither blocks nor holds light.

**Marked links.** The bake traces with every door open. A ray that crosses an opening's rectangle records the opening, for up to
two openings. Its link is marked: it reads its sender while the openings are open, and as the first one's door shuts, the
light its leaf sends back:

```
light = (1 − o1) · leaf1 + o1 · o2 · sender
```

`o` is an opening's openness (1 for one not crossed), `sender` the node the ray reached, and `leaf1` the mean light of the
receiver's room, bounced and direct, times the albedo of the first door's leaf. Only a leaf between the receiver's own room
and the next sends light: a second door's leaf seen through a first opening is dark. The sky seen through an opening works the
same way. So one bake serves every state of every door. The links through a doorway are what Barringer calls a module's input
from its neighbour, modulated by the door, and a shut door gives back its own room's light instead of nothing.

A leaf has no texels, so its light is even over it and the same however the room's lamps stand. Texels on each face of every
opening were planned first; the mean light does for a surface this small, and needs nothing new from the bake. Beside a
shut door the light is within 5 % of a wall's of the same albedo in the doorway. Outdoors it is the light of the wall round the doorway instead of the mean, which is the open ground's there: with that, a shut door in the shade
lit what stood before it as if it hung in the sun. The leaf's light follows the rooms' light as it is
read back, at the latest every fourth gather, and at once when a door moves.

**Input sets.** A room's links reach its own surfaces and, through openings, those of rooms up to two openings away. Links are stored by the room they reach, so that a room can be baked, updated and measured on
its own: Barringer's modules.

Partly open, a door fades between its two states; the shape of the swinging leaf is not modelled (see [Open
questions](#open-questions)).

**As built:** the volume
keeps its openings in the bake's order and passes each one's `Open` to the runtime every frame; a change of more than 1 %
bounces the light again, so the light follows a swinging door over the frames. About a hundredth of what passes an open door
still comes round a shut one: the texels of the doorway's reveal straddle the door's plane, take light on its one side and
bounce it to the other along links that cross no opening. A reveal that ends at the door's plane, or is cut there (Cut At Rooms), has none.

**What lights a leaf.** It has no texels, so each of its sides takes the bounce light of the wall round its doorway, on the side of the wall it looks to: the texels within a metre of
the doorway, the nearest counting most, summed by a kernel with the rooms' mean light and read back without waiting. A shut door so looks lit as the wall it hangs in. A side that looks at its open doorway,
as the leaf is swung into a room, has the light from beyond in it as well, by how much of its view the doorway fills (Lambert's formula, at nine points of the leaf); the side turned away has none.
A leaf hung in its middle, half in each room, is worked out the same way, point by point. The leaf gets it as a light probe of its own. A point takes its side's, told by the plane through the middle of the leaf, however it is
tilted: by its normal, the sloping edges of the gaps between boards would take much of the day's light into a dark cellar. What faces along the leaf, as its edges and the ends of its battens do, takes the light of the room the leaf
has swung into; on a shut leaf, that of its side. Against what stands before each side, added up from pictures of it, Playground's three doors get 0.2 to 2.3
times their light by day, shut, half open and open. With the mean light of the two rooms, half of each on an open leaf's sides, it was 1.6 to 120 times: the outdoors' mean is the open ground's, under the whole sky, and a
cellar's door glowed from inside (until 2026-12-24). A few frames pass before it follows a change.

## Texels

Receivers are static renderers (Contribute Global Illumination) inside the volume, as for the other GI packages; **Scale In
Lightmap** scales a renderer's texel size.

- **Charts** are the pieces UV1 falls into: triangles that share a vertex, or a place, a UV1 and much the same normal. Their shape comes from the mesh and their place from the bake, which gives each whole texels
  of its own, two texels from the next, sized along U and V by what it measures in the world, so a stretched cube has square texels. UV1 therefore needs no margins, and may be shared by stretched copies of a mesh.
  Charts closer than a texel would share one and pass light between faces that may be metres apart. A renderer with fewer than 4 × 4 texels reads probes instead.
- **A chart through an opening** that is one texel across, such as a door's reveal, gets two, one for each room.
- **Nothing crosses a chart:** a pixel without a texel of its own copies the nearest in its chart, in a straight line, and one under geometry the nearest that sees it. Where none sees it, it shows the nearest but takes no
  direct light for it.
- **A chart whose texels are all buried,** such as a board behind logs, seen through the gaps between them, shows the nearest texel in the world within four texels' reach that faces much the same way and can be seen
  from there. It sends no light.
- **Seams:** where two charts run on in one plane, the pixels around each copy the other's texels, so that the light has no edge there.
- **The places reach the shader as UV1,** URP's channel for light maps, in a vertex stream per renderer (`additionalVertexStreams`), as renderers that share a mesh differ. In the Editor the streams are on only while something
  renders, so that no scene is saved with them. Static batching drops them: such a renderer is warned of and keeps URP's ambient light.
- **The bake never cuts a mesh.** Cutting at rooms was first planned for it, with generated meshes swapped in for rendering and out for saving.
  Surfaces shared by rooms are too rare to be worth that: the bake warns of them, and **Cut At Rooms** splits those the user chooses, for
  good, into ordinary objects.
- **Texel size:** the rooms' for a receiver with any face in a room, the exterior's for one with none. A face counts as in a room only where someone in the room could see it, so ground that runs on under the rooms' own floors is outdoors, whatever the
  rooms' boxes hold. A piece of a cut surface keeps
  the rooms' outdoors too, unless it is so large that the exterior's saves 5,000 texels: large texels miss faces narrower than themselves.
- **What nobody can see gets a texel a chart,** whatever it measures: the underside of the ground, or a ceiling's upper side below it. No ray from such a chart reaches the sky above the horizon or passes through a place where someone's eyes
  could be, 30 cm or more over a surface that faces up, and no part of it faces a room. A flat roof sees the sky, and eaves see the space over the ground, so both keep their texels. Ground the bake does not know, such as a Terrain, leaves the eaves over it with a texel each: coarse,
  but lit, which is why such charts are not left out.
- **Per texel:** the triangles overlapping it in UV space, found by conservative rasterisation and clipped to its edges
  (Barringer, part 2); their area, which turns direct light into irradiance; up to four sample points spread over the
  clipped polygons by area; its normal; its albedo, the material's base colour times its base map's mean colour, clamped to
  0.95 (Baked GI's, so that Procedural Materials' surfaces bounce their mean colour, also before their textures are ready);
  and its emission.
- **Buried and split texels** follow Precomputed Radiosity's rules: a sample point whose rays mostly hit back faces is
  dropped; a texel partly in sight (above) keeps only its points there, so that a wall reaching on down past a raised floor is not black at its foot; a texel with sample points on both sides of a thin wall keeps the side holding more of its area, where points down a crack, whose rays nearly all end within 5 cm, do not count; its neighbours
  are those on its own side of anything standing on the surface (their nearest sample points see each other 2 cm above it).
  The bake also notes which of a split or partly buried texel's 4 × 4 parts lie across (each subsample that does not see
  its nearest kept sample point), so that direct light landing there goes to the texels across. Its other side, a strip
  up to a texel wide, still shows its light and its bounce gathers for its own side only. A surface that ends where the wall
  stands has none.

### Geometry that suits it

What keeps the light clean and the texels few, for whoever builds the level. **Check Geometry** on the volume, and every bake, lists the
surfaces that show light from another room or take the rooms' small texels outdoors. It only warns: the bake never changes geometry.
Light shows through a wall because the light texture is read with a bilinear filter, which blends texels side by side whatever stands
between them: on a floor running on under a wall thinner than about two texels.

**Cut At Rooms** mends such a surface: an object per room and one for the rest, cut along the walls' inner sides and the openings' planes.
The faces are cut, not a solid, so together they are the same surface, and a pattern laid over them runs on. The strips
under the walls are kept, as Procedural Materials joins what touches. The original stays below them, switched off, for its colliders and to be restored.

- **Each room its own floor and ceiling,** ending where its walls stand, and a threshold ending at the opening's plane: no
  texel then straddles a wall's foot (above), and a chart ends where the room does.
- **Walls as closed solids with thickness,** their corners overlapping, no cracks. A single-sided wall seen from behind is
  the inside of something: the texels beside it on that side mostly see back faces and are dropped as buried. A crack
  narrower than a texel still lets light through, onto texels that share it with their neighbours.
- **Sizes in whole texels:** rooms, walls and openings in multiples of the texel size (25 cm), so that flat charts hold
  whole texels at their own size.
- **Flat faces with hard edges** at corners: neighbouring texels whose normals differ by more than about 25° share
  nothing.
- **Few texels and few static triangles:** the texels set the bake, the data and the gather; the static triangles set
  each light's drawing, six times for a point light. Trim, log walls and furniture are Projected, with a coarse proxy
  where they must block or hold light; the exterior has its own, larger texel size.
- **The outside as a mesh of its own:** a receiver none of whose faces looks into a room takes the exterior's texel size,
  though its bounds hold the rooms; the outside of walls, roof and floor in the rooms' own meshes takes the rooms'. The
  starter kit's Room Generator builds rooms this way: each room its own floor, walls, ceiling and Outside.

### Projected receivers

Not built: thin trim holds 4 % of Playground's texels, 17 % with its log and timber walls, too few to pay (performance log, 2026-12-21). The idea: a renderer marked **Projected** (thin trim, the rounded logs of a log wall, small furniture) gets no texels. Its vertices
take the UV of the nearest receiver texel of its room along their normal, in a second UV stream
(`MeshRenderer.additionalVertexStreams`, as Traced Surface GI's remapped UV1). It still blocks light, as a probe reader does,
unless a proxy stands in for it: a coarse static renderer that is never drawn (`Renderer.forceRenderingOff`), such as a flat
wall in place of the logs, which then blocks and holds the light instead. This is Barringer's single radiosity mesh with the
detail projected into it, and Enlighten's detail meshes.

## Senders: a pyramid per chart

Level 0 is the texel. Each level above merges 2 × 2 nodes of the one below, up to the chart's size: 25 cm, 50 cm, 1 m, 2 m,
4 m, 8 m at 25 cm texels. A node's outgoing light is the area-weighted mean of its texels' (Barringer filters radiance,
weighted by the texels' areas). The runtime rebuilds the pyramid at every update.

**A node is a sender only if its texels see each other:** all in one room, and on one side of anything standing on the
surface (each pair of neighbouring texels' sample points see each other 2 cm above it, the rule Precomputed Radiosity's
clusters use). A floor running under a wall, or under a fireplace's jambs, so splits at the wall's foot. A node that fails
is no sender; a sample filtered to it goes to its valid children. This is the rule that stopped the prototype hierarchy
leaking.

## Rays

- **How many:** 4,096 per texel by default (Barringer's figures use 6,400), from the sample points, cosine-weighted, by
  correlated multi-jittered sampling over sample points and directions. Every texel of one plane shoots the same pattern, so
  neighbours make the same errors and their light differs smoothly: a pattern of its own per texel left blotches between
  neighbours that more rays hardly reduced. The risk is a gentle band where a whole wall misses something thin the same way;
  none showed in the Rooms sample.
- **On the GPU,** against the static triangles, with a bounding volume hierarchy built on the CPU, as Baked GI's bake does:
  its `GpuBvh.cs` and `BakedGiTrace.hlsl` are the starting point, copied, not referenced. A ray leaves its surface by an
  offset scaled to its origin's magnitude (Wächter and Binder), so the bake works relative to the volume's centre: 5 km from
  the world's origin the offset would be 12 cm, more than a wall. Slices of rays are sized by their time, about 100 ms each,
  so that Windows never resets the GPU, and the CPU traces where there is no GPU, with the same rays.
- **In the Editor's updates.** A bake is a job stepped once an Editor update: the scene read on the main thread, the
  texels and the pyramid built on worker threads, each slice dispatched to the GPU and its results read back over the next
  frames, and finished on worker threads while the GPU takes the next. The CPU's work uses half its cores. A bake run in one
  call kept every slice's readback memory until the call ended, half a gigabyte a bake of the Rooms sample, and a run of
  such bakes used up the laptop's GPU memory and lost the device: Unity frees those buffers between frames.
- **Filtered on the GPU too.** The GPU works out each hit's texel, level and weights (see the next section) and merges a
  texel's hits into candidate links, so that only those come back to the CPU, as packed words: a group of threads per
  texel, its candidates in a table of 2,048 in shared memory, their weights in fixed point so that they add up to the same
  sums in any order, with its sky per opening path, its visibility map and how its rays ended. The CPU sorts the
  candidates, merges them and holds them to the budget. Baked GI read Playground's light back as floats, 2.8 GB of them,
  and repacking them took most of its 125 s bake; read as its own packed words it was 0.8 GB and 69 s, and floats under
  2⁻¹⁴ had come back wrong.
  A texel with more than 2,048 candidates, or sky through more than seven pairs of openings, has no room for them there, and the CPU traces it again: in Playground 2,767 of 20,914 texels, 6 s of its 42 s bake.
- **Hits:** a front face of a receiver names its chart and texel through UV1 at the hit. A hit on a texel that lost sample
  points must see one of them, else takes the nearest texel it sees, else nothing (Precomputed Radiosity's rule). A back
  face ends the ray dark and counts toward the buried test. A probe reader or a projected renderer ends the ray without a
  link.
- **Escapes** add to the texel's sky visibility.
- **Openings:** a ray that crosses an opening's rectangle records it, as above.
- **What sees more than its table holds** (2,048 candidates a texel, all that a thread group's shared memory has room for) is traced again on the GPU, four times over, each time keeping the candidates of a quarter
  of the keys, and in sixteen parts if that overflows too; only what is left, or sees the sky through more than seven pairs of openings, is traced on the CPU.
- **Burst** compiles the CPU's share where the time goes: tracing single rays (buried points, probes) and merging the links. The Editor's Debug code mode, which many work in, does not slow it.
- **Repeatable:** the same scene bakes to the same bytes, which every comparison depends on. Renderers are
  taken in hierarchy order, sample patterns are seeded by a hash of the texel's plane, and every sum is taken in a fixed
  order. Threads that run at the same time may fill a table in any order, but not decide by it what is kept: a table that is full drops nothing, its texel is traced again.
  Baked GI's bakes differed until three faults were fixed, each a rule here: every GPU buffer is cleared before it
  is read (an earlier pass's memory had added light); a slice of work may follow the frame time, but results may not
  (each ray writes its own slot, and its filtering is merged in texel order); and lights are ordered by name and place,
  never as Unity returns them. Charts are cut in the order of where the rooms stand, not of the room list, and coordinates
  are taken relative to the volume, so that a room kilometres from the origin clips as one beside it does.

## Filtering rays into links

Each hit is a sample worth 1/N of the texel's view. It goes into the pyramid at the level whose size matches how densely the
texel's rays land there. Barringer's formulas are in images; ours are derived the same way:

```
ω = π / (N · max(cos θ, 0.1))     solid angle per ray at angle θ from the texel's normal (cosine-weighted rays)
a = ω · t² / |d · n_hit|          area per ray on the hit surface, t the ray's length, d its direction
r = s · √(a / π)                  filter radius; s, the smoothing, plays the part of his density
r ≤ t · cos θ / max(|n_hit × n_texel|, 0.05)    the footprint stays in front of the receiving texel's plane
L = log2(2 · r · k)               level, k the hit triangle's texels per metre (its UV's largest rate of change)
```

- **Overlapping levels:** the sample's weight is split between levels ⌊L⌋ and ⌊L⌋ + 1 by the fraction of L, so that a link
  does not jump a level between neighbouring texels.
- **Bilinear within a level:** the sample is split over the four nearest nodes that are valid in the hit's chart, instead of
  going to the nearest (from Barringer's list).
- **Merges** (also from his list): links to all four children of a node, with weights in proportion to the children's areas
  within 10 %, become one link to the node. That is exact whatever the light, as a node sends its children's area-weighted
  mean. A link to a node whose four children are all linked is pushed down into them by area.
- **Budget:** at most 64 links per texel, never more, as a Quest 3 must gather them every frame. Every texel inside the Rooms sample's
  rooms holds all 64; half of them doubles the error.
  Over the budget, the weakest links merge into their parents first. The strongest nearby links keep their level, so that a
  flashlight's bounce beside its spot is not averaged away (Precomputed Radiosity's lesson).
- **Units:** a weight is a fraction of the texel's cosine-weighted rays, so a texel surrounded by senders of outgoing light B
  receives B. Its links and its sky add up to at most 1.

### Shared links

Barringer's part 3: links whose weights vary little across a group of texels, gathered once for the group. Counted on the Rooms
sample's bake and not built: 2 × 2 groups sharing what varies by less than 20 % save 9.5 % of the links, and the slots a gather walks
become more. The budget coarsens each texel's weakest links by itself, so neighbours see the same wall through different nodes.
Coarsening a group together, for one list of nodes with a weight per texel, would save hardly more than a link in one word (performance log, 2026-12-21).

## Sky

Per texel, the bake integrates the escaping rays against the four non-negative patterns 1, 1 + x, 1 + y and 1 + z, as Traced
Surface GI and Baked GI do: four halves. Rays that escape through openings go into a short list per opening path instead,
which the openings' openness scales at runtime; shut, they read the door's leaf, as marked links do, by a link
to a node that sends nothing, added when the data is loaded. As built, a
kernel takes each texel's list away from its sky by how far its doors are shut, when a door moves, and the gather reads the
result. The gather weighs them
with URP's ambient probe as it is, so the sky's light follows Dynamic Sky's day and night ([Slow changes](#slow-changes)).

## Probes

For moving objects, and renderers too small for texels. Each room has sites on a 1 m grid inside its boxes, in the middle along a side shorter than that; outdoors there are some before each opening that leads there,
three rows a metre apart, in as many columns as the opening is metres wide and one more on either side. A site whose
rays mostly hit back faces is inside something and dropped. A site traces 2,048 rays over the whole sphere. Its hits are
filtered into links as a texel's are, and each link keeps the mean of its rays' directions (octahedral, with its length),
so that its gather projects into SH L1. The mean is carried through the merges and the budget with the weight, so that the
links together keep the view's own mean: taken afresh from the candidates under each link, a corner site in a room
glowing evenly read an L1 of 7 % of its L0. Its sky is the four patterns, as for texels, but for what it sees through openings, which are links to
no node with the openings they cross, so that a door shuts the sky out of the probes too. A site's light is gathered on the GPU after each bounce, while any object reads it;
and what of it came through each opening that the site sees once more by itself, without the light of its door's leaf, from the same links, which lie in order of the opening. As
Precomputed Radiosity's probes do, each site also keeps a map over the sphere of how far it sees (16 × 16 cells, 256 bytes),
so that a reader can skip a site with a wall between them.

## Light sources

One light map, Barringer's: each update gathers a bounce from the last, so the light of every source is in it together, and
a change of any source reaches the light over the updates that follow, as light does, the first bounce at once and each
higher one an update later.

| Source | Kept | A change |
| --- | --- | --- |
| A light (point, spot or directional) with an Indirect Multiplier above 0 | its direct light, drawn in white when it is added and after it moves | a switch, dimming, flicker or new colour changes only the colour its kept light is summed in |
| The sky | nothing: the gather reads URP's ambient probe, L0 + 1.5 L1 · direction, against each texel's escaped share and directions | a new ambient probe |
| Glowing surfaces | their emission, in the baked data; a group of them (`TexelLinkedGiEmission`: embers, a lampshade) with its scale | a new scale |

- **Bounced again** after any change of more than 1 % (a colour, the sky, a scale), a switch, or a light that moved, until
  it settles (The update, Settling). A switched light so fades in and out by its own
  bounces, and a flickering one keeps the bounce working. In Play mode a sun, a moon and the sky, which change slowly, bounce once a step instead ([Slow changes](#slow-changes)).
- **A flicker need not bounce:** a candle's is too small and quick to be missed in its indirect light. `TexelLinkedGiSteadyLight` beside a light gives the bounce a fixed
  intensity, the flicker's mean, so that a flame computes nothing while it burns; a switch or a move is bounced as ever. It is set by hand, as a change of intensity does not say whether it is
  a flicker or a dimmer.
- **Memory:** per light, its direct light per texel (16 bytes a texel), and twice that for a sun or a moon on its way; the light map, outgoing light per node and the
  summed direct light once.
- **Nothing baked of the light:** the runtime starts dark and bounces the light in over its first updates, as after any
  change: within 1 % in about 9 updates at an albedo of 0.6 (the missing share is about albedo^n). The bake holds only
  geometry: texels, links, rooms, emission.

## Direct light: drawn from each light

Barringer's injection, on the GPU. A light's direct light is drawn into a small target of texel IDs from the light's point of
view:

- a point light into six cube faces of 128 × 128, side by side in one target and drawn in one render pass, a spot light into one frustum of 128 × 128, a directional light into an
  orthographic view of the whole volume at two pixels or more to a texel of the rooms, at most 2,048 a side. The exterior's texels do not count where there is a room: their
  metre made the view too coarse for window trims and shelves, which got a whole pixel of sun or none;
- the static geometry is one mesh written by the bake, whose vertices carry their atlas coordinates. A front face writes its
  texel's ID; a back face writes none, so it blocks without receiving: a single-sided wall seen from outside must not light
  its inside;
- a door's leaf is drawn as a blocker at every angle, depth only, and a leaf that moves draws again the lights whose range
  reaches where it was or is, only there (below); window glass is not drawn;
- optionally, renderers on a chosen rendering layer (animals, the player's body) are drawn as blockers and shade the
  bounce, as Barringer wanted moving objects to do.

Each target pixel holds the light texture pixel it shows plus one, the light through it (the pixel's solid angle times URP's
range fade at its depth and the spot's cone, as URP's Lit attenuates a light, for a light of unit intensity), the area it
covers, and where in its light texture pixel it lands. A compute pass adds each pixel's light to the texels, in fixed point
with atomic adds:

- at the texels' own size it is split bilinearly among the four light texture pixels around where it lands, as the bake
  splits a ray's hit, so that a texel's share changes smoothly as a light moves, not by whole pixels. Only texels on the
  same side of anything standing on the surface share it, and light landing on a split texel's other side goes to the
  texels there (Texels, Buried and split texels): no light crosses the foot of a wall;
- where a pixel covers more than a texel (far from the light), its light goes to the pyramid node of its footprint and is
  spread over that node's texels by area (Barringer, part 2).

Divided by the texel's area it is irradiance (part 1), times the light's colour and intensity. Every pixel's light lands
somewhere, so the total does not change as a light moves across texel edges (under 1 % over a hundred positions), and
128 × 128 is enough: Barringer compared it with 2,048 × 2,048 and found the bounce hardly differed. On a plane it is within
2 % of URP's light at each texel's centre.

A light is drawn when it is added and after it moves: every update for a moving flashlight (one face), every 2° for the
sun, ahead of its way ([Slow changes](#slow-changes)), never for a light that only flickers. A light that is off is drawn once it is switched on, if it is new or moved
meanwhile or a door moved in its reach.

**What a view draws.** The mesh is cut into at most about 64 blocks of triangles that lie together, in a tree. A view draws the blocks that reach into it, or into the part of it drawn
again, and leaves out those beyond the light's range, which take no light and hide only what takes none. The result is the same to the last bit. Not by rooms: one room can hold most
of the triangles, as Playground's cabin does, where a candle with a range of 2.5 m reaches a sixth of them. It saves most of a lamp's drawing on a PC, and about a quarter of it on Quest 3.

**Where a leaf moves.** A light keeps its flux, as scattered, from all of its views but the part that shows the box a door's leaf moves in. While the
door swings, only that part is drawn and scattered again, on top of what is kept. The flux is summed in whole numbers, so the result is the same to the last
bit as drawing the light whole. The box grows with the leaf, a quarter of the leaf's size ahead, so a door's first swing draws its lights whole a few times,
and later swings do not; a light that moves starts over. Lights are not left out by the rooms they stand in: that would lean on every gap being a stated
opening, and in Playground's cabin, the dearest case, all of them stand in the door's own room.

This replaces Precomputed Radiosity's visibility maps, which take 512 bytes a texel, are soft over their 9° cells and are
read at the texel's centre, so that a narrow beam lights a texel or not as it moves. It needs no shadow maps. The direct
light the player sees is still URP's, per pixel, with its own shadows.

## The update

All GPU work runs in one command buffer before the first camera renders (`RenderPipelineManager.beginContextRendering`), once
a frame for both eyes, and only when there is work: a frame in which nothing changed dispatches nothing. Cameras that render by
request, as auto exposure's metering and reflection probes, come in contexts of their own: the frame's first context updates the light
for all of them. In Edit mode and while paused each context does, as no frames pass there.

**Which rooms** (Barringer's visible modules and their inputs): while the light is bounced, it gathers every update in the
rooms the camera sees (its own, and those it sees through open openings in its frustum, for both eyes) and in their input
rooms, and every fourth update elsewhere, staggered so that updates cost alike. A room out of view is so never stale when
the player opens its door. Once the rooms gathered every update have settled, the others gather every update too: at a
quarter of the rate to the end they would prolong the bounce fourfold, with the settled rooms gathered all the while. Which
rooms a camera sees is found from room to room through the openings in its frustum that are not shut; walls are not tested, so
it may take a room too many. The first context's camera can see less than the player's, so the rooms seen in the frame before count as
seen too. In a house whose rooms all light each other, most rooms are an input of one in view: on the
Rooms sample 55 to 100 % of the texels gather in an update, and the saving is within the noise. A budget of link reads and drawn faces per frame is added only if the measured costs show a
frame's work spiking.

**An update:**

```
direct        each light's kept direct light times its colour, summed again when one changed or was drawn again
outgoing[t] = emission[t] · scale[group] + albedo[t] · (direct[t] + incoming[t])     incoming from the last update
pyramid       outgoing per node, area-weighted, level by level
incoming[t] = the sky through its escaped rays + sum over its links of weight · outgoing[node],
              the marked ones read through the openings
```

As in Precomputed Radiosity, outgoing is worked out before the gather, so that the first bounce is current and each higher
one follows an update later.

**Settling.** Per room, the largest change of a texel's incoming light in its last gather is reduced on the GPU and read back
asynchronously, with the room's mean; a room under 0.5 % of its mean for two gathers in a row has settled, and once all have the
bounce stops, after at most 64 updates. The answer arrives a few frames late, which costs a few updates more. A light
switched off fades by the same share of what is left for ever, so the mean counts as at least 1 % of the brightest the room
has been since the light last settled. A change of a texel by less than 1/512 of its own light counts as none: bright texels that
light each other can flip by the last bit of the halves they are stored in for ever, which in a dim room is more than 0.5 % of its mean.

**The light texture** is written by the gather, then its padding, each padding pixel copying one texel (as in Precomputed
Radiosity).

**Nothing allocated.** The update reuses its lists and allocates nothing per frame: single calls of Baked GI's compose took
2–15 ms now and then, which garbage collection would explain.

**On Quest and WebGPU:** dispatch before the first render pass, so that no tiled pass is split; as few dispatches as
possible, as each has a fixed cost on a tiled GPU; light stored as halves and summed in 32 bits; links stored per 8 × 8
tile of texels, slot by slot, so that a wave reads neighbouring words; at most eight storage buffers per kernel, WebGPU's
default limit (Traced Surface GI exceeds it and does not run there).

### Slow changes

A lamp's light bounces an update at a time until it settles, which takes a quarter of a second or so and looks as light should. A sun's
showed as pulses: drawn again every 0.5°, bounced until it settled, then a rest, all the time in a day of 5 minutes. And each drawing
landed a little too high or too low, as a window is only 40 to 60 pixels of the sun's view: Playground's rooms went up and down by 3 to 4 % from
one to the next, single spots by 20 to 50 %. So what changes slowly, the sun and the moon on their way, their colours and the sky, glides
(`TexelLinkedGiSlow.cs`, `TexelLinkedGiTurning`):

- **The sun is drawn ahead of its way,** where it will be in 2°, and its light is mixed of that drawing and the one behind it, by how far it has come.
  The light goes on evenly at any speed of the clock and stands still with it, and is as near to the light of a sun drawn where it stands as a drawing every half a degree was. That makes 180 drawings a day in place of 720.
- **In steps too small to see, a bounce each:** every tenth of a degree of the sun's way, or half a percent of its colour or the sky's, the lights are
  summed again and the light is bounced once, in all rooms, for everything that has changed by then. What one bounce leaves over the next one brings. Once no more
  comes for twice as long as from one step to the next (30 to 300 updates), the light bounces until it settles.
- **What changes at once is answered at once,** an update a bounce, as before: a lamp, a door, a sun that has turned by more than 5° or a colour or sky that
  changed by more than a quarter, as when a script sets the time. While slow changes come, the light never settles, so such a change bounces for 16
  updates, by when all but a hundredth or so of it is there.
- **A door that swings** is drawn anew in both of the sun's drawings, only where the leaf is, so that the sun goes on as if nothing had moved. Going over to one drawing meanwhile would cost less, and
  make the daylight step by 2 % in every room whenever a door moves anywhere.
- **Nothing glides where no frames pass,** as in Edit mode: a view is all the time there is to show a change in.

What can be seen is a step of about 1 % in a whole wall, half of that in a headset, and a steady change far less than one that starts and stops. So the measure is
how much a room's light changes within a tenth of a second beyond its course over a second. In Playground that is 0.2 to 2 % in the worst of the rooms, from up to 6 % by day and 50 % at dusk
([performance log](performance.md), 2026-12-25). Dusk and dawn are also the work of the sky, whose own light came in bursts ([Dynamic Sky's design](../dynamic-sky/design.md), Ambient light).

Drawn 2° ahead, the light is as near to the sun's own as it was; at 4° the evening is worse (the same entry). Mirror's Edge Catalyst found the same fault in its day and mended it alike,
solving the light ahead of the clock and blending (Fabien Christin, GDC 2016).

## Moving objects

What has no texels takes its light from the probes: moving objects, skinned ones too, and static ones without lightmap UVs or too small for
texels, with `Texel Linked GI/Lit`. The scene is searched for new and destroyed ones every 30 frames.

**From the room it stands in.** That is the room its bounds' centre, or its Anchor Override, is in; within a wall's thickness, the one on its side of the opening there. When it has moved,
the CPU finds the sites that count for it, about ten: the nearest most, halved every 40 cm, and hardly those whose map shows a wall between them. The GPU adds
these up whenever the light changes. (Until 2026-12-24 it weighed every site of the room for every object at every bounce, which cost as much as the gather on some GPUs.)

**And from beyond an opening, on the sides that face it.** Each side of an object takes the light of the room it faces. It looks through the openings of one wall, those that fill most of its view, and through all of them
together, as the two halves of a wide doorway are seen as one:

- **How much of a surface's view they fill,** by where the surface faces, is worked out from each opening's rectangle as seen from the object (its solid angle, and Lambert's formula). The shader mixes the
  light of two probes by that, at each pixel's normal: that of the room, and that from beyond. It gets it as two cosines that reach past their horizon, one for the openings to the left of their middle and one for those to the
  right: as a single one, a door on one side and a window on the other hid each other from the sides that face along the wall. Such a cosine is exact in an opening, where each side sees its own half, and far away from it, and at
  most a tenth of the view off between them, as a doorway is no round hole.
- **How bright it is beyond** the sites near the object tell, each by what it sees through the opening, and which way that light leans, as a sky over dark ground does. Where one of them stands behind the opening's wall, as outdoors round a corner, the site
  that sees most of the opening tells in its place. What lies to the left has its brightness and what lies to the right its own, so that of two openings neither lends its light to the other. In an open opening it is the other room's own light: the object goes
  over to that from where the opening fills half of the view of a side that faces it, so that nothing changes as it passes the wall's middle.
- **A site too far from an opening** to have a probe for it, as it fills less than half a hundredth of its view, has the few rays that came through that in its own. That much is a part of the room's light, and only what the object sees more of it is told of. Where
  no ray came through, something may hide the opening, a partition say, and an object that sees it as small is told of nothing. Of a hole too small for every site of the room, the room beyond tells by itself.
- **A door's leaf is a part of its wall,** and its light a part of the room's, however far the door stands open. As far as it does, so much of the light comes through. In the doorway itself one is past the leaf: from half open on all of the
  view there is of the room beyond, or an object carried through a door that still swings would change at the wall's middle.
- **An opening in another wall is a part of the room's light,** as bright as the same sites tell, but by how large it is to the object and from where that sees it. Taken as they see it, a lit doorway made a thing outdoors at night brighter again as that went
  away from it, where one of them stood nearer to the doorway. A wall whose openings together fill less than a hundredth of the view goes over to this too.
- **The room's own light** is then what comes past the openings, as if the wall went on there.
- **Nothing comes or goes with a step.** Which wall's openings count goes by how much they fill, times how far one gets through them. Where that is as much for two walls, those of neither are told apart from the room's light. So a door that swings open takes
  over from a window little by little.

An object that stands still is worked out again while a door moves that it sees, or that a site sees whose light it takes. What it sees and which sites count are kept until it moves.

**Outdoors** an object takes the light of the sites before the openings within a metre of one that sees it, and then more and more URP's ambient light. From two metres on, round the corner and on the roof its own light is only that, as
everything outdoors has it: the open sky's and an open, sunlit ground's, whatever stands round it. What comes from the openings is added to it wherever it stands: from where those of a wall fill a hundredth of a side's view it fades, and at half of that it ends, some ten
metres from a doorway a metre wide and fifteen from one of two.

Until 2026-12-24 an object took both rooms' light on all of its sides alike, half each at the opening's plane and its own room's alone from half a metre on, and a thing carried through a cellar's open door by day
glowed. In Playground its side turned to the cellar, 25 cm inside, got 1,720 nits where 33 arrive, and now gets 8; just outside it got 4,240 where 73 arrive, and now 89. A window's light and a lit room's at night go
the same way ([performance log](performance.md), 2026-12-25).

The shader finds a reader's light by the renderer's user value (`SetShaderUserValue`), past those of the renderers with texels, which keeps the SRP Batcher, and
reconstructs each probe with Geomerics' non-linear L1 (Baked GI's), which never goes below zero. Door leaves take the light of the wall round
their doorway instead (Rooms and openings). Any other shader keeps URP's ambient probe.

Moving objects neither block nor bounce the GI, except as optional blockers of direct light; occluders on them shade the
surfaces near them (see [Ambient occlusion](#ambient-occlusion)).

## Reading the light

- **Filter Light** (a volume setting, on by default): after each gather, a pass blends each texel's light with its
  neighbours' for showing, 4 for itself, 2 a side, 1 a corner, only those the bake found on its own chart and side, facing as
  it does and in sight of it. Neighbours whose 64 links were coarsened differently disagree, and showed as blotches; the
  filter evens them out, and nothing crosses a corner or a wall's foot. The bounce gathers from the light unfiltered, so the
  blur does not grow with each bounce. It costs one pass of 9 reads a texel while the light changes, and none once settled.
- **`Texel Linked GI/Lit`** is a copy of URP Lit 17.7 with its changes marked `Texel Linked GI`, like the other GI packages' copies:
  `InitializeBakedGI` and `TransformLightmapUV` replaced, `LIGHTMAP_ON` defined under the package's keyword, UV1 read as
  atlas coordinates (see [Texels](#texels)). One bilinear fetch a pixel, as for a baked light map.
- **Unity's lightmap slot:** other shaders read the light as a lightmap: URP Lit, Shader Graph and any shader that supports lightmaps. Each loaded
  volume shares its light texture with Unity as a `Texture2D` with no copy (`CreateExternalTexture`), adds it to `LightmapSettings.lightmaps`
  after the scene's own, and sets each receiver's lightmap index and its rect as its scale and offset; all of it is taken back when the volume
  unloads, and none of it is saved with the scene. With no lightmaps of the scene's own the light is read non-directionally; otherwise a neutral
  direction texture leaves it as it is where the scene asks for directional lightmaps. A player that loads a scene additively appends an empty lightmap
  and moves the scene's renderers to it after the volume has set them, which the Editor does not: the volume puts them back in the first frame after a
  scene load, and only then, so game code may take a renderer off its lightmap. Read so, URP Lit gives Texel Linked GI/Lit's light within 0.02 %, and a
  Shader Graph Lit material within 1 %, in players on Windows (Direct3D 12), Quest 3 (Vulkan) and the web (WebGPU).
  The build needs lightmap encoding High, as the texture holds light as it is, and Lightmap Modes that keep Baked Non-Directional, and no other mode, as
  each one multiplies the lit shaders' variants; the volume's inspector says so and sets them. What only the copy does: contact occlusion, Reflections Follow Light, edge pixels kept in their
  triangle, and the probes' light for renderers without texels.
- **Edge pixels stay inside their triangle:** the position, the normal and the light texture's UV are taken there. Otherwise MSAA
  shades a partly covered pixel outside its triangle, where it reads the next chart or the wall behind: white specks in a dark room.
  On Vulkan the point is moved to the middle of the samples the triangle covers (`TexelLinkedGiEdgePixels`); elsewhere the values
  are interpolated as `centroid`, which shows the same but on a Quest 3 cost 3 to 4 ms a frame, however few values used it. Baked GI does likewise.
  Specular anti-aliasing is no help here: the specks are not highlights.
- **Reflections Follow Light** (a volume setting, on by default): the environment reflection is scaled by the light received
  against the reflection probes' own from that direction, as in Baked GI and Precomputed Radiosity. Without it, closed rooms
  mirror the sky. It costs a probe sample a pixel, to be measured on Quest: Baked GI's Editor renders with it on and off
  overlapped. If it costs, its denominator can come from the ambient probe's SH where no local reflection probe applies,
  keeping the exact read near local probes (an option open in the rendering plan for Baked GI too).
  The reflection is also held to what the surface can reflect of the light it receives: the mean of it from a rough surface, up to
  1 / (a² (4 - 3a)) times that for a roughness a, so all but no limit on polished ones. A probe's blurred mips otherwise mix in what lies behind
  the surface: the wall around Playground's bright window showed the window itself as a grey, noisy sheen near its corners (2026-12-20).
- **Reflection probes** are Unity's, which the volume can render itself: see [Reflection probes](#reflection-probes).
- **Ambient occlusion** goes into the surface's occlusion: see [Ambient occlusion](#ambient-occlusion).
- **Procedural Materials:** its surfaces show generated textures on `Texel Linked GI/Lit`, or are drawn per pixel, sharp at any distance, and read the light through the lightmap slot. Their own shaders then hold reflections to the light received, as
  Reflections Follow Light does; contact occlusion and edge pixels are only this package's. What has no texels (`TexelLinkedGiVolume.HasTexels`), moving objects among it, needs this shader for its room's light, so it keeps the textures. No shaders made for this package are
  needed there. The demo's GI Selector has the choice, **Per Pixel Surfaces**, off by default.
  **Other shaders mirror the sky in closed rooms:** URP Lit and Shader Graph reflect the sky's probe, however dark the room, up to a hundred times brighter than its light. Give each room a reflection probe, or their materials little smoothness.

## Reflection probes

A probe baked to a file goes stale when the light changes, and Unity's Baked type runs its lightmapper too. In Play mode the volume
therefore renders probes itself (**Capture Reflection Probes**, on by default), after Traced Surface GI's: every enabled probe in its box of type **Custom** with
no cubemap gets one in memory, never saved. One with a cubemap of its own is left alone. Without a capture such a probe is empty and
polished metal near it black.

- **When.** A room's mean light, which the update reads back anyway, says when a picture is old: once it differs by more than 25 % from what it was then. It
  is followed over about a second, so that a flickering candle counts as its mean, and a picture waits until the light is steady, at most 5 s. Whatever changes a
  room's light is so covered with no list of causes: lamps, doors, the sky, a flashlight. Only the rooms that changed are rendered again. A sun that
  has turned by 15 degrees makes all old, for sunlit patches and shadows that moved. An object moved or a new material is not
  seen: `RecaptureReflectionProbes`.
- **Cost.** One probe at a time, a face a frame, at least 2 s between two of a probe: six frames with one small camera more. Dynamic Sky's Auto Exposure gives reflection
  cameras a fixed exposure. If Unity does not finish a capture in 5 s, the probe keeps its last picture and is tried again 10 s later, all faces at once. On Quest 3 a frame that renders a face takes 1.2 to 1.3 ms more GPU time, and a capture is about 8 frames ([performance log](performance.md), 2026-12-20).
- **Realtime Reflection Probes** has to be on in the project's quality level: Unity renders no probe without it, and says nothing. The volume says so once, and captures once it is on.
- **Everything is drawn,** whatever the probe's Dynamic Objects says: off, it leaves out what is not Reflection Probe Static, and Playground's cellar was missing from its own picture.
- **Not in Edit mode,** where Unity renders no face for a request while only the Scene view redraws.

## Ambient occlusion

The links already hold occlusion at the texels' scale: a texel in a corner or under a table gathers less light. What 25 cm
texels cannot show is finer: the dark line where a box meets the floor, or where two walls meet. Of the three parts below,
the first two are this package's; screen-space occlusion is URP's.

**Contact occlusion, baked:** Traced Surface GI's method, Baked GI's storage, and what Barringer's game uses for detail.

- **Traced at bake time:** 4 × 4 values per texel (about 6 cm), each the mean of the seen ones among its 2 × 2 of the
  texel's 8 × 8 subsamples. From each subsample, 256 cosine-weighted rays only as long as the **Occlusion Radius**, 12 cm by
  default; a hit at distance t blocks by 1 − t / radius. Short rays shade only what the texels miss: at a 25 cm radius,
  Traced Surface GI's corners showed broad grey bands, their occlusion counted twice.
- **Buried subsamples** (most of their rays on back faces) are left out, and a value with no seen subsample takes the mean
  of its nearest seen values. Kept black, buried points spread a heavy band onto one side of every corner (Traced Surface
  GI).
- **Stored in pages,** as Baked GI's: a page for each 8 × 8 block of the light texture that holds any occlusion, found
  through a table of a word per block; an open block takes none. The file holds a block per pixel with occlusion, and the
  volume cuts them into pages when it loads. Baked GI's Playground went from 64.9 MB dense to 6.7 MB,
  with the same image.
- **Read** per pixel with one table read and one bilinear fetch, raised to the **Occlusion Strength** (2 by default: open
  floor stays open, seams deepen), and lightened on bright surfaces, which bounce light back out of their own corners, by the
  GTAO paper's fit to multiple bounces (Jimenez and others), ρ being the albedo:

  ```
  a = 2.0404 ρ − 0.3324,   b = −4.7951 ρ + 0.6417,   c = 2.7552 ρ + 0.6903
  ao' = max(ao, ((ao · a + b) · ao + c) · ao)
  ```

- **Applied** as the surface's occlusion, multiplied with the material's occlusion map, so that URP's Lit darkens the
  indirect light and its reflection by it. **Occlusion On Direct Light** (0.5 by default) darkens the lights' direct light
  too, as URP's SSAO does by its Direct Lighting Strength: where a lamp lights a table leg, the bounce is too small a part of
  what shows for contact shading to read. The Lit copy wraps URP's `MainLightShadow` and `AdditionalLightShadow` for it, as
  Traced Surface GI's and Baked GI's copies do.
- Probe readers have no texels and take none of it.

**Occluders on moving objects.** Not built. Baked occlusion knows nothing of an animal on the floor. A `TexelLinkedGiOccluder` gives a
moving object a capsule or a few spheres. Each frame the volume puts the occluders nearest the camera, at most 16, in a small
buffer, and sets a bit in the user value of the renderers within their reach, so that every other renderer pays only a
uniform branch. A sphere of radius r at distance d, at an angle φ from the surface's normal, fills (r / d)² · cos φ of a
pixel's view while wholly above the surface; a capsule counts as a sphere at the nearest point of its segment. That share
darkens the indirect light out to three radii, with no temporal filter, so it holds steady in VR. Built after the rest, and
kept only if it pays.

**Screen-space occlusion is URP's.** URP 17.7's Screen Space Ambient Occlusion renderer feature, whose volume override's Mode
is GTAO by default, works with the Lit copy unchanged and shades moving objects too. URP takes the smaller of its occlusion
and the surface's (`CreateAmbientOcclusionFactor`), so with both on, a corner is not darkened twice. On desktop it can be
used as wanted. On Quest it is unmeasured, and doubtful: a full-screen pass per eye that needs the depth texture written out
of tile memory, and a temporal filter that needs motion vectors and may ghost as the head moves. Neither of the demo's
renderers uses it now.

## Baked data

`<Volume>.texellinkedgi.bytes` next to the scene, in Git LFS, packed with deflate behind a header with its version and lengths, as
Baked GI's. It is held in sections per room, each with a hash of what it depends on (its geometry, its boxes, every opening with its depth, and the
settings). The colours of its materials are kept beside it and compared, allowing 0.002 and 2 %, as a texture's mean colour differs a little between
build targets: compared exactly, every room had changed after a switch to Android. They are compared only while the volume is active: while it is off, another lighting
solution may show the renderers with materials of its own, which is also why it cannot be baked then. The hashes only say that a bake is out of date. Baking only the changed rooms (Bake Changes) was dropped: rooms see each other through their openings,
so a change in one of Playground's means baking 72 to 100 % of the texels again, and a whole bake takes about 12 s. Identical
rooms with identical surroundings could share a section (Barringer's reuse): not planned for the cabin.

| Data | Format | Bytes |
| --- | --- | --- |
| Per texel | position, octahedral normal, area, albedo, emission, sky patterns, where its links start | about 40 |
| Link | sender node (32 bits), weight (unorm16), the openings its rays crossed (two of 8 bits) | 8 |
| Per node | four children, each with its share of the area | 32 |
| Probe link | as a link, and the mean of its rays' directions (octahedral, 2 × 12 bits, and its length) | 12 |
| Probe site | position and room, sky patterns, map of how far it sees, and per opening it sees 16 bytes: its links through it and how it sees it | about 330 |
| Per receiver's vertex | its place in the light texture | 8 |
| Per room | its first texel (texels lie in order of room), and a bit per room its texels link to | 4 + a bit a room |

Links are stored per block of 64 texels, slot by slot (the block's first slot and slot count, then slot k of each texel
in turn), so that a GPU wave reads them side by side; a texel with fewer links than the block's most pads with zero
weights. Neighbouring texels' lists are alike, which is where deflate gains. As built the links are one array for
the volume and a node is a 32-bit index; sections per room with 16-bit nodes and delta coding per tile, 4 bytes a link,
were planned for baking a room again on its own.

What Baked GI's optimization work settled for its own bake file:

- **A web player** inflates the file with the package's own C# decompressor, a copy of Baked GI's: in a release web build `DeflateStream` stops
  the player with a WebAssembly trap.
- **Deflate,** not Brotli: Playground's bake packs from 86 to 8.5 MB in 1.5 s and unpacks in 0.14 s. Brotli's best is a
  third smaller but takes two minutes to pack, and a predictor on the light triples the time to unpack.
- **Publishing:** a bake's inputs are captured when it starts and checked again before anything is written; the file is
  written aside, checked and then put in place, so that a bake that fails keeps the last one.
- **Loading:** a player drops its decoded arrays once they are uploaded, but for the probe sites' places and maps, which it needs to find those near an object; and makes the light texture again from the file
  when it is lost. The Editor keeps decoded data across Play mode, which took Baked GI's Play mode entry from 3.7 to 1.2 s.

## Costs

What was expected before it was built, for about 45,000 texels; a cabin, a cellar and the exterior; its lamps, the sun,
the moon, the sky and a flashlight. What was measured is below the table. Playground came to 19,709 texels.

| | Expected |
| --- | --- |
| Bake | 184 million rays on the GPU in seconds, under 15 s in all (Precomputed Radiosity: 22.5 s on the CPU for a quarter of the rays; Baked GI: 69 s) |
| GPU memory | about 15–20 MB, of which the links 6–7 MB (Precomputed Radiosity: 36.6 MB for the same scene) |
| Nothing changing | nothing dispatched |
| The flashlight moving | one drawn face, then about half a million link reads over its rooms: 0.3–0.6 ms on Quest 3 |
| A door swinging | within the budget, about 1 ms a frame, the light settling a few frames after |
| Per pixel | one bilinear fetch for the light; a table read and a fetch for contact occlusion; a probe sample with Reflections Follow Light |

Measured on Quest 3 on the Rooms sample, 9,478 texels ([performance log](performance.md), 2026-12-18): nothing dispatched while nothing
changes, 0.44 ms while the flashlight moves, 0.28 ms while a lamp flickers, and 2.8 ms while a door swings, when it still drew every
light in reach whole. In Playground, 19,709 texels, a door swing takes 1.1 ms at the front door and 1.8 ms at the cabin's, 3.9 ms before (2026-12-19). 0.6 ms of the cabin's is one candle beside the door. Reading the light costs far more, 2.3 ms a frame in the pixel shader: the light 0.9 to 1.0 ms,
contact occlusion 0.9 to 1.2 ms and Reflections Follow Light 0.3 to 0.5 ms.

Measured on a PC (GTX 1080), the same scene: nothing dispatched while nothing changes, 0.28 ms while the flashlight moves, 0.15 ms while a
lamp flickers and 1.3 ms while a door swings (0.8 ms since only the part its leaf moves in is drawn); with four times the texels 0.58, 0.38 and 2.3 ms. The CPU takes 0.07 to 0.27 ms a frame.

For scale: Barringer's 8,000 texels took 2.3 ms on one core of an old laptop, 0.4 ms of it for the bounce. Precomputed
Radiosity's synthetic benchmark updated 40,960 texels with 64 links in 0.61 ms on a desktop integrated GPU. Baked GI's bake
of eight rooms in a row needs 128 passes, one per combination of the doors its rooms follow, and took 244 s; here one bake
covers every door.

## Limits

- Static geometry carries the light. Moving objects receive it and may block direct light, but neither block nor bounce the
  bounce, nor shade the surfaces near them.
- An object takes its light as it is at its middle: a long one through a doorway is lit alike at both ends. With another shader than
  `Texel Linked GI/Lit` it takes URP's ambient light, the sky's, however dark its room. Outdoors, but for the few metres before an opening, it does with any shader.
- A door's leaf shows to an object as coarsely as the walls of its room do: close before a door much darker than its wall, the side that faces it is up to a stop too light.
- Outdoors, an opening that no site near an object can see from where it stands is taken as if nothing hid it from the object: a lit window behind a wing of the house still lights a thing round that.
- An object does not know that an opening's own wall hides a part of it from the side. Some metres along the wall from a lit doorway at night, and round the corner from a window, it gets up to twice the faint light that arrives. A hole as deep as it is wide
  is as dim to it as the nearest site sees it.
- Where the few rays of the nearest site missed an opening that an object sees well, a side of it gets up to two fifths less of what comes through that, some metres away where it fills a hundredth of the view.
- Diffuse light only.
- A partly open door fades its light: the leaf's swing is not modelled. A link crosses at most two openings. About a
  hundredth of the light that passes an open door comes round it shut, by the texels of its reveal.
- A room holds at most 65,536 sender nodes.
- The light is as soft as the texels: 25 cm inside.
- A rebake after a change to static geometry, albedo, rooms or openings, of the whole volume.
- One volume; volumes do not exchange light.
- Materials with `Texel Linked GI/Lit` read the texels with contact occlusion and the rest; other shaders that read lightmaps read them as one. Only the copy
  gives the probes' light to renderers without texels.

## Package

| Part | What it is |
| --- | --- |
| `TexelLinkedGiVolume` | the box, its settings, Check Geometry and Bake, the baked asset; at runtime the scheduler and the GPU work |
| `TexelLinkedGiReflectionCaptures` | the reflection probes rendered in Play mode |
| `TexelLinkedGiRoom` | a room, as boxes of empty space |
| `TexelLinkedGiOpening` | a window, doorway or hatch; for a door, `Open` and its leaf's renderers |
| `TexelLinkedGiSteadyLight` | holds a flickering light's bounce at a fixed intensity |
| `TexelLinkedGiEmission` | a group of glowing renderers with a scale, to keep a fire's embers in step with its flicker |
| `TexelLinkedGiCut` | on the pieces of a surface split by Cut At Rooms: cut again, or restore |
| `Texel Linked GI/Lit` | the copy of URP Lit; `ShaderLibrary/TexelLinkedGiLit.hlsl` gives custom shaders the same read |
| `Runtime/Resources/TexelLinkedGi/TexelLinkedGiUpdate.compute` | the update's kernels |
| `Editor/TexelLinkedGiBaker.cs` | the bake |

Requirements: URP 17.7, compute shaders, UV1 on static meshes.

## Current state

Built: the bake and its data. Texels, rooms and openings; the GPU traces each texel's rays and filters them into the
pyramid, the CPU merges them and holds each texel to its budget of at most 64 links; probe sites with directional links;
contact occlusion in pages; the data packed, checked when written and against the scene. Each light draws the static
geometry when it is added or moves, adding its direct light to the texels without crossing a wall's foot, and the runtime
keeps it. One light map holds the light of every light, the sky and the glow, a bounce gathered an update while anything
changed: a switch or a flicker changes only the colour a light's kept direct light is summed in, and its bounce follows over
the updates. Nothing of the light is baked: it bounces in over the first updates. The runtime's update on the GPU matches a CPU solver bounce for bounce, and the Lit copy reads its
light and occlusion. At 64 links the light is within 14 % of a reference along four times the rays (16 % was agreed as good
enough). The rooms in view and those that light them gather every update, the others every fourth until those have settled, and
the bounce stops once the light does. Objects without texels take their room's light from the probes, and on the sides that face an opening the light from beyond it. Doors open and shut: a marked link passes as much as its
openings stand open, the sky through an opening likewise, a shut door's leaf sends its room's light back, and a door's leaf blocks the lights' direct light. Check Geometry finds the surfaces
that leak between rooms, and Cut At Rooms splits them.

**Runs on** Windows, Quest 3 (Vulkan) and the web (WebGPU in Chrome on a PC; a phone is not tried). Playground holds 72 Hz on Quest 3 as played, 84 FPS at the front door and 76 to 77 inside, and 71 to 72 inside while
the cabin's door swings.

**Not built:** Projected receivers, and occluders on moving objects. **Known faults** are in the
[list of what is left](../WIP/texel-linked-gi-next.md).

The package's sample and demo scene is the Rooms scene, Baked GI's Rooms sample, the scene Baked GI and Traced Surface GI
are also shown and measured on, with the same rooms, openings, lights and furniture, so that the three packages' light can
be compared view for view. Its rooms were remade with the starter kit's Room Generator as this package's geometry wants
them (Geometry that suits it): each room its own floor, ceiling and walls, so no texel straddles a wall's foot. Measurements
of scale use copies of it side by side. Room 7 stays dark behind its shut door.

## Alternatives not chosen

| Instead of | Because |
| --- | --- |
| Fixed 1 m clusters and 4 m parents (Precomputed Radiosity) | 27 % error at 64 links, where the prototype hierarchy gave 15 % |
| Links shared by 2 × 2 texels (Barringer) | 9.5 % fewer links at a tolerance of 20 %, and more slots to walk |
| A link to every texel | about a million links for the cabin at 0.5 m texels |
| Baked visibility maps for direct light | 512 bytes a texel; soft; a narrow beam lights a texel or not as it moves; doors and moving objects do not block |
| Shadow maps read at the texels, or rays from texels to the lights | Barringer: many samples, and popping as lights move |
| A second set of links per door state (Baked GI's variants) | duplicate data, doubled by each door that reaches a room |
| An opening as a glowing surface fed from its other side | the light through it loses its direction: the frame's shadows and the far room's layout are lost |
| Light held per place and direction in a doorway (Baked GI's portal prototype) | p99 errors of 5–34 % at thousands of values per doorway side; marked links keep each ray's own direction |
| All bounces baked into the weights (direct-to-indirect transfer) | no lag, but each door state needs a bake of its own |
| Loading only the rooms near the camera | Baked GI measured it: rooms up to three openings away had to be resident or doorways showed black, its textures hardly shrank, and changing what was resident took 13–14 ms |
| The solver on the CPU (Barringer, Enlighten) | the result goes straight into a texture on the GPU; the web build has one thread; Precomputed Radiosity's GPU update already held 72 Hz on Quest. The data's layout keeps a CPU version possible if the GPU turns out short. |
| 10 cm texels | six times the texels, links and update cost, for light that is soft anyway |

## Open questions

- A door's swing: per marked link, how much light passes at a few angles of the leaf, interpolated by its angle.
- A directional light texture (the light's main direction per texel), so that normal maps show where the bounce comes from.
  The direction from each sender's centre needs no storage; the output needs a second texture.
- Shadows for direct light: lamps and the flashlight still need URP's shadow maps (on Quest, point and spot shadows cost
  2.5 ms of the 3.6 ms added in Baked GI's Rooms). Could the drawn targets, which hold depth, serve fixed lamps as static
  shadow maps, or should Baked GI's shadow masks be copied?
- Far rooms: gather at coarse levels only, or update them less often?
- Probe density: a 1 m grid per room, against Baked GI's eight sites per room (its I1 experiment tries 0.5 m).
- Which moving objects block direct light, and at what cost.

## Sources

- Rasmus Barringer, Realtime global illumination, [part 1](https://rasmusbarr.github.io/blog/realtimegi-pt1.html),
  [part 2](https://rasmusbarr.github.io/blog/realtimegi-pt2.html) and [part
  3](https://rasmusbarr.github.io/blog/realtimegi-pt3.html), August 2016.
- Sam Martin and Per Einarsson, A real-time radiosity architecture for video games, SIGGRAPH 2010 course Advances in
  Real-Time Rendering.
- Fabien Christin, Lighting the City of Glass (Mirror's Edge Catalyst), GDC 2016 (<https://archive.org/details/GDC2016Christin>).
- Pat Hanrahan, David Salzman and Larry Aupperle, A rapid hierarchical radiosity algorithm, SIGGRAPH 1991.
- Miloš Hašan, Fabio Pellacini and Kavita Bala, Direct-to-indirect transfer for cinematic relighting, SIGGRAPH 2006.
- Jorge Jimenez, Xian-Chun Wu, Angelo Pesce and Adrian Jarabo, Practical real-time strategies for accurate indirect
  occlusion, SIGGRAPH 2016 course Physically Based Shading in Theory and Practice.
- Andrew Kensler, Correlated multi-jittered sampling, Pixar technical memo 13-01, 2013.
- Carsten Wächter and Nikolaus Binder, A fast and robust method for avoiding self-intersection, Ray Tracing Gems, chapter 6,
  2019.
- In this repository: Precomputed Radiosity's design (in Git's history, last in commit d79c7fa, as `Docs/precomputed-radiosity/design.md`), [Baked GI](../baked-gi/design.md) and its
  [performance log](../baked-gi/performance.md), Traced Surface GI's design (in Git's history, last in d79c7fa).
