//! The authoritative game server, without any I/O: feed it datagrams and call [`ServerCore::tick`]
//! sixty times a second. `P` identifies where a datagram came from (a socket address, a
//! WebTransport session), and replies go out through the `send` callback.
//!
//! The server's world is the truth. It never rewinds: an input that arrives late takes effect at
//! the tick the server is on, and that is the tick every client is told. Clients follow by
//! applying the same events to the same simulation, and the server can put them all back on
//! exactly its own state at any time with a keyframe.

use crate::protocol::{self, Event, NO_WORLD, Reader};
use crate::world::{Input, World};
use crate::{MAX_PLAYERS, REPORT_INTERVAL, TICK_HZ};
use std::collections::hash_map::RandomState;
use std::collections::{HashMap, VecDeque};
use std::hash::{BuildHasher, Hash};

/// A client that says nothing for this long is gone.
const TIMEOUT_TICKS: u64 = 5 * TICK_HZ as u64;
/// With nothing to report, a client still hears from the server this often, so its copy of the
/// world keeps moving forward and the connection is seen to be alive.
const KEEPALIVE_TICKS: u64 = 15;
/// Every this many ticks the world is hashed, for clients to check theirs against.
pub const HASH_INTERVAL: u32 = 60;
const HASHES_KEPT: usize = 16;
/// Keyframes asked for by clients come no more often than this.
const KEYFRAME_COOLDOWN: u32 = TICK_HZ;
/// Input changes further ahead of the server than this are not believed.
const MAX_INPUT_LEAD: u32 = 2 * TICK_HZ;
const MAX_PENDING_INPUTS: usize = 256;
/// In an events message's lead: the server has not heard the client's clock yet.
pub const LEAD_UNKNOWN: i8 = i8::MIN;

struct Client<P> {
    peer: P,
    nonce: u32,
    last_heard: u64,
    last_sent: u64,
    /// Not in the world yet; goes in at the next tick.
    joining: bool,
    /// Input changes that are not due yet, by the tick the client made them for.
    pending: VecDeque<(u32, Input)>,
    newest_change: Option<u32>,
    input: Input,
    /// The client holds the world as of this tick.
    ack: Option<u32>,
    /// Newest client tick heard of: the client's inputs are known up to here.
    input_ack: u32,
    lead: i8,
}

/// Counters for whoever runs the server.
#[derive(Clone, Copy, Default, Debug)]
pub struct ServerStats {
    pub keyframes: u32,
    /// Times a client reported a world that differed from the server's.
    pub desyncs: u32,
}

pub struct ServerCore<P> {
    world: World,
    clients: [Option<Client<P>>; MAX_PLAYERS],
    by_peer: HashMap<P, usize>,
    /// What happened, in tick order, back to the oldest tick a client may still need.
    log: VecDeque<(u32, Event)>,
    last_keyframe: u32,
    keyframe_wanted: bool,
    /// Ticks between keyframes sent regardless; 0 for only when needed.
    keyframe_interval: u32,
    leaving: Vec<u8>,
    hashes: VecDeque<(u32, u32)>,
    max_players: usize,
    /// Keys the connect tokens; random per process.
    secret: RandomState,
    /// Counts every call to `tick`, including the idle ones. Used for timeouts.
    clock: u64,
    stats: ServerStats,
    scratch: Vec<u8>,
}

impl<P: Copy + Eq + Hash> ServerCore<P> {
    pub fn new(max_players: usize) -> Self {
        Self {
            world: World::new(),
            clients: std::array::from_fn(|_| None),
            by_peer: HashMap::new(),
            log: VecDeque::new(),
            last_keyframe: 0,
            keyframe_wanted: false,
            keyframe_interval: 0,
            leaving: Vec::new(),
            hashes: VecDeque::with_capacity(HASHES_KEPT),
            max_players: max_players.clamp(1, MAX_PLAYERS),
            secret: RandomState::new(),
            clock: 0,
            stats: ServerStats::default(),
            scratch: Vec::with_capacity(crate::MAX_DATAGRAM),
        }
    }

    pub fn player_count(&self) -> usize {
        self.by_peer.len()
    }

    pub fn world(&self) -> &World {
        &self.world
    }

    pub fn stats(&self) -> ServerStats {
        self.stats
    }

    /// Sends every client a snapshot of the whole world at the next tick.
    pub fn request_keyframe(&mut self) {
        self.keyframe_wanted = true;
    }

    /// Sends a keyframe every `ticks` ticks whether anyone needs one or not; 0 turns that off.
    /// Each keyframe costs every client about a kilobyte and resets the simulation's internal
    /// state, so this is a safety net to choose deliberately, not a default.
    pub fn set_keyframe_interval(&mut self, ticks: u32) {
        self.keyframe_interval = ticks;
    }

