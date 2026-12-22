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
- Any game's own simulation on the same netcode, without changing it.

## Shape

| Piece | Where | What it is |
| --- | --- | --- |
| Shared netcode | `server/net` (Rust, `lsk-net`) | The wire protocol, `ServerCore` and `ClientCore` for any `Simulation`, rooms (`RoomServer`, `LobbyClient`), the world's C interface (`world_abi`), and the demo's simulation: a Rapier world and its rules. No I/O, no clock. `ClientCore` and `LobbyClient` are the reference clients. |
| Server | `server/server` (Rust, `lsk-server`) | Sockets around `ServerCore` (`run`) or `RoomServer` (`run_rooms`): UDP and WebTransport. A library for any game, and the demo's server. A Dockerfile builds the latter into an empty image. |
| Protocol | `server/PROTOCOL.md` | Every message, layout, rule and timing: the one description both clients and the server follow. |
| World plugin | `server/plugin` (Rust, `lsk-plugin`) | The demo's world behind the world interface (`lsk_world_*`), and what the demo draws of it. Built as a Windows DLL and a WebGL static library into `packages/starter-kit/Runtime/Network/Plugins`. |
| Unity client | `packages/starter-kit/Runtime/Network` | The C# client: the codec (`Protocol/`), `RaceClient`, `LobbyClient`, `NetworkLink`, `RoomConnection`, `ServerFinder`, over a game's `NativeWorldApi`; the demo's `NetworkClient`, `NetworkPlayerInput`, `NetworkWorldView`, `NetworkFollowCamera`. |
| Test plugin | `server/testplugin` (Rust, `lsk-test-plugin`) | For the C# client's tests only: the real server and the reference Rust clients, to test the C# client against and compare it with. |
| Demo | `Samples~/Usage samples/Scenes/NetworkDemo.unity` | An arena with crates and balls to push around, a HUD with the netcode's counters. |

## How a session runs

1. **Joining.** The client asks for a slot (over UDP it first echoes a token). At its next tick
   the server serialises its complete simulation state, Rapier's internals included (about 20 kB
   compressed), and sends it to that client alone, in chunks. Then it puts the player in the
   world. The newcomer loads the state and holds the server's world exactly; everyone already
   playing is told "a player joined in slot S" and nothing else.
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
   differs from the server's own for that tick, the server sends that client, and only that
   client, the complete state again.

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
- **A joining player is sent the complete state, and nobody else is sent anything.** Following
  the server by events only works from a world identical to the server's down to Rapier's contact
  caches, islands and sleep timers, so that is what the newcomer gets: the whole simulation,
  serialised and compressed, about 20 kB in twenty chunks. A world loaded from it steps
  bit-identically to the server's (tested from four awkward moments, and from a state written on
  Windows and loaded in WebAssembly and on Linux). The server's world and everyone else's are not
  touched. An earlier version instead had every peer, the server included, rebuild from a small
  quantised snapshot at each join; that cost a kilobyte to everyone and made resting bodies stir.
- **State chunks are confirmed in order, with a window.** The server sends four chunks a tick, up
  to 48 beyond the last one the client has confirmed in an unbroken run, and sends that window
  again if the confirmation stalls. A join completes in a fraction of a second on a clean link and
  survives one that loses a third of its packets. Each transfer to a client has a number, and a
  client's reports about its world only count when they name the current one, so an
  acknowledgement still in flight from a world being replaced is not taken for progress in the
  new one.
- **Keyframes remain as a separate tool.** A keyframe is the other kind of snapshot: about a
  kilobyte of quantised positions and velocities, from which every peer, the server included,
  rebuilds its world from scratch (a snapshot without Rapier's internals can only be made exact by
  everyone starting fresh from it). It puts all peers on one state at once. Nothing in normal play
  uses it; it is there on request (`ServerCore::request_keyframe`) and on a schedule
  (`--keyframe-interval`). Resting bodies stir and settle again when one is taken.
- **The netcode is generic over the simulation.** `ServerCore` and `ClientCore` know a game only
  through the `Simulation` trait: step it, give it inputs, hash it, copy it, turn it into bytes and
  back. Both ends are handed a ready world, so a level loaded at run time works as well as one
  compiled in, and the world's fingerprint is part of the handshake: a client with another level or
  other rules is refused at the door. Keyframes are optional for a simulation.
