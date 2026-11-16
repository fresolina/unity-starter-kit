//! The simulated world: Rapier plus the rules for player bodies.
//!
//! Stepping is deterministic across platforms. Rapier is built with `enhanced-determinism`, and
//! the code here keeps to exact IEEE operations (add, multiply, divide, square root), so the same
//! state and inputs give bit-identical results on the Linux server, a Windows client and a
//! browser.

use crate::quant::{self, FLAG_SLEEPING, QBody};
use crate::scene::{self, Shape};
use crate::{MAX_PLAYERS, TICK_DT};
use rapier3d::prelude::*;

/// One player's controls for one tick.
#[derive(Clone, Copy, PartialEq, Eq, Default, Debug)]
pub struct Input {
    /// Wish direction on the ground plane, -127..127 per axis, in world space.
    pub move_x: i8,
    pub move_z: i8,
    pub buttons: u8,
}

pub const BUTTON_JUMP: u8 = 1;

const MOVE_SPEED: f32 = 6.0;
const GROUND_ACCELERATION: f32 = 60.0;
const AIR_ACCELERATION: f32 = 15.0;
const JUMP_SPEED: f32 = 5.5;
/// A contact counts as ground when its normal is within about 45 degrees of straight up.
const GROUND_NORMAL_Y: f32 = 0.7;
/// A body that falls this low left the arena; it goes back to where it started.
const KILL_Y: f32 = -10.0;

/// What a body is, for whoever draws it. Fixed for the life of the world.
#[derive(Clone, Copy, Debug)]
pub struct BodyInfo {
    pub shape: Shape,
    pub dims: [f32; 3],
    handle: RigidBodyHandle,
    collider: ColliderHandle,
    home: Vector,
}

/// The whole simulation state at one tick, quantised. Sent as a snapshot, and kept by the client
/// for every predicted tick to compare against.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct WorldState {
    pub tick: u32,
    /// Bit per player slot standing on something, as of this tick.
    pub grounded: u16,
    /// Bit per player slot in use.
    pub active: u16,
    pub inputs: [Input; MAX_PLAYERS],
    /// Indexed by body id. Entries of unused player slots are meaningless.
    pub bodies: Vec<QBody>,
}

pub struct World {
    physics: PhysicsWorld,
    bodies: Vec<BodyInfo>,
    inputs: [Input; MAX_PLAYERS],
    active: u16,
    /// Bit per player standing on something after the last step. Kept as state rather than read
    /// from the contacts when needed, so a world rewound to a snapshot knows it too.
    grounded: u16,
    tick: u32,
}

impl Default for World {
    fn default() -> Self {
        Self::new()
    }
}

impl World {
    pub fn new() -> Self {
        let mut physics = PhysicsWorld::new();
        physics.integration_parameters.dt = TICK_DT;

        for piece in scene::statics() {
            physics.insert(
                RigidBodyBuilder::fixed().translation(Vector::from_array(piece.pos)),
                collider_for(piece.shape, piece.dims).friction(0.7),
            );
        }

        let mut bodies = Vec::new();
        // Every player slot gets its body up front, disabled, so the world has the same bodies in
        // the same order on every peer whoever joins or leaves.
        for slot in 0..MAX_PLAYERS {
            let home = Vector::from_array(scene::spawn_point(slot));
            let dims = [scene::PLAYER_RADIUS, scene::PLAYER_HALF_HEIGHT, 0.0];
            let (handle, collider) = physics.insert(
                RigidBodyBuilder::dynamic()
                    .translation(home)
                    .lock_rotations()
                    .enabled(false),
                collider_for(Shape::Capsule, dims)
                    .mass(70.0)
                    // No friction, or a player holding into a wall or crate would stick to it.
                    .friction(0.0)
                    .friction_combine_rule(CoefficientCombineRule::Min),
            );
            bodies.push(BodyInfo {
                shape: Shape::Capsule,
                dims,
                handle,
                collider,
                home,
            });
        }
        for piece in scene::props() {
            let home = Vector::from_array(piece.pos);
            let (handle, collider) = physics.insert(
                // Without damping a ball on a flat floor rolls for ever, and a body that never
                // rests is in every snapshot.
                RigidBodyBuilder::dynamic()
                    .translation(home)
                    .linear_damping(0.1)
                    .angular_damping(0.8),
                collider_for(piece.shape, piece.dims)
                    .density(40.0)
                    .friction(0.6)
                    .restitution(if piece.shape == Shape::Sphere { 0.5 } else { 0.0 }),
            );
            bodies.push(BodyInfo {
                shape: piece.shape,
                dims: piece.dims,
                handle,
                collider,
                home,
            });
        }

        Self {
            physics,
            bodies,
            inputs: [Input::default(); MAX_PLAYERS],
            active: 0,
            grounded: 0,
            tick: 0,
        }
    }

