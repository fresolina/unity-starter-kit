//! Breaking things, and what their pieces do.

use crate::kinds::{BreakableKind, BreakablePiece, distance_to_box};
use lsk_net::rapier3d::prelude::*;
use serde::{Deserialize, Serialize};

/// How nearly from above a piece must touch a body to have landed on it: the upward part of the
/// contact's normal.
const LANDED_FROM_ABOVE: f32 = 0.5;
/// Marks the dice of a piece that shatters, by its slot, from those of a whole thing, by its index.
const SHATTERS: u64 = 0x800;
/// A light piece that a knocker meets slower than this, in metres per second, stays where it is: one that lies against a
/// knocker can fall asleep.
const SLOWEST_KNOCK: f32 = 0.1;
/// How fast a light piece that is inside a knocker, as when that was put down there, is pushed out: in metres per second
/// for each metre.
const PUSH_OUT: f32 = 3.0;

/// The collision group of the light pieces. Leave it out of the filter of a collider that knocks them away
/// ([`Destruction::knock_away`]), so that the two do not collide as well.
pub const LIGHT_PIECES: Group = Group::GROUP_32;

/// How pieces fly, as far as that is the same for every kind. Speeds are in metres per second.
#[derive(Clone, Copy, Debug)]
pub struct Tuning {
    /// How far to the side of its way a falling tree may go, as a share of it.
    pub topple_spread: f32,
    /// How much of a blast's push a heavy piece feels.
    pub big_blast_share: f32,
    /// Lowest and highest share of the speed of what knocks a thing over that its pieces get.
    pub knock_share: (f32, f32),
    /// Slowest and fastest on top of that, the same way, and up.
    pub knock_ahead: (f32, f32),
    pub knock_up: (f32, f32),
    /// Fastest to either side.
    pub knock_aside: f32,
    /// The least they turn over backwards, the foot going first, in radians per second. The most is the kind's
    /// spin.
    pub knock_spin: f32,
    /// How a light piece goes that something runs into. Lowest and highest, as shares of how fast the two meet: how much
    /// faster than that one it goes ahead, how fast up, and to the side on which it is, out of the way.
    pub away_ahead: (f32, f32),
    pub away_up: (f32, f32),
    pub away_aside: (f32, f32),
    /// How fast it turns, in radians per second, for each metre per second and each metre off its middle that it is hit.
    pub away_spin: f32,
    /// How much the air holds it back from then on: its linear damping. It leaves faster than what hit it, and would fly
    /// and slide a long way without.
    pub away_drag: f32,
}

/// A thing in the world that can break: a box with a fixed body of its own.
#[derive(Clone, Copy, Debug)]
pub struct Breakable {
    pub body: RigidBodyHandle,
    pub pose: Pose,
    pub half_extents: Vector,
    /// Index into the kinds.
    pub kind: u8,
    /// Whether [`Destruction::knock_over`] works on it, and not only a blast. If nothing should run into it or feel
    /// it while it stands, insert its collider with `enabled(false)`: that stays so when it is mended.
    pub knocked_over: bool,
}

/// A piece that is lying or flying about.
#[derive(Clone, Copy, Debug, Serialize, Deserialize)]
pub struct Piece {
    /// Counts up with every piece made, from 1.
    pub id: u32,
    /// Index into the kinds, and into that one's pieces.
    pub kind: u8,
    pub piece: u8,
    /// Whose doing it is, as the game numbers them.
    pub owner: u8,
    /// Made in the last tick, so it did not fly here from where its body was before.
    pub just_placed: bool,
}

/// What is broken, and the pieces: the state that goes with a [`Destruction`].
#[derive(Clone, Debug, Serialize, Deserialize)]
pub struct Rubble {
    /// For each thing that can break, whether it has.
    pub broken: Vec<bool>,
    /// By body: first the heavy ones, then the light ones.
    pub pieces: Vec<Option<Piece>>,
    made: u32,
}

