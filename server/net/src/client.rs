//! The client end, without any I/O: following the server, predicting ahead of it, and the pose
//! to draw.
//!
//! The client keeps two copies of the simulation:
//!
//! - The **confirmed** world only ever applies what the server said happened, at the ticks the
//!   server said. It is the server's world exactly, a little in the past.
//! - The **predicted** world is what is drawn. It runs a few ticks ahead of the server, applying
//!   the local player's input at once and assuming everyone else carries on as they were.
//!
//! Each time the confirmed world advances, it is compared with what the predicted world held at
//! that tick. They normally match bit for bit and nothing happens. When they do not (another
//! player did something, or one of our inputs reached the server late), the predicted world is
//! thrown away, copied afresh from the confirmed one, and the ticks since are replayed with our
//! inputs. The same thing happens whenever news of an earlier tick arrives late or out of order:
//! the confirmed world moves forward from where it was, and the prediction is rebuilt on top.
//!
//! **This is the reference implementation of the client algorithm of `server/PROTOCOL.md`
//! (section 7).** The kit's C# `RaceClient` (`packages/starter-kit/Runtime/Network`) is a port of
//! it, function by function, and its differential test requires the two to send the same datagrams
//! and hold the same worlds every frame: change both together.

use crate::protocol::{self, Event, NO_WORLD, Reader, StateChunk, Update};
use crate::server::{HASH_INTERVAL, LEAD_UNKNOWN};
use crate::simulation::Simulation;
use crate::{MAX_PLAYERS, TICK_DT};
use rapier3d::prelude::{Rotation, Vector};
use std::collections::VecDeque;

/// Ticks of inputs and predicted hashes kept: how far ahead of the confirmed world the
/// prediction may run before it is simply restarted (2 s).
const WINDOW: usize = 128;
/// How many ticks ahead of the server our newest input should arrive: the jitter buffer.
const TARGET_LEAD: i32 = 2;
const HELLO_INTERVAL: f32 = 0.25;
const TIMEOUT: f32 = 5.0;
/// Never simulate more than this much time in one update, however long the frame took.
const MAX_CATCH_UP: f32 = 0.25;
/// With nothing to say, the server still hears from us this often (in ticks).
const KEEPALIVE_TICKS: u32 = 15;
/// An input change the server has not confirmed is repeated this often (in ticks).
const RESEND_TICKS: u32 = 3;
/// A correction is blended out by this factor per tick (half gone in about four ticks).
const OFFSET_DECAY: f32 = 0.85;
/// Packets we could not use in a row before asking the server for the state again.
const GAPS_BEFORE_ASKING: u32 = 20;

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
    /// The server only admits players it expects (a room's race), and we are not one of them.
    DeniedNotInvited = 6,
}

#[derive(Clone, Copy, Default, Debug)]
pub struct ClientStats {
    /// The predicted world's tick.
    pub tick: u32,
    /// The confirmed world's tick: how far the server's account has been followed.
    pub confirmed_tick: u32,
    /// Event packets received.
    pub packets: u32,
    /// Whole worlds received: the state we joined with, and any sent since to replace ours.
    pub snapshots: u32,
    /// Times the prediction turned out wrong and was rebuilt.
    pub corrections: u32,
    /// Ticks re-simulated by those rebuilds.
    pub replayed_ticks: u32,
    /// The server's latest report of how early our updates arrive, in ticks.
    pub lead: i32,
    /// Round trip estimate in milliseconds, from how far ahead of the confirmed world we run.
    pub round_trip_ms: f32,
    /// How fast our clock is being run to keep the lead on target: 1 is real time.
    pub time_scale: f32,
    /// Bodies awake in the world we draw, and player slots in use.
    pub awake_bodies: u32,
    pub players: u32,
    /// Input changes the server has not confirmed yet.
    pub pending_inputs: u32,
    /// A world state being received: chunks in, and chunks in all (0 when none is).
    pub loading_have: u32,
    pub loading_total: u32,
    /// Microseconds to step the confirmed world by one tick (a running average). Like the other
    /// timings, 0 where there is no clock to measure with (WebGL).
    pub confirmed_step_us: f32,
    /// Microseconds to step the predicted world by one tick, including recording its hash (a
    /// running average).
    pub predicted_step_us: f32,
    /// The latest rebuild of the prediction: ticks replayed, and microseconds it took, the copy
    /// of the confirmed world included.
    pub last_replay_ticks: u32,
    pub last_replay_us: f32,
    /// The slowest rebuild so far.
    pub worst_replay_us: f32,
}

