//! A game server for any [`Simulation`]: the sockets and the clock around
//! `lsk_net::server::ServerCore`. A game's own server binary parses its options with
//! [`Options::parse`], makes its world, and calls [`run`]. A game with rooms (players make and
//! join rooms by number, and each room races on a world of its own) calls [`run_rooms`] with its
//! [`RoomGame`] instead.
//!
//! One thread does everything. Desktop clients talk plain UDP; browsers talk WebTransport
//! datagrams, which carry the same bytes. While nobody is connected the simulation does not run
//! at all, so an empty server costs nothing but its memory; the world is kept as it was left, and
//! whoever connects next finds it that way.

use lsk_net::rooms::{RateKey, RoomGame, RoomLimits, RoomServer};
use lsk_net::server::ServerCore;
use lsk_net::simulation::Simulation;
use lsk_net::{MAX_DATAGRAM, MAX_PLAYERS, TICK_HZ};
use std::collections::HashMap;
use std::net::{IpAddr, Ipv4Addr, SocketAddr};
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::{Duration, Instant};
use tokio::net::UdpSocket;
use tokio::sync::mpsc;
use tokio::time::MissedTickBehavior;
use wtransport::datagram::Datagram;
use wtransport::endpoint::IncomingSession;
use wtransport::tls::Sha256DigestFmt;
use wtransport::{Connection, Endpoint, Identity};

/// What [`Options::parse`] understands, for a server's help text.
pub const OPTIONS_HELP: &str = "  --udp-port <port>     UDP port for desktop clients (default 7777, 0 to disable)
  --web-port <port>     WebTransport port for browsers (default 7778, 0 to disable)
  --max-players <n>     Player slots, 1 to 16 (default 16). A server with rooms ignores it: each
                        room has the size its owner chose
  --cert <file>         TLS certificate chain for WebTransport, PEM
  --key <file>          Its private key, PEM
  --host <name>         Extra name or address for the self-signed certificate (repeatable)
  --keyframe-interval <seconds>
                        Put the server and every client on one common snapshot of the
                        world this often (default 0: never; nothing in normal play needs it)
  --max-rooms <n>       Rooms at once, on a server with rooms: 1 to 4096 (default 256)
  --max-races <n>       Races at once, on a server with rooms: 1 to 256 (default 32). A room
                        that is ready waits for a race to end
  --limit-loopback      Rate-limit clients on this machine too. They are exempt otherwise, so
                        that test instances on one machine do not lock each other out

Without --cert and --key the server makes a self-signed certificate, valid for two weeks, and
prints its SHA-256 hash. A browser accepts such a certificate only when the client is given that
hash, so use a real certificate for anything long-lived.";

/// How to run a server.
pub struct Options {
    pub udp_port: u16,
    pub web_port: u16,
    pub max_players: usize,
    pub cert: Option<String>,
    pub key: Option<String>,
    pub hosts: Vec<String>,
    /// Seconds; 0 for never.
    pub keyframe_interval: u32,
    /// What the server tells anyone who asks what it is; up to the game.
    pub description: Vec<u8>,
    /// Rooms at once ([`run_rooms`] only).
    pub max_rooms: usize,
    /// Races at once ([`run_rooms`] only).
    pub max_races: usize,
    /// Rate-limit loopback addresses like any other ([`run_rooms`] only).
    pub limit_loopback: bool,
}

