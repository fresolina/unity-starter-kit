# Networking

Server-authoritative multiplayer with client-side prediction, where the client and the server run
the same physics code. A sub-plan of [PLAN.md](../PLAN.md).

## Goal

- A game server small enough for the cheapest virtual server: one thread, a few megabytes of
  memory, no CPU while empty, and as little bandwidth as the game allows.
- Physics that is the same on the server and on every client, so a client can predict its own
  player (and everything that player touches) without the server having to correct it.
- Browsers and desktop players on the same server.

## Shape

| Piece | Where | What it is |
| --- | --- | --- |
| Shared netcode | `server/net` (Rust, `lsk-net`) | The Rapier world, the game rules, the wire protocol, `ServerCore` and `ClientCore`. No I/O, no clock. |
| Server | `server/server` (Rust, `lsk-server`) | Sockets around `ServerCore`: UDP and WebTransport. A Dockerfile builds it into an empty image. |
| Client plugin | `server/plugin` (Rust, `lsk-plugin`) | C interface over `ClientCore`. Built as a Windows DLL and a WebGL static library into `package/Runtime/Network/Plugins`. |
| Unity client | `package/Runtime/Network` | `NetworkClient` (socket and frame loop around the plugin), `NetworkPlayerInput`, `NetworkWorldView`, `NetworkFollowCamera`. |
| Demo | `Samples~/Usage samples/Scenes/NetworkDemo.unity` | An arena with crates and balls to push around, a HUD with the netcode's counters. |

## Decisions

- **The simulation is Rust on both ends, not Rust on the server and something similar in C#.**
  Unity loads the same crate the server is built from. A port to C# or to Unity's physics could
  only approximate the server, and every approximation is a correction the player sees.
- **Rapier with `enhanced-determinism`, and exact arithmetic in the game rules.** The same state
  and inputs give bit-identical results on Linux, Windows and WebAssembly. Input directions arrive
  as integers and the rules use only `+ - * /` and `sqrt`, which IEEE 754 defines exactly; nothing
  calls a platform maths library. A scripted run is hashed on each platform to check
  (`lsk-server --selftest`, `NetworkClient.DeterminismCheck`), and an EditMode test pins the hash.
- **Determinism is what makes prediction cheap, not what keeps peers in sync.** Clients do not
  receive each other's inputs for the ticks they predict, so they cannot simulate in lockstep.
  The server stays the authority and sends snapshots; determinism means a client's prediction of
  everything it *can* know matches the server, so a client alone, or far from the others, is
  never corrected.
- **Every player slot has its body from the start.** The world is created with sixteen player
  capsules, disabled until a player takes the slot, so its structure and Rapier's handles do not
  depend on who joined when.
- **State a rule reads is state the snapshot carries.** Whether a player stands on the ground
  decides acceleration and jumping. It is computed from the contacts after each step and kept as
  part of the world state, so a client that rewinds to a snapshot has the server's answer rather
  than its own stale contacts.
- **Rollback sets body state only.** A snapshot holds each body's position, rotation and
  velocities, not Rapier's solver caches. After a rewind the client's world is the server's to
  within quantisation; the comparison has a matching tolerance (1.6 cm, 0.16 m/s, 2°), and tests
  check a restored world stays inside it over the ticks a rewind replays.
- **Sleep is never forced.** Rapier puts whole islands to sleep. A single body slept by hand in an
  awake island stops colliding while still being integrated, and sinks through what holds it up.
  A body the server has asleep is placed at rest and left to fall asleep by itself; one already
  at rest in the right place is not touched at all, so a pile is not disturbed by a correction
  elsewhere.
- **Datagrams only, and one format for both transports.** Everything is unreliable and
  unordered: inputs are repeated in the next two packets, snapshots are deltas against the last
  one the client acknowledged and fall back to a full one when that is too old. Nothing needs a
  reliable channel, so UDP and WebTransport datagrams carry the same bytes and the server treats
  them alike.
- **UDP for desktop, WebTransport for browsers.** Plain UDP has no handshake, encryption or
  congestion control to pay for, and Unity can use it without a library. A browser cannot open a
  UDP socket; WebTransport datagrams are the closest thing it has (WebSocket would add
  head-of-line blocking). The WebGL client reaches it through a small `.jslib`.
- **A token before a slot (UDP).** The server answers a first packet with a token derived from the
  sender's address and a per-process secret, and creates a client only when it comes back. A
  forged source address can neither take a slot nor make the server send more than it was sent.
  WebTransport has done this already, so its clients skip the step.
- **The client plugin owns the netcode; C# owns the socket and the frame.** `NetworkClient` moves
  datagrams between the transport and the plugin, tells it how much time passed and what the
  player wants, and reads back poses to draw. Handshake, clock steering, prediction, rewinds and
  smoothing are one tested Rust implementation shared with the tools.
- **The world is drawn from the simulation's own description.** `NetworkWorldView` builds the
  arena and the bodies from what the plugin reports, so the visuals cannot drift from the
  colliders, and changing the arena needs no scene work.
- **An empty server sleeps.** The game loop only ticks while a client is connected, and the arena
  is reset when the last one leaves.

## Numbers

Fixed by the protocol (`server/net/src/lib.rs`): 60 ticks a second, a snapshot every third tick,
16 player slots, datagrams of at most 1100 bytes (the worst full snapshot is tested to fit).

Measured on the development machine, server in Docker:

| | |
| --- | --- |
| Image | 4.5 MB (static musl binary, empty base image) |
| Memory | 0.9 MiB idle, 1.2 MiB with 16 players |
| CPU | none while empty; about 3 % of one core with 16 bots pushing crates |
| Up, per client | 1.1 kB/s (19 bytes, 60 times a second) |
| Down, per client | 0.4 kB/s at rest; 1.2 kB/s alone and moving; 4 to 7 kB/s with 8 to 16 players in a pile of crates |

## Demo game

An arena 32 m square with walls, a platform with a step, a wall of twelve crates, a pyramid of
fourteen smaller ones and four balls. A player is a capsule that runs at 6 m/s, jumps, and pushes
whatever it runs into. The arena is data (`server/net/src/scene.rs`).

## Verified

- Rust tests: the world (determinism, sleeping, restoring a captured state), the protocol
  (round trips, sizes), and a server with clients over a simulated network with delay, jitter and
  10 % loss (handshake, exact prediction when alone, convergence, late joiners, a full server,
  timeouts, bandwidth).
- The same determinism hash from the Windows build, the Linux container and the WebGL build.
- Headless bots (`cargo run -p lsk-server --example bots`) against the server in Docker over UDP.
- Two clients in the Unity Editor against the native server.
- A WebGL build in a browser against the server in Docker over WebTransport, alongside UDP bots,
  showing the same determinism hash as the Windows and Linux builds.

Not yet verified: a real network between client and server, and the server on the target host.

## Next steps

1. More client platforms for the plugin: Linux, macOS, Android (Quest). The crate needs no
   changes; `build-plugin.ps1` needs the targets and Unity the import settings.
2. Drive the kit's player rig (first person, VR) from a networked body instead of the demo's
   capsule and follow camera.
3. Game state beyond rigid bodies (who holds what, doors, scores) in the snapshot.
4. Keep the self-signed certificate across restarts, or fetch its hash from the server, so a
   development WebGL build does not need the hash pasted in.