- **Corrections of a body's rotation are blended out like those of its position.** A vehicle that
  turned unforeseen otherwise snaps to its new direction while it glides to its new place.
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
  part of the world state, so it is in every snapshot and in the hash rather than re-derived from
  contacts a rebuilt world does not have yet.
- **Sleep is never forced.** Rapier puts whole islands to sleep. A single body slept by hand in an
  awake island stops colliding while still being integrated, and sinks through what holds it up.
  So a keyframe's sleeping bodies start awake and at rest.
- **UDP for desktop, WebTransport for browsers, one format for both.** Plain UDP has no
  handshake, encryption or congestion control to pay for, and Unity can use it without a library.
  A browser cannot open a UDP socket; WebTransport datagrams are the closest thing it has
  (WebSocket would add head-of-line blocking). The WebGL client reaches it through a small
  `.jslib`. The bytes are the same, and the server treats them alike.
- **A token before a slot (UDP).** The server answers a first packet with a token derived from the
  sender's address and a per-process secret, and creates a client only when it comes back. A
  forged source address can neither take a slot nor make the server send more than it was sent.
  WebTransport has done this already, so its clients skip the step.
- **On a client, Rust is the world alone; the protocol is C#.** Only the simulation has to be the
  server's own code, so only the world is native: a table of C functions (step it, copy it, save and
  load it, hash it, set inputs, read poses), exported by any game with `export_world_abi!`. Finding
  servers, the lobby and the race connection (handshake, inputs and resends, state transfer,
  keyframes, clock steering, prediction bookkeeping and rollback) are C# in the kit, written from
  `server/PROTOCOL.md`, so a game's plugin carries no netcode and the client is debugged in C#.
  There are then two implementations of the client, one per language; they are held equal by
  golden byte vectors the Rust tests write and the C# tests read, and by a differential test that
  runs the Rust client and the C# one side by side against two real servers and requires every
  datagram, world hash and counter to be identical every frame (`RaceClientTests`,
  `LobbyClientTests`). The Rust clients stay as the reference and run the bots.
- **A mistake in a game's Rust code ends its race, not the program.** The library catches a panic in the
  function it happened in, C# throws it with its file and line, and `RaceClient` leaves the race, which
  can be joined again. In a browser, where Rust cannot unwind, JavaScript catches it. A server still
  ends with one, as one loop runs all its worlds.
- **A game's Rust code is worked on like its C#.** The Editor loads a copy of the library, so changed
  code can be built with the Editor open, and Play does it. A record says what code the committed
  libraries are of, and `cargo test` and a build of the game stop at old ones.
- **Rollback copies the confirmed world; it never loads bytes.** Measured on this laptop for the
  demo's world (four players, Rapier internals at opt-level 3): a copy (`clone_from`) is about
  105 us, loading the 18 kB state about 2 ms and saving it about 2.7 ms, a step and hash about
  30 us. So a correction is a copy and a replay (about 0.7 ms native for 20 ticks), and bytes are
  only for a join or a repair. The game data is parsed once per race client: its three worlds are
  clones of one.
- **The world is drawn from the simulation's own description.** `NetworkWorldView` builds the
  arena and the bodies from what the plugin reports, so the visuals cannot drift from the
  colliders, and changing the arena needs no scene work.
- **An empty server stands still, and keeps its world.** The game loop only ticks while a client
  is connected. When the last one leaves, the world stays exactly as it was and time in it stops,
  so whoever connects next, or reconnects, finds the arena as it was left. Restarting the server
  process is what resets it.
- **The server reports on itself only when asked.** Its tick cost, player count, awake bodies and
  counters go to a client once a second while that client says somebody is looking (the debug
  panel, unfolded). A hidden panel costs no bandwidth.

- **A replay is as long as the round trip plus the lead.** The prediction runs ahead of the
  server's account by that much, and a rebuild copies the account and replays up to the
  prediction, so nothing in how often the server reports shortens it. Reporting a new event at
  once, instead of every third tick, was tried: the replay stayed the same and the packets
  increased. What shortens the wait is a closer server; what bounds the cost is that a tick is
  cheap (below).
- **The client times itself with a clock the platform supplies.** The C# client's timings (each
  world's step, the latest and worst replay) use `Stopwatch`, which works in WebGL too; `ClientCore`
  has no I/O, so it uses `Instant` where it exists and reports 0 where it does not
  (`wasm32-unknown-unknown` panics on `Instant::now`).