impl Rubble {
    /// Gives everything that decides what comes next to the hash of a world, except the bodies.
    pub fn mix(&self, mix: &mut impl FnMut(u32)) {
        mix(self.made);
        for some in self.broken.chunks(32) {
            mix(some.iter().fold(0, |bits, broken| bits << 1 | u32::from(*broken)));
        }
        for (slot, piece) in self.pieces.iter().enumerate() {
            if let Some(piece) = piece {
                mix(piece.id);
                mix(u32::from_le_bytes([slot as u8, piece.kind, piece.piece, piece.owner]));
            }
        }
    }
}

/// An explosion.
#[derive(Clone, Copy, Debug)]
pub struct Blast {
    pub at: Vector,
    /// How near something must be to break.
    pub break_radius: f32,
    /// How far the push reaches, and how fast it makes what is right beside it: away and up.
    pub radius: f32,
    pub push: f32,
    pub lift: f32,
    /// The way it pushes what it is right under or over: level, unit length.
    pub forward: Vector,
}

impl Blast {
    /// What it adds to the velocity of something with its middle at `centre`: less the farther off, and
    /// nothing out of reach. For the game's own bodies too.
    pub fn shove(&self, centre: Vector) -> Option<Vector> {
        let near = 1.0 - (centre - self.at).length() / self.radius;
        let away = level(centre - self.at, self.forward);
        (near > 0.0).then(|| (away * self.push + Vector::Y * self.lift) * near)
    }
}

/// A ball that knocks things over, and light pieces away, by touching them, without feeling it.
#[derive(Clone, Copy, Debug)]
pub struct Knocker {
    pub centre: Vector,
    pub radius: f32,
    pub velocity: Vector,
    /// The way pieces go when it stands still right over the thing: level, unit length.
    pub forward: Vector,
    pub owner: u8,
    /// See the crate's description.
    pub seed: u64,
}

/// A heavy piece before the physics of a tick stops it: how it moves.
#[derive(Clone, Copy, Debug)]
pub struct Falling {
    slot: usize,
    velocity: Vector,
    spin: Vector,
    middle: Vector,
}

struct Dice(u64);

impl Dice {
    fn new(made_from: u64) -> Self {
        let mut mixed = made_from ^ 0x9E37_79B9_7F4A_7C15;
        mixed = (mixed ^ (mixed >> 30)).wrapping_mul(0xBF58_476D_1CE4_E5B9);
        mixed = (mixed ^ (mixed >> 27)).wrapping_mul(0x94D0_49BB_1331_11EB);
        Self((mixed ^ (mixed >> 31)) | 1)
    }

    fn between(&mut self, low: f32, high: f32) -> f32 {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 7;
        self.0 ^= self.0 << 17;
        low + (high - low) * ((self.0 >> 40) as f32 / (1u32 << 24) as f32)
    }
}

/// `direction` along the ground, unit length; `fallback` when it has none.
fn level(direction: Vector, fallback: Vector) -> Vector {
    let flat = Vector::new(direction.x, 0.0, direction.z);
    let length = flat.length();
    if length > 1e-5 { flat / length } else { fallback }
}

/// Over about its foot, mostly along `towards`. The velocity is that of its middle.
fn topple(
    dice: &mut Dice,
    towards: Vector,
    turned: Rotation,
    kind: &BreakableKind,
    piece: &BreakablePiece,
    spread: f32,
) -> (Vector, Vector) {
    let sign = if dice.between(0.0, 1.0) < kind.topple_chance {
        1.0
    } else {
        -1.0
    };
    let aside = Vector::Y.cross(towards) * dice.between(-spread, spread);
    let way = (towards * sign + aside).normalize();
    let spin = Vector::Y.cross(way) * kind.topple_speed;
    (spin.cross(turned * piece.balance()), spin)
}

/// Up, and along `towards`.
fn throw(dice: &mut Dice, towards: Vector, kind: &BreakableKind, share: f32) -> (Vector, Vector) {
    let aside = Vector::Y.cross(towards);
    let velocity = Vector::Y * dice.between(kind.up_min, kind.up_max)
        + towards * dice.between(kind.towards_min, kind.towards_max)
        + aside * dice.between(-kind.side, kind.side);
    let mut turn = || dice.between(-kind.spin, kind.spin);
    let spin = Vector::new(turn(), turn(), turn());
    (velocity * share, spin * share)
}

