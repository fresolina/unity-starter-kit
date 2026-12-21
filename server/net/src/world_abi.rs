//! The C interface of a game's world, for clients that run the protocol in another language (the
//! kit's C# client): the world is the only part of a client that must be Rust, because only the
//! same code gives the server's results bit for bit. Everything else (sockets, handshake, inputs,
//! state transfer, prediction and rollback) is the client's, from `server/PROTOCOL.md`.
//!
//! A game exports its world with [`export_world_abi!`](crate::export_world_abi), which makes
//! twenty `extern "C"` functions named after a prefix (`lsk_world_step` for the prefix `lsk`).
//! The functions here are what they call; they are generic over any [`Simulation`].
//!
//! # Pointer and slice rules
//!
//! - A byte slice crosses as a pointer and a length. A length of 0 is the empty slice whatever the
//!   pointer (C# passes a null pointer for an empty span), so an empty profile is applied as
//!   `set_player_profile(slot, &[])`, exactly as the server applies it, and `new(null, 0)` is
//!   empty game data.
//! - A null world handle, a null output pointer, or a null pointer with a length above 0 makes a
//!   call do nothing (returning 0 where it returns a value), with two exceptions: `save` returns
//!   the state's length also when the buffer is null or too small (writing nothing: the size
//!   query), and `predict` with an empty input (length 0) steps with the slot's input unchanged.
//! - An input is exactly [`PlayerInput::SIZE`] bytes: `set_input`, `get_input` and `predict` take
//!   its length too and do nothing (`predict` returns 0) when it is any other length (but 0 for
//!   `predict`), so a short buffer is never read or written past its end.
//! - `copy(w, w)` does nothing; `load` and `load_keyframe` may name the same world as destination
//!   and basis.
//! - A slot of [`MAX_PLAYERS`] or more is ignored.
//! - One thread at a time per world.

use crate::protocol::{MAX_INPUT_SIZE, MAX_PROFILE, Reader, VERSION};
use crate::simulation::{PlayerInput, Simulation};
use crate::{MAX_PLAYERS, TICK_HZ};
use rapier3d::prelude::{Rotation, Vector};

/// Bumped when a function or struct of this interface changes.
pub const WORLD_ABI: u32 = 1;

/// Pose flag: a prop, or a player slot in use.
pub const POSE_ACTIVE: u32 = 1;
/// Pose flag: [`Simulation::teleported`].
pub const POSE_TELEPORTED: u32 = 2;

/// What a client checks before using a world library. Matches `NativeWorldInfo` in C#.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct LskWorldInfo {
    /// [`WORLD_ABI`].
    pub abi: u32,
    /// [`VERSION`] the library was built with.
    pub protocol_version: u32,
    /// [`TICK_HZ`].
    pub tick_hz: u32,
    /// [`MAX_PLAYERS`].
    pub max_players: u32,
    /// [`PlayerInput::SIZE`].
    pub input_size: u32,
    /// [`Simulation::body_count`]; the player in slot `s` is body `s`.
    pub body_count: u32,
    /// [`Simulation::fingerprint`] of this world.
    pub fingerprint: u32,
    /// [`Simulation::MAX_BLENDED_CORRECTION`].
    pub max_blended_correction: f32,
}

// The C# structs are declared with the same sizes; NetworkTests checks them on that side.
const _: () = assert!(size_of::<LskWorldInfo>() == 32 && size_of::<LskPose>() == 32);

/// One body's pose of the current tick, in the game's drawing space. 32 bytes; matches
/// `NetworkPose` in C#.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct LskPose {
    pub position: [f32; 3],
    /// Quaternion x, y, z, w.
    pub rotation: [f32; 4],
    /// [`POSE_ACTIVE`], [`POSE_TELEPORTED`].
    pub flags: u32,
}

/// Turns the simulation's pose into the game's drawing space (Unity's flips z).
pub type PoseConverter = fn(Vector, Rotation) -> ([f32; 3], [f32; 4]);