/// Nanoseconds from some fixed moment, for timing. Supplied by the platform.
pub type Clock = fn() -> u64;

/// The clock to time with, where the platform has one. Not available to the browser build:
/// `Instant::now` panics on `wasm32-unknown-unknown`.
fn platform_clock() -> Option<Clock> {
    #[cfg(not(all(target_arch = "wasm32", target_os = "unknown")))]
    {
        use std::sync::OnceLock;
        use std::time::Instant;
        static START: OnceLock<Instant> = OnceLock::new();
        Some(|| START.get_or_init(Instant::now).elapsed().as_nanos() as u64)
    }
    #[cfg(all(target_arch = "wasm32", target_os = "unknown"))]
    None
}

fn now_ns(clock: Option<Clock>) -> u64 {
    clock.map_or(0, |clock| clock())
}

/// Microseconds since `started`, a value from [`now_ns`].
fn elapsed_us(clock: Option<Clock>, started: u64) -> f32 {
    now_ns(clock).saturating_sub(started) as f32 / 1000.0
}

/// Moves a running average a little towards a new sample.
fn average(value: &mut f32, sample: f32) {
    *value = if *value == 0.0 {
        sample
    } else {
        *value + (sample - *value) * 0.05
    };
}

/// A body's pose for drawing: interpolated between ticks, with corrections blended in.
#[derive(Clone, Copy, Debug)]
pub struct ViewPose {
    pub position: Vector,
    pub rotation: Rotation,
}

struct Loading {
    epoch: u8,
    chunks: Vec<Option<Vec<u8>>>,
    /// Chunks received without a gap.
    have: usize,
}

pub struct ClientCore<S: Simulation> {
    state: ClientState,
    nonce: u32,
    token: Option<u32>,
    hello_timer: f32,
    silence: f32,
    slot: usize,
    /// The server's world as far as we have been told. None until the first keyframe.
    confirmed: Option<S>,
    predicted: S,
    /// False until the prediction has been started from a confirmed world.
    synced: bool,
    accumulator: f32,
    time_scale: f32,
    /// Ticks to hold still, when we got too far ahead of the server.
    stall: u32,
    /// Ticks until the next lead report is acted on by jumping; reports already in flight
    /// describe the time before the last jump.
    lead_cooldown: u32,
    /// Starts as the untouched world's input (slot 0), what the server's world holds for a
    /// slot nobody has sent an input for; see `server/PROTOCOL.md`, section 7.
    current_input: S::Input,
    /// Our input for each recent tick, to replay.
    inputs: Vec<(u32, S::Input)>,
    /// The predicted world's hash at each recent tick, to compare the confirmed world against.
    hashes: Vec<(u32, u32)>,
    /// Input changes the server has not confirmed receiving, oldest first.
    changes: VecDeque<(u32, S::Input)>,
    last_sent_input: S::Input,
    ticks_since_send: u32,
    /// The server sent something worth confirming at once.
    ack_due: bool,
    hash_report: Option<(u32, u32)>,
    unusable_packets: u32,
    /// Which state transfer our confirmed world came from; 0 before the first.
    epoch: u8,
    /// A state arriving in chunks.
    loading: Option<Loading>,
    wants_state: bool,
    /// A world nothing has happened in: what the server's state is loaded into.
    blank: S,
    previous: Vec<(Vector, Rotation)>,
    /// What is added to each body when drawn, to blend out a correction.
    offsets: Vec<Vector>,
    turns: Vec<Rotation>,
    outgoing: VecDeque<Vec<u8>>,
    stats: ClientStats,
    server_info: Option<protocol::ServerInfo>,
    wants_info: bool,
    /// What everybody is told of us.
    profile: Vec<u8>,
    clock: Option<Clock>,
}

