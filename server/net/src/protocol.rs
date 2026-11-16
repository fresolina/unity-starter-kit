//! The wire format. Every message is one datagram, little-endian, first byte the message type.
//! The same bytes travel over UDP (desktop) and WebTransport datagrams (browser).
//!
//! Client to server:
//!
//! | type | name       | body                                                        |
//! |------|------------|-------------------------------------------------------------|
//! | 0x01 | Hello      | magic u32, version u8, nonce u32                            |
//! | 0x02 | Connect    | nonce u32, token u32                                        |
//! | 0x03 | Input      | ack u32, newest tick u32, count u8, count x 3 bytes         |
//! | 0x04 | Disconnect | nonce u32                                                   |
//!
//! Server to client:
//!
//! | type | name      | body                                                         |
//! |------|-----------|--------------------------------------------------------------|
//! | 0x81 | Challenge | nonce u32, token u32                                         |
//! | 0x82 | Welcome   | nonce u32, slot u8, tick rate u8, snapshot interval u8, tick u32 |
//! | 0x83 | Snapshot  | see [`encode_snapshot`]                                      |
//! | 0x84 | Denied    | nonce u32, reason u8                                         |

use crate::MAX_PLAYERS;
use crate::quant::FLAG_SLEEPING;
use crate::world::{Input, WorldState};

pub const MAGIC: u32 = u32::from_le_bytes(*b"LSK1");
/// Bump on any change to the messages, the scene or the simulation rules.
pub const VERSION: u8 = 1;

pub const HELLO: u8 = 0x01;
pub const CONNECT: u8 = 0x02;
pub const INPUT: u8 = 0x03;
pub const DISCONNECT: u8 = 0x04;
pub const CHALLENGE: u8 = 0x81;
pub const WELCOME: u8 = 0x82;
pub const SNAPSHOT: u8 = 0x83;
pub const DENIED: u8 = 0x84;

pub const DENIED_VERSION: u8 = 1;
pub const DENIED_FULL: u8 = 2;

/// Inputs repeated in every input message, newest first, so a lost packet costs nothing.
pub const INPUT_REDUNDANCY: usize = 3;

/// Per-body record flag: linear (and for props angular) velocity follows.
const RECORD_MOVING: u8 = 2;

pub struct Reader<'a> {
    data: &'a [u8],
}

impl<'a> Reader<'a> {
    pub fn new(data: &'a [u8]) -> Self {
        Self { data }
    }

    fn take(&mut self, count: usize) -> Option<&'a [u8]> {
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

    fn vector(&mut self) -> Option<[i16; 3]> {
        Some([self.i16()?, self.i16()?, self.i16()?])
    }

    fn input(&mut self) -> Option<Input> {
        let b = self.take(3)?;
        Some(Input {
            move_x: b[0] as i8,
            move_z: b[1] as i8,
            buttons: b[2],
        })
    }
}

fn put_u16(out: &mut Vec<u8>, value: u16) {
    out.extend_from_slice(&value.to_le_bytes());
}

fn put_u32(out: &mut Vec<u8>, value: u32) {
    out.extend_from_slice(&value.to_le_bytes());
}

fn put_vector(out: &mut Vec<u8>, value: [i16; 3]) {
    for component in value {
        out.extend_from_slice(&component.to_le_bytes());
    }
}

fn put_input(out: &mut Vec<u8>, input: Input) {
    out.extend_from_slice(&[input.move_x as u8, input.move_z as u8, input.buttons]);
}

pub fn encode_hello(out: &mut Vec<u8>, nonce: u32) {
    out.clear();
    out.push(HELLO);
    put_u32(out, MAGIC);
    out.push(VERSION);
    put_u32(out, nonce);
}

