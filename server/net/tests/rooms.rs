//! A room server, lobby clients and race clients in one process. Two harnesses: `Raw` drives the
//! server with hand-made datagrams (`Hand`), for the rules of the lobby; `Net` runs real
//! `LobbyClient`s and `ClientCore`s over a simulated link with a delay, for whole rooms and races.

use lsk_net::client::{ClientCore, ClientState};
use lsk_net::lobby::{LobbyClient, LobbyState, RoomView};
use lsk_net::protocol::{self, ListEntry, RoomHeader, RoomOp};
use lsk_net::rapier3d::prelude::{Rotation, Vector};
use lsk_net::rooms::{
    BAN_TICKS, IDLE_ROOM, LobbyView, MISS_WINDOW, RACE_JOIN_TIMEOUT, RoomGame, RoomLimits, RoomServer, SESSION_TIMEOUT,
    Start,
};
use lsk_net::server::{RosterEntry, ServerCore};
use lsk_net::simulation::Simulation;
use lsk_net::world::{BUTTON_JUMP, Input, World};
use lsk_net::{MAX_PLAYERS, TICK_DT};
use std::cell::Cell;
use std::collections::HashMap;
use std::rc::Rc;

// ---------------------------------------------------------------------------------------------
// The game: the demo's arena, with the players' profiles kept so the tests can read them.
// ---------------------------------------------------------------------------------------------

#[derive(Clone)]
struct Arena {
    world: World,
    names: [Vec<u8>; MAX_PLAYERS],
}

impl Arena {
    fn new() -> Self {
        Self {
            world: World::new(),
            names: Default::default(),
        }
    }
}

impl Simulation for Arena {
    type Input = Input;

    fn fingerprint(&self) -> u32 {
        Simulation::fingerprint(&self.world)
    }
    fn tick(&self) -> u32 {
        Simulation::tick(&self.world)
    }
    fn step(&mut self) {
        Simulation::step(&mut self.world)
    }
    fn active_mask(&self) -> u16 {
        Simulation::active_mask(&self.world)
    }
    fn set_player_active(&mut self, slot: usize, active: bool) {
        Simulation::set_player_active(&mut self.world, slot, active)
    }
    fn set_player_profile(&mut self, slot: usize, profile: &[u8]) {
        self.names[slot] = profile.to_vec();
    }
    fn input(&self, slot: usize) -> Input {
        Simulation::input(&self.world, slot)
    }
    fn set_input(&mut self, slot: usize, input: Input) {
        Simulation::set_input(&mut self.world, slot, input)
    }
    fn body_count(&self) -> usize {
        Simulation::body_count(&self.world)
    }
    fn pose(&self, id: usize) -> (Vector, Rotation) {
        Simulation::pose(&self.world, id)
    }
    fn awake_count(&self) -> usize {
        Simulation::awake_count(&self.world)
    }
    fn sync_hash(&self) -> u32 {
        Simulation::sync_hash(&self.world)
    }
    fn to_bytes(&self) -> Vec<u8> {
        Simulation::to_bytes(&self.world)
    }
    fn load(&self, bytes: &[u8]) -> Option<Self> {
        Simulation::load(&self.world, bytes).map(|world| Arena {
            world,
            names: Default::default(),
        })
    }
}

/// Everything passes; all ready and full starts at once, all ready with room to spare after five
/// seconds. A member whose bytes are `[0]` cannot race. A race is over after `race_ticks` world
/// ticks, or when the test says so.
struct DemoGame {
    race_ticks: u32,
    over: Rc<Cell<bool>>,
    dice: Vec<u64>,
}

impl RoomGame for DemoGame {
    type World = Arena;

    fn settings(&mut self, requested: &[u8], _: u8) -> Option<Vec<u8>> {
        Some(requested.to_vec())
    }
    fn profile(&mut self, requested: &[u8]) -> Option<Vec<u8>> {
        Some(requested.to_vec())
    }
    fn member_bytes(&mut self, _: &[u8], requested: &[u8]) -> Option<Vec<u8>> {
        Some(requested.to_vec())
    }
    fn start(&mut self, lobby: &LobbyView) -> Start {
        if !lobby.members.iter().all(|member| member.ready) {
            Start::Not
        } else if lobby.members.len() >= lobby.max_members as usize {
            Start::Now
        } else {
            Start::After(300)
        }
    }
    fn create_world(&mut self, lobby: &LobbyView, dice: u64) -> Result<(Arena, Vec<u8>, u16), String> {
        self.dice.push(dice);
        let racers = lobby
            .members
            .iter()
            .filter(|member| member.bytes != [0u8].as_slice())
            .fold(0u16, |mask, member| mask | 1 << member.index);
        Ok((Arena::new(), vec![7], racers))
    }
    fn race_status(&self, world: &Arena) -> (Vec<u8>, bool) {
        let tick = world.tick();
        (vec![(tick / 600) as u8], self.over.get() || tick >= self.race_ticks)
    }
    fn listing(&self, lobby: &LobbyView) -> Vec<u8> {
        lobby
            .members
            .iter()
            .find(|member| member.owner)
            .map_or(Vec::new(), |member| member.profile.to_vec())
    }
    fn catalog(&self) -> &[u8] {
        b"the arena"
    }
}

fn demo_server(limits: RoomLimits, seed: u64) -> RoomServer<usize, DemoGame> {
    let game = DemoGame {
        race_ticks: 600,
        over: Rc::new(Cell::new(false)),
        dice: Vec::new(),
    };
    RoomServer::with_seed(game, limits, seed)
}

// ---------------------------------------------------------------------------------------------
// Raw: the server and hand-made requests.
// ---------------------------------------------------------------------------------------------

struct Raw {
    server: RoomServer<usize, DemoGame>,
    /// The newest room state each address was sent, and the applied seq it carried.
    views: HashMap<usize, RoomView>,
    applied: HashMap<usize, u16>,
    /// Room states and room-left messages each address was sent.
    states: HashMap<usize, usize>,
    left: HashMap<usize, usize>,
}

impl Raw {
    fn new() -> Self {
        Self::with(RoomLimits::default(), 1)
    }

    fn with(limits: RoomLimits, seed: u64) -> Self {
        Self {
            server: demo_server(limits, seed),
            views: HashMap::new(),
            applied: HashMap::new(),
            states: HashMap::new(),
            left: HashMap::new(),
        }
    }

    fn record(&mut self, sent: Vec<(usize, Vec<u8>)>) {
        for (to, bytes) in sent {
            match bytes[0] {
                protocol::ROOM_STATE => {
                    let (_, applied, view) = protocol::decode_room_state(&bytes).unwrap();
                    self.views.insert(to, view);
                    self.applied.insert(to, applied);
                    *self.states.entry(to).or_default() += 1;
                }
                protocol::ROOM_LEFT => *self.left.entry(to).or_default() += 1,
                _ => {}
            }
        }
    }

    /// Delivers a datagram; returns what was sent back to its sender at once.
    fn send(&mut self, peer: usize, verified: bool, data: &[u8]) -> Vec<Vec<u8>> {
        let mut out = Vec::new();
        self.server
            .handle_packet(peer, verified, data, &mut |to, bytes| out.push((*to, bytes.to_vec())));
        let mine = out
            .iter()
            .filter(|(to, _)| *to == peer)
            .map(|(_, bytes)| bytes.clone())
            .collect();
        self.record(out);
        mine
    }

    fn tick(&mut self, ticks: u64) {
        for _ in 0..ticks {
            let mut out = Vec::new();
            self.server.tick(&mut |to, bytes| out.push((*to, bytes.to_vec())));
            self.record(out);
        }
    }

    fn view(&self, peer: usize) -> &RoomView {
        &self.views[&peer]
    }

    /// A room number nobody has.
    fn absent(&self) -> u32 {
        let numbers = self.server.room_numbers();
        (protocol::ROOM_FIRST..).find(|n| !numbers.contains(n)).unwrap()
    }
}

/// A client made by hand, one request at a time.
struct Hand {
    peer: usize,
    nonce: u32,
    token: u32,
    seq: u16,
}

impl Hand {
    /// A client that has been through the challenge.
    fn new(raw: &mut Raw, peer: usize) -> Self {
        let mut hand = Hand::unproven(peer);
        let reply = raw.send(peer, false, &hand.request(1, &RoomOp::Leave));
        hand.token = protocol::decode_room_challenge(&reply[0]).expect("a challenge").1;
        hand
    }

    fn unproven(peer: usize) -> Self {
        Hand {
            peer,
            nonce: peer as u32 * 1000 + 1,
            token: 0,
            seq: 0,
        }
    }

    fn request(&self, seq: u16, op: &RoomOp) -> Vec<u8> {
        let header = RoomHeader {
            version: protocol::VERSION,
            nonce: self.nonce,
            token: self.token,
            seq,
            op: op.code(),
        };
        let mut out = Vec::new();
        protocol::encode_room_request(&mut out, &header, op);
        out
    }

