//! Shared netcode for the Acurati Starter Kit: the wire protocol and both ends of it, for any game
//! that implements [`Simulation`](simulation::Simulation), and the demo's deterministic Rapier world.
//! The server binary and the Unity plugin are thin shells around this crate,
//! so client and server run the same simulation code by construction.
//!
//! Nothing in here does I/O or reads a clock. Packets come in as byte slices and go out through
//! a callback or a queue, which is what lets the tests run a server and clients in one process.

pub mod client;
pub mod lobby;
pub mod protocol;
pub mod quant;
pub mod rooms;
pub mod scene;
pub mod server;
pub mod simulation;
#[doc(hidden)]
pub mod testing;
pub mod world;
pub mod world_abi;

pub use rapier3d;

/// Simulation steps per second. Part of the protocol: both ends must agree.
pub const TICK_HZ: u32 = 60;
/// Seconds per simulation step.
pub const TICK_DT: f32 = 1.0 / TICK_HZ as f32;
/// The server reports events at most every this many ticks (20 times a second), so a busy moment
/// costs a handful of packets rather than one per tick.
pub const REPORT_INTERVAL: u32 = 3;
/// Player slots. The world always holds this many player bodies and enables the ones in use, so
/// its structure never depends on who joined when.
pub const MAX_PLAYERS: usize = 16;
/// Largest datagram either end sends. Below the 1200-byte QUIC minimum MTU less its overhead, so
/// a keyframe fits one WebTransport datagram as well as one UDP packet.
pub const MAX_DATAGRAM: usize = 1100;
