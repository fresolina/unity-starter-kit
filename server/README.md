# Network server

The authoritative game server for the starter kit's network demo, and the client-side netcode
Unity loads as a native plugin. Both are built from the same Rust code, so the client predicts
with exactly the simulation the server runs.

| Crate | What it is |
| --- | --- |
| `net/` (`lsk-net`) | The deterministic [Rapier](https://rapier.rs) world, the wire protocol, and both ends of it (`ServerCore`, `ClientCore`). No I/O and no clock, so the tests run a server and clients in one process. |
| `server/` (`lsk-server`) | The server binary: UDP and WebTransport sockets around `ServerCore`. |
| `plugin/` (`lsk-plugin`) | A C interface over `ClientCore` for Unity (`package/Runtime/Network`). |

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
world only while somebody is connected, and resets the arena when the last player leaves, so an
idle server uses no CPU. For the certificate, mount the PEM files and pass their paths:

```bash
docker run -d --restart unless-stopped -p 7777:7777/udp -p 7778:7778/udp -v /etc/letsencrypt/live/play.example.com:/cert:ro lsk-server --cert /cert/fullchain.pem --key /cert/privkey.pem
```

The container runs as user 65534, which must be able to read those files.

## How it works

- **One simulation, three builds.** `lsk-net` is compiled into the Linux server, the Windows
  plugin and the WebGL plugin. Rapier is built with `enhanced-determinism`, and the game rules use
  only exact floating-point operations, so the same state and inputs give bit-identical results on
  all three. `lsk-server --selftest 600` and the hash on the demo's HUD show the same number when
  they do.
- **Fixed ticks.** 60 simulation steps a second. A client stamps each input with the tick it is
  for and sends its last three inputs in every packet, so a lost packet costs nothing.
- **Prediction.** The client simulates a few ticks ahead of the server, far enough that its inputs
  arrive just before the server needs them. Each snapshot reports how early they came, and the
  client nudges its clock to hold that at two ticks.
- **Reconciliation.** The server sends a snapshot 20 times a second. The client compares it with
  what it predicted for that tick. Alone on the server they always agree. When another player did
  something unforeseen they differ, and the client rewinds to the snapshot, replays its own inputs
  since, and blends the visible difference out over a few frames.
- **Small snapshots.** State is quantised (positions to a millimetre, rotations to 32 bits) and
  sent as a delta against the last snapshot the client acknowledged, so bodies at rest cost
  nothing. Measured in the tests: about 1.6 kB/s down and 1.1 kB/s up per client with two players
  knocking crates about, under 0.5 kB/s down at rest.
- **Two transports, one protocol.** The same datagrams travel over plain UDP and over WebTransport
  datagrams. A UDP client has to echo a token before it gets a slot, so a forged source address
  can neither occupy one nor make the server send more than it received.

The message layouts are documented at the top of `net/src/protocol.rs`. Bump `VERSION` there on
any change to the messages, the arena (`scene.rs`) or the simulation rules (`world.rs`): a client
on another version is turned away instead of fighting the server over every snapshot.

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
`package/Runtime/Network/Plugins`. Close the Unity Editor first: it keeps the DLL loaded once play
mode has used it. Keep the simulation to `+ - * /` and `sqrt` on `f32`; functions like `sin` come
from each platform's own maths library and would break the determinism.

## Trying it without Unity

`bots` is a headless client, or several: full clients over UDP that run around and jump, then
report what their netcode did. It doubles as a load test.

```bash
cargo run --release -p lsk-server --example bots -- 127.0.0.1:7777 --count 8 --seconds 20
```