    /// The next request, numbered if it is one, with a new nonce for a create or a join.
    fn next(&mut self, op: &RoomOp) -> Vec<u8> {
        if matches!(op, RoomOp::Create { .. } | RoomOp::Join { .. }) {
            self.nonce += 1;
        }
        if protocol::is_sequenced_op(op.code()) {
            self.seq = self.seq.wrapping_add(1);
        }
        self.request(self.seq, op)
    }

    fn ask(&mut self, raw: &mut Raw, op: RoomOp) -> Vec<Vec<u8>> {
        let packet = self.next(&op);
        raw.send(self.peer, false, &packet)
    }

    fn create_op(&self, public: bool, max: u8) -> RoomOp {
        RoomOp::Create {
            public,
            max,
            settings: vec![],
            profile: format!("{}", self.peer).into_bytes(),
            bytes: vec![],
        }
    }

    /// Makes a room and returns its number.
    fn create(&mut self, raw: &mut Raw, public: bool, max: u8) -> u32 {
        let op = self.create_op(public, max);
        let replies = self.ask(raw, op);
        assert!(replies.is_empty(), "the create was refused: {replies:?}");
        raw.tick(1);
        raw.view(self.peer).number
    }

    fn join(&mut self, raw: &mut Raw, number: u32) -> Vec<Vec<u8>> {
        self.join_with(raw, number, vec![])
    }

    fn join_with(&mut self, raw: &mut Raw, number: u32, bytes: Vec<u8>) -> Vec<Vec<u8>> {
        let profile = format!("{}", self.peer).into_bytes();
        self.ask(raw, RoomOp::Join { number, profile, bytes })
    }

    fn keepalive(&mut self, raw: &mut Raw) -> Vec<Vec<u8>> {
        let acked = raw.views.get(&self.peer).map_or(0, |view| view.revision);
        self.ask(raw, RoomOp::Keepalive { acked })
    }

    fn list(&mut self, raw: &mut Raw, page: u16) -> (u16, Vec<ListEntry>) {
        let replies = self.ask(raw, RoomOp::List { page });
        let (_, at, total, entries) = protocol::decode_room_list(&replies[0]).expect("a list");
        assert_eq!(at, page);
        (total, entries)
    }
}

/// The reason of the room denial among the replies, if there is one.
fn denial(replies: &[Vec<u8>]) -> Option<u8> {
    replies
        .iter()
        .find_map(|reply| protocol::decode_room_denied(reply))
        .map(|(_, _, reason, _)| reason)
}

fn retry_seconds(replies: &[Vec<u8>]) -> u8 {
    replies
        .iter()
        .find_map(|reply| protocol::decode_room_denied(reply))
        .map(|(_, _, _, retry)| retry)
        .unwrap()
}

// ---------------------------------------------------------------------------------------------
// Net: real clients over a link with a delay.
// ---------------------------------------------------------------------------------------------

struct Player {
    lobby: LobbyClient,
    race: Option<ClientCore<Arena>>,
    race_no: u8,
    /// Make and drop the race client as the room says, as a game would.
    auto: bool,
    race_profile: Vec<u8>,
}

/// Small deterministic generator, so a failing run can be repeated.
struct Rng(u64);

impl Rng {
    fn next(&mut self) -> f32 {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 7;
        self.0 ^= self.0 << 17;
        (self.0 >> 40) as f32 / (1u64 << 24) as f32
    }
}

struct Net {
    server: RoomServer<usize, DemoGame>,
    players: Vec<Player>,
    /// One-way delay in ticks.
    delay: u32,
    /// Shares of the datagrams lost and arriving twice, both ways; a copy arrives a tick later
    /// than the original, so copies also overtake later datagrams.
    loss: f32,
    duplication: f32,
    rng: Rng,
    now: u32,
    to_server: Vec<(u32, usize, Vec<u8>)>,
    to_client: Vec<(u32, usize, Vec<u8>)>,
    /// The hash of each race's world at each tick, by room number.
    truth: HashMap<(u32, u32), u32>,
}

fn idle(_: usize, _: u32) -> Input {
    Input::default()
}

/// Runs around, into the crates and the balls, jumping now and then.
fn busy(client: usize, tick: u32) -> Input {
    let phase = (tick / 50 + client as u32 * 3) % 6;
    let (move_x, move_z) = [(0, -127), (90, -90), (-127, 0), (0, -127), (127, 40), (-60, 127)][phase as usize];
    Input {
        move_x,
        move_z,
        buttons: if tick % 70 < 4 { BUTTON_JUMP } else { 0 },
    }
}

impl Net {
    fn new(players: usize, delay: u32) -> Self {
        Self::with(players, delay, RoomLimits::default())
    }

    fn with(players: usize, delay: u32, limits: RoomLimits) -> Self {
        let mut net = Self {
            server: demo_server(limits, 7),
            players: Vec::new(),
            delay,
            loss: 0.0,
            duplication: 0.0,
            rng: Rng(0x9E37_79B9_7F4A_7C15),
            now: 0,
            to_server: Vec::new(),
            to_client: Vec::new(),
            truth: HashMap::new(),
        };
        for _ in 0..players {
            net.add_player();
        }
        net
    }

    /// A link that loses a tenth of the datagrams both ways and delivers another tenth twice.
    fn lossy(players: usize, delay: u32) -> Self {
        let mut net = Self::new(players, delay);
        net.loss = 0.1;
        net.duplication = 0.1;
        net
    }

    /// Arrival ticks of one datagram sent now: none if lost, two if duplicated.
    fn arrivals(&mut self) -> Vec<u32> {
        if self.rng.next() < self.loss {
            return Vec::new();
        }
        let at = self.now + self.delay;
        if self.rng.next() < self.duplication {
            vec![at, at + 1]
        } else {
            vec![at]
        }
    }

    fn add_player(&mut self) -> usize {
        let index = self.players.len();
        self.players.push(Player {
            lobby: LobbyClient::new(0x5EED + index as u64 * 7919),
            race: None,
            race_no: 0,
            auto: true,
            race_profile: Vec::new(),
        });
        index
    }

    fn room(&self, player: usize) -> &RoomView {
        self.players[player].lobby.room().expect("in a room")
    }

    fn me(&self, player: usize) -> &protocol::LobbyMember {
        let room = self.room(player);
        room.members.iter().find(|member| member.index == room.you).unwrap()
    }

    /// Whether the room says this player races now.
    fn in_race(&self, player: usize) -> bool {
        self.players[player].lobby.room().is_some_and(|room| {
            room.phase == protocol::PHASE_RACING
                && room
                    .members
                    .iter()
                    .any(|member| member.index == room.you && member.in_race)
        })
    }

    fn race_connected(&self, player: usize) -> bool {
        self.players[player]
            .race
            .as_ref()
            .is_some_and(|race| race.state() == ClientState::Connected && race.confirmed_world().is_some())
    }

    fn step(&mut self, input: &dyn Fn(usize, u32) -> Input) {
        self.now += 1;
        let now = self.now;
        let mut out = Vec::new();
        let (due, later): (Vec<_>, Vec<_>) = std::mem::take(&mut self.to_server)
            .into_iter()
            .partition(|packet| packet.0 <= now);
        self.to_server = later;
        for (_, from, bytes) in due {
            self.server
                .handle_packet(from, false, &bytes, &mut |to, bytes| out.push((*to, bytes.to_vec())));
        }
        self.server.tick(&mut |to, bytes| out.push((*to, bytes.to_vec())));
        for number in self.server.room_numbers() {
            if let Some(core) = self.server.race(number) {
                self.truth
                    .insert((number, core.world().tick()), core.world().sync_hash());
            }
        }
        for (to, bytes) in out {
            for at in self.arrivals() {
                self.to_client.push((at, to, bytes.clone()));
            }
        }

        let (due, later): (Vec<_>, Vec<_>) = std::mem::take(&mut self.to_client)
            .into_iter()
            .partition(|packet| packet.0 <= now);
        self.to_client = later;
        for (_, to, bytes) in due {
            if let Some(player) = self.players.get_mut(to)
                && !player.lobby.receive(&bytes)
                && let Some(race) = player.race.as_mut()
            {
                race.receive(&bytes);
            }
        }

        let mut sends = Vec::new();
        for (peer, player) in self.players.iter_mut().enumerate() {
            player.lobby.update(TICK_DT);
            if player.auto {
                let wanted = player
                    .lobby
                    .room()
                    .filter(|room| {
                        room.phase == protocol::PHASE_RACING
                            && room
                                .members
                                .iter()
                                .any(|member| member.index == room.you && member.in_race)
                    })
                    .map(|room| room.race_no);
                match wanted {
                    Some(race_no) if player.race.is_none() || player.race_no != race_no => {
                        let mut race = ClientCore::new(Arena::new());
                        race.set_profile(&player.race_profile);
                        race.connect(0xACE0_0000 | (peer as u32) << 8 | race_no as u32);
                        player.race = Some(race);
                        player.race_no = race_no;
                    }
                    None => {
                        if let Some(mut race) = player.race.take() {
                            race.disconnect();
                            while let Some(bytes) = race.poll_send() {
                                sends.push((peer, bytes));
                            }
                        }
                    }
                    _ => {}
                }
            }
            if let Some(race) = player.race.as_mut() {
                race.set_input(input(peer, now));
                race.update(TICK_DT);
                while let Some(bytes) = race.poll_send() {
                    sends.push((peer, bytes));
                }
            }
            while let Some(bytes) = player.lobby.poll_send() {
                sends.push((peer, bytes.to_vec()));
            }
        }
        for (peer, bytes) in sends {
            for at in self.arrivals() {
                self.to_server.push((at, peer, bytes.clone()));
            }
        }
    }