/// The bytes at `(ptr, len)`: the empty slice for `len == 0` whatever the pointer, None for a
/// null pointer with bytes.
///
/// # Safety
/// A non-null `ptr` must point at `len` readable bytes that outlive the slice.
pub unsafe fn slice<'a>(ptr: *const u8, len: u32) -> Option<&'a [u8]> {
    if len == 0 {
        Some(&[])
    } else if ptr.is_null() {
        None
    } else {
        Some(unsafe { std::slice::from_raw_parts(ptr, len as usize) })
    }
}

/// # Safety
/// `data`: see [`slice`].
pub unsafe fn new<S: Simulation>(data: *const u8, len: u32, make: impl Fn(&[u8]) -> Option<S>) -> *mut S {
    match unsafe { slice(data, len) }.and_then(make) {
        Some(world) => Box::into_raw(Box::new(world)),
        None => std::ptr::null_mut(),
    }
}

/// # Safety
/// `world` must come from [`new`] or [`clone`] of the same `S` and not be used afterwards.
pub unsafe fn free<S>(world: *mut S) {
    if !world.is_null() {
        drop(unsafe { Box::from_raw(world) });
    }
}

/// # Safety
/// A non-null `world` must be a live world; a non-null `out` must be writable.
pub unsafe fn info<S: Simulation>(world: *const S, out: *mut LskWorldInfo) {
    let (Some(world), Some(out)) = (unsafe { world.as_ref() }, unsafe { out.as_mut() }) else {
        return;
    };
    *out = LskWorldInfo {
        abi: WORLD_ABI,
        protocol_version: VERSION as u32,
        tick_hz: TICK_HZ,
        max_players: MAX_PLAYERS as u32,
        input_size: S::Input::SIZE as u32,
        body_count: world.body_count() as u32,
        fingerprint: world.fingerprint(),
        max_blended_correction: S::MAX_BLENDED_CORRECTION,
    };
}

/// A new world sharing nothing mutable with `source`: what the game data made is parsed once.
///
/// # Safety
/// A non-null `source` must be a live world.
pub unsafe fn clone<S: Simulation>(source: *const S) -> *mut S {
    match unsafe { source.as_ref() } {
        Some(world) => Box::into_raw(Box::new(world.clone())),
        None => std::ptr::null_mut(),
    }
}

/// Makes `destination` an exact copy of `source`: both step bit-identically from here.
///
/// # Safety
/// Non-null pointers must be live worlds.
pub unsafe fn copy<S: Simulation>(destination: *mut S, source: *const S) {
    if destination.cast_const() == source {
        return;
    }
    if let (Some(destination), Some(source)) = (unsafe { destination.as_mut() }, unsafe { source.as_ref() }) {
        destination.clone_from(source);
    }
}

/// Replaces `destination` with what `make` builds from `basis`, which may be the same world.
/// 1 when it was built, 0 when not (`destination` unchanged).
unsafe fn replace<S: Simulation>(destination: *mut S, basis: *const S, make: impl FnOnce(&S) -> Option<S>) -> u32 {
    if destination.is_null() {
        return 0;
    }
    // The borrow of the basis ends here, before the destination (possibly the same world) is
    // written.
    let Some(made) = (unsafe { basis.as_ref() }).and_then(make) else {
        return 0;
    };
    unsafe { *destination = made };
    1
}

/// `*destination = basis.load(bytes)`: 1, or 0 when the bytes are not a state.
///
/// # Safety
/// Non-null pointers must be live worlds; `bytes`: see [`slice`].
pub unsafe fn load<S: Simulation>(destination: *mut S, basis: *const S, bytes: *const u8, len: u32) -> u32 {
    let Some(bytes) = (unsafe { slice(bytes, len) }) else {
        return 0;
    };
    unsafe { replace(destination, basis, |basis| basis.load(bytes)) }
}

