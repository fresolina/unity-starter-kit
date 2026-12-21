//! A room server, without any I/O: many small games in one process. Players make a room, others
//! join it by its six-digit number (or find it in the public list), they get ready, and the room's
//! race runs on a [`ServerCore`] of its own. Afterwards everyone is back in the room.
//!
//! The kit owns the rooms, their numbers, members, Ready, the countdown and the handoff to the
//! race; what the room's bytes mean (settings, votes, which map) is the game's, through
//! [`RoomGame`].
//!
//! The lobby and the race share one address per client: a race packet (0x01 to 0x04) is passed
//! to the race of the room its sender is in, and only if the sender is one of its racers.
//!
//! Anti-amplification: nothing sent to an address that is not a member of a room is larger than
//! the datagram it answers. Lists and the catalogue are asked for with requests padded to the
//! size of their largest answer; room states, which are larger than the keep-alive that
//! acknowledges them, go only to members, who got in through a token-verified request.
//!
//! Sessions: the first verified numbered request from an address makes a session, with or without
//! a room. A session has a nonce, changed only by a create, a join or a leave (a leave under the
//! nonce of a join that has not arrived yet ends the old membership); other requests with another
//! nonce, and every request with one of the session's last four nonces, are dropped, so a late
//! copy from an earlier membership can never act on the current one.
//! Numbered requests are handled once: a copy of one already handled gets the answer it got.

use crate::protocol::{self, ListEntry, MAX_MEMBER_BYTES, MAX_PROFILE, MAX_SETTINGS, Reader, RoomHeader, RoomOp};
use crate::server::{RosterEntry, ServerCore};
use crate::simulation::Simulation;
use crate::{MAX_PLAYERS, TICK_HZ};
use std::collections::hash_map::RandomState;
use std::collections::{BTreeMap, HashMap, VecDeque};
use std::hash::{BuildHasher, DefaultHasher, Hash, Hasher};

/// A session nobody has heard from for this long (no verified lobby request) is gone, and its
/// member leaves its room.
pub const SESSION_TIMEOUT: u64 = 15 * TICK_HZ as u64;
/// A member is sent the room state at most this often.
pub const STATE_MIN_INTERVAL: u64 = 6;
/// A room state a member has not acknowledged is sent again this often.
pub const STATE_RESEND: u64 = 15;
/// A member hears from the server at least this often.
pub const STATE_KEEPALIVE: u64 = TICK_HZ as u64;
/// A start that waits for a free race is tried again this often.
pub const RACE_RETRY: u64 = TICK_HZ as u64;
/// A race nobody has connected to after this long is given up.
pub const RACE_JOIN_TIMEOUT: u64 = 20 * TICK_HZ as u64;
/// A closed room's number is not given out again for this long (as far as the cap allows).
pub const NUMBER_QUARANTINE: u64 = 600 * TICK_HZ as u64;
/// A room with one member, no race and no request for this long is closed.
pub const IDLE_ROOM: u64 = 900 * TICK_HZ as u64;
/// A kicked member may not come back to that room for this long.
pub const BAN_TICKS: u64 = 300 * TICK_HZ as u64;
/// Wrong room numbers are counted over this long.
pub const MISS_WINDOW: u64 = 60 * TICK_HZ as u64;
/// Wrong numbers from one address in a window before it may only join public rooms.
pub const MISS_LIMIT: u8 = 5;
/// Wrong numbers from everyone in a window before an address with any is limited.
pub const MISS_BUDGET: u32 = 300;

const MISS_KEYS: usize = 4096;
const QUARANTINE_CAP: usize = 4096;
const BANS_PER_ROOM: usize = 16;
const RETIRED_NONCES: usize = 4;
const NUMBER_TRIES: usize = 64;
/// A countdown resumed after a join never starts from less than this.
const RESUME_MIN: u32 = 2 * TICK_HZ;
/// Requests a session may have handled: one every this many ticks, in bursts of this many.
const OP_INTERVAL: u64 = 6;
const OP_BURST: u64 = 10;
/// Rooms an address may make: one every this many ticks, in bursts of this many.
const CREATE_INTERVAL: u64 = 10 * TICK_HZ as u64;
const CREATE_BURST: u64 = 4;

/// Which addresses count as one for the rate limits. `None` is exempt.
pub trait RateKey {
    fn rate_key(&self) -> Option<u64>;
}

/// For tests: every number is an address of its own.
impl RateKey for usize {
    fn rate_key(&self) -> Option<u64> {
        Some(*self as u64)
    }
}

/// What a room's game says about starting.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Start {
    Not,
    /// After a countdown of this many ticks. A countdown already running keeps its end.
    After(u32),
    Now,
}

/// One member, for the game's decisions.
#[derive(Clone, Copy, Debug)]
pub struct MemberView<'a> {
    pub index: u8,
    pub profile: &'a [u8],
    pub bytes: &'a [u8],
    pub ready: bool,
    pub owner: bool,
}

/// A room, for the game's decisions.
#[derive(Clone, Copy, Debug)]
pub struct LobbyView<'a> {
    pub number: u32,
    pub public: bool,
    pub max_members: u8,
    pub owner: u8,
    pub settings: &'a [u8],
    /// In index order.
    pub members: &'a [MemberView<'a>],
}

/// What a game decides about its rooms. The kit owns rooms, numbers, members, Ready, the
/// countdown and the race handoff; the meaning of the bytes is the game's.
pub trait RoomGame {
    type World: Simulation;
    /// Checks a creator's or owner's settings: the settings to keep, or None to refuse them.
    fn settings(&mut self, requested: &[u8], max_members: u8) -> Option<Vec<u8>>;
    /// Checks a member's profile (at most [`MAX_PROFILE`] bytes): the profile to keep, or None.
    fn profile(&mut self, requested: &[u8]) -> Option<Vec<u8>>;
    /// Checks a member's bytes (at most [`MAX_MEMBER_BYTES`]): the bytes to keep, or None.
    fn member_bytes(&mut self, settings: &[u8], requested: &[u8]) -> Option<Vec<u8>>;
    /// The start rule, asked every tick while the room is in its lobby or counting down.
    fn start(&mut self, lobby: &LobbyView) -> Start;
    /// The race for the members present: the world, what the race is (at most
    /// [`MAX_RACE_BYTES`](protocol::MAX_RACE_BYTES)) and the members who race it, as a mask of
    /// member indices (not empty, members only; each races in the slot of its index). `dice` is
    /// a secret random number for the game's choices. Err: the race cannot start (the message is
    /// logged and the room stays in its lobby, nobody ready).
    fn create_world(&mut self, lobby: &LobbyView, dice: u64) -> Result<(Self::World, Vec<u8>, u16), String>;
    /// How the race is going (at most [`MAX_STATUS`](protocol::MAX_STATUS) bytes), and whether it
    /// is over.
    fn race_status(&self, world: &Self::World) -> (Vec<u8>, bool);
    /// One line of the public list (at most [`MAX_LISTING`](protocol::MAX_LISTING) bytes).
    fn listing(&self, lobby: &LobbyView) -> Vec<u8>;
    /// What clients fetch once (at most [`MAX_CATALOG`](protocol::MAX_CATALOG) bytes), such as
    /// the maps the server has.
    fn catalog(&self) -> &[u8];
}

