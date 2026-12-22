# To do: break any model into pieces with a tool

Not started. Today the pieces of something that explosions break are made by hand, model by model (Racetastic's
`SourceArt/Signs/build_signs.py` and `SourceArt/Trees/build_trees.py`).

**Goal:** an Editor tool that takes a model and roughly how many pieces it should break into, and makes the pieces, for any
game. It cuts when the scene is prepared, not during a race: the cost while playing stays as it is, the pieces can be looked
at and adjusted, and the server needs no meshes. Nothing here has been measured yet.

- [ ] Cut a mesh into pieces of about even size, from a number of pieces and a seed. The same input gives the same pieces.
- [ ] Close the cut faces, in a colour or material taken from the model or chosen. Handle models that are not closed (the
      Racetastic start sign has open post ends), or say clearly what is wrong with them.
- [ ] Give each piece one to three upright boxes for collisions, and a weight from its size and a density.
- [ ] Mark pieces as heavy or light, and give heavy ones the light pieces they break into when hit again.
- [ ] Optional: a few variants of the same object, so that two of them do not break alike.
- [ ] Write the result in the form `server/destruction` reads, and as prefabs for a local game.
- [ ] Try it on Racetastic's tents first: they have no colliders and do not break yet. Compare one of the hand-made models
      (the start sign or an arch) with what the tool makes of it.
- [ ] Tests: closed pieces, the same total volume as the model, boxes that do not start inside each other, equal output for
      equal input.

**Considered and put off:** cutting during the race, on the server and in every player's game. It could break things where
they are hit, but adds work at every explosion and when a client predicts it again, needs the same cutting in Rust and in C#
for local races, and collision shapes that cost more than boxes.