/// [`Simulation::to_bytes`] into `buffer` if it fits. Returns the length in any case (0 for a null
/// world).
///
/// # Safety
/// A non-null `world` must be a live world; a non-null `buffer` must have `capacity` writable bytes.
pub unsafe fn save<S: Simulation>(world: *const S, buffer: *mut u8, capacity: u32) -> u32 {
    let Some(world) = (unsafe { world.as_ref() }) else {
        return 0;
    };
    let bytes = world.to_bytes();
    if !buffer.is_null() && bytes.len() <= capacity as usize {
        unsafe { std::ptr::copy_nonoverlapping(bytes.as_ptr(), buffer, bytes.len()) };
    }
    bytes.len() as u32
}

/// `*destination = basis.load_keyframe(tick, bytes)`: 1, or 0 when the bytes are not a keyframe.
///
/// # Safety
/// As [`load`].
pub unsafe fn load_keyframe<S: Simulation>(
    destination: *mut S,
    basis: *const S,
    tick: u32,
    bytes: *const u8,
    len: u32,
) -> u32 {
    let Some(bytes) = (unsafe { slice(bytes, len) }) else {
        return 0;
    };
    unsafe { replace(destination, basis, |basis| basis.load_keyframe(tick, bytes)) }
}

/// # Safety
/// A non-null `world` must be a live world.
pub unsafe fn tick<S: Simulation>(world: *const S) -> u32 {
    unsafe { world.as_ref() }.map_or(0, Simulation::tick)
}

/// # Safety
/// A non-null `world` must be a live world.
pub unsafe fn sync_hash<S: Simulation>(world: *const S) -> u32 {
    unsafe { world.as_ref() }.map_or(0, Simulation::sync_hash)
}

/// # Safety
/// A non-null `world` must be a live world.
pub unsafe fn active_mask<S: Simulation>(world: *const S) -> u32 {
    unsafe { world.as_ref() }.map_or(0, |world| world.active_mask() as u32)
}

/// # Safety
/// A non-null `world` must be a live world.
pub unsafe fn awake_count<S: Simulation>(world: *const S) -> u32 {
    unsafe { world.as_ref() }.map_or(0, |world| world.awake_count() as u32)
}

/// # Safety
/// A non-null `world` must be a live world.
pub unsafe fn set_active<S: Simulation>(world: *mut S, slot: u32, active: u32) {
    if let Some(world) = unsafe { world.as_mut() }
        && (slot as usize) < MAX_PLAYERS
    {
        world.set_player_active(slot as usize, active != 0);
    }
}

/// [`Simulation::set_player_profile`] with at most [`MAX_PROFILE`] bytes.
///
/// # Safety
/// A non-null `world` must be a live world; `bytes`: see [`slice`].
pub unsafe fn set_profile<S: Simulation>(world: *mut S, slot: u32, bytes: *const u8, len: u32) {
    if let (Some(world), Some(profile)) = (unsafe { world.as_mut() }, unsafe { slice(bytes, len) })
        && (slot as usize) < MAX_PLAYERS
    {
        world.set_player_profile(slot as usize, &profile[..profile.len().min(MAX_PROFILE)]);
    }
}

/// Decodes an input from `(input, len)`; None unless `len` is [`PlayerInput::SIZE`].
///
/// # Safety
/// `input`: see [`slice`].
unsafe fn read_input<I: PlayerInput>(input: *const u8, len: u32) -> Option<I> {
    if len as usize != I::SIZE {
        return None;
    }
    let bytes = unsafe { slice(input, len) }?;
    I::decode(&mut Reader::new(bytes))
}

/// The slot's input from [`PlayerInput::SIZE`] bytes; nothing when `len` is any other length.
///
/// # Safety
/// A non-null `world` must be a live world; `input`: see [`slice`].
pub unsafe fn set_input<S: Simulation>(world: *mut S, slot: u32, input: *const u8, len: u32) {
    if let (Some(world), Some(input)) = (unsafe { world.as_mut() }, unsafe { read_input(input, len) })
        && (slot as usize) < MAX_PLAYERS
    {
        world.set_input(slot as usize, input);
    }
}