    /// Number of steps taken. The input a player gives "for tick t" drives the step from t to t+1.
    pub fn tick(&self) -> u32 {
        self.tick
    }

    pub fn active_mask(&self) -> u16 {
        self.active
    }

    pub fn is_active(&self, slot: usize) -> bool {
        self.active & (1 << slot) != 0
    }

    /// Player bodies come first (ids `0..MAX_PLAYERS`), then the props.
    pub fn bodies(&self) -> &[BodyInfo] {
        &self.bodies
    }

    pub fn input(&self, slot: usize) -> Input {
        self.inputs[slot]
    }

    pub fn set_input(&mut self, slot: usize, input: Input) {
        self.inputs[slot] = input;
    }

    /// Position and rotation of a body, unquantised.
    pub fn pose(&self, id: usize) -> (Vector, Rotation) {
        let body = &self.physics.bodies[self.bodies[id].handle];
        (body.translation(), *body.rotation())
    }

    pub fn is_sleeping(&self, id: usize) -> bool {
        self.physics.bodies[self.bodies[id].handle].is_sleeping()
    }

    /// Puts a player into the world at their spawn point, or takes them out.
    pub fn set_player_active(&mut self, slot: usize, active: bool) {
        if self.is_active(slot) == active {
            return;
        }
        let info = self.bodies[slot];
        let body = &mut self.physics.bodies[info.handle];
        if active {
            self.active |= 1 << slot;
            body.set_position(Pose::from_translation(info.home), false);
            body.set_linvel(Vector::ZERO, false);
            body.set_enabled(true);
            body.wake_up(true);
        } else {
            self.active &= !(1 << slot);
            body.set_enabled(false);
        }
        self.inputs[slot] = Input::default();
    }

    /// Advances one tick using the inputs currently set.
    pub fn step(&mut self) {
        for slot in 0..MAX_PLAYERS {
            if self.is_active(slot) {
                self.drive_player(slot);
            }
        }
        self.physics.step();
        self.tick += 1;
        self.grounded = 0;
        for slot in 0..MAX_PLAYERS {
            if self.is_active(slot) && self.is_grounded(slot) {
                self.grounded |= 1 << slot;
            }
        }

        for info in &self.bodies {
            let body = &mut self.physics.bodies[info.handle];
            if !body.is_enabled() {
                continue;
            }
            let position = body.translation();
            // `!(y >= KILL_Y)` also catches NaN.
            #[allow(clippy::neg_cmp_op_on_partial_ord)]
            if !(position.y >= KILL_Y) {
                body.set_position(Pose::from_translation(info.home), false);
                body.set_linvel(Vector::ZERO, false);
                body.set_angvel(Vector::ZERO, true);
            }
        }
    }

    fn drive_player(&mut self, slot: usize) {
        let input = self.inputs[slot];
        let grounded = self.grounded & (1 << slot) != 0;
        let body = &mut self.physics.bodies[self.bodies[slot].handle];

        let mut wish = Vector::new(input.move_x as f32 / 127.0, 0.0, input.move_z as f32 / 127.0);
        let length = wish.length();
        if length > 1.0 {
            wish /= length;
        }
        let velocity = body.linvel();
        let mut change = wish * MOVE_SPEED - Vector::new(velocity.x, 0.0, velocity.z);
        let limit = if grounded {
            GROUND_ACCELERATION
        } else {
            AIR_ACCELERATION
        } * TICK_DT;
        let size = change.length();
        if size > limit {
            change *= limit / size;
        }
        let mut next = velocity + change;
        if grounded && input.buttons & BUTTON_JUMP != 0 && velocity.y < 1.0 {
            next.y = JUMP_SPEED;
        }
        // Leave a resting body alone so it can fall asleep.
        if next != velocity {
            body.set_linvel(next, true);
        }
    }

