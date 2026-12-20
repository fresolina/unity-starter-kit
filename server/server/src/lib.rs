//! A game server for any [`Simulation`]: the sockets and the clock around
//! `lsk_net::server::ServerCore`. A game's own server binary parses its options with
//! [`Options::parse`], makes its world, and calls [`run`].
//!
//! One thread does everything. Desktop clients talk plain UDP; browsers talk WebTransport
//! datagrams, which carry the same bytes. While nobody is connected the simulation does not run
//! at all, so an empty server costs nothing but its memory; the world is kept as it was left, and
//! whoever connects next finds it that way.

use lsk_net::server::ServerCore;
use lsk_net::simulation::Simulation;
use lsk_net::{MAX_DATAGRAM, MAX_PLAYERS, TICK_HZ};
use std::collections::HashMap;
use std::net::{Ipv4Addr, SocketAddr};
use std::time::Duration;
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
  --max-players <n>     Player slots, 1 to 16 (default 16)
  --cert <file>         TLS certificate chain for WebTransport, PEM
  --key <file>          Its private key, PEM
  --host <name>         Extra name or address for the self-signed certificate (repeatable)
  --keyframe-interval <seconds>
                        Put the server and every client on one common snapshot of the
                        world this often (default 0: never; nothing in normal play needs it)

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
        };
        let mut args = args;
        while let Some(name) = args.next() {
            if name == "--help" || name == "-h" {
                return Ok(None);
            }
            let value = args.next().ok_or_else(|| format!("{name} needs a value"))?;
            let number = || {
                value
                    .parse::<u16>()
                    .map_err(|_| format!("{name}: '{value}' is not a number from 0 to 65535"))
            };
            match name.as_str() {
                "--udp-port" => options.udp_port = number()?,
                "--web-port" => options.web_port = number()?,
                "--max-players" => {
                    options.max_players = number()? as usize;
                    if !(1..=MAX_PLAYERS).contains(&options.max_players) {
                        return Err(format!("--max-players must be from 1 to {MAX_PLAYERS}"));
                    }
                }
                "--cert" => options.cert = Some(value),
                "--key" => options.key = Some(value),
                "--host" => options.hosts.push(value),
                "--keyframe-interval" => options.keyframe_interval = number()? as u32,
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
#[derive(Clone, Copy, PartialEq, Eq, Hash)]
enum Peer {
    Udp(SocketAddr),
    Web(u64),
}

enum WebEvent {
    Opened(u64, Connection),
    Datagram(u64, Datagram),
    Closed(u64),
}

/// Serves `world` until the process is told to stop (Ctrl+C).
pub fn run<S: Simulation>(options: Options, world: S) -> Result<(), String> {
    tokio::runtime::Builder::new_current_thread()
        .enable_all()
        .build()
        .map_err(|e| format!("cannot start: {e}"))?
        .block_on(serve(options, world))
}

async fn serve<S: Simulation>(options: Options, world: S) -> Result<(), String> {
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

    let mut server = ServerCore::<Peer, S>::new(world, options.max_players);
    server.set_description(&options.description);
    server.set_keyframe_interval(options.keyframe_interval * TICK_HZ);
    let mut desyncs = 0;
    let mut tick_cost = 0.0f32;
    let mut sessions: HashMap<u64, Connection> = HashMap::new();
    let mut players = 0;
    let mut ticker = tokio::time::interval(Duration::from_secs_f64(1.0 / TICK_HZ as f64));
    // After a hiccup, catch up: the clients' clocks did not stop.
    ticker.set_missed_tick_behavior(MissedTickBehavior::Burst);
    let mut buffer = [0u8; 2048];

    loop {
        let mut send = |peer: &Peer, bytes: &[u8]| match peer {
            // A full socket buffer drops the datagram, which the protocol is built to survive.
            Peer::Udp(address) => {
                if let Some(udp) = &udp {
                    let _ = udp.try_send_to(bytes, *address);
                }
            }
            Peer::Web(id) => {
                if let Some(connection) = sessions.get(id) {
                    let _ = connection.send_datagram(bytes);
                }
            }
        };

        tokio::select! {
            received = receive(&udp, &mut buffer) => {
                // Errors here are ICMP noise from clients that went away.
                if let Ok((length, address)) = received
                    && length <= MAX_DATAGRAM {
                        server.handle_packet(Peer::Udp(address), false, &buffer[..length], &mut send);
                    }
            }
            Some(event) = web_inbox.recv() => match event {
                WebEvent::Opened(id, connection) => {
                    sessions.insert(id, connection);
                }
                WebEvent::Datagram(id, datagram) => {
                    let payload = datagram.payload();
                    if payload.len() <= MAX_DATAGRAM {
                        server.handle_packet(Peer::Web(id), true, &payload, &mut send);
                    }
                }
                WebEvent::Closed(id) => {
                    server.disconnect_peer(&Peer::Web(id));
                    sessions.remove(&id);
                }
            },
            _ = ticker.tick(), if players > 0 => {
                let started = std::time::Instant::now();
                server.tick(&mut send);
                // Smoothed, so one slow tick does not flicker on the clients' debug displays.
                tick_cost += (started.elapsed().as_micros() as f32 - tick_cost) * 0.05;
                server.set_tick_cost(tick_cost as u32);
            }
            _ = tokio::signal::ctrl_c() => {
                println!("Shutting down");
                return Ok(());
            }
        }

        let now = server.player_count();
        if now != players {
            if players == 0 {
                // The ticker slept while the server was empty; do not replay that time.
                ticker.reset();
            }
            println!("Players: {now}");
            players = now;
        }
        let stats = server.stats();
        if stats.desyncs != desyncs {
            // Should never happen: the clients run this same code. Worth knowing when it does.
            println!(
                "A client's world differed from ours; it was sent the state again ({} so far)",
                stats.desyncs
            );
            desyncs = stats.desyncs;
        }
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