#[derive(Clone, Copy, Debug)]
pub struct RoomLimits {
    /// Rooms at once.
    pub max_rooms: usize,
    /// Races at once: a start beyond this waits for one to end.
    pub max_races: usize,
    /// Live rooms made from one address.
    pub rooms_per_key: usize,
    pub sessions_per_key: usize,
    pub max_sessions: usize,
    /// Given to each race's [`ServerCore::set_keyframe_interval`].
    pub keyframe_interval: u32,
}

impl Default for RoomLimits {
    fn default() -> Self {
        Self {
            max_rooms: 256,
            max_races: 32,
            rooms_per_key: 4,
            sessions_per_key: 64,
            max_sessions: 4096,
            keyframe_interval: 0,
        }
    }
}

/// Counters for whoever runs the server.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct RoomStats {
    pub rooms: usize,
    pub members: usize,
    pub sessions: usize,
    pub races: usize,
    /// Clients' worlds found to differ from their race's, in all races so far.
    pub desyncs: u32,
    pub tick_us: u32,
}

/// A rate as a "generic cell rate algorithm": the time the bucket is next empty.
#[derive(Clone, Copy, Debug, Default)]
struct Bucket {
    tat: u64,
}

impl Bucket {
    /// Takes one, or says how many ticks until one is there.
    fn take(&mut self, now: u64, interval: u64, burst: u64) -> Result<(), u64> {
        let tat = self.tat.max(now);
        let limit = now + (burst - 1) * interval;
        if tat > limit {
            return Err(tat - limit);
        }
        self.tat = tat + interval;
        Ok(())
    }

    fn is_full(&self, now: u64) -> bool {
        self.tat <= now
    }
}

/// What a numbered request was answered with, to answer a copy of it the same.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Reply {
    State,
    Denied(u8, u8),
    Left,
}

struct Session {
    nonce: u32,
    /// The newest request handled.
    applied: u16,
    reply: Reply,
    last_heard: u64,
    /// Room number and member index.
    room: Option<(u32, u8)>,
    ops: Bucket,
    /// Nonces this session had before: anything still arriving with one is dropped.
    retired: VecDeque<(u32, u64)>,
    key: Option<u64>,
    /// When a copy of a handled request was last answered with the room state.
    repeated_at: Option<u64>,
}

struct Member<P> {
    peer: P,
    profile: Vec<u8>,
    bytes: Vec<u8>,
    ready: bool,
    joined_at: u64,
    /// The newest revision the member says it has.
    acked: Option<u16>,
    /// The revision last sent to it.
    sent: Option<u16>,
    last_sent: u64,
    next_send_at: u64,
    /// Its request was handled: it is owed a state, changed or not.
    owed: bool,
}

impl<P> Member<P> {
    fn new(peer: P, profile: Vec<u8>, bytes: Vec<u8>, now: u64) -> Self {
        Self {
            peer,
            profile,
            bytes,
            ready: false,
            joined_at: now,
            acked: None,
            sent: None,
            last_sent: 0,
            next_send_at: 0,
            owed: true,
        }
    }
}

enum Phase<P, W: Simulation> {
    Lobby,
    /// Starts at `ends_at`; past it, the start waits for a free race and is tried at `retry_at`.
    Countdown {
        ends_at: u64,
        retry_at: u64,
    },
    Racing {
        core: Box<ServerCore<P, W>>,
        started: u64,
    },
}

struct Room<P, W: Simulation> {
    public: bool,
    max: u8,
    settings: Vec<u8>,
    members: [Option<Member<P>>; MAX_PLAYERS],
    owner: u8,
    /// Rate keys kicked from the room, and until when.
    bans: VecDeque<(u64, u64)>,
    /// Who made it, for the rooms-per-address limit.
    creator: Option<u64>,
    revision: u16,
    phase: Phase<P, W>,
    race_no: u8,
    race: Vec<u8>,
    status: Vec<u8>,
    /// Member indices in the race.
    racers: u16,
    /// What a countdown cancelled by a join had left, to resume from.
    held: Option<u32>,
    /// Since the last tick: somebody joined; somebody's Ready went off.
    joined: bool,
    unreadied: bool,
    /// The last request handled in the room, or the end of its last race.
    active_at: u64,
}

impl<P, W: Simulation> Room<P, W> {
    fn new(public: bool, max: u8, settings: Vec<u8>, creator: Option<u64>, now: u64) -> Self {
        Self {
            public,
            max,
            settings,
            members: std::array::from_fn(|_| None),
            owner: 0,
            bans: VecDeque::new(),
            creator,
            revision: 0,
            phase: Phase::Lobby,
            race_no: 0,
            race: Vec::new(),
            status: Vec::new(),
            racers: 0,
            held: None,
            joined: false,
            unreadied: false,
            active_at: now,
        }
    }

    fn count(&self) -> usize {
        self.members.iter().flatten().count()
    }

    fn mask(&self) -> u16 {
        (0..MAX_PLAYERS)
            .filter(|index| self.members[*index].is_some())
            .fold(0, |mask, index| mask | 1 << index)
    }

    fn bump(&mut self) {
        self.revision = self.revision.wrapping_add(1);
    }

    fn is_racing(&self) -> bool {
        matches!(self.phase, Phase::Racing { .. })
    }

    fn phase_code(&self) -> u8 {
        match self.phase {
            Phase::Lobby => protocol::PHASE_LOBBY,
            Phase::Countdown { .. } => protocol::PHASE_COUNTDOWN,
            Phase::Racing { .. } => protocol::PHASE_RACING,
        }
    }

    fn countdown_ticks(&self, now: u64) -> u16 {
        match self.phase {
            Phase::Countdown { ends_at, .. } => ends_at.saturating_sub(now).min(u16::MAX as u64) as u16,
            _ => 0,
        }
    }

    /// The member who has been in the room longest.
    fn earliest(&self) -> u8 {
        (0..MAX_PLAYERS)
            .filter_map(|index| self.members[index].as_ref().map(|member| (member.joined_at, index)))
            .min()
            .map_or(0, |(_, index)| index as u8)
    }

    fn clear_ready(&mut self) {
        for member in self.members.iter_mut().flatten() {
            member.ready = false;
        }
    }