    fn run(&mut self, ticks: u32) {
        for _ in 0..ticks {
            self.step(&idle);
        }
    }

    /// Runs until `done`, failing after `most` ticks. Returns the ticks it took.
    fn run_until(&mut self, most: u32, what: &str, done: impl Fn(&Net) -> bool) -> u32 {
        for ticks in 0..most {
            if done(self) {
                return ticks;
            }
            self.step(&idle);
        }
        panic!("not in {most} ticks: {what}");
    }

    fn assert_in_sync(&self, player: usize) {
        let world = self.players[player]
            .race
            .as_ref()
            .and_then(|race| race.confirmed_world())
            .expect("the player has a race world");
        let number = self.room(player).number;
        let truth = self
            .truth
            .get(&(number, world.tick()))
            .expect("the race was at that tick");
        assert_eq!(
            world.sync_hash(),
            *truth,
            "player {player} differs from its race at tick {}",
            world.tick()
        );
    }

    /// Players 0 and 1 in a room of `max` (0 makes it), ready, in a race, connected to it.
    fn two_racing(&mut self, max: u8) -> u32 {
        self.players[0].lobby.create(false, max, &[], b"Ann", &[]);
        self.run_until(120, "the room is made", |net| {
            net.players[0].lobby.state() == LobbyState::InRoom
        });
        let number = self.room(0).number;
        self.players[1].lobby.join(number, b"Bob", &[]);
        self.run_until(120, "the second joins", |net| {
            net.players[1].lobby.state() == LobbyState::InRoom
        });
        self.players[0].lobby.set_ready(true);
        self.players[1].lobby.set_ready(true);
        self.run_until(900, "both race", |net| net.race_connected(0) && net.race_connected(1));
        number
    }
}

// ---------------------------------------------------------------------------------------------
// Making, finding and joining rooms.
// ---------------------------------------------------------------------------------------------

#[test]
fn a_room_is_made_and_joined_by_its_number() {
    room_is_made_and_joined(Net::new(2, 2));
}

#[test]
fn a_room_is_made_and_joined_over_a_lossy_link() {
    room_is_made_and_joined(Net::lossy(2, 4));
}

fn room_is_made_and_joined(mut net: Net) {
    net.players[0].lobby.create(false, 4, &[], b"Ann", &[]);
    net.run_until(120, "the room is made", |net| {
        net.players[0].lobby.state() == LobbyState::InRoom
    });
    let number = net.room(0).number;
    assert!((100_000..=999_999).contains(&number), "{number}");
    net.players[1].lobby.join(number, b"Bob", &[]);
    net.run_until(120, "both see both", |net| {
        (0..2).all(|player| {
            net.players[player].lobby.pending() == 0
                && net.players[player]
                    .lobby
                    .room()
                    .is_some_and(|room| room.members.len() == 2)
        })
    });
    for player in 0..2 {
        assert_eq!(net.players[player].lobby.state(), LobbyState::InRoom);
        let room = net.room(player);
        assert_eq!((room.number, room.members.len(), room.max), (number, 2, 4));
        let owner = room.members.iter().find(|member| member.owner).unwrap();
        assert_eq!(owner.profile, b"Ann");
        assert_eq!(room.owner, owner.index);
    }
    assert_ne!(net.room(0).you, net.room(1).you);
    assert_eq!(net.players[0].lobby.pending() + net.players[1].lobby.pending(), 0);
}

#[test]
fn a_private_room_is_not_listed_and_a_public_one_is() {
    let mut raw = Raw::new();
    let private = Hand::new(&mut raw, 1).create(&mut raw, false, 4);
    let public = Hand::new(&mut raw, 2).create(&mut raw, true, 4);
    assert_ne!(private, public);
    let mut asker = Hand::new(&mut raw, 3);
    let (total, entries) = asker.list(&mut raw, 0);
    assert_eq!((total, entries.len()), (1, 1));
    assert_eq!(entries[0].number, public);
    assert_eq!((entries[0].members, entries[0].max, entries[0].phase), (1, 4, 0));
    assert_eq!(entries[0].listing, b"2");

    // Twenty public rooms: a page of fifteen and one of five, in number order.
    let mut raw = Raw::new();
    for peer in 10..30 {
        Hand::new(&mut raw, peer).create(&mut raw, true, 2);
    }
    let mut asker = Hand::new(&mut raw, 3);
    let (total, first) = asker.list(&mut raw, 0);
    let (_, second) = asker.list(&mut raw, 1);
    let (_, third) = asker.list(&mut raw, 2);
    assert_eq!((total, first.len(), second.len(), third.len()), (20, 15, 5, 0));
    let numbers: Vec<u32> = first.iter().chain(&second).map(|entry| entry.number).collect();
    assert!(numbers.windows(2).all(|pair| pair[0] < pair[1]));
    assert_eq!(numbers, raw.server.room_numbers());
}

#[test]
fn the_catalogue_is_fetched_once() {
    let mut net = Net::new(1, 3);
    net.players[0].lobby.request_catalog();
    net.run_until(60, "the catalogue", |net| net.players[0].lobby.catalog().is_some());
    assert_eq!(net.players[0].lobby.catalog(), Some(&b"the arena"[..]));
}

#[test]
fn every_answer_to_a_non_member_is_no_larger_than_what_it_sent() {
    let mut raw = Raw::new();
    let number = Hand::new(&mut raw, 1).create(&mut raw, false, 4);
    let check = |raw: &mut Raw, peer: usize, verified: bool, data: &[u8]| {
        let replies = raw.send(peer, verified, data);
        for reply in &replies {
            assert!(
                reply.len() <= data.len(),
                "{} bytes answered with {} (type {:#x})",
                data.len(),
                reply.len(),
                reply[0]
            );
        }
        replies
    };
    let ops = [
        RoomOp::Create {
            public: true,
            max: 4,
            settings: vec![],
            profile: vec![],
            bytes: vec![],
        },
        RoomOp::Join {
            number,
            profile: vec![],
            bytes: vec![],
        },
        RoomOp::Leave,
        RoomOp::Ready(true),
        RoomOp::Profile(vec![1]),
        RoomOp::MemberBytes(vec![1]),
        RoomOp::Settings {
            public: true,
            max: 4,
            settings: vec![],
        },
        RoomOp::Keepalive { acked: 0 },
        RoomOp::List { page: 0 },
        RoomOp::Catalog,
        RoomOp::Kick(0),
    ];

    // Without the token, every request gets the 9-byte challenge and nothing else.
    let stranger = Hand::unproven(50);
    for op in &ops {
        let replies = check(&mut raw, 50, false, &stranger.request(1, op));
        assert_eq!(replies.len(), 1);
        assert_eq!((replies[0][0], replies[0].len()), (protocol::ROOM_CHALLENGE, 9));
    }
    // Another version: the frozen 9-byte denial.
    let mut old = stranger.request(1, &RoomOp::Leave);
    old[5] = protocol::VERSION + 1;
    let replies = check(&mut raw, 50, false, &old);
    assert_eq!(denial(&replies), Some(protocol::ROOM_VERSION));
    assert_eq!(replies[0].len(), 9);
    // Cut short: nothing at all.
    let leave = stranger.request(1, &RoomOp::Leave);
    for length in [6, 10, 16] {
        assert!(check(&mut raw, 50, false, &leave[..length]).is_empty());
    }
    assert_eq!(raw.server.stats().sessions, 1, "an unproven address made a session");

    // Proven by the token, and by the transport.
    for (peer, verified) in [(51, false), (52, true)] {
        let mut hand = if verified {
            Hand::unproven(peer)
        } else {
            Hand::new(&mut raw, peer)
        };
        let list = hand.request(0, &RoomOp::List { page: 0 });
        assert!(
            check(&mut raw, peer, verified, &list[..40]).is_empty(),
            "a short list was answered"
        );
        let catalog = hand.request(0, &RoomOp::Catalog);
        assert!(check(&mut raw, peer, verified, &catalog[..40]).is_empty());
        assert_eq!(check(&mut raw, peer, verified, &list)[0][0], protocol::ROOM_LIST);
        assert_eq!(check(&mut raw, peer, verified, &catalog)[0][0], protocol::ROOM_CATALOG);
        // No session yet: a keep-alive is told it is in no room.
        let keepalive = hand.request(0, &RoomOp::Keepalive { acked: 0 });
        assert_eq!(check(&mut raw, peer, verified, &keepalive)[0].len(), 7);
        // A wrong number: 9 bytes.
        let join = hand.next(&RoomOp::Join {
            number: raw.absent(),
            profile: vec![],
            bytes: vec![],
        });
        let replies = check(&mut raw, peer, verified, &join);
        assert_eq!((denial(&replies), replies[0].len()), (Some(protocol::ROOM_NO_ROOM), 9));
        // Roomless: a leave, any in-room request and a keep-alive get the 7-byte room-left.
        for op in [RoomOp::Leave, RoomOp::Ready(true), RoomOp::Keepalive { acked: 0 }] {
            let data = hand.next(&op);
            let replies = check(&mut raw, peer, verified, &data);
            assert_eq!((replies[0][0], replies[0].len()), (protocol::ROOM_LEFT, 7));
        }
        // The server's announcement.
        let mut query = Vec::new();
        protocol::encode_query(&mut query, 99);
        let replies = check(&mut raw, peer, verified, &query);
        let said = protocol::decode_announcement(&replies[0]).unwrap();
        assert_eq!(
            (said.version, said.players, said.max_players),
            (protocol::VERSION, 1, 1)
        );
        // A race hello from somebody in no race: 6 bytes.
        let mut hello = Vec::new();
        protocol::encode_hello(&mut hello, 5, Arena::new().fingerprint(), b"me");
        let replies = check(&mut raw, peer, verified, &hello);
        assert_eq!(replies[0], [protocol::DENIED, 5, 0, 0, 0, protocol::DENIED_NOT_INVITED]);
    }
}