impl<S: Simulation> ClientCore<S> {
    /// `world` is the map to play on, as yet untouched; the server must run the same one.
    pub fn new(world: S) -> Self {
        let count = world.body_count();
        let untouched = world.input(0);
        Self {
            state: ClientState::Idle,
            nonce: 0,
            token: None,
            hello_timer: 0.0,
            silence: 0.0,
            slot: 0,
            blank: world.clone(),
            previous: (0..count).map(|id| world.pose(id)).collect(),
            offsets: vec![Vector::ZERO; count],
            turns: vec![Rotation::IDENTITY; count],
            confirmed: None,
            predicted: world,
            synced: false,
            accumulator: 0.0,
            time_scale: 1.0,
            stall: 0,
            lead_cooldown: 0,
            current_input: untouched,
            inputs: vec![(u32::MAX, untouched); WINDOW],
            hashes: vec![(u32::MAX, 0); WINDOW],
            changes: VecDeque::new(),
            last_sent_input: untouched,
            ticks_since_send: 0,
            ack_due: false,
            hash_report: None,
            unusable_packets: 0,
            epoch: 0,
            loading: None,
            wants_state: false,
            outgoing: VecDeque::new(),
            stats: ClientStats::default(),
            server_info: None,
            wants_info: false,
            profile: Vec::new(),
            clock: platform_clock(),
        }
    }

    /// Replaces the clock the timings in [`stats`](Self::stats) are measured with; None stops
    /// measuring.
    pub fn set_clock(&mut self, clock: Option<Clock>) {
        self.clock = clock;
    }

    pub fn state(&self) -> ClientState {
        self.state
    }

    /// Our player slot, which is also our body's id. Meaningful once connected.
    pub fn slot(&self) -> usize {
        self.slot
    }

    /// The world as drawn: the prediction.
    pub fn world(&self) -> &S {
        &self.predicted
    }

    /// For tests of what happens when a client's world goes wrong.
    #[doc(hidden)]
    pub fn confirmed_world_mut(&mut self) -> Option<&mut S> {
        self.confirmed.as_mut()
    }

    /// The server's world as far as it is known here.
    pub fn confirmed_world(&self) -> Option<&S> {
        self.confirmed.as_ref()
    }

    pub fn stats(&self) -> ClientStats {
        let world = &self.predicted;
        ClientStats {
            time_scale: self.time_scale,
            awake_bodies: world.awake_count() as u32,
            players: world.active_mask().count_ones(),
            pending_inputs: self.changes.len() as u32,
            loading_have: self.loading.as_ref().map_or(0, |loading| loading.have as u32),
            loading_total: self.loading.as_ref().map_or(0, |loading| loading.chunks.len() as u32),
            ..self.stats
        }
    }

    /// Asks the server to keep telling us how it is doing, about 20 bytes a second, while a debug
    /// display is up. Off by default, and it survives reconnecting.
    pub fn set_wants_info(&mut self, wants: bool) {
        if wants && !self.wants_info {
            self.ack_due = true;
        }
        self.wants_info = wants;
        if !wants {
            self.server_info = None;
        }
    }

    /// What the server last said about itself; None until it has. For display only.
    pub fn server_info(&self) -> Option<protocol::ServerInfo> {
        self.server_info
    }

    /// What every player is told of this one, such as a name: at most
    /// [`MAX_PROFILE`](protocol::MAX_PROFILE) bytes, sent when connecting.
    pub fn set_profile(&mut self, profile: &[u8]) {
        self.profile = profile.to_vec();
    }