/// Everything about breaking in a world that stays as it is: what there is to break, and the bodies
/// for the pieces. The same for every copy of the world, so they can share one.
pub struct Destruction {
    tuning: Tuning,
    kinds: Vec<BreakableKind>,
    breakables: Vec<Breakable>,
    /// Of the pieces: first the heavy ones.
    bodies: Vec<RigidBodyHandle>,
    big: usize,
    /// How far a light piece reaches from its origin, at most.
    light_reach: f32,
}

/// Puts the bodies for `big` heavy and `small` light pieces into a new world, switched off: the most
/// there can be at once. The heavy ones come first. `big_data` and `small_data` go into their
/// colliders' user data, for the game to know them by in its queries. The light ones are in the group [`LIGHT_PIECES`].
pub fn add_pieces(
    physics: &mut PhysicsWorld,
    (big, big_data): (usize, u128),
    (small, small_data): (usize, u128),
) -> Vec<RigidBodyHandle> {
    (0..big + small)
        .map(|slot| {
            let (data, groups) = if slot < big {
                (big_data, InteractionGroups::all())
            } else {
                (small_data, InteractionGroups::all().with_memberships(LIGHT_PIECES))
            };
            let (body, _) = physics.insert(
                RigidBodyBuilder::dynamic().enabled(false).angular_damping(0.5),
                ColliderBuilder::cuboid(0.5, 0.5, 0.5)
                    .mass(1.0)
                    // Also on ground without friction.
                    .friction(0.6)
                    .friction_combine_rule(CoefficientCombineRule::Max)
                    .restitution(0.2)
                    .restitution_combine_rule(CoefficientCombineRule::Max)
                    .collision_groups(groups)
                    .user_data(data),
            );
            body
        })
        .collect()
}

impl Destruction {
    /// `kinds` must have passed [`check_kinds`](crate::check_kinds) and hold every breakable's kind. `pieces` are the
    /// bodies from [`add_pieces`], the first `big` of them heavy.
    pub fn new(
        tuning: Tuning,
        kinds: Vec<BreakableKind>,
        breakables: Vec<Breakable>,
        pieces: Vec<RigidBodyHandle>,
        big: usize,
    ) -> Self {
        assert!(big > 0 && big < pieces.len(), "there must be pieces of each size");
        assert!(pieces.len() <= u8::MAX as usize, "a piece's number is a byte");
        assert!(breakables.iter().all(|part| (part.kind as usize) < kinds.len()));
        let light = kinds.iter().flat_map(|kind| &kind.pieces).filter(|piece| !piece.big);
        let light_reach = light.map(BreakablePiece::reach).fold(0.0, f32::max);
        Self {
            tuning,
            kinds,
            breakables,
            bodies: pieces,
            big,
            light_reach,
        }
    }

    /// The bodies for the pieces, in the order of `Rubble::pieces`.
    pub fn pieces(&self) -> &[RigidBodyHandle] {
        &self.bodies
    }

    /// The state of a new world: everything whole.
    pub fn rubble(&self) -> Rubble {
        Rubble {
            broken: vec![false; self.breakables.len()],
            pieces: vec![None; self.bodies.len()],
            made: 0,
        }
    }

    /// Whether a state from elsewhere can be one of this world.
    pub fn fits(&self, rubble: &Rubble) -> bool {
        let known = |piece: &Piece| {
            let kind = self.kinds.get(piece.kind as usize);
            kind.is_some_and(|kind| (piece.piece as usize) < kind.pieces.len())
        };
        rubble.broken.len() == self.breakables.len()
            && rubble.pieces.len() == self.bodies.len()
            && rubble.pieces.iter().flatten().all(known)
    }

    /// Everything whole again and every piece gone.
    pub fn mend(&self, rubble: &mut Rubble, physics: &mut PhysicsWorld) {
        for (index, part) in self.breakables.iter().enumerate() {
            if std::mem::take(&mut rubble.broken[index]) {
                physics.bodies[part.body].set_enabled(true);
            }
        }
        for slot in 0..self.bodies.len() {
            self.retire(rubble, physics, slot);
        }
        rubble.made = 0;
    }