    fn views(&self) -> Vec<MemberView<'_>> {
        self.members
            .iter()
            .enumerate()
            .filter_map(|(index, member)| {
                member.as_ref().map(|member| MemberView {
                    index: index as u8,
                    profile: &member.profile,
                    bytes: &member.bytes,
                    ready: member.ready,
                    owner: self.owner as usize == index,
                })
            })
            .collect()
    }

    fn view<'a>(&'a self, number: u32, members: &'a [MemberView<'a>]) -> LobbyView<'a> {
        LobbyView {
            number,
            public: self.public,
            max_members: self.max,
            owner: self.owner,
            settings: &self.settings,
            members,
        }
    }

    /// The room as member `you` is told it.
    fn encode_state(&self, out: &mut Vec<u8>, number: u32, you: u8, nonce: u32, applied: u16, now: u64) {
        let head = protocol::RoomStateHead {
            nonce,
            number,
            revision: self.revision,
            applied,
            phase: self.phase_code(),
            countdown_ticks: self.countdown_ticks(now),
            race_no: self.race_no,
            you,
            owner: self.owner,
            max: self.max,
            public: self.public,
            settings: &self.settings,
            race: &self.race,
            status: &self.status,
        };
        let racing = self.is_racing();
        let members = self.members.iter().enumerate().filter_map(|(index, member)| {
            member.as_ref().map(|member| {
                let mut flags = 0;
                if member.ready {
                    flags |= protocol::MEMBER_READY;
                }
                if racing && self.racers & (1 << index) != 0 {
                    flags |= protocol::MEMBER_IN_RACE;
                }
                if self.owner as usize == index {
                    flags |= protocol::MEMBER_OWNER;
                }
                (index as u8, flags, &member.profile[..], &member.bytes[..])
            })
        });
        protocol::encode_room_state(out, &head, members);
    }
}

struct Miss {
    count: u8,
    since: u64,
}

/// A pseudorandom function keyed with a secret.
enum Prf {
    Random(RandomState),
    /// For tests: the same numbers every run of one build.
    Seeded(u64),
}

impl Prf {
    fn draw(&self, label: &str, counter: u64) -> u64 {
        match self {
            Prf::Random(key) => key.hash_one((label, counter)),
            Prf::Seeded(seed) => {
                let mut hasher = DefaultHasher::new();
                (seed, label, counter).hash(&mut hasher);
                hasher.finish()
            }
        }
    }
}

/// Seconds to tell a client to wait, from ticks.
fn seconds(ticks: u64) -> u8 {
    ticks.div_ceil(TICK_HZ as u64).clamp(1, u8::MAX as u64) as u8
}

/// Sends an answer only if it is no larger than what it answers.
fn answer<P>(send: &mut impl FnMut(&P, &[u8]), peer: &P, asked: usize, bytes: &[u8]) {
    if bytes.len() <= asked {
        send(peer, bytes);
    }
}

fn capped(mut bytes: Vec<u8>, most: usize) -> Vec<u8> {
    bytes.truncate(most);
    bytes
}

pub struct RoomServer<P, G: RoomGame> {
    game: G,
    limits: RoomLimits,
    sessions: HashMap<P, Session>,
    sessions_by_key: HashMap<u64, usize>,
    /// By number, so that every walk over them (and the public list) is in number order.
    rooms: BTreeMap<u32, Room<P, G::World>>,
    /// Keys the tokens of unproven addresses; never sent.
    token_key: RandomState,
    /// Draw room numbers and the races' dice, each under its own label (with `token_key` as the
    /// key outside tests), so nothing a client sees of one tells it anything of the other.
    numbers: Prf,
    dice: Prf,
    numbers_drawn: u64,
    dice_drawn: u64,
    /// Numbers of closed rooms, and when they closed; the same numbers oldest first.
    quarantine: HashMap<u32, u64>,
    quarantine_order: VecDeque<u32>,
    misses: HashMap<u64, Miss>,
    /// Wrong numbers from everyone in the window that started at `misses_since`.
    misses_total: u32,
    misses_since: u64,
    creates: HashMap<u64, Bucket>,
    description: Vec<u8>,
    clock: u64,
    races: usize,
    /// Desyncs of races that have ended.
    old_desyncs: u32,
    tick_cost: u32,
    messages: Vec<String>,
    scratch: Vec<u8>,
}

impl<P: Copy + Eq + Hash + RateKey, G: RoomGame> RoomServer<P, G> {
    pub fn new(game: G, limits: RoomLimits) -> Self {
        // One secret key for everything, and every use of it hashes its own label first. Separate
        // `RandomState::new()`s would not be independent keys: std derives each from the one
        // before by adding 1 to half of it. Under one key, SipHash being a PRF is all it takes for
        // the tokens, the room numbers and the dice to tell nothing of each other.
        let key = RandomState::new();
        Self::with_keys(game, limits, key.clone(), Prf::Random(key.clone()), Prf::Random(key))
    }

    /// For tests: room numbers and dice drawn from `seed`, the same every run.
    pub fn with_seed(game: G, limits: RoomLimits, seed: u64) -> Self {
        Self::with_keys(game, limits, RandomState::new(), Prf::Seeded(seed), Prf::Seeded(seed))
    }

    fn with_keys(game: G, limits: RoomLimits, token_key: RandomState, numbers: Prf, dice: Prf) -> Self {
        Self {
            game,
            limits,
            sessions: HashMap::new(),
            sessions_by_key: HashMap::new(),
            rooms: BTreeMap::new(),
            token_key,
            numbers,
            dice,
            numbers_drawn: 0,
            dice_drawn: 0,
            quarantine: HashMap::new(),
            quarantine_order: VecDeque::new(),
            misses: HashMap::new(),
            misses_total: 0,
            misses_since: 0,
            creates: HashMap::new(),
            description: Vec::new(),
            clock: 0,
            races: 0,
            old_desyncs: 0,
            tick_cost: 0,
            messages: Vec::new(),
            scratch: Vec::with_capacity(crate::MAX_DATAGRAM),
        }
    }

    /// What the server says of itself to anyone who asks: at most
    /// [`MAX_DESCRIPTION`](protocol::MAX_DESCRIPTION) bytes.
    pub fn set_description(&mut self, text: &[u8]) {
        self.description = capped(text.to_vec(), protocol::MAX_DESCRIPTION);
    }

    pub fn game(&self) -> &G {
        &self.game
    }

    pub fn game_mut(&mut self) -> &mut G {
        &mut self.game
    }

    /// Tells the server how long its ticks take, for its stats.
    pub fn set_tick_cost(&mut self, microseconds: u32) {
        self.tick_cost = microseconds;
        for room in self.rooms.values_mut() {
            if let Phase::Racing { core, .. } = &mut room.phase {
                core.set_tick_cost(microseconds);
            }
        }
    }

    pub fn stats(&self) -> RoomStats {
        let live: u32 = self
            .rooms
            .values()
            .filter_map(|room| match &room.phase {
                Phase::Racing { core, .. } => Some(core.stats().desyncs),
                _ => None,
            })
            .sum();
        RoomStats {
            rooms: self.rooms.len(),
            members: self.rooms.values().map(Room::count).sum(),
            sessions: self.sessions.len(),
            races: self.races,
            desyncs: self.old_desyncs + live,
            tick_us: self.tick_cost,
        }
    }

