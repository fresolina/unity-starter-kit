//! The demo's world for Unity: the arena's deterministic Rapier simulation behind the world
//! interface of [`lsk_net::world_abi`] (`lsk_world_*`), plus what the demo draws of it. The
//! network client itself is C# (`packages/starter-kit/Runtime/Network`), speaking the protocol of
//! `server/PROTOCOL.md`; the world is the one part that must be the server's own code, so that a
//! client steps it bit for bit as the server does.
//!
//! Positions and rotations cross this boundary in Unity's left-handed coordinates (z flipped
//! against Rapier's), so the C# side never converts anything.
//!
//! Every function taking a world requires one returned by `lsk_world_new` or `lsk_world_clone`
//! and not yet freed. The whole library is for one thread at a time. A null world does nothing. A
//! mistake (a panic) in a function is kept for `lsk_world_error`, and the function returns 0.

use lsk_net::MAX_PLAYERS;
use lsk_net::scene;
use lsk_net::simulation::Simulation;
use lsk_net::world::World;
use lsk_net::world_abi::guard;

lsk_net::export_world_abi! {
    prefix: "lsk",
    world: lsk_net::world::World,
    // The arena is compiled in: any game data makes it.
    new: |_data: &[u8]| Ok(lsk_net::world::World::new()),
    pose: lsk_net::world_abi::unity_pose,
}

/// Set when the body is in the world (player slots not in use are not).
pub const BODY_ACTIVE: u32 = 1;
pub const BODY_SLEEPING: u32 = 2;
pub const BODY_PLAYER: u32 = 4;
/// The player this client controls. Never set here: the client knows its slot, the world does not.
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

// NetworkTests checks the C# side's size.
const _: () = assert!(size_of::<LskBody>() == 52);

/// What the demo draws of its world, as one table. Matches `LskDemo.Functions` in C#.
#[repr(C)]
pub struct DemoFunctions {
    /// Bumped when a struct or function here changes shape, so C# can refuse a stale library; also
    /// when the protocol version changes (7: this table instead of a function for each).
    pub version: u32,
    pub read_bodies: unsafe extern "C" fn(*const World, *mut LskBody, u32) -> u32,
    pub static_count: extern "C" fn() -> u32,
    pub read_statics: unsafe extern "C" fn(*mut LskBody, u32) -> u32,
    pub determinism_check: extern "C" fn(u32) -> u32,
}

static FUNCTIONS: DemoFunctions = DemoFunctions {
    version: 7,
    read_bodies,
    static_count,
    read_statics,
    determinism_check,
};

#[unsafe(no_mangle)]
pub extern "C" fn lsk_functions() -> *const DemoFunctions {
    &FUNCTIONS
}

/// Writes every body of a world into `bodies` (up to `capacity`) and returns how many were
/// written: shape, size and flags, and the pose of the world's current tick (not interpolated;
/// the C# client draws its own view poses).
///
/// # Safety
/// `world` must be a live world or null; `bodies` must point at `capacity` writable `LskBody`
/// values or be null.
unsafe extern "C" fn read_bodies(world: *const World, bodies: *mut LskBody, capacity: u32) -> u32 {
    guard(0, || {
        let (Some(world), false) = (unsafe { world.as_ref() }, bodies.is_null()) else {
            return 0;
        };
        let count = world.bodies().len().min(capacity as usize);
        for (id, info) in world.bodies().iter().take(count).enumerate() {
            let mut flags = 0;
            if id < MAX_PLAYERS {
                flags |= BODY_PLAYER;
                if world.is_active(id) {
                    flags |= BODY_ACTIVE;
                }
            } else {
                flags |= BODY_ACTIVE;
            }
            if world.is_sleeping(id) {
                flags |= BODY_SLEEPING;
            }
            let (position, rotation) = Simulation::pose(world, id);
            let (position, rotation) = lsk_net::world_abi::unity_pose(position, rotation);
            unsafe {
                bodies.add(id).write(LskBody {
                    id: id as u32,
                    shape: info.shape as u32,
                    flags,
                    dims: info.dims,
                    position,
                    rotation,
                });
            }
        }
        count as u32
    })
}

/// Number of pieces the arena is built from. Constant.
extern "C" fn static_count() -> u32 {
    guard(0, || scene::statics().len() as u32)
}

/// Writes the arena's pieces into `bodies` (up to `capacity`) and returns how many were written.
///
/// # Safety
/// `bodies` must point at `capacity` writable `LskBody` values.
unsafe extern "C" fn read_statics(bodies: *mut LskBody, capacity: u32) -> u32 {
    guard(0, || {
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
    })
}

/// Runs the scripted determinism check for `ticks` ticks and returns the state hash. Compare
/// with the server's `--selftest` output: the numbers match when both run the same simulation.
extern "C" fn determinism_check(ticks: u32) -> u32 {
    guard(0, || lsk_net::world::determinism_check(ticks.min(100_000)))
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

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn every_body_of_the_arena_is_described() {
        unsafe {
            let world = lsk_net::world_abi::new(std::ptr::null(), 0, |_| Ok(World::new()));
            assert!(!world.is_null());
            let count = (*world).bodies().len();
            let mut bodies: Vec<LskBody> = (0..count)
                .map(|_| LskBody {
                    id: 0,
                    shape: 0,
                    flags: 0,
                    dims: [0.0; 3],
                    position: [0.0; 3],
                    rotation: [0.0; 4],
                })
                .collect();
            assert_eq!(read_bodies(world, bodies.as_mut_ptr(), count as u32), count as u32);
            for (id, body) in bodies.iter().enumerate() {
                assert_eq!(body.id, id as u32);
                assert_eq!(body.flags & BODY_PLAYER != 0, id < MAX_PLAYERS);
                assert_eq!(body.flags & BODY_ACTIVE != 0, id >= MAX_PLAYERS);
            }
            assert_eq!(read_bodies(std::ptr::null(), bodies.as_mut_ptr(), 4), 0);
            lsk_net::world_abi::free(world);
        }
    }
}