- **A body the simulation places is drawn there.** A respawn or a teleport (`Simulation::teleported`)
  is drawn at its new pose at once, with nothing interpolated or blended into it, by both clients.

## Rooms

A second way to serve a game, for games played in small groups: `lsk_server::run_rooms` with the
game's `RoomGame`, instead of `run` with one world. Protocol version 7. The messages and the rules
of client and server are in `server/PROTOCOL.md` (sections 9 and 10), the limits also in
`server/README.md` (Rooms); the decisions:

- **The lobby lives on the game server, not on a service of its own.** One process holds the rooms
  (`RoomServer`, I/O-free like `ServerCore`) and each room's race is a `ServerCore` of its own,
  made when the room starts and dropped when the race is over. Nothing else to deploy or pay for.
- **One socket per client, address as identity.** The lobby client and the race client share the
  socket; the server routes a race packet to the race of its sender's room, and the race admits
  only the room's racers (a roster: slot = member index, profile = the room's). No ticket travels
  in the race handshake; a NAT that changes the client's port mid-session drops it, as before.
- **The kit owns the mechanics, the game owns the meaning.** Rooms, numbers, members, Ready, the
  owner, kicks, the countdown and the handoff are the kit's; settings, member bytes (votes), the
  start rule, the choice of map and racers, the race's status and the public list's line are opaque
  bytes the game interprets through `RoomGame`.
- **Six-digit numbers, private by default.** A private room is found only by its number, so
  numbers come from a secret PRF (not the race's dice, which every racer sees in its world), wrong
  numbers are rate-limited per address once they are proven by the token (5 a minute, plus a
  server-wide budget that limits only repeat offenders), and a room made private is renumbered.
  Public numbers are listed, so a limited address may still join those.
- **No amplification, as for the race.** Anything sent to an address that is not a member is no
  larger than the datagram it answers; list and catalogue requests are padded to their answers'
  size. Room states go only to members, through a token-verified create or join.
- **Requests are numbered and answered once.** Each create and join starts a new nonce (a leave
  may carry the new nonce of a join still on the way, which ends the old membership at once); a copy of
  a handled request gets its old answer and does nothing again. That is what makes a resent wrong
  number one miss, and a join arriving after the leave harmless. The client keeps one request on
  the wire and folds repeated car or vote changes into one; the server answers at most 10 times a
  second per member and handles at most 10 requests a second per session.
- **Loopback is exempt from the rate limits** (`--limit-loopback` lifts that), so test instances on
  one machine do not lock each other out.
- **The server ticks while anything waits on time** (a session, a room, a rate-limit window, a
  quarantined number), and stands still otherwise, as the one-world server does when empty.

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
| Sixteen bots in the crate pile | about 330 B/s down, 145 B/s up |
| Joining | about 20 kB to the newcomer, once; about 100 bytes to each player already there |
| A keyframe | up to about 1 kB to every client; not used in normal play |
| Client CPU | about 45 us per tick for each of its two worlds in play (four players, 18 bodies awake; 5 us with the memory warm, which a once-a-frame step is not), under 1 % of a frame. A 13-tick replay, at 180 ms round trip, takes about 0.7 ms |

The first version of the protocol sent state: per client about 1.1 kB/s up at all times and 0.4
to 7 kB/s down depending on how much moved, in 80 packets a second.

## Demo game

An arena 32 m square with walls, a platform with a step, a wall of twelve crates, a pyramid of
fourteen smaller ones and four balls. A player is a capsule that runs at 6 m/s, jumps, and pushes
whatever it runs into. The arena is data (`server/net/src/scene.rs`).

## Verified

- Rust tests: the world (determinism, sleeping, exact copies, exact reloads from serialised
  state, worlds rebuilt from one keyframe), the protocol (round trips, sizes, cutting at tick
  boundaries), and a server with clients over a simulated network with delay, loss, duplication
  and packets overtaking each other. The clients' confirmed worlds are compared with the server's
  by hash throughout: handshake, exact prediction when alone, late news rewinding the prediction,
  a late joiner being sent the state while the player already there receives 105 bytes, joining
  over a link that loses a third of its packets, a client whose world was tampered with being
  sent a new one while the others are left alone, keyframes on request and on a schedule, a full
  server, timeouts, bandwidth.
- Rooms (`net/tests/rooms.rs`), with hand-made requests and with real lobby and race clients over
  a delayed link, and the whole flows again over one that loses and duplicates a tenth of the
  datagrams: making and joining by number, the public list and its pages, no answer to a
  non-member larger than its request, wrong numbers limited per address and only when proven
  (resent copies counted once, over a slow link too), the server-wide budget, the full miss map,
  create throttling and the number quarantine's cap, copies after a leave, stale nonces, a
  farewell sent while a join is still on the way, independent numbers and dice (no die is ever a
  room number given out), renumbering, the request flood bound, starting at once and after
  exactly five seconds, a countdown stopped by Ready-off and by a newcomer and resumed after join
  churn, races waiting for a free core, owner handover, kicks and bans, timeouts that race packets
  do not prevent and resent joins do, idle rooms (the time counted again from the moment a room
  comes down to one member), a race server's roster on its own (strangers turned away, roster
  slots and profiles, a reconnect waiting for its old slot to leave, an empty roster open to all),
  a racer's slot and profile from the room, members turned away from a race they are not in, a
  member the game leaves out, the return to the lobby, abandoned races, and two rooms racing at
  once in sync.
