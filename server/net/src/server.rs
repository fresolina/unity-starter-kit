//! The authoritative game server, without any I/O: feed it datagrams and call [`ServerCore::tick`]
//! sixty times a second. `P` identifies where a datagram came from (a socket address, a
//! WebTransport session), and replies go out through the `send` callback.
//!
//! The server's world is the truth. It never rewinds: an input that arrives late takes effect at
//! the tick the server is on, and that is the tick every client is told. Clients follow by
//! applying the same events to the same simulation.
//!
//! A client that joins is sent the complete state of the simulation, and only that client is:
//! the others learn that a player joined, which is one byte. The same transfer replaces the world
//! of a single client found to differ from the server.

use crate::protocol::{self, Event, NO_WORLD, Reader, STATE_CHUNK_SIZE, StateChunk};
use crate::simulation::Simulation;
use crate::{MAX_PLAYERS, REPORT_INTERVAL, TICK_HZ};
use std::collections::hash_map::RandomState;
use std::collections::{HashMap, VecDeque};
use std::hash::{BuildHasher, Hash};
use std::rc::Rc;

/// A client that says nothing for this long is gone.
const TIMEOUT_TICKS: u64 = 5 * TICK_HZ as u64;
/// With nothing to report, a client still hears from the server this often, so its copy of the
/// world keeps moving forward and the connection is seen to be alive.
const KEEPALIVE_TICKS: u64 = 15;
/// Every this many ticks the world is hashed, for clients to check theirs against.
pub const HASH_INTERVAL: u32 = 60;
const HASHES_KEPT: usize = 16;
/// A client is sent the state again at its own request no more often than this.
const STATE_COOLDOWN: u64 = TICK_HZ as u64;
/// Input changes further ahead of the server than this are not believed.
const MAX_INPUT_LEAD: u32 = 2 * TICK_HZ;
const MAX_PENDING_INPUTS: usize = 256;
/// Ticks between the server-info messages each client gets: once a second.
const INFO_INTERVAL: u64 = TICK_HZ as u64;
/// In an events message's lead: the server has not heard the client's clock yet.
pub const LEAD_UNKNOWN: i8 = i8::MIN;
/// State chunks sent to a loading client per tick: 240 kB/s, so a join takes a fraction of a
/// second on any link that can carry the game.
const CHUNKS_PER_TICK: usize = 4;
/// Chunks sent beyond the last one the client has confirmed before waiting for it to catch up.
const CHUNK_WINDOW: usize = 48;
/// With the window full and nothing confirmed for this long, the window is sent again.
const CHUNK_RESEND_TICKS: u32 = 12;

/// A complete world state on its way to one client.
struct Transfer {
    /// Shared between clients that join in the same tick.
    bytes: Rc<Vec<u8>>,
    /// The tick the state is of, before that tick's events.
    tick: u32,
    /// Chunks the client has received without a gap.
    have: usize,
    next: usize,
    stalled: u32,
}

impl Transfer {
    fn total(&self) -> usize {
        self.bytes.len().div_ceil(STATE_CHUNK_SIZE)
    }
}

struct Client<P, I> {
    peer: P,
    nonce: u32,
    profile: Vec<u8>,
    last_heard: u64,
    last_sent: u64,
    /// Not in the world yet; goes in at the next tick.
    joining: bool,
    /// To be sent the world at the next tick: it joined, or the world it has is wrong.
    needs_state: bool,
    last_state: u64,
    /// The client is showing debug information: send it server info until this time.
    info_until: u64,
    transfer: Option<Transfer>,
    /// Counts the states sent to this client. What it reports about its world only counts when
    /// it names the current one.
    epoch: u8,
    /// Input changes that are not due yet, by the tick the client made them for.
    pending: VecDeque<(u32, I)>,
    newest_change: Option<u32>,
    input: I,
    /// The client holds the world as of this tick. None until it has loaded its state.
    ack: Option<u32>,
    /// Newest client tick heard of: the client's inputs are known up to here.
    input_ack: u32,
    lead: i8,
}

/// A player a server with a roster expects: who, in which slot, and as whom.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct RosterEntry<P> {
    pub peer: P,
    pub slot: u8,
    /// Replaces whatever profile the player connects with.
    pub profile: Vec<u8>,
}

