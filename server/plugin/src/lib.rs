//! C interface to the client netcode, for Unity. The game engine owns the socket and the frame
//! loop; this library owns everything in between: handshake, prediction, reconciliation and the
//! poses to draw.
//!
//! Positions and rotations cross this boundary in Unity's left-handed coordinates (z flipped
//! against Rapier's), so the C# side never converts anything.
//!
//! Every function taking a client pointer requires one returned by `lsk_client_new` and not yet
//! freed, used from one thread at a time. A null pointer is tolerated and does nothing.

use lsk_net::MAX_PLAYERS;
use lsk_net::client::ClientCore;
use lsk_net::scene;
use lsk_net::world::{Input, World};

/// Set when the body is in the world (player slots not in use are not).
pub const BODY_ACTIVE: u32 = 1;
pub const BODY_SLEEPING: u32 = 2;
pub const BODY_PLAYER: u32 = 4;
/// The player this client controls.
pub const BODY_LOCAL: u32 = 8;
/// Never moves: part of the arena.
pub const BODY_STATIC: u32 = 16;

/// Matches `NetworkBody` in C#.
#[repr(C)]
pub struct LskBody {
    pub id: u32,
    /// 0 box (`dims` half extents), 1 sphere (`dims[0]` radius), 2 upright capsule (`dims[0]`
    /// radius, `dims[1]` half height of the cylinder part).
    pub shape: u32,
    pub flags: u32,
    pub dims: [f32; 3],
    pub position: [f32; 3],
    /// Quaternion x, y, z, w.
    pub rotation: [f32; 4],
}

/// Matches `NetworkStats` in C#.
#[repr(C)]
pub struct LskStats {
    pub tick: u32,
    pub confirmed_tick: u32,
    pub packets: u32,
    pub snapshots: u32,
    pub corrections: u32,
    pub replayed_ticks: u32,
    pub lead: i32,
    pub round_trip_ms: f32,
    pub time_scale: f32,
    pub awake_bodies: u32,
    pub players: u32,
    pub pending_inputs: u32,
    pub loading_have: u32,
    pub loading_total: u32,
    pub confirmed_step_us: f32,
    pub predicted_step_us: f32,
    pub last_replay_ticks: u32,
    pub last_replay_us: f32,
    pub worst_replay_us: f32,
}

/// Bumped when a struct or function here changes shape, so C# can refuse a stale library; also
/// when the protocol version changes, so a library built before is caught rather than turned away
/// by every server (5: protocol version 7, rooms).
#[unsafe(no_mangle)]
pub extern "C" fn lsk_abi_version() -> u32 {
    5
}

#[unsafe(no_mangle)]
pub extern "C" fn lsk_tick_rate() -> u32 {
    lsk_net::TICK_HZ
}

#[unsafe(no_mangle)]
pub extern "C" fn lsk_client_new() -> *mut ClientCore<World> {
    Box::into_raw(Box::new(ClientCore::new(World::new())))
}

/// # Safety
/// `client` must come from `lsk_client_new` and must not be used afterwards.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_client_free(client: *mut ClientCore<World>) {
    if !client.is_null() {
        drop(unsafe { Box::from_raw(client) });
    }
}

/// # Safety
/// See the module documentation.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_client_connect(client: *mut ClientCore<World>, nonce: u32) {
    if let Some(client) = unsafe { client.as_mut() } {
        client.connect(nonce);
    }
}

/// # Safety
/// See the module documentation.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_client_disconnect(client: *mut ClientCore<World>) {
    if let Some(client) = unsafe { client.as_mut() } {
        client.disconnect();
    }
}

/// See `ClientState` for the values.
///
/// # Safety
/// See the module documentation.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_client_state(client: *const ClientCore<World>) -> u32 {
    unsafe { client.as_ref() }.map_or(0, |client| client.state() as u32)
}

/// The local player's body id.
///
/// # Safety
/// See the module documentation.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_client_slot(client: *const ClientCore<World>) -> u32 {
    unsafe { client.as_ref() }.map_or(0, |client| client.slot() as u32)
}

/// Sets the controls used from the next tick on. `move_x` and `move_z` are the wish direction in
/// Unity world space, each -1..1.
///
/// # Safety
/// See the module documentation.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_client_set_input(client: *mut ClientCore<World>, move_x: f32, move_z: f32, buttons: u32) {
    let quantise = |value: f32| (value.clamp(-1.0, 1.0) * 127.0).round() as i8;
    if let Some(client) = unsafe { client.as_mut() } {
        client.set_input(Input {
            move_x: quantise(move_x),
            move_z: quantise(-move_z),
            buttons: buttons as u8,
        });
    }
}

/// Advances by `dt` seconds. Returns the number of ticks simulated.
///
/// # Safety
/// See the module documentation.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_client_update(client: *mut ClientCore<World>, dt: f32) -> u32 {
    unsafe { client.as_mut() }.map_or(0, |client| client.update(dt))
}