// ---------------------------------------------------------------------------------------------
// Rate limits.
// ---------------------------------------------------------------------------------------------

#[test]
fn wrong_numbers_are_limited_per_key_and_only_when_proven() {
    let mut raw = Raw::new();
    let private = Hand::new(&mut raw, 1).create(&mut raw, false, 8);
    let public = Hand::new(&mut raw, 2).create(&mut raw, true, 8);
    let absent = raw.absent();
    let join = |number| RoomOp::Join {
        number,
        profile: vec![],
        bytes: vec![],
    };

    // Unproven requests are never counted.
    let unproven = Hand::unproven(3);
    for seq in 1..=10 {
        raw.send(3, false, &unproven.request(seq, &join(absent)));
    }
    assert_eq!(raw.server.misses_of(3), 0);

    let mut guesser = Hand::new(&mut raw, 3);
    for _ in 0..5 {
        assert_eq!(denial(&guesser.join(&mut raw, absent)), Some(protocol::ROOM_NO_ROOM));
    }
    assert_eq!(raw.server.misses_of(3), 5);
    // Limited: a private number and an absent one get the same answer.
    let replies = guesser.join(&mut raw, private);
    assert_eq!(denial(&replies), Some(protocol::ROOM_RATE_LIMITED));
    assert!((1..=60).contains(&retry_seconds(&replies)));
    assert_eq!(
        denial(&guesser.join(&mut raw, absent)),
        Some(protocol::ROOM_RATE_LIMITED)
    );
    // A public room's number is listed anyway: it still joins.
    assert!(guesser.join(&mut raw, public).is_empty());
    raw.tick(1);
    assert_eq!(raw.view(3).number, public);
    // Another address is not affected.
    assert!(Hand::new(&mut raw, 4).join(&mut raw, private).is_empty());

    // One wrong join sent eleven times is one miss, and the same answer each time.
    let mut typo = Hand::new(&mut raw, 5);
    let packet = typo.next(&join(absent));
    for _ in 0..11 {
        assert_eq!(denial(&raw.send(5, false, &packet)), Some(protocol::ROOM_NO_ROOM));
    }
    assert_eq!(raw.server.misses_of(5), 1);
}

#[test]
fn two_typos_over_a_slow_link_are_two_misses() {
    // 300 ms each way: every join is sent several times before its answer arrives.
    let mut net = Net::new(1, 18);
    for (attempt, number) in [100_000u32, 100_001].into_iter().enumerate() {
        net.players[0].lobby.join(number, b"me", &[]);
        net.run_until(200, "the denial", |net| {
            net.players[0].lobby.state() == LobbyState::Denied
        });
        assert_eq!(net.players[0].lobby.denied().0, protocol::ROOM_NO_ROOM);
        assert_eq!(net.server.misses_of(0), attempt as u8 + 1);
    }
    net.run(120);
    assert_eq!(net.server.misses_of(0), 2);
}

#[test]
fn a_limited_key_on_an_otherwise_empty_server_is_free_after_the_window() {
    let mut raw = Raw::new();
    let mut guesser = Hand::new(&mut raw, 3);
    for _ in 0..5 {
        guesser.join(&mut raw, 100_000);
    }
    assert_eq!(
        denial(&guesser.join(&mut raw, 100_000)),
        Some(protocol::ROOM_RATE_LIMITED)
    );
    raw.tick(SESSION_TIMEOUT + 2);
    assert_eq!(raw.server.stats().sessions, 0);
    assert!(raw.server.is_active(), "the window would stand still");
    raw.tick(MISS_WINDOW);
    assert_eq!(raw.server.misses_of(3), 0);
    assert!(!raw.server.is_active());
    let private = Hand::new(&mut raw, 1).create(&mut raw, false, 4);
    assert!(guesser.join(&mut raw, private).is_empty());
}

#[test]
fn the_server_wide_miss_budget_limits_repeat_offenders_not_newcomers() {
    let mut raw = Raw::new();
    let private = Hand::new(&mut raw, 1).create(&mut raw, false, 8);
    let absent = raw.absent();
    let mut repeat = Hand::new(&mut raw, 2);
    assert_eq!(denial(&repeat.join(&mut raw, absent)), Some(protocol::ROOM_NO_ROOM));
    // Sixty addresses with five misses each spend the budget of 300.
    for peer in 100..160 {
        let mut hand = Hand::new(&mut raw, peer);
        for _ in 0..5 {
            hand.join(&mut raw, absent);
        }
    }
    // One miss is now enough to be limited...
    assert_eq!(
        denial(&repeat.join(&mut raw, private)),
        Some(protocol::ROOM_RATE_LIMITED)
    );
    // ...but an address with none still gets its lookups.
    assert!(Hand::new(&mut raw, 3).join(&mut raw, private).is_empty());
    let mut newcomer = Hand::new(&mut raw, 4);
    assert_eq!(denial(&newcomer.join(&mut raw, absent)), Some(protocol::ROOM_NO_ROOM));
}

#[test]
fn a_full_miss_map_evicts_instead_of_limiting() {
    let limits = RoomLimits {
        max_sessions: 10_000,
        ..RoomLimits::default()
    };
    let mut raw = Raw::with(limits, 1);
    let private = Hand::new(&mut raw, 1).create(&mut raw, false, 8);
    let absent = raw.absent();
    Hand::new(&mut raw, 10_000).join(&mut raw, absent);
    raw.tick(1);
    for peer in 10_001..10_000 + 4096 {
        Hand::new(&mut raw, peer).join(&mut raw, absent);
    }
    assert_eq!(raw.server.misses_of(10_000), 1);
    // The map is full; a new address is still looked up and counted, and the oldest one-off typo
    // is forgotten to make room.
    let mut late = Hand::new(&mut raw, 20_000);
    assert_eq!(denial(&late.join(&mut raw, absent)), Some(protocol::ROOM_NO_ROOM));
    assert_eq!(raw.server.misses_of(20_000), 1);
    assert_eq!(raw.server.misses_of(10_000), 0);
    assert!(Hand::new(&mut raw, 20_001).join(&mut raw, private).is_empty());
}

#[test]
fn creating_is_throttled_per_key() {
    let mut raw = Raw::new();
    let mut maker = Hand::new(&mut raw, 1);
    let cycles = 10_000u64;
    let mut made = 0;
    for _ in 0..cycles {
        let op = maker.create_op(false, 4);
        let replies = maker.ask(&mut raw, op);
        if replies.is_empty() {
            made += 1;
        } else {
            assert_eq!(denial(&replies), Some(protocol::ROOM_RATE_LIMITED));
        }
        raw.tick(6);
        maker.ask(&mut raw, RoomOp::Leave);
        raw.tick(6);
    }
    // A burst of four, then one every ten seconds.
    let most = 4 + cycles * 12 / 600 + 1;
    assert!((4..=most).contains(&made), "{made} rooms made");
    // Another address is not affected.
    Hand::new(&mut raw, 2).create(&mut raw, false, 4);

    // However many rooms come and go, the numbers held back stay capped.
    for peer in 1000..2100 {
        let mut hand = Hand::new(&mut raw, peer);
        for _ in 0..4 {
            let op = hand.create_op(false, 4);
            assert!(hand.ask(&mut raw, op).is_empty());
            hand.ask(&mut raw, RoomOp::Leave);
        }
    }
    assert_eq!(raw.server.quarantined(), 4096);
}

#[test]
fn a_flood_of_ops_is_bounded() {
    let mut raw = Raw::new();
    let mut owner = Hand::new(&mut raw, 1);
    let number = owner.create(&mut raw, false, 4);
    let mut flooder = Hand::new(&mut raw, 2);
    flooder.join(&mut raw, number);
    raw.tick(120);
    let before = raw.states.clone();
    let first = flooder.seq;
    for toggle in 0..1000 {
        flooder.ask(&mut raw, RoomOp::Ready(toggle % 2 == 0));
    }
    raw.tick(60);
    for peer in [1, 2] {
        let sent = raw.states[&peer] - before[&peer];
        assert!(sent <= 11, "{sent} room states to {peer} in a second");
    }
    assert_eq!(raw.applied[&2].wrapping_sub(first), 10, "requests handled");
}

