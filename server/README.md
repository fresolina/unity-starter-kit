# Network server

The authoritative game server for the starter kit's network demo, and the client-side netcode
Unity loads as a native plugin. Both are built from the same Rust code, so the client predicts
with exactly the simulation the server runs.

| Crate | What it is |
| --- | --- |
| `net/` (`lsk-net`) | The wire protocol and both ends of it (`ServerCore`, `ClientCore`), for any deterministic `Simulation`, and the demo's: an arena in [Rapier](https://rapier.rs). No I/O and no clock, so the tests run a server and clients in one process. |
| `server/` (`lsk-server`) | UDP and WebTransport sockets around `ServerCore`: a library any game's server can run, and the demo's server binary. |
| `plugin/` (`lsk-plugin`) | A C interface over `ClientCore` for Unity (`packages/starter-kit/Runtime/Network`). |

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
| `--max-players <n>` | 16 | Player slots, 1 to 16. |
| `--cert <file>` `--key <file>` | | TLS certificate chain and private key for WebTransport, PEM. |
| `--host <name>` | | Extra name or address for the self-signed certificate. Repeatable. |
| `--keyframe-interval <seconds>` | 0 | Put the server and every client on one common snapshot of the world this often. 0 for never; nothing in normal play needs it. |
| `--selftest <ticks>` | | Print the determinism hash for that many ticks and exit. |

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

The message layouts are documented at the top of `net/src/protocol.rs`. Bump `VERSION` there on
any change to the messages, and `ARENA_VERSION` in `world.rs` on any change to the arena
(`scene.rs`) or its rules (`world.rs`): a client on another version of either is turned away
instead of being resynchronised for ever.

## Changing the game

The arena is data in `net/src/scene.rs`; the player's movement is `World::drive_player` in
`net/src/world.rs`. Unity draws whatever the plugin describes, so neither change needs C# work,
but both ends must be rebuilt:

```bash
cargo test
```

```powershell
./build-plugin.ps1
```

`build-plugin.ps1` builds the plugin for Windows and WebGL and copies it into
`packages/starter-kit/Runtime/Network/Plugins`. Close the Unity Editor first: it keeps the DLL loaded once play
mode has used it. Keep the simulation to `+ - * /` and `sqrt` on `f32`; functions like `sin` come
from each platform's own maths library and would break the determinism.

## Another game on the same netcode

The netcode does not know what it is synchronising. A game of its own is a Rust workspace with
three small crates that depend on these:

1. **The simulation:** a type that implements `Simulation` (`net/src/simulation.rs`), with an input
   type that implements `PlayerInput`. `World` in `net/src/world.rs` is the example. The trait's
   documentation lists what it must promise: exact arithmetic, an exact `Clone`, and all its state
   in `to_bytes` and `sync_hash`. Its `fingerprint` should change with the level and the rules, so
   that a client with other content is turned away. Use the `rapier3d` this crate re-exports. What
   everybody should know of a player, such as a name, travels as their profile
   (`ClientCore::set_profile`, `Simulation::set_player_profile`).
2. **The server:** `lsk_server::run(options, world)`. `Options::parse` takes a closure for options
   of the game's own.
   `options.description` is what the server tells anyone who asks what it is (`protocol::encode_query`,
   which may be broadcast on a local network), for a list of servers to choose from.
3. **The plugin:** a C interface over `ClientCore<YourWorld>`, as `plugin/` is for the demo. In
   Unity, the starter kit's `UdpTransport` carries its datagrams.

## Trying it without Unity

`bots` is a headless client, or several: full clients over UDP that run around and jump, then
report what their netcode did. It doubles as a load test.

```bash
cargo run --release -p lsk-server --example bots -- 127.0.0.1:7777 --count 8 --seconds 20
```