impl Options {
    /// Reads a command line (without the program's name). An option not known here is offered to
    /// `extra` with its value; it says whether it took it. None when help was asked for.
    pub fn parse(
        args: impl Iterator<Item = String>,
        mut extra: impl FnMut(&str, &str) -> Result<bool, String>,
    ) -> Result<Option<Options>, String> {
        let mut options = Options {
            udp_port: 7777,
            web_port: 7778,
            max_players: MAX_PLAYERS,
            cert: None,
            key: None,
            hosts: vec!["localhost".into(), "127.0.0.1".into(), "::1".into()],
            keyframe_interval: 0,
            description: Vec::new(),
            max_rooms: RoomLimits::default().max_rooms,
            max_races: RoomLimits::default().max_races,
            limit_loopback: false,
        };
        let mut args = args;
        while let Some(name) = args.next() {
            if name == "--help" || name == "-h" {
                return Ok(None);
            }
            if name == "--limit-loopback" {
                options.limit_loopback = true;
                continue;
            }
            let value = args.next().ok_or_else(|| format!("{name} needs a value"))?;
            let number = || {
                value
                    .parse::<u16>()
                    .map_err(|_| format!("{name}: '{value}' is not a number from 0 to 65535"))
            };
            let within = |low: usize, high: usize| {
                let count = number()? as usize;
                if (low..=high).contains(&count) {
                    Ok(count)
                } else {
                    Err(format!("{name} must be from {low} to {high}"))
                }
            };
            match name.as_str() {
                "--udp-port" => options.udp_port = number()?,
                "--web-port" => options.web_port = number()?,
                "--max-players" => options.max_players = within(1, MAX_PLAYERS)?,
                "--cert" => options.cert = Some(value),
                "--key" => options.key = Some(value),
                "--host" => options.hosts.push(value),
                "--keyframe-interval" => options.keyframe_interval = number()? as u32,
                "--max-rooms" => options.max_rooms = within(1, 4096)?,
                "--max-races" => options.max_races = within(1, 256)?,
                _ if extra(&name, &value)? => {}
                _ => return Err(format!("unknown option {name}")),
            }
        }
        if options.cert.is_some() != options.key.is_some() {
            return Err("--cert and --key go together".into());
        }
        if options.udp_port == 0 && options.web_port == 0 {
            return Err("both transports are disabled".into());
        }
        Ok(Some(options))
    }
}

/// Where a client is, for the server core.
#[derive(Clone, Copy, PartialEq, Eq, Hash, Debug)]
enum Peer {
    Udp(SocketAddr),
    /// A WebTransport session, and the address it came from.
    Web(u64, IpAddr),
}

impl Peer {
    fn ip(&self) -> IpAddr {
        match self {
            Peer::Udp(address) => address.ip(),
            Peer::Web(_, ip) => *ip,
        }
    }
}

/// Set once by [`run_rooms`] from `--limit-loopback`.
static LIMIT_LOOPBACK: AtomicBool = AtomicBool::new(false);

/// Which addresses count as one for a room server's rate limits: an IPv4 address alone, an IPv6
/// address by its /64 (one household or one virtual server usually has a whole /64), an
/// IPv4-mapped IPv6 address as the IPv4 address. Loopback is exempt unless `limit_loopback`.
///
/// IPv4 keys are below 2^32, where no IPv6 /64 in use is (that is `::/32`, reserved).
fn rate_key_of(ip: IpAddr, limit_loopback: bool) -> Option<u64> {
    let ip = match ip {
        IpAddr::V6(v6) => v6.to_ipv4_mapped().map_or(IpAddr::V6(v6), IpAddr::V4),
        v4 => v4,
    };
    if ip.is_loopback() && !limit_loopback {
        return None;
    }
    Some(match ip {
        IpAddr::V4(v4) => u32::from(v4) as u64,
        IpAddr::V6(v6) => (u128::from(v6) >> 64) as u64,
    })
}

impl RateKey for Peer {
    fn rate_key(&self) -> Option<u64> {
        rate_key_of(self.ip(), LIMIT_LOOPBACK.load(Ordering::Relaxed))
    }
}

/// What the socket loop runs: one world, or rooms.
trait Service {
    fn handle(&mut self, peer: Peer, verified: bool, data: &[u8], send: &mut impl FnMut(&Peer, &[u8]));
    fn disconnect(&mut self, peer: &Peer);
    fn tick(&mut self, send: &mut impl FnMut(&Peer, &[u8]));
    /// Whether to tick: while not, the server stands still.
    fn active(&self) -> bool;
    fn set_tick_cost(&mut self, microseconds: u32);
    /// Prints what changed, for whoever watches the console.
    fn report(&mut self);
}

/// One world for everybody who connects.
struct OneWorld<S: Simulation> {
    core: ServerCore<Peer, S>,
    players: usize,
    desyncs: u32,
}

impl<S: Simulation> Service for OneWorld<S> {
    fn handle(&mut self, peer: Peer, verified: bool, data: &[u8], send: &mut impl FnMut(&Peer, &[u8])) {
        self.core.handle_packet(peer, verified, data, send);
    }

    fn disconnect(&mut self, peer: &Peer) {
        self.core.disconnect_peer(peer);
    }