    /// Whether anything is waiting on time: a session, a room, a rate limit or a quarantined
    /// number. While not, [`tick`](Self::tick) need not be called.
    pub fn is_active(&self) -> bool {
        !self.sessions.is_empty()
            || !self.rooms.is_empty()
            || !self.misses.is_empty()
            || !self.quarantine.is_empty()
            || !self.creates.is_empty()
    }

    /// What happened that whoever runs the server should know (a race the game could not
    /// start). Taken, so each message is had once.
    pub fn take_messages(&mut self) -> Vec<String> {
        std::mem::take(&mut self.messages)
    }

    /// The numbers of the rooms there are, in order.
    pub fn room_numbers(&self) -> Vec<u32> {
        self.rooms.keys().copied().collect()
    }

    /// The race a room is running.
    pub fn race(&self, number: u32) -> Option<&ServerCore<P, G::World>> {
        match &self.rooms.get(&number)?.phase {
            Phase::Racing { core, .. } => Some(core),
            _ => None,
        }
    }

    /// Wrong numbers counted against a rate key in its current window.
    pub fn misses_of(&self, key: u64) -> u8 {
        self.misses
            .get(&key)
            .filter(|miss| self.clock - miss.since < MISS_WINDOW)
            .map_or(0, |miss| miss.count)
    }

    /// Numbers of closed rooms not yet given out again.
    pub fn quarantined(&self) -> usize {
        self.quarantine.len()
    }

    fn token(&self, peer: &P) -> u32 {
        self.token_key.hash_one(("room", peer)) as u32
    }

    /// The key a kick bars: the rate key, or for an exempt address the address itself.
    fn ban_key(&self, peer: &P) -> u64 {
        peer.rate_key()
            .unwrap_or_else(|| self.token_key.hash_one(("ban", peer)))
    }

    /// Handles one datagram. `verified` says the transport already proved the sender owns its
    /// address (WebTransport); a UDP sender has to echo a token first.
    pub fn handle_packet(&mut self, peer: P, verified: bool, data: &[u8], send: &mut impl FnMut(&P, &[u8])) {
        match data.first().copied() {
            Some(protocol::QUERY) => self.answer_query(peer, data, send),
            Some(protocol::ROOM_REQUEST) => self.handle_room_request(peer, verified, data, send),
            Some(protocol::HELLO | protocol::CONNECT | protocol::UPDATE | protocol::DISCONNECT) => {
                self.route_race(peer, verified, data, send)
            }
            _ => {}
        }
    }

    fn answer_query(&mut self, peer: P, data: &[u8], send: &mut impl FnMut(&P, &[u8])) {
        let mut reader = Reader::new(&data[1..]);
        let (Some(protocol::MAGIC), Some(nonce)) = (reader.u32(), reader.u32()) else {
            return;
        };
        if data.len() < protocol::QUERY_SIZE {
            return;
        }
        let members: usize = self.rooms.values().map(Room::count).sum();
        let server = protocol::Announcement {
            nonce,
            version: protocol::VERSION,
            id: self.token_key.hash_one("server") as u32,
            // A room server reports members in all rooms, and rooms in use.
            players: members.min(u8::MAX as usize) as u8,
            max_players: self.rooms.len().min(u8::MAX as usize) as u8,
            description: self.description.clone(),
        };
        protocol::encode_announcement(&mut self.scratch, &server);
        answer(send, &peer, data.len(), &self.scratch);
    }

    /// A race packet goes to the race of its sender's room if the sender races in it.
    fn route_race(&mut self, peer: P, verified: bool, data: &[u8], send: &mut impl FnMut(&P, &[u8])) {
        if let Some((number, index)) = self.sessions.get(&peer).and_then(|session| session.room)
            && let Some(room) = self.rooms.get_mut(&number)
            && room.racers & (1 << index) != 0
            && let Phase::Racing { core, .. } = &mut room.phase
        {
            core.handle_packet(peer, verified, data, send);
            return;
        }
        if data[0] != protocol::HELLO || data.len() < 15 {
            return;
        }
        let mut reader = Reader::new(&data[1..]);
        let (Some(protocol::MAGIC), Some(version), Some(nonce)) = (reader.u32(), reader.u8(), reader.u32()) else {
            return;
        };
        let reason = if version == protocol::VERSION {
            protocol::DENIED_NOT_INVITED
        } else {
            protocol::DENIED_VERSION
        };
        protocol::encode_denied(&mut self.scratch, nonce, reason);
        answer(send, &peer, data.len(), &self.scratch);
    }

    fn handle_room_request(&mut self, peer: P, verified: bool, data: &[u8], send: &mut impl FnMut(&P, &[u8])) {
        let Some(header) = protocol::decode_room_header(data) else {
            return;
        };
        if header.version != protocol::VERSION {
            protocol::encode_room_denied(&mut self.scratch, header.nonce, 0, protocol::ROOM_VERSION, 0);
            answer(send, &peer, data.len(), &self.scratch);
            return;
        }
        let token = self.token(&peer);
        if !verified && header.token != token {
            protocol::encode_room_challenge(&mut self.scratch, header.nonce, token);
            answer(send, &peer, data.len(), &self.scratch);
            return;
        }
        match header.op {
            protocol::OP_LIST if data.len() < protocol::LIST_REQUEST_SIZE => return,
            protocol::OP_CATALOG if data.len() < protocol::CATALOG_REQUEST_SIZE => return,
            _ => {}
        }
        let op = protocol::decode_room_op(header.op, &data[protocol::ROOM_REQUEST_HEADER..]);
        if let Some(session) = self.sessions.get_mut(&peer) {
            if session.retired.iter().any(|(nonce, _)| *nonce == header.nonce) {
                return;
            }
            if session.nonce == header.nonce {
                // Every verified request of the session counts as hearing from it, also a copy
                // of one already handled and one the op bucket turns away.
                session.last_heard = self.clock;
            } else if !protocol::renews_session(header.op) {
                return;
            }
        }
        if protocol::is_sequenced_op(header.op) {
            self.handle_numbered(peer, header, op, send);
            return;
        }
        let Some(op) = op else {
            return;
        };
        match op {
            RoomOp::List { page } => self.answer_list(peer, header.nonce, page, data.len(), send),
            RoomOp::Catalog => {
                protocol::encode_room_catalog(&mut self.scratch, header.nonce, self.game.catalog());
                answer(send, &peer, data.len(), &self.scratch);
            }
            RoomOp::Keepalive { acked } => {
                let member = self
                    .sessions
                    .get(&peer)
                    .and_then(|session| session.room)
                    .and_then(|(number, index)| self.rooms.get_mut(&number)?.members[index as usize].as_mut());
                match member {
                    Some(member) => member.acked = Some(acked),
                    None => {
                        protocol::encode_room_left(&mut self.scratch, header.nonce, header.seq);
                        answer(send, &peer, data.len(), &self.scratch);
                    }
                }
            }
            _ => {}
        }
    }

