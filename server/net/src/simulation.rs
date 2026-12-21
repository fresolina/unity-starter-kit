//! What a game has to provide for the netcode to carry it. [`ClientCore`](crate::client::ClientCore)
//! and [`ServerCore`](crate::server::ServerCore) know nothing about the game beyond these traits;
//! the demo's arena ([`World`](crate::world::World)) is one implementation.

use crate::protocol::Reader;
use rapier3d::prelude::{Rotation, Vector};
use std::fmt::Debug;

/// One player's controls for one tick.
///
/// Clients outside Rust (the kit's C# client) never decode an input: they carry its bytes and
/// compare them. So the codec must be a bijection on [`SIZE`](Self::SIZE) bytes:
/// [`encode`](Self::encode) writes exactly `SIZE` bytes, [`decode`](Self::decode) never fails on
/// `SIZE` bytes, and `encode(decode(b)) == b` for every `b`. A decode that normalises (masks
/// unused button bits, clamps a stick) breaks that. [`export_world_abi!`](crate::export_world_abi)
/// generates a test of it in the game's crate.
pub trait PlayerInput: Copy + Eq + Default + Debug {
    /// Bytes [`encode`](Self::encode) writes: always the same, from 1 to
    /// [`MAX_INPUT_SIZE`](crate::protocol::MAX_INPUT_SIZE).
    const SIZE: usize;
    /// Appends the controls to a datagram. Always [`SIZE`](Self::SIZE) bytes, and few: every
    /// change is sent to every player.
    fn encode(&self, out: &mut Vec<u8>);
    /// Reads what [`encode`](Self::encode) wrote. None when the datagram ends too early.
    fn decode(reader: &mut Reader) -> Option<Self>;
}

/// A game's whole simulated world, advanced in ticks of [`TICK_DT`](crate::TICK_DT).
///
/// The netcode sends inputs, not positions, so everything rests on one promise: **the same state
/// and the same inputs give bit-identical results on every platform.** Use Rapier through
/// [`rapier3d`](crate::rapier3d) (it is built with `enhanced-determinism`), keep game rules to
/// `+ - * /` and `sqrt` or to the `libm` crate, and keep everything a rule reads in the world, in
/// its bytes and in its hash.
///
/// Cloning must give an exact copy: stepping it gives the same results as stepping the original.
pub trait Simulation: Clone {
    type Input: PlayerInput;

    /// Corrections of the drawn world up to this many metres are blended out; a larger one is
    /// shown at once. Faster games need more.
    const MAX_BLENDED_CORRECTION: f32 = 2.0;

    /// Identifies the rules and the fixed parts of the world (the map). Client and server only
    /// talk when theirs are equal, so change it whenever either changes.
    fn fingerprint(&self) -> u32;

    /// Steps taken so far. The input given "for tick t" drives the step from t to t+1.
    fn tick(&self) -> u32;
    fn step(&mut self);

    /// Bit per player slot in use.
    fn active_mask(&self) -> u16;
    /// Puts a player into the world, or takes them out, and clears the slot's input.
    fn set_player_active(&mut self, slot: usize, active: bool);
    /// What the player who has just been put into this slot sent about themselves when they
    /// connected: up to [`MAX_PROFILE`](crate::protocol::MAX_PROFILE) bytes, as anybody on the
    /// network may have written them. Optional.
    fn set_player_profile(&mut self, _slot: usize, _profile: &[u8]) {}
    fn input(&self, slot: usize) -> Self::Input;
    fn set_input(&mut self, slot: usize, input: Self::Input);

    /// Bodies that are drawn. Constant; the player in slot `s` is body `s`.
    fn body_count(&self) -> usize;
    /// Where a body is drawn.
    fn pose(&self, id: usize) -> (Vector, Rotation);
    /// The body was put where it is by the last step rather than moved there (a respawn, a
    /// teleport): drawing must not slide it from where it was, nor blend a correction into it.
    fn teleported(&self, _id: usize) -> bool {
        false
    }
    /// Bodies being simulated. For debug displays only.
    fn awake_count(&self) -> usize;

    /// A hash of everything that decides the world's future. Two peers with the same number at the
    /// same tick are in sync.
    fn sync_hash(&self) -> u32;

    /// The complete state, physics internals included, for a joining player: a world loaded from
    /// it steps bit-identically to this one.
    fn to_bytes(&self) -> Vec<u8>;
    /// Makes a world from [`to_bytes`](Self::to_bytes). `self` is any world of the same map, for
    /// the parts that never change. None when the bytes are not a state.
    fn load(&self, bytes: &[u8]) -> Option<Self>;

    /// A small snapshot that must fit one datagram, for
    /// [`request_keyframe`](crate::server::ServerCore::request_keyframe). Optional: without it
    /// keyframe requests do nothing, and nothing in normal play needs them.
    fn to_keyframe(&self) -> Option<Vec<u8>> {
        None
    }
    /// Builds the world of `tick` from a keyframe, depending on nothing but the bytes and the map.
    fn load_keyframe(&self, _tick: u32, _bytes: &[u8]) -> Option<Self> {
        None
    }

    fn is_active(&self, slot: usize) -> bool {
        self.active_mask() & (1 << slot) != 0
    }
}
