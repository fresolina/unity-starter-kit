//! The wire format. Every message is one datagram, little-endian, first byte the message type.
//! The same bytes travel over UDP (desktop) and WebTransport datagrams (browser).
//!
//! **The normative description is `server/PROTOCOL.md`; change both together**, and the golden
//! vectors (`tests/protocol_vectors.rs`) with them. The kit's C# client implements these messages
//! from that document and is checked against those vectors.
//!
//! The server does not send where things are. It sends what happened: which player's input
//! changed at which tick, who joined, who left. A client that joins is sent the server's complete
//! simulation state once, in chunks; from then on it applies the same events at the same ticks to
//! the same simulation and so has the server's world exactly. Nobody else is sent anything when a
//! player joins but the fact.
//!
//! Nothing is retransmitted on a timer. Each side says in every packet how far it has got, and
//! the other side repeats everything after that point until the number moves. A lost, repeated
//! or reordered datagram therefore costs nothing but a little delay.
//!
//! Client to server:
//!
//! | type | name       | body                                                        |
//! |------|------------|-------------------------------------------------------------|
//! | 0x01 | Hello      | magic u32, version u8, nonce u32, world u32, profile        |
//! | 0x02 | Connect    | nonce u32, token u32, profile                               |
//! | 0x03 | Update     | see [`encode_update`]                                       |
//! | 0x04 | Disconnect | nonce u32                                                   |
//! | 0x05 | Query      | see [`encode_query`]                                        |
//! | 0x06 | Room       | a lobby request, see [`encode_room_request`]                |
//!
//! A profile is what the game wants everybody to know of a player (a name, a car): a length and
//! at most [`MAX_PROFILE`] bytes.
//!
//! Server to client:
//!
//! | type | name      | body                                                         |
//! |------|-----------|--------------------------------------------------------------|
//! | 0x81 | Challenge | nonce u32, token u32                                         |
//! | 0x82 | Welcome   | nonce u32, slot u8, tick rate u8                             |
//! | 0x83 | Events    | see [`encode_events`]                                        |
//! | 0x84 | Denied    | nonce u32, reason u8                                         |
//! | 0x85 | State     | see [`encode_state_chunk`]                                   |
//! | 0x86 | Info      | see [`encode_info`]                                          |
//! | 0x87 | Server    | see [`encode_announcement`]                                  |
//! | 0x88 | RoomChallenge | nonce u32, token u32                                     |
//! | 0x89 | RoomState | see [`encode_room_state`]                                    |
//! | 0x8A | RoomDenied | nonce u32, seq u16, reason u8, retry seconds u8             |
//! | 0x8B | RoomList  | see [`encode_room_list`]                                     |
//! | 0x8C | RoomCatalog | nonce u32, u16 length, the game's bytes                    |
//! | 0x8D | RoomLeft  | nonce u32, seq u16: you are in no room                       |
//!
//! The room messages are the lobby of a room server ([`crate::rooms`]): players make and join
//! rooms by number, and a room's race runs on its own [`ServerCore`](crate::server::ServerCore)
//! that the race messages (0x01 to 0x04) reach through the room. The lobby types are apart from
//! the race types, so a [`ClientCore`](crate::client::ClientCore) and a
//! [`LobbyClient`](crate::lobby::LobbyClient) can share one socket and each ignore the other's.
//!
//! **Frozen across all versions:** the first ten bytes of a room request (type, magic, version,
//! nonce) and the room-denied message with reason [`ROOM_VERSION`]. That is what lets any later
//! server tell a client of an older version that it is one.

use crate::simulation::PlayerInput;
use crate::{MAX_DATAGRAM, MAX_PLAYERS};

pub const MAGIC: u32 = u32::from_le_bytes(*b"LSK1");
/// Bump on any change to the messages. A change to the game itself changes its
/// [`fingerprint`](crate::simulation::Simulation::fingerprint) instead.
pub const VERSION: u8 = 7;

pub const HELLO: u8 = 0x01;
pub const CONNECT: u8 = 0x02;
pub const UPDATE: u8 = 0x03;
pub const DISCONNECT: u8 = 0x04;
pub const QUERY: u8 = 0x05;
pub const CHALLENGE: u8 = 0x81;
pub const WELCOME: u8 = 0x82;
pub const EVENTS: u8 = 0x83;
pub const DENIED: u8 = 0x84;
pub const STATE: u8 = 0x85;
pub const INFO: u8 = 0x86;
pub const SERVER: u8 = 0x87;

/// Most bytes of a player's profile: sixteen of them in one tick still fit a datagram.
pub const MAX_PROFILE: usize = 48;
/// A query is padded to this, so that the answer is never larger: a forged source address cannot
/// use a server to multiply traffic.
pub const QUERY_SIZE: usize = 64;
/// Most bytes of a server's description of itself.
pub const MAX_DESCRIPTION: usize = QUERY_SIZE - 13;

pub const DENIED_VERSION: u8 = 1;
pub const DENIED_FULL: u8 = 2;
/// The server only admits the players it was told to expect (a room's race) and this is not one.
pub const DENIED_NOT_INVITED: u8 = 3;

/// Most input changes one update carries. A client with more than this unconfirmed has lost its
/// connection in all but name.
pub const MAX_INPUT_CHANGES: usize = 32;

/// Most bytes of one player's input ([`PlayerInput::SIZE`]): the largest update (a 23-byte header
/// with every option, then 32 changes of a 2-byte tick and the input) must fit a datagram.
pub const MAX_INPUT_SIZE: usize = 31;
/// Bytes of an update before its changes, with a hash and loading progress.
pub const UPDATE_HEADER_MAX: usize = 23;

const _: () = assert!(UPDATE_HEADER_MAX + MAX_INPUT_CHANGES * (2 + MAX_INPUT_SIZE) <= MAX_DATAGRAM);
const _: () = assert!(UPDATE_HEADER_MAX + MAX_INPUT_CHANGES * (2 + MAX_INPUT_SIZE + 1) > MAX_DATAGRAM);

/// In an update's `ack`: the client has no world yet.
pub const NO_WORLD: u32 = u32::MAX;

const UPDATE_HAS_HASH: u8 = 1;
const UPDATE_WANTS_STATE: u8 = 2;
const UPDATE_LOADING: u8 = 4;
const UPDATE_WANTS_INFO: u8 = 8;

const EVENT_LEAVE: u8 = 0x10;
const EVENT_JOIN: u8 = 0x20;
const EVENT_KEYFRAME: u8 = 0xFF;

/// Bytes of an events message before its first event.
const EVENTS_HEADER: usize = 11;

/// Something that changes the course of the simulation. Applied at the start of its tick, before
/// the step from that tick to the next.
#[derive(Clone, Debug, PartialEq, Eq)]
pub enum Event<I> {
    /// The player in this slot holds these controls from now on.
    Input(u8, I),
    /// The player in this slot is gone.
    Leave(u8),
    /// A player with this profile has taken this slot and appears at its spawn point.
    Join(u8, Vec<u8>),
    /// The world is this, exactly: every peer, the server included, rebuilds its simulation from
    /// this quantised snapshot. A way to put everyone on one state at once; not used for joins,
    /// which send the newcomer alone the complete state instead (see [`StateChunk`]).
    Keyframe(Vec<u8>),
}

pub struct Reader<'a> {
    data: &'a [u8],
}

impl<'a> Reader<'a> {
    pub fn new(data: &'a [u8]) -> Self {
        Self { data }
    }