    fn tick(&mut self, send: &mut impl FnMut(&Peer, &[u8])) {
        self.core.tick(send);
    }

    fn active(&self) -> bool {
        self.core.player_count() > 0
    }

    fn set_tick_cost(&mut self, microseconds: u32) {
        self.core.set_tick_cost(microseconds);
    }

    fn report(&mut self) {
        let now = self.core.player_count();
        if now != self.players {
            println!("Players: {now}");
            self.players = now;
        }
        let stats = self.core.stats();
        if stats.desyncs != self.desyncs {
            // Should never happen: the clients run this same code. Worth knowing when it does.
            println!(
                "A client's world differed from ours; it was sent the state again ({} so far)",
                stats.desyncs
            );
            self.desyncs = stats.desyncs;
        }
    }
}

/// Rooms, each with a world of its own while it races.
struct Rooms<G: RoomGame> {
    server: RoomServer<Peer, G>,
    shown: (usize, usize, usize),
    desyncs: u32,
}

impl<G: RoomGame> Service for Rooms<G> {
    fn handle(&mut self, peer: Peer, verified: bool, data: &[u8], send: &mut impl FnMut(&Peer, &[u8])) {
        self.server.handle_packet(peer, verified, data, send);
    }

    fn disconnect(&mut self, peer: &Peer) {
        self.server.disconnect_peer(peer);
    }

    fn tick(&mut self, send: &mut impl FnMut(&Peer, &[u8])) {
        self.server.tick(send);
    }

    fn active(&self) -> bool {
        self.server.is_active()
    }

    fn set_tick_cost(&mut self, microseconds: u32) {
        self.server.set_tick_cost(microseconds);
    }

    fn report(&mut self) {
        let stats = self.server.stats();
        let now = (stats.rooms, stats.members, stats.races);
        if now != self.shown {
            println!("Rooms: {}, members {}, races {}", now.0, now.1, now.2);
            self.shown = now;
        }
        if stats.desyncs != self.desyncs {
            println!(
                "A client's world differed from its race's; it was sent the state again ({} so far)",
                stats.desyncs
            );
            self.desyncs = stats.desyncs;
        }
        for message in self.server.take_messages() {
            println!("{message}");
        }
    }
}

enum WebEvent {
    Opened(u64, Connection),
    Datagram(u64, Datagram),
    Closed(u64),
}

fn runtime() -> Result<tokio::runtime::Runtime, String> {
    tokio::runtime::Builder::new_current_thread()
        .enable_all()
        .build()
        .map_err(|e| format!("cannot start: {e}"))
}

/// Serves `world` until the process is told to stop (Ctrl+C).
pub fn run<S: Simulation>(options: Options, world: S) -> Result<(), String> {
    let mut core = ServerCore::<Peer, S>::new(world, options.max_players);
    core.set_description(&options.description);
    core.set_keyframe_interval(options.keyframe_interval * TICK_HZ);
    let service = OneWorld {
        core,
        players: 0,
        desyncs: 0,
    };
    runtime()?.block_on(serve(options, service))
}

/// Serves rooms of `game` until the process is told to stop (Ctrl+C). `options.max_players` is
/// not used: each room has the size its owner chose.
///
/// A room server's answer to a query (`protocol::encode_query`) gives the members in all rooms
/// as its players, and the rooms in use as its player slots.
pub fn run_rooms<G: RoomGame>(options: Options, game: G) -> Result<(), String> {
    LIMIT_LOOPBACK.store(options.limit_loopback, Ordering::Relaxed);
    let limits = RoomLimits {
        max_rooms: options.max_rooms,
        max_races: options.max_races,
        keyframe_interval: options.keyframe_interval * TICK_HZ,
        ..RoomLimits::default()
    };
    let mut server = RoomServer::new(game, limits);
    server.set_description(&options.description);
    let service = Rooms {
        server,
        shown: (0, 0, 0),
        desyncs: 0,
    };
    runtime()?.block_on(serve(options, service))
}

/// A tick that takes longer than this is reported: at 60 ticks a second there are 16 ms.
const SLOW_TICK: Duration = Duration::from_millis(8);
/// At most one slow-tick report this often.
const SLOW_TICK_REPORTS: Duration = Duration::from_secs(10);