    fn answer_list(&mut self, peer: P, nonce: u32, page: u16, asked: usize, send: &mut impl FnMut(&P, &[u8])) {
        let public = self.rooms.iter().filter(|(_, room)| room.public);
        let total = public.clone().count().min(u16::MAX as usize) as u16;
        let entries: Vec<ListEntry> = public
            .skip(page as usize * protocol::ROOMS_PER_PAGE)
            .take(protocol::ROOMS_PER_PAGE)
            .map(|(&number, room)| {
                let members = room.views();
                ListEntry {
                    number,
                    members: room.count() as u8,
                    max: room.max,
                    phase: room.phase_code(),
                    settings: room.settings.clone(),
                    status: room.status.clone(),
                    listing: capped(self.game.listing(&room.view(number, &members)), protocol::MAX_LISTING),
                }
            })
            .collect();
        protocol::encode_room_list(&mut self.scratch, nonce, page, total, &entries);
        answer(send, &peer, asked, &self.scratch);
    }

    /// A create, join, leave, ready, profile, member-bytes, settings or kick request.
    fn handle_numbered(&mut self, peer: P, header: RoomHeader, op: Option<RoomOp>, send: &mut impl FnMut(&P, &[u8])) {
        let clock = self.clock;
        let fresh = match self.sessions.get(&peer) {
            None => true,
            // A create, a join or a leave: the caller dropped anything else with another nonce.
            Some(session) if session.nonce != header.nonce => true,
            Some(session) => (header.seq.wrapping_sub(session.applied) as i16) > 0,
        };
        if !fresh {
            self.repeat(peer, send);
            return;
        }
        match self.sessions.get_mut(&peer) {
            Some(session) => {
                if session.ops.take(clock, OP_INTERVAL, OP_BURST).is_err() {
                    // Not handled and not answered: the client asks again later.
                    return;
                }
            }
            None => {
                let key = peer.rate_key();
                let from_key = key.map_or(0, |key| self.sessions_by_key.get(&key).copied().unwrap_or(0));
                if self.sessions.len() >= self.limits.max_sessions
                    || (key.is_some() && from_key >= self.limits.sessions_per_key)
                {
                    if matches!(header.op, protocol::OP_CREATE | protocol::OP_JOIN) {
                        let reason = protocol::ROOM_SERVER_FULL;
                        protocol::encode_room_denied(&mut self.scratch, header.nonce, header.seq, reason, 0);
                    } else {
                        protocol::encode_room_left(&mut self.scratch, header.nonce, header.seq);
                    }
                    answer(send, &peer, protocol::ROOM_REQUEST_HEADER, &self.scratch);
                    return;
                }
                let mut ops = Bucket::default();
                let _ = ops.take(clock, OP_INTERVAL, OP_BURST);
                self.sessions.insert(
                    peer,
                    Session {
                        nonce: header.nonce,
                        applied: header.seq.wrapping_sub(1),
                        reply: Reply::Left,
                        last_heard: clock,
                        room: None,
                        ops,
                        retired: VecDeque::new(),
                        key,
                        repeated_at: None,
                    },
                );
                if let Some(key) = key {
                    *self.sessions_by_key.entry(key).or_default() += 1;
                }
            }
        }

        let session = self.sessions.get_mut(&peer).expect("made above");
        session.last_heard = clock;
        let mut left = None;
        if session.nonce != header.nonce {
            // A new membership: the old one ends exactly as with a leave.
            if session.retired.len() == RETIRED_NONCES {
                session.retired.pop_front();
            }
            session.retired.push_back((session.nonce, clock));
            session.nonce = header.nonce;
            left = session.room.take();
        }
        if let Some((number, index)) = left {
            self.remove_member(number, index, false, send);
        }

        let reply = match op {
            Some(op) => self.apply(peer, op, send),
            None => Reply::Denied(protocol::ROOM_BAD_REQUEST, 0),
        };
        let session = self
            .sessions
            .get_mut(&peer)
            .expect("requests do not remove their session");
        session.applied = header.seq;
        session.reply = reply;
        session.repeated_at = None;
        match reply {
            Reply::Denied(reason, retry) => {
                protocol::encode_room_denied(&mut self.scratch, header.nonce, header.seq, reason, retry);
                send(&peer, &self.scratch);
            }
            Reply::Left => {
                protocol::encode_room_left(&mut self.scratch, header.nonce, header.seq);
                send(&peer, &self.scratch);
            }
            Reply::State => {
                if let Some(member) = session
                    .room
                    .and_then(|(number, index)| self.rooms.get_mut(&number)?.members[index as usize].as_mut())
                {
                    member.owed = true;
                }
            }
        }
    }

    /// Answers a copy of a request already handled the way it was answered.
    fn repeat(&mut self, peer: P, send: &mut impl FnMut(&P, &[u8])) {
        let clock = self.clock;
        let Some(session) = self.sessions.get_mut(&peer) else {
            return;
        };
        match session.reply {
            Reply::Denied(reason, retry) => {
                protocol::encode_room_denied(&mut self.scratch, session.nonce, session.applied, reason, retry);
                send(&peer, &self.scratch);
            }
            Reply::State => {
                if session.repeated_at.is_some_and(|at| clock - at < STATE_RESEND) {
                    return;
                }
                let member = session
                    .room
                    .and_then(|(number, index)| self.rooms.get_mut(&number)?.members[index as usize].as_mut());
                match member {
                    Some(member) => {
                        member.owed = true;
                        session.repeated_at = Some(clock);
                    }
                    None => {
                        protocol::encode_room_left(&mut self.scratch, session.nonce, session.applied);
                        send(&peer, &self.scratch);
                    }
                }
            }
            Reply::Left => {
                protocol::encode_room_left(&mut self.scratch, session.nonce, session.applied);
                send(&peer, &self.scratch);
            }
        }
    }