// ---------------------------------------------------------------------------------------------
// Sessions and copies.
// ---------------------------------------------------------------------------------------------

#[test]
fn a_duplicated_denied_join_counts_once() {
    let mut raw = Raw::new();
    let absent = raw.absent();
    let mut hand = Hand::new(&mut raw, 2);
    let join = hand.next(&RoomOp::Join {
        number: absent,
        profile: vec![],
        bytes: vec![],
    });
    let first = raw.send(2, false, &join);
    for _ in 0..3 {
        assert_eq!(raw.send(2, false, &join), first);
    }
    assert_eq!(raw.server.misses_of(2), 1);
}

#[test]
fn a_join_copy_after_leave_does_not_rejoin() {
    let mut raw = Raw::new();
    let number = Hand::new(&mut raw, 1).create(&mut raw, false, 4);
    let mut hand = Hand::new(&mut raw, 2);
    let join = hand.next(&RoomOp::Join {
        number,
        profile: vec![],
        bytes: vec![],
    });
    assert!(raw.send(2, false, &join).is_empty());
    raw.tick(10);
    assert_eq!(raw.view(1).members.len(), 2);
    let left = hand.ask(&mut raw, RoomOp::Leave);
    assert_eq!(left[0][0], protocol::ROOM_LEFT);
    // A copy of the join that was delayed in the network.
    assert_eq!(raw.send(2, false, &join)[0][0], protocol::ROOM_LEFT);
    raw.tick(10);
    assert_eq!(raw.view(1).members.len(), 1);

    // Likewise a copy of a create.
    let create = hand.next(&hand.create_op(false, 4));
    assert!(raw.send(2, false, &create).is_empty());
    assert_eq!(raw.server.room_numbers().len(), 2);
    hand.ask(&mut raw, RoomOp::Leave);
    assert_eq!(raw.server.room_numbers().len(), 1);
    assert_eq!(raw.send(2, false, &create)[0][0], protocol::ROOM_LEFT);
    assert_eq!(raw.server.room_numbers().len(), 1);
}

#[test]
fn a_farewell_while_joining_another_room_leaves_the_old_one_at_once() {
    let mut net = Net::new(3, 2);
    net.players[0].lobby.create(false, 4, &[], b"Ann", &[]);
    net.players[2].lobby.create(false, 4, &[], b"Cid", &[]);
    net.run_until(60, "the rooms", |net| {
        net.players[0].lobby.state() == LobbyState::InRoom && net.players[2].lobby.state() == LobbyState::InRoom
    });
    let (first, second) = (net.room(0).number, net.room(2).number);
    net.players[1].lobby.join(first, b"Bob", &[]);
    net.run_until(60, "the join", |net| net.room(0).members.len() == 2);

    // Bob starts for the other room and quits before that join reaches the server: the join is
    // lost, and the farewell, sent three times, carries the join's new nonce.
    net.players[1].lobby.join(second, b"Bob", &[]);
    net.players[1].lobby.update(0.0);
    let join = net.players[1].lobby.poll_send().unwrap().to_vec();
    assert_eq!(protocol::decode_room_header(&join).unwrap().op, protocol::OP_JOIN);
    let farewell = net.players[1].lobby.farewell().unwrap();
    for _ in 0..3 {
        net.to_server.push((net.now + 1, 1, farewell.clone()));
    }
    net.run_until(10, "the owner sees Bob gone", |net| net.room(0).members.len() == 1);
    assert_eq!(net.server.stats().members, 2);

    // The join, arriving after all, finds the membership over and joins nothing.
    net.to_server.push((net.now + 1, 1, join));
    net.run(30);
    assert_eq!(net.room(2).members.len(), 1);
    assert_eq!(net.server.stats().members, 2);
    assert_eq!(net.players[1].lobby.state(), LobbyState::Left);
}

#[test]
fn a_stale_nonce_keepalive_does_not_remove_the_current_member() {
    let mut raw = Raw::new();
    let number = Hand::new(&mut raw, 1).create(&mut raw, false, 4);
    let mut hand = Hand::new(&mut raw, 2);
    hand.join(&mut raw, number);
    let old_keepalive = hand.next(&RoomOp::Keepalive { acked: 0 });
    let old_leave = hand.request(hand.seq + 5, &RoomOp::Leave);
    // The same address joins again (the game restarted, say): a new membership.
    hand.join(&mut raw, number);
    raw.tick(1);
    assert!(raw.send(2, false, &old_keepalive).is_empty());
    assert!(raw.send(2, false, &old_leave).is_empty());
    raw.tick(10);
    assert_eq!(raw.view(1).members.len(), 2);
    assert_eq!(raw.view(2).members.len(), 2);
}

#[test]
fn numbers_and_dice_come_from_independent_keys() {
    // Four rooms, each with a race (and so a draw of the dice) when `race`, then two more rooms.
    fn run(seed: u64, race: bool) -> (Vec<u32>, Vec<u64>) {
        let mut raw = Raw::with(RoomLimits::default(), seed);
        let mut numbers = Vec::new();
        for room in 0..4 {
            let mut owner = Hand::new(&mut raw, 10 + 2 * room);
            let number = owner.create(&mut raw, false, 2);
            numbers.push(number);
            if race {
                let mut other = Hand::new(&mut raw, 11 + 2 * room);
                other.join(&mut raw, number);
                owner.ask(&mut raw, RoomOp::Ready(true));
                other.ask(&mut raw, RoomOp::Ready(true));
                raw.tick(1);
                assert!(raw.server.race(number).is_some());
            }
        }
        for peer in [3, 4] {
            numbers.push(Hand::new(&mut raw, peer).create(&mut raw, false, 2));
        }
        (numbers, raw.server.game().dice.clone())
    }
    let (plain, no_dice) = run(1, false);
    let (raced, dice) = run(1, true);
    let (again, same_dice) = run(1, true);
    let (other, other_dice) = run(2, true);
    assert!(no_dice.is_empty());
    assert_eq!(dice.len(), 4);
    assert_eq!(plain, raced, "drawing the dice moved the numbers");
    assert_eq!((&raced, &dice), (&again, &same_dice), "a seed gives the same draws");
    assert_ne!(plain, other);
    assert_ne!(dice, other_dice);
    // The dice are not the numbers' draws: no die, read as a room number, is a number given out,
    // which it would be (die n = draw n) if both came from one stream. So the dice every racer
    // sees in its world say nothing of any room's number, private ones included.
    for (seed, numbers, dice) in [(1, &plain, &dice), (2, &other, &other_dice)] {
        for die in dice {
            let as_number = protocol::ROOM_FIRST + (die % 900_000) as u32;
            assert!(
                !numbers.contains(&as_number),
                "seed {seed}: a die is room number {as_number}"
            );
        }
    }
}

#[test]
fn a_room_made_private_gets_a_new_number() {
    let mut net = Net::new(3, 2);
    net.players[0].lobby.create(true, 4, &[], b"Ann", &[]);
    net.run(30);
    let old = net.room(0).number;
    net.players[1].lobby.join(old, b"Bob", &[]);
    net.players[2].lobby.request_list(0);
    net.run(70);
    assert_eq!(net.players[2].lobby.list().1, 1);

    net.players[0].lobby.set_settings(false, 4, &[]);
    net.run(70);
    let new = net.room(0).number;
    assert_ne!(new, old);
    assert_eq!(net.room(1).number, new);
    assert!(!net.room(1).public);
    assert_eq!(net.players[2].lobby.list().1, 0, "a private room is still listed");

    net.players[2].lobby.join(old, b"Cid", &[]);
    net.run_until(60, "the denial", |net| {
        net.players[2].lobby.state() == LobbyState::Denied
    });
    assert_eq!(net.players[2].lobby.denied().0, protocol::ROOM_NO_ROOM);
    net.players[2].lobby.join(new, b"Cid", &[]);
    net.run_until(60, "the join", |net| net.players[2].lobby.state() == LobbyState::InRoom);
}

// ---------------------------------------------------------------------------------------------
// Starting.
// ---------------------------------------------------------------------------------------------

/// Two members of a new room of `max`, both ready.
fn ready_pair(raw: &mut Raw, max: u8) -> (Hand, Hand, u32) {
    let mut owner = Hand::new(raw, 1);
    let number = owner.create(raw, false, max);
    let mut other = Hand::new(raw, 2);
    other.join(raw, number);
    // Past the six ticks between room states, so the next change is sent at once.
    raw.tick(10);
    owner.ask(raw, RoomOp::Ready(true));
    other.ask(raw, RoomOp::Ready(true));
    (owner, other, number)
}

