# Networking

Server-authoritative multiplayer where the client and the server run the same physics code, so
the server only has to say what happened, not where everything is. A sub-plan of
[PLAN.md](../PLAN.md).

## Goal

- A game server small enough for the cheapest virtual server: one thread, a few megabytes of
  memory, no CPU while empty, and as little bandwidth as the game allows.
- Physics that is the same on the server and on every client, bit for bit, so positions never
  have to travel: a hundred crates flying costs the same bandwidth as none.
- The server is the ground truth, and can put every client back on exactly its own state.
- Browsers and desktop players on the same server.

## Shape

| Piece | Where | What it is |
| --- | --- | --- |
| Shared netcode | `server/net` (Rust, `lsk-net`) | The Rapier world, the game rules, the wire protocol, `ServerCore` and `ClientCore`. No I/O, no clock. |
| Server | `server/server` (Rust, `lsk-server`) | Sockets around `ServerCore`: UDP and WebTransport. A Dockerfile builds it into an empty image. |
| Client plugin | `server/plugin` (Rust, `lsk-plugin`) | C interface over `ClientCore`. Built as a Windows DLL and a WebGL static library into `package/Runtime/Network/Plugins`. |
| Unity client | `package/Runtime/Network` | `NetworkClient` (socket and frame loop around the plugin), `NetworkPlayerInput`, `NetworkWorldView`, `NetworkFollowCamera`. |
| Demo | `Samples~/Usage samples/Scenes/NetworkDemo.unity` | An arena with crates and balls to push around, a HUD with the netcode's counters. |

## How a session runs

1. **Joining.** The client asks for a slot (over UDP it first echoes a token). At its next tick
   the server puts the player in the world and takes a *keyframe*: a snapshot of every body,
   quantised, about a kilobyte. The server rebuilds its own world from that snapshot and sends it
   to everyone, who do the same. All peers now hold bit-identical worlds.
2. **Following.** From then on the server sends *events*: at tick T the player in slot S holds
   these controls; at tick T the player in slot S left. Each client keeps a **confirmed** world
   that applies exactly those events at exactly those ticks. It is the server's world, a little
   in the past.
3. **Predicting.** What is drawn is a second, **predicted** world: a copy of the confirmed one run
   a few ticks ahead of the server, with the local player's input applied the moment it is given
   and everyone else assumed to carry on as they were.
4. **Replaying.** Every time the confirmed world moves forward, its hash is compared with the hash
   the predicted world had at that tick. Equal, and nothing happens. Different (another player
   turned, or our input reached the server late), and the predicted world is copied afresh from
   the confirmed one and the ticks since are simulated again with our inputs. What is on screen
   keeps its place and the difference is blended out over a few frames.
5. **Checking.** Once a second each client reports the hash of its confirmed world. If one ever
   differs from the server's own for that tick, the server takes a new keyframe and everyone
   rebuilds from it.

## Decisions

- **The simulation is Rust on both ends, not Rust on the server and something similar in C#.**
  Unity loads the same crate the server is built from. A port to C# or to Unity's physics could
  only approximate the server, and input-only networking tolerates no approximation at all.
- **Rapier with `enhanced-determinism`, and exact arithmetic in the game rules.** The same state
  and inputs give bit-identical results on Linux, Windows and WebAssembly. Input directions arrive
  as integers and the rules use only `+ - * /` and `sqrt`, which IEEE 754 defines exactly; nothing
  calls a platform maths library. A scripted run is hashed on each platform to check
  (`lsk-server --selftest`, `NetworkClient.DeterminismCheck`), and an EditMode test pins the hash.
- **Inputs travel, positions do not.** Because every peer computes the same world from the same
  events, the events are all that needs sending. Bandwidth then depends on how often players
  change their controls, not on how many bodies move.
- **The server never rewinds; clients do.** An input that arrives after its tick takes effect at
  the tick the server is on, and that tick is what every client is told, the sender included. The
  sender predicted it earlier, finds its confirmed world disagreeing, and replays. The server's
  world is therefore never revised, and is the one account everyone converges on.
- **A keyframe rebuilds every world from scratch, the server's too.** A snapshot holds positions
  and velocities but none of Rapier's internal state (contact caches, islands, sleep timers), so a
  running world adjusted to it would still depend on its own past. A world created fresh and set
  to the snapshot depends on the snapshot alone. The server does that to itself at the tick it
  takes the keyframe, so the newcomer, the old hands and the server continue from identical state
  without a single internal byte being sent. The price: resting bodies wake and settle again for a
  second or two, moving less than the 1.5 cm a test allows, at each join.
- **Two worlds per client, and an exact copy between them.** Rapier's sets clone, and its
  pipelines hold only scratch memory, so a copied world steps bit-identically to its original (a
  test re-copies mid-collision for 1500 ticks). That lets the prediction be thrown away and
  restarted from the confirmed world at any time, and lets the two be compared by hash.
- **Reliable by acknowledgement, not by retransmission.** Datagrams are lost, duplicated and
  reordered. Every server packet covers "everything since the tick you last confirmed, up to
  now", and every client packet carries "every input change you have not confirmed". Either side
  just repeats until the other's number moves, so any single packet that arrives is enough, an
  old one arriving late is recognised and ignored, and there are no timers or sequence numbers.
  A client too far behind for one datagram catches up over several, cut at tick boundaries.
- **Say nothing when nothing happens.** A client sends when its input changes, when it has
  something to confirm, and otherwise four times a second. The server sends events at most twenty
  times a second, and four times a second when there are none, which is what moves the clients'
  confirmed worlds forward through quiet stretches.