    fn token(&self, peer: &P, nonce: u32) -> u32 {
        self.secret.hash_one((peer, nonce)) as u32
    }

    /// Handles one datagram. `verified` says the transport already proved the sender owns its
    /// address (WebTransport); a plain UDP sender has to echo a token first, so a forged source
    /// address can neither take a slot nor make the server send it anything larger than it sent.
    pub fn handle_packet(&mut self, peer: P, verified: bool, data: &[u8], send: &mut impl FnMut(&P, &[u8])) {
        let mut reader = Reader::new(data);
        match reader.u8() {
            Some(protocol::HELLO) => {
                let (Some(magic), Some(version), Some(nonce)) = (reader.u32(), reader.u8(), reader.u32()) else {
                    return;
                };
                if magic != protocol::MAGIC {
                    return;
                }
                if version != protocol::VERSION {
                    protocol::encode_denied(&mut self.scratch, nonce, protocol::DENIED_VERSION);
                    send(&peer, &self.scratch);
                } else if verified {
                    self.connect(peer, nonce, send);
                } else {
                    let token = self.token(&peer, nonce);
                    protocol::encode_challenge(&mut self.scratch, nonce, token);
                    send(&peer, &self.scratch);
                }
            }
            Some(protocol::CONNECT) => {
                let (Some(nonce), Some(token)) = (reader.u32(), reader.u32()) else {
                    return;
                };
                if token == self.token(&peer, nonce) {
                    self.connect(peer, nonce, send);
                }
            }
            Some(protocol::UPDATE) => {
                let Some(slot) = self.by_peer.get(&peer).copied() else {
                    return;
                };
                if let Some(update) = protocol::decode_update(&mut reader) {
                    self.handle_update(slot, update);
                }
            }
            Some(protocol::DISCONNECT) => {
                let Some(nonce) = reader.u32() else {
                    return;
                };
                if let Some(slot) = self.by_peer.get(&peer).copied()
                    && self.clients[slot].as_ref().is_some_and(|c| c.nonce == nonce)
                {
                    self.remove(slot);
                }
            }
            _ => {}
        }
    }

    fn handle_update(&mut self, slot: usize, update: protocol::Update) {
        let tick = self.world.tick();
        let client = self.clients[slot].as_mut().expect("by_peer points at a client");
        client.last_heard = self.clock;

        if update.ack == NO_WORLD {
            // Still waiting for its first keyframe; its clock means nothing yet.
            return;
        }
        if update.ack <= tick && client.ack.is_none_or(|ack| update.ack > ack) {
            client.ack = Some(update.ack);
        }
        // Updates can arrive out of order; only the newest says anything about the clock.
        if update.now >= client.input_ack {
            client.input_ack = update.now;
            client.lead = (update.now as i64 - tick as i64).clamp(-127, 127) as i8;
        }
        for (change_tick, input) in update.changes {
            // Every update repeats the changes the client has not seen confirmed.
            if client.newest_change.is_some_and(|newest| change_tick <= newest) {
                continue;
            }
            if change_tick > tick + MAX_INPUT_LEAD || client.pending.len() >= MAX_PENDING_INPUTS {
                break;
            }
            client.newest_change = Some(change_tick);
            client.pending.push_back((change_tick, input));
        }

        if let Some((hash_tick, hash)) = update.hash
            // A report from before the last keyframe says nothing about the world since.
            && hash_tick > self.last_keyframe
            && self.hashes.iter().any(|(t, h)| *t == hash_tick && *h != hash)
        {
            self.stats.desyncs += 1;
            self.keyframe_wanted = true;
        }
        if update.wants_keyframe && tick - self.last_keyframe >= KEYFRAME_COOLDOWN {
            self.keyframe_wanted = true;
        }
    }

    fn connect(&mut self, peer: P, nonce: u32, send: &mut impl FnMut(&P, &[u8])) {
        if let Some(slot) = self.by_peer.get(&peer).copied() {
            if self.clients[slot].as_ref().is_some_and(|c| c.nonce == nonce) {
                // Our welcome was lost and the client asked again.
                protocol::encode_welcome(&mut self.scratch, nonce, slot as u8);
                send(&peer, &self.scratch);
                return;
            }
            // Same address, new session: the old one is over.
            self.remove(slot);
        }
        // A slot whose player is still on the way out of the world is not free yet.
        let free = |slot: &usize| self.clients[*slot].is_none() && !self.leaving.contains(&(*slot as u8));
        let Some(slot) = (0..self.max_players).find(free) else {
            protocol::encode_denied(&mut self.scratch, nonce, protocol::DENIED_FULL);
            send(&peer, &self.scratch);
            return;
        };
        self.clients[slot] = Some(Client {
            peer,
            nonce,
            last_heard: self.clock,
            last_sent: 0,
            joining: true,
            pending: VecDeque::new(),
            newest_change: None,
            input: Input::default(),
            ack: None,
            input_ack: 0,
            lead: LEAD_UNKNOWN,
        });
        self.by_peer.insert(peer, slot);
        protocol::encode_welcome(&mut self.scratch, nonce, slot as u8);
        send(&peer, &self.scratch);
    }