#[test]
fn all_ready_in_a_full_room_starts_at_once() {
    let mut raw = Raw::new();
    let mut owner = Hand::new(&mut raw, 1);
    let number = owner.create(&mut raw, false, 2);
    let mut other = Hand::new(&mut raw, 2);
    other.join(&mut raw, number);
    owner.ask(&mut raw, RoomOp::Ready(true));
    raw.tick(10);
    assert!(raw.server.race(number).is_none());
    assert_eq!(raw.view(2).phase, protocol::PHASE_LOBBY);
    other.ask(&mut raw, RoomOp::Ready(true));
    raw.tick(1);
    assert!(raw.server.race(number).is_some());
    let view = raw.view(2);
    assert_eq!(
        (view.phase, view.race_no, view.race.as_slice()),
        (protocol::PHASE_RACING, 1, &[7u8][..])
    );
    assert!(view.members.iter().all(|member| member.in_race));
}

#[test]
fn all_ready_in_a_room_with_space_counts_down_then_starts() {
    let mut raw = Raw::new();
    let (_, _, number) = ready_pair(&mut raw, 4);
    raw.tick(1);
    let view = raw.view(2);
    assert_eq!((view.phase, view.countdown_ticks), (protocol::PHASE_COUNTDOWN, 300));
    let mut ticks = 0;
    while raw.server.race(number).is_none() {
        raw.tick(1);
        ticks += 1;
        assert!(ticks <= 400);
    }
    assert_eq!(ticks, 300);
}

#[test]
fn unready_or_a_newcomer_stops_the_countdown() {
    let mut raw = Raw::new();
    let (mut owner, _, number) = ready_pair(&mut raw, 4);
    raw.tick(1);
    assert_eq!(raw.view(2).phase, protocol::PHASE_COUNTDOWN);
    raw.tick(100);
    owner.ask(&mut raw, RoomOp::Ready(false));
    raw.tick(1);
    assert_eq!(raw.view(2).phase, protocol::PHASE_LOBBY);
    raw.tick(10);
    // Ready again: a whole new countdown.
    owner.ask(&mut raw, RoomOp::Ready(true));
    raw.tick(1);
    assert_eq!(
        (raw.view(2).phase, raw.view(2).countdown_ticks),
        (protocol::PHASE_COUNTDOWN, 300)
    );

    // A newcomer, not ready, stops it; when it leaves, the countdown resumes where it was.
    raw.tick(100);
    let mut newcomer = Hand::new(&mut raw, 3);
    newcomer.join(&mut raw, number);
    raw.tick(1);
    assert_eq!(raw.view(2).phase, protocol::PHASE_LOBBY);
    newcomer.ask(&mut raw, RoomOp::Leave);
    raw.tick(6);
    let view = raw.view(2);
    assert_eq!(view.phase, protocol::PHASE_COUNTDOWN);
    assert!((180..=200).contains(&view.countdown_ticks), "{}", view.countdown_ticks);

    // Coming and going cannot hold the room for ever: each resumption starts from what was
    // left, and never from less than two seconds.
    let mut last = view.countdown_ticks;
    for _ in 0..6 {
        raw.tick(30);
        newcomer.join(&mut raw, number);
        raw.tick(6);
        assert_eq!(raw.view(2).phase, protocol::PHASE_LOBBY);
        newcomer.ask(&mut raw, RoomOp::Leave);
        raw.tick(6);
        let left = raw.view(2).countdown_ticks;
        assert_eq!(raw.view(2).phase, protocol::PHASE_COUNTDOWN);
        // Read up to five ticks after it resumed.
        assert!(left <= last + 6 && left + 6 >= 120, "{left} after {last}");
        last = left;
    }
    assert!((114..=120).contains(&last), "{last}");
    raw.tick(120);
    assert!(raw.server.race(number).is_some());
}

#[test]
fn starts_beyond_max_races_wait_for_a_free_core() {
    let limits = RoomLimits {
        max_races: 1,
        ..RoomLimits::default()
    };
    let mut raw = Raw::with(limits, 1);
    let (_, _, first) = ready_pair(&mut raw, 2);
    raw.tick(1);
    assert!(raw.server.race(first).is_some());
    let mut third = Hand::new(&mut raw, 3);
    let second = third.create(&mut raw, false, 2);
    let mut fourth = Hand::new(&mut raw, 4);
    fourth.join(&mut raw, second);
    third.ask(&mut raw, RoomOp::Ready(true));
    fourth.ask(&mut raw, RoomOp::Ready(true));
    raw.tick(1);
    assert!(raw.server.race(second).is_none());
    let view = raw.view(4);
    assert_eq!(
        (view.phase, view.countdown_ticks),
        (protocol::PHASE_COUNTDOWN, 0),
        "not waiting"
    );
    assert_eq!(raw.server.stats().races, 1);

    raw.server.game().over.set(true);
    raw.tick(1);
    raw.server.game().over.set(false);
    assert!(raw.server.race(first).is_none());
    let mut waited = 0;
    while raw.server.race(second).is_none() {
        raw.tick(1);
        waited += 1;
        assert!(waited <= 60, "the waiting room did not start");
    }
    assert_eq!(raw.server.stats().races, 1);
}

// ---------------------------------------------------------------------------------------------
// Members.
// ---------------------------------------------------------------------------------------------

#[test]
fn the_owner_who_leaves_hands_the_room_to_the_next() {
    let mut raw = Raw::new();
    let mut owner = Hand::new(&mut raw, 1);
    let number = owner.create(&mut raw, false, 4);
    let mut second = Hand::new(&mut raw, 2);
    second.join(&mut raw, number);
    raw.tick(1);
    let mut third = Hand::new(&mut raw, 3);
    third.join(&mut raw, number);
    raw.tick(10);
    let next = raw.view(2).you;
    assert_eq!(owner.ask(&mut raw, RoomOp::Leave)[0][0], protocol::ROOM_LEFT);
    // Gone at once, not at the next tick.
    assert_eq!(raw.server.stats().members, 2);
    raw.tick(6);
    for peer in [2, 3] {
        let view = raw.view(peer);
        assert_eq!((view.members.len(), view.owner), (2, next));
        assert!(view.members.iter().any(|member| member.index == next && member.owner));
    }
    // The new owner can change the room; the other member cannot.
    let settings = RoomOp::Settings {
        public: false,
        max: 3,
        settings: vec![],
    };
    assert_eq!(
        denial(&third.ask(&mut raw, settings.clone())),
        Some(protocol::ROOM_NOT_OWNER)
    );
    assert!(second.ask(&mut raw, settings).is_empty());
    raw.tick(10);
    assert_eq!(raw.view(3).max, 3);
}

#[test]
fn the_last_one_out_closes_the_room() {
    let mut raw = Raw::new();
    let mut owner = Hand::new(&mut raw, 1);
    let number = owner.create(&mut raw, false, 4);
    let mut other = Hand::new(&mut raw, 2);
    other.join(&mut raw, number);
    other.ask(&mut raw, RoomOp::Leave);
    assert_eq!(raw.server.room_numbers(), vec![number]);
    owner.ask(&mut raw, RoomOp::Leave);
    assert!(raw.server.room_numbers().is_empty());
    assert_eq!(raw.server.quarantined(), 1);
    assert_eq!(denial(&other.join(&mut raw, number)), Some(protocol::ROOM_NO_ROOM));
    // The number is not given out again soon.
    for peer in 10..300 {
        let mut hand = Hand::new(&mut raw, peer);
        assert_ne!(hand.create(&mut raw, false, 2), number);
        hand.ask(&mut raw, RoomOp::Leave);
    }
}

#[test]
fn the_owner_can_kick_and_the_kicked_cannot_rejoin_for_a_while() {
    let mut raw = Raw::new();
    let mut owner = Hand::new(&mut raw, 1);
    let number = owner.create(&mut raw, false, 4);
    let mut kicked = Hand::new(&mut raw, 2);
    kicked.join(&mut raw, number);
    let mut other = Hand::new(&mut raw, 3);
    other.join(&mut raw, number);
    raw.tick(1);
    let target = raw.view(2).you;
    // Only the owner kicks, and not itself.
    assert_eq!(
        denial(&other.ask(&mut raw, RoomOp::Kick(target))),
        Some(protocol::ROOM_NOT_OWNER)
    );
    assert_eq!(
        denial(&owner.ask(&mut raw, RoomOp::Kick(0))),
        Some(protocol::ROOM_BAD_REQUEST)
    );
    assert!(owner.ask(&mut raw, RoomOp::Kick(target)).is_empty());
    assert_eq!(raw.left.get(&2), Some(&1), "the kicked member was not told");
    raw.tick(10);
    assert_eq!(raw.view(1).members.len(), 2);
    let replies = kicked.join(&mut raw, number);
    assert_eq!(denial(&replies), Some(protocol::ROOM_BANNED));
    assert_eq!(retry_seconds(&replies), 255);
    for _ in 0..BAN_TICKS / 600 {
        raw.tick(600);
        owner.keepalive(&mut raw);
        other.keepalive(&mut raw);
    }
    raw.tick(60);
    assert!(
        kicked.join(&mut raw, number).is_empty(),
        "still barred after five minutes"
    );
}

