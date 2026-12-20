//! The wire format. Every message is one datagram, little-endian, first byte the message type.
//! The same bytes travel over UDP (desktop) and WebTransport datagrams (browser).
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

use crate::simulation::PlayerInput;
use crate::{MAX_DATAGRAM, MAX_PLAYERS};

pub const MAGIC: u32 = u32::from_le_bytes(*b"LSK1");
/// Bump on any change to the messages. A change to the game itself changes its
/// [`fingerprint`](crate::simulation::Simulation::fingerprint) instead.
pub const VERSION: u8 = 6;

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

/// Most input changes one update carries. A client with more than this unconfirmed has lost its
/// connection in all but name.
pub const MAX_INPUT_CHANGES: usize = 32;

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

/// Writes a length and the bytes, at most `most` of them.
fn put_bytes(out: &mut Vec<u8>, bytes: &[u8], most: usize) {
    let bytes = &bytes[..bytes.len().min(most)];
    out.push(bytes.len() as u8);
    out.extend_from_slice(bytes);
}

fn read_bytes<'a>(reader: &mut Reader<'a>, most: usize) -> Option<&'a [u8]> {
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
}