    pub fn take(&mut self, count: usize) -> Option<&'a [u8]> {
        if self.data.len() < count {
            return None;
        }
        let (head, tail) = self.data.split_at(count);
        self.data = tail;
        Some(head)
    }

    pub fn u8(&mut self) -> Option<u8> {
        self.take(1).map(|b| b[0])
    }

    pub fn u16(&mut self) -> Option<u16> {
        self.take(2).map(|b| u16::from_le_bytes([b[0], b[1]]))
    }

    pub fn i16(&mut self) -> Option<i16> {
        self.u16().map(|v| v as i16)
    }

    pub fn u32(&mut self) -> Option<u32> {
        self.take(4).map(|b| u32::from_le_bytes([b[0], b[1], b[2], b[3]]))
    }

    pub fn vector(&mut self) -> Option<[i16; 3]> {
        Some([self.i16()?, self.i16()?, self.i16()?])
    }
}

pub fn put_u16(out: &mut Vec<u8>, value: u16) {
    out.extend_from_slice(&value.to_le_bytes());
}

pub fn put_u32(out: &mut Vec<u8>, value: u32) {
    out.extend_from_slice(&value.to_le_bytes());
}

pub fn put_vector(out: &mut Vec<u8>, value: [i16; 3]) {
    for component in value {
        out.extend_from_slice(&component.to_le_bytes());
    }
}

/// Writes a length and the bytes, at most `most` of them (and never more than 255).
pub fn put_bytes(out: &mut Vec<u8>, bytes: &[u8], most: usize) {
    let bytes = &bytes[..bytes.len().min(most).min(u8::MAX as usize)];
    out.push(bytes.len() as u8);
    out.extend_from_slice(bytes);
}

/// Reads what [`put_bytes`] wrote. None when the datagram ends early or holds more than `most`.
pub fn read_bytes<'a>(reader: &mut Reader<'a>, most: usize) -> Option<&'a [u8]> {
    let length = reader.u8()? as usize;
    if length > most { None } else { reader.take(length) }
}

/// Reads a player's profile at the end of a Hello or a Connect.
pub fn decode_profile(reader: &mut Reader) -> Option<Vec<u8>> {
    read_bytes(reader, MAX_PROFILE).map(<[u8]>::to_vec)
}

/// Asks whoever listens at an address what it is, without connecting. May be broadcast.
///
/// ```text
/// u8  0x05
/// u32 magic
/// u32 nonce
/// zeros up to 64 bytes
/// ```
pub fn encode_query(out: &mut Vec<u8>, nonce: u32) {
    out.clear();
    out.push(QUERY);
    put_u32(out, MAGIC);
    put_u32(out, nonce);
    out.resize(QUERY_SIZE, 0);
}

/// What a server says of itself to anyone who asks.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Announcement {
    /// The query's.
    pub nonce: u32,
    /// The server's protocol version: a client on another one cannot join.
    pub version: u8,
    /// Random per server process: tells one server heard at two addresses from two servers.
    pub id: u32,
    pub players: u8,
    pub max_players: u8,
    /// Up to the game.
    pub description: Vec<u8>,
}

/// ```text
/// u8  0x87
/// u32 nonce
/// u8  version
/// u32 id
/// u8  players, u8 player slots
/// u8  description length, the description
/// ```
pub fn encode_announcement(out: &mut Vec<u8>, server: &Announcement) {
    out.clear();
    out.push(SERVER);
    put_u32(out, server.nonce);
    out.push(server.version);
    put_u32(out, server.id);
    out.push(server.players);
    out.push(server.max_players);
    put_bytes(out, &server.description, MAX_DESCRIPTION);
}

/// Reads an answer to a query, type byte included. None for any other datagram.
pub fn decode_announcement(data: &[u8]) -> Option<Announcement> {
    let mut reader = Reader::new(data);
    if reader.u8()? != SERVER {
        return None;
    }
    Some(Announcement {
        nonce: reader.u32()?,
        version: reader.u8()?,
        id: reader.u32()?,
        players: reader.u8()?,
        max_players: reader.u8()?,
        description: read_bytes(&mut reader, MAX_DESCRIPTION)?.to_vec(),
    })
}

pub fn encode_hello(out: &mut Vec<u8>, nonce: u32, fingerprint: u32, profile: &[u8]) {
    out.clear();
    out.push(HELLO);
    put_u32(out, MAGIC);
    out.push(VERSION);
    put_u32(out, nonce);
    put_u32(out, fingerprint);
    put_bytes(out, profile, MAX_PROFILE);
}

pub fn encode_connect(out: &mut Vec<u8>, nonce: u32, token: u32, profile: &[u8]) {
    out.clear();
    out.push(CONNECT);
    put_u32(out, nonce);
    put_u32(out, token);
    put_bytes(out, profile, MAX_PROFILE);
}

pub fn encode_disconnect(out: &mut Vec<u8>, nonce: u32) {
    out.clear();
    out.push(DISCONNECT);
    put_u32(out, nonce);
}

pub fn encode_challenge(out: &mut Vec<u8>, nonce: u32, token: u32) {
    out.clear();
    out.push(CHALLENGE);
    put_u32(out, nonce);
    put_u32(out, token);
}

pub fn encode_denied(out: &mut Vec<u8>, nonce: u32, reason: u8) {
    out.clear();
    out.push(DENIED);
    put_u32(out, nonce);
    out.push(reason);
}

pub fn encode_welcome(out: &mut Vec<u8>, nonce: u32, slot: u8) {
    out.clear();
    out.push(WELCOME);
    put_u32(out, nonce);
    out.push(slot);
    out.push(crate::TICK_HZ as u8);
}

/// What a client tells the server.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Update<I> {
    /// The newest tick the client has simulated an input for. Its controls for every tick up to
    /// this one follow from `changes` and what the server already has.
    pub now: u32,
    /// The client holds the server's world as of this tick, with every event before it applied.
    /// [`NO_WORLD`] while it has none.
    pub ack: u32,
    /// Which state transfer that world came from. An `ack` only means something to the server
    /// together with this: after the server starts sending a client a new state, acknowledgements
    /// still in flight from its old world must not be mistaken for progress in the new one.
    pub epoch: u8,
    /// A hash of that world at some earlier tick, for the server to check against its own.
    pub hash: Option<(u32, u32)>,
    /// The client cannot go on from what it has and asks to be sent the state again.
    pub wants_state: bool,
    /// Somebody is looking at a debug display: keep the server-info messages coming.
    pub wants_info: bool,
    /// A state transfer in progress: its epoch, and how many chunks have arrived without a gap.
    pub loading: Option<(u8, u16)>,
    /// Ticks at which the controls changed, oldest first: everything the server has not yet
    /// confirmed receiving.
    pub changes: Vec<(u32, I)>,
}

/// ```text
/// u8  0x03
/// u32 now
/// u32 ack
/// u8  epoch
/// u8  flags: 1 a hash follows, 2 the state is wanted again, 4 loading progress follows,
///            8 server info is wanted
/// [u32 hash tick, u32 hash]
/// [u8 epoch being loaded, u16 chunks received in a row]
/// u8  change count
/// per change: u16 ticks before `now`, the input, as the simulation encodes it
/// ```
pub fn encode_update<I: PlayerInput>(out: &mut Vec<u8>, update: &Update<I>) {
    out.clear();
    out.push(UPDATE);
    put_u32(out, update.now);
    put_u32(out, update.ack);
    out.push(update.epoch);
    let mut flags = 0;
    if update.hash.is_some() {
        flags |= UPDATE_HAS_HASH;
    }
    if update.wants_state {
        flags |= UPDATE_WANTS_STATE;
    }
    if update.wants_info {
        flags |= UPDATE_WANTS_INFO;
    }
    if update.loading.is_some() {
        flags |= UPDATE_LOADING;
    }
    out.push(flags);
    if let Some((tick, hash)) = update.hash {
        put_u32(out, tick);
        put_u32(out, hash);
    }
    if let Some((epoch, have)) = update.loading {
        out.push(epoch);
        put_u16(out, have);
    }
    // Keep the newest: the oldest are the ones most likely to have arrived already.
    let skip = update.changes.len().saturating_sub(MAX_INPUT_CHANGES);
    let changes = &update.changes[skip..];
    out.push(changes.len() as u8);
    for (tick, input) in changes {
        put_u16(out, update.now.wrapping_sub(*tick).min(u16::MAX as u32) as u16);
        input.encode(out);
    }
}