    fn is_grounded(&self, slot: usize) -> bool {
        let collider = self.bodies[slot].collider;
        self.physics.contact_pairs_with(collider).any(|pair| {
            pair.has_any_active_contact()
                && pair.manifolds().iter().any(|manifold| {
                    // The manifold's normal points from collider1 to collider2; we want the one
                    // pointing at the player.
                    let normal = manifold.data.normal;
                    let up = if pair.collider1 == collider {
                        -normal.y
                    } else {
                        normal.y
                    };
                    !manifold.points.is_empty() && up > GROUND_NORMAL_Y
                })
        })
    }

    pub fn capture(&self) -> WorldState {
        let bodies = self
            .bodies
            .iter()
            .map(|info| quantised(&self.physics.bodies[info.handle]))
            .collect();
        WorldState {
            tick: self.tick,
            active: self.active,
            grounded: self.grounded,
            inputs: self.inputs,
            bodies,
        }
    }

    /// Makes this world the given state: the client's rollback target.
    ///
    /// Sleep is not forced. Rapier puts whole islands to sleep, and a single body slept by hand
    /// inside an awake island stops colliding while it is still integrated, so it sinks through
    /// whatever holds it up. A body the server has asleep is placed at rest and left to fall
    /// asleep here by itself, which takes a second or two.
    pub fn apply(&mut self, state: &WorldState) {
        self.tick = state.tick;
        self.active = state.active;
        self.grounded = state.grounded;
        self.inputs = state.inputs;
        for (id, q) in state.bodies.iter().enumerate() {
            let handle = self.bodies[id].handle;
            let body = &mut self.physics.bodies[handle];
            let was_enabled = body.is_enabled();
            if id < MAX_PLAYERS {
                let active = state.active & (1 << id) != 0;
                body.set_enabled(active);
                if !active {
                    continue;
                }
            }
            let resting = q.flags & FLAG_SLEEPING != 0;
            if resting && was_enabled && quantised(body).agrees_with(q) {
                // Already at rest where the server has it. Moving it onto the server's rounded
                // position would only disturb it and whatever rests on it.
                continue;
            }
            if !was_enabled {
                // Not in any island yet; the next step registers it awake.
                body.wake_up(true);
            } else if body.is_sleeping() {
                // Through the island manager: waking the body alone would leave an awake body in
                // a sleeping island.
                self.physics.wake_up(handle, false);
            }
            let body = &mut self.physics.bodies[handle];
            let rotation = if id < MAX_PLAYERS {
                Rotation::IDENTITY
            } else {
                quant::unpack_rotation(q.rot)
            };
            body.set_position(
                Pose::from_parts(quant::unpack_vector(q.pos, quant::POS_SCALE), rotation),
                false,
            );
            body.set_linvel(quant::unpack_vector(q.lin, quant::LIN_SCALE), false);
            body.set_angvel(quant::unpack_vector(q.ang, quant::ANG_SCALE), false);
        }
    }

    /// FNV-1a over the exact bits of every body's state: equal on two machines only if they
    /// computed the same simulation.
    pub fn state_hash(&self) -> u64 {
        let mut hash = 0xcbf2_9ce4_8422_2325u64;
        let mut mix = |value: f32| {
            for byte in value.to_bits().to_le_bytes() {
                hash = (hash ^ byte as u64).wrapping_mul(0x0000_0100_0000_01b3);
            }
        };
        for info in &self.bodies {
            let body = &self.physics.bodies[info.handle];
            if !body.is_enabled() {
                continue;
            }
            let (p, r, v, w) = (body.translation(), body.rotation(), body.linvel(), body.angvel());
            for value in [p.x, p.y, p.z, r.x, r.y, r.z, r.w, v.x, v.y, v.z, w.x, w.y, w.z] {
                mix(value);
            }
        }
        hash
    }
}