    /// Does what a new request asks.
    fn apply(&mut self, peer: P, op: RoomOp, send: &mut impl FnMut(&P, &[u8])) -> Reply {
        let clock = self.clock;
        let place = self.sessions.get(&peer).and_then(|session| session.room);
        let bad = Reply::Denied(protocol::ROOM_BAD_REQUEST, 0);
        match op {
            RoomOp::Create {
                public,
                max,
                settings,
                profile,
                bytes,
            } => self.create(peer, public, max, &settings, &profile, &bytes, send),
            RoomOp::Join { number, profile, bytes } => self.join(peer, number, &profile, &bytes, send),
            RoomOp::Leave => {
                if let Some((number, index)) = place {
                    self.remove_member(number, index, false, send);
                }
                Reply::Left
            }
            RoomOp::Kick(target) => {
                let Some((number, index)) = place else {
                    return Reply::Left;
                };
                let kicked = {
                    let room = &self.rooms[&number];
                    if room.owner != index {
                        return Reply::Denied(protocol::ROOM_NOT_OWNER, 0);
                    }
                    let Some(kicked) = room.members.get(target as usize).and_then(|member| member.as_ref()) else {
                        return bad;
                    };
                    if target == index {
                        return bad;
                    }
                    kicked.peer
                };
                let key = self.ban_key(&kicked);
                let room = self.rooms.get_mut(&number).expect("a session's room exists");
                if room.bans.len() == BANS_PER_ROOM {
                    room.bans.pop_front();
                }
                room.bans.push_back((key, clock + BAN_TICKS));
                self.remove_member(number, target, true, send);
                Reply::State
            }
            op => {
                let Some((number, index)) = place else {
                    return Reply::Left;
                };
                let room = self.rooms.get_mut(&number).expect("a session's room exists");
                room.active_at = clock;
                let racing = room.is_racing();
                let mut renumber = false;
                match op {
                    RoomOp::Ready(ready) => {
                        if racing {
                            return bad;
                        }
                        let member = room.members[index as usize]
                            .as_mut()
                            .expect("a session's member exists");
                        if member.ready != ready {
                            member.ready = ready;
                            if !ready {
                                room.held = None;
                                room.unreadied = true;
                            }
                            room.bump();
                        }
                    }
                    RoomOp::Profile(profile) => {
                        let Some(profile) = self.game.profile(&profile).filter(|p| p.len() <= MAX_PROFILE) else {
                            return bad;
                        };
                        let member = room.members[index as usize]
                            .as_mut()
                            .expect("a session's member exists");
                        if member.profile != profile {
                            member.profile = profile;
                            room.bump();
                        }
                    }
                    RoomOp::MemberBytes(bytes) => {
                        let Some(bytes) = self
                            .game
                            .member_bytes(&room.settings, &bytes)
                            .filter(|b| b.len() <= MAX_MEMBER_BYTES)
                        else {
                            return bad;
                        };
                        let member = room.members[index as usize]
                            .as_mut()
                            .expect("a session's member exists");
                        if member.bytes != bytes {
                            member.bytes = bytes;
                            room.bump();
                        }
                    }
                    RoomOp::Settings { public, max, settings } => {
                        if room.owner != index {
                            return Reply::Denied(protocol::ROOM_NOT_OWNER, 0);
                        }
                        if racing || !(2..=MAX_PLAYERS as u8).contains(&max) || (max as usize) < room.count() {
                            return bad;
                        }
                        let Some(settings) = self.game.settings(&settings, max).filter(|s| s.len() <= MAX_SETTINGS)
                        else {
                            return bad;
                        };
                        if (room.public, room.max, &room.settings) != (public, max, &settings) {
                            renumber = room.public && !public;
                            room.public = public;
                            room.max = max;
                            room.settings = settings;
                            room.bump();
                        }
                    }
                    _ => return bad,
                }
                if renumber {
                    self.renumber(number);
                }
                Reply::State
            }
        }
    }

    #[allow(clippy::too_many_arguments)]
    fn create(
        &mut self,
        peer: P,
        public: bool,
        max: u8,
        settings: &[u8],
        profile: &[u8],
        bytes: &[u8],
        send: &mut impl FnMut(&P, &[u8]),
    ) -> Reply {
        let clock = self.clock;
        let bad = Reply::Denied(protocol::ROOM_BAD_REQUEST, 0);
        let full = Reply::Denied(protocol::ROOM_SERVER_FULL, 0);
        if !(2..=MAX_PLAYERS as u8).contains(&max) {
            return bad;
        }
        let Some(settings) = self.game.settings(settings, max).filter(|s| s.len() <= MAX_SETTINGS) else {
            return bad;
        };
        let Some(profile) = self.game.profile(profile).filter(|p| p.len() <= MAX_PROFILE) else {
            return bad;
        };
        let Some(bytes) = self
            .game
            .member_bytes(&settings, bytes)
            .filter(|b| b.len() <= MAX_MEMBER_BYTES)
        else {
            return bad;
        };
        let key = peer.rate_key();
        if let Some(key) = key
            && self.rooms.values().filter(|room| room.creator == Some(key)).count() >= self.limits.rooms_per_key
        {
            return full;
        }
        if self.rooms.len() >= self.limits.max_rooms {
            return full;
        }
        let Some(number) = self.allocate_number() else {
            return full;
        };
        if let Some(key) = key
            && let Err(wait) = self
                .creates
                .entry(key)
                .or_default()
                .take(clock, CREATE_INTERVAL, CREATE_BURST)
        {
            return Reply::Denied(protocol::ROOM_RATE_LIMITED, seconds(wait));
        }
        self.leave_current(peer, send);
        let mut room = Room::new(public, max, settings, key, clock);
        room.members[0] = Some(Member::new(peer, profile, bytes, clock));
        self.rooms.insert(number, room);
        self.sessions.get_mut(&peer).expect("the requester has a session").room = Some((number, 0));
        Reply::State
    }

    fn join(&mut self, peer: P, number: u32, profile: &[u8], bytes: &[u8], send: &mut impl FnMut(&P, &[u8])) -> Reply {
        let clock = self.clock;
        let key = peer.rate_key();
        // A limited address still joins public rooms, whose numbers are listed anyway; private and
        // absent numbers get the same answer, so the limit tells it nothing.
        let public = self.rooms.get(&number).is_some_and(|room| room.public);
        if let Some(key) = key
            && !public
            && let Some(wait) = self.limited(key)
        {
            return Reply::Denied(protocol::ROOM_RATE_LIMITED, seconds(wait));
        }
        let ban_key = self.ban_key(&peer);
        let Some(room) = self.rooms.get(&number) else {
            if let Some(key) = key {
                self.count_miss(key);
            }
            return Reply::Denied(protocol::ROOM_NO_ROOM, 0);
        };
        if let Some((_, until)) = room.bans.iter().find(|(key, until)| *key == ban_key && *until > clock) {
            return Reply::Denied(protocol::ROOM_BANNED, seconds(until - clock));
        }
        let here = self.sessions.get(&peer).and_then(|session| session.room);
        if room.count() >= room.max as usize && here.is_none_or(|(at, _)| at != number) {
            return Reply::Denied(protocol::ROOM_FULL, 0);
        }
        let bad = Reply::Denied(protocol::ROOM_BAD_REQUEST, 0);
        let Some(profile) = self.game.profile(profile).filter(|p| p.len() <= MAX_PROFILE) else {
            return bad;
        };
        let Some(bytes) = self
            .game
            .member_bytes(&room.settings, bytes)
            .filter(|b| b.len() <= MAX_MEMBER_BYTES)
        else {
            return bad;
        };
        self.leave_current(peer, send);
        let Some(room) = self.rooms.get_mut(&number) else {
            return Reply::Denied(protocol::ROOM_NO_ROOM, 0);
        };
        let index = (0..MAX_PLAYERS)
            .find(|index| room.members[*index].is_none())
            .expect("the room is not full");
        room.members[index] = Some(Member::new(peer, profile, bytes, clock));
        room.joined = true;
        room.active_at = clock;
        room.bump();
        self.sessions.get_mut(&peer).expect("the requester has a session").room = Some((number, index as u8));
        Reply::State
    }

