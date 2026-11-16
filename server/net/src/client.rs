//! The client end, without any I/O: prediction, reconciliation and the pose to draw.
//!
//! The client runs the same [`World`] as the server, a few ticks ahead of it, so its own input
//! takes effect at once. Every snapshot is compared with what the client had predicted for that
//! tick. Because the simulation is deterministic the two normally agree and nothing happens; when
//! they do not (another player did something unforeseen), the client rewinds to the snapshot and
//! replays its inputs since.

use crate::protocol::{self, INPUT_REDUNDANCY, Reader};
use crate::world::{Input, World, WorldState};
use crate::{MAX_PLAYERS, TICK_DT};
use rapier3d::prelude::{Rotation, Vector};
use std::collections::VecDeque;

/// Ticks of inputs and predicted states kept: how far back a snapshot can rewind (2 s).
const WINDOW: usize = 128;
/// Server snapshots kept as delta baselines. Matches the server's history.
const RECEIVED: usize = 32;
/// How many ticks ahead of the server our newest input should arrive: the jitter buffer.
const TARGET_LEAD: i32 = 2;
const HELLO_INTERVAL: f32 = 0.25;
const TIMEOUT: f32 = 5.0;
/// Never simulate more than this much time in one update, however long the frame took.
const MAX_CATCH_UP: f32 = 0.25;
/// A correction is blended out by this factor per tick (half gone in about four ticks).
const OFFSET_DECAY: f32 = 0.85;
/// A correction larger than this is shown at once: the body really is somewhere else.
const MAX_OFFSET: f32 = 2.0;

/// The numbers are part of the plugin's C interface.
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
#[repr(u8)]
pub enum ClientState {
    Idle = 0,
    Connecting = 1,
    Connected = 2,
    /// The server stopped answering, or we left.
    Disconnected = 3,
    /// The server is full.
    DeniedFull = 4,
    /// The server speaks another protocol version.
    DeniedVersion = 5,
}

#[derive(Clone, Copy, Default, Debug)]
pub struct ClientStats {
    /// Ticks simulated, replays not counted.
    pub tick: u32,
    pub last_snapshot_tick: u32,
    /// Snapshots that disagreed with the prediction and caused a rewind.
    pub corrections: u32,
    /// Ticks re-simulated by those rewinds.
    pub replayed_ticks: u32,
    /// The server's latest report of how early our inputs arrive, in ticks.
    pub lead: i32,
    /// Round trip estimate in milliseconds, from how far ahead of the snapshots we run.
    pub round_trip_ms: f32,
    pub snapshots: u32,
}

/// A body's pose for drawing: interpolated between ticks, with corrections blended in.
#[derive(Clone, Copy, Debug)]
pub struct ViewPose {
    pub position: Vector,
    pub rotation: Rotation,
}

pub struct ClientCore {
    state: ClientState,
    nonce: u32,
    token: Option<u32>,
    hello_timer: f32,
    silence: f32,
    slot: usize,
    world: World,
    accumulator: f32,
    time_scale: f32,
    /// False until the first snapshot has told us what tick it is.
    synced: bool,
    /// Ticks to hold still, when we got too far ahead of the server.
    stall: u32,
    /// Ticks until the next lead report is acted on by jumping; reports already in flight
    /// describe the time before the last jump.
    lead_cooldown: u32,
    current_input: Input,
    inputs: Vec<(u32, Input)>,
    /// Our predicted state for each recent tick.
    predicted: Vec<Option<WorldState>>,
    received: VecDeque<WorldState>,
    blank: WorldState,
    last_snapshot: Option<u32>,
    previous: Vec<(Vector, Rotation)>,
    offsets: Vec<Vector>,
    outgoing: VecDeque<Vec<u8>>,
    stats: ClientStats,
}

impl Default for ClientCore {
    fn default() -> Self {
        Self::new()
    }
}