/// Runs a fixed script of two players charging around for `ticks` ticks and returns a hash of the
/// exact result. Every build of this code, on any platform, must return the same number for the
/// same `ticks`; the server prints it with `--selftest` and the Unity client can show its own.
pub fn determinism_check(ticks: u32) -> u32 {
    let script = |tick: u32, slot: u32| {
        let phase = (tick / 60 + slot) % 4;
        let (move_x, move_z) = [(0, -127), (127, -60), (-127, 0), (40, 127)][phase as usize];
        Input {
            move_x,
            move_z,
            buttons: if tick % 45 < 3 { BUTTON_JUMP } else { 0 },
        }
    };
    let mut world = World::new();
    world.set_player_active(0, true);
    world.set_player_active(5, true);
    for tick in 0..ticks {
        world.set_input(0, script(tick, 0));
        world.set_input(5, script(tick, 5));
        world.step();
    }
    let hash = world.state_hash();
    (hash ^ (hash >> 32)) as u32
}

fn quantised(body: &RigidBody) -> QBody {
    let sleeping = body.is_sleeping();
    QBody {
        pos: quant::pack_vector(body.translation(), quant::POS_SCALE),
        rot: quant::pack_rotation(*body.rotation()),
        lin: if sleeping {
            [0; 3]
        } else {
            quant::pack_vector(body.linvel(), quant::LIN_SCALE)
        },
        ang: if sleeping {
            [0; 3]
        } else {
            quant::pack_vector(body.angvel(), quant::ANG_SCALE)
        },
        flags: if sleeping { FLAG_SLEEPING } else { 0 },
    }
}

fn collider_for(shape: Shape, dims: [f32; 3]) -> ColliderBuilder {
    match shape {
        Shape::Box => ColliderBuilder::cuboid(dims[0], dims[1], dims[2]),
        Shape::Sphere => ColliderBuilder::ball(dims[0]),
        Shape::Capsule => ColliderBuilder::capsule_y(dims[1], dims[0]),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn scripted_input(tick: u32, slot: usize) -> Input {
        // Run at the crates, jump now and then, change direction every second.
        let phase = (tick / 60 + slot as u32) % 4;
        let (move_x, move_z) = [(0, -127), (127, -60), (-127, 0), (40, 127)][phase as usize];
        Input {
            move_x,
            move_z,
            buttons: if tick % 45 < 3 { BUTTON_JUMP } else { 0 },
        }
    }

    fn run(ticks: u32) -> World {
        let mut world = World::new();
        world.set_player_active(0, true);
        world.set_player_active(5, true);
        for tick in 0..ticks {
            world.set_input(0, scripted_input(tick, 0));
            world.set_input(5, scripted_input(tick, 5));
            world.step();
        }
        world
    }

    #[test]
    fn same_inputs_give_identical_worlds() {
        assert_eq!(run(600).state_hash(), run(600).state_hash());
    }

    #[test]
    fn players_move_and_push_things() {
        let start = World::new();
        let world = run(600);
        let (player, _) = world.pose(0);
        assert!(
            player.distance(Vector::from_array(scene::spawn_point(0))) > 1.0,
            "player did not move"
        );
        let moved = (MAX_PLAYERS..world.bodies().len())
            .filter(|id| world.pose(*id).0.distance(start.pose(*id).0) > 0.25)
            .count();
        assert!(moved > 0, "no prop was pushed");
    }

    #[test]
    fn resting_world_falls_asleep() {
        let mut world = World::new();
        for _ in 0..600 {
            world.step();
        }
        assert!((MAX_PLAYERS..world.bodies().len()).all(|id| world.is_sleeping(id)));
    }

    #[test]
    fn a_world_set_to_a_captured_state_tracks_the_original() {
        // What a client does on a rewind: take the server's quantised state and simulate on. Over
        // the ten ticks or so a rewind replays, the copy must stay within the comparison
        // tolerance, or every correction would cause the next. (Over seconds the two do part:
        // a millimetre decides whether a player clips the edge of a crate.)
        for start in [100, 300, 500, 700, 900] {
            let mut original = run(start);
            let mut copy = World::new();
            copy.apply(&original.capture());
            for tick in start..start + 10 {
                for world in [&mut original, &mut copy] {
                    world.set_input(0, scripted_input(tick, 0));
                    world.set_input(5, scripted_input(tick, 5));
                    world.step();
                }
            }
            for id in (0..original.bodies().len()).filter(|id| *id >= MAX_PLAYERS || original.is_active(*id)) {
                let gap = original.pose(id).0.distance(copy.pose(id).0);
                assert!(
                    gap < 0.015,
                    "from tick {start}, body {id} is {gap} m off after ten ticks"
                );
            }
        }
    }
}