    /// Drops whoever is connected from `peer`: for transports that know when a session ends.
    pub fn disconnect_peer(&mut self, peer: &P) {
        if let Some(slot) = self.by_peer.get(peer).copied() {
            self.remove(slot);
        }
    }

    fn remove(&mut self, slot: usize) {
        if let Some(client) = self.clients[slot].take() {
            self.by_peer.remove(&client.peer);
            if !client.joining {
                self.leaving.push(slot as u8);
            }
        }
        if self.by_peer.is_empty() {
            // Nobody is watching: start the next session from a fresh arena, and spend nothing
            // until then.
            self.world = World::new();
            self.log.clear();
            self.hashes.clear();
            self.leaving.clear();
            self.last_keyframe = 0;
            self.keyframe_wanted = false;
        }
    }

    /// Advances the world one tick and tells the clients what happened. Does nothing while the
    /// server is empty.
    pub fn tick(&mut self, send: &mut impl FnMut(&P, &[u8])) {
        self.clock += 1;
        for slot in 0..MAX_PLAYERS {
            if self.clients[slot]
                .as_ref()
                .is_some_and(|c| self.clock - c.last_heard > TIMEOUT_TICKS)
            {
                self.remove(slot);
            }
        }
        if self.by_peer.is_empty() {
            return;
        }

        // Everything that changes the course of the simulation happens here, at the start of the
        // tick, and goes into the log: these lines are all a client needs to follow along.
        let tick = self.world.tick();
        for slot in self.leaving.drain(..) {
            self.world.set_player_active(slot as usize, false);
            self.log.push_back((tick, Event::Leave(slot)));
        }
        for (slot, client) in self.clients.iter_mut().enumerate() {
            let Some(client) = client else {
                continue;
            };
            if client.joining {
                client.joining = false;
                self.world.set_player_active(slot, true);
                // The newcomer needs the whole world, and has to end up with exactly ours.
                self.keyframe_wanted = true;
            }
            // An input made for a tick already past takes effect now: the server does not rewind.
            while client.pending.front().is_some_and(|(due, _)| *due <= tick) {
                client.input = client.pending.pop_front().expect("front exists").1;
            }
            if client.input != self.world.input(slot) {
                self.world.set_input(slot, client.input);
                self.log.push_back((tick, Event::Input(slot as u8, client.input)));
            }
        }
        if self.keyframe_interval != 0 && tick - self.last_keyframe >= self.keyframe_interval {
            self.keyframe_wanted = true;
        }
        if self.keyframe_wanted {
            self.keyframe_wanted = false;
            // The server rebuilds its own world from the snapshot it sends, exactly as every
            // client will, so all of them continue from identical state.
            let state = self.world.capture();
            self.world = World::from_state(&state);
            // Nothing before a keyframe matters to anyone any more, nor do this tick's other
            // events: the snapshot already includes them.
            self.log.clear();
            self.log.push_back((tick, Event::Keyframe(Box::new(state))));
            self.last_keyframe = tick;
            self.stats.keyframes += 1;
        }

        self.world.step();

        let tick = self.world.tick();
        if tick.is_multiple_of(HASH_INTERVAL) {
            if self.hashes.len() == HASHES_KEPT {
                self.hashes.pop_front();
            }
            self.hashes.push_back((tick, self.world.sync_hash()));
        }

        let mut oldest_needed = tick;
        for client in self.clients.iter_mut().flatten() {
            // A client that has not confirmed the last keyframe starts from it.
            let from = client.ack.unwrap_or(0).max(self.last_keyframe);
            oldest_needed = oldest_needed.min(from);
            let start = self.log.partition_point(|(event_tick, _)| *event_tick < from);
            let news = start < self.log.len();
            let due = if news {
                // Repeated until the client says it has them.
                tick.is_multiple_of(REPORT_INTERVAL)
            } else {
                self.clock - client.last_sent >= KEEPALIVE_TICKS
            };
            if !due {
                continue;
            }
            client.last_sent = self.clock;
            protocol::encode_events(
                &mut self.scratch,
                from,
                tick,
                client.lead,
                client.input_ack,
                self.log.range(start..),
            );
            send(&client.peer, &self.scratch);
        }
        while self
            .log
            .front()
            .is_some_and(|(event_tick, _)| *event_tick < oldest_needed)
        {
            self.log.pop_front();
        }
    }
}
