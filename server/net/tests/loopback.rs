//! A server and clients in one process, joined by a simulated network with delay and loss.

use lsk_net::client::{ClientCore, ClientState};
use lsk_net::server::ServerCore;
use lsk_net::world::{BUTTON_JUMP, Input};
use lsk_net::{MAX_PLAYERS, TICK_DT};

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
    /// One-way delay in ticks, and how much it may vary.
    delay: u32,
    jitter: u32,
    loss: f32,
}

struct Harness {
    server: ServerCore<usize>,
    clients: Vec<ClientCore>,
    link: Link,
    rng: Rng,
    now: u32,
    /// (arrival tick, client, bytes)
    to_server: Vec<(u32, usize, Vec<u8>)>,
    to_client: Vec<(u32, usize, Vec<u8>)>,
    bytes_down: usize,
    bytes_up: usize,
}

impl Harness {
    fn new(clients: usize, link: Link) -> Self {
        let mut harness = Self {
            server: ServerCore::new(MAX_PLAYERS),
            clients: (0..clients).map(|_| ClientCore::new()).collect(),
            link,
            rng: Rng(0x9E37_79B9_7F4A_7C15),
            now: 0,
            to_server: Vec::new(),
            to_client: Vec::new(),
            bytes_down: 0,
            bytes_up: 0,
        };
        for (index, client) in harness.clients.iter_mut().enumerate() {
            client.connect(1000 + index as u32);
        }
        harness
    }

    fn arrival(&mut self) -> Option<u32> {
        if self.rng.next() < self.link.loss {
            return None;
        }
        let jitter = (self.rng.next() * (self.link.jitter + 1) as f32) as u32;
        Some(self.now + self.link.delay + jitter.min(self.link.jitter))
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
        for (to, bytes) in replies {
            self.bytes_down += bytes.len();
            if let Some(at) = self.arrival() {
                self.to_client.push((at, to, bytes));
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
                if let Some(at) = self.arrival() {
                    self.to_server.push((at, index, bytes));
                }
            }
        }
    }

    fn run(&mut self, ticks: u32, input: impl Fn(usize, u32) -> Input) {
        for _ in 0..ticks {
            self.step(&input);
        }
    }

    /// Largest distance between where a client and the server have any body.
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
    let mut harness = Harness::new(
        1,
        Link {
            delay: 2,
            jitter: 0,
            loss: 0.0,
        },
    );
    harness.run(30, idle);
    assert_eq!(harness.clients[0].state(), ClientState::Connected);
    assert_eq!(harness.server.player_count(), 1);
    assert!(harness.server.world().is_active(harness.clients[0].slot()));
}

#[test]
fn a_lone_client_predicts_the_server_exactly() {
    // 100 ms round trip. Alone on the server nothing is unpredictable, so once the clocks have
    // settled no snapshot should ever disagree with the prediction.
    let mut harness = Harness::new(
        1,
        Link {
            delay: 3,
            jitter: 0,
            loss: 0.0,
        },
    );
    harness.run(120, idle);
    let settled = harness.clients[0].stats().corrections;
    harness.run(900, busy);
    let stats = harness.clients[0].stats();
    assert!(stats.snapshots > 300);
    assert_eq!(stats.corrections - settled, 0, "mispredicted while alone: {stats:?}");

    // The server is a few ticks behind the client; let both come to rest and compare.
    harness.run(300, idle);
    assert!(harness.worst_gap(0) < 0.02, "gap {}", harness.worst_gap(0));
}

#[test]
fn clients_converge_over_a_bad_link() {
    let mut harness = Harness::new(
        3,
        Link {
            delay: 3,
            jitter: 2,
            loss: 0.1,
        },
    );
    harness.run(900, busy);
    for client in &harness.clients {
        assert_eq!(client.state(), ClientState::Connected);
    }
    harness.run(400, idle);
    for index in 0..3 {
        assert!(
            harness.worst_gap(index) < 0.05,
            "client {index} gap {}",
            harness.worst_gap(index)
        );
    }
}

#[test]
fn bandwidth_stays_small() {
    let mut harness = Harness::new(
        2,
        Link {
            delay: 2,
            jitter: 0,
            loss: 0.0,
        },
    );
    harness.run(120, idle);
    let (down, up) = (harness.bytes_down, harness.bytes_up);
    harness.run(600, busy);
    let seconds = 10.0;
    let down_rate = (harness.bytes_down - down) as f32 / seconds / 2.0;
    let up_rate = (harness.bytes_up - up) as f32 / seconds / 2.0;
    println!("per client: {down_rate:.0} B/s down, {up_rate:.0} B/s up");
    assert!(down_rate < 6000.0, "{down_rate} B/s down");
    assert!(up_rate < 1500.0, "{up_rate} B/s up");

    // At rest only the players' inputs travel.
    harness.run(600, idle);
    let down = harness.bytes_down;
    harness.run(600, idle);
    let idle_rate = (harness.bytes_down - down) as f32 / seconds / 2.0;
    println!("at rest: {idle_rate:.0} B/s down");
    assert!(idle_rate < 500.0, "{idle_rate} B/s down at rest");
}

#[test]
fn a_full_server_turns_clients_away() {
    let mut harness = Harness::new(
        MAX_PLAYERS + 1,
        Link {
            delay: 1,
            jitter: 0,
            loss: 0.0,
        },
    );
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
fn a_silent_client_is_dropped_and_the_empty_server_resets() {
    let mut harness = Harness::new(
        1,
        Link {
            delay: 1,
            jitter: 0,
            loss: 0.0,
        },
    );
    harness.run(200, busy);
    assert_eq!(harness.server.player_count(), 1);
    // The client vanishes without a word.
    harness.clients.clear();
    harness.to_client.clear();
    harness.run(400, idle);
    assert_eq!(harness.server.player_count(), 0);
    assert_eq!(harness.server.world().tick(), 0);
}

#[test]
fn leaving_frees_the_slot_at_once() {
    let mut harness = Harness::new(
        2,
        Link {
            delay: 1,
            jitter: 0,
            loss: 0.0,
        },
    );
    harness.run(60, idle);
    harness.clients[1].disconnect();
    harness.run(10, idle);
    assert_eq!(harness.server.player_count(), 1);
    assert_eq!(harness.clients[1].state(), ClientState::Disconnected);
}

#[test]
fn a_late_joiner_settles_at_once() {
    // One player knocks the crates about and lets them come to rest; then a second joins. The
    // newcomer has to take over a world of sleeping bodies from one snapshot without churning.
    let mut harness = Harness::new(
        1,
        Link {
            delay: 2,
            jitter: 0,
            loss: 0.0,
        },
    );
    harness.run(600, busy);
    harness.run(600, idle);
    harness.clients.push(ClientCore::new());
    harness.clients[1].connect(4242);
    harness.run(120, idle);
    assert_eq!(harness.clients[1].state(), ClientState::Connected);
    let settled = harness.clients[1].stats().corrections;
    assert!(settled <= 3, "{settled} corrections while joining");
    harness.run(600, idle);
    assert_eq!(harness.clients[1].stats().corrections, settled);
    assert!(harness.worst_gap(1) < 0.03, "gap {}", harness.worst_gap(1));
}
