//! A world state written by one build must load in another and carry on identically: the Linux
//! server's state is what a Windows or browser client starts from.
//!
//! Two halves, run by hand on the two platforms to compare (both are ignored by default):
//!
//!     LSK_STATE=state.bin cargo test --release -p lsk-net --test cross_platform -- --ignored write
//!     LSK_STATE=state.bin cargo test ... --target wasm32-wasip1 -- --ignored read
//!
//! `write` saves a state and the hash the world has 300 ticks later; `read` loads the state,
//! steps 300 ticks, and must arrive at the same hash.

use lsk_net::world::{BUTTON_JUMP, Input, World};

const TICKS_AFTER: u32 = 300;

fn path() -> String {
    std::env::var("LSK_STATE").expect("set LSK_STATE to the file to write or read")
}

fn script(tick: u32, slot: u32) -> Input {
    let phase = (tick / 37 + slot) % 4;
    let (move_x, move_z) = [(0, -127), (127, -60), (-127, 0), (40, 127)][phase as usize];
    Input {
        move_x,
        move_z,
        buttons: if tick % 45 < 3 { BUTTON_JUMP } else { 0 },
    }
}

fn run_on(world: &mut World) -> u32 {
    for _ in 0..TICKS_AFTER {
        let tick = world.tick();
        world.set_input(0, script(tick, 0));
        world.set_input(5, script(tick, 5));
        world.step();
    }
    world.sync_hash()
}

#[test]
#[ignore = "one half of a comparison between two platforms; see the top of the file"]
fn write() {
    let mut world = World::new();
    world.set_player_active(0, true);
    world.set_player_active(5, true);
    // Long enough for crates to be knocked about and some of them to fall asleep again.
    for tick in 0..700 {
        world.set_input(0, script(tick, 0));
        world.set_input(5, script(tick, 5));
        world.step();
    }
    let mut bytes = world.to_bytes();
    let hash = run_on(&mut world);
    bytes.extend_from_slice(&hash.to_le_bytes());
    std::fs::write(path(), bytes).unwrap();
}

#[test]
#[ignore = "one half of a comparison between two platforms; see the top of the file"]
fn read() {
    let bytes = std::fs::read(path()).unwrap();
    let (state, hash) = bytes.split_at(bytes.len() - 4);
    let expected = u32::from_le_bytes(hash.try_into().unwrap());
    let mut world = World::from_bytes(state).expect("the other platform's bytes are a world");
    assert_eq!(
        run_on(&mut world),
        expected,
        "this platform continued differently from the one that wrote the state"
    );
}