/// Decodes an update after its type byte.
pub fn decode_update<I: PlayerInput>(reader: &mut Reader) -> Option<Update<I>> {
    let now = reader.u32()?;
    let ack = reader.u32()?;
    let epoch = reader.u8()?;
    let flags = reader.u8()?;
    let hash = if flags & UPDATE_HAS_HASH != 0 {
        Some((reader.u32()?, reader.u32()?))
    } else {
        None
    };
    let loading = if flags & UPDATE_LOADING != 0 {
        Some((reader.u8()?, reader.u16()?))
    } else {
        None
    };
    let count = reader.u8()? as usize;
    if count > MAX_INPUT_CHANGES {
        return None;
    }
    let mut changes = Vec::with_capacity(count);
    for _ in 0..count {
        let back = reader.u16()? as u32;
        changes.push((now.wrapping_sub(back), I::decode(reader)?));
    }
    Some(Update {
        now,
        ack,
        epoch,
        hash,
        wants_state: flags & UPDATE_WANTS_STATE != 0,
        wants_info: flags & UPDATE_WANTS_INFO != 0,
        loading,
        changes,
    })
}

/// How the server is doing, sent once a second to each client that asks for it. Nothing in the
/// netcode depends on it; it is there to be shown.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct ServerInfo {
    pub players: u8,
    pub max_players: u8,
    /// Bodies the server's simulation has awake.
    pub awake_bodies: u8,
    /// Microseconds one tick takes on the server, everything included; 0 if not measured.
    pub tick_cost: u16,
    /// Seconds the server has spent with at least one player connected.
    pub uptime: u32,
    /// Complete states sent to single clients: one per join, plus repairs.
    pub transfers: u16,
    /// Snapshots forced on everyone at once.
    pub keyframes: u16,
    /// Times a client's world was found to differ from the server's.
    pub desyncs: u16,
    /// Events the server is holding until every client has confirmed them.
    pub log_length: u16,
}

/// ```text
/// u8  0x86
/// u8  players, u8 player slots, u8 bodies awake
/// u16 microseconds per tick
/// u32 seconds of uptime
/// u16 states sent, u16 keyframes, u16 worlds found wrong, u16 events held
/// ```
pub fn encode_info(out: &mut Vec<u8>, info: &ServerInfo) {
    out.clear();
    out.extend_from_slice(&[INFO, info.players, info.max_players, info.awake_bodies]);
    put_u16(out, info.tick_cost);
    put_u32(out, info.uptime);
    for value in [info.transfers, info.keyframes, info.desyncs, info.log_length] {
        put_u16(out, value);
    }
}

/// Decodes a server-info message after its type byte.
pub fn decode_info(reader: &mut Reader) -> Option<ServerInfo> {
    Some(ServerInfo {
        players: reader.u8()?,
        max_players: reader.u8()?,
        awake_bodies: reader.u8()?,
        tick_cost: reader.u16()?,
        uptime: reader.u32()?,
        transfers: reader.u16()?,
        keyframes: reader.u16()?,
        desyncs: reader.u16()?,
        log_length: reader.u16()?,
    })
}

/// Bytes of state one chunk carries.
pub const STATE_CHUNK_SIZE: usize = 1000;
/// More chunks than this is not a state this protocol sends (4 MB).
pub const MAX_STATE_CHUNKS: usize = 4096;

/// One piece of a complete world state ([`World::to_bytes`](crate::world::World::to_bytes)), sent
/// to a single client: one that is joining, or one whose world has to be replaced.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct StateChunk<'a> {
    /// Tells this transfer from any earlier one to the same client.
    pub epoch: u8,
    pub total: u16,
    pub index: u16,
    pub data: &'a [u8],
}

/// ```text
/// u8  0x85
/// u8  epoch
/// u16 chunk count
/// u16 chunk index
/// the chunk's bytes
/// ```
pub fn encode_state_chunk(out: &mut Vec<u8>, chunk: &StateChunk) {
    out.clear();
    out.push(STATE);
    out.push(chunk.epoch);
    put_u16(out, chunk.total);
    put_u16(out, chunk.index);
    out.extend_from_slice(chunk.data);
}

/// Decodes a state chunk after its type byte.
pub fn decode_state_chunk<'a>(reader: &mut Reader<'a>) -> Option<StateChunk<'a>> {
    let epoch = reader.u8()?;
    let total = reader.u16()?;
    let index = reader.u16()?;
    let data = reader.data;
    let valid = total > 0 && (total as usize) <= MAX_STATE_CHUNKS && index < total && data.len() <= STATE_CHUNK_SIZE;
    valid.then_some(StateChunk {
        epoch,
        total,
        index,
        data,
    })
}

/// What the server tells a client: everything that happened in the ticks `from..to`.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Events<I> {
    pub from: u32,
    /// The client may simulate up to this tick: there are no events before it other than these.
    pub to: u32,
    /// How many ticks early the client's last update arrived.
    pub lead: i8,
    /// The newest `now` the server has received from this client.
    pub input_ack: u32,
    pub events: Vec<(u32, Event<I>)>,
}

/// Writes the events of the ticks `from..to` that fit one datagram, and returns the tick they are
/// complete up to (at most `to`): a client that is far behind catches up over several packets.
///
/// ```text
/// u8  0x83
/// u32 to
/// u16 to - from
/// i8  lead
/// i16 input ack - to
/// u8  event count
/// per event: u16 tick - from, u8 code, body
///   code 0x00..0x0F  input of that player slot, as the simulation encodes it
///   code 0x10..0x1F  the player in slot (code - 0x10) left
///   code 0x20..0x2F  a player joined in slot (code - 0x20)
///   code 0xFF        keyframe: u16 length, then the simulation's own bytes
/// ```
///
/// `events` must be in tick order and hold nothing outside `from..to`.
pub fn encode_events<'a, I: PlayerInput + 'a>(
    out: &mut Vec<u8>,
    from: u32,
    to: u32,
    lead: i8,
    input_ack: u32,
    events: impl Iterator<Item = &'a (u32, Event<I>)>,
) -> u32 {
    out.clear();
    out.resize(EVENTS_HEADER, 0);
    out[0] = EVENTS;

    let mut count = 0u8;
    let mut complete_to = to;
    // Where the packet stood before the tick being written, to cut back to if it does not fit.
    let mut tick_start = (out.len(), count);
    let mut current = None;
    for (tick, event) in events {
        debug_assert!(*tick >= from && *tick < to);
        if current != Some(*tick) {
            current = Some(*tick);
            tick_start = (out.len(), count);
        }
        put_u16(out, (*tick - from) as u16);
        match event {
            Event::Input(slot, input) => {
                out.push(*slot);
                input.encode(out);
            }
            Event::Leave(slot) => out.push(EVENT_LEAVE + *slot),
            Event::Join(slot, profile) => {
                out.push(EVENT_JOIN + *slot);
                put_bytes(out, profile, MAX_PROFILE);
            }
            Event::Keyframe(state) => {
                out.push(EVENT_KEYFRAME);
                put_u16(out, state.len() as u16);
                out.extend_from_slice(state);
            }
        }
        // A tick goes whole or not at all. The first tick always goes, whatever its size, or a
        // client waiting for it could never move on.
        if (out.len() > MAX_DATAGRAM || count == u8::MAX) && tick_start.0 > EVENTS_HEADER {
            out.truncate(tick_start.0);
            count = tick_start.1;
            complete_to = *tick;
            break;
        }
        count += 1;
    }
    let back = (complete_to - from).min(u16::MAX as u32) as u16;
    let ack_offset = (input_ack as i64 - complete_to as i64).clamp(i16::MIN as i64, i16::MAX as i64) as i16;
    out[1..5].copy_from_slice(&complete_to.to_le_bytes());
    out[5..7].copy_from_slice(&back.to_le_bytes());
    out[7] = lead as u8;
    out[8..10].copy_from_slice(&ack_offset.to_le_bytes());
    out[10] = count;
    complete_to
}

