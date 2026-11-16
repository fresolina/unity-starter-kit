//! The demo arena. It is data shared by both ends: the server simulates it, the client simulates
//! the same thing and also reads it to build what is drawn, so the two cannot drift apart.

use crate::MAX_PLAYERS;

/// Collider shape of a body. The numbers are part of the plugin's C interface.
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
#[repr(u8)]
pub enum Shape {
    /// `dims` are half extents.
    Box = 0,
    /// `dims[0]` is the radius.
    Sphere = 1,
    /// Upright capsule: `dims[0]` is the radius, `dims[1]` half the height of the cylinder part.
    Capsule = 2,
}

#[derive(Clone, Copy, Debug)]
pub struct Piece {
    pub shape: Shape,
    pub dims: [f32; 3],
    pub pos: [f32; 3],
}

pub const PLAYER_RADIUS: f32 = 0.4;
pub const PLAYER_HALF_HEIGHT: f32 = 0.5;
/// Half the side of the square floor.
pub const ARENA_HALF: f32 = 16.0;
const WALL_HALF_HEIGHT: f32 = 1.5;
const WALL_HALF_THICKNESS: f32 = 0.5;

/// Floor, four walls and a ramp up to a platform. Never moves.
pub fn statics() -> Vec<Piece> {
    let reach = ARENA_HALF + WALL_HALF_THICKNESS;
    let wall = |x: f32, z: f32, along_x: bool| Piece {
        shape: Shape::Box,
        dims: if along_x {
            [reach + WALL_HALF_THICKNESS, WALL_HALF_HEIGHT, WALL_HALF_THICKNESS]
        } else {
            [WALL_HALF_THICKNESS, WALL_HALF_HEIGHT, reach + WALL_HALF_THICKNESS]
        },
        pos: [x, WALL_HALF_HEIGHT, z],
    };
    vec![
        Piece {
            shape: Shape::Box,
            dims: [ARENA_HALF, 0.5, ARENA_HALF],
            pos: [0.0, -0.5, 0.0],
        },
        wall(0.0, reach, true),
        wall(0.0, -reach, true),
        wall(reach, 0.0, false),
        wall(-reach, 0.0, false),
        // A platform with two steps up to it, low enough to jump on.
        Piece {
            shape: Shape::Box,
            dims: [3.0, 0.75, 3.0],
            pos: [-10.0, 0.75, -10.0],
        },
        Piece {
            shape: Shape::Box,
            dims: [1.5, 0.375, 1.5],
            pos: [-5.5, 0.375, -10.0],
        },
    ]
}

/// The pushable bodies, in id order after the player slots.
pub fn props() -> Vec<Piece> {
    let mut props = Vec::new();
    let cube = |x: f32, y: f32, z: f32, half: f32| Piece {
        shape: Shape::Box,
        dims: [half; 3],
        pos: [x, y, z],
    };
    // A wall of crates, four wide and three high.
    for row in 0..3 {
        for column in 0..4 {
            props.push(cube(-1.5 + column as f32, 0.5 + row as f32, 0.0, 0.5));
        }
    }
    // A pyramid of smaller crates: 3 x 3, then 2 x 2, then one.
    let half = 0.35;
    let side = half * 2.0;
    for (layer, count) in [3, 2, 1].into_iter().enumerate() {
        let start = -(count as f32 - 1.0) * half;
        for ix in 0..count {
            for iz in 0..count {
                props.push(cube(
                    8.0 + start + ix as f32 * side,
                    half + layer as f32 * side,
                    -6.0 + start + iz as f32 * side,
                    half,
                ));
            }
        }
    }
    // Balls to kick around.
    for i in 0..4 {
        props.push(Piece {
            shape: Shape::Sphere,
            dims: [0.45, 0.0, 0.0],
            pos: [-6.0 + i as f32 * 1.5, 0.45, 6.0],
        });
    }
    props
}

/// Where the player in `slot` appears: two rows along the south wall, facing the crates.
pub fn spawn_point(slot: usize) -> [f32; 3] {
    debug_assert!(slot < MAX_PLAYERS);
    let column = (slot % 8) as f32;
    let row = (slot / 8) as f32;
    [
        -7.0 + column * 2.0,
        PLAYER_HALF_HEIGHT + PLAYER_RADIUS,
        10.0 + row * 2.0,
    ]
}