async fn serve(options: Options, mut service: impl Service) -> Result<(), String> {
    let udp = if options.udp_port != 0 {
        let socket = UdpSocket::bind((Ipv4Addr::UNSPECIFIED, options.udp_port))
            .await
            .map_err(|e| format!("cannot bind UDP port {}: {e}", options.udp_port))?;
        println!("UDP on port {}", options.udp_port);
        Some(socket)
    } else {
        None
    };

    let (web_events, mut web_inbox) = mpsc::channel::<WebEvent>(1024);
    if options.web_port != 0 {
        let identity = match (&options.cert, &options.key) {
            (Some(cert), Some(key)) => Identity::load_pemfiles(cert, key)
                .await
                .map_err(|e| format!("cannot load the certificate: {e}"))?,
            _ => {
                let identity = Identity::self_signed(&options.hosts)
                    .map_err(|e| format!("cannot make a self-signed certificate: {e}"))?;
                let hash = identity.certificate_chain().as_slice()[0]
                    .hash()
                    .fmt(Sha256DigestFmt::DottedHex);
                println!("Self-signed certificate hash: {}", hash.replace(':', ""));
                identity
            }
        };
        let config = wtransport::ServerConfig::builder()
            .with_bind_default(options.web_port)
            .with_identity(identity)
            .keep_alive_interval(Some(Duration::from_secs(2)))
            .max_idle_timeout(Some(Duration::from_secs(10)))
            .map_err(|e| format!("bad idle timeout: {e}"))?
            .build();
        let endpoint =
            Endpoint::server(config).map_err(|e| format!("cannot bind WebTransport port {}: {e}", options.web_port))?;
        println!("WebTransport on port {}", options.web_port);
        tokio::spawn(async move {
            let mut id = 0u64;
            loop {
                let incoming = endpoint.accept().await;
                tokio::spawn(serve_session(id, incoming, web_events.clone()));
                id += 1;
            }
        });
    }

    let mut tick_cost = 0.0f32;
    let mut slow_reported: Option<Instant> = None;
    let mut sessions: HashMap<u64, (Connection, IpAddr)> = HashMap::new();
    let mut ticker = tokio::time::interval(Duration::from_secs_f64(1.0 / TICK_HZ as f64));
    // After a hiccup, catch up: the clients' clocks did not stop.
    ticker.set_missed_tick_behavior(MissedTickBehavior::Burst);
    let mut buffer = [0u8; 2048];

    loop {
        let was_active = service.active();
        let mut send = |peer: &Peer, bytes: &[u8]| match peer {
            // A full socket buffer drops the datagram, which the protocol is built to survive.
            Peer::Udp(address) => {
                if let Some(udp) = &udp {
                    let _ = udp.try_send_to(bytes, *address);
                }
            }
            Peer::Web(id, _) => {
                if let Some((connection, _)) = sessions.get(id) {
                    let _ = connection.send_datagram(bytes);
                }
            }
        };

        tokio::select! {
            received = receive(&udp, &mut buffer) => {
                // Errors here are ICMP noise from clients that went away.
                if let Ok((length, address)) = received
                    && length <= MAX_DATAGRAM {
                        service.handle(Peer::Udp(address), false, &buffer[..length], &mut send);
                    }
            }
            Some(event) = web_inbox.recv() => match event {
                WebEvent::Opened(id, connection) => {
                    let ip = connection.remote_address().ip();
                    sessions.insert(id, (connection, ip));
                }
                WebEvent::Datagram(id, datagram) => {
                    let payload = datagram.payload();
                    if payload.len() <= MAX_DATAGRAM
                        && let Some((_, ip)) = sessions.get(&id) {
                            let peer = Peer::Web(id, *ip);
                            service.handle(peer, true, &payload, &mut send);
                        }
                }
                WebEvent::Closed(id) => {
                    if let Some((_, ip)) = sessions.remove(&id) {
                        service.disconnect(&Peer::Web(id, ip));
                    }
                }
            },
            _ = ticker.tick(), if service.active() => {
                let started = Instant::now();
                service.tick(&mut send);
                let took = started.elapsed();
                // Smoothed, so one slow tick does not flicker on the clients' debug displays.
                tick_cost += (took.as_micros() as f32 - tick_cost) * 0.05;
                service.set_tick_cost(tick_cost as u32);
                if took > SLOW_TICK && slow_reported.is_none_or(|at| at.elapsed() > SLOW_TICK_REPORTS) {
                    println!("A tick took {} ms; there are 16", took.as_millis());
                    slow_reported = Some(Instant::now());
                }
            }
            _ = tokio::signal::ctrl_c() => {
                println!("Shutting down");
                return Ok(());
            }
        }

        if !was_active && service.active() {
            // The ticker slept while there was nothing to do; do not replay that time.
            ticker.reset();
        }
        service.report();
    }
}