impl ClientCore {
    pub fn new() -> Self {
        let world = World::new();
        let count = world.bodies().len();
        Self {
            state: ClientState::Idle,
            nonce: 0,
            token: None,
            hello_timer: 0.0,
            silence: 0.0,
            slot: 0,
            blank: world.capture(),
            previous: (0..count).map(|id| world.pose(id)).collect(),
            offsets: vec![Vector::ZERO; count],
            world,
            accumulator: 0.0,
            time_scale: 1.0,
            synced: false,
            stall: 0,
            lead_cooldown: 0,
            current_input: Input::default(),
            inputs: vec![(u32::MAX, Input::default()); WINDOW],
            predicted: vec![None; WINDOW],
            received: VecDeque::with_capacity(RECEIVED),
            last_snapshot: None,
            outgoing: VecDeque::new(),
            stats: ClientStats::default(),
        }
    }

    pub fn state(&self) -> ClientState {
        self.state
    }

    /// Our player slot, which is also our body's id. Meaningful once connected.
    pub fn slot(&self) -> usize {
        self.slot
    }

    pub fn world(&self) -> &World {
        &self.world
    }

    pub fn stats(&self) -> ClientStats {
        self.stats
    }

    /// Starts connecting. `nonce` should be random: it tells this session's replies from those
    /// meant for an earlier one on the same address.
    pub fn connect(&mut self, nonce: u32) {
        *self = Self::new();
        self.nonce = nonce;
        self.state = ClientState::Connecting;
        self.hello_timer = HELLO_INTERVAL;
    }

    /// Tells the server we are leaving. Send what [`poll_send`](Self::poll_send) returns after.
    pub fn disconnect(&mut self) {
        if self.state == ClientState::Connected {
            let mut packet = Vec::new();
            protocol::encode_disconnect(&mut packet, self.nonce);
            self.outgoing.push_back(packet);
        }
        if matches!(self.state, ClientState::Connected | ClientState::Connecting) {
            self.state = ClientState::Disconnected;
        }
    }

    /// The controls to apply from the next tick on.
    pub fn set_input(&mut self, input: Input) {
        self.current_input = input;
    }

    /// Next datagram to send, if any.
    pub fn poll_send(&mut self) -> Option<Vec<u8>> {
        self.outgoing.pop_front()
    }

    /// Advances by `dt` seconds of real time. Returns the number of ticks simulated.
    pub fn update(&mut self, dt: f32) -> u32 {
        // A frame that took seconds (a loading hitch, a paused tab) is not seconds of network
        // silence, and is not worth simulating in full either.
        let dt = dt.clamp(0.0, MAX_CATCH_UP);
        match self.state {
            ClientState::Connecting => {
                self.silence += dt;
                self.hello_timer += dt;
                if self.silence > TIMEOUT {
                    self.state = ClientState::Disconnected;
                } else if self.hello_timer >= HELLO_INTERVAL {
                    self.hello_timer = 0.0;
                    let mut packet = Vec::new();
                    match self.token {
                        Some(token) => protocol::encode_connect(&mut packet, self.nonce, token),
                        None => protocol::encode_hello(&mut packet, self.nonce),
                    }
                    self.outgoing.push_back(packet);
                }
                0
            }
            ClientState::Connected => {
                self.silence += dt;
                if self.silence > TIMEOUT {
                    self.state = ClientState::Disconnected;
                    return 0;
                }
                if !self.synced {
                    return 0;
                }
                self.accumulator = (self.accumulator + dt * self.time_scale).min(MAX_CATCH_UP);
                let mut ticks = 0;
                while self.accumulator >= TICK_DT {
                    self.accumulator -= TICK_DT;
                    if self.stall > 0 {
                        self.stall -= 1;
                        continue;
                    }
                    self.predict_tick();
                    ticks += 1;
                }
                ticks
            }
            _ => 0,
        }
    }