    /// Starts connecting. `nonce` should be random: it tells this session's replies from those
    /// meant for an earlier one on the same address.
    pub fn connect(&mut self, nonce: u32) {
        let wants_info = self.wants_info;
        let clock = self.clock;
        let profile = std::mem::take(&mut self.profile);
        *self = Self::new(self.blank.clone());
        self.profile = profile;
        self.wants_info = wants_info;
        self.clock = clock;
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
    pub fn set_input(&mut self, input: S::Input) {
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
                        Some(token) => protocol::encode_connect(&mut packet, self.nonce, token, &self.profile),
                        None => {
                            protocol::encode_hello(&mut packet, self.nonce, self.blank.fingerprint(), &self.profile)
                        }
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
                    // No world yet. Report what has arrived of it, and otherwise keep in touch so
                    // the server does not time us out.
                    self.hello_timer += dt;
                    if self.ack_due || self.hello_timer >= HELLO_INTERVAL {
                        self.hello_timer = 0.0;
                        self.send_update();
                    }
                    return 0;
                }
                self.accumulator = (self.accumulator + dt * self.time_scale).min(MAX_CATCH_UP);
                let mut ticks = 0;
                while self.accumulator >= TICK_DT {
                    self.accumulator -= TICK_DT;
                    if self.stall > 0 {
                        self.stall -= 1;
                        self.ticks_since_send += 1;
                    } else {
                        self.predict_tick();
                        ticks += 1;
                    }
                    self.send_if_due();
                }
                ticks
            }
            _ => 0,
        }
    }

    /// Simulates one new tick with the current input.
    fn predict_tick(&mut self) {
        let tick = self.predicted.tick();
        self.inputs[tick as usize % WINDOW] = (tick, self.current_input);
        if self.current_input != self.last_sent_input {
            self.last_sent_input = self.current_input;
            self.changes.push_back((tick, self.current_input));
            // The sooner the server has it, the less likely it applies it late.
            self.ack_due = true;
        }
        let started = now_ns(self.clock);
        self.step_recorded(self.current_input);
        average(&mut self.stats.predicted_step_us, elapsed_us(self.clock, started));
        for offset in &mut self.offsets {
            *offset *= OFFSET_DECAY;
        }
        for turn in &mut self.turns {
            *turn = Rotation::IDENTITY.slerp(*turn, OFFSET_DECAY);
        }
        self.forget_teleported_corrections();
        self.lead_cooldown = self.lead_cooldown.saturating_sub(1);
        self.ticks_since_send += 1;
        self.stats.tick = self.predicted.tick();
    }

    /// Steps the prediction with our input and remembers its hash for that tick.
    fn step_recorded(&mut self, input: S::Input) {
        for (id, pose) in self.previous.iter_mut().enumerate() {
            *pose = self.predicted.pose(id);
        }
        self.predicted.set_input(self.slot, input);
        self.predicted.step();
        let tick = self.predicted.tick();
        self.hashes[tick as usize % WINDOW] = (tick, self.predicted.sync_hash());
    }

    /// Talks to the server only when there is something to say: a new input, an input it has not
    /// confirmed, events of its own to confirm, or a long enough silence.
    fn send_if_due(&mut self) {
        let resend = !self.changes.is_empty() && self.ticks_since_send >= RESEND_TICKS;
        if self.ack_due || resend || self.ticks_since_send >= KEEPALIVE_TICKS {
            self.send_update();
        }
    }

    fn send_update(&mut self) {
        let update = Update {
            // The newest tick an input was simulated for.
            now: self.predicted.tick().saturating_sub(1),
            ack: self.confirmed.as_ref().map_or(NO_WORLD, |world| world.tick()),
            epoch: self.epoch,
            loading: self
                .loading
                .as_ref()
                .map(|loading| (loading.epoch, loading.have as u16)),
            hash: self.hash_report.take(),
            wants_state: std::mem::take(&mut self.wants_state),
            wants_info: self.wants_info,
            changes: self.changes.iter().copied().collect(),
        };
        let mut packet = Vec::new();
        protocol::encode_update(&mut packet, &update);
        self.outgoing.push_back(packet);
        self.ticks_since_send = 0;
        self.ack_due = false;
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
                let (Some(slot), Some(rate)) = (reader.u8(), reader.u8()) else {
                    return;
                };
                if slot as usize >= MAX_PLAYERS || rate as u32 != crate::TICK_HZ {
                    self.state = ClientState::DeniedVersion;
                    return;
                }
                self.slot = slot as usize;
                self.state = ClientState::Connected;
                self.silence = 0.0;
                // Ask for the world at once.
                self.hello_timer = HELLO_INTERVAL;
            }
            (protocol::DENIED, ClientState::Connecting) => {
                if reader.u32() == Some(self.nonce) {
                    self.state = match reader.u8() {
                        Some(protocol::DENIED_FULL) => ClientState::DeniedFull,
                        Some(protocol::DENIED_NOT_INVITED) => ClientState::DeniedNotInvited,
                        _ => ClientState::DeniedVersion,
                    };
                }
            }
            (protocol::INFO, ClientState::Connected) => {
                // The server goes on reporting for a moment after we stop asking; a report that
                // arrives then would be shown, stale, the next time somebody looks.
                if self.wants_info
                    && let Some(info) = protocol::decode_info(&mut reader)
                {
                    self.server_info = Some(info);
                }
            }
            (protocol::STATE, ClientState::Connected) => {
                if let Some(chunk) = protocol::decode_state_chunk(&mut reader) {
                    self.receive_chunk(chunk);
                }
            }
            (protocol::EVENTS, ClientState::Connected) => {
                if let Some(events) = protocol::decode_events(&mut reader) {
                    self.receive_events(events);
                }
            }
            _ => {}
        }
    }

    /// Collects a complete world state the server is sending us: the one we join with, or a
    /// replacement for one that went wrong. Until the last chunk is in, whatever we have carries on.
    fn receive_chunk(&mut self, chunk: StateChunk) {
        self.silence = 0.0;
        let current = self.loading.as_ref().map_or(self.epoch, |loading| loading.epoch);
        if chunk.epoch != current || self.loading.is_none() {
            // Only a transfer started after the one we know of is news; a straggler from an
            // earlier one, or from the one we have already loaded, is not.
            if (chunk.epoch.wrapping_sub(current) as i8) <= 0 {
                return;
            }
            self.loading = Some(Loading {
                epoch: chunk.epoch,
                chunks: vec![None; chunk.total as usize],
                have: 0,
            });
        }
        let loading = self.loading.as_mut().expect("just made sure");
        let Some(slot) = loading.chunks.get_mut(chunk.index as usize) else {
            return;
        };
        if slot.is_none() {
            *slot = Some(chunk.data.to_vec());
        }
        while loading.chunks.get(loading.have).is_some_and(|chunk| chunk.is_some()) {
            loading.have += 1;
        }
        // Tell the server how far we are, so it sends the rest and nothing twice.
        self.ack_due = true;
        if loading.have < loading.chunks.len() {
            return;
        }

        let loading = self.loading.take().expect("still there");
        let bytes: Vec<u8> = loading.chunks.into_iter().flatten().flatten().collect();
        match self.blank.load(&bytes) {
            Some(world) => {
                self.stats.confirmed_tick = world.tick();
                self.stats.snapshots += 1;
                self.confirmed = Some(world);
                self.epoch = loading.epoch;
                self.hash_report = None;
                self.unusable_packets = 0;
                self.resynchronise();
            }
            // Not a world. The server cannot know; ask it to start over.
            None => self.wants_state = true,
        }
    }

    fn receive_events(&mut self, message: protocol::Events<S::Input>) {
        self.silence = 0.0;
        self.stats.packets += 1;
        while self.changes.front().is_some_and(|(tick, _)| *tick <= message.input_ack) {
            self.changes.pop_front();
        }

        let mut events = message.events.into_iter().peekable();
        // A keyframe at the start of a packet we are not past yet replaces whatever we have: this
        // is how we get our first world, and how the server puts us back on its own.
        let behind = self.confirmed.as_ref().is_none_or(|world| world.tick() <= message.from);
        if behind
            && let Some((_, Event::Keyframe(state))) =
                events.next_if(|(tick, event)| *tick == message.from && matches!(event, Event::Keyframe(_)))
        {
            self.confirmed = self.blank.load_keyframe(message.from, &state);
            self.stats.snapshots += 1;
        }
        let clock = self.clock;
        let Some(world) = self.confirmed.as_mut() else {
            return; // Still waiting for the world.
        };
        if message.to <= world.tick() {
            return; // Old news: a duplicate, or a packet overtaken by a later one.
        }
        if message.from > world.tick() {
            // It starts after where we are, so we cannot tell what happened in between. The
            // server repeats from what we acknowledge, so this should sort itself out.
            self.unusable_packets += 1;
            if self.unusable_packets >= GAPS_BEFORE_ASKING {
                self.unusable_packets = 0;
                self.wants_state = true;
                self.ack_due = true;
            }
            return;
        }
        self.unusable_packets = 0;

        // Events from before where we are have been applied already.
        let start = world.tick();
        while events.next_if(|(tick, _)| *tick < start).is_some() {}

        // Follow the server: its events at its ticks, nothing else.
        let mut had_events = false;
        while world.tick() < message.to {
            let tick = world.tick();
            while let Some((_, event)) = events.next_if(|(event_tick, _)| *event_tick == tick) {
                had_events = true;
                match event {
                    Event::Input(slot, input) => world.set_input(slot as usize, input),
                    Event::Leave(slot) => world.set_player_active(slot as usize, false),
                    Event::Join(slot, profile) => {
                        world.set_player_active(slot as usize, true);
                        world.set_player_profile(slot as usize, &profile);
                    }
                    Event::Keyframe(state) => {
                        if let Some(loaded) = self.blank.load_keyframe(tick, &state) {
                            *world = loaded;
                        }
                        self.stats.snapshots += 1;
                    }
                }
            }
            let started = now_ns(clock);
            world.step();
            average(&mut self.stats.confirmed_step_us, elapsed_us(clock, started));
            if world.tick().is_multiple_of(HASH_INTERVAL) {
                self.hash_report = Some((world.tick(), world.sync_hash()));
            }
        }
        // Let the server stop repeating what we now have.
        self.ack_due |= had_events;
        self.stats.confirmed_tick = world.tick();
        self.reconcile(message.lead);
    }

    /// Brings the prediction in line with a confirmed world that has just moved forward.
    fn reconcile(&mut self, lead: i8) {
        let Some(confirmed) = self.confirmed.as_ref() else {
            return;
        };
        let base = confirmed.tick();
        let now = self.predicted.tick();
        if !self.synced || base > now || now - base >= WINDOW as u32 {
            self.resynchronise();
            return;
        }

        if lead != LEAD_UNKNOWN {
            self.stats.lead = lead as i32;
            self.stats.round_trip_ms = ((now - base) as i32 - lead as i32).max(0) as f32 * TICK_DT * 1000.0;
        }
        let (tick, hash) = self.hashes[base as usize % WINDOW];
        if tick != base || hash != confirmed.sync_hash() {
            // The prediction was wrong at this tick. Start again from the truth and replay our
            // inputs since.
            let before: Vec<(Vector, Rotation)> = (0..self.offsets.len()).map(|id| self.drawn(id)).collect();
            let started = now_ns(self.clock);
            self.predicted = confirmed.clone();
            for tick in base..now {
                let (label, stored) = self.inputs[tick as usize % WINDOW];
                self.step_recorded(if label == tick { stored } else { self.current_input });
            }
            let took = elapsed_us(self.clock, started);
            self.stats.corrections += 1;
            self.stats.replayed_ticks += now - base;
            self.stats.last_replay_ticks = now - base;
            self.stats.last_replay_us = took;
            self.stats.worst_replay_us = self.stats.worst_replay_us.max(took);
            // Keep drawing each body where it was and let the difference fade, instead of popping.
            for (id, (position, rotation)) in before.into_iter().enumerate() {
                let (now_at, now_facing) = self.predicted.pose(id);
                let jump = position - now_at;
                let blend = jump.length() <= S::MAX_BLENDED_CORRECTION;
                self.offsets[id] = if blend { jump } else { Vector::ZERO };
                self.turns[id] = if blend {
                    (rotation * now_facing.inverse()).normalize()
                } else {
                    Rotation::IDENTITY
                };
            }
            self.forget_teleported_corrections();
        }
        if lead != LEAD_UNKNOWN {
            self.steer_clock(lead as i32);
        }
    }

    /// Starts the prediction from the confirmed world: on the first keyframe, and whenever the
    /// two are too far apart in time to replay.
    fn resynchronise(&mut self) {
        let Some(confirmed) = self.confirmed.as_ref() else {
            return;
        };
        self.predicted = confirmed.clone();
        self.synced = true;
        self.stall = 0;
        self.accumulator = 0.0;
        self.time_scale = 1.0;
        self.changes.clear();
        // The server holds our input as the confirmed world has it; anything else is a change.
        self.last_sent_input = confirmed.input(self.slot);
        self.hashes.iter_mut().for_each(|entry| *entry = (u32::MAX, 0));
        // Start a little ahead. The server's lead reports pull us the rest of the way, which
        // depends on the round trip we do not know yet.
        self.advance(TARGET_LEAD as u32 + 2);
        for (id, pose) in self.previous.iter_mut().enumerate() {
            *pose = self.predicted.pose(id);
        }
        self.offsets.fill(Vector::ZERO);
        self.turns.fill(Rotation::IDENTITY);
        self.ack_due = true;
    }

    /// Simulates `ticks` extra ticks right now, to get further ahead of the server.
    fn advance(&mut self, ticks: u32) {
        for _ in 0..ticks {
            self.predict_tick();
        }
        self.lead_cooldown = 30;
        self.ack_due = true;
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

    /// A body the last step placed rather than moved is drawn where it is now: a correction
    /// blended into it would show it sliding from where it was, and would come back on the next
    /// tick if it were only skipped while drawing.
    fn forget_teleported_corrections(&mut self) {
        for id in 0..self.offsets.len() {
            if self.predicted.teleported(id) {
                self.offsets[id] = Vector::ZERO;
                self.turns[id] = Rotation::IDENTITY;
            }
        }
    }

    /// A body's latest predicted pose with the correction being blended out.
    fn drawn(&self, id: usize) -> (Vector, Rotation) {
        let (position, rotation) = self.predicted.pose(id);
        (position + self.offsets[id], self.turns[id] * rotation)
    }

    /// How far this frame is from the last tick but one (0) to the last (1). For drawing what a
    /// game has besides bodies in step with [`view_pose`](Self::view_pose).
    pub fn view_fraction(&self) -> f32 {
        (self.accumulator / TICK_DT).clamp(0.0, 1.0)
    }

    /// Where to draw a body this frame.
    pub fn view_pose(&self, id: usize) -> ViewPose {
        let alpha = self.view_fraction();
        let (from_position, from_rotation) = self.previous[id];
        let (to_position, to_rotation) = self.predicted.pose(id);
        if self.predicted.teleported(id) {
            // Placed by the last step: no sliding from where it was before.
            return ViewPose {
                position: to_position,
                rotation: to_rotation,
            };
        }
        ViewPose {
            position: from_position.lerp(to_position, alpha) + self.offsets[id],
            rotation: self.turns[id] * from_rotation.slerp(to_rotation, alpha),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::testing::Flagged;
    use crate::world::Input;

    /// A client whose prediction runs from a world nobody has touched, flagging a teleport on
    /// every body whose id plus the tick is a multiple of five.
    fn client() -> ClientCore<Flagged> {
        let mut client = ClientCore::new(Flagged::from_data(&[5]).unwrap());
        client.state = ClientState::Connected;
        client
    }

    fn some_turn() -> Rotation {
        Rotation::from_rotation_y(0.3)
    }

    #[test]
    fn the_first_input_is_the_untouched_worlds_not_the_types_default() {
        let held = Input {
            move_x: 20,
            move_z: -3,
            buttons: 0,
        };
        let mut world = Flagged::from_data(&[]).unwrap();
        for slot in 0..MAX_PLAYERS {
            world.set_input(slot, held);
        }
        let mut client = ClientCore::new(world);
        client.state = ClientState::Connected;
        assert_eq!((client.current_input, client.last_sent_input), (held, held));
        client.predict_tick();
        assert!(client.changes.is_empty(), "the server's world holds this input already");
        client.set_input(Input::default());
        client.predict_tick();
        assert_eq!(
            client.changes.iter().copied().collect::<Vec<_>>(),
            [(1, Input::default())]
        );
    }

    #[test]
    fn a_teleported_body_is_drawn_where_it_is_with_nothing_blended_into_it() {
        let mut client = client();
        client.offsets.fill(Vector::new(0.5, 0.0, 0.0));
        client.turns.fill(some_turn());
        for pose in &mut client.previous {
            pose.0 += Vector::new(0.0, 1.0, 0.0);
        }
        client.accumulator = TICK_DT * 0.5;
        // Tick 0: body 5 is flagged, body 4 is not.
        assert!(client.predicted.teleported(5) && !client.predicted.teleported(4));
        let placed = client.view_pose(5);
        let (position, rotation) = client.predicted.pose(5);
        assert_eq!((placed.position, placed.rotation), (position, rotation));
        let moved = client.view_pose(4);
        assert_ne!(moved.position, client.predicted.pose(4).0);
    }

    #[test]
    fn a_tick_forgets_the_corrections_of_the_bodies_it_placed() {
        let mut client = client();
        client.offsets.fill(Vector::new(1.0, 0.0, 0.0));
        client.turns.fill(some_turn());
        client.predict_tick();
        // Tick 1 now: body 4 was placed, body 3 was not.
        assert_eq!(client.predicted.tick(), 1);
        assert_eq!((client.offsets[4], client.turns[4]), (Vector::ZERO, Rotation::IDENTITY));
        assert_eq!(client.offsets[3], Vector::new(OFFSET_DECAY, 0.0, 0.0));
        assert_ne!(client.turns[3], Rotation::IDENTITY);
    }

    #[test]
    fn a_rebuilt_prediction_blends_nothing_into_the_bodies_placed_at_its_end() {
        let mut client = client();
        client.confirmed = Some(Flagged::from_data(&[5]).unwrap());
        client.resynchronise();
        assert_eq!(client.predicted.tick(), TARGET_LEAD as u32 + 2);
        // The server says something the prediction did not have: a player came in at tick 0.
        let world = client.confirmed.as_mut().unwrap();
        world.set_player_active(3, true);
        world.set_input(
            3,
            Input {
                move_x: 127,
                move_z: 0,
                buttons: 0,
            },
        );
        world.step();
        client.offsets.fill(Vector::new(0.5, 0.0, 0.0));
        client.reconcile(LEAD_UNKNOWN);
        assert_eq!(client.stats.corrections, 1);
        // The prediction is at tick 4 again: bodies 1, 6, 11, 16 were placed by that step.
        for id in 0..client.offsets.len() {
            let placed = client.predicted.teleported(id);
            assert_eq!(placed, (4 + id).is_multiple_of(5));
            if placed {
                assert_eq!(
                    (client.offsets[id], client.turns[id]),
                    (Vector::ZERO, Rotation::IDENTITY)
                );
            }
        }
        // Untouched props keep the correction being blended out.
        assert_eq!(client.offsets[17], Vector::new(0.5, 0.0, 0.0));
    }
}
