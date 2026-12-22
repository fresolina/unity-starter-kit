# The Acurati Starter Kit network protocol

Version 7. This document is normative: it is enough to write a client (or a server) without
reading the Rust. The Rust implementation is `server/net/src` (`protocol.rs` for the bytes,
`server.rs` and `rooms.rs` for the server, `client.rs` and `lobby.rs` for the reference clients);
the kit's C# client is `packages/starter-kit/Runtime/Network`. Change this document, `protocol.rs`
and the golden vectors (section 12) together.

Every constant is given with the name the Rust code uses (and the C# code in `NetProtocol`), so
both sides can be searched for it.

Contents:

1. [Conventions](#1-conventions)
2. [Message types](#2-message-types)
3. [Discovery](#3-discovery)
4. [Race session: handshake](#4-race-session-handshake)
5. [Race messages](#5-race-messages)
6. [The simulation as the protocol sees it](#6-the-simulation-as-the-protocol-sees-it)
7. [Client algorithm](#7-client-algorithm)
8. [What a client may rely on from the server](#8-what-a-client-may-rely-on-from-the-server)
9. [Lobby (rooms)](#9-lobby-rooms)
10. [One socket for lobby and race](#10-one-socket-for-lobby-and-race)
11. [Transports](#11-transports)
12. [Versions and compatibility](#12-versions-and-compatibility)
13. [A worked session](#13-a-worked-session)

---

## 1. Conventions

- **One message per datagram.** The first byte is the message type. Everything is little-endian.
- **Size.** Nothing either end sends is larger than `MAX_DATAGRAM` = 1100 bytes (below the
  1200-byte QUIC minimum MTU less its overhead, so every message fits one WebTransport datagram as
  well as one UDP packet), **with one exception**: an EVENTS message whose first tick alone does not
  fit is sent whole anyway (a tick is never split, and the first tick always goes, or a client
  waiting for it could never move on). A desktop client must therefore be able to receive UDP
  datagrams up to the UDP maximum (65507 bytes), and its EVENTS decoder has no 1100-byte check.
  Over WebTransport such a datagram cannot be sent at all; a game keeps one tick's events under
  1100 bytes (a keyframe must fit, see section 6).
- **Length-prefixed bytes** ("bytes, at most N"): a `u8` length, then that many bytes. The encoder
  cuts what it is given to N (and to 255); a decoder rejects a length over N.
- **Wrapping comparisons.** Sequence numbers (`u16`), epochs (`u8`) and room revisions (`u16`)
  wrap. "`a` is `b` or newer" is `(a - b) as i16 >= 0` for `u16` and `(a - b) as i8 > 0` for "newer
  than" on `u8`, with the subtraction wrapping. Ticks are `u32` and never wrap in practice (two
  years at 60 Hz).
- **Decoding.** A decoder rejects (returns "nothing") a message that ends early, has a length over
  its cap, or a value outside its range; such a datagram is dropped whole. Trailing bytes after a
  complete message are ignored by every decoder unless this document says otherwise.

Constants:

| Name | Value | Meaning |
|---|---|---|
| `MAGIC` | `0x314B534C` (`"LSK1"`, bytes `4c 53 4b 31`) | In HELLO, QUERY and every room request |
| `VERSION` | 7 | The protocol version |
| `TICK_HZ` | 60 | Simulation steps per second |
| `TICK_DT` | `1.0 / 60` as `f32` | Seconds per step |
| `REPORT_INTERVAL` | 3 | The server sends news at most every 3 ticks |
| `MAX_PLAYERS` | 16 | Player slots; the player in slot `s` is body `s` |
| `MAX_DATAGRAM` | 1100 | Largest datagram (one exception above) |
| `MAX_PROFILE` | 48 | Bytes of a player's profile |
| `QUERY_SIZE` | 64 | A query is padded to this; a shorter one is not answered |
| `MAX_DESCRIPTION` | 51 (`QUERY_SIZE - 13`) | Bytes of a server's description |
| `MAX_INPUT_CHANGES` | 32 | Input changes in one update |
| `MAX_INPUT_SIZE` | 31 | Bytes of one input (section 6) |
| `NO_WORLD` | `0xFFFFFFFF` | An update's `ack` while the client has no world |
| `LEAD_UNKNOWN` | -128 | An events message's lead before the server has heard the client's clock |
| `HASH_INTERVAL` | 60 | Worlds are hashed at every tick that is a multiple of 60 |
| `STATE_CHUNK_SIZE` | 1000 | Bytes of a world state per chunk |
| `MAX_STATE_CHUNKS` | 4096 | More chunks than this is not a state (4 MB) |
| `MAX_SETTINGS` | 16 | A room's settings |
| `MAX_MEMBER_BYTES` | 12 | A member's bytes besides its profile (a vote) |
| `MAX_RACE_BYTES` | 8 | What a room's race is (which map) |
| `MAX_STATUS` | 8 | A race's status (a lap count) |
| `MAX_LISTING` | 32 | One line of the public list |
| `ROOMS_PER_PAGE` | 15 | Rooms on a page of the list |
| `MAX_CATALOG` | 1024 | The game's server-wide catalogue |
| `ROOM_FIRST`, `ROOM_LAST` | 100000, 999999 | Room numbers: six digits, no leading zero |
| `ROOM_REQUEST_HEADER` | 17 | Bytes of a room request before its body |
| `ROOM_STATE_MAX` | 1081 (`57 + 16 * 64`) | The largest room state |
| `ROOM_LIST_MAX` | 1000 (`10 + 15 * 66`) | The largest page of the list |
| `ROOM_CATALOG_MAX` | 1031 (`7 + 1024`) | The largest catalogue message |
| `LIST_REQUEST_SIZE` | 1000 | A list request is padded to this |
| `CATALOG_REQUEST_SIZE` | 1031 | A catalogue request is padded to this |

## 2. Message types

Sizes include the type byte. "Fixed" sizes are exact; others give the range.

| Type | Name | Direction | Size | Handled by |
|---|---|---|---|---|
| `0x01` | HELLO | client → server | 15 to 63 | race |
| `0x02` | CONNECT | client → server | 10 to 58 | race |
| `0x03` | UPDATE | client → server | 12 to 23 + 32 × (2 + input size) | race |
| `0x04` | DISCONNECT | client → server | 5 | race |
| `0x05` | QUERY | client → server (may be broadcast) | 64 | discovery |
| `0x06` | ROOM_REQUEST | client → room server | 17 to 1031 | lobby |
| `0x81` | CHALLENGE | server → client | 9 | race |
| `0x82` | WELCOME | server → client | 7 | race |
| `0x83` | EVENTS | server → client | 11 to 1100 (larger: section 1) | race |
| `0x84` | DENIED | server → client | 6 | race |
| `0x85` | STATE | server → client | 6 to 1006 | race |
| `0x86` | INFO | server → client | 18 | race |
| `0x87` | SERVER | server → client | 13 to 64 | discovery |
| `0x88` | ROOM_CHALLENGE | room server → client | 9 | lobby |
| `0x89` | ROOM_STATE | room server → member | 29 to 1081 | lobby |
| `0x8A` | ROOM_DENIED | room server → client | 9 | lobby |
| `0x8B` | ROOM_LIST | room server → client | 10 to 1000 | lobby |
| `0x8C` | ROOM_CATALOG | room server → client | 7 to 1031 | lobby |
| `0x8D` | ROOM_LEFT | room server → client | 7 | lobby |

A client routes every datagram it receives by its first byte: `0x81`–`0x86` to the race client,
`0x87` to discovery, `0x88`–`0x8D` to the lobby client, anything else is dropped (section 10).

## 3. Discovery

A client finds servers by asking whoever listens at an address what it is, without connecting.

QUERY (`0x05`), exactly 64 bytes:

| Offset | Field |
|---|---|
| 0 | `u8` 0x05 |
| 1 | `u32` `MAGIC` |
| 5 | `u32` nonce (random per asker) |
| 9 | zeros up to 64 bytes |

SERVER (`0x87`), the answer:

| Offset | Field |
|---|---|
| 0 | `u8` 0x87 |
| 1 | `u32` nonce: the query's |
| 5 | `u8` version: the server's `VERSION` |
| 6 | `u32` id: random per server process |
| 10 | `u8` players |
| 11 | `u8` max players |
| 12 | bytes, at most `MAX_DESCRIPTION`: the description, the game's (text, a map name) |

Rules:

- **A query shorter than `QUERY_SIZE` is not answered**, so the answer (at most 64 bytes) is never
  larger than the question: a forged source address cannot use a server to multiply traffic. The
  server checks the magic, not the padding.
- `players` / `max_players`: on a one-world server, players connected and player slots; on a room
  server, members in all rooms and rooms in use.
- `id` tells one server heard at two addresses (loopback and a LAN address, say) from two servers.
- A client is **compatible** when the `version` is its own; another version cannot be joined.

Client behaviour (the kit's `ServerFinder`): ask every `AskInterval` = 1 s; ask this computer
(loopback), every local network's broadcast address (IPv4, interfaces up, not loopback, not
169.254/16, plus 255.255.255.255) and the known hosts, over one unconnected UDP socket; browsers
cannot broadcast, so a WebGL client opens one WebTransport session per known host and asks over it.
Drop answers whose nonce is not the finder's. Keep a server at the first address it was heard at.
Forget a server not heard for `ForgetAfter` = 3.5 s. The round trip is the time from the last
question to the answer.

## 4. Race session: handshake

A race session is one client playing in one server's world: a one-world server
(`lsk-server`'s default), or the race of a room (section 10).

Client to server:

**HELLO** (`0x01`):

| Offset | Field |
|---|---|
| 0 | `u8` 0x01 |
| 1 | `u32` `MAGIC` |
| 5 | `u8` `VERSION` |
| 6 | `u32` nonce: random per session; tells this session's replies from an earlier one's on the same address |
| 10 | `u32` fingerprint of the client's world (section 6) |
| 14 | bytes, at most `MAX_PROFILE`: the profile, what every player is told of this one (a name, a car) |

**CONNECT** (`0x02`): the HELLO again, with the server's token, once a CHALLENGE has said it.

| Offset | Field |
|---|---|
| 0 | `u8` 0x02 |
| 1 | `u32` nonce |
| 5 | `u32` token: the CHALLENGE's |
| 9 | bytes, at most `MAX_PROFILE`: the profile |

**DISCONNECT** (`0x04`): `u8` 0x04, `u32` nonce. The server acts on it only when the nonce is
the one of the session it holds for that address, so a goodbye of an old session cannot end a new
one.

Server to client:

| Message | Layout |
|---|---|
| **CHALLENGE** (`0x81`) | `u32` nonce, `u32` token |
| **WELCOME** (`0x82`) | `u32` nonce, `u8` slot, `u8` tick rate (always 60) |
| **DENIED** (`0x84`) | `u32` nonce, `u8` reason: `DENIED_VERSION` = 1 (another version, or another fingerprint), `DENIED_FULL` = 2 (no free slot), `DENIED_NOT_INVITED` = 3 (the server admits only the players it was told to expect, a room's race, and this is not one) |

Server rules:

- A HELLO with another magic is dropped. With another `VERSION` or fingerprint: DENIED 1.
- **Over UDP** a sender has to prove it owns its address: a HELLO gets a CHALLENGE with a token
  (a keyed hash of the address and the nonce), and only a CONNECT that echoes it is admitted. So a
  forged source address can neither take a slot nor be sent anything larger than it sent (a
  CHALLENGE is 9 bytes, a HELLO at least 15). **Over WebTransport** the transport has already
  proved the address: the HELLO itself admits the client, and no CHALLENGE is sent.
- Admitted: a WELCOME with the slot, or DENIED 2 when every slot is taken (DENIED 3 for a peer not
  on a race's roster; nothing at all for one on the roster whose earlier session is still leaving
  the world, which asks again). An admitting request (a CONNECT, or over WebTransport a HELLO) from
  a peer already admitted under the same nonce is answered with the WELCOME again (it was lost);
  under another nonce, the old session ends and the new one starts.

Client states (the numbers are the kit's, in Rust's `ClientState` and C#'s `NetworkState`):
Idle 0, Connecting 1, Connected 2, Disconnected 3, DeniedFull 4 (C# `ServerFull`), DeniedVersion 5
(`VersionMismatch`), DeniedNotInvited 6 (`NotInvited`).

Client timing, exactly as `client.rs` has it (each `update(dt)` first clamps `dt` to [0, 0.25]):

- `connect(nonce)` resets everything (section 7), goes to Connecting, and sets the hello timer to
  `HELLO_INTERVAL` = 0.25 s, so **the first HELLO goes on the first update**.
- In Connecting, each update adds `dt` to `silence` and to the hello timer. **When `silence > 5`
  (`TIMEOUT`, strict) the client gives up** (Disconnected). Otherwise, when the hello timer reaches
  0.25 s it is set to 0 and a HELLO is queued, or a CONNECT once a token is known.
- **The handshake replies are read leniently**, field by field, ignoring trailing bytes:
  - CHALLENGE: needs the nonce and the token; ignored unless the nonce is the client's. Stores the
    token and sets the hello timer to 0.25, so the CONNECT goes on the next update. **A CHALLENGE
    does not reset `silence`**: a server that only challenges is given up 5 s after `connect`.
  - WELCOME: needs nonce, slot and rate, else ignored; ignored unless the nonce is the client's. A
    slot of 16 or more, or a rate other than 60, is DeniedVersion. Otherwise: Connected, the slot
    is stored, `silence` = 0, and the hello timer = 0.25 (ask for the world at once).
  - DENIED: needs only the nonce; ignored unless it is the client's. Reason 2 is DeniedFull, 3 is
    DeniedNotInvited, **anything else, or no reason byte at all, is DeniedVersion**.
- `disconnect()`: from Connected it queues a DISCONNECT; from Connected or Connecting it goes to
  Disconnected. **From Connecting nothing is sent.**
- In Connected, `silence` grows by `dt` each update and is reset by every EVENTS message and every
  STATE chunk; at `silence > 5` the client is Disconnected.

## 5. Race messages

### UPDATE (`0x03`), client to server

| Offset | Field |
|---|---|
| 0 | `u8` 0x03 |
| 1 | `u32` now: the newest tick the client has simulated an input for |
| 5 | `u32` ack: the client holds the server's world as of this tick, every event before it applied; `NO_WORLD` while it has none |
| 9 | `u8` epoch: which state transfer that world came from (section 7) |
| 10 | `u8` flags: 1 a hash follows, 2 the state is wanted again, 4 loading progress follows, 8 server info is wanted |
| 11 | flag 1: `u32` hash tick, `u32` hash |
| | flag 4: `u8` epoch being loaded, `u16` chunks received without a gap |
| | `u8` change count, at most `MAX_INPUT_CHANGES` |
| | per change: `u16` ticks before `now` (`now - tick`, at most 65535), the input (input size bytes) |

The changes are the input changes the server has not confirmed, oldest first; of more than 32
only the newest 32 are written. The header is at most 23 bytes (`UPDATE_HEADER_MAX`). A decoder
rejects a count over 32. The smallest update (no world, nothing else) is 12 bytes.

### EVENTS (`0x83`), server to client

Everything that happened in the ticks `from..to` (`to` excluded):

| Offset | Field |
|---|---|
| 0 | `u8` 0x83 |
| 1 | `u32` to |
| 5 | `u16` to − from (a decoder rejects it when it is larger than `to`) |
| 7 | `i8` lead: how many ticks early the client's last update arrived, or `LEAD_UNKNOWN` |
| 8 | `i16` input ack − to, clamped to [−32768, 32767]; a decoder computes `input_ack = max(0, to + value)` |
| 10 | `u8` event count |
| 11 | per event: `u16` tick − from, `u8` code, the body |

Event codes:

| Code | Event | Body |
|---|---|---|
| `0x00`–`0x0F` | input: the player in slot `code` holds these controls from this tick on | the input (input size bytes) |
| `0x10`–`0x1F` | leave: the player in slot `code − 0x10` is gone | — |
| `0x20`–`0x2F` | join: a player has taken slot `code − 0x20` | bytes, at most `MAX_PROFILE`: the profile |
| `0xFF` | keyframe: the world is this, exactly | `u16` length, then the world's own bytes |

Any other code rejects the message. A decoder checks every event before using any (a malformed
one rejects the whole message). The events are in tick order. **A tick is never split across
messages**: the encoder writes the events of `from..to` that fit 1100 bytes and 255 events, cuts at
a tick boundary, and sets `to` to the first tick it left out (so a client that is far behind
catches up over several messages); the first tick always goes whole, however large. A quiet stretch
costs 11 bytes.

### STATE (`0x85`), server to one client

One chunk of a complete world state (the world's `to_bytes`):

| Offset | Field |
|---|---|
| 0 | `u8` 0x85 |
| 1 | `u8` epoch: tells this transfer from any earlier one to the same client |
| 2 | `u16` total chunks, 1 to `MAX_STATE_CHUNKS` |
| 4 | `u16` index, below total |
| 6 | the chunk's bytes, at most `STATE_CHUNK_SIZE`: the rest of the datagram |

A decoder rejects a total of 0 or over 4096, an index not below the total, or more than 1000
bytes. Every chunk but the last carries exactly 1000 bytes; the state is the chunks concatenated in
index order.

### INFO (`0x86`), server to client, 18 bytes

How the server is doing, once a second to a client whose updates say flag 8. For display only.

| Offset | Field |
|---|---|
| 0 | `u8` 0x86 |
| 1 | `u8` players, `u8` player slots, `u8` bodies awake |
| 4 | `u16` microseconds per tick (0: not measured) |
| 6 | `u32` seconds with at least one player connected |
| 10 | `u16` states sent, `u16` keyframes, `u16` worlds found wrong (desyncs), `u16` events held |

## 6. The simulation as the protocol sees it

- **Ticks.** A world's tick counts its steps. **The input for tick `t` drives the step from `t` to
  `t + 1`.** The events of tick `t` apply at the start of tick `t`, before that step, in message
  order.
- **Order of a tick's events**, which is the server's: all leaves, then for each slot in order its
  join (with its profile) followed by its input change; an input is logged only when it differs
  from the world's input for that slot. A keyframe clears everything before it and replaces the
  world and everything else of its tick: the server rebuilds its own world from the keyframe it
  sends.
- **Inputs are opaque**: `SIZE` bytes (`PlayerInput::SIZE`), the same for every input of a game,
  `1 <= SIZE <= MAX_INPUT_SIZE` = 31 (the largest update, a 23-byte header and 32 changes of
  `2 + SIZE` bytes, must fit 1100). Two inputs are equal when their bytes are. A game's input codec
  must be a bijection on `SIZE` bytes (`encode(decode(b)) == b` for every `b`), because a client
  outside Rust compares and carries bytes and never decodes them.
- **The world's own bytes** (a state, a keyframe, a profile) are opaque to the protocol. A keyframe
  must fit one datagram with its event (the server's world decides what goes in it).
- **The fingerprint** in HELLO identifies the map and the rules (the game's `fingerprint()`). A
  client and a server only talk when theirs are equal.
- **The sync hash** (the game's `sync_hash()`) of two worlds at one tick is equal when they will go
  on identically. Clients report it at every multiple of `HASH_INTERVAL` (section 7).
- **"Player slot `s` is body `s`"**: the world's first 16 bodies are the player slots; a slot not
  in use is a body not in the world.

## 7. Client algorithm

This section is normative for a client that predicts (the kit's `RaceClient` and `ClientCore`):
the differential test of the C# client holds it to `client.rs` datagram for datagram.

### State

- **blank**: an untouched world of the map. **confirmed**: the server's world as far as it has
  been told, none until the first state. **predicted**: what is drawn, a few ticks ahead.
- `synced` (false until the prediction has been started from a confirmed world), `accumulator`,
  `time_scale` (1), `stall`, `lead_cooldown`.
- `inputs[WINDOW]`: the input recorded for each recent tick, labelled with its tick;
  `hashes[WINDOW]`: the predicted world's hash at each recent tick, labelled. `WINDOW` = 128. **Both
  start labelled `0xFFFFFFFF`** (so tick 0 is not mistaken for one recorded). **The input is recorded
  under the tick before the step, the hash under the tick after it.**
- `changes`: input changes the server has not confirmed, oldest first (never dropped).
- `current_input`, `last_sent_input`: both start as the input an untouched world holds
  (`get_input` of slot 0 of a blank world, never assumed to be zeros or the type's default): what
  the server's world holds for a slot nobody has sent an input for. `connect` resets them.
- `ack_due`, `ticks_since_send`, `hash_report` (none), `wants_state`, `unusable_packets`,
  `epoch` (0 before the first transfer), `loading` (none), the drawing state (`previous` poses,
  per-body `offsets` and `turns`).

### Float arithmetic

Every timer and clock value is `f32`, and each operation below is rounded to `f32` (the C# port
casts each one to `float`, since a runtime may keep floats at a higher precision otherwise):

```text
dt          = clamp(dt, 0, 0.25)
silence     = silence + dt                     (likewise the hello timer)
accumulator = min(accumulator + dt * time_scale, MAX_CATCH_UP)     MAX_CATCH_UP = 0.25
accumulator = accumulator - TICK_DT            (per tick taken)
round_trip_ms = (max(0, (now - base) - lead) as f32) * TICK_DT * 1000   (left to right)
view_fraction = clamp(accumulator / TICK_DT, 0, 1)
time_scale  = clamp(1 - 0.01 * (error as f32), 0.95, 1.05)
```

### update(dt), in Connected

```text
silence += dt; if silence > 5: Disconnected; return
if not synced:
    hello_timer += dt
    if ack_due or hello_timer >= 0.25: hello_timer = 0; send_update()
    return
accumulator = min(accumulator + dt * time_scale, 0.25)
while accumulator >= TICK_DT:
    accumulator -= TICK_DT
    if stall > 0: stall -= 1; ticks_since_send += 1          (cooldown NOT decremented)
    else: predict_tick()
    send_if_due()                                            (after every tick, stalled or not)
```

`predict_tick()`:

```text
t = predicted.tick
inputs[t % 128] = (t, current_input)
if current_input != last_sent_input:
    last_sent_input = current_input; changes.push((t, current_input)); ack_due = true
previous = the predicted poses; predicted.set_input(slot, current_input); predicted.step()
hashes[(t+1) % 128] = (t + 1, predicted.sync_hash())
offsets *= 0.85; turns = slerp(identity, turn, 0.85)     OFFSET_DECAY
a body the step placed (teleported) gets offset 0 and turn identity
lead_cooldown = max(0, lead_cooldown - 1); ticks_since_send += 1
```

`send_if_due()`: send an update when `ack_due`, or when changes are unconfirmed and
`ticks_since_send >= 3` (`RESEND_TICKS`), or when `ticks_since_send >= 15` (`KEEPALIVE_TICKS`).

`send_update()`: `now = predicted.tick - 1` (0 at tick 0); `ack = confirmed.tick` or `NO_WORLD`;
the current `epoch`; loading progress while loading; the hash report and `wants_state` are
**taken** (cleared) by the send; `wants_info` as set; the changes. Then `ticks_since_send = 0`,
`ack_due = false`.

### receive

- INFO in Connected: kept only while server info is wanted (a report arriving after the client
  stopped asking is dropped). Switching wanting on from off sets `ack_due`; off forgets the info.
- STATE in Connected: `receive_chunk`. EVENTS in Connected: `receive_events`.

`receive_chunk(chunk)`:

```text
silence = 0
current = loading.epoch if loading else epoch
if chunk.epoch != current or not loading:
    if (chunk.epoch - current) as i8 <= 0: return     (a straggler of this transfer or an earlier one)
    loading = new transfer (chunk.epoch, chunk.total chunks, none in)
if chunk.index >= loading.total: return
keep the chunk unless already kept
have = chunks received without a gap
ack_due = true                                          (tell the server how far we are)
if have < total: return
loading = none; bytes = the chunks concatenated in index order
if confirmed = blank.load(bytes):
    snapshots += 1; epoch = transfer's epoch; hash_report = none; unusable_packets = 0
    resynchronise()
else: wants_state = true                                (not a world: ask the server to start over)
```

`receive_events(m)`:

```text
silence = 0; packets += 1
pop changes while change.tick <= m.input_ack
behind = no confirmed world, or confirmed.tick <= m.from
if behind and the first event is a keyframe at m.from:
    confirmed = blank.load_keyframe(m.from, bytes)     (none if it does not load); snapshots += 1
if no confirmed world: return
if m.to <= confirmed.tick: return                      (old news: after the keyframe check)
if m.from > confirmed.tick:                            (a gap)
    unusable_packets += 1
    if unusable_packets >= 20: unusable_packets = 0; wants_state = true; ack_due = true
    return
unusable_packets = 0
skip events with tick < confirmed.tick                 (applied already)
while confirmed.tick < m.to:
    apply the events of this tick, in order:
        input: set_input(slot, input); leave: set_player_active(slot, false)
        join: set_player_active(slot, true) then set_player_profile(slot, profile)
        keyframe: confirmed = blank.load_keyframe(tick, bytes) if it loads; snapshots += 1
    confirmed.step()
    if confirmed.tick % 60 == 0: hash_report = (tick, confirmed.sync_hash())
ack_due |= any event was applied
reconcile(m.lead)
```

`reconcile(lead)`:

```text
base = confirmed.tick; now = predicted.tick
if not synced or base > now or now - base >= 128: resynchronise(); return
if lead != LEAD_UNKNOWN: stats.lead = lead; round_trip_ms = (see above)
if hashes[base % 128] != (base, confirmed.sync_hash()):
    before = each body's drawn pose (pose + offset, turn * rotation)
    predicted = copy of confirmed
    for t in base..now: step with inputs[t % 128] if its label is t, else current_input
                        (recording each hash, as predict_tick does)
    corrections += 1; replayed += now - base
    per body: jump = before - now pose; blend when |jump| <= MAX_BLENDED_CORRECTION
        (the world's, 2 m by default): offset = jump, turn = normalize(before_rot * inverse(rot));
        else offset 0, turn identity
    bodies the last step placed: offset 0, turn identity
if lead != LEAD_UNKNOWN: steer_clock(lead)
```

`steer_clock(lead)`, with `TARGET_LEAD` = 2:

```text
error = lead - 2
if lead_cooldown == 0 and error <= -3:  advance(min(-error, 30)); time_scale = 1
elif lead_cooldown == 0 and error >= 6: stall = min(error, 30); lead_cooldown = 30 + stall; time_scale = 1
else: time_scale = clamp(1 - 0.01 * error, 0.95, 1.05)
```

`advance(n)`: `predict_tick` n times (each decrementing the cooldown), then `lead_cooldown = 30`
and `ack_due = true`.

`resynchronise()` (on the first world, and whenever the prediction is too far from the confirmed
world to replay):

```text
predicted = copy of confirmed; synced = true; stall = 0; accumulator = 0; time_scale = 1
changes.clear()
last_sent_input = confirmed.input(slot)        (the server holds our input as the world has it)
hashes all = (0xFFFFFFFF, 0)                   (the input history is kept)
advance(TARGET_LEAD + 2)                       (start 4 ticks ahead; the cooldown is then 30)
previous = the predicted poses; offsets 0; turns identity
ack_due = true
```

### Drawing

`view_fraction` as above. A body is drawn at `lerp(previous, now pose, view_fraction) + offset`,
rotated `turn * slerp(previous rotation, rotation, view_fraction)`; a body the last step placed
(the world's `teleported`) is drawn at its pose, with nothing interpolated or blended. Drawing is
not part of determinism: Rust's slerp is approximate, and the C# client's differs from it by up
to a few 1e-4 per quaternion component.

## 8. What a client may rely on from the server

From `server.rs` (each race runs one `ServerCore`):

- **Events** go to each client every `REPORT_INTERVAL` = 3 ticks while there is news for it (events
  from what it has confirmed on), otherwise every 15 ticks (`KEEPALIVE_TICKS`). They start at what
  the client acknowledges (its `ack`), or at the tick of the state it is loading, and never before
  the last keyframe.
- A client that says nothing for 5 s (`TIMEOUT_TICKS` = 300) is dropped.
- The server **never rewinds**: an input change made for a tick already past takes effect at the
  server's current tick, and that is the tick every client is told. Changes more than 120 ticks
  ahead of the server (`MAX_INPUT_LEAD`) are not believed; at most 256 (`MAX_PENDING_INPUTS`) wait.
- **Input changes count from any update**, whatever world the client has. Everything else in an
  update counts only when its `ack` is not `NO_WORLD` and its epoch is the current transfer's:
  then the transfer is done once `ack` reaches its tick; `ack` moves forward; and, from an update
  whose `now` is at least the newest seen, `input_ack = now` and
  `lead = clamp(now - server tick, -127, 127)`. So both stay `LEAD_UNKNOWN` / 0 through a state
  transfer, and a lead is the value computed when that update arrived (the server sends it
  unchanged until the next such update, even after the client has gone quiet).
- **Hashes** of its own world at every multiple of 60 are kept for 16 reports (`HASHES_KEPT`). A
  client's report that differs (and is newer than the last keyframe) counts a desync and sends that
  client alone the state again.
- **State transfer**: the state is taken at the start of a tick, before that tick's events; the
  client then follows from that tick. A join, a repair, or a request (flag 2) starts one, at most
  once a second at the client's own request (`STATE_COOLDOWN`). Chunks are paced: 4 a tick
  (`CHUNKS_PER_TICK`), at most 48 beyond what the client has confirmed (`CHUNK_WINDOW`), and that
  window again after 12 ticks with no progress (`CHUNK_RESEND_TICKS`). A keyframe sent while a
  transfer runs restarts the transfer.
- **Keyframes** are sent on request or on a schedule (`set_keyframe_interval`); nothing in normal
  play needs them.
- **INFO** once a second while asked for (flag 8 keeps it coming for 2 s).
- An empty server's world stands still until somebody connects.

## 9. Lobby (rooms)

A room server (`rooms.rs`) holds many small games: players make a room, others join it by its
six-digit number or find it in the public list, they get ready, and the room's race runs on its
own `ServerCore`. What a room's bytes mean (settings, votes, which map) is the game's.

### Requests (`0x06`)

Every request starts with a 17-byte header. **The first ten bytes (type, magic, version, nonce)
are frozen across all versions**, so any later server can tell a client of an older version that
it is one.

| Offset | Field |
|---|---|
| 0 | `u8` 0x06 |
| 1 | `u32` `MAGIC` |
| 5 | `u8` `VERSION` |
| 6 | `u32` nonce: the lobby session (a new one for every create and join) |
| 10 | `u32` token: the ROOM_CHALLENGE's, or 0 before the server has said one |
| 14 | `u16` seq |
| 16 | `u8` op |
| 17 | the op's body |

| Op | Name | Body | Numbered |
|---|---|---|---|
| 1 | create | `u8` public (0 or 1), `u8` max members (2 to 16), settings (bytes, at most 16), profile (at most 48), member bytes (at most 12) | yes |
| 2 | join | `u32` room number, profile, member bytes | yes |
| 3 | leave | — | yes |
| 4 | ready | `u8` 0 or 1 | yes |
| 5 | profile | profile | yes |
| 6 | member bytes | member bytes | yes |
| 7 | settings (owner) | `u8` public, `u8` max, settings | yes |
| 8 | keep-alive | `u16` the newest room revision received; its seq is the newest request answered | no |
| 9 | list | `u16` page, then zeros up to `LIST_REQUEST_SIZE` | no |
| 10 | catalogue | zeros up to `CATALOG_REQUEST_SIZE` | no |
| 11 | kick (owner) | `u8` member index | yes |

A flag other than 0 or 1, or a length over its cap, is malformed (a numbered request is then
answered ROOM_DENIED 4).

### Answers

| Message | Layout |
|---|---|
| ROOM_CHALLENGE (`0x88`) | `u32` nonce, `u32` token: to be put in every request from this address |
| ROOM_DENIED (`0x8A`) | `u32` nonce, `u16` seq of the request refused (0 for `ROOM_VERSION`), `u8` reason, `u8` seconds to wait (for 3 and 8) |
| ROOM_LEFT (`0x8D`) | `u32` nonce, `u16` seq of the newest request handled: you are in no room |
| ROOM_CATALOG (`0x8C`) | `u32` nonce, `u16` length (at most 1024), the game's bytes |
| ROOM_LIST (`0x8B`) | `u32` nonce, `u16` page, `u16` public rooms in all, `u8` count (at most 15), per room: `u32` number, `u8` members, `u8` max, `u8` phase, settings (bytes ≤ 16), status (≤ 8), listing (≤ 32) |
| ROOM_STATE (`0x89`) | see below |

**The version denial is frozen**: `8A`, the request's nonce, seq 0, reason 7, 0
(`8a 44 33 22 11 00 00 07 00` for nonce `0x11223344`).

Denial reasons:

| Reason | Name | What a player should be shown |
|---|---|---|
| 1 | `ROOM_NO_ROOM` | No room has that number |
| 2 | `ROOM_FULL` | The room is full |
| 3 | `ROOM_RATE_LIMITED` | Too many wrong numbers or new rooms: wait the seconds given |
| 4 | `ROOM_BAD_REQUEST` | Refused by the game, malformed, or not possible now (Ready while racing) |
| 5 | `ROOM_SERVER_FULL` | The server is busy (too many rooms or sessions): try later |
| 6 | `ROOM_NOT_OWNER` | Only the room's owner may do that |
| 7 | `ROOM_VERSION` | The server runs another version: update the game |
| 8 | `ROOM_BANNED` | Kicked from that room: wait the seconds given |

ROOM_STATE (`0x89`), a room as one member is told it:

| Offset | Field |
|---|---|
| 0 | `u8` 0x89 |
| 1 | `u32` nonce: the recipient's lobby session |
| 5 | `u32` room number (changes when a public room is made private) |
| 9 | `u16` revision: changes with anything in here but the countdown's ticking |
| 11 | `u16` applied: the recipient's newest request handled |
| 13 | `u8` phase: 0 lobby, 1 countdown, 2 racing |
| 14 | `u16` countdown ticks (in a countdown; 0 there means waiting for the server to have room for another race) |
| 16 | `u8` race number: counts the races started in this room, wrapping |
| 17 | `u8` you (the recipient's member index), `u8` owner, `u8` max, `u8` public |
| 21 | settings (bytes ≤ 16), race (≤ 8: what the race is, while racing), status (≤ 8: how it is going) |
| | `u8` member count (at most 16) |
| | per member: `u8` index, `u8` flags (1 ready, 2 in the race, 4 owner), profile (≤ 48), member bytes (≤ 12) |

A member's index is fixed while it stays, and is its slot in the room's race. Indices can have gaps
and exceed the room's size; members are in index order.

### Server rules

- A request with another version gets the version denial. A request from an address whose token
  is not the server's (over UDP; WebTransport is verified) gets a ROOM_CHALLENGE and is not
  handled. A list request shorter than 1000 bytes or a catalogue request shorter than 1031 is
  dropped. **Nothing sent to an address that is not a member of a room is larger than the request
  it answers**; room states go only to members, who got in through a verified request.
- **Sessions.** The first verified numbered request from an address makes its session. A session
  has a nonce, changed only by a create, a join or a leave carrying a new nonce (a leave under the
  new nonce of a join that has not arrived ends the old membership at once, and the join, arriving
  later with an older seq, is answered as already handled). Other requests with another nonce are
  dropped, and so is every request with one of the session's last four nonces. A session not heard
  from for 15 s (`SESSION_TIMEOUT`) is gone and its member leaves.
- **Numbered requests are handled once**, in seq order: a request whose seq is not newer than the
  last one handled gets the answer that one got again (a room state, a denial, or ROOM_LEFT). A
  handled request is answered by a room state whose `applied` is its seq (or a denial or
  ROOM_LEFT with its seq).
- **Limits a client meets**: a session's numbered requests are handled at one per 6 ticks in
  bursts of 10 (about 10 a second; beyond that a request is neither handled nor answered, and the
  client's resend gets it in later). An address may create a room every 10 s in bursts of 4, keep
  4 rooms and 64 sessions; the server holds 256 rooms, 32 races and 4096 sessions by default.
  Five wrong room numbers from an address within a minute (only one, once everyone together has
  made 300 in a minute) limit it to public rooms for the rest of that minute (`ROOM_RATE_LIMITED`
  for a private or absent number, the same answer for both). A kicked member is barred from that room
  for 300 s (`ROOM_BANNED`).
- **Room states** go to each member when the room changed, when its request was handled, again
  every 15 ticks until it acknowledges the newest revision (in its keep-alive), and every 60 ticks
  regardless; never more often than every 6 ticks.
- **Starting.** The game's start rule is asked every tick in the lobby and the countdown (now,
  after a countdown, or not). The countdown ends in a race; it is cancelled when the rule says not
  (in the kit's games, when somebody leaves Ready); one cancelled by a join resumes from where it
  was, but with at least 2 s left (`RESUME_MIN` = 120 ticks) and at most the rule's own
  countdown. A start beyond the server's race limit waits in the countdown at 0 and is tried each second. The
  race gets a world from the game, a race description (≤ 8 bytes) and the members who race it, each
  in the slot of its member index, with the room's profiles: the race server admits only them
  (DENIED 3 for anyone else). A race nobody has connected to within 20 s, or that everybody has
  left, or that the game says is over, ends; everyone is back in the lobby with Ready off.
- A room with one member, no race and no request for 15 minutes is closed. A closed room's number
  is not given out again for 10 minutes.

### Client rules (`lobby.rs`, the kit's `LobbyClient`)

- States: Idle 0, Joining 1, InRoom 2, Denied 3, Disconnected 4, Left 5.
- **Nonces**: random (xorshift64 from a seed), never 0, never the current one nor one of the last
  four (`RECENT_NONCES`). A create or a join starts a new membership with a new nonce, an empty
  queue, no room, and `join_seq` = the create's or join's seq, `applied = join_seq - 1`.
- **The queue**: numbered requests are queued; only the head is on the wire, sent at once, then
  again after 0.15 s, 0.3 s and every 0.6 s (`RESEND`) until answered. A profile, member-bytes or
  settings change replaces one of its kind queued behind the head; a Ready replaces a Ready only at
  the very end of a queue longer than one, so the order of Ready and anything else is kept.
- **A challenge** with our nonce stores the token, resets the silence, and sets the head's, the
  list's and the catalogue's timers to 0 (ask again at once, with the token).
- **A room state** with our nonce, while Joining or InRoom: resets the silence; while Joining it
  counts only once `applied` reaches `join_seq` (wrapping), and then the client is InRoom.
  `applied` moves forward to the state's; queued requests up to it are dropped from the queue. A
  state whose revision is older than the room's is not taken (but `applied` and the queue still
  move). A new revision pulls the next keep-alive to within 0.05 s.
- **A denial** with our nonce resets the silence. `ROOM_VERSION`, whatever its seq, refuses the
  membership (only while Joining, InRoom or Idle: Denied with the reason and seconds). A denial of
  the head: of a create or join, the same refusal; of anything else, the head is dropped and
  `applied` becomes its seq. A denial of any other seq is ignored.
- **ROOM_LEFT** with our nonce, while Joining or InRoom: Left (kicked, or the room closed).
- **The countdown** runs down locally between states: `countdown = max(countdown - dt * 60, 0)`,
  shown as `ceil(countdown)` ticks; each state sets it from its countdown ticks.
- **Keep-alive** every 0.5 s while InRoom, with seq = `applied` and the room's revision.
- **List** every 1 s while wanted (and at once when asked); **catalogue** every 1 s until it comes.
- **Give up** after 15 s without a word from the server while Joining or InRoom: Disconnected.
- **Farewell**: a leave to send at once (the game is closing), with the next seq and the current
  nonce; the client is Left at once. The kit sends it three times.

## 10. One socket for lobby and race

A room server's lobby and its races share one address per client: the server passes race messages
(`0x01`–`0x04`) to the race of the room their sender is in, if the sender races in it. A client
routes what it receives by type byte: `0x81`–`0x86` to its race client, `0x87` to discovery,
`0x88`–`0x8D` to its lobby client, anything else dropped (the kit's `NetworkLink`).

**The handoff** (the rule of `server/net/tests/rooms.rs`, and the kit's `RoomConnection`): each
frame, after the lobby has taken what came,

- whenever the room says phase Racing and this member (`you`) is in the race, and there is no race
  client or the one there is was started for another race number, **end that one** (a DISCONNECT,
  which the server matches by nonce, so it cannot end the new session) **and connect a new race
  client** (a fresh nonce, independent of the lobby's) on the same socket, its slot the member
  index;
- room states are newest-revision only, so a client may never see the lobby between two races: **a
  changed race number alone means a new race**;
- `race_no` is a `u8` that wraps, so "no race yet" is not a race number value (the kit uses −1);
  race number 0 is a real race (a room's 256th);
- when the membership ends, the phase is not Racing, or the member is no longer in the race, the
  race client disconnects and is dropped;
- a race client that ends Disconnected or denied while the room still races the same number stays
  until the room moves on (no automatic reconnect).

The profile in the race's HELLO is replaced by the one the room has for the member.

## 11. Transports

- **UDP** (desktop players, the Editor, the server's `--udp-port`, 7777 by default). Unverified:
  the handshake and the lobby prove the address with a token. On Windows an ICMP "port
  unreachable" shows up as an error on the next receive; clients switch it off
  (`SIO_UDP_CONNRESET`), and receive errors are transient.
- **WebTransport datagrams** (browsers, `--web-port`, 7778 by default): the same bytes inside a
  QUIC connection the browser manages. Verified by the transport: no tokens. A development server
  uses a self-signed certificate that the browser accepts by its SHA-256 hash (printed at start).
  Datagrams are bounded by the path MTU, so nothing over about 1200 bytes can be sent.

Anti-amplification on both: nothing the server sends to an unverified address is larger than what
it received from it (CHALLENGE 9 < HELLO 15; DENIED 6; SERVER ≤ 64 = QUERY; ROOM_CHALLENGE 9,
ROOM_DENIED 9 and ROOM_LEFT 7 < a request's 17; a list or catalogue no larger than its padded
request).

## 12. Versions and compatibility

- **`VERSION`** is bumped on any change to any byte of any message, or to any rule here a peer
  relies on. Clients and servers of different versions do not talk (DENIED 1, `ROOM_VERSION`).
- **The fingerprint** (section 6) is the game's: it changes with the map or the rules.
- **Frozen bytes**: the first ten bytes of a room request and the version denial (section 9).
- **The world interface** (`WORLD_ABI` = 2, `server/net/src/world_abi.rs`). A client outside Rust
  runs the game's world through C functions, exported with
  `lsk_net::export_world_abi! { prefix: "P", world: ..., new: ..., pose: ... }`:

  | Function | Does |
  |---|---|
  | `u32 P_world_abi()` | `WORLD_ABI` |
  | `const WorldFunctions* P_world_functions()` | a table of all the functions below, for a client that wants one name to look up: `WORLD_ABI` (`u32`), a pointer to the fault flag (`u32`), then a function pointer each, in the order of `WorldFunctions` in `world_abi.rs` |
  | `u32 P_world_error(u8* buf, u32 cap)` | the text (UTF-8) of what went wrong last, cut to `cap`; returns the length copied. Taken: afterwards there is none, and the fault flag is 0 |
  | `W* P_world_new(const u8* data, u32 len)` | an untouched world from the game's data; null when it is not a world of this game, and `P_world_error` then says why |
  | `void P_world_free(W*)` | |
  | `void P_world_info(const W*, LskWorldInfo* out)` | abi, protocol version, tick rate, max players, input size, body count, fingerprint (`u32` each), max blended correction (`f32`) |
  | `W* P_world_clone(const W*)` | a copy sharing nothing mutable (the game data is not parsed again) |
  | `void P_world_copy(W* dst, const W* src)` | `dst` becomes an exact copy; nothing when they are one |
  | `u32 P_world_load(W* dst, const W* basis, const u8*, u32)` | a state on top of `basis` (may be `dst`); 1, or 0 and `dst` unchanged |
  | `u32 P_world_save(const W*, u8* buf, u32 cap)` | the state's length; the bytes only if they fit |
  | `u32 P_world_load_keyframe(W* dst, const W* basis, u32 tick, const u8*, u32)` | 1, or 0 |
  | `u32 P_world_tick(const W*)`, `u32 P_world_sync_hash(const W*)`, `u32 P_world_active_mask(const W*)`, `u32 P_world_awake_count(const W*)` | |
  | `void P_world_set_active(W*, u32 slot, u32 active)` | |
  | `void P_world_set_profile(W*, u32 slot, const u8*, u32 len)` | at most 48 bytes; an empty profile is applied too |
  | `void P_world_set_input(W*, u32 slot, const u8* input, u32 len)`, `void P_world_get_input(const W*, u32 slot, u8* out, u32 len)` | the slot's input as exactly input size bytes; nothing when `len` is any other length |
  | `void P_world_step(W*)` | one tick |
  | `u32 P_world_predict(W*, u32 slot, const u8* input, u32 len)` | the slot's input, a step and the sync hash after it, in one call; `len` 0 steps with the slot's input unchanged; any length but 0 and the input size does nothing and returns 0 |
  | `u32 P_world_read_poses(const W*, LskPose* out, u32 cap)` | every body's pose of the current tick (position `f32[3]`, rotation `f32[4]` x y z w, flags `u32`: 1 active, 2 teleported; 32 bytes), in the game's drawing space |

  **Pointer and slice rules**: a byte slice is a pointer and a length; **a length of 0 is the
  empty slice whatever the pointer** (C# passes a null pointer for an empty span). A null world
  handle, a null output pointer, or a null pointer with a length above 0 makes a call do nothing
  (returning 0 where it returns a value), with two exceptions: `P_world_save` returns the state's
  length also when the buffer is null or too small, writing nothing (the size query), and
  `P_world_predict` with `len` 0 steps (above). A slot of 16 or more is ignored. One thread at a
  time for the whole library, as its worlds share the fault flag. `LskWorldInfo` and `LskPose` are 32
  bytes each; both sides check it in tests.

  **Mistakes**: a panic in the game's Rust code ends in the function it happened in, which returns 0
  or null; the fault flag is then not 0, and `P_world_error` gives the text, with file and line. The
  world it was working on may be half way through a tick: free it, or copy another over it, and use
  it for nothing else. (In a browser, where Rust cannot unwind, the library makes its calls through a
  function `LskTry(call, job)` that the page has to have: `LskTry.jslib` in the kit's package.) A stack
  that is too deep still ends the program on the desktop, and so does memory that has run out.

  A client looks at **`WORLD_ABI` first** (`P_world_abi()`, or the start of the table), **before it
  calls any other function**, and uses the library only when it is the one it was written against:
  every other function's signature and struct depends on it. Then it checks `P_world_info` of a new world: the same protocol version,
  tick rate and player slots, at least 16 bodies, an input of 1 to 31 bytes.
- **`PlayerInput`**: `SIZE` bytes and `encode(decode(b)) == b` for every `b` (section 6); the
  macro adds a test of it to the game's crate.
- **Plugin versions**: each game library has its own version of its own functions besides the
  world interface (the kit's, at the start of the table that `lsk_functions` gives, is 7).
- **Golden vectors**: `packages/starter-kit/Tests/Editor/ProtocolVectors.txt` holds every message
  as the Rust encoders write it, at input sizes 3, 4 and 1, with the bad cases a decoder must
  reject and the outcome of each lenient handshake reply. It is written by
  `server/net/tests/protocol_vectors.rs`, which fails while the file differs from what it would
  write; write it again with `LSK_VECTORS=write cargo test -p lsk-net --test protocol_vectors`
  and bring the C# codec along (`ProtocolVectorTests.cs` checks every line).

## 13. A worked session

The first datagrams of a join over UDP, from the vectors file (nonce `0x11223344`, token
`0xAABBCCDD`, world fingerprint `0x01020304`, input size 3):

```text
client → server  HELLO      01 4c534b31 07 44332211 04030201 00
                            type, magic "LSK1", version 7, nonce, fingerprint, empty profile (15 bytes)
server → client  CHALLENGE  81 44332211 ddccbbaa
                            type, our nonce, token
client → server  CONNECT    02 44332211 ddccbbaa 05 4041424344
                            type, nonce, the token echoed, a 5-byte profile
server → client  WELCOME    82 44332211 05 3c
                            type, nonce, slot 5, tick rate 60
client → server  UPDATE     03 09000000 ffffffff 00 00 00
                            now 9, no world yet (NO_WORLD), epoch 0, no flags, no changes (12 bytes)
server → client  STATE      85 02 0300 0100 50515253545556575859
                            epoch 2, 3 chunks in all, this is chunk 1, its 10 bytes
client → server  UPDATE     03 88130000 7e130000 03 01 74130000 efbeadde 00
                            now 5000, world of tick 4990 from transfer 3, flag 1: the hash
                            0xDEADBEEF of tick 4980, no changes
server → client  EVENTS     83 2b000000 0300 fd 0200 01 0000 2b 05 4672696461
                            to 43, from 43 - 3 = 40, lead -3, input ack 43 + 2 = 45, one event:
                            tick 40 + 0, code 0x2B (slot 11 joins), profile "Frida"
```