/// Decodes an events message after its type byte.
pub fn decode_events<I: PlayerInput>(reader: &mut Reader) -> Option<Events<I>> {
    let to = reader.u32()?;
    let from = to.checked_sub(reader.u16()? as u32)?;
    let lead = reader.u8()? as i8;
    let input_ack = (to as i64 + reader.i16()? as i64).max(0) as u32;
    let count = reader.u8()?;
    let mut events = Vec::with_capacity(count as usize);
    for _ in 0..count {
        let tick = from + reader.u16()? as u32;
        let event = match reader.u8()? {
            slot if (slot as usize) < MAX_PLAYERS => Event::Input(slot, I::decode(reader)?),
            code if (EVENT_LEAVE..EVENT_LEAVE + MAX_PLAYERS as u8).contains(&code) => Event::Leave(code - EVENT_LEAVE),
            code if (EVENT_JOIN..EVENT_JOIN + MAX_PLAYERS as u8).contains(&code) => {
                Event::Join(code - EVENT_JOIN, decode_profile(reader)?)
            }
            EVENT_KEYFRAME => {
                let length = reader.u16()? as usize;
                Event::Keyframe(reader.take(length)?.to_vec())
            }
            _ => return None,
        };
        events.push((tick, event));
    }
    Some(Events {
        from,
        to,
        lead,
        input_ack,
        events,
    })
}

// ---------------------------------------------------------------------------------------------
// Rooms: the lobby messages of a room server (crate::rooms) and its clients (crate::lobby).
// ---------------------------------------------------------------------------------------------

pub const ROOM_REQUEST: u8 = 0x06;
pub const ROOM_CHALLENGE: u8 = 0x88;
pub const ROOM_STATE: u8 = 0x89;
pub const ROOM_DENIED: u8 = 0x8A;
pub const ROOM_LIST: u8 = 0x8B;
pub const ROOM_CATALOG: u8 = 0x8C;
pub const ROOM_LEFT: u8 = 0x8D;

/// Most bytes of a room's settings: opaque to the netcode, set by its owner.
pub const MAX_SETTINGS: usize = 16;
/// Most bytes a member carries besides its profile (a vote, say): opaque to the netcode.
pub const MAX_MEMBER_BYTES: usize = 12;
/// Most bytes that say what a room's race is (which map): opaque to the netcode.
pub const MAX_RACE_BYTES: usize = 8;
/// Most bytes of a race's status, for members waiting and for the list (a lap count).
pub const MAX_STATUS: usize = 8;
/// Most bytes of one line of the public list (an owner's name).
pub const MAX_LISTING: usize = 32;
pub const ROOMS_PER_PAGE: usize = 15;
/// Most bytes of the game's server-wide catalogue (the maps it has).
pub const MAX_CATALOG: usize = 1024;
/// Room numbers have six digits and never a leading zero.
pub const ROOM_FIRST: u32 = 100_000;
pub const ROOM_LAST: u32 = 999_999;
/// Bytes of every room request before its operation's body.
pub const ROOM_REQUEST_HEADER: usize = 17;
/// The largest room state: sixteen members with every field full.
pub const ROOM_STATE_MAX: usize = 57 + 16 * 64;
/// The largest page of the public list.
pub const ROOM_LIST_MAX: usize = 10 + ROOMS_PER_PAGE * 66;
/// The largest catalogue message.
pub const ROOM_CATALOG_MAX: usize = 7 + MAX_CATALOG;
/// A list request is padded to the largest answer, so that the answer is never larger.
pub const LIST_REQUEST_SIZE: usize = ROOM_LIST_MAX;
/// A catalogue request likewise.
pub const CATALOG_REQUEST_SIZE: usize = ROOM_CATALOG_MAX;

const _: () = assert!(ROOM_STATE_MAX <= MAX_DATAGRAM);
const _: () = assert!(ROOM_LIST_MAX <= MAX_DATAGRAM);
const _: () = assert!(ROOM_CATALOG_MAX <= MAX_DATAGRAM);
const _: () = assert!(LIST_REQUEST_SIZE <= MAX_DATAGRAM);
const _: () = assert!(CATALOG_REQUEST_SIZE <= MAX_DATAGRAM);

pub const OP_CREATE: u8 = 1;
pub const OP_JOIN: u8 = 2;
pub const OP_LEAVE: u8 = 3;
pub const OP_READY: u8 = 4;
pub const OP_PROFILE: u8 = 5;
pub const OP_MEMBER_BYTES: u8 = 6;
pub const OP_SETTINGS: u8 = 7;
pub const OP_KEEPALIVE: u8 = 8;
pub const OP_LIST: u8 = 9;
pub const OP_CATALOG: u8 = 10;
pub const OP_KICK: u8 = 11;

/// Reasons in a room-denied message.
pub const ROOM_NO_ROOM: u8 = 1;
pub const ROOM_FULL: u8 = 2;
/// Too many wrong numbers or new rooms from this address: the retry seconds say for how long.
pub const ROOM_RATE_LIMITED: u8 = 3;
/// Malformed, refused by the game, or not possible in the room's phase.
pub const ROOM_BAD_REQUEST: u8 = 4;
/// Too many rooms or sessions, on the server or from this address.
pub const ROOM_SERVER_FULL: u8 = 5;
pub const ROOM_NOT_OWNER: u8 = 6;
/// The server speaks another protocol version. Frozen: see the top of this file.
pub const ROOM_VERSION: u8 = 7;
/// Kicked from that room recently: the retry seconds say for how long.
pub const ROOM_BANNED: u8 = 8;

/// A room's phase, as the room state and the list give it.
pub const PHASE_LOBBY: u8 = 0;
pub const PHASE_COUNTDOWN: u8 = 1;
pub const PHASE_RACING: u8 = 2;

/// A member's flags in a room state.
pub const MEMBER_READY: u8 = 1;
pub const MEMBER_IN_RACE: u8 = 2;
pub const MEMBER_OWNER: u8 = 4;