#[test]
fn a_silent_member_is_dropped_after_15_s_and_race_packets_do_not_keep_it() {
    let mut raw = Raw::new();
    let mut owner = Hand::new(&mut raw, 1);
    let number = owner.create(&mut raw, false, 3);
    let mut silent = Hand::new(&mut raw, 2);
    silent.join(&mut raw, number);
    let mut talker = Hand::new(&mut raw, 3);
    talker.join(&mut raw, number);
    for hand in [&mut owner, &mut silent, &mut talker] {
        hand.ask(&mut raw, RoomOp::Ready(true));
    }
    raw.tick(1);
    assert!(raw.server.race(number).is_some());
    // The silent member's address sends race updates (forged, or a race client still running);
    // those do not count as hearing from its lobby session.
    let mut update = Vec::new();
    protocol::encode_update(
        &mut update,
        &protocol::Update::<Input> {
            ack: protocol::NO_WORLD,
            ..Default::default()
        },
    );
    for tick in 0..SESSION_TIMEOUT + 30 {
        if tick % 10 == 0 {
            raw.send(2, false, &update);
        }
        if tick % 30 == 0 {
            owner.keepalive(&mut raw);
            talker.keepalive(&mut raw);
        }
        raw.tick(1);
    }
    assert_eq!(raw.view(1).members.len(), 2);
    assert_eq!(raw.server.stats().sessions, 2);
    assert!(raw.view(3).members.iter().all(|member| member.index != 1));
}

#[test]
fn a_lone_idle_room_is_closed() {
    let mut raw = Raw::new();
    let mut owner = Hand::new(&mut raw, 1);
    let number = owner.create(&mut raw, false, 4);
    let mut ticks = 0;
    while ticks < IDLE_ROOM - 600 {
        raw.tick(600);
        ticks += 600;
        owner.keepalive(&mut raw);
    }
    assert_eq!(raw.server.room_numbers(), vec![number]);
    raw.tick(700);
    assert!(raw.server.room_numbers().is_empty());
    assert_eq!(raw.left.get(&1), Some(&1));
}

#[test]
fn a_room_that_comes_down_to_one_member_gets_its_full_idle_time() {
    // Two friends sit in a room for longer than the idle limit, sending only keep-alives.
    let mut raw = Raw::new();
    let mut owner = Hand::new(&mut raw, 1);
    let number = owner.create(&mut raw, false, 4);
    let mut friend = Hand::new(&mut raw, 2);
    friend.join(&mut raw, number);
    let mut ticks = 0;
    while ticks < IDLE_ROOM + 600 {
        raw.tick(300);
        ticks += 300;
        owner.keepalive(&mut raw);
        friend.keepalive(&mut raw);
    }
    assert_eq!(raw.server.room_numbers(), vec![number]);
    // One leaves: the other has the room to itself for the whole idle time from now on.
    friend.ask(&mut raw, RoomOp::Leave);
    let mut ticks = 0;
    while ticks < IDLE_ROOM - 600 {
        raw.tick(300);
        ticks += 300;
        owner.keepalive(&mut raw);
    }
    assert_eq!(raw.server.room_numbers(), vec![number], "closed before its idle time");
    assert_eq!(raw.left.get(&1), None);
    raw.tick(700);
    assert!(raw.server.room_numbers().is_empty());
    assert_eq!(raw.left.get(&1), Some(&1));
}

#[test]
fn a_joiner_that_hears_nothing_back_keeps_its_session_by_asking_again() {
    // The join was handled but every room state since was lost: the client only resends the
    // join. Those copies are verified requests of the session, so it is not timed out.
    let mut raw = Raw::new();
    let mut owner = Hand::new(&mut raw, 1);
    let number = owner.create(&mut raw, false, 4);
    let mut joiner = Hand::new(&mut raw, 2);
    let join = joiner.next(&RoomOp::Join {
        number,
        profile: vec![],
        bytes: vec![],
    });
    assert!(raw.send(2, false, &join).is_empty());
    for tick in 0..SESSION_TIMEOUT * 2 {
        if tick % 36 == 0 {
            raw.send(2, false, &join);
        }
        if tick % 30 == 0 {
            owner.keepalive(&mut raw);
        }
        raw.tick(1);
    }
    assert_eq!(raw.server.stats().sessions, 2);
    assert_eq!(raw.view(1).members.len(), 2);
}

// ---------------------------------------------------------------------------------------------
// A race server with a roster, on its own (the room server's router never forwards a stranger).
// ---------------------------------------------------------------------------------------------

/// Delivers one datagram to a race server; returns what it sent back.
fn deliver(server: &mut ServerCore<usize, Arena>, peer: usize, data: &[u8]) -> Vec<Vec<u8>> {
    let mut out = Vec::new();
    server.handle_packet(peer, false, data, &mut |to, bytes| {
        assert_eq!(*to, peer);
        out.push(bytes.to_vec());
    });
    out
}

/// Runs race clients against a race server, with no delay, for `ticks` ticks.
fn pump(server: &mut ServerCore<usize, Arena>, clients: &mut [(usize, ClientCore<Arena>)], ticks: u32) {
    for _ in 0..ticks {
        let mut replies = Vec::new();
        for (peer, client) in clients.iter_mut() {
            client.update(TICK_DT);
            while let Some(bytes) = client.poll_send() {
                server.handle_packet(*peer, false, &bytes, &mut |to, bytes| {
                    replies.push((*to, bytes.to_vec()))
                });
            }
        }
        server.tick(&mut |to, bytes| replies.push((*to, bytes.to_vec())));
        for (to, bytes) in replies {
            if let Some((_, client)) = clients.iter_mut().find(|(peer, _)| *peer == to) {
                client.receive(&bytes);
            }
        }
    }
}

fn race_client(nonce: u32) -> ClientCore<Arena> {
    let mut client = ClientCore::new(Arena::new());
    client.set_profile(b"whoever");
    client.connect(nonce);
    client
}

#[test]
fn a_race_server_with_a_roster_admits_only_its_roster_in_their_slots_and_as_listed() {
    let mut server = ServerCore::new(Arena::new(), MAX_PLAYERS);
    server.set_roster(vec![
        RosterEntry {
            peer: 1,
            slot: 3,
            profile: b"Ann".to_vec(),
        },
        RosterEntry {
            peer: 2,
            slot: 5,
            profile: b"Bob".to_vec(),
        },
    ]);
    assert!(!server.has_had_players());
    let mut clients = vec![(1, race_client(11)), (2, race_client(12)), (3, race_client(13))];
    pump(&mut server, &mut clients, 30);
    assert_eq!(clients[0].1.state(), ClientState::Connected);
    assert_eq!(clients[1].1.state(), ClientState::Connected);
    assert_eq!(clients[2].1.state(), ClientState::DeniedNotInvited, "a stranger got in");
    assert_eq!((clients[0].1.slot(), clients[1].1.slot()), (3, 5));
    // The roster's profiles, not the ones the clients connected with.
    assert_eq!(server.world().names[3], b"Ann");
    assert_eq!(server.world().names[5], b"Bob");
    assert_eq!(server.player_count(), 2);
    assert!(server.has_had_players());

    // Ann's game reconnects with a new race nonce. Its old session goes, and while that one's slot
    // is still on its way out of the world the new one is not answered...
    let mut again = race_client(21);
    again.update(TICK_DT);
    let hello = again.poll_send().unwrap();
    let challenge = deliver(&mut server, 1, &hello);
    assert_eq!(challenge.len(), 1);
    again.receive(&challenge[0]);
    again.update(0.0);
    let connect = again.poll_send().unwrap();
    assert_eq!(connect[0], protocol::CONNECT);
    assert!(
        deliver(&mut server, 1, &connect).is_empty(),
        "let in while its slot was leaving"
    );
    assert_eq!(server.player_count(), 1);
    // ...and its next try, after a tick, gets it the same slot.
    server.tick(&mut |_, _| {});
    let welcome = deliver(&mut server, 1, &connect);
    assert_eq!(welcome.len(), 1);
    again.receive(&welcome[0]);
    assert_eq!((again.state(), again.slot()), (ClientState::Connected, 3));
    assert_eq!(server.player_count(), 2);

    // Dropped from the roster: out of the world, and not let back in.
    server.drop_from_roster(&2);
    assert_eq!(server.player_count(), 1);
    let mut back = race_client(22);
    back.update(TICK_DT);
    let hello = back.poll_send().unwrap();
    back.receive(&deliver(&mut server, 2, &hello)[0]);
    back.update(0.0);
    let connect = back.poll_send().unwrap();
    let denied = deliver(&mut server, 2, &connect);
    assert_eq!(denied.len(), 1);
    back.receive(&denied[0]);
    assert_eq!(back.state(), ClientState::DeniedNotInvited);
}

#[test]
fn a_race_server_with_an_empty_roster_is_open_to_anyone() {
    let mut server = ServerCore::new(Arena::new(), MAX_PLAYERS);
    server.set_roster(Vec::new());
    let mut clients = vec![(7, race_client(1)), (8, race_client(2))];
    pump(&mut server, &mut clients, 30);
    for (_, client) in &clients {
        assert_eq!(client.state(), ClientState::Connected);
    }
    assert_eq!((clients[0].1.slot(), clients[1].1.slot()), (0, 1));
    assert_eq!(server.world().names[0], b"whoever");
}