- **Every player slot has its body from the start.** The world is created with sixteen player
  capsules, disabled until a player takes the slot, so its structure and Rapier's handles do not
  depend on who joined when.
- **State a rule reads is state the world carries.** Whether a player stands on the ground
  decides acceleration and jumping. It is computed from the contacts after each step and kept as
  part of the world state, so it is in the keyframe and in the hash rather than re-derived from
  contacts a rebuilt world does not have yet.
- **Sleep is never forced.** Rapier puts whole islands to sleep. A single body slept by hand in an
  awake island stops colliding while still being integrated, and sinks through what holds it up.
  So a keyframe's sleeping bodies start awake and at rest.
- **Snapshots stay available as a tool.** The server takes a keyframe when someone joins, when a
  client's hash is wrong, when a client says it cannot follow, on request
  (`ServerCore::request_keyframe`), and optionally on a schedule (`--keyframe-interval`). Only the
  first is expected in normal play.
- **UDP for desktop, WebTransport for browsers, one format for both.** Plain UDP has no
  handshake, encryption or congestion control to pay for, and Unity can use it without a library.
  A browser cannot open a UDP socket; WebTransport datagrams are the closest thing it has
  (WebSocket would add head-of-line blocking). The WebGL client reaches it through a small
  `.jslib`. The bytes are the same, and the server treats them alike.
- **A token before a slot (UDP).** The server answers a first packet with a token derived from the
  sender's address and a per-process secret, and creates a client only when it comes back. A
  forged source address can neither take a slot nor make the server send more than it was sent.
  WebTransport has done this already, so its clients skip the step.
- **The client plugin owns the netcode; C# owns the socket and the frame.** `NetworkClient` moves
  datagrams between the transport and the plugin, tells it how much time passed and what the
  player wants, and reads back poses to draw. Handshake, clock steering, prediction, replay and
  smoothing are one tested Rust implementation shared with the tools.
- **The world is drawn from the simulation's own description.** `NetworkWorldView` builds the
  arena and the bodies from what the plugin reports, so the visuals cannot drift from the
  colliders, and changing the arena needs no scene work.
- **An empty server sleeps.** The game loop only ticks while a client is connected, and the arena
  is reset when the last one leaves.

## Numbers

Fixed by the protocol (`server/net/src/lib.rs`): 60 ticks a second, events reported at most every
third tick, 16 player slots, datagrams of at most 1100 bytes (the worst keyframe is tested to
fit).

Measured on the development machine. Bandwidth is payload per client; each datagram adds 28 bytes
of IP and UDP headers.

| | |
| --- | --- |
| Image | 4.5 MB (static musl binary, empty base image) |
| Memory | about 1 MiB |
| CPU | none while empty; a few percent of one core with 16 bots pushing crates |
| At rest | 44 B/s down, 52 B/s up, in 4 packets a second each way |
| Two players shoving crates | about 150 B/s each way, in 7 to 10 packets a second |
| Sixteen bots in the crate pile | about 320 B/s down, 115 B/s up |
| A keyframe | up to about 1 kB, once per join |

The first version of the protocol sent state: per client about 1.1 kB/s up at all times and 0.4
to 7 kB/s down depending on how much moved, in 80 packets a second.

## Demo game

An arena 32 m square with walls, a platform with a step, a wall of twelve crates, a pyramid of
fourteen smaller ones and four balls. A player is a capsule that runs at 6 m/s, jumps, and pushes
whatever it runs into. The arena is data (`server/net/src/scene.rs`).

## Verified

- Rust tests: the world (determinism, sleeping, exact copies, worlds rebuilt from one snapshot),
  the protocol (round trips, sizes, cutting at tick boundaries), and a server with clients over a
  simulated network with delay, loss, duplication and packets overtaking each other. The clients'
  confirmed worlds are compared with the server's by hash throughout: handshake, exact prediction
  when alone, late news rewinding the prediction, late joiners, recovery of a client whose world
  was tampered with, keyframes on request and on a schedule, a full server, timeouts, bandwidth.
- The same determinism hash from the Windows build and the Linux container. The self-check
  rebuilds the world from a snapshot and copies it half way through, so the hash covers both.
- The whole Rust test suite compiled to WebAssembly (`wasm32-wasip1`) and run under Node, with the
  same pinned hash.
- Headless bots (`cargo run -p lsk-server --example bots`) against the server in Docker over UDP:
  sixteen at once, no client ever out of sync.
- The first, state-sending version of the protocol was also run as a WebGL build in a browser
  over WebTransport against the server in Docker. The plugin has been rebuilt since; the browser
  run has not been repeated with the input-only protocol.

Not yet verified: a real network between client and server, and the server on the target host.

## Next steps

1. More client platforms for the plugin: Linux, macOS, Android (Quest). The crate needs no
   changes; `build-plugin.ps1` needs the targets and Unity the import settings.
2. Drive the kit's player rig (first person, VR) from a networked body instead of the demo's
   capsule and follow camera.
3. Game state beyond rigid bodies (who holds what, doors, scores) as part of the world, its
   keyframe and its hash.
4. Analog sticks change value almost every tick, which makes a gamepad player send far more than a
   keyboard player. Snap the stick to a set of directions and strengths before it becomes input.
5. Keep the self-signed certificate across restarts, or fetch its hash from the server, so a
   development WebGL build does not need the hash pasted in.