- `run_rooms` over real UDP on loopback, once by hand (2026-12-21): a query, the catalogue, a public
  room made, listed and joined by three clients, a race all three connected to, the return to the
  lobby and a farewell seen by the others at once.
- The same determinism hash from the Windows build and the Linux container. The self-check
  rebuilds the world from a keyframe and copies it half way through, so the hash covers both.
- The whole Rust test suite compiled to WebAssembly (`wasm32-wasip1`) and run under Node, with the
  same pinned hash.
- A serialised state written by the Windows build, loaded and continued for 300 ticks to the same
  hash in WebAssembly and in the Linux container (`net/tests/cross_platform.rs`).
- Headless bots (`cargo run -p lsk-server --example bots`) against the server over UDP: twelve
  joining four that were already playing, nobody resent a state and nobody out of sync.
- The first, state-sending version of the protocol was also run as a WebGL build in a browser
  over WebTransport against the server in Docker. The client has changed since (it is C# now); the browser
  run has not been repeated with the input-only protocol.

- The C# client (Unity EditMode tests, `Acurati.StarterKit.Tests.Editor`, 2026-12-21): every line of
  the golden vectors encoded and decoded, at input sizes 3, 4 and 1; the `loopback.rs` tests ported
  and run against the real server (`lsk_test.dll`), drawn worlds compared with the server's too; the
  differential test of the race client against the Rust one in twenty scenarios (clean and bad
  links, a late joiner, a world gone wrong, keyframes, jittery frames, a delay jump, a two-second
  frame, a silent server, a server that only challenges, nothing arriving upstream until the
  timeout, server info on and off, leaving and coming back, not invited, another world, twenty
  unusable packets, a state that is not a world, a keyframe that does not load, replays of no tick
  and of one, teleported bodies) with every datagram, hash and counter identical every frame; the
  lobby client against the Rust one through a scripted server, also with sequence numbers
  wrapping; `RoomConnection` against the real room server through two races, a player who misses
  the lobby between them, a kick and a farewell; no allocation in a client frame with corrections
  and replays (measured with Unity's allocation constraint, with a positive control).
- The C# client against the real `lsk-server` over UDP on loopback through a delaying, lossy
  transport (100 ms, 5 % loss, 20 s; `RaceClientAgainstTheRealServer`, explicit), and the demo
  scene in the Editor against it with four bots: connected, one snapshot, corrections when bots
  shove, no mismatch on the server.

Not yet verified: a real network between client and server, and the server on the target host.

## Next steps

1. More client platforms for the world plugin: Linux, macOS, Android (Quest). The crate needs no
   changes; `server/record/build-libraries.ps1` needs the targets and Unity the import settings.
2. Drive the kit's player rig (first person, VR) from a networked body instead of the demo's
   capsule and follow camera.
3. Game state beyond rigid bodies (who holds what, doors, scores) as part of the world, its
   keyframe and its hash.
4. Analog sticks change value almost every tick, which makes a gamepad player send far more than a
   keyboard player. Snap the stick to a set of directions and strengths before it becomes input.
5. Keep the self-signed certificate across restarts, or fetch its hash from the server, so a
   development WebGL build does not need the hash pasted in.