    fn retire(&self, rubble: &mut Rubble, physics: &mut PhysicsWorld, slot: usize) {
        if rubble.pieces[slot].take().is_some() {
            physics.bodies[self.bodies[slot]].set_enabled(false);
        }
    }

    /// Before a tick: pieces that fell below `lowest` are gone, and none is newly made any more.
    pub fn tidy(&self, rubble: &mut Rubble, physics: &mut PhysicsWorld, lowest: f32) {
        for slot in 0..self.bodies.len() {
            let Some(piece) = &mut rubble.pieces[slot] else {
                continue;
            };
            piece.just_placed = false;
            if physics.bodies[self.bodies[slot]].translation().y < lowest {
                self.retire(rubble, physics, slot);
            }
        }
    }

    /// Puts a piece into the world, in a free body of its size or else in the one longest in use. `piece`
    /// comes without its id.
    fn make_piece(
        &self,
        rubble: &mut Rubble,
        physics: &mut PhysicsWorld,
        (kind, piece, owner): (u8, u8, u8),
        pose: Pose,
        (velocity, spin): (Vector, Vector),
    ) {
        let what = &self.kinds[kind as usize].pieces[piece as usize];
        let slots = if what.big {
            0..self.big
        } else {
            self.big..self.bodies.len()
        };
        let slot = slots
            .min_by_key(|slot| rubble.pieces[*slot].map_or(0, |piece| piece.id))
            .expect("there are pieces of each size");
        rubble.made += 1;
        rubble.pieces[slot] = Some(Piece {
            id: rubble.made,
            kind,
            piece,
            owner,
            just_placed: true,
        });
        let body = &mut physics.bodies[self.bodies[slot]];
        body.set_enabled(true);
        body.set_position(pose, true);
        body.set_linvel(velocity, true);
        body.set_angvel(spin, true);
        body.set_linear_damping(0.0);
        let collider = &mut physics.colliders[body.colliders()[0]];
        collider.set_shape(what.shape());
        collider.set_mass(what.mass);
    }

    /// The whole thing goes, and each of its pieces starts with the velocity and spin that `start` gives for it and
    /// where it is.
    fn break_up(
        &self,
        rubble: &mut Rubble,
        physics: &mut PhysicsWorld,
        index: usize,
        owner: u8,
        mut start: impl FnMut(&BreakableKind, &BreakablePiece, Vector) -> (Vector, Vector),
    ) {
        let part = &self.breakables[index];
        rubble.broken[index] = true;
        physics.bodies[part.body].set_enabled(false);
        let kind = &self.kinds[part.kind as usize];
        for (number, piece) in kind.pieces.iter().enumerate().filter(|(_, piece)| piece.flies) {
            let at = part.pose.translation + part.pose.rotation * Vector::from(piece.centre);
            let motion = start(kind, piece, at);
            let pose = Pose::from_parts(at, part.pose.rotation);
            self.make_piece(rubble, physics, (part.kind, number as u8, owner), pose, motion);
        }
    }