/// What a room request asks for.
#[derive(Clone, Debug, PartialEq, Eq)]
pub enum RoomOp {
    /// Makes a room and joins it. Always with a new nonce.
    Create {
        public: bool,
        max: u8,
        settings: Vec<u8>,
        profile: Vec<u8>,
        bytes: Vec<u8>,
    },
    /// Joins the room with this number. Always with a new nonce.
    Join {
        number: u32,
        profile: Vec<u8>,
        bytes: Vec<u8>,
    },
    Leave,
    Ready(bool),
    Profile(Vec<u8>),
    MemberBytes(Vec<u8>),
    /// The owner changes the room.
    Settings {
        public: bool,
        max: u8,
        settings: Vec<u8>,
    },
    /// Keeps the session alive and acknowledges the newest room state. Never sequenced: its seq
    /// is the newest one the client has seen answered.
    Keepalive {
        acked: u16,
    },
    /// A page of the public rooms. Padded to [`LIST_REQUEST_SIZE`].
    List {
        page: u16,
    },
    /// The game's catalogue. Padded to [`CATALOG_REQUEST_SIZE`].
    Catalog,
    /// The owner removes a member, who may not come back for a while.
    Kick(u8),
}

impl RoomOp {
    pub fn code(&self) -> u8 {
        match self {
            RoomOp::Create { .. } => OP_CREATE,
            RoomOp::Join { .. } => OP_JOIN,
            RoomOp::Leave => OP_LEAVE,
            RoomOp::Ready(_) => OP_READY,
            RoomOp::Profile(_) => OP_PROFILE,
            RoomOp::MemberBytes(_) => OP_MEMBER_BYTES,
            RoomOp::Settings { .. } => OP_SETTINGS,
            RoomOp::Keepalive { .. } => OP_KEEPALIVE,
            RoomOp::List { .. } => OP_LIST,
            RoomOp::Catalog => OP_CATALOG,
            RoomOp::Kick(_) => OP_KICK,
        }
    }
}

/// Requests that are numbered, handled once, and answered with their number.
pub fn is_sequenced_op(op: u8) -> bool {
    matches!(op, OP_CREATE..=OP_SETTINGS | OP_KICK)
}

/// The ops that may carry a nonce the session has not had yet, and so start a new membership
/// (create, join) or end the current one under the new nonce (leave: a client that quits while
/// its join is still on the way leaves its old room at once, and the join, arriving later under
/// that nonce with an older seq, is answered as already handled).
pub fn renews_session(op: u8) -> bool {
    matches!(op, OP_CREATE | OP_JOIN | OP_LEAVE)
}

/// The fixed start of every room request.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct RoomHeader {
    pub version: u8,
    /// The lobby session: a new one for every create and join.
    pub nonce: u32,
    /// What the server's challenge said, or 0 before it has said anything.
    pub token: u32,
    /// The request's number. See [`crate::rooms`].
    pub seq: u16,
    pub op: u8,
}

/// ```text
/// u8  0x06
/// u32 magic
/// u8  version
/// u32 nonce
/// u32 token
/// u16 seq
/// u8  op
/// the op's body:
///   1 create        u8 public, u8 max, settings, profile, member bytes (each u8 length + bytes)
///   2 join          u32 number, profile, member bytes
///   3 leave         -
///   4 ready         u8 0 or 1
///   5 profile       profile
///   6 member bytes  member bytes
///   7 settings      u8 public, u8 max, settings
///   8 keepalive     u16 the newest room revision received
///   9 list          u16 page, zeros up to LIST_REQUEST_SIZE
///  10 catalogue     zeros up to CATALOG_REQUEST_SIZE
///  11 kick          u8 member index
/// ```
pub fn encode_room_request(out: &mut Vec<u8>, header: &RoomHeader, op: &RoomOp) {
    out.clear();
    out.push(ROOM_REQUEST);
    put_u32(out, MAGIC);
    out.push(header.version);
    put_u32(out, header.nonce);
    put_u32(out, header.token);
    put_u16(out, header.seq);
    out.push(op.code());
    match op {
        RoomOp::Create {
            public,
            max,
            settings,
            profile,
            bytes,
        } => {
            out.push(*public as u8);
            out.push(*max);
            put_bytes(out, settings, MAX_SETTINGS);
            put_bytes(out, profile, MAX_PROFILE);
            put_bytes(out, bytes, MAX_MEMBER_BYTES);
        }
        RoomOp::Join { number, profile, bytes } => {
            put_u32(out, *number);
            put_bytes(out, profile, MAX_PROFILE);
            put_bytes(out, bytes, MAX_MEMBER_BYTES);
        }
        RoomOp::Leave => {}
        RoomOp::Ready(ready) => out.push(*ready as u8),
        RoomOp::Profile(profile) => put_bytes(out, profile, MAX_PROFILE),
        RoomOp::MemberBytes(bytes) => put_bytes(out, bytes, MAX_MEMBER_BYTES),
        RoomOp::Settings { public, max, settings } => {
            out.push(*public as u8);
            out.push(*max);
            put_bytes(out, settings, MAX_SETTINGS);
        }
        RoomOp::Keepalive { acked } => put_u16(out, *acked),
        RoomOp::List { page } => {
            put_u16(out, *page);
            out.resize(LIST_REQUEST_SIZE, 0);
        }
        RoomOp::Catalog => out.resize(CATALOG_REQUEST_SIZE, 0),
        RoomOp::Kick(member) => out.push(*member),
    }
}

/// Reads the header of a room request, type byte included. None for anything shorter than
/// [`ROOM_REQUEST_HEADER`], of another type or with the wrong magic.
pub fn decode_room_header(data: &[u8]) -> Option<RoomHeader> {
    if data.len() < ROOM_REQUEST_HEADER {
        return None;
    }
    let mut reader = Reader::new(data);
    if reader.u8()? != ROOM_REQUEST || reader.u32()? != MAGIC {
        return None;
    }
    Some(RoomHeader {
        version: reader.u8()?,
        nonce: reader.u32()?,
        token: reader.u32()?,
        seq: reader.u16()?,
        op: reader.u8()?,
    })
}

/// Reads an operation's body: the bytes after the header. None when it is malformed.
pub fn decode_room_op(op: u8, body: &[u8]) -> Option<RoomOp> {
    let mut reader = Reader::new(body);
    let flag = |value: u8| match value {
        0 => Some(false),
        1 => Some(true),
        _ => None,
    };
    let bytes = |reader: &mut Reader, most| read_bytes(reader, most).map(<[u8]>::to_vec);
    Some(match op {
        OP_CREATE => RoomOp::Create {
            public: flag(reader.u8()?)?,
            max: reader.u8()?,
            settings: bytes(&mut reader, MAX_SETTINGS)?,
            profile: bytes(&mut reader, MAX_PROFILE)?,
            bytes: bytes(&mut reader, MAX_MEMBER_BYTES)?,
        },
        OP_JOIN => RoomOp::Join {
            number: reader.u32()?,
            profile: bytes(&mut reader, MAX_PROFILE)?,
            bytes: bytes(&mut reader, MAX_MEMBER_BYTES)?,
        },
        OP_LEAVE => RoomOp::Leave,
        OP_READY => RoomOp::Ready(flag(reader.u8()?)?),
        OP_PROFILE => RoomOp::Profile(bytes(&mut reader, MAX_PROFILE)?),
        OP_MEMBER_BYTES => RoomOp::MemberBytes(bytes(&mut reader, MAX_MEMBER_BYTES)?),
        OP_SETTINGS => RoomOp::Settings {
            public: flag(reader.u8()?)?,
            max: reader.u8()?,
            settings: bytes(&mut reader, MAX_SETTINGS)?,
        },
        OP_KEEPALIVE => RoomOp::Keepalive { acked: reader.u16()? },
        OP_LIST => RoomOp::List { page: reader.u16()? },
        OP_CATALOG => RoomOp::Catalog,
        OP_KICK => RoomOp::Kick(reader.u8()?),
        _ => return None,
    })
}