    /// Simulates one new tick with the current input and tells the server about it.
    fn predict_tick(&mut self) {
        let tick = self.world.tick();
        self.inputs[tick as usize % WINDOW] = (tick, self.current_input);
        self.step_recorded(self.current_input);
        for offset in &mut self.offsets {
            *offset *= OFFSET_DECAY;
        }
        self.lead_cooldown = self.lead_cooldown.saturating_sub(1);
        self.stats.tick = self.world.tick();

        let mut recent = [Input::default(); INPUT_REDUNDANCY];
        let mut count = 0;
        for age in 0..INPUT_REDUNDANCY as u32 {
            let Some(label) = tick.checked_sub(age) else {
                break;
            };
            let (stored, input) = self.inputs[label as usize % WINDOW];
            if stored != label {
                break;
            }
            recent[count] = input;
            count += 1;
        }
        let mut packet = Vec::with_capacity(10 + 3 * count);
        protocol::encode_input(&mut packet, self.last_snapshot.unwrap_or(0), tick, &recent[..count]);
        self.outgoing.push_back(packet);
    }

    /// Steps the world with our input and remembers the result as the prediction for that tick.
    fn step_recorded(&mut self, input: Input) {
        for (id, pose) in self.previous.iter_mut().enumerate() {
            *pose = self.world.pose(id);
        }
        self.world.set_input(self.slot, input);
        self.world.step();
        let tick = self.world.tick();
        self.predicted[tick as usize % WINDOW] = Some(self.world.capture());
    }

    /// Handles one datagram from the server.
    pub fn receive(&mut self, data: &[u8]) {
        let mut reader = Reader::new(data);
        let Some(kind) = reader.u8() else {
            return;
        };
        match (kind, self.state) {
            (protocol::CHALLENGE, ClientState::Connecting) => {
                if reader.u32() == Some(self.nonce)
                    && let Some(token) = reader.u32()
                {
                    self.token = Some(token);
                    // Answer at once rather than on the next resend.
                    self.hello_timer = HELLO_INTERVAL;
                }
            }
            (protocol::WELCOME, ClientState::Connecting) => {
                if reader.u32() != Some(self.nonce) {
                    return;
                }
                let (Some(slot), Some(rate), Some(_interval), Some(_tick)) =
                    (reader.u8(), reader.u8(), reader.u8(), reader.u32())
                else {
                    return;
                };
                if slot as usize >= MAX_PLAYERS || rate as u32 != crate::TICK_HZ {
                    self.state = ClientState::DeniedVersion;
                    return;
                }
                self.slot = slot as usize;
                self.state = ClientState::Connected;
                self.silence = 0.0;
            }
            (protocol::DENIED, ClientState::Connecting) => {
                if reader.u32() == Some(self.nonce) {
                    self.state = match reader.u8() {
                        Some(protocol::DENIED_FULL) => ClientState::DeniedFull,
                        _ => ClientState::DeniedVersion,
                    };
                }
            }
            (protocol::SNAPSHOT, ClientState::Connected) => self.receive_snapshot(&mut reader),
            _ => {}
        }
    }

    fn receive_snapshot(&mut self, reader: &mut Reader) {
        let Some(header) = protocol::decode_snapshot_header(reader) else {
            return;
        };
        if self.last_snapshot.is_some_and(|last| header.tick <= last) {
            return; // Out of order or a duplicate.
        }
        let baseline = match header.baseline {
            Some(tick) => match self.received.iter().find(|s| s.tick == tick) {
                Some(baseline) => baseline,
                // We no longer hold what this is a delta against. Our next input still acks what
                // we do hold, and the server falls back to a full snapshot when that is too old.
                None => return,
            },
            None => &self.blank,
        };
        let Some(snapshot) = protocol::decode_snapshot_body(reader, &header, baseline) else {
            return;
        };

        self.silence = 0.0;
        self.last_snapshot = Some(snapshot.tick);
        self.stats.snapshots += 1;
        self.stats.last_snapshot_tick = snapshot.tick;
        self.stats.lead = header.lead as i32;
        if self.received.len() == RECEIVED {
            self.received.pop_front();
        }
        self.received.push_back(snapshot);
        let snapshot = self.received.back().expect("just pushed").clone();

        let now = self.world.tick();

        if !self.synced || snapshot.tick > now || now - snapshot.tick >= WINDOW as u32 {
            self.resynchronise(&snapshot);
            return;
        }

        self.stats.round_trip_ms = ((now - snapshot.tick) as i32 - header.lead as i32).max(0) as f32 * TICK_DT * 1000.0;
        self.steer_clock(header.lead as i32);
        // Steering may have simulated ahead.
        let now = self.world.tick();

        let agrees = self.predicted[snapshot.tick as usize % WINDOW]
            .as_ref()
            .is_some_and(|predicted| self.agrees(predicted, &snapshot));
        if agrees {
            return;
        }

        // Rewind to the server's state and replay our inputs since.
        let before: Vec<Vector> = (0..self.offsets.len())
            .map(|id| self.world.pose(id).0 + self.offsets[id])
            .collect();
        self.world.apply(&snapshot);
        for tick in snapshot.tick..now {
            let (label, stored) = self.inputs[tick as usize % WINDOW];
            let input = if label == tick { stored } else { self.current_input };
            self.step_recorded(input);
        }
        self.stats.corrections += 1;
        self.stats.replayed_ticks += now - snapshot.tick;
        // Keep drawing each body where it was and let the difference fade, instead of popping.
        for (id, offset) in self.offsets.iter_mut().enumerate() {
            let jump = before[id] - self.world.pose(id).0;
            *offset = if jump.length() <= MAX_OFFSET {
                jump
            } else {
                Vector::ZERO
            };
        }
    }

