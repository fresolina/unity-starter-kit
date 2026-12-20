//! Headless clients for trying a server without Unity, and for loading it:
//!
//!     cargo run --release -p lsk-server --example bots -- 127.0.0.1:7777 --count 8 --seconds 20
//!
//! Each bot is a full client (prediction and all) over UDP that runs around and jumps. At the end
//! every bot reports what its netcode did.

use lsk_net::client::{ClientCore, ClientState};
use lsk_net::world::{BUTTON_JUMP, Input, World};
use lsk_net::{MAX_DATAGRAM, TICK_DT};
use std::net::UdpSocket;
use std::time::{Duration, Instant};

struct Bot {
    client: ClientCore<World>,
    socket: UdpSocket,
    sent: usize,
    received: usize,
}

fn main() -> Result<(), String> {
    let mut args = std::env::args().skip(1);
    let address = args.next().ok_or("usage: bots <host:port> [--count n] [--seconds n]")?;
    let (mut count, mut seconds) = (1usize, 10u64);
    while let Some(name) = args.next() {
        let value = args.next().ok_or_else(|| format!("{name} needs a value"))?;
        match name.as_str() {
            "--count" => count = value.parse().map_err(|_| "--count takes a number")?,
            "--seconds" => seconds = value.parse().map_err(|_| "--seconds takes a number")?,
            _ => return Err(format!("unknown option {name}")),
        }
    }

    let mut bots = Vec::new();
    for index in 0..count {
        let socket = UdpSocket::bind("0.0.0.0:0").map_err(|e| e.to_string())?;
        socket
            .connect(&address)
            .map_err(|e| format!("cannot reach {address}: {e}"))?;
        socket.set_nonblocking(true).map_err(|e| e.to_string())?;
        let mut client = ClientCore::new(World::new());
        client.connect(0x5eed_0000 + index as u32);
        bots.push(Bot {
            client,
            socket,
            sent: 0,
            received: 0,
        });
    }

    let start = Instant::now();
    let mut last = start;
    let mut buffer = [0u8; MAX_DATAGRAM];
    while start.elapsed() < Duration::from_secs(seconds) {
        let now = Instant::now();
        let dt = (now - last).as_secs_f32();
        last = now;
        let tick = (start.elapsed().as_secs_f32() / TICK_DT) as u32;
        for (index, bot) in bots.iter_mut().enumerate() {
            while let Ok(length) = bot.socket.recv(&mut buffer) {
                bot.received += length;
                bot.client.receive(&buffer[..length]);
            }
            // Change direction every second, each bot on its own schedule.
            let phase = (tick / 60 + index as u32 * 5) % 6;
            let (move_x, move_z) = [(0, -127), (90, -90), (-127, 0), (0, 127), (127, 40), (-60, 127)][phase as usize];
            bot.client.set_input(Input {
                move_x,
                move_z,
                buttons: if tick % 80 < 4 { BUTTON_JUMP } else { 0 },
            });
            bot.client.update(dt);
            while let Some(packet) = bot.client.poll_send() {
                bot.sent += packet.len();
                let _ = bot.socket.send(&packet);
            }
        }
        std::thread::sleep(Duration::from_millis(4));
    }

    let elapsed = start.elapsed().as_secs_f32();
    for (index, bot) in bots.iter_mut().enumerate() {
        let stats = bot.client.stats();
        println!(
            "bot {index}: {:?} slot {} tick {} packets {} snapshots {} corrections {} ({} ticks replayed) round trip {:.0} ms, {:.0} B/s down {:.0} B/s up",
            bot.client.state(),
            bot.client.slot(),
            stats.tick,
            stats.packets,
            stats.snapshots,
            stats.corrections,
            stats.replayed_ticks,
            stats.round_trip_ms,
            bot.received as f32 / elapsed,
            bot.sent as f32 / elapsed,
        );
        bot.client.disconnect();
        while let Some(packet) = bot.client.poll_send() {
            let _ = bot.socket.send(&packet);
        }
    }
    if bots.iter().any(|bot| bot.client.state() != ClientState::Disconnected) {
        return Err("a bot never connected".into());
    }
    Ok(())
}