/// ```text
/// u8  0x88
/// u32 nonce
/// u32 token: to be put in every room request from this address
/// ```
pub fn encode_room_challenge(out: &mut Vec<u8>, nonce: u32, token: u32) {
    out.clear();
    out.push(ROOM_CHALLENGE);
    put_u32(out, nonce);
    put_u32(out, token);
}

/// ```text
/// u8  0x8A
/// u32 nonce
/// u16 seq of the request refused (0 for ROOM_VERSION)
/// u8  reason
/// u8  seconds to wait before trying again, for ROOM_RATE_LIMITED and ROOM_BANNED
/// ```
pub fn encode_room_denied(out: &mut Vec<u8>, nonce: u32, seq: u16, reason: u8, retry_seconds: u8) {
    out.clear();
    out.push(ROOM_DENIED);
    put_u32(out, nonce);
    put_u16(out, seq);
    out.push(reason);
    out.push(retry_seconds);
}

/// ```text
/// u8  0x8D
/// u32 nonce
/// u16 seq of the newest request handled
/// ```
pub fn encode_room_left(out: &mut Vec<u8>, nonce: u32, seq: u16) {
    out.clear();
    out.push(ROOM_LEFT);
    put_u32(out, nonce);
    put_u16(out, seq);
}

/// ```text
/// u8  0x8C
/// u32 nonce
/// u16 length, then the game's bytes (at most MAX_CATALOG)
/// ```
pub fn encode_room_catalog(out: &mut Vec<u8>, nonce: u32, catalog: &[u8]) {
    let catalog = &catalog[..catalog.len().min(MAX_CATALOG)];
    out.clear();
    out.push(ROOM_CATALOG);
    put_u32(out, nonce);
    put_u16(out, catalog.len() as u16);
    out.extend_from_slice(catalog);
}

/// One member of a room, as its members see it.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct LobbyMember {
    /// Fixed while the member stays; also its slot in the room's race. Not a row number: indices
    /// can have gaps and exceed the room's size.
    pub index: u8,
    pub ready: bool,
    pub in_race: bool,
    pub owner: bool,
    pub profile: Vec<u8>,
    pub bytes: Vec<u8>,
}

/// A room as one of its members is told it.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct RoomView {
    /// Changes when a public room is made private.
    pub number: u32,
    /// Changes with anything in here but the countdown's ticking.
    pub revision: u16,
    /// One of the `PHASE_` values.
    pub phase: u8,
    /// Ticks to the start, in a countdown; 0 in a countdown means waiting for the server to have
    /// room for another race.
    pub countdown_ticks: u32,
    /// Counts the races started in this room, wrapping.
    pub race_no: u8,
    /// The recipient's member index.
    pub you: u8,
    pub owner: u8,
    pub max: u8,
    pub public: bool,
    pub settings: Vec<u8>,
    /// What the race is, while racing.
    pub race: Vec<u8>,
    /// How it is going, while racing.
    pub status: Vec<u8>,
    /// In index order.
    pub members: Vec<LobbyMember>,
}

/// The fixed part of a room state, for [`encode_room_state`].
pub struct RoomStateHead<'a> {
    pub nonce: u32,
    pub number: u32,
    pub revision: u16,
    pub applied: u16,
    pub phase: u8,
    pub countdown_ticks: u16,
    pub race_no: u8,
    pub you: u8,
    pub owner: u8,
    pub max: u8,
    pub public: bool,
    pub settings: &'a [u8],
    pub race: &'a [u8],
    pub status: &'a [u8],
}

/// One member, for [`encode_room_state`]: index, `MEMBER_` flags, profile, member bytes.
pub type RoomStateMember<'a> = (u8, u8, &'a [u8], &'a [u8]);

/// A room as one member is told it: sent only to members, at most 10 times a second each.
///
/// ```text
/// u8  0x89
/// u32 nonce: the recipient's lobby session
/// u32 room number
/// u16 revision
/// u16 applied: the recipient's newest request handled
/// u8  phase, u16 countdown ticks, u8 race number
/// u8  you, u8 owner, u8 max, u8 public
/// settings (u8 length + up to 16), race (u8 length + up to 8), status (u8 length + up to 8)
/// u8  member count
/// per member: u8 index, u8 flags (1 ready, 2 in the race, 4 owner),
///             profile (u8 length + up to 48), member bytes (u8 length + up to 12)
/// ```
pub fn encode_room_state<'a>(
    out: &mut Vec<u8>,
    head: &RoomStateHead,
    members: impl Iterator<Item = RoomStateMember<'a>>,
) {
    out.clear();
    out.push(ROOM_STATE);
    put_u32(out, head.nonce);
    put_u32(out, head.number);
    put_u16(out, head.revision);
    put_u16(out, head.applied);
    out.push(head.phase);
    put_u16(out, head.countdown_ticks);
    out.extend_from_slice(&[head.race_no, head.you, head.owner, head.max, head.public as u8]);
    put_bytes(out, head.settings, MAX_SETTINGS);
    put_bytes(out, head.race, MAX_RACE_BYTES);
    put_bytes(out, head.status, MAX_STATUS);
    let count_at = out.len();
    out.push(0);
    let mut count = 0u8;
    for (index, flags, profile, bytes) in members.take(MAX_PLAYERS) {
        out.push(index);
        out.push(flags);
        put_bytes(out, profile, MAX_PROFILE);
        put_bytes(out, bytes, MAX_MEMBER_BYTES);
        count += 1;
    }
    out[count_at] = count;
}

/// Reads a room state, type byte included: (nonce, applied, the room).
pub fn decode_room_state(data: &[u8]) -> Option<(u32, u16, RoomView)> {
    let mut reader = Reader::new(data);
    if reader.u8()? != ROOM_STATE {
        return None;
    }
    let nonce = reader.u32()?;
    let number = reader.u32()?;
    let revision = reader.u16()?;
    let applied = reader.u16()?;
    let phase = reader.u8()?;
    let countdown_ticks = reader.u16()? as u32;
    let [race_no, you, owner, max, public] = [reader.u8()?, reader.u8()?, reader.u8()?, reader.u8()?, reader.u8()?];
    let settings = read_bytes(&mut reader, MAX_SETTINGS)?.to_vec();
    let race = read_bytes(&mut reader, MAX_RACE_BYTES)?.to_vec();
    let status = read_bytes(&mut reader, MAX_STATUS)?.to_vec();
    let count = reader.u8()? as usize;
    if count > MAX_PLAYERS {
        return None;
    }
    let mut members = Vec::with_capacity(count);
    for _ in 0..count {
        let index = reader.u8()?;
        let flags = reader.u8()?;
        members.push(LobbyMember {
            index,
            ready: flags & MEMBER_READY != 0,
            in_race: flags & MEMBER_IN_RACE != 0,
            owner: flags & MEMBER_OWNER != 0,
            profile: read_bytes(&mut reader, MAX_PROFILE)?.to_vec(),
            bytes: read_bytes(&mut reader, MAX_MEMBER_BYTES)?.to_vec(),
        });
    }
    Some((
        nonce,
        applied,
        RoomView {
            number,
            revision,
            phase,
            countdown_ticks,
            race_no,
            you,
            owner,
            max,
            public: public != 0,
            settings,
            race,
            status,
            members,
        },
    ))
}

/// One public room in the list.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct ListEntry {
    pub number: u32,
    pub members: u8,
    pub max: u8,
    pub phase: u8,
    pub settings: Vec<u8>,
    pub status: Vec<u8>,
    /// Up to the game: [`RoomGame::listing`](crate::rooms::RoomGame::listing).
    pub listing: Vec<u8>,
}