    fn leave_current(&mut self, peer: P, send: &mut impl FnMut(&P, &[u8])) {
        if let Some((number, index)) = self.sessions.get_mut(&peer).and_then(|session| session.room.take()) {
            self.remove_member(number, index, false, send);
        }
    }

    /// Ticks until the key may look up private numbers again, if it may not now.
    fn limited(&self, key: u64) -> Option<u64> {
        let miss = self.misses.get(&key)?;
        if self.clock - miss.since >= MISS_WINDOW {
            return None;
        }
        let budget_spent = self.misses_total >= MISS_BUDGET && self.clock - self.misses_since < MISS_WINDOW;
        let limit = if budget_spent { 1 } else { MISS_LIMIT };
        (miss.count >= limit).then(|| miss.since + MISS_WINDOW - self.clock)
    }

    fn count_miss(&mut self, key: u64) {
        let clock = self.clock;
        if clock - self.misses_since >= MISS_WINDOW {
            self.misses_since = clock;
            self.misses_total = 0;
        }
        self.misses_total += 1;
        if let Some(miss) = self.misses.get_mut(&key) {
            if clock - miss.since < MISS_WINDOW {
                miss.count = miss.count.saturating_add(1);
            } else {
                *miss = Miss { count: 1, since: clock };
            }
            return;
        }
        if self.misses.len() >= MISS_KEYS {
            // Never fail closed: forget the oldest one-off typo, or else the oldest entry.
            let oldest = |single: bool| {
                self.misses
                    .iter()
                    .filter(|(_, miss)| !single || miss.count == 1)
                    .min_by_key(|(_, miss)| miss.since)
                    .map(|(key, _)| *key)
            };
            if let Some(victim) = oldest(true).or_else(|| oldest(false)) {
                self.misses.remove(&victim);
            }
        }
        self.misses.insert(key, Miss { count: 1, since: clock });
    }

    fn allocate_number(&mut self) -> Option<u32> {
        for _ in 0..NUMBER_TRIES {
            let draw = self.numbers.draw("number", self.numbers_drawn);
            self.numbers_drawn += 1;
            let number = protocol::ROOM_FIRST + (draw % (protocol::ROOM_LAST - protocol::ROOM_FIRST + 1) as u64) as u32;
            if !self.rooms.contains_key(&number) && !self.quarantine.contains_key(&number) {
                return Some(number);
            }
        }
        None
    }

    fn retire_number(&mut self, number: u32) {
        if self.quarantine_order.len() >= QUARANTINE_CAP
            && let Some(oldest) = self.quarantine_order.pop_front()
        {
            self.quarantine.remove(&oldest);
        }
        self.quarantine.insert(number, self.clock);
        self.quarantine_order.push_back(number);
    }

    /// A room made private gets a new number, so that whoever saw it listed cannot find it.
    fn renumber(&mut self, number: u32) {
        let Some(new) = self.allocate_number() else {
            return;
        };
        let Some(room) = self.rooms.remove(&number) else {
            return;
        };
        for (index, member) in room.members.iter().enumerate() {
            if let Some(member) = member
                && let Some(session) = self.sessions.get_mut(&member.peer)
            {
                session.room = Some((new, index as u8));
            }
        }
        self.rooms.insert(new, room);
        self.retire_number(number);
    }

    /// Takes a member out of its room: by its own leave, a kick, a timeout or a closed room.
    /// `notify` tells it so.
    fn remove_member(&mut self, number: u32, index: u8, notify: bool, send: &mut impl FnMut(&P, &[u8])) {
        let Some(room) = self.rooms.get_mut(&number) else {
            return;
        };
        let Some(member) = room.members[index as usize].take() else {
            return;
        };
        if let Some(session) = self.sessions.get_mut(&member.peer)
            && session.room == Some((number, index))
        {
            session.room = None;
            session.reply = Reply::Left;
            if notify {
                protocol::encode_room_left(&mut self.scratch, session.nonce, session.applied);
                send(&member.peer, &self.scratch);
            }
        }
        let bit = 1u16 << index;
        if room.racers & bit != 0 {
            room.racers &= !bit;
            if let Phase::Racing { core, .. } = &mut room.phase {
                core.drop_from_roster(&member.peer);
            }
        }
        room.bump();
        if room.count() == 0 {
            self.delete_room(number);
            return;
        }
        // A room that has just come down to one member gets its full idle time from now.
        room.active_at = self.clock;
        if room.owner == index {
            room.owner = room.earliest();
        }
    }

    fn delete_room(&mut self, number: u32) {
        if let Some(room) = self.rooms.remove(&number) {
            if let Phase::Racing { core, .. } = room.phase {
                self.races -= 1;
                self.old_desyncs += core.stats().desyncs;
            }
            self.retire_number(number);
        }
    }

    fn drop_session(&mut self, peer: &P, send: &mut impl FnMut(&P, &[u8])) {
        let Some(session) = self.sessions.remove(peer) else {
            return;
        };
        if let Some(key) = session.key
            && let Some(count) = self.sessions_by_key.get_mut(&key)
        {
            *count -= 1;
            if *count == 0 {
                self.sessions_by_key.remove(&key);
            }
        }
        if let Some((number, index)) = session.room {
            self.remove_member(number, index, false, send);
        }
    }

    /// The address's session is over (a WebTransport session closed): as a leave.
    pub fn disconnect_peer(&mut self, peer: &P) {
        self.drop_session(peer, &mut |_, _| {});
    }

    /// Advances every room one tick: timeouts, starts, races, and the room states due.
    pub fn tick(&mut self, send: &mut impl FnMut(&P, &[u8])) {
        self.clock += 1;
        let clock = self.clock;

        let silent: Vec<P> = self
            .sessions
            .iter()
            .filter(|(_, session)| clock - session.last_heard > SESSION_TIMEOUT)
            .map(|(peer, _)| *peer)
            .collect();
        for peer in silent {
            self.drop_session(&peer, send);
        }

        while let Some(&number) = self.quarantine_order.front() {
            if self
                .quarantine
                .get(&number)
                .is_some_and(|at| clock - at < NUMBER_QUARANTINE)
            {
                break;
            }
            self.quarantine_order.pop_front();
            self.quarantine.remove(&number);
        }
        if clock.is_multiple_of(TICK_HZ as u64) {
            self.misses.retain(|_, miss| clock - miss.since < MISS_WINDOW);
            self.creates.retain(|_, bucket| !bucket.is_full(clock));
            for room in self.rooms.values_mut() {
                room.bans.retain(|(_, until)| *until > clock);
            }
            for session in self.sessions.values_mut() {
                session.retired.retain(|(_, at)| clock - at < SESSION_TIMEOUT);
            }
        }

        let idle: Vec<(u32, u8)> = self
            .rooms
            .iter()
            .filter(|(_, room)| room.count() == 1 && !room.is_racing() && clock - room.active_at >= IDLE_ROOM)
            .map(|(number, room)| (*number, room.earliest()))
            .collect();
        for (number, index) in idle {
            self.remove_member(number, index, true, send);
        }

        let numbers: Vec<u32> = self.rooms.keys().copied().collect();
        for number in numbers {
            match self.rooms.get(&number).map(Room::is_racing) {
                Some(true) => self.race_tick(number, send),
                Some(false) => self.lobby_tick(number),
                None => {}
            }
        }

        self.send_states(send);
    }