/// Counters for whoever runs the server.
#[derive(Clone, Copy, Default, Debug)]
pub struct ServerStats {
    /// Complete states sent to single clients: one per join, plus any repairs.
    pub transfers: u32,
    /// Snapshots sent to everyone at once ([`ServerCore::request_keyframe`]).
    pub keyframes: u32,
    /// Times a client reported a world that differed from the server's.
    pub desyncs: u32,
}

pub struct ServerCore<P, S: Simulation> {
    world: S,
    clients: [Option<Client<P, S::Input>>; MAX_PLAYERS],
    by_peer: HashMap<P, usize>,
    /// What happened, in tick order, back to the oldest tick a client may still need.
    log: VecDeque<(u32, Event<S::Input>)>,
    last_keyframe: u32,
    keyframe_wanted: bool,
    /// Ticks between keyframes sent regardless; 0 for never.
    keyframe_interval: u32,
    leaving: Vec<u8>,
    hashes: VecDeque<(u32, u32)>,
    max_players: usize,
    /// Keys the connect tokens; random per process.
    secret: RandomState,
    /// Sets this server's tokens apart from others drawn under the same secret.
    salt: u64,
    description: Vec<u8>,
    /// Counts every call to `tick`, including the idle ones. Used for timeouts.
    clock: u64,
    stats: ServerStats,
    /// Microseconds a tick takes, as measured by whoever drives the server.
    tick_cost: u16,
    scratch: Vec<u8>,
    /// Set by [`ServerCore::set_roster`]: only the players on the roster are let in.
    invite_only: bool,
    roster: Vec<RosterEntry<P>>,
    has_had_players: bool,
}

impl<P: Copy + Eq + Hash, S: Simulation> ServerCore<P, S> {
    pub fn new(world: S, max_players: usize) -> Self {
        Self {
            world,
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
            salt: 0,
            description: Vec::new(),
            clock: 0,
            stats: ServerStats::default(),
            tick_cost: 0,
            scratch: Vec::with_capacity(crate::MAX_DATAGRAM),
            invite_only: false,
            roster: Vec::new(),
            has_had_players: false,
        }
    }

    pub fn player_count(&self) -> usize {
        self.by_peer.len()
    }

    /// Admits only these players from now on, each in its own slot and with the profile given
    /// here, whatever it connects with: for a race whose players were chosen elsewhere (a room).
    /// Anybody else is turned away with [`DENIED_NOT_INVITED`](protocol::DENIED_NOT_INVITED).
    /// An empty roster leaves the server open to anyone, as it is without one.
    pub fn set_roster(&mut self, roster: Vec<RosterEntry<P>>) {
        self.invite_only = !roster.is_empty();
        self.roster = roster;
    }

    /// Takes a player off the roster, and out of the world if it is connected.
    pub fn drop_from_roster(&mut self, peer: &P) {
        self.roster.retain(|entry| entry.peer != *peer);
        self.disconnect_peer(peer);
    }

    /// Whether anybody has ever been let in.
    pub fn has_had_players(&self) -> bool {
        self.has_had_players
    }

    pub fn world(&self) -> &S {
        &self.world
    }

    pub fn stats(&self) -> ServerStats {
        self.stats
    }

    /// Puts every peer, this server included, on one quantised snapshot of the world at the next
    /// tick: about a kilobyte to each client. Nothing in normal play needs this; it is the tool
    /// for forcing everyone onto a common state at once.
    pub fn request_keyframe(&mut self) {
        self.keyframe_wanted = true;
    }

    /// Does [`request_keyframe`](Self::request_keyframe) every `ticks` ticks; 0 turns that off.
    /// A keyframe resets the simulation's internal state, so bodies at rest stir and settle
    /// again: a safety net to choose deliberately, not a default.
    pub fn set_keyframe_interval(&mut self, ticks: u32) {
        self.keyframe_interval = ticks;
    }

    /// What the server says of itself to anyone who asks ([`protocol::encode_query`]), such as
    /// the map it runs: at most [`MAX_DESCRIPTION`](protocol::MAX_DESCRIPTION) bytes.
    pub fn set_description(&mut self, description: &[u8]) {
        self.description = description.to_vec();
    }