/// A page of the public rooms, in number order.
///
/// ```text
/// u8  0x8B
/// u32 nonce
/// u16 page, u16 public rooms in all
/// u8  count (at most ROOMS_PER_PAGE)
/// per room: u32 number, u8 members, u8 max, u8 phase, settings (u8 length + up to 16),
///           status (u8 length + up to 8), listing (u8 length + up to 32)
/// ```
pub fn encode_room_list(out: &mut Vec<u8>, nonce: u32, page: u16, total: u16, entries: &[ListEntry]) {
    out.clear();
    out.push(ROOM_LIST);
    put_u32(out, nonce);
    put_u16(out, page);
    put_u16(out, total);
    let entries = &entries[..entries.len().min(ROOMS_PER_PAGE)];
    out.push(entries.len() as u8);
    for entry in entries {
        put_u32(out, entry.number);
        out.extend_from_slice(&[entry.members, entry.max, entry.phase]);
        put_bytes(out, &entry.settings, MAX_SETTINGS);
        put_bytes(out, &entry.status, MAX_STATUS);
        put_bytes(out, &entry.listing, MAX_LISTING);
    }
}

/// Reads a page of the list, type byte included: (nonce, page, total, the rooms).
pub fn decode_room_list(data: &[u8]) -> Option<(u32, u16, u16, Vec<ListEntry>)> {
    let mut reader = Reader::new(data);
    if reader.u8()? != ROOM_LIST {
        return None;
    }
    let nonce = reader.u32()?;
    let page = reader.u16()?;
    let total = reader.u16()?;
    let count = reader.u8()? as usize;
    if count > ROOMS_PER_PAGE {
        return None;
    }
    let mut entries = Vec::with_capacity(count);
    for _ in 0..count {
        entries.push(ListEntry {
            number: reader.u32()?,
            members: reader.u8()?,
            max: reader.u8()?,
            phase: reader.u8()?,
            settings: read_bytes(&mut reader, MAX_SETTINGS)?.to_vec(),
            status: read_bytes(&mut reader, MAX_STATUS)?.to_vec(),
            listing: read_bytes(&mut reader, MAX_LISTING)?.to_vec(),
        });
    }
    Some((nonce, page, total, entries))
}

/// Reads a room challenge, type byte included: (nonce, token).
pub fn decode_room_challenge(data: &[u8]) -> Option<(u32, u32)> {
    let mut reader = Reader::new(data);
    (reader.u8()? == ROOM_CHALLENGE).then_some(())?;
    Some((reader.u32()?, reader.u32()?))
}

/// Reads a room denial, type byte included: (nonce, seq, reason, retry seconds).
pub fn decode_room_denied(data: &[u8]) -> Option<(u32, u16, u8, u8)> {
    let mut reader = Reader::new(data);
    (reader.u8()? == ROOM_DENIED).then_some(())?;
    Some((reader.u32()?, reader.u16()?, reader.u8()?, reader.u8()?))
}

/// Reads a room-left message, type byte included: (nonce, seq).
pub fn decode_room_left(data: &[u8]) -> Option<(u32, u16)> {
    let mut reader = Reader::new(data);
    (reader.u8()? == ROOM_LEFT).then_some(())?;
    Some((reader.u32()?, reader.u16()?))
}