    /// Something blew up: heavy pieces and whole things it touches come apart, and other pieces near it are pushed.
    /// `towards` gives the way that pieces from a place fly by preference: level, unit length. For `seed` see the
    /// crate's description.
    pub fn blast(
        &self,
        rubble: &mut Rubble,
        physics: &mut PhysicsWorld,
        blast: &Blast,
        owner: u8,
        seed: u64,
        towards: impl Fn(Vector) -> Vector,
    ) {
        // The old pieces first, and the light ones before the heavy, so that new ones are not pushed as well.
        for slot in (self.big..self.bodies.len()).chain(0..self.big) {
            let Some(old) = rubble.pieces[slot] else {
                continue;
            };
            let big = slot < self.big;
            let kind = &self.kinds[old.kind as usize];
            let piece = &kind.pieces[old.piece as usize];
            // Changed only when it is pushed: Rapier takes note of every body that is borrowed to be changed.
            let body = &physics.bodies[self.bodies[slot]];
            let pose = *body.position();
            if big && !piece.shatters.is_empty() && piece.distance(&pose, blast.at) <= blast.break_radius {
                self.retire(rubble, physics, slot);
                let mut dice = Dice::new(seed | (SHATTERS + slot as u64));
                for shard in &piece.shatters {
                    let at = pose.translation + pose.rotation * Vector::from(shard.centre);
                    let motion = throw(&mut dice, towards(at), kind, 1.0);
                    let pose = Pose::from_parts(at, pose.rotation);
                    self.make_piece(rubble, physics, (old.kind, shard.piece, owner), pose, motion);
                }
            } else if let Some(shove) = blast.shove(body.center_of_mass()) {
                let share = if big { self.tuning.big_blast_share } else { 1.0 };
                let velocity = body.linvel() + shove * share;
                let body = &mut physics.bodies[self.bodies[slot]];
                body.set_linvel(velocity, true);
                // One that was knocked away before flies like the others.
                body.set_linear_damping(0.0);
            }
        }
        for (index, part) in self.breakables.iter().enumerate() {
            let reach = blast.break_radius + self.kinds[part.kind as usize].reach;
            if rubble.broken[index] || distance_to_box(&part.pose, part.half_extents, blast.at) > reach {
                continue;
            }
            let mut dice = Dice::new(seed | index as u64);
            self.break_up(rubble, physics, index, owner, |kind, piece, at| {
                if piece.big && kind.topple_speed > 0.0 {
                    let spread = self.tuning.topple_spread;
                    topple(&mut dice, towards(at), part.pose.rotation, kind, piece, spread)
                } else {
                    let share = if piece.big { kind.big_share } else { 1.0 };
                    throw(&mut dice, towards(at), kind, share)
                }
            });
        }
    }

    /// After the physics of a tick: what the `knockers` touch falls over, its pieces flying ahead of the one that
    /// touched it. The first in the list does, when several do.
    pub fn knock_over(&self, rubble: &mut Rubble, physics: &mut PhysicsWorld, knockers: &[Knocker]) {
        let tuning = &self.tuning;
        for (index, part) in self.breakables.iter().enumerate() {
            if !part.knocked_over || rubble.broken[index] {
                continue;
            }
            let touches = |by: &&Knocker| distance_to_box(&part.pose, part.half_extents, by.centre) <= by.radius;
            let Some(by) = knockers.iter().find(touches) else {
                continue;
            };
            let speed = Vector::new(by.velocity.x, 0.0, by.velocity.z);
            let way = level(speed, level(part.pose.translation - by.centre, by.forward));
            let aside = Vector::Y.cross(way);
            let mut dice = Dice::new(by.seed | index as u64);
            self.break_up(rubble, physics, index, by.owner, |kind, _, _| {
                let velocity = speed * dice.between(tuning.knock_share.0, tuning.knock_share.1)
                    + way * dice.between(tuning.knock_ahead.0, tuning.knock_ahead.1)
                    + Vector::Y * dice.between(tuning.knock_up.0, tuning.knock_up.1)
                    + aside * dice.between(-tuning.knock_aside, tuning.knock_aside);
                let back = dice.between(tuning.knock_spin, kind.spin);
                (
                    velocity,
                    -aside * back + Vector::Y * dice.between(-kind.spin, kind.spin),
                )
            });
        }
    }

    /// After the physics of a tick: a light piece that one of the `knockers` runs into, or that flies at one, goes ahead of
    /// it and out of its way. This is instead of a collision, in which a ball catches what lies flat between itself and
    /// the ground, and stops as if at a wall: see [`LIGHT_PIECES`].
    pub fn knock_away(&self, rubble: &Rubble, physics: &mut PhysicsWorld, knockers: &[Knocker]) {
        let dt = physics.integration_parameters.dt;
        for slot in self.big..self.bodies.len() {
            let Some(piece) = rubble.pieces[slot] else {
                continue;
            };
            for by in knockers {
                let body = &physics.bodies[self.bodies[slot]];
                if let Some((velocity, spin)) = self.knocked_away(&piece, body, by, dt) {
                    let body = &mut physics.bodies[self.bodies[slot]];
                    body.set_linvel(velocity, true);
                    body.set_angvel(spin, true);
                    body.set_linear_damping(self.tuning.away_drag);
                }
            }
        }
    }

