//! A server and clients in one process, joined by a simulated network with delay, jitter (so
//! packets overtake each other), loss and duplication.

use lsk_net::client::{ClientCore, ClientState};
use lsk_net::server::ServerCore;
use lsk_net::world::{BUTTON_JUMP, Input, World};
use lsk_net::{MAX_PLAYERS, TICK_DT};
use std::collections::HashMap;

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

struct Link {
    /// One-way delay in ticks, and how much it may vary. Any jitter reorders packets.
    delay: u32,
    jitter: u32,
    loss: f32,
    duplication: f32,
}

impl Link {
    fn clean(delay: u32) -> Self {
        Self {
            delay,
            jitter: 0,
            loss: 0.0,
            duplication: 0.0,
        }
    }
}

struct Harness {
    server: ServerCore<usize, World>,
    clients: Vec<ClientCore<World>>,
    link: Link,
    rng: Rng,
    now: u32,
    /// (arrival tick, client, bytes)
    to_server: Vec<(u32, usize, Vec<u8>)>,
    to_client: Vec<(u32, usize, Vec<u8>)>,
    bytes_down: usize,
    bytes_up: usize,
    packets_down: usize,
    packets_up: usize,
    /// Payload bytes the server has sent each client.
    bytes_to: HashMap<usize, usize>,
    /// The server's hash at every tick, to check clients against.
    truth: HashMap<u32, u32>,
}

impl Harness {
    fn new(clients: usize, link: Link) -> Self {
        let mut harness = Self {
            server: ServerCore::new(World::new(), MAX_PLAYERS),
            clients: Vec::new(),
            link,
            rng: Rng(0x9E37_79B9_7F4A_7C15),
            now: 0,
            to_server: Vec::new(),
            to_client: Vec::new(),
            bytes_down: 0,
            bytes_up: 0,
            packets_down: 0,
            packets_up: 0,
            bytes_to: HashMap::new(),
            truth: HashMap::new(),
        };
        for _ in 0..clients {
            harness.join();
        }
        harness
    }

    fn join(&mut self) -> usize {
        let mut client = ClientCore::new(World::new());
        client.connect(1000 + self.clients.len() as u32);
        self.clients.push(client);
        self.clients.len() - 1
    }

    /// Arrival ticks for one datagram: none if it is lost, two if it is duplicated.
    fn arrivals(&mut self) -> Vec<u32> {
        if self.rng.next() < self.link.loss {
            return Vec::new();
        }
        let copies = if self.rng.next() < self.link.duplication { 2 } else { 1 };
        (0..copies)
            .map(|_| {
                let jitter = (self.rng.next() * (self.link.jitter + 1) as f32) as u32;
                self.now + self.link.delay + jitter.min(self.link.jitter)
            })
            .collect()
    }

    /// One tick of real time for everybody.
    fn step(&mut self, input: impl Fn(usize, u32) -> Input) {
        self.now += 1;
        let now = self.now;

        let mut replies = Vec::new();
        let (due, later) = std::mem::take(&mut self.to_server)
            .into_iter()
            .partition(|p| p.0 <= now);
        self.to_server = later;
        for (_, from, bytes) in due {
            self.server.handle_packet(from, false, &bytes, &mut |to, bytes| {
                replies.push((*to, bytes.to_vec()))
            });
        }
        self.server.tick(&mut |to, bytes| replies.push((*to, bytes.to_vec())));
        self.truth
            .insert(self.server.world().tick(), self.server.world().sync_hash());
        for (to, bytes) in replies {
            self.bytes_down += bytes.len();
            *self.bytes_to.entry(to).or_default() += bytes.len();
            self.packets_down += 1;
            for at in self.arrivals() {
                self.to_client.push((at, to, bytes.clone()));
            }
        }

        let (due, later) = std::mem::take(&mut self.to_client)
            .into_iter()
            .partition(|p| p.0 <= now);
        self.to_client = later;
        for (_, to, bytes) in due {
            // A client the test has taken away gets nothing.
            if let Some(client) = self.clients.get_mut(to) {
                client.receive(&bytes);
            }
        }
        for index in 0..self.clients.len() {
            self.clients[index].set_input(input(index, now));
            self.clients[index].update(TICK_DT);
            while let Some(bytes) = self.clients[index].poll_send() {
                self.bytes_up += bytes.len();
                self.packets_up += 1;
                for at in self.arrivals() {
                    self.to_server.push((at, index, bytes.clone()));
                }
            }
        }
    }