/// Hands over one datagram received from the server.
///
/// # Safety
/// `data` must point at `length` readable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_client_receive(client: *mut ClientCore<World>, data: *const u8, length: u32) {
    if data.is_null() {
        return;
    }
    if let Some(client) = unsafe { client.as_mut() } {
        client.receive(unsafe { std::slice::from_raw_parts(data, length as usize) });
    }
}

/// Copies the next datagram to send into `buffer` and returns its length, or 0 when there is
/// none. A datagram that does not fit is dropped; `lsk_max_datagram` bytes always fit.
///
/// # Safety
/// `buffer` must point at `capacity` writable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_client_poll_send(client: *mut ClientCore<World>, buffer: *mut u8, capacity: u32) -> u32 {
    let Some(client) = (unsafe { client.as_mut() }) else {
        return 0;
    };
    if buffer.is_null() {
        return 0;
    }
    while let Some(packet) = client.poll_send() {
        if packet.len() <= capacity as usize {
            unsafe { std::ptr::copy_nonoverlapping(packet.as_ptr(), buffer, packet.len()) };
            return packet.len() as u32;
        }
    }
    0
}

#[unsafe(no_mangle)]
pub extern "C" fn lsk_max_datagram() -> u32 {
    lsk_net::MAX_DATAGRAM as u32
}

/// # Safety
/// `stats` must point at a writable `LskStats`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_client_stats(client: *const ClientCore<World>, stats: *mut LskStats) {
    let (Some(client), Some(out)) = (unsafe { client.as_ref() }, unsafe { stats.as_mut() }) else {
        return;
    };
    let stats = client.stats();
    *out = LskStats {
        tick: stats.tick,
        confirmed_tick: stats.confirmed_tick,
        packets: stats.packets,
        snapshots: stats.snapshots,
        corrections: stats.corrections,
        replayed_ticks: stats.replayed_ticks,
        lead: stats.lead,
        round_trip_ms: stats.round_trip_ms,
        time_scale: stats.time_scale,
        awake_bodies: stats.awake_bodies,
        players: stats.players,
        pending_inputs: stats.pending_inputs,
        loading_have: stats.loading_have,
        loading_total: stats.loading_total,
        confirmed_step_us: stats.confirmed_step_us,
        predicted_step_us: stats.predicted_step_us,
        last_replay_ticks: stats.last_replay_ticks,
        last_replay_us: stats.last_replay_us,
        worst_replay_us: stats.worst_replay_us,
    };
}

/// Matches `NetworkServerInfo` in C#.
#[repr(C)]
pub struct LskServerInfo {
    pub players: u32,
    pub max_players: u32,
    pub awake_bodies: u32,
    /// Microseconds per server tick; 0 if the server does not measure it.
    pub tick_cost: u32,
    pub uptime_seconds: u32,
    pub transfers: u32,
    pub keyframes: u32,
    pub desyncs: u32,
    pub log_length: u32,
}

/// Asks the server to report on itself once a second (`debug` non-zero) or to stop. Meant for
/// while a debug display is visible.
///
/// # Safety
/// See the module documentation.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_client_set_debug(client: *mut ClientCore<World>, debug: u32) {
    if let Some(client) = unsafe { client.as_mut() } {
        client.set_wants_info(debug != 0);
    }
}

/// Writes the server's latest report on itself and returns 1, or returns 0 if there is none yet.
///
/// # Safety
/// `info` must point at a writable `LskServerInfo`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_client_server_info(client: *const ClientCore<World>, info: *mut LskServerInfo) -> u32 {
    let (Some(client), Some(out)) = (unsafe { client.as_ref() }, unsafe { info.as_mut() }) else {
        return 0;
    };
    let Some(info) = client.server_info() else {
        return 0;
    };
    *out = LskServerInfo {
        players: info.players as u32,
        max_players: info.max_players as u32,
        awake_bodies: info.awake_bodies as u32,
        tick_cost: info.tick_cost as u32,
        uptime_seconds: info.uptime,
        transfers: info.transfers as u32,
        keyframes: info.keyframes as u32,
        desyncs: info.desyncs as u32,
        log_length: info.log_length as u32,
    };
    1
}

/// Number of moving bodies: the player slots first, then the props. Constant.
#[unsafe(no_mangle)]
pub extern "C" fn lsk_body_count() -> u32 {
    (MAX_PLAYERS + scene::props().len()) as u32
}