/// Writes the slot's input as [`PlayerInput::SIZE`] bytes; nothing when `len` is any other
/// length.
///
/// # Safety
/// A non-null `world` must be a live world; a non-null `out` must have `len` writable bytes.
pub unsafe fn get_input<S: Simulation>(world: *const S, slot: u32, out: *mut u8, len: u32) {
    let Some(world) = (unsafe { world.as_ref() }) else {
        return;
    };
    if out.is_null() || len as usize != S::Input::SIZE || slot as usize >= MAX_PLAYERS {
        return;
    }
    let mut bytes = [0u8; MAX_INPUT_SIZE];
    let mut encoded = Vec::with_capacity(MAX_INPUT_SIZE);
    world.input(slot as usize).encode(&mut encoded);
    let size = S::Input::SIZE.min(encoded.len());
    bytes[..size].copy_from_slice(&encoded[..size]);
    unsafe { std::ptr::copy_nonoverlapping(bytes.as_ptr(), out, S::Input::SIZE) };
}

/// # Safety
/// A non-null `world` must be a live world.
pub unsafe fn step<S: Simulation>(world: *mut S) {
    if let Some(world) = unsafe { world.as_mut() } {
        world.step();
    }
}

/// One predicted tick in one call: the slot's input (when the slot is a player's), a step, and
/// the sync hash after it. An empty input (`len` 0) steps with the slot's input unchanged; an
/// input of any length but 0 and [`PlayerInput::SIZE`], or one that does not decode, does nothing
/// and returns 0.
///
/// # Safety
/// As [`set_input`].
pub unsafe fn predict<S: Simulation>(world: *mut S, slot: u32, input: *const u8, len: u32) -> u32 {
    let Some(world) = (unsafe { world.as_mut() }) else {
        return 0;
    };
    if len != 0 {
        let Some(input) = (unsafe { read_input(input, len) }) else {
            return 0;
        };
        if (slot as usize) < MAX_PLAYERS {
            world.set_input(slot as usize, input);
        }
    }
    world.step();
    world.sync_hash()
}

/// Writes the pose of every body (up to `capacity`) as of the current tick, not interpolated,
/// converted by `convert`, and returns how many were written.
///
/// # Safety
/// A non-null `world` must be a live world; a non-null `out` must have `capacity` writable poses.
pub unsafe fn read_poses<S: Simulation>(
    world: *const S,
    out: *mut LskPose,
    capacity: u32,
    convert: PoseConverter,
) -> u32 {
    let Some(world) = (unsafe { world.as_ref() }) else {
        return 0;
    };
    if out.is_null() {
        return 0;
    }
    let count = world.body_count().min(capacity as usize);
    for id in 0..count {
        let (position, rotation) = world.pose(id);
        let (position, rotation) = convert(position, rotation);
        let mut flags = 0;
        if id >= MAX_PLAYERS || world.is_active(id) {
            flags |= POSE_ACTIVE;
        }
        if world.teleported(id) {
            flags |= POSE_TELEPORTED;
        }
        unsafe {
            out.add(id).write(LskPose {
                position,
                rotation,
                flags,
            });
        }
    }
    count as u32
}

/// Checks the codec rule of [`PlayerInput`] (`encode(decode(b)) == b`, `SIZE` bytes each way):
/// every value when `SIZE` is at most 3 bytes, else a million seeded random ones. Called by the
/// test [`export_world_abi!`](crate::export_world_abi) generates in the game's crate.
pub fn check_input_round_trip<I: PlayerInput>() {
    let size = I::SIZE;
    assert!((1..=MAX_INPUT_SIZE).contains(&size), "PlayerInput::SIZE is {size}");
    let check = |bytes: &[u8]| {
        let input = I::decode(&mut Reader::new(bytes))
            .unwrap_or_else(|| panic!("decode fails on {bytes:02x?}: PlayerInput must read every SIZE bytes"));
        let mut encoded = Vec::new();
        input.encode(&mut encoded);
        assert_eq!(
            encoded, bytes,
            "encode(decode(b)) != b: clients compare inputs as bytes, so the codec must not change any"
        );
    };
    let mut bytes = vec![0u8; size];
    if size <= 3 {
        for value in 0..1u32 << (8 * size) {
            bytes.copy_from_slice(&value.to_le_bytes()[..size]);
            check(&bytes);
        }
    } else {
        let mut rng = 0x9E37_79B9_7F4A_7C15u64;
        for _ in 0..1_000_000 {
            for byte in &mut bytes {
                rng ^= rng << 13;
                rng ^= rng >> 7;
                rng ^= rng << 17;
                *byte = (rng >> 56) as u8;
            }
            check(&bytes);
        }
    }
}

