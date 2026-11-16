//! The authoritative game server, without any I/O: feed it datagrams and call [`ServerCore::tick`]
//! sixty times a second. `P` identifies where a datagram came from (a socket address, a
//! WebTransport session), and replies go out through the `send` callback.

use crate::protocol::{self, Reader};
use crate::world::{Input, World, WorldState};
use crate::{MAX_PLAYERS, SNAPSHOT_INTERVAL, TICK_HZ};
use std::collections::hash_map::RandomState;
use std::collections::{HashMap, VecDeque};
use std::hash::{BuildHasher, Hash};

/// Snapshots kept as delta baselines: 1.6 s worth. A client further behind gets a full one.
const HISTORY: usize = 32;
/// Inputs buffered per client, by tick.
const INPUT_WINDOW: usize = 64;
/// A client that says nothing for this long is gone.
const TIMEOUT_TICKS: u64 = 5 * TICK_HZ as u64;

struct Client<P> {
    peer: P,
    nonce: u32,
    last_heard: u64,
    /// Ring by tick; an entry counts only if its label matches the tick asked for.
    inputs: [(u32, Input); INPUT_WINDOW],
    newest_input: u32,
    last_input: Input,
    /// Newest snapshot tick the client says it holds.
    ack: Option<u32>,
}

pub struct ServerCore<P> {
    world: World,
    clients: [Option<Client<P>>; MAX_PLAYERS],
    by_peer: HashMap<P, usize>,
    history: VecDeque<WorldState>,
    max_players: usize,
    /// Keys the connect tokens; random per process.
    secret: RandomState,
    /// Counts every call to `tick`, including the idle ones. Used for timeouts.
    clock: u64,
    scratch: Vec<u8>,
}

impl<P: Copy + Eq + Hash> ServerCore<P> {
    pub fn new(max_players: usize) -> Self {
        Self {
            world: World::new(),
            clients: std::array::from_fn(|_| None),
            by_peer: HashMap::new(),
            history: VecDeque::with_capacity(HISTORY),
            max_players: max_players.clamp(1, MAX_PLAYERS),
            secret: RandomState::new(),
            clock: 0,
            scratch: Vec::with_capacity(crate::MAX_DATAGRAM),
        }
    }

    pub fn player_count(&self) -> usize {
        self.by_peer.len()
    }

    pub fn world(&self) -> &World {
        &self.world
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
            Some(protocol::INPUT) => {
                let Some(slot) = self.by_peer.get(&peer).copied() else {
                    return;
                };
                let Some(message) = protocol::decode_input(&mut reader) else {
                    return;
                };
                let tick = self.world.tick();
                let client = self.clients[slot].as_mut().expect("by_peer points at a client");
                client.last_heard = self.clock;
                if client.ack.is_none_or(|ack| message.ack > ack) && message.ack <= tick {
                    client.ack = Some(message.ack);
                }
                for (age, input) in message.inputs[..message.count].iter().enumerate() {
                    let Some(label) = message.newest.checked_sub(age as u32) else {
                        break;
                    };
                    // Too old to matter, or further ahead than the window holds.
                    if label < tick || label - tick >= INPUT_WINDOW as u32 {
                        continue;
                    }
                    client.inputs[label as usize % INPUT_WINDOW] = (label, *input);
                    client.newest_input = client.newest_input.max(label);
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

    fn connect(&mut self, peer: P, nonce: u32, send: &mut impl FnMut(&P, &[u8])) {
        if let Some(slot) = self.by_peer.get(&peer).copied() {
            if self.clients[slot].as_ref().is_some_and(|c| c.nonce == nonce) {
                // Our welcome was lost and the client asked again.
                protocol::encode_welcome(&mut self.scratch, nonce, slot as u8, self.world.tick());
                send(&peer, &self.scratch);
                return;
            }
            // Same address, new session: the old one is over.
            self.remove(slot);
        }
        let Some(slot) = (0..self.max_players).find(|slot| self.clients[*slot].is_none()) else {
            protocol::encode_denied(&mut self.scratch, nonce, protocol::DENIED_FULL);
            send(&peer, &self.scratch);
            return;
        };
        self.clients[slot] = Some(Client {
            peer,
            nonce,
            last_heard: self.clock,
            inputs: [(u32::MAX, Input::default()); INPUT_WINDOW],
            newest_input: self.world.tick(),
            last_input: Input::default(),
            ack: None,
        });
        self.by_peer.insert(peer, slot);
        self.world.set_player_active(slot, true);
        protocol::encode_welcome(&mut self.scratch, nonce, slot as u8, self.world.tick());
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
            self.world.set_player_active(slot, false);
        }
        if self.by_peer.is_empty() {
            // Nobody is watching: start the next session from a fresh arena, and spend nothing
            // until then.
            self.world = World::new();
            self.history.clear();
        }
    }

    /// Advances the world one tick and sends the snapshots that are due. Does nothing while the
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

        let tick = self.world.tick();
        for (slot, client) in self.clients.iter_mut().enumerate() {
            let Some(client) = client else {
                continue;
            };
            let (label, input) = client.inputs[tick as usize % INPUT_WINDOW];
            if label == tick {
                client.last_input = input;
            }
            // An input that did not arrive in time is taken to be the previous one again.
            self.world.set_input(slot, client.last_input);
        }
        self.world.step();

        let tick = self.world.tick();
        if !tick.is_multiple_of(SNAPSHOT_INTERVAL) {
            return;
        }
        if self.history.len() == HISTORY {
            self.history.pop_front();
        }
        self.history.push_back(self.world.capture());
        let state = self.history.back().expect("just pushed");
        for client in self.clients.iter().flatten() {
            let baseline = client.ack.and_then(|ack| self.history.iter().find(|s| s.tick == ack));
            let lead = (client.newest_input as i64 - tick as i64).clamp(i8::MIN as i64, i8::MAX as i64) as i8;
            protocol::encode_snapshot(&mut self.scratch, state, baseline, lead);
            send(&client.peer, &self.scratch);
        }
    }
}