/// Writes every body's pose for this frame into `bodies` (up to `capacity`) and returns how many
/// were written. Poses are interpolated between ticks, so call it once per rendered frame.
///
/// # Safety
/// `bodies` must point at `capacity` writable `LskBody` values.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_client_read_bodies(
    client: *const ClientCore<World>,
    bodies: *mut LskBody,
    capacity: u32,
) -> u32 {
    let Some(client) = (unsafe { client.as_ref() }) else {
        return 0;
    };
    if bodies.is_null() {
        return 0;
    }
    let world = client.world();
    let connected = client.state() == lsk_net::client::ClientState::Connected;
    let count = world.bodies().len().min(capacity as usize);
    for (id, info) in world.bodies().iter().take(count).enumerate() {
        let pose = client.view_pose(id);
        let mut flags = 0;
        if id < MAX_PLAYERS {
            flags |= BODY_PLAYER;
            if world.is_active(id) {
                flags |= BODY_ACTIVE;
            }
            if connected && id == client.slot() {
                flags |= BODY_LOCAL;
            }
        } else {
            flags |= BODY_ACTIVE;
        }
        if world.is_sleeping(id) {
            flags |= BODY_SLEEPING;
        }
        let (p, r) = (pose.position, pose.rotation);
        unsafe {
            bodies.add(id).write(LskBody {
                id: id as u32,
                shape: info.shape as u32,
                flags,
                dims: info.dims,
                position: [p.x, p.y, -p.z],
                rotation: [-r.x, -r.y, r.z, r.w],
            });
        }
    }
    count as u32
}

/// Number of pieces the arena is built from. Constant.
#[unsafe(no_mangle)]
pub extern "C" fn lsk_static_count() -> u32 {
    scene::statics().len() as u32
}

/// Writes the arena's pieces into `bodies` (up to `capacity`) and returns how many were written.
///
/// # Safety
/// `bodies` must point at `capacity` writable `LskBody` values.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_read_statics(bodies: *mut LskBody, capacity: u32) -> u32 {
    if bodies.is_null() {
        return 0;
    }
    let statics = scene::statics();
    let count = statics.len().min(capacity as usize);
    for (id, piece) in statics.iter().take(count).enumerate() {
        unsafe {
            bodies.add(id).write(LskBody {
                id: id as u32,
                shape: piece.shape as u32,
                flags: BODY_ACTIVE | BODY_STATIC,
                dims: piece.dims,
                position: [piece.pos[0], piece.pos[1], -piece.pos[2]],
                rotation: [0.0, 0.0, 0.0, 1.0],
            });
        }
    }
    count as u32
}

/// Runs the scripted determinism check for `ticks` ticks and returns the state hash. Compare
/// with the server's `--selftest` output: the numbers match when both run the same simulation.
#[unsafe(no_mangle)]
pub extern "C" fn lsk_determinism_check(ticks: u32) -> u32 {
    lsk_net::world::determinism_check(ticks.min(100_000))
}

/// In a Unity WebGL build this library is linked into the player's own WebAssembly module, and
/// the heap belongs to Emscripten's allocator. Rust's default allocator for bare wasm grows the
/// memory behind Emscripten's back, which then hands the same pages out twice, so allocate
/// through the host's `malloc` instead.
#[cfg(target_arch = "wasm32")]
mod host_allocator {
    use std::alloc::{GlobalAlloc, Layout};

    unsafe extern "C" {
        fn malloc(size: usize) -> *mut u8;
        fn realloc(pointer: *mut u8, size: usize) -> *mut u8;
        fn aligned_alloc(alignment: usize, size: usize) -> *mut u8;
        fn free(pointer: *mut u8);
    }

    /// What `malloc` guarantees on wasm32.
    const MALLOC_ALIGNMENT: usize = 8;

    struct Host;

    unsafe impl GlobalAlloc for Host {
        unsafe fn alloc(&self, layout: Layout) -> *mut u8 {
            if layout.align() <= MALLOC_ALIGNMENT {
                unsafe { malloc(layout.size()) }
            } else {
                // aligned_alloc wants a size that is a multiple of the alignment.
                let size = layout.size().next_multiple_of(layout.align());
                unsafe { aligned_alloc(layout.align(), size) }
            }
        }

        unsafe fn dealloc(&self, pointer: *mut u8, _layout: Layout) {
            unsafe { free(pointer) }
        }

        unsafe fn realloc(&self, pointer: *mut u8, layout: Layout, new_size: usize) -> *mut u8 {
            if layout.align() <= MALLOC_ALIGNMENT {
                return unsafe { realloc(pointer, new_size) };
            }
            let new_layout = unsafe { Layout::from_size_align_unchecked(new_size, layout.align()) };
            let new_pointer = unsafe { self.alloc(new_layout) };
            if !new_pointer.is_null() {
                unsafe {
                    std::ptr::copy_nonoverlapping(pointer, new_pointer, layout.size().min(new_size));
                    self.dealloc(pointer, layout);
                }
            }
            new_pointer
        }
    }

    #[global_allocator]
    static ALLOCATOR: Host = Host;
}