async fn receive(udp: &Option<UdpSocket>, buffer: &mut [u8]) -> std::io::Result<(usize, SocketAddr)> {
    match udp {
        Some(socket) => socket.recv_from(buffer).await,
        None => std::future::pending().await,
    }
}

/// One browser's session: forwards its datagrams until it closes.
async fn serve_session(id: u64, incoming: IncomingSession, events: mpsc::Sender<WebEvent>) {
    let Ok(request) = incoming.await else {
        return;
    };
    let Ok(connection) = request.accept().await else {
        return;
    };
    if events.send(WebEvent::Opened(id, connection.clone())).await.is_err() {
        return;
    }
    while let Ok(datagram) = connection.receive_datagram().await {
        // A full inbox means the game loop is behind: drop rather than queue without bound.
        let _ = events.try_send(WebEvent::Datagram(id, datagram));
    }
    let _ = events.send(WebEvent::Closed(id)).await;
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::net::Ipv6Addr;

    fn v6(text: &str) -> IpAddr {
        IpAddr::V6(text.parse::<Ipv6Addr>().unwrap())
    }

    #[test]
    fn addresses_are_rate_limited_by_household() {
        let v4 = |a, b, c, d| IpAddr::V4(Ipv4Addr::new(a, b, c, d));
        // IPv4: the address alone.
        assert_eq!(
            rate_key_of(v4(203, 0, 113, 5), false),
            rate_key_of(v4(203, 0, 113, 5), false)
        );
        assert_ne!(
            rate_key_of(v4(203, 0, 113, 5), false),
            rate_key_of(v4(203, 0, 113, 6), false)
        );
        assert!(rate_key_of(v4(203, 0, 113, 5), false).is_some());
        // IPv6: the /64.
        let home = rate_key_of(v6("2001:db8:1:2::1"), false);
        assert!(home.is_some());
        assert_eq!(home, rate_key_of(v6("2001:db8:1:2:ffff:ffff:ffff:ffff"), false));
        assert_ne!(home, rate_key_of(v6("2001:db8:1:3::1"), false));
        // An IPv4-mapped IPv6 address is the IPv4 address.
        assert_eq!(
            rate_key_of(v6("::ffff:203.0.113.5"), false),
            rate_key_of(v4(203, 0, 113, 5), false)
        );
        // Loopback is exempt, unless asked otherwise.
        for ip in [v4(127, 0, 0, 1), v4(127, 1, 2, 3), v6("::1"), v6("::ffff:127.0.0.1")] {
            assert_eq!(rate_key_of(ip, false), None, "{ip}");
            assert!(rate_key_of(ip, true).is_some(), "{ip}");
        }
        // Both kinds of peer have the address.
        let udp = Peer::Udp(SocketAddr::new(v4(203, 0, 113, 5), 4000));
        let web = Peer::Web(3, v4(203, 0, 113, 5));
        assert_eq!(udp.ip(), web.ip());
    }

    #[test]
    fn room_options_are_read() {
        let parse = |line: &str| Options::parse(line.split_whitespace().map(String::from), |_, _| Ok(false));
        let options = parse("--max-rooms 100 --limit-loopback --max-races 8 --udp-port 9000")
            .unwrap()
            .unwrap();
        assert_eq!(
            (
                options.max_rooms,
                options.max_races,
                options.limit_loopback,
                options.udp_port
            ),
            (100, 8, true, 9000)
        );
        let defaults = parse("").unwrap().unwrap();
        assert_eq!(
            (defaults.max_rooms, defaults.max_races, defaults.limit_loopback),
            (256, 32, false)
        );
        assert!(parse("--max-rooms 0").is_err());
        assert!(parse("--max-rooms 4097").is_err());
        assert!(parse("--max-races 257").is_err());
    }
}