/// Reads a catalogue, type byte included: (nonce, the game's bytes).
pub fn decode_room_catalog(data: &[u8]) -> Option<(u32, Vec<u8>)> {
    let mut reader = Reader::new(data);
    (reader.u8()? == ROOM_CATALOG).then_some(())?;
    let nonce = reader.u32()?;
    let length = reader.u16()? as usize;
    if length > MAX_CATALOG {
        return None;
    }
    Some((nonce, reader.take(length)?.to_vec()))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::MAX_PLAYERS;
    use crate::world::Input;

    fn round_trip(from: u32, to: u32, events: &[(u32, Event<Input>)]) -> (Events<Input>, usize, u32) {
        let mut out = Vec::new();
        let complete = encode_events(&mut out, from, to, -3, to + 5, events.iter());
        let mut reader = Reader::new(&out);
        assert_eq!(reader.u8(), Some(EVENTS));
        (decode_events(&mut reader).unwrap(), out.len(), complete)
    }

    #[test]
    fn events_round_trip() {
        let events = vec![
            (40, Event::Keyframe(vec![1, 2, 3])),
            (
                41,
                Event::Input(
                    2,
                    Input {
                        move_x: -127,
                        move_z: 5,
                        buttons: 1,
                    },
                ),
            ),
            (41, Event::Leave(9)),
            (41, Event::Join(11, b"Frida".to_vec())),
            (300, Event::Input(15, Input::default())),
        ];
        let (decoded, _, complete) = round_trip(40, 400, &events);
        assert_eq!(complete, 400);
        assert_eq!(
            (decoded.from, decoded.to, decoded.lead, decoded.input_ack),
            (40, 400, -3, 405)
        );
        assert_eq!(decoded.events.len(), 5);
        assert_eq!(decoded.events, events);
    }

    #[test]
    fn a_quiet_stretch_costs_eleven_bytes() {
        let (decoded, length, _) = round_trip(1000, 1015, &[]);
        assert_eq!(length, 11);
        assert_eq!((decoded.from, decoded.to), (1000, 1015));
    }

    #[test]
    fn more_events_than_fit_are_cut_at_a_tick_boundary() {
        // Sixteen players changing input every tick for five seconds.
        let mut events = Vec::new();
        for tick in 100..400 {
            for slot in 0..MAX_PLAYERS as u8 {
                events.push((
                    tick,
                    Event::Input(
                        slot,
                        Input {
                            move_x: tick as i8,
                            move_z: 0,
                            buttons: 0,
                        },
                    ),
                ));
            }
        }
        let (decoded, length, complete) = round_trip(100, 400, &events);
        assert!(length <= MAX_DATAGRAM);
        assert!(complete > 100 && complete < 400);
        assert_eq!(decoded.to, complete);
        assert_eq!(decoded.events.len() % MAX_PLAYERS, 0, "a tick was split");
        assert!(decoded.events.iter().all(|(tick, _)| *tick < complete));
    }

    #[test]
    fn state_chunks_round_trip_and_fit_a_datagram() {
        let data = vec![7u8; STATE_CHUNK_SIZE];
        let chunk = StateChunk {
            epoch: 9,
            total: 21,
            index: 20,
            data: &data,
        };
        let mut out = Vec::new();
        encode_state_chunk(&mut out, &chunk);
        assert!(out.len() <= MAX_DATAGRAM);
        let mut reader = Reader::new(&out);
        assert_eq!(reader.u8(), Some(STATE));
        assert_eq!(decode_state_chunk(&mut reader), Some(chunk));

        // An index past the end is not a chunk.
        encode_state_chunk(
            &mut out,
            &StateChunk {
                epoch: 9,
                total: 21,
                index: 21,
                data: &data,
            },
        );
        assert_eq!(decode_state_chunk(&mut Reader::new(&out[1..])), None);
    }

    #[test]
    fn updates_round_trip() {
        let update = Update {
            now: 5000,
            ack: 4990,
            epoch: 3,
            hash: Some((4980, 0xDEADBEEF)),
            wants_state: true,
            wants_info: true,
            loading: Some((4, 17)),
            changes: vec![
                (
                    4995,
                    Input {
                        move_x: 1,
                        move_z: -2,
                        buttons: 1,
                    },
                ),
                (5000, Input::default()),
            ],
        };
        let mut out = Vec::new();
        encode_update(&mut out, &update);
        let mut reader = Reader::new(&out);
        assert_eq!(reader.u8(), Some(UPDATE));
        assert_eq!(decode_update(&mut reader), Some(update));

        encode_update(
            &mut out,
            &Update::<Input> {
                now: 9,
                ack: NO_WORLD,
                ..Update::default()
            },
        );
        assert_eq!(out.len(), 12);
    }

    fn header(op: &RoomOp) -> RoomHeader {
        RoomHeader {
            version: VERSION,
            nonce: 0xA1B2_C3D4,
            token: 77,
            seq: 65530,
            op: op.code(),
        }
    }

    #[test]
    fn every_room_request_round_trips() {
        let ops = [
            RoomOp::Create {
                public: true,
                max: 8,
                settings: vec![1; MAX_SETTINGS],
                profile: vec![2; MAX_PROFILE],
                bytes: vec![3; MAX_MEMBER_BYTES],
            },
            RoomOp::Join {
                number: 123_456,
                profile: b"Frida".to_vec(),
                bytes: vec![],
            },
            RoomOp::Leave,
            RoomOp::Ready(true),
            RoomOp::Ready(false),
            RoomOp::Profile(b"Max".to_vec()),
            RoomOp::MemberBytes(vec![9, 8, 7]),
            RoomOp::Settings {
                public: false,
                max: 16,
                settings: vec![0],
            },
            RoomOp::Keepalive { acked: 513 },
            RoomOp::List { page: 3 },
            RoomOp::Catalog,
            RoomOp::Kick(15),
        ];
        let mut out = Vec::new();
        for op in ops {
            encode_room_request(&mut out, &header(&op), &op);
            assert!(out.len() >= ROOM_REQUEST_HEADER && out.len() <= MAX_DATAGRAM);
            let decoded = decode_room_header(&out).unwrap();
            assert_eq!(decoded, header(&op));
            assert_eq!(
                decode_room_op(decoded.op, &out[ROOM_REQUEST_HEADER..]),
                Some(op.clone())
            );
            assert_eq!(
                is_sequenced_op(decoded.op),
                !matches!(op.code(), OP_KEEPALIVE | OP_LIST | OP_CATALOG)
            );
        }
        // Too short, or malformed, is nothing.
        encode_room_request(&mut out, &header(&RoomOp::Leave), &RoomOp::Leave);
        assert!(decode_room_header(&out[..ROOM_REQUEST_HEADER - 1]).is_none());
        assert_eq!(decode_room_op(OP_READY, &[2]), None);
        assert_eq!(decode_room_op(OP_PROFILE, &[49]), None);
        assert_eq!(decode_room_op(99, &[]), None);
    }

    #[test]
    fn list_and_catalog_requests_are_as_large_as_their_largest_answers() {
        let mut out = Vec::new();
        let op = RoomOp::List { page: 0 };
        encode_room_request(&mut out, &header(&op), &op);
        assert_eq!(out.len(), LIST_REQUEST_SIZE);
        encode_room_request(&mut out, &header(&RoomOp::Catalog), &RoomOp::Catalog);
        assert_eq!(out.len(), CATALOG_REQUEST_SIZE);

        let catalog = vec![5u8; MAX_CATALOG + 10];
        encode_room_catalog(&mut out, 4, &catalog);
        assert_eq!(out.len(), ROOM_CATALOG_MAX);
        assert_eq!(decode_room_catalog(&out), Some((4, vec![5u8; MAX_CATALOG])));
    }

    #[test]
    fn a_full_room_state_fits_a_datagram_and_round_trips() {
        let profile = [b'p'; MAX_PROFILE + 5];
        let bytes = [b'b'; MAX_MEMBER_BYTES + 5];
        let head = RoomStateHead {
            nonce: 1,
            number: 999_999,
            revision: 400,
            applied: 7,
            phase: PHASE_COUNTDOWN,
            countdown_ticks: 300,
            race_no: 255,
            you: 15,
            owner: 3,
            max: 16,
            public: true,
            settings: &[1; MAX_SETTINGS + 3],
            race: &[2; MAX_RACE_BYTES + 3],
            status: &[3; MAX_STATUS + 3],
        };
        let mut out = Vec::new();
        encode_room_state(
            &mut out,
            &head,
            (0..MAX_PLAYERS as u8).map(|index| (index, MEMBER_READY | MEMBER_OWNER, &profile[..], &bytes[..])),
        );
        assert_eq!(out.len(), ROOM_STATE_MAX);
        assert!(out.len() <= MAX_DATAGRAM);
        let (nonce, applied, view) = decode_room_state(&out).unwrap();
        assert_eq!((nonce, applied), (1, 7));
        assert_eq!(
            (view.number, view.revision, view.phase, view.countdown_ticks),
            (999_999, 400, 1, 300)
        );
        assert_eq!(
            (view.race_no, view.you, view.owner, view.max, view.public),
            (255, 15, 3, 16, true)
        );
        assert_eq!(view.settings.len(), MAX_SETTINGS);
        assert_eq!((view.race.len(), view.status.len()), (MAX_RACE_BYTES, MAX_STATUS));
        assert_eq!(view.members.len(), MAX_PLAYERS);
        let last = &view.members[15];
        assert_eq!(
            (last.index, last.ready, last.in_race, last.owner),
            (15, true, false, true)
        );
        assert_eq!((last.profile.len(), last.bytes.len()), (MAX_PROFILE, MAX_MEMBER_BYTES));
    }

    #[test]
    fn a_full_list_page_fits_its_request() {
        let entry = ListEntry {
            number: 100_000,
            members: 16,
            max: 16,
            phase: PHASE_RACING,
            settings: vec![1; MAX_SETTINGS],
            status: vec![2; MAX_STATUS],
            listing: vec![3; MAX_LISTING],
        };
        let entries = vec![entry.clone(); ROOMS_PER_PAGE + 2];
        let mut out = Vec::new();
        encode_room_list(&mut out, 9, 2, 47, &entries);
        assert_eq!(out.len(), ROOM_LIST_MAX);
        assert!(out.len() <= 1000 && out.len() <= LIST_REQUEST_SIZE);
        let (nonce, page, total, decoded) = decode_room_list(&out).unwrap();
        assert_eq!((nonce, page, total, decoded.len()), (9, 2, 47, ROOMS_PER_PAGE));
        assert_eq!(decoded[14], entry);
    }

    #[test]
    fn the_small_room_answers_round_trip_and_are_smaller_than_any_request() {
        let mut out = Vec::new();
        encode_room_challenge(&mut out, 5, 6);
        assert_eq!((out.len(), decode_room_challenge(&out)), (9, Some((5, 6))));
        encode_room_denied(&mut out, 5, 300, ROOM_BANNED, 200);
        assert_eq!(
            (out.len(), decode_room_denied(&out)),
            (9, Some((5, 300, ROOM_BANNED, 200)))
        );
        encode_room_left(&mut out, 5, 301);
        assert_eq!((out.len(), decode_room_left(&out)), (7, Some((5, 301))));
        assert!(decode_room_left(&[ROOM_DENIED, 0, 0, 0, 0, 0, 0]).is_none());
        // The frozen layout of a version denial.
        encode_room_denied(&mut out, 0xDEAD_BEEF, 0, ROOM_VERSION, 0);
        assert_eq!(out, [0x8A, 0xEF, 0xBE, 0xAD, 0xDE, 0, 0, 7, 0]);
    }
}