    /// Whether the state we predicted for a tick matches the server's for the same tick.
    fn agrees(&self, predicted: &WorldState, snapshot: &WorldState) -> bool {
        if predicted.active != snapshot.active || predicted.grounded != snapshot.grounded {
            return false;
        }
        for id in 0..snapshot.bodies.len() {
            if id < MAX_PLAYERS {
                if snapshot.active & (1 << id) == 0 {
                    continue;
                }
                // Another player's input is the one thing we cannot predict. If it changed, what
                // we simulated after this tick is wrong even though this tick still matches.
                if id != self.slot && predicted.inputs[id] != snapshot.inputs[id] {
                    return false;
                }
            }
            if !predicted.bodies[id].agrees_with(&snapshot.bodies[id]) {
                return false;
            }
        }
        true
    }

    /// Jumps to the server's time: on the first snapshot, and after a stall too long to replay.
    fn resynchronise(&mut self, snapshot: &WorldState) {
        self.world.apply(snapshot);
        self.predicted.iter_mut().for_each(|p| *p = None);
        self.synced = true;
        self.stall = 0;
        self.accumulator = 0.0;
        self.time_scale = 1.0;
        // Start a little ahead. The server's lead reports pull us the rest of the way, which
        // depends on the round trip we do not know yet.
        self.advance(TARGET_LEAD as u32 + 2);
        for (id, pose) in self.previous.iter_mut().enumerate() {
            *pose = self.world.pose(id);
        }
        self.offsets.iter_mut().for_each(|o| *o = Vector::ZERO);
    }

    /// Simulates `ticks` extra ticks right now, to get further ahead of the server.
    fn advance(&mut self, ticks: u32) {
        for _ in 0..ticks {
            self.predict_tick();
        }
        self.lead_cooldown = 30;
    }

    /// Keeps our inputs arriving [`TARGET_LEAD`] ticks before the server needs them: small errors
    /// by running the clock slightly fast or slow, large ones by jumping.
    fn steer_clock(&mut self, lead: i32) {
        let error = lead - TARGET_LEAD;
        if self.lead_cooldown == 0 && error <= -3 {
            self.advance((-error).min(30) as u32);
            self.time_scale = 1.0;
        } else if self.lead_cooldown == 0 && error >= 6 {
            self.stall = error.min(30) as u32;
            self.lead_cooldown = 30 + self.stall;
            self.time_scale = 1.0;
        } else {
            self.time_scale = (1.0 - 0.01 * error as f32).clamp(0.95, 1.05);
        }
    }

    /// Where to draw a body this frame.
    pub fn view_pose(&self, id: usize) -> ViewPose {
        let alpha = (self.accumulator / TICK_DT).clamp(0.0, 1.0);
        let (from_position, from_rotation) = self.previous[id];
        let (to_position, to_rotation) = self.world.pose(id);
        ViewPose {
            position: from_position.lerp(to_position, alpha) + self.offsets[id],
            rotation: from_rotation.slerp(to_rotation, alpha),
        }
    }
}