// ---------------------------------------------------------------------------------------------
// Races.
// ---------------------------------------------------------------------------------------------

#[test]
fn a_racer_gets_its_lobby_slot_and_profile_and_others_are_turned_away() {
    let mut net = Net::new(3, 2);
    for player in &mut net.players {
        player.race_profile = b"impostor".to_vec();
    }
    let number = net.two_racing(3);
    for (player, name) in [(0, b"Ann"), (1, b"Bob")] {
        let slot = net.players[player].race.as_ref().unwrap().slot();
        assert_eq!(slot as u8, net.room(player).you);
        assert_eq!(net.server.race(number).unwrap().world().names[slot], name);
    }

    // Somebody who joins during the race is in the room but not in the race.
    net.players[2].lobby.join(number, b"Cid", &[]);
    net.run_until(60, "the join", |net| net.players[2].lobby.state() == LobbyState::InRoom);
    assert_eq!(net.room(2).phase, protocol::PHASE_RACING);
    assert!(!net.me(2).in_race);
    assert!(net.players[2].race.is_none());
    // Its race client is turned away, and so is a stranger's.
    let stranger = net.add_player();
    for player in [2, stranger] {
        net.players[player].auto = false;
        let mut race = ClientCore::new(Arena::new());
        race.connect(77);
        net.players[player].race = Some(race);
    }
    net.run(40);
    for player in [2, stranger] {
        assert_eq!(
            net.players[player].race.as_ref().unwrap().state(),
            ClientState::DeniedNotInvited
        );
    }
    assert_eq!(net.server.race(number).unwrap().player_count(), 2);
}

#[test]
fn who_joins_during_a_race_waits_and_races_the_next() {
    joins_during_a_race_and_races_the_next(Net::new(4, 2));
}

#[test]
fn who_joins_during_a_race_over_a_lossy_link_waits_and_races_the_next() {
    joins_during_a_race_and_races_the_next(Net::lossy(4, 4));
}

fn joins_during_a_race_and_races_the_next(mut net: Net) {
    let number = net.two_racing(3);
    net.players[2].lobby.join(number, b"Cid", &[]);
    net.run_until(120, "the join", |net| {
        net.players[2].lobby.state() == LobbyState::InRoom
    });
    assert!(!net.in_race(2));
    // A racer leaves; a newcomer takes its member index, and with it nothing of the race.
    let freed = net.room(1).you;
    net.players[1].lobby.leave();
    net.run_until(120, "the leave", |net| net.players[1].lobby.state() == LobbyState::Left);
    net.players[3].lobby.join(number, b"Dee", &[]);
    net.run_until(120, "the join", |net| {
        net.players[3].lobby.state() == LobbyState::InRoom
    });
    assert_eq!(net.room(3).you, freed);
    assert!(!net.in_race(3));
    net.players[3].auto = false;
    let mut race = ClientCore::new(Arena::new());
    race.connect(78);
    net.players[3].race = Some(race);
    net.run_until(300, "the newcomer's race client is turned away", |net| {
        net.players[3].race.as_ref().unwrap().state() == ClientState::DeniedNotInvited
    });
    net.players[3].race = None;
    net.players[3].auto = true;
    assert_eq!(net.server.race(number).unwrap().player_count(), 1);

    net.server.game().over.set(true);
    net.run_until(120, "the race ends", |net| net.room(0).phase == protocol::PHASE_LOBBY);
    net.server.game().over.set(false);
    for player in [0, 2, 3] {
        net.players[player].lobby.set_ready(true);
    }
    net.run_until(900, "the next race", |net| {
        net.race_connected(0) && net.race_connected(2) && net.race_connected(3)
    });
    assert_eq!(net.room(0).race_no, 2);
    assert_eq!(net.server.race(number).unwrap().player_count(), 3);
}

#[test]
fn a_member_the_game_leaves_out_is_not_a_racer_and_does_not_hold_the_race() {
    let mut net = Net::new(2, 2);
    net.server.game_mut().race_ticks = 300;
    net.players[0].lobby.create(false, 2, &[], b"Ann", &[]);
    net.run(30);
    let number = net.room(0).number;
    net.players[1].lobby.join(number, b"Bob", &[0]);
    net.run(30);
    net.players[0].lobby.set_ready(true);
    net.players[1].lobby.set_ready(true);
    net.run_until(120, "the race", |net| net.race_connected(0));
    assert!(net.in_race(0) && !net.in_race(1));
    assert!(net.players[1].race.is_none());
    net.run_until(600, "the race ends", |net| net.room(0).phase == protocol::PHASE_LOBBY);
    assert_eq!(net.room(1).race_no, 1);
}

#[test]
fn after_the_race_everyone_is_back_in_the_lobby_not_ready() {
    back_in_the_lobby_not_ready(Net::new(2, 3));
}

#[test]
fn after_a_race_over_a_lossy_link_everyone_is_back_in_the_lobby_not_ready() {
    back_in_the_lobby_not_ready(Net::lossy(2, 4));
}

fn back_in_the_lobby_not_ready(mut net: Net) {
    net.server.game_mut().race_ticks = 400;
    let number = net.two_racing(2);
    net.players[0].lobby.set_member_bytes(&[3]);
    net.run_until(1200, "the race ends", |net| {
        net.room(0).phase == protocol::PHASE_LOBBY && net.room(1).phase == protocol::PHASE_LOBBY
    });
    net.run_until(120, "everyone has the newest room", |net| {
        (0..2).all(|player| {
            net.players[player].lobby.pending() == 0
                && net.players[player].race.is_none()
                && net.room(player).members.iter().all(|member| !member.ready)
        }) && net.me(0).bytes == [3]
    });
    for player in 0..2 {
        let room = net.room(player);
        assert_eq!((room.race_no, room.members.len()), (1, 2));
        assert!(room.members.iter().all(|member| !member.ready && !member.in_race));
        assert!(net.players[player].race.is_none(), "the race client was kept");
        assert_eq!(net.players[player].lobby.state(), LobbyState::InRoom);
    }
    assert_eq!(net.me(0).bytes, [3]);
    assert!(net.server.race(number).is_none());
    assert_eq!(net.server.stats().desyncs, 0);
}

#[test]
fn a_race_nobody_reaches_is_dropped() {
    let mut net = Net::new(2, 2);
    for player in &mut net.players {
        player.auto = false;
    }
    net.players[0].lobby.create(false, 2, &[], b"Ann", &[]);
    net.run(30);
    let number = net.room(0).number;
    net.players[1].lobby.join(number, b"Bob", &[]);
    net.run(30);
    net.players[0].lobby.set_ready(true);
    net.players[1].lobby.set_ready(true);
    net.run_until(60, "the race", |net| net.server.race(number).is_some());
    net.run(RACE_JOIN_TIMEOUT as u32 - 20);
    assert!(net.server.race(number).is_some());
    net.run(40);
    assert!(net.server.race(number).is_none());
    assert_eq!(net.room(0).phase, protocol::PHASE_LOBBY);
}

#[test]
fn a_race_everyone_left_ends() {
    let mut net = Net::new(2, 2);
    net.server.game_mut().race_ticks = 100_000;
    let number = net.two_racing(2);
    for player in &mut net.players {
        player.auto = false;
        player.race.as_mut().unwrap().disconnect();
    }
    net.run(20);
    assert!(net.server.race(number).is_none());
    assert_eq!(net.room(0).phase, protocol::PHASE_LOBBY);
}

#[test]
fn two_rooms_race_at_once_and_stay_in_sync() {
    two_rooms_race_at_once(Net::new(4, 3));
}

#[test]
fn two_rooms_race_at_once_over_a_lossy_link_and_stay_in_sync() {
    two_rooms_race_at_once(Net::lossy(4, 4));
}

fn two_rooms_race_at_once(mut net: Net) {
    net.server.game_mut().race_ticks = 100_000;
    for (owner, guest) in [(0, 1), (2, 3)] {
        net.players[owner].lobby.create(false, 2, &[], b"Own", &[]);
        net.run_until(120, "the room is made", |net| {
            net.players[owner].lobby.state() == LobbyState::InRoom
        });
        let number = net.room(owner).number;
        net.players[guest].lobby.join(number, b"Gue", &[]);
        net.run_until(120, "the guest joins", |net| {
            net.players[guest].lobby.state() == LobbyState::InRoom
        });
        net.players[owner].lobby.set_ready(true);
        net.players[guest].lobby.set_ready(true);
    }
    net.run_until(900, "four racers", |net| {
        (0..4).all(|player| net.race_connected(player))
    });
    assert_eq!(net.server.stats().races, 2);
    assert_ne!(net.room(0).number, net.room(2).number);
    for _ in 0..10 {
        for _ in 0..60 {
            net.step(&busy);
        }
        for player in 0..4 {
            net.assert_in_sync(player);
        }
    }
    net.run(120);
    for player in 0..4 {
        net.assert_in_sync(player);
    }
    assert_eq!(net.server.stats().desyncs, 0);
    let stats = net.server.stats();
    assert_eq!((stats.rooms, stats.members, stats.sessions), (2, 4, 4));
}
