# Radiosity: sender hierarchy and portals (possible future work)

Not scheduled. An adaptive hierarchy of senders is prototyped on the local branch `experiment/radiosity-adaptive-links`, with
its measuring script `scripts/RadiosityPatchTest.cs`. In the sample cabin, with a flashlight as the only light, it differed
from a link to every texel by 15 % at 64 links, 27 % at 32 and 43 % at 16; the package's 64 links give 27 %. It never
groups surfaces with no line of sight between them, so closed rooms do not leak, but openings still can. Its GPU cost is
unmeasured.

- [ ] **Portals:** a virtual quad in each window and doorway that rays and light pass through, but whose crossing sight
  lines do not count when the bake decides what may be grouped. Warn when indoors and outdoors still join around it. First
  check that this removes the faint bluish blotches on the sample cabin's chimney: their cause is not confirmed.
- [ ] **Build the hierarchy into the package:** sum the groups level by level on the GPU, update the tests (the floor running
  out under a wall fails in an open room), and measure the cost on Quest 3.
- [ ] **Doors:** a two-faced portal that hands the light from its outer face to its inner one, switched off when the door
  shuts.