    fn lobby_tick(&mut self, number: u32) {
        let clock = self.clock;
        let start = {
            let room = &self.rooms[&number];
            let members = room.views();
            self.game.start(&room.view(number, &members))
        };
        let room = self.rooms.get_mut(&number).expect("still there");
        let joined = std::mem::take(&mut room.joined);
        let unreadied = std::mem::take(&mut room.unreadied);
        let go = match (&room.phase, start) {
            (_, Start::Now) => true,
            (Phase::Lobby, Start::Not) => false,
            (Phase::Lobby, Start::After(ticks)) => {
                let ticks = match room.held.take() {
                    Some(held) => held.max(RESUME_MIN).min(ticks),
                    None => ticks,
                };
                room.phase = Phase::Countdown {
                    ends_at: clock + ticks as u64,
                    retry_at: 0,
                };
                room.bump();
                false
            }
            (&Phase::Countdown { ends_at, .. }, Start::Not) => {
                // Cancelled only by somebody joining: the next countdown carries on from here.
                room.held = (joined && !unreadied).then_some(ends_at.saturating_sub(clock) as u32);
                room.phase = Phase::Lobby;
                room.bump();
                false
            }
            (&Phase::Countdown { ends_at, retry_at }, Start::After(_)) => clock >= ends_at && clock >= retry_at,
            (Phase::Racing { .. }, _) => false,
        };
        if go {
            self.try_start(number);
        }
    }

    fn try_start(&mut self, number: u32) {
        let clock = self.clock;
        if self.races >= self.limits.max_races {
            let room = self.rooms.get_mut(&number).expect("still there");
            match &mut room.phase {
                Phase::Countdown { ends_at, retry_at } => {
                    *retry_at = clock + RACE_RETRY;
                    if *ends_at > clock {
                        *ends_at = clock;
                        room.bump();
                    }
                }
                _ => {
                    room.phase = Phase::Countdown {
                        ends_at: clock,
                        retry_at: clock + RACE_RETRY,
                    };
                    room.bump();
                }
            }
            return;
        }
        let race_id = self.dice_drawn;
        let dice = self.dice.draw("dice", race_id);
        self.dice_drawn += 1;
        let result = {
            let room = &self.rooms[&number];
            let members = room.views();
            self.game.create_world(&room.view(number, &members), dice)
        };
        let room = self.rooms.get_mut(&number).expect("still there");
        let members = room.mask();
        match result {
            Ok((world, race, racers))
                if racers != 0 && racers & !members == 0 && race.len() <= protocol::MAX_RACE_BYTES =>
            {
                let mut core = ServerCore::new(world, MAX_PLAYERS);
                core.set_keyframe_interval(self.limits.keyframe_interval);
                core.set_tick_cost(self.tick_cost);
                // Under the server's one key, apart from every other race by its number.
                core.set_secret(self.token_key.clone(), race_id);
                let roster = room
                    .members
                    .iter()
                    .enumerate()
                    .filter(|(index, _)| racers & (1 << index) != 0)
                    .filter_map(|(index, member)| {
                        member.as_ref().map(|member| RosterEntry {
                            peer: member.peer,
                            slot: index as u8,
                            profile: member.profile.clone(),
                        })
                    })
                    .collect();
                core.set_roster(roster);
                room.status = capped(self.game.race_status(core.world()).0, protocol::MAX_STATUS);
                room.race = race;
                room.racers = racers;
                room.race_no = room.race_no.wrapping_add(1);
                room.held = None;
                room.phase = Phase::Racing {
                    core: Box::new(core),
                    started: clock,
                };
                room.bump();
                self.races += 1;
            }
            other => {
                let why = match other {
                    Err(message) => message,
                    Ok(_) => "the game's racers or race bytes do not fit the room".to_string(),
                };
                self.messages
                    .push(format!("Room {number}: the race cannot start: {why}"));
                room.phase = Phase::Lobby;
                room.clear_ready();
                room.held = None;
                room.bump();
            }
        }
    }

    fn race_tick(&mut self, number: u32, send: &mut impl FnMut(&P, &[u8])) {
        let clock = self.clock;
        let room = self.rooms.get_mut(&number).expect("still there");
        let Phase::Racing { core, started } = &mut room.phase else {
            return;
        };
        core.tick(send);
        let (status, over) = self.game.race_status(core.world());
        let had = core.has_had_players();
        let deserted = if had {
            core.player_count() == 0
        } else {
            clock - *started >= RACE_JOIN_TIMEOUT
        };
        let ended = over || deserted || room.racers == 0;
        let status = capped(status, protocol::MAX_STATUS);
        if status != room.status {
            room.status = status;
            room.bump();
        }
        if ended {
            self.end_race(number);
        }
    }

    fn end_race(&mut self, number: u32) {
        let room = self.rooms.get_mut(&number).expect("still there");
        if let Phase::Racing { core, .. } = std::mem::replace(&mut room.phase, Phase::Lobby) {
            self.races -= 1;
            self.old_desyncs += core.stats().desyncs;
        }
        room.clear_ready();
        room.racers = 0;
        room.race.clear();
        room.status.clear();
        room.held = None;
        room.active_at = self.clock;
        room.bump();
    }

    /// Each member is sent the room when it changed, when its request was handled, when it has
    /// not acknowledged the newest, and once a second regardless; never more than 10 times a
    /// second.
    fn send_states(&mut self, send: &mut impl FnMut(&P, &[u8])) {
        let clock = self.clock;
        for (&number, room) in self.rooms.iter_mut() {
            for index in 0..MAX_PLAYERS {
                let Some(member) = room.members[index].as_ref() else {
                    continue;
                };
                let due = clock >= member.next_send_at
                    && (member.sent != Some(room.revision)
                        || member.owed
                        || (member.acked != Some(room.revision) && clock - member.last_sent >= STATE_RESEND)
                        || clock - member.last_sent >= STATE_KEEPALIVE);
                if !due {
                    continue;
                }
                let Some(session) = self.sessions.get(&member.peer) else {
                    continue;
                };
                let peer = member.peer;
                room.encode_state(
                    &mut self.scratch,
                    number,
                    index as u8,
                    session.nonce,
                    session.applied,
                    clock,
                );
                send(&peer, &self.scratch);
                let revision = room.revision;
                let member = room.members[index].as_mut().expect("still there");
                member.sent = Some(revision);
                member.last_sent = clock;
                member.next_send_at = clock + STATE_MIN_INTERVAL;
                member.owed = false;
            }
        }
    }
}