pub fn encode_connect(out: &mut Vec<u8>, nonce: u32, token: u32) {
    out.clear();
    out.push(CONNECT);
    put_u32(out, nonce);
    put_u32(out, token);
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

pub fn encode_welcome(out: &mut Vec<u8>, nonce: u32, slot: u8, tick: u32) {
    out.clear();
    out.push(WELCOME);
    put_u32(out, nonce);
    out.push(slot);
    out.push(crate::TICK_HZ as u8);
    out.push(crate::SNAPSHOT_INTERVAL as u8);
    put_u32(out, tick);
}

/// `inputs` are for ticks `newest`, `newest - 1`, ... in that order.
pub fn encode_input(out: &mut Vec<u8>, ack: u32, newest: u32, inputs: &[Input]) {
    out.clear();
    out.push(INPUT);
    put_u32(out, ack);
    put_u32(out, newest);
    out.push(inputs.len() as u8);
    for input in inputs {
        put_input(out, *input);
    }
}

pub struct InputMessage {
    /// Tick of the newest snapshot the client holds: the baseline the server may delta against.
    pub ack: u32,
    pub newest: u32,
    pub count: usize,
    pub inputs: [Input; INPUT_REDUNDANCY],
}

/// Decodes an input message after its type byte.
pub fn decode_input(reader: &mut Reader) -> Option<InputMessage> {
    let ack = reader.u32()?;
    let newest = reader.u32()?;
    let count = reader.u8()? as usize;
    if count > INPUT_REDUNDANCY {
        return None;
    }
    let mut inputs = [Input::default(); INPUT_REDUNDANCY];
    for slot in inputs.iter_mut().take(count) {
        *slot = reader.input()?;
    }
    Some(InputMessage {
        ack,
        newest,
        count,
        inputs,
    })
}

/// Writes a snapshot of `state`, as a delta against `baseline` when one is given.
///
/// ```text
/// u8  0x83
/// u32 tick
/// u16 ticks back to the baseline, 0 for a full snapshot
/// i8  input lead: how many ticks ahead of the server this client's newest input is
/// u16 active player slots
/// u16 player slots standing on the ground
/// 3 bytes of input per active player
/// u8  record count
/// per record: u8 body id, u8 flags, position 3 x i16,
///             rotation u32 (props only),
///             if moving: linear velocity 3 x i16, angular velocity 3 x i16 (props only)
/// ```
///
/// A full snapshot lists every body in the world; a delta lists the ones whose quantised state
/// differs from the baseline, so a world at rest costs thirteen bytes plus the players' inputs.
pub fn encode_snapshot(out: &mut Vec<u8>, state: &WorldState, baseline: Option<&WorldState>, lead: i8) {
    out.clear();
    out.push(SNAPSHOT);
    put_u32(out, state.tick);
    let back = baseline.map_or(0, |b| state.tick.wrapping_sub(b.tick));
    debug_assert!(back <= u16::MAX as u32);
    put_u16(out, back as u16);
    out.push(lead as u8);
    put_u16(out, state.active);
    put_u16(out, state.grounded);
    for slot in 0..MAX_PLAYERS {
        if state.active & (1 << slot) != 0 {
            put_input(out, state.inputs[slot]);
        }
    }
    let count_at = out.len();
    out.push(0);
    let mut count = 0u8;
    for (id, body) in state.bodies.iter().enumerate() {
        let is_player = id < MAX_PLAYERS;
        if is_player && state.active & (1 << id) == 0 {
            continue;
        }
        if let Some(baseline) = baseline {
            // A player who was not there in the baseline has no usable state in it.
            let known = !is_player || baseline.active & (1 << id) != 0;
            if known && baseline.bodies[id] == *body {
                continue;
            }
        }
        let moving = body.is_moving();
        out.push(id as u8);
        out.push((body.flags & FLAG_SLEEPING) | if moving { RECORD_MOVING } else { 0 });
        put_vector(out, body.pos);
        if !is_player {
            put_u32(out, body.rot);
        }
        if moving {
            put_vector(out, body.lin);
            if !is_player {
                put_vector(out, body.ang);
            }
        }
        count += 1;
    }
    out[count_at] = count;
}

pub struct SnapshotHeader {
    pub tick: u32,
    /// Tick of the snapshot this one is a delta against, if any.
    pub baseline: Option<u32>,
    pub lead: i8,
}

/// Reads the part of a snapshot needed to find its baseline. Call after the type byte, then
/// pass the same reader to [`decode_snapshot_body`].
pub fn decode_snapshot_header(reader: &mut Reader) -> Option<SnapshotHeader> {
    let tick = reader.u32()?;
    let back = reader.u16()? as u32;
    let lead = reader.u8()? as i8;
    Some(SnapshotHeader {
        tick,
        baseline: (back != 0).then(|| tick.wrapping_sub(back)),
        lead,
    })
}

/// Rebuilds the full state. `baseline` must be the state the header names, or for a full
/// snapshot any state with the right number of bodies (its contents are overwritten).
pub fn decode_snapshot_body(reader: &mut Reader, header: &SnapshotHeader, baseline: &WorldState) -> Option<WorldState> {
    let mut state = baseline.clone();
    state.tick = header.tick;
    state.active = reader.u16()?;
    state.grounded = reader.u16()?;
    for slot in 0..MAX_PLAYERS {
        if state.active & (1 << slot) != 0 {
            state.inputs[slot] = reader.input()?;
        }
    }
    let count = reader.u8()?;
    for _ in 0..count {
        let id = reader.u8()? as usize;
        let flags = reader.u8()?;
        let body = state.bodies.get_mut(id)?;
        let is_player = id < MAX_PLAYERS;
        body.flags = flags & FLAG_SLEEPING;
        body.pos = reader.vector()?;
        if !is_player {
            body.rot = reader.u32()?;
        }
        if flags & RECORD_MOVING != 0 {
            body.lin = reader.vector()?;
            if !is_player {
                body.ang = reader.vector()?;
            }
        } else {
            body.lin = [0; 3];
            body.ang = [0; 3];
        }
    }
    Some(state)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::MAX_DATAGRAM;
    use crate::world::World;

    fn decode(bytes: &[u8], baseline: &WorldState) -> WorldState {
        let mut reader = Reader::new(bytes);
        assert_eq!(reader.u8(), Some(SNAPSHOT));
        let header = decode_snapshot_header(&mut reader).unwrap();
        decode_snapshot_body(&mut reader, &header, baseline).unwrap()
    }

    /// Player slots that are not active carry no state, so they are not compared.
    fn assert_same(a: &WorldState, b: &WorldState) {
        assert_eq!((a.tick, a.active), (b.tick, b.active));
        for id in 0..a.bodies.len() {
            if id < MAX_PLAYERS && a.active & (1 << id) == 0 {
                continue;
            }
            assert_eq!(a.bodies[id], b.bodies[id], "body {id}");
            if id < MAX_PLAYERS {
                assert_eq!(a.inputs[id], b.inputs[id]);
            }
        }
    }

    #[test]
    fn full_and_delta_snapshots_round_trip() {
        let mut world = World::new();
        world.set_player_active(2, true);
        world.set_input(
            2,
            Input {
                move_x: 0,
                move_z: -127,
                buttons: 0,
            },
        );
        let blank = World::new().capture();
        let mut out = Vec::new();

        for _ in 0..30 {
            world.step();
        }
        let first = world.capture();
        encode_snapshot(&mut out, &first, None, 2);
        let first_decoded = decode(&out, &blank);
        assert_same(&first, &first_decoded);

        world.set_player_active(7, true);
        for _ in 0..90 {
            world.step();
        }
        let second = world.capture();
        encode_snapshot(&mut out, &second, Some(&first), -3);
        assert_same(&second, &decode(&out, &first_decoded));
    }

    #[test]
    fn a_world_at_rest_costs_a_few_bytes() {
        let mut world = World::new();
        world.set_player_active(0, true);
        for _ in 0..600 {
            world.step();
        }
        let a = world.capture();
        for _ in 0..3 {
            world.step();
        }
        let mut out = Vec::new();
        encode_snapshot(&mut out, &world.capture(), Some(&a), 0);
        assert_eq!(out.len(), 1 + 4 + 2 + 1 + 2 + 2 + 3 + 1);
    }

    #[test]
    fn the_worst_snapshot_fits_one_datagram() {
        let mut state = World::new().capture();
        state.active = u16::MAX;
        for body in &mut state.bodies {
            body.lin = [1; 3];
        }
        let mut out = Vec::new();
        encode_snapshot(&mut out, &state, None, 0);
        assert!(out.len() <= MAX_DATAGRAM, "{} bytes", out.len());
    }
}