    /// Keys the connect tokens with `secret`, for a server that is one of many under one secret
    /// (a room server's races): `salt` must be this server's alone. Every hash under the secret
    /// starts with its own label, so the tokens say nothing of anything else drawn from it.
    pub fn set_secret(&mut self, secret: RandomState, salt: u64) {
        self.secret = secret;
        self.salt = salt;
    }

    fn token(&self, peer: &P, nonce: u32) -> u32 {
        self.secret.hash_one(("race", self.salt, peer, nonce)) as u32
    }

    /// Handles one datagram. `verified` says the transport already proved the sender owns its
    /// address (WebTransport); a plain UDP sender has to echo a token first, so a forged source
    /// address can neither take a slot nor make the server send it anything larger than it sent.
    pub fn handle_packet(&mut self, peer: P, verified: bool, data: &[u8], send: &mut impl FnMut(&P, &[u8])) {
        let mut reader = Reader::new(data);
        match reader.u8() {
            Some(protocol::HELLO) => {
                let (Some(magic), Some(version), Some(nonce), fingerprint) =
                    (reader.u32(), reader.u8(), reader.u32(), reader.u32())
                else {
                    return;
                };
                if magic != protocol::MAGIC {
                    return;
                }
                if version != protocol::VERSION || fingerprint != Some(self.world.fingerprint()) {
                    protocol::encode_denied(&mut self.scratch, nonce, protocol::DENIED_VERSION);
                    send(&peer, &self.scratch);
                } else if verified {
                    if let Some(profile) = protocol::decode_profile(&mut reader) {
                        self.connect(peer, nonce, profile, send);
                    }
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
                if token == self.token(&peer, nonce)
                    && let Some(profile) = protocol::decode_profile(&mut reader)
                {
                    self.connect(peer, nonce, profile, send);
                }
            }
            Some(protocol::QUERY) => {
                let (Some(protocol::MAGIC), Some(nonce)) = (reader.u32(), reader.u32()) else {
                    return;
                };
                // Never answer with more than was asked with.
                if data.len() < protocol::QUERY_SIZE {
                    return;
                }
                let server = protocol::Announcement {
                    nonce,
                    version: protocol::VERSION,
                    id: self.secret.hash_one("server") as u32,
                    players: self.by_peer.len() as u8,
                    max_players: self.max_players as u8,
                    description: self.description.clone(),
                };
                protocol::encode_announcement(&mut self.scratch, &server);
                send(&peer, &self.scratch);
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

    fn handle_update(&mut self, slot: usize, update: protocol::Update<S::Input>) {
        let tick = self.world.tick();
        let client = self.clients[slot].as_mut().expect("by_peer points at a client");
        client.last_heard = self.clock;
        if update.wants_info {
            client.info_until = self.clock + 2 * INFO_INTERVAL;
        }

        if let (Some((epoch, have)), Some(transfer)) = (update.loading, client.transfer.as_mut())
            && epoch == client.epoch
            && have as usize > transfer.have
        {
            transfer.have = (have as usize).min(transfer.total());
            transfer.stalled = 0;
        }

        // Input changes count whatever world the client is looking at: they are what the player
        // did. Every update repeats the ones the client has not seen confirmed.
        for (change_tick, input) in update.changes {
            if client.newest_change.is_some_and(|newest| change_tick <= newest) {
                continue;
            }
            if change_tick > tick + MAX_INPUT_LEAD || client.pending.len() >= MAX_PENDING_INPUTS {
                break;
            }
            client.newest_change = Some(change_tick);
            client.pending.push_back((change_tick, input));
        }

        // Asked before looking at which world the client has: a client that could not make a
        // world of what we sent has none to name, and the transfer it is on will never finish.
        if update.wants_state && self.clock - client.last_state >= STATE_COOLDOWN {
            client.needs_state = true;
        }

        // Everything below is about the client's world, and only means something if that is the
        // one we last sent it. Reports still in flight from a world we have since replaced would
        // otherwise pass for progress in the new one.
        if update.ack == NO_WORLD || update.epoch != client.epoch {
            return;
        }
        if client
            .transfer
            .as_ref()
            .is_some_and(|transfer| update.ack >= transfer.tick)
        {
            // It is running on the state we sent.
            client.transfer = None;
        }
        if update.ack <= tick && client.ack.is_none_or(|ack| update.ack > ack) {
            client.ack = Some(update.ack);
        }
        // Updates can arrive out of order; only the newest says anything about the clock.
        if update.now >= client.input_ack {
            client.input_ack = update.now;
            client.lead = (update.now as i64 - tick as i64).clamp(-127, 127) as i8;
        }

        let mismatch = update.hash.is_some_and(|(hash_tick, hash)| {
            // A report from before the last keyframe says nothing about the world since.
            hash_tick > self.last_keyframe && self.hashes.iter().any(|(t, h)| *t == hash_tick && *h != hash)
        });
        if mismatch && !client.needs_state && client.transfer.is_none() {
            self.stats.desyncs += 1;
            client.needs_state = true;
        }
    }

    fn connect(&mut self, peer: P, nonce: u32, profile: Vec<u8>, send: &mut impl FnMut(&P, &[u8])) {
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
        let (slot, profile) = if self.invite_only {
            let Some(entry) = self.roster.iter().find(|entry| entry.peer == peer) else {
                protocol::encode_denied(&mut self.scratch, nonce, protocol::DENIED_NOT_INVITED);
                send(&peer, &self.scratch);
                return;
            };
            let slot = entry.slot as usize;
            if slot >= MAX_PLAYERS || !free(&slot) {
                // Its earlier session is still leaving the world: the client asks again, and gets
                // in after the next tick.
                return;
            }
            (slot, entry.profile.clone())
        } else {
            let Some(slot) = (0..self.max_players).find(free) else {
                protocol::encode_denied(&mut self.scratch, nonce, protocol::DENIED_FULL);
                send(&peer, &self.scratch);
                return;
            };
            (slot, profile)
        };
        self.has_had_players = true;
        self.clients[slot] = Some(Client {
            peer,
            nonce,
            profile,
            last_heard: self.clock,
            last_sent: 0,
            joining: true,
            needs_state: true,
            last_state: 0,
            info_until: 0,
            transfer: None,
            epoch: 0,
            pending: VecDeque::new(),
            newest_change: None,
            input: S::Input::default(),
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
            // Nobody is watching. The world stays exactly as it was left, for whoever connects
            // next; time in it simply stops until then. Only what was kept for the clients' sake
            // goes: there is nobody to send the log to, and the last player's leaving needs no
            // announcing.
            for slot in self.leaving.drain(..) {
                self.world.set_player_active(slot as usize, false);
            }
            self.log.clear();
            self.keyframe_wanted = false;
        }
    }

    /// Tells the server how long its ticks take, for the clients' debug displays. The server
    /// core reads no clock itself, so whoever drives it measures.
    pub fn set_tick_cost(&mut self, microseconds: u32) {
        self.tick_cost = microseconds.min(u16::MAX as u32) as u16;
    }

    fn info(&self) -> protocol::ServerInfo {
        protocol::ServerInfo {
            players: self.by_peer.len() as u8,
            max_players: self.max_players as u8,
            awake_bodies: self.world.awake_count() as u8,
            tick_cost: self.tick_cost,
            uptime: (self.clock / TICK_HZ as u64).min(u32::MAX as u64) as u32,
            transfers: self.stats.transfers.min(u16::MAX as u32) as u16,
            keyframes: self.stats.keyframes.min(u16::MAX as u32) as u16,
            desyncs: self.stats.desyncs.min(u16::MAX as u32) as u16,
            log_length: self.log.len().min(u16::MAX as usize) as u16,
        }
    }

    /// Advances the world one tick and tells the clients what happened. While the server is
    /// empty the world stands still.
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

        // A client that needs the world gets it as it stands now, before this tick's events. It
        // then follows from this tick like everyone else, its own arrival included.
        let tick = self.world.tick();
        let mut state = None;
        for client in self.clients.iter_mut().flatten().filter(|client| client.needs_state) {
            let bytes = state.get_or_insert_with(|| Rc::new(self.world.to_bytes()));
            client.needs_state = false;
            client.last_state = self.clock;
            client.epoch = client.epoch.wrapping_add(1);
            client.ack = None;
            client.transfer = Some(Transfer {
                bytes: bytes.clone(),
                tick,
                have: 0,
                next: 0,
                stalled: 0,
            });
            self.stats.transfers += 1;
        }

        // Everything that changes the course of the simulation happens here, at the start of the
        // tick, and goes into the log: these lines are all a client needs to follow along.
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
                self.world.set_player_profile(slot, &client.profile);
                self.log
                    .push_back((tick, Event::Join(slot as u8, client.profile.clone())));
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
        if std::mem::take(&mut self.keyframe_wanted)
            && let Some(state) = self.world.to_keyframe()
        {
            // The server rebuilds its own world from the snapshot it sends, exactly as every
            // client will, so all of them continue from identical state.
            self.world = self
                .world
                .load_keyframe(tick, &state)
                .expect("a world loads its own keyframe");
            // Nothing before a keyframe matters to anyone any more, nor do this tick's other
            // events: the snapshot already includes them.
            self.log.clear();
            self.log.push_back((tick, Event::Keyframe(state)));
            self.last_keyframe = tick;
            self.stats.keyframes += 1;
            // A state on its way to a client is of the world before the keyframe. Start over
            // with the world as it is after.
            for client in self.clients.iter_mut().flatten() {
                if client.transfer.take().is_some() {
                    client.needs_state = true;
                }
            }
        }

        self.world.step();

        let tick = self.world.tick();
        if tick.is_multiple_of(HASH_INTERVAL) {
            if self.hashes.len() == HASHES_KEPT {
                self.hashes.pop_front();
            }
            self.hashes.push_back((tick, self.world.sync_hash()));
        }

        let info = self.info();
        let mut oldest_needed = tick;
        for (slot, client) in self.clients.iter_mut().enumerate() {
            let Some(client) = client else {
                continue;
            };
            // Once a second to whoever is looking, staggered so they are not all told in the
            // same tick.
            if self.clock < client.info_until && (self.clock + slot as u64).is_multiple_of(INFO_INTERVAL) {
                protocol::encode_info(&mut self.scratch, &info);
                send(&client.peer, &self.scratch);
            }
            // Where this client's account of events starts: what it has confirmed, or the state
            // it is loading, and never before the last keyframe, which replaces everything.
            let base = client
                .ack
                .or(client.transfer.as_ref().map(|transfer| transfer.tick))
                .unwrap_or(0);
            let from = base.max(self.last_keyframe);
            oldest_needed = oldest_needed.min(from);

            if let Some(transfer) = client.transfer.as_mut() {
                send_chunks(transfer, client.epoch, &client.peer, &mut self.scratch, send);
                client.last_sent = self.clock;
                // Events would mean nothing to it until it has the world they apply to.
                continue;
            }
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

/// Sends the next few chunks of a state: a window ahead of what the client has confirmed, and
/// that window again if nothing is confirmed for a while.
fn send_chunks<P>(
    transfer: &mut Transfer,
    epoch: u8,
    peer: &P,
    scratch: &mut Vec<u8>,
    send: &mut impl FnMut(&P, &[u8]),
) {
    let total = transfer.total();
    let limit = total.min(transfer.have + CHUNK_WINDOW);
    if transfer.next < transfer.have {
        transfer.next = transfer.have;
    }
    if transfer.next >= limit {
        transfer.stalled += 1;
        if transfer.stalled < CHUNK_RESEND_TICKS {
            return;
        }
        transfer.stalled = 0;
        transfer.next = transfer.have;
    }
    for index in transfer.next..limit.min(transfer.next + CHUNKS_PER_TICK) {
        let start = index * STATE_CHUNK_SIZE;
        let data = &transfer.bytes[start..transfer.bytes.len().min(start + STATE_CHUNK_SIZE)];
        protocol::encode_state_chunk(
            scratch,
            &StateChunk {
                epoch,
                total: total as u16,
                index: index as u16,
                data,
            },
        );
        send(peer, scratch);
        transfer.next = index + 1;
    }
}