    /// The velocity and spin that a light piece gets from a knocker; none when they will not have met in `dt` seconds.
    fn knocked_away(&self, piece: &Piece, body: &RigidBody, by: &Knocker, dt: f32) -> Option<(Vector, Vector)> {
        let relative = by.velocity - body.linvel();
        // Most are nowhere near.
        let far = by.radius + self.light_reach + relative.length() * dt;
        if (body.translation() - by.centre).length_squared() > far * far {
            return None;
        }
        let what = &self.kinds[piece.kind as usize].pieces[piece.piece as usize];
        let nearest = what.nearest(body.position(), by.centre);
        let to = nearest - by.centre;
        if to.y < -by.radius {
            // It passes over it.
            return None;
        }
        // Level or up, never down: pressed against the ground it would stay under the ball.
        let to = Vector::new(to.x, to.y.max(0.0), to.z);
        let distance = to.length();
        let ahead = level(relative, by.forward);
        let way = if distance > 1e-3 { to / distance } else { ahead };
        let meet = relative.dot(way);
        if distance > by.radius + meet.max(0.0) * dt {
            return None;
        }

        let tuning = &self.tuning;
        let mut dice = Dice::new(by.seed ^ u64::from(piece.id) << 12);
        let hit = meet.max(0.0);
        let mut share = |(low, high): (f32, f32)| hit * dice.between(low, high);
        let ahead_of_it = (hit + share(tuning.away_ahead)).max(meet + (by.radius - distance) * PUSH_OUT);
        if ahead_of_it < SLOWEST_KNOCK {
            return None;
        }
        let right = Vector::Y.cross(ahead);
        let middle = body.translation() + *body.rotation() * what.balance();
        let aside = if (middle - by.centre).dot(right) < 0.0 {
            -right
        } else {
            right
        };
        let push = way * ahead_of_it + Vector::Y * share(tuning.away_up) + aside * share(tuning.away_aside);
        let turn = (nearest - middle).cross(way) * tuning.away_spin * hit;
        Some((body.linvel() + push, body.angvel() + turn))
    }

    /// How the heavy pieces move, before the physics of a tick stops any of them. For [`landed_on`](Self::landed_on).
    pub fn falling(&self, rubble: &Rubble, physics: &PhysicsWorld) -> Vec<Falling> {
        (0..self.big)
            .filter(|slot| rubble.pieces[*slot].is_some())
            .map(|slot| (slot, &physics.bodies[self.bodies[slot]]))
            .filter(|(_, body)| !body.is_sleeping())
            .map(|(slot, body)| Falling {
                slot,
                velocity: body.linvel(),
                spin: body.angvel(),
                middle: body.center_of_mass(),
            })
            .collect()
    }

    /// After the physics: the owner of a heavy piece that has come down on `body` from above, faster than
    /// `speed` where the body is.
    pub fn landed_on(
        &self,
        rubble: &Rubble,
        physics: &PhysicsWorld,
        falling: &[Falling],
        body: RigidBodyHandle,
        speed: f32,
    ) -> Option<u8> {
        let body = &physics.bodies[body];
        let mine = body.colliders()[0];
        let landed = |piece: &&Falling| {
            // Of the end of a tree that is over the body, not of its middle.
            let here = piece.velocity + piece.spin.cross(body.translation() - piece.middle);
            if here.y > -speed {
                return false;
            }
            let collider = physics.bodies[self.bodies[piece.slot]].colliders()[0];
            // One that comes down in front of the body is a wall to it.
            (physics.narrow_phase.contact_pair(mine, collider)).is_some_and(|pair| {
                let up = if pair.collider1 == mine { 1.0 } else { -1.0 };
                // Of a piece made of several boxes, the pair's plain manifolds have no solved contacts: Rapier merges
                // them into others.
                pair.has_any_active_contact()
                    && (pair.solver_manifolds().iter()).any(|touch| {
                        !touch.data.solver_contacts.is_empty() && touch.data.normal.y * up > LANDED_FROM_ABOVE
                    })
            })
        };
        let piece = falling.iter().find(landed)?;
        rubble.pieces[piece.slot].map(|piece| piece.owner)
    }
}
