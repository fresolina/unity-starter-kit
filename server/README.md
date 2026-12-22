# Network server

The authoritative game server for the starter kit's network demo, and the deterministic world that
Unity loads as a native plugin. The client itself is C# (`packages/starter-kit/Runtime/Network`):
the only Rust on a client is the world, so that it steps bit for bit as the server's.

**[PROTOCOL.md](PROTOCOL.md) is the protocol**: every message, byte layout, rule and timing, enough
to write a client or a server from scratch. The Rust and the C# implementations are held to it,
and to each other, by golden byte vectors and a differential test (see "How the two clients are
kept equal").

| Crate | What it is |
| --- | --- |
| `net/` (`lsk-net`) | The wire protocol and both ends of it (`ServerCore`, `ClientCore`), for any deterministic `Simulation`, and the demo's: an arena in [Rapier](https://rapier.rs). Also rooms: a lobby server (`RoomServer`) whose rooms each race on a `ServerCore` of their own, and its client (`LobbyClient`). The world's C interface (`world_abi`, `export_world_abi!`). No I/O and no clock, so the tests run a server and clients in one process. `ClientCore` and `LobbyClient` are the reference implementations the C# client follows, and what the bots run. |
| `destruction/` (`lsk-destruction`) | Things that break in a game's Rapier world: walls that fly to pieces, trees that topple, cones that are knocked over (see "Things that break"). The demo does not use it. |
| `server/` (`lsk-server`) | UDP and WebTransport sockets around `ServerCore` or `RoomServer`: a library any game's server can run, and the demo's server binary. |
| `plugin/` (`lsk-plugin`) | The demo's world for Unity: `lsk_world_*` (the world interface) and what the demo draws of it (`lsk_functions`: bodies, the arena). |
| `testplugin/` (`lsk-test-plugin`) | For the C# client's tests only (`lsk_test.dll`, loaded by the Editor's tests, never by a player): the real server, the reference Rust clients and a test world, behind a C interface. |
| `record/` (`lsk-record`) | For tests only: whether committed libraries, and other files made from files, are up to date. Beside it the script that builds such libraries (see "Libraries that are out of date"). |

## Running it

Natively, for development (needs [Rust](https://rustup.rs)):

```bash
cargo run --release -p lsk-server
```

In Docker, as it is deployed:

```bash
docker build -t lsk-server .
```

```bash
docker run --rm -p 7777:7777/udp -p 7778:7778/udp lsk-server
```

Then open `Usage samples/Scenes/NetworkDemo.unity` in the demo project and press Play. The image
is a single static binary in an empty base image, about 4 MB.

| Option | Default | |
| --- | --- | --- |
| `--udp-port <port>` | 7777 | Desktop clients and the Unity Editor. 0 turns it off. |
| `--web-port <port>` | 7778 | WebTransport, for WebGL players. UDP as well (QUIC). 0 turns it off. |
| `--max-players <n>` | 16 | Player slots, 1 to 16. A server with rooms ignores it. |
| `--cert <file>` `--key <file>` | | TLS certificate chain and private key for WebTransport, PEM. |
| `--host <name>` | | Extra name or address for the self-signed certificate. Repeatable. |
| `--keyframe-interval <seconds>` | 0 | Put the server and every client on one common snapshot of the world this often. 0 for never; nothing in normal play needs it. |
| `--selftest <ticks>` | | Print the determinism hash for that many ticks and exit. |
| `--max-rooms <n>` | 256 | A server with rooms: rooms at once, 1 to 4096. |
| `--max-races <n>` | 32 | A server with rooms: races at once, 1 to 256. A room that is ready waits for one to end. |
| `--limit-loopback` | | A server with rooms: rate-limit clients on this machine too (see Rooms). |

### Browsers and certificates

WebTransport needs TLS. With `--cert` and `--key` (from Let's Encrypt, say) any browser connects
given only the host name.

Without them the server makes a self-signed certificate at every start and prints its SHA-256
hash. A browser accepts such a certificate only if the page hands it that hash, and only while the
certificate is under two weeks old, so this is for development. Give the hash to the client in
the `Certificate Hash` field of the Network Client component, or to the demo in the page address:
`?server=127.0.0.1&cert=<hash>`.

### Deploying

Any host that runs a container and lets two UDP ports through. The server is one thread, steps the
world only while somebody is connected, and keeps it as it was left when the last player leaves, so an
idle server uses no CPU and a returning player finds the same arena. Restart the process to start
over. For the certificate, mount the PEM files and pass their paths:

```bash
docker run -d --restart unless-stopped -p 7777:7777/udp -p 7778:7778/udp -v /etc/letsencrypt/live/play.example.com:/cert:ro lsk-server --cert /cert/fullchain.pem --key /cert/privkey.pem
```

The container runs as user 65534, which must be able to read those files.

## How it works

- **One simulation, three builds.** `lsk-net` is compiled into the Linux server, the Windows
  plugin and the WebGL plugin. Rapier is built with `enhanced-determinism`, and the game rules use
  only exact floating-point operations, so the same state and inputs give bit-identical results on
  all three. `lsk-server --selftest 600` and the hash on the demo's debug panel show the same number when
  they do.
- **Inputs travel, positions do not.** The server tells its clients what happened: at this tick
  this player's controls changed to that. Every client applies those events to its own copy of
  the simulation and gets the server's world exactly. How many crates are flying makes no
  difference to the bandwidth.
- **The server is the truth and never rewinds.** An input that arrives late takes effect at the
  tick the server is on, and that is the tick everyone is told.
- **Prediction.** A client draws a second copy of the world that runs a few ticks ahead of the
  server and applies its own input at once. Each server packet reports how early the client's
  updates arrive, and the client nudges its clock to hold that at two ticks.
- **Replay.** When the server's account reaches a tick, the client compares it with what it had
  predicted there, by hash. Alone on the server they always match. When another player did
  something unforeseen, or news of an earlier tick arrives late, the client copies the server's
  world afresh and simulates the ticks since again with its own inputs, blending the visible
  difference out over a few frames.
- **A joining player is sent the world; nobody else is sent anything.** The server serialises its
  complete simulation state, Rapier's internals included (about 20 kB compressed), and sends it to
  the newcomer in chunks. A world loaded from it steps bit-identically to the server's. The players
  already there are told that a player joined, which costs them about a hundred bytes.
- **A client that goes wrong is replaced, alone.** Clients report a hash of their world once a
  second. If one ever differs from the server's, that client is sent the state again, the server
  logs it, and the others notice nothing.
- **Keyframes on demand.** A *keyframe* is a second, smaller kind of snapshot: about a kilobyte of
  positions and velocities that the server and every client rebuild their worlds from at the same
  tick. It puts everyone on one common state at once. Normal play never needs it;
  `--keyframe-interval` takes one on a schedule, and resting bodies stir and settle when it does.
- **Nothing is retransmitted on a timer.** Each side says in every packet how far it has got, and
  the other repeats everything after that point until the number moves. Lost, duplicated and
  reordered datagrams cost a little delay and nothing else.
- **Quiet when nothing happens.** A client sends when its input changes; otherwise both sides
  send four small packets a second. Measured in the tests, per client: about 50 B/s each way at
  rest, about 150 B/s each way with two players knocking crates about.
- **Two transports, one protocol.** The same datagrams travel over plain UDP and over WebTransport
  datagrams. A UDP client has to echo a token before it gets a slot, so a forged source address
  can neither occupy one nor make the server send more than it received.

The messages, their layouts and every rule a client follows are [PROTOCOL.md](PROTOCOL.md). Bump
`VERSION` in `net/src/protocol.rs` on any change to the messages (and change PROTOCOL.md and the
golden vectors with it), and `ARENA_VERSION` in `world.rs` on any change to the arena (`scene.rs`)
or its rules (`world.rs`): a client on another version of either is turned away instead of being
resynchronised for ever.

### How the two clients are kept equal

The protocol has two client implementations: the reference `ClientCore` and `LobbyClient` in
Rust, and the kit's C# `RaceClient` and `LobbyClient`, which Unity runs over the native world.

- **Golden vectors.** `net/tests/protocol_vectors.rs` writes every message, as the Rust encoders
  write it, into `packages/starter-kit/Tests/Editor/ProtocolVectors.txt` (at input sizes 3, 4 and
  1, with the bad cases a decoder must reject). `cargo test` fails while the file differs from
  what it would write; `LSK_VECTORS=write cargo test -p lsk-net --test protocol_vectors` writes it
  again. The C# tests encode and decode every line.
- **The differential test.** `RaceClientTests` in the kit runs the real server and the Rust client
  (both from `lsk_test.dll`) next to a second real server and the C# client, through identical
  simulated networks, and requires every datagram, world hash and counter to be the same every
  frame, over clean and bad links, joins, repairs, keyframes, clock jumps, timeouts and crafted
  packets. `LobbyClientTests` does the same for the lobby.
- **The truth tests** run the C# client against the real server as `net/tests/loopback.rs` runs
  the Rust one, checking its world against the server's at every tick.

## Changing the game

The arena is data in `net/src/scene.rs`; the player's movement is `World::drive_player` in
`net/src/world.rs`. Unity draws whatever the plugin's world describes, so neither change needs C# work,
but both ends must be rebuilt:

```bash
cargo test --no-fail-fast
```

```powershell
./build-plugin.ps1
```

(Without that option cargo stops at the first test program that fails. While the code is being changed that is the check of
the libraries, and the tests after it would not run.)

`build-plugin.ps1` builds the demo's world for Windows and WebGL and copies it into
`packages/starter-kit/Runtime/Network/Plugins`, and the C# client's test library (`testplugin/`)
into `packages/starter-kit/Tests/Editor/Plugins`. Commit them with the code and with their record,
`plugin/libraries.txt`, which it writes too (see "Libraries that are out of date"). The Unity Editor may stay open, as
it loads a copy of the world's library; only after its network tests, which load the test library itself, does it have
to be closed. Keep the simulation to `+ - * /` and `sqrt` on `f32`; functions like `sin` come
from each platform's own maths library and would break the determinism. Rapier calls two of them itself, also with
`enhanced-determinism`: it finds the inertia of a compound shape or a mesh by way of `acos` and `cos` (seen in 0.36). Give a body
that moves and has such a shape finished mass properties instead (`Collider::set_mass_properties`), as `destruction/` does for
pieces of several boxes.

## Another game on the same netcode

The netcode does not know what it is synchronising. A game of its own is a Rust workspace with
three small crates that depend on these, and C# in Unity. The workspace needs the profiles of the kit's `Cargo.toml`:
`library` for what Unity loads, and the optimised dependencies in `dev`, without which the library that the Editor builds
on Play is far too slow. The parts:

1. **The simulation:** a type that implements `Simulation` (`net/src/simulation.rs`), with an input
   type that implements `PlayerInput` (a fixed `SIZE` of 1 to 31 bytes, and a codec that gives back
   the bytes it read: clients outside Rust compare inputs as bytes). `World` in `net/src/world.rs`
   is the example. The trait's documentation lists what it must promise: exact arithmetic, an exact
   `Clone`, and all its state in `to_bytes` and `sync_hash`. Its `fingerprint` should change with
   the level and the rules, so that a client with other content is turned away. Use the `rapier3d`
   this crate re-exports. What everybody should know of a player, such as a name, travels as their
   profile (`Simulation::set_player_profile`). A body the game places rather than moves (a respawn)
   says so with `teleported`, so it is not drawn sliding there.
2. **The server:** `lsk_server::run(options, world)`. `Options::parse` takes a closure for options
   of the game's own.
   `options.description` is what the server tells anyone who asks what it is (the QUERY of
   PROTOCOL.md, which may be broadcast on a local network), for a list of servers to choose from.
3. **The plugin:** the world's C interface, exported with
   `lsk_net::export_world_abi! { prefix: "game", world: YourWorld, new: |data| ..., pose: ... }`
   (`new` makes a world from the game's data, such as a map, or says why it cannot; `pose` turns the
   simulation's poses into Unity's space, `lsk_net::world_abi::unity_pose` for Rapier's), plus
   whatever the game draws of its world: functions taking a world handle, in a table of the game's
   own (`plugin/src/lib.rs` is the example), each in `world_abi::guard`, so that a mistake in one ends
   a race and not the program. The macro also adds a test of the input codec.
4. **In Unity:** a class that finds the two tables (the kit's is `LskWorldApi`); then the kit's
   `RaceClient`, `RoomConnection` and `ServerFinder` do the rest (see the kit's `Docs/SCRIPTING.md`,
   "Networking").

The game's `Cargo.toml` takes the kit's crates from one commit of this repository (`git` and `rev`). **While both are being
changed,** cargo takes them from a folder instead with a `.cargo/config.toml` in the game's workspace, here for a checkout of
the kit beside the game's repository:

```toml
[patch."https://github.com/fresolina/unity-starter-kit.git"]
lsk-destruction = { path = "../../unity-starter-kit/server/destruction" }
lsk-net = { path = "../../unity-starter-kit/server/net" }
lsk-record = { path = "../../unity-starter-kit/server/record" }
lsk-server = { path = "../../unity-starter-kit/server/server" }
```

List every crate of the kit's that the game uses. Commit neither this file nor the `Cargo.lock` that cargo writes while it is
there, which names no commit. (A `path` in `Cargo.toml` would be changed code of the game's libraries, see below.)

## Libraries that are out of date

The libraries that Unity loads are built by hand and committed, so they can be forgotten after a change. With `lsk-record`
`cargo test` fails then, without Unity and without building them. In the folder of the crate that makes them lies a record,
`libraries.txt`: a text with the hashes of the code they were built from, of the kit's code in them and of the libraries
themselves. A changed test, other line ends or another commit of the kit with the same code need no new libraries. That crate

1. has `lsk-record` in its `[dev-dependencies]`, from the same commit of the kit as `lsk-net`;
2. calls `Libraries::check` in its test `tests/libraries.rs`, with what the libraries are built from (`plugin/tests/libraries.rs`
   is the kit's).

And the game has a script, such as `build-plugin.ps1` here, that says which libraries there are and where they go. The rest is done
by `record/build-libraries.ps1`: it builds them, copies them once every build has worked, and has the test write the record. A
game's script asks cargo where the kit is:

```powershell
[Console]::OutputEncoding = [Text.Encoding]::UTF8 # as cargo writes
$metadata = cargo metadata --format-version 1 | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw 'cargo metadata failed.' }
$kit = Split-Path ($metadata.packages | Where-Object name -eq 'lsk-record').manifest_path
& "$kit\build-libraries.ps1" -RecordOnly:$RecordOnly -Package game-net -Libraries "$plugins\x86_64\game_net.dll", "$plugins\WebGL\libgame_net.a"
```

**The record knows only what the test names,** and nobody hears of a change in anything else:

- a file that the code takes in with `include_str!` or `include_bytes!`, a `build.rs`, the compiler's version in a
  `rust-toolchain.toml`: name such files in `from` too;
- settings in `.cargo/config.toml`, and flags in the script: put in `Cargo.toml` what can be there, and build the libraries again
  after changing the rest;
- features on a line of `Cargo.toml` with the kit's address, which does not count, as another commit there may well have the same
  code: switch them on where the crate is used, `lsk-net = { workspace = true, features = ["..."] }`.

`changed_files` checks the record of anything else that is made from files and committed, such as levels exported from
Unity's scenes. The Editor writes those (the kit's `Docs/SCRIPTING.md`, "Levels that the server reads"). The format, for programs that
write or read a record in another language, is in `record/src/lib.rs`.

## Things that break

`lsk-destruction` is for a `Simulation` with a Rapier world in which explosions blow things to pieces
and bodies knock them over. The pieces are ordinary bodies from a pool of a fixed size, and nothing is sent
about them: every client breaks the same things the same way. The game

1. lists its `BreakableKind`s (what each comes apart into, and how it flies), usually in its level file, and
   checks them with `check_kinds`;
2. inserts a fixed body for each thing that breaks, then the bodies for the pieces (`add_pieces`, which sets how many
   there can be), and makes a `Destruction` of them, which copies of the world share in an `Arc`;
3. keeps a `Rubble` (from `Destruction::rubble`) in its state: in the clone, in `to_bytes`, and in `sync_hash` with
   `Rubble::mix`. `load` refuses one that is not `Destruction::fits`;
4. calls, every tick, `tidy`, `blast` for each explosion and `falling` before the physics, and `landed_on`, `knock_away` and
   `knock_over` after it. `mend` makes everything whole again.

Heavy pieces are in everybody's way. Light ones make way for the bodies that the game gives to `knock_away`: a piece flies ahead
of such a body and to the side, and the body feels nothing. Leave `LIGHT_PIECES` out of the filter of its collider, so that the
two do not collide as well: a ball catches a tyre that lies flat between itself and the ground, and stops dead whatever the two
weigh. (Rapier's dominance groups are no cure: heavy pieces would sink into the light ones they lie on.)

Who did it is a number of the game's own, and so is the seed for how pieces fly: made of what caused it (which player,
which shot), never drawn from the world's dice, so that a client foresees the right pieces.
`destruction/tests/destruction.rs` is a small world that does all of this.

## Rooms

A game whose players meet in small groups (a race of eight, a match of four) runs
`lsk_server::run_rooms(options, game)` instead of `run`. One process then holds many rooms. A
player makes a room and gets its six-digit number; others join by typing the number, or find a
public room in the list. Everyone gets ready, and the room's race runs on a `ServerCore` of its
own; afterwards everyone is back in the room, nobody ready.

The kit owns the rooms, their numbers, the members, Ready, the countdown, the owner (whoever has
been in the room longest), kicks, and the handoff to the race. What the bytes mean is the game's,
through `RoomGame` (`net/src/rooms.rs`): it checks a room's settings (up to 16 bytes, set by the
owner), each member's profile (the same profile the race uses) and member bytes (up to 12: a vote,
say), decides when a room starts (`Start::Not`, `After(ticks)` or `Now`, asked every tick), makes
the race's world and chooses its racers (`create_world`, given secret dice for its choices), says
how a race is going and when it is over, writes the line of the public list, and hands clients a
catalogue (up to 1 kB, fetched once: the maps it has). The client end is the lobby client (the kit's
C# `LobbyClient`, or `net/src/lobby.rs`); the race client is an ordinary race client, made when the
room state says this client races (the kit's `RoomConnection` does that handoff). Both use one
socket: the server passes a race packet to the race of its sender's room, and only if the sender
races in it. The race admits only the racers the room gave it (its roster), each in the slot of its
member index and with the profile it had in the room.

The messages are section 9 of [PROTOCOL.md](PROTOCOL.md), and the handoff section 10.

- **Nothing an address that is not a member is sent is larger than what it sent.** A request
  without the right token (per address, over UDP) is answered with the 9-byte challenge only.
  Denials and room-left messages are smaller than any request; list and catalogue requests are
  padded to the size of their largest answer, and shorter ones are dropped; a query is answered
  as `ServerCore` answers it. Room states are larger than the keep-alive that acknowledges them,
  so they go only to members, who got in with a token-verified create or join.
- **Sessions.** The first verified numbered request from an address makes a session, whether or
  not it gets a room, and 15 seconds without a verified lobby request ends it (race packets do not
  count). Every create and join uses a new nonce, which ends the session's previous membership;
  a leave may carry that new nonce too, so a client that quits while its join is still on the way
  leaves its old room at once. Other requests with any other nonce are dropped, and so is anything
  with one of the session's last four nonces, so a delayed copy from an earlier membership can never
  act on the current one. Numbered requests (create, join, leave, ready, profile, member bytes,
  settings, kick) are handled once: a copy of one already handled gets the answer it got, so a
  wrong number sent three times is one wrong number, and a join arriving after the leave does not
  join again. The client keeps one request on the wire at a time, sends a keep-alive every half
  second, and gives up after 15 seconds of silence.
- **Rate limits.** Five wrong room numbers a minute from one address, and that address may only
  join public rooms (whose numbers are listed anyway; a private number and an absent one get the
  same answer). Over 300 wrong numbers a minute from everyone, an address with any is limited;
  addresses with none still get their lookups. Four new rooms at once from one address, then one
  every ten seconds, and at most four live rooms per address. Ten requests a second per session;
  more are dropped unanswered. One address is an IPv4 address, or an IPv6 /64. **Addresses on
  this machine (loopback) are exempt**, so that test instances do not lock each other out; run
  with `--limit-loopback` to try the limits locally. Behind a proxy that rewrites source
  addresses (Docker's userland proxy, for instance) every client shares one address and one limit.
- **Numbers** come from a secret pseudorandom function, and the race's dice from the same key
  under another label (as do the tokens and each race's tokens: one random key per process, every
  use hashing its own label first, which keeps them as unrelated as separate keys would), so the
  dice a client sees in its world tell it nothing of any room's number. A closed room's
  number is not given out again for ten minutes (as far as a cap of 4096 allows), and a room made
  private gets a new number.
- **Kicks** bar the address from that room for five minutes. A room with one member and nothing
  happening for fifteen minutes is closed.
- **The version check is frozen.** The first ten bytes of a room request (type, magic, version,
  nonce) and the denial with reason 7 (`ROOM_VERSION`) keep their layout in every version, so a
  server can always tell an old client that it is one.
- **Queries.** A server with rooms answers a query with the members in all its rooms as its
  players, and the rooms in use as its player slots.
- **The console** shows rooms, members and races whenever they change, and any tick that takes
  more than 8 ms.

## Trying it without Unity

`bots` is a headless client, or several: full clients over UDP that run around and jump, then
report what their netcode did. It doubles as a load test.

```bash
cargo run --release -p lsk-server --example bots -- 127.0.0.1:7777 --count 8 --seconds 20
```