/// Exports a game's world as the twenty functions of the world interface, named after a prefix:
///
/// ```ignore
/// lsk_net::export_world_abi! {
///     prefix: "lsk",
///     world: lsk_net::world::World,
///     // The game's data (a map) to an untouched world; None: not a world of this game.
///     new: |_data: &[u8]| Some(lsk_net::world::World::new()),
///     // The simulation's pose in the game's drawing space: Unity's has z flipped.
///     pose: |p: Vector, r: Rotation| ([p.x, p.y, -p.z], [-r.x, -r.y, r.z, r.w]),
/// }
/// ```
///
/// gives `lsk_world_abi`, `lsk_world_new`, `lsk_world_free`, `lsk_world_info`, `lsk_world_clone`,
/// `lsk_world_copy`, `lsk_world_load`, `lsk_world_save`, `lsk_world_load_keyframe`,
/// `lsk_world_tick`, `lsk_world_sync_hash`, `lsk_world_active_mask`, `lsk_world_set_active`,
/// `lsk_world_set_profile`, `lsk_world_set_input`, `lsk_world_get_input`, `lsk_world_step`,
/// `lsk_world_predict`, `lsk_world_read_poses` and `lsk_world_awake_count` (see `server/PROTOCOL.md`,
/// "Versions and compatibility", for their signatures). It also checks at compile time that the
/// input fits the protocol, and adds a test that its codec is a bijection. Use it once per crate.
#[macro_export]
macro_rules! export_world_abi {
    (prefix: $prefix:literal, world: $world:ty, new: $new:expr, pose: $pose:expr $(,)?) => {
        const _: () = {
            let size = <<$world as $crate::simulation::Simulation>::Input as $crate::simulation::PlayerInput>::SIZE;
            assert!(
                size >= 1 && size <= $crate::protocol::MAX_INPUT_SIZE,
                "PlayerInput::SIZE must be 1 to 31"
            );
        };

        // In the caller's own scope, not a module of its own, so that `$world` names what it
        // names where the macro is used (a type imported there, say).
        #[cfg(test)]
        #[test]
        fn __lsk_world_abi_input_codec_is_a_bijection() {
            $crate::world_abi::check_input_round_trip::<<$world as $crate::simulation::Simulation>::Input>();
        }

        const _: () = {
            use $crate::rapier3d::prelude::{Rotation, Vector};
            use $crate::world_abi as abi;
            type W = $world;

            fn convert(position: Vector, rotation: Rotation) -> ([f32; 3], [f32; 4]) {
                let pose: fn(Vector, Rotation) -> ([f32; 3], [f32; 4]) = $pose;
                pose(position, rotation)
            }

            #[unsafe(export_name = concat!($prefix, "_world_abi"))]
            extern "C" fn world_abi() -> u32 {
                abi::WORLD_ABI
            }
            #[unsafe(export_name = concat!($prefix, "_world_new"))]
            unsafe extern "C" fn world_new(data: *const u8, len: u32) -> *mut W {
                let make: fn(&[u8]) -> Option<W> = $new;
                unsafe { abi::new(data, len, make) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_free"))]
            unsafe extern "C" fn world_free(world: *mut W) {
                unsafe { abi::free(world) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_info"))]
            unsafe extern "C" fn world_info(world: *const W, out: *mut abi::LskWorldInfo) {
                unsafe { abi::info(world, out) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_clone"))]
            unsafe extern "C" fn world_clone(source: *const W) -> *mut W {
                unsafe { abi::clone(source) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_copy"))]
            unsafe extern "C" fn world_copy(destination: *mut W, source: *const W) {
                unsafe { abi::copy(destination, source) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_load"))]
            unsafe extern "C" fn world_load(destination: *mut W, basis: *const W, bytes: *const u8, len: u32) -> u32 {
                unsafe { abi::load(destination, basis, bytes, len) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_save"))]
            unsafe extern "C" fn world_save(world: *const W, buffer: *mut u8, capacity: u32) -> u32 {
                unsafe { abi::save(world, buffer, capacity) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_load_keyframe"))]
            unsafe extern "C" fn world_load_keyframe(
                destination: *mut W,
                basis: *const W,
                tick: u32,
                bytes: *const u8,
                len: u32,
            ) -> u32 {
                unsafe { abi::load_keyframe(destination, basis, tick, bytes, len) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_tick"))]
            unsafe extern "C" fn world_tick(world: *const W) -> u32 {
                unsafe { abi::tick(world) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_sync_hash"))]
            unsafe extern "C" fn world_sync_hash(world: *const W) -> u32 {
                unsafe { abi::sync_hash(world) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_active_mask"))]
            unsafe extern "C" fn world_active_mask(world: *const W) -> u32 {
                unsafe { abi::active_mask(world) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_set_active"))]
            unsafe extern "C" fn world_set_active(world: *mut W, slot: u32, active: u32) {
                unsafe { abi::set_active(world, slot, active) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_set_profile"))]
            unsafe extern "C" fn world_set_profile(world: *mut W, slot: u32, bytes: *const u8, len: u32) {
                unsafe { abi::set_profile(world, slot, bytes, len) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_set_input"))]
            unsafe extern "C" fn world_set_input(world: *mut W, slot: u32, input: *const u8, len: u32) {
                unsafe { abi::set_input(world, slot, input, len) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_get_input"))]
            unsafe extern "C" fn world_get_input(world: *const W, slot: u32, out: *mut u8, len: u32) {
                unsafe { abi::get_input(world, slot, out, len) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_step"))]
            unsafe extern "C" fn world_step(world: *mut W) {
                unsafe { abi::step(world) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_predict"))]
            unsafe extern "C" fn world_predict(world: *mut W, slot: u32, input: *const u8, len: u32) -> u32 {
                unsafe { abi::predict(world, slot, input, len) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_read_poses"))]
            unsafe extern "C" fn world_read_poses(world: *const W, out: *mut abi::LskPose, capacity: u32) -> u32 {
                unsafe { abi::read_poses(world, out, capacity, convert) }
            }
            #[unsafe(export_name = concat!($prefix, "_world_awake_count"))]
            unsafe extern "C" fn world_awake_count(world: *const W) -> u32 {
                unsafe { abi::awake_count(world) }
            }
        };
    };
}

/// Unity's coordinates: left-handed, z flipped against the simulation's.
pub fn unity_pose(position: Vector, rotation: Rotation) -> ([f32; 3], [f32; 4]) {
    (
        [position.x, position.y, -position.z],
        [-rotation.x, -rotation.y, rotation.z, rotation.w],
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::world::{Input, World};
    use std::ptr::{null, null_mut};

    crate::export_world_abi! {
        prefix: "lsk_abi_test",
        // A name imported here: the macro's own test must find it too.
        world: World,
        new: |_data: &[u8]| Some(crate::world::World::new()),
        pose: crate::world_abi::unity_pose,
    }

    fn input(move_x: i8, buttons: u8) -> [u8; 3] {
        [move_x as u8, 0, buttons]
    }

    fn make() -> *mut World {
        let world = unsafe { new(null(), 0, |_| Some(World::new())) };
        assert!(!world.is_null(), "empty game data is a world");
        world
    }

    /// A world with a player that has been running about.
    fn busy() -> *mut World {
        let world = make();
        unsafe {
            set_active(world, 2, 1);
            for tick in 0..90 {
                predict(
                    world,
                    2,
                    input(if tick < 40 { 127 } else { -90 }, (tick % 30 == 0) as u8).as_ptr(),
                    3,
                );
            }
        }
        world
    }

    fn bytes(world: *const World) -> Vec<u8> {
        unsafe { &*world }.to_bytes()
    }

    #[test]
    fn a_clone_and_a_copy_step_exactly_like_the_original() {
        let original = busy();
        unsafe {
            let cloned = clone(original);
            let copied = make();
            copy(copied, original);
            for world in [original, cloned, copied] {
                for _ in 0..30 {
                    predict(world, 2, input(50, 1).as_ptr(), 3);
                }
            }
            assert_eq!(bytes(cloned), bytes(original));
            assert_eq!(bytes(copied), bytes(original));
            for world in [original, cloned, copied] {
                free(world);
            }
        }
    }

    #[test]
    fn predict_is_an_input_a_step_and_a_hash() {
        let (a, b) = (busy(), busy());
        unsafe {
            let hash = predict(a, 2, input(-127, 1).as_ptr(), 3);
            set_input(b, 2, input(-127, 1).as_ptr(), 3);
            step(b);
            assert_eq!(hash, sync_hash(b));
            assert_eq!((tick(a), sync_hash(a)), (tick(b), sync_hash(b)));
            let mut read = [0u8; 3];
            get_input(a, 2, read.as_mut_ptr(), 3);
            assert_eq!(read, input(-127, 1));
            free(a);
            free(b);
        }
    }

    #[test]
    fn an_input_of_the_wrong_length_is_never_read_or_written() {
        let (a, b) = (busy(), busy());
        unsafe {
            let before = bytes(a);
            let long = [9u8, 9, 9, 9];
            set_input(a, 2, long.as_ptr(), 2);
            set_input(a, 2, long.as_ptr(), 4);
            set_input(a, 2, null(), 3);
            assert_eq!(predict(a, 2, long.as_ptr(), 2), 0);
            assert_eq!(predict(a, 2, null(), 3), 0);
            assert_eq!(bytes(a), before, "nothing set, nothing stepped");

            let mut read = [0xEEu8; 4];
            get_input(a, 2, read.as_mut_ptr(), 2);
            get_input(a, 2, read.as_mut_ptr(), 4);
            assert_eq!(read, [0xEE; 4], "nothing written");

            // An empty input steps with the slot's input unchanged, whatever the pointer.
            let hash = predict(a, 2, null(), 0);
            step(b);
            assert_eq!((tick(a), hash), (tick(b), sync_hash(b)));
            free(a);
            free(b);
        }
    }

    #[test]
    fn a_saved_world_loads_and_a_keyframe_loads() {
        let original = busy();
        unsafe {
            let size = save(original, null_mut(), 0);
            assert!(size > 0);
            let mut buffer = vec![0u8; size as usize];
            assert_eq!(save(original, buffer.as_mut_ptr(), size), size);
            let loaded = make();
            assert_eq!(
                load(loaded, loaded, buffer.as_ptr(), size),
                1,
                "basis and destination may be one"
            );
            assert_eq!(bytes(loaded), bytes(original));
            // Not a state: the destination is left alone.
            assert_eq!(load(loaded, loaded, [1u8, 2, 3].as_ptr(), 3), 0);
            assert_eq!(bytes(loaded), bytes(original));

            let keyframe = (*original).to_keyframe().unwrap();
            let from_keyframe = make();
            let at = tick(original);
            assert_eq!(
                load_keyframe(from_keyframe, loaded, at, keyframe.as_ptr(), keyframe.len() as u32),
                1
            );
            let expected = (*original).load_keyframe(at, &keyframe).unwrap();
            assert_eq!(bytes(from_keyframe), expected.to_bytes());
            assert_eq!(load_keyframe(from_keyframe, loaded, at, [9u8].as_ptr(), 1), 0);
            for world in [original, loaded, from_keyframe] {
                free(world);
            }
        }
    }

    #[test]
    fn every_body_has_a_pose_in_unity_space() {
        let world = busy();
        unsafe {
            let count = (*world).body_count();
            let mut poses = vec![LskPose::default(); count + 3];
            assert_eq!(
                read_poses(world, poses.as_mut_ptr(), poses.len() as u32, unity_pose),
                count as u32
            );
            for (id, pose) in poses.iter().take(count).enumerate() {
                let (p, r) = (*world).pose(id);
                assert_eq!(pose.position, [p.x, p.y, -p.z]);
                assert_eq!(pose.rotation, [-r.x, -r.y, r.z, r.w]);
                let active = id >= MAX_PLAYERS || id == 2;
                assert_eq!(pose.flags, if active { POSE_ACTIVE } else { 0 }, "body {id}");
            }
            assert_eq!(read_poses(world, poses.as_mut_ptr(), 4, unity_pose), 4);
            let mut info = LskWorldInfo::default();
            super::info(world, &mut info);
            assert_eq!(
                info,
                LskWorldInfo {
                    abi: WORLD_ABI,
                    protocol_version: VERSION as u32,
                    tick_hz: 60,
                    max_players: 16,
                    input_size: 3,
                    body_count: count as u32,
                    fingerprint: (*world).fingerprint(),
                    max_blended_correction: 2.0,
                }
            );
            free(world);
        }
    }

    /// A world whose sync hash includes the profiles, to see an empty one applied.
    #[derive(Clone)]
    struct Profiled {
        world: World,
        profiles: Vec<Option<Vec<u8>>>,
    }

    impl Simulation for Profiled {
        type Input = Input;
        fn fingerprint(&self) -> u32 {
            1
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
            self.profiles[slot] = Some(profile.to_vec());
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
            0
        }
        fn sync_hash(&self) -> u32 {
            let set = self.profiles.iter().filter(|profile| profile.is_some()).count() as u32;
            Simulation::sync_hash(&self.world) ^ set
        }
        fn to_bytes(&self) -> Vec<u8> {
            Vec::new()
        }
        fn load(&self, _: &[u8]) -> Option<Self> {
            None
        }
    }

    #[test]
    fn an_empty_profile_is_applied_whatever_the_pointer() {
        let blank = Profiled {
            world: World::new(),
            profiles: vec![None; MAX_PLAYERS],
        };
        let mut expected = blank.clone();
        expected.set_player_profile(4, &[]);
        let world = Box::into_raw(Box::new(blank.clone()));
        unsafe {
            set_profile(world, 4, null(), 0);
            assert_eq!(sync_hash(world), expected.sync_hash());
            assert_ne!(sync_hash(world), blank.sync_hash(), "the test cannot tell");
            // A null pointer with bytes is no profile at all; a profile is cut to 48 bytes.
            set_profile(world, 5, null(), 3);
            assert!((&*world).profiles[5].is_none());
            let long = [7u8; 60];
            set_profile(world, 6, long.as_ptr(), 60);
            assert_eq!((&*world).profiles[6].as_deref(), Some(&long[..MAX_PROFILE]));
            set_profile(world, MAX_PLAYERS as u32, long.as_ptr(), 1);
            free(world);
        }
    }

    #[test]
    fn null_handles_and_self_copies_do_nothing() {
        let world = busy();
        let before = bytes(world);
        unsafe {
            copy(world, world);
            assert_eq!(bytes(world), before);
            let none: *mut World = null_mut();
            copy(none, world);
            copy(world, none);
            assert_eq!(bytes(world), before);
            assert_eq!(
                (tick(none), sync_hash(none), active_mask(none), awake_count(none)),
                (0, 0, 0, 0)
            );
            assert_eq!(predict(none, 0, input(1, 0).as_ptr(), 3), 0);
            assert_eq!(save(none, null_mut(), 0), 0);
            assert_eq!(load(none, world, [0u8].as_ptr(), 1), 0);
            assert_eq!(load(world, none, [0u8].as_ptr(), 1), 0);
            assert!(clone(none).is_null());
            set_input(none, 0, input(1, 0).as_ptr(), 3);
            step(none);
            set_active(none, 0, 1);
            free(none);
            let mut info = LskWorldInfo::default();
            super::info(none, &mut info);
            assert_eq!(info, LskWorldInfo::default());
            assert_eq!(read_poses(none, null_mut(), 10, unity_pose), 0);
            assert!(new::<World>(null(), 4, |_| Some(World::new())).is_null());
            assert_eq!(bytes(world), before);
            free(world);
        }
    }
}