    fn run(&mut self, ticks: u32, input: impl Fn(usize, u32) -> Input) {
        for _ in 0..ticks {
            self.step(&input);
        }
    }

    /// Checks that a client's confirmed world is the server's world of the same tick, bit for bit.
    fn assert_in_sync(&self, client: usize) {
        let world = self.clients[client].confirmed_world().expect("the client has a world");
        let server = self.truth.get(&world.tick()).expect("the server was at that tick");
        assert_eq!(
            world.sync_hash(),
            *server,
            "client {client} differs from the server at tick {}",
            world.tick()
        );
    }

    /// Largest distance between where a client draws any body and where the server has it.
    fn worst_gap(&self, client: usize) -> f32 {
        let server = self.server.world();
        let world = self.clients[client].world();
        (0..server.bodies().len())
            .filter(|id| *id >= MAX_PLAYERS || server.is_active(*id))
            .map(|id| server.pose(id).0.distance(world.pose(id).0))
            .fold(0.0, f32::max)
    }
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

#[test]
fn a_client_connects_through_the_challenge() {
    let mut harness = Harness::new(1, Link::clean(2));
    harness.run(30, idle);
    assert_eq!(harness.clients[0].state(), ClientState::Connected);
    assert_eq!(harness.server.player_count(), 1);
    assert!(harness.server.world().is_active(harness.clients[0].slot()));
    assert_eq!(harness.clients[0].stats().snapshots, 1);
    harness.assert_in_sync(0);
}

#[test]
fn a_lone_client_predicts_the_server_exactly() {
    // 100 ms round trip. Alone on the server nothing is unpredictable, so once the clocks have
    // settled the prediction should never have to be rebuilt.
    let mut harness = Harness::new(1, Link::clean(3));
    harness.run(120, idle);
    let settled = harness.clients[0].stats().corrections;
    harness.run(900, busy);
    let stats = harness.clients[0].stats();
    assert_eq!(stats.corrections - settled, 0, "mispredicted while alone: {stats:?}");
    assert_eq!(stats.snapshots, 1);
    harness.assert_in_sync(0);

    // The server is a few ticks behind the client; let both come to rest and compare.
    harness.run(300, idle);
    assert_eq!(harness.worst_gap(0), 0.0);
}

#[test]
fn clients_follow_the_server_exactly_over_a_bad_link() {
    // 10 % loss, packets overtaking each other and arriving twice. Whatever the network does to
    // the datagrams, every client's confirmed world must be the server's, bit for bit, and one
    // state each (the one it joined with) must be all the state ever sent.
    let mut harness = Harness::new(
        3,
        Link {
            delay: 3,
            jitter: 4,
            loss: 0.1,
            duplication: 0.1,
        },
    );
    // Three handshakes and three state transfers over a link that loses one packet in ten.
    harness.run(120, idle);
    for _ in 0..30 {
        harness.run(40, busy);
        for index in 0..3 {
            assert_eq!(harness.clients[index].state(), ClientState::Connected);
            harness.assert_in_sync(index);
        }
    }
    assert_eq!(harness.server.stats().desyncs, 0);
    // The only state ever sent is the one each client joined with, to that client alone.
    assert_eq!(
        (harness.server.stats().transfers, harness.server.stats().keyframes),
        (3, 0)
    );

    harness.run(400, idle);
    for index in 0..3 {
        harness.assert_in_sync(index);
        assert!(
            harness.worst_gap(index) < 0.001,
            "client {index} gap {}",
            harness.worst_gap(index)
        );
    }
}

#[test]
fn late_news_of_an_earlier_tick_rewinds_the_prediction() {
    // With 200 ms each way, a client has predicted a dozen ticks past the moment another player
    // turned by the time it hears of it. It must replay from that tick, not carry on.
    let mut harness = Harness::new(2, Link::clean(12));
    harness.run(240, idle);
    let before = harness.clients[0].stats();
    harness.run(60, |client, _| {
        if client == 1 {
            Input {
                move_x: 127,
                move_z: 0,
                buttons: 0,
            }
        } else {
            Input::default()
        }
    });
    harness.run(120, idle);
    let after = harness.clients[0].stats();
    assert!(
        after.corrections > before.corrections,
        "the other player's turn went unnoticed"
    );
    assert!(after.replayed_ticks - before.replayed_ticks >= 12, "{after:?}");
    harness.run(300, idle);
    for index in 0..2 {
        harness.assert_in_sync(index);
        assert_eq!(harness.worst_gap(index), 0.0);
    }
}

#[test]
fn a_late_joiner_is_sent_the_world_and_nobody_else_is() {
    // One player knocks the crates about; then a second joins. The newcomer gets the server's
    // complete state. The player already there is told a player joined, and nothing more: its
    // world is not replaced, rebuilt or resent.
    let mut harness = Harness::new(1, Link::clean(2));
    harness.run(600, busy);
    harness.run(120, idle);
    let before = harness.bytes_to[&0];
    let joiner = harness.join();
    harness.run(120, idle);
    assert_eq!(harness.clients[joiner].state(), ClientState::Connected);
    assert_eq!(harness.clients[joiner].stats().snapshots, 1);
    assert_eq!(
        harness.clients[0].stats().snapshots,
        1,
        "the player already there was sent a world again"
    );
    let slot = harness.clients[joiner].slot();
    assert!(
        harness.clients[0].world().is_active(slot),
        "the player already there does not see the newcomer"
    );
    // Two seconds of keep-alives and one join event.
    let cost = harness.bytes_to[&0] - before;
    assert!(cost < 150, "the join cost the other player {cost} bytes");
    let state = harness.bytes_to[&joiner];
    println!("joining cost the newcomer {state} bytes and the other player {cost}");
    assert!(state < 40_000, "{state} bytes to join");
    assert_eq!(
        (harness.server.stats().transfers, harness.server.stats().keyframes),
        (2, 0)
    );

    harness.run(600, busy);
    harness.run(300, idle);
    for index in 0..2 {
        harness.assert_in_sync(index);
        assert_eq!(harness.worst_gap(index), 0.0);
    }
    assert_eq!(harness.server.stats().desyncs, 0);
}

#[test]
fn joining_survives_a_link_that_loses_a_third_of_everything() {
    let mut harness = Harness::new(
        1,
        Link {
            delay: 4,
            jitter: 6,
            loss: 0.33,
            duplication: 0.1,
        },
    );
    harness.run(900, busy);
    let joiner = harness.join();
    harness.run(600, busy);
    assert_eq!(harness.clients[joiner].state(), ClientState::Connected);
    assert_eq!(harness.clients[joiner].stats().snapshots, 1);
    harness.run(300, idle);
    for index in 0..2 {
        harness.assert_in_sync(index);
    }
    assert_eq!(harness.server.stats().desyncs, 0);
}

#[test]
fn a_client_whose_world_goes_wrong_is_sent_a_new_one_and_nobody_else_is() {
    let mut harness = Harness::new(2, Link::clean(2));
    harness.run(200, busy);
    // Something the server never said: client 0's copy of the world now disagrees with it.
    let slot = harness.clients[1].slot();
    let world = harness.clients[0].confirmed_world_mut().unwrap();
    world.set_input(
        slot,
        Input {
            move_x: -127,
            move_z: -127,
            buttons: BUTTON_JUMP,
        },
    );
    world.step();
    harness.run(300, busy);
    assert!(harness.server.stats().desyncs >= 1, "the server did not notice");
    assert_eq!(harness.server.stats().keyframes, 0);
    assert_eq!(
        harness.clients[0].stats().snapshots,
        2,
        "the broken client was not sent a new world"
    );
    assert_eq!(
        harness.clients[1].stats().snapshots,
        1,
        "the healthy client was disturbed"
    );
    harness.run(200, idle);
    for index in 0..2 {
        harness.assert_in_sync(index);
    }
}

#[test]
fn the_server_can_send_snapshots_on_request_and_on_a_schedule() {
    let mut harness = Harness::new(
        2,
        Link {
            delay: 2,
            jitter: 2,
            loss: 0.05,
            duplication: 0.0,
        },
    );
    harness.run(300, busy);
    // Joining takes no keyframes; these are the first.
    let joined = harness.server.stats().keyframes;
    let seen = harness.clients[0].stats().snapshots;
    harness.server.request_keyframe();
    harness.run(120, busy);
    assert_eq!(harness.server.stats().keyframes, joined + 1);
    assert_eq!(harness.clients[0].stats().snapshots, seen + 1);

    harness.server.set_keyframe_interval(120);
    harness.run(600, busy);
    assert!(harness.server.stats().keyframes >= joined + 5);
    harness.run(200, idle);
    for index in 0..2 {
        harness.assert_in_sync(index);
    }
    assert_eq!(harness.server.stats().desyncs, 0);
}

#[test]
fn bandwidth_stays_small() {
    let mut harness = Harness::new(2, Link::clean(2));
    harness.run(120, idle);
    let measure = |harness: &mut Harness, ticks: u32, input: fn(usize, u32) -> Input| {
        let start = (
            harness.bytes_down,
            harness.bytes_up,
            harness.packets_down,
            harness.packets_up,
        );
        harness.run(ticks, input);
        let per_client_second = |total: usize, start: usize| (total - start) as f32 / (ticks as f32 / 60.0) / 2.0;
        (
            per_client_second(harness.bytes_down, start.0),
            per_client_second(harness.bytes_up, start.1),
            per_client_second(harness.packets_down, start.2),
            per_client_second(harness.packets_up, start.3),
        )
    };

    // Two players shoving crates about, changing direction every 0.8 s.
    let (down, up, packets_down, packets_up) = measure(&mut harness, 600, busy);
    println!(
        "active, per client: {down:.0} B/s in {packets_down:.1} packets down, {up:.0} B/s in {packets_up:.1} packets up"
    );
    assert!(down < 200.0, "{down} B/s down");
    assert!(up < 200.0, "{up} B/s up");
    assert!(packets_down < 12.0 && packets_up < 12.0);

    // Nobody touching anything: keep-alives only.
    harness.run(120, idle);
    let (down, up, packets_down, packets_up) = measure(&mut harness, 600, idle);
    println!(
        "at rest, per client: {down:.0} B/s in {packets_down:.1} packets down, {up:.0} B/s in {packets_up:.1} packets up"
    );
    assert!(down < 60.0 && up < 60.0, "{down} B/s down, {up} B/s up");
    assert!(packets_down < 4.5 && packets_up < 4.5);
}

#[test]
fn a_full_server_turns_clients_away() {
    let mut harness = Harness::new(MAX_PLAYERS + 1, Link::clean(1));
    harness.run(60, idle);
    let connected = harness
        .clients
        .iter()
        .filter(|c| c.state() == ClientState::Connected)
        .count();
    let denied = harness
        .clients
        .iter()
        .filter(|c| c.state() == ClientState::DeniedFull)
        .count();
    assert_eq!((connected, denied), (MAX_PLAYERS, 1));
}

#[test]
fn an_empty_server_keeps_its_world_for_whoever_connects_next() {
    let mut harness = Harness::new(1, Link::clean(1));
    harness.run(600, busy);
    let slot = harness.clients[0].slot();
    // The client vanishes without a word.
    harness.clients.clear();
    harness.to_client.clear();
    harness.run(400, idle);
    assert_eq!(harness.server.player_count(), 0);
    assert!(
        !harness.server.world().is_active(slot),
        "the player who left is still standing there"
    );

    // Time stops while nobody is there, and nothing is put back.
    let tick = harness.server.world().tick();
    assert!(tick > 600);
    let fresh = World::new();
    let knocked_about = |world: &World| {
        (MAX_PLAYERS..world.bodies().len())
            .filter(|id| world.pose(*id).0.distance(fresh.pose(*id).0) > 0.25)
            .count()
    };
    let moved = knocked_about(harness.server.world());
    assert!(moved > 0, "the test did not disturb anything");
    harness.run(300, idle);
    assert_eq!(harness.server.world().tick(), tick);

    // Somebody connects: they find the arena as it was left.
    let newcomer = harness.join();
    harness.run(200, idle);
    assert_eq!(harness.clients[newcomer].state(), ClientState::Connected);
    harness.assert_in_sync(newcomer);
    assert_eq!(harness.worst_gap(newcomer), 0.0);
    assert_eq!(knocked_about(harness.clients[newcomer].world()), moved);
}

#[test]
fn clients_are_told_how_the_server_is_doing() {
    let mut harness = Harness::new(2, Link::clean(2));
    harness.server.set_tick_cost(250);
    for client in &mut harness.clients {
        client.set_wants_info(true);
    }
    harness.run(180, busy);
    for client in &harness.clients {
        let info = client.server_info().expect("no server info after three seconds");
        assert_eq!(
            (info.players, info.max_players as usize, info.tick_cost),
            (2, MAX_PLAYERS, 250)
        );
        assert_eq!((info.transfers, info.keyframes, info.desyncs), (2, 0, 0));
        assert!(info.uptime >= 1 && info.awake_bodies > 0);
        let stats = client.stats();
        assert_eq!((stats.players, stats.snapshots, stats.loading_total), (2, 1, 0));
        assert!(stats.awake_bodies > 0);
    }
}

#[test]
fn leaving_frees_the_slot_and_the_others_see_it() {
    let mut harness = Harness::new(2, Link::clean(1));
    harness.run(60, idle);
    let slot = harness.clients[1].slot();
    harness.clients[1].disconnect();
    harness.run(30, idle);
    assert_eq!(harness.server.player_count(), 1);
    assert_eq!(harness.clients[1].state(), ClientState::Disconnected);
    assert!(!harness.clients[0].world().is_active(slot));
    harness.assert_in_sync(0);
}

#[test]
fn a_replay_is_as_long_as_the_round_trip_and_is_timed() {
    // How far the prediction runs ahead of the server's account is the round trip plus the lead
    // (the jitter buffer), and a rebuild replays exactly that: nothing in how often the server
    // reports changes it. 6 ticks each way here, so about 12 + 2.
    let mut harness = Harness::new(2, Link::clean(6));
    harness.run(240, idle);
    let before = harness.clients[0].stats();
    harness.run(60, |client, _| if client == 1 { busy(1, 0) } else { Input::default() });
    harness.run(120, idle);
    let after = harness.clients[0].stats();
    let corrections = after.corrections - before.corrections;
    assert!(corrections > 0, "the other player's move went unnoticed");
    let per_replay = (after.replayed_ticks - before.replayed_ticks) / corrections;
    assert!(
        (11..=16).contains(&per_replay),
        "{per_replay} ticks per replay: {after:?}"
    );

    // The timings are measured wherever the platform has a clock (not in the browser build).
    #[cfg(not(all(target_arch = "wasm32", target_os = "unknown")))]
    {
        assert!(
            after.confirmed_step_us > 0.0 && after.predicted_step_us > 0.0,
            "{after:?}"
        );
        assert!(
            after.last_replay_us > 0.0 && after.worst_replay_us >= after.last_replay_us,
            "{after:?}"
        );
    }
}

#[test]
fn a_server_says_what_it_is_to_anyone_who_asks_and_no_more_than_was_asked_with() {
    use lsk_net::protocol::{self, VERSION};
    let mut server: ServerCore<usize, World> = ServerCore::new(World::new(), 8);
    server.set_description(b"The old mill");
    let ask = |server: &mut ServerCore<usize, World>, query: &[u8]| {
        let mut replies = Vec::new();
        server.handle_packet(7, false, query, &mut |to, bytes| replies.push((*to, bytes.to_vec())));
        replies
    };
    let mut query = Vec::new();
    protocol::encode_query(&mut query, 1234);
    let replies = ask(&mut server, &query);
    assert_eq!(replies.len(), 1);
    let (to, bytes) = &replies[0];
    assert_eq!(*to, 7);
    let said = protocol::decode_announcement(bytes).unwrap();
    assert_eq!((said.nonce, said.version), (1234, VERSION));
    assert_eq!((said.players, said.max_players), (0, 8));
    assert_eq!(said.description, b"The old mill");
    assert_eq!(server.player_count(), 0, "asking is not joining");

    server.set_description(&[b'x'; 500]);
    let replies = ask(&mut server, &query);
    assert!(replies[0].1.len() <= query.len(), "an amplifier for forged addresses");
    assert!(protocol::decode_announcement(&replies[0].1).is_some());
    assert!(ask(&mut server, &query[..query.len() - 1]).is_empty());
}
