//! A world of its own for the crate: a floor, a wall, a cone and a ball.

use lsk_destruction::*;
use lsk_net::rapier3d::prelude::*;

/// What a level file would hold: a wall of one heavy block, which comes apart into two light ones, with a light one
/// on top; a cone; a heavy board made of two boxes side by side; a light tile; and a heavy stone of an arch, in three steps.
const KINDS: &str = r#"[
    {
        "upMin": 6, "upMax": 8, "towardsMin": 1, "towardsMax": 3, "side": 1, "spin": 3, "bigShare": 0.8,
        "reach": 0, "toppleSpeed": 0, "toppleChance": 0,
        "pieces": [
            {
                "centre": { "x": 0, "y": -0.25, "z": 0 },
                "boxes": [{ "centre": { "x": 0, "y": 0, "z": 0 }, "halfExtents": { "x": 1, "y": 0.75, "z": 0.5 } }],
                "mass": 300, "big": true, "flies": true,
                "shatters": [
                    { "piece": 1, "centre": { "x": -0.5, "y": 0, "z": 0 } },
                    { "piece": 1, "centre": { "x": 0.5, "y": 0, "z": 0 } }
                ]
            },
            {
                "centre": { "x": 0, "y": 0.75, "z": 0 },
                "boxes": [{ "centre": { "x": 0, "y": 0, "z": 0 }, "halfExtents": { "x": 0.4, "y": 0.2, "z": 0.4 } }],
                "mass": 10, "big": false, "flies": true, "shatters": []
            }
        ]
    },
    {
        "upMin": 3, "upMax": 5, "towardsMin": 0, "towardsMax": 1, "side": 1, "spin": 6, "bigShare": 1,
        "reach": 2, "toppleSpeed": 0, "toppleChance": 0,
        "pieces": [
            {
                "centre": { "x": 0, "y": 0, "z": 0 },
                "boxes": [{ "centre": { "x": 0, "y": 0, "z": 0 }, "halfExtents": { "x": 0.3, "y": 0.5, "z": 0.3 } }],
                "mass": 3, "big": false, "flies": true, "shatters": []
            }
        ]
    },
    {
        "upMin": 0, "upMax": 0, "towardsMin": 0, "towardsMax": 0, "side": 0, "spin": 0, "bigShare": 1,
        "reach": 0, "toppleSpeed": 0, "toppleChance": 0,
        "pieces": [
            {
                "centre": { "x": 0, "y": 0, "z": 0 },
                "boxes": [
                    { "centre": { "x": -0.5, "y": 0, "z": 0 }, "halfExtents": { "x": 0.5, "y": 0.2, "z": 0.5 } },
                    { "centre": { "x": 0.5, "y": 0, "z": 0 }, "halfExtents": { "x": 0.5, "y": 0.2, "z": 0.5 } }
                ],
                "mass": 80, "big": true, "flies": true, "shatters": []
            }
        ]
    },
    {
        "upMin": 0, "upMax": 0, "towardsMin": 0, "towardsMax": 0, "side": 0, "spin": 0, "bigShare": 1,
        "reach": 0, "toppleSpeed": 0, "toppleChance": 0,
        "pieces": [
            {
                "centre": { "x": 0, "y": 0, "z": 0 },
                "boxes": [{ "centre": { "x": 0, "y": 0, "z": 0 }, "halfExtents": { "x": 0.6, "y": 0.2, "z": 0.6 } }],
                "mass": 10, "big": false, "flies": true, "shatters": []
            }
        ]
    },
    {
        "upMin": 0, "upMax": 0, "towardsMin": 0, "towardsMax": 0, "side": 0, "spin": 0, "bigShare": 1,
        "reach": 0, "toppleSpeed": 0, "toppleChance": 0,
        "pieces": [
            {
                "centre": { "x": 0, "y": 0, "z": 0 },
                "boxes": [
                    { "centre": { "x": 0.3, "y": -1.65, "z": 0 }, "halfExtents": { "x": 3, "y": 0.8, "z": 1.3 } },
                    { "centre": { "x": 1, "y": 0, "z": 0.1 }, "halfExtents": { "x": 2.3, "y": 0.8, "z": 1.3 } },
                    { "centre": { "x": 1.6, "y": 1.65, "z": 0.2 }, "halfExtents": { "x": 1.7, "y": 0.8, "z": 1.3 } }
                ],
                "mass": 80, "big": true, "flies": true, "shatters": []
            }
        ]
    }
]"#;

const TUNING: Tuning = Tuning {
    topple_spread: 0.5,
    big_blast_share: 0.5,
    knock_share: (0.9, 1.2),
    knock_ahead: (1.0, 2.0),
    knock_up: (2.0, 4.0),
    knock_aside: 1.0,
    knock_spin: 1.0,
    away_ahead: (0.1, 0.3),
    away_up: (0.1, 0.2),
    away_aside: (0.25, 0.4),
    away_spin: 0.25,
    away_drag: 2.0,
};
const WALL: usize = 0;
const CONE: usize = 1;
/// The kinds of a board, a tile and a stone that fall straight down when they come loose. Only in a world that asks for
/// them.
const BOARD: u8 = 2;
const TILE: u8 = 3;
const STONE: u8 = 4;
const TILE_HALF: Vector = Vector::new(0.6, 0.2, 0.6);
const BIG: usize = 4;
const SMALL: usize = 8;
const RADIUS: f32 = 0.5;

struct World<'a> {
    destruction: &'a Destruction,
    physics: PhysicsWorld,
    rubble: Rubble,
    ball: RigidBodyHandle,
}

fn copy_of(p: &PhysicsWorld) -> PhysicsWorld {
    PhysicsWorld {
        gravity: p.gravity,
        integration_parameters: p.integration_parameters,
        islands: p.islands.clone(),
        broad_phase: p.broad_phase.clone(),
        narrow_phase: p.narrow_phase.clone(),
        bodies: p.bodies.clone(),
        colliders: p.colliders.clone(),
        impulse_joints: p.impulse_joints.clone(),
        multibody_joints: p.multibody_joints.clone(),
        soft_bodies: p.soft_bodies.clone(),
        ccd_solver: p.ccd_solver.clone(),
        ..PhysicsWorld::new()
    }
}

/// The wall stands 6 m along z, the cone 6 m along x, and the ball in the middle.
fn build() -> (Destruction, PhysicsWorld, RigidBodyHandle) {
    build_with(&[])
}

/// The same with more things that break: the kind of each, the middle of its box, that one's half size, and whether it
/// is knocked over.
fn build_with(more: &[(u8, Vector, Vector, bool)]) -> (Destruction, PhysicsWorld, RigidBodyHandle) {
    let kinds: Vec<BreakableKind> = serde_json::from_str(KINDS).unwrap();
    check_kinds(&kinds).unwrap();
    let mut physics = PhysicsWorld::new();
    physics.integration_parameters.dt = lsk_net::TICK_DT;
    physics.gravity = Vector::new(0.0, -9.81, 0.0);
    let floor = RigidBodyBuilder::fixed().translation(Vector::new(0.0, -0.5, 0.0));
    physics.insert(floor, ColliderBuilder::cuboid(100.0, 0.5, 100.0));
    let mut breakables = Vec::new();
    let wall = (0, Vector::new(0.0, 1.0, 6.0), Vector::new(1.0, 1.0, 0.5), false);
    let cone = (1, Vector::new(6.0, 0.5, 0.0), Vector::new(0.3, 0.5, 0.3), true);
    for (kind, at, half, knocked_over) in [wall, cone].iter().chain(more).copied() {
        let pose = Pose::from_translation(at);
        let (body, _) = physics.insert(
            RigidBodyBuilder::fixed().pose(pose),
            ColliderBuilder::cuboid(half.x, half.y, half.z).enabled(!knocked_over),
        );
        breakables.push(Breakable {
            body,
            pose,
            half_extents: half,
            kind,
            knocked_over,
        });
    }
    let (ball, _) = physics.insert(
        RigidBodyBuilder::dynamic()
            .translation(Vector::Y * RADIUS)
            .can_sleep(false),
        ColliderBuilder::ball(RADIUS)
            .mass(100.0)
            .friction(0.0)
            .friction_combine_rule(CoefficientCombineRule::Min)
            .collision_groups(InteractionGroups::all().with_filter(!LIGHT_PIECES)),
    );
    let pieces = add_pieces(&mut physics, (BIG, 1), (SMALL, 2));
    (Destruction::new(TUNING, kinds, breakables, pieces, BIG), physics, ball)
}

impl<'a> World<'a> {
    fn new((destruction, physics, ball): &'a (Destruction, PhysicsWorld, RigidBodyHandle)) -> Self {
        Self {
            destruction,
            physics: copy_of(physics),
            rubble: destruction.rubble(),
            ball: *ball,
        }
    }

    /// Returns whose piece landed on the ball, if one did.
    fn step(&mut self) -> Option<u8> {
        self.destruction.tidy(&mut self.rubble, &mut self.physics, -10.0);
        let falling = self.destruction.falling(&self.rubble, &self.physics);
        self.physics.step();
        let ball = &self.physics.bodies[self.ball];
        let knocker = Knocker {
            centre: ball.translation(),
            radius: RADIUS,
            velocity: ball.linvel(),
            forward: Vector::Z,
            owner: 7,
            seed: 7 << 32,
        };
        (self.destruction).knock_away(&self.rubble, &mut self.physics, &[knocker]);
        (self.destruction).knock_over(&mut self.rubble, &mut self.physics, &[knocker]);
        (self.destruction).landed_on(&self.rubble, &self.physics, &falling, self.ball, 2.0)
    }

    fn run(&mut self, ticks: u32) {
        for _ in 0..ticks {
            self.step();
        }
    }

    /// Pieces fly towards the middle.
    fn blast(&mut self, at: Vector, shot: u64) -> Blast {
        let blast = Blast {
            at,
            break_radius: 0.5,
            radius: 5.0,
            push: 8.0,
            lift: 4.0,
            forward: Vector::Z,
        };
        let middle = |from: Vector| -Vector::new(from.x, 0.0, from.z).normalize();
        (self.destruction).blast(&mut self.rubble, &mut self.physics, &blast, 3, shot << 12, middle);
        blast
    }

    fn put_ball(&mut self, at: Vector, velocity: Vector) {
        let ball = &mut self.physics.bodies[self.ball];
        ball.set_translation(at, true);
        ball.set_linvel(velocity, true);
    }

    fn pieces(&self) -> Vec<usize> {
        let slots = 0..self.rubble.pieces.len();
        slots.filter(|slot| self.rubble.pieces[*slot].is_some()).collect()
    }

    fn piece(&self, slot: usize) -> &RigidBody {
        &self.physics.bodies[self.destruction.pieces()[slot]]
    }

    fn hash(&self) -> Vec<u32> {
        let mut all = Vec::new();
        self.rubble.mix(&mut |value| all.push(value));
        for (_, body) in self.physics.bodies.iter().filter(|(_, body)| body.is_enabled()) {
            let (p, v, w) = (body.translation(), body.linvel(), body.angvel());
            all.extend([p.x, p.y, p.z, v.x, v.y, v.z, w.x, w.y, w.z].map(f32::to_bits));
        }
        all
    }
}

const BEFORE_WALL: Vector = Vector::new(0.0, 1.0, 5.3);

#[test]
fn a_blast_breaks_a_wall_and_its_block_comes_apart_when_hit_again() {
    let built = build();
    let mut world = World::new(&built);
    let blast = world.blast(BEFORE_WALL, 1);
    assert_eq!(world.rubble.broken, [true, false]);
    assert_eq!(world.pieces(), [0, BIG], "a heavy one and a light one");
    assert!(world.rubble.pieces[0].is_some_and(|piece| piece.owner == 3 && piece.just_placed));
    let velocity = world.piece(BIG).linvel();
    assert!(
        velocity.y >= 6.0 && velocity.z < 0.0,
        "up and to the middle: {velocity}"
    );
    // For the game's own bodies: away from it, and nothing out of reach.
    assert!(
        blast
            .shove(Vector::new(0.0, 1.0, 3.0))
            .is_some_and(|push| push.z < 0.0 && push.y > 0.0)
    );
    assert!(blast.shove(Vector::ZERO).is_none());

    world.run(600);
    assert_eq!(world.pieces(), [0, BIG], "they stay");
    assert!(world.piece(0).is_sleeping() && world.piece(BIG).is_sleeping());
    let block = world.piece(0).translation();
    world.blast(block, 2);
    assert_eq!(
        world.pieces(),
        [BIG, BIG + 1, BIG + 2],
        "the block is two light ones now"
    );
    for slot in [BIG + 1, BIG + 2] {
        let up = world.piece(slot).linvel().y;
        assert!(
            (6.0..=8.0).contains(&up),
            "thrown, not pushed by the blast as well: {up}"
        );
    }
}

#[test]
fn a_ball_knocks_the_cone_over_and_does_not_feel_it() {
    let built = build();
    let mut world = World::new(&built);
    world.put_ball(Vector::Y * RADIUS, Vector::X * 10.0);
    world.run(30);
    assert_eq!(world.rubble.broken, [false, false], "not there yet");
    while !world.rubble.broken[CONE] {
        world.step();
        assert!(
            world.physics.bodies[world.ball].translation().x < 6.0,
            "it went through"
        );
    }
    assert_eq!(world.pieces(), [BIG]);
    assert_eq!(world.rubble.pieces[BIG].map(|piece| piece.owner), Some(7));
    let (cone, ball) = (world.piece(BIG).linvel(), world.physics.bodies[world.ball].linvel());
    assert!(ball.x > 9.9, "{ball}");
    assert!(cone.x >= 0.9 * ball.x + 1.0 && cone.y >= 2.0, "{cone}");
}

#[test]
fn a_blast_reaches_the_cone_from_farther_away_than_the_wall() {
    let built = build();
    let mut world = World::new(&built);
    world.blast(Vector::new(6.0, 0.5, 2.0), 1);
    assert_eq!(world.rubble.broken, [false, true]);
}

#[test]
fn a_block_that_lands_on_the_ball_says_whose_it_is() {
    let built = build();
    let mut world = World::new(&built);
    world.blast(BEFORE_WALL, 1);
    while world.piece(0).linvel().y > -3.0 {
        world.step();
    }
    let block = world.piece(0);
    let below = block.translation() - Vector::Y * 1.8;
    let along = Vector::new(block.linvel().x, 0.0, block.linvel().z);
    world.put_ball(Vector::new(below.x, below.y.max(RADIUS), below.z), along);
    let owner = (0..60).find_map(|_| world.step());
    assert_eq!(owner, Some(3));
}

#[test]
fn a_board_of_two_halves_that_lands_flat_on_the_ball_says_whose_it_is() {
    let hung = Vector::new(-6.0, 4.0, 0.0);
    let built = build_with(&[(BOARD, hung, Vector::new(1.0, 0.2, 0.5), false)]);
    // Both halves come down on a ball under the seam, and one on a ball farther out.
    let missed = [0.0, 0.1, 0.4, 0.8].into_iter().filter(|aside| {
        let mut world = World::new(&built);
        world.put_ball(Vector::new(hung.x + aside, RADIUS, hung.z), Vector::ZERO);
        // It comes loose and falls as it hung.
        world.blast(hung + Vector::Y * 0.5, 1);
        assert_eq!(world.pieces(), [0]);
        (0..90).find_map(|_| world.step()) != Some(3)
    });
    let missed: Vec<f32> = missed.collect();
    assert!(
        missed.is_empty(),
        "not noticed with the ball {missed:?} m beside the seam"
    );
}

/// A world where a tile has come loose from `at`, and the same without it. The ball starts at `from`.
fn with_tile(at: Vector, from: Vector, velocity: Vector) -> [(Destruction, PhysicsWorld, RigidBodyHandle); 2] {
    [build_with(&[(TILE, at, TILE_HALF, false)]), build()].map(|(destruction, mut physics, ball)| {
        physics.bodies[ball].set_translation(from, true);
        physics.bodies[ball].set_linvel(velocity, true);
        (destruction, physics, ball)
    })
}

impl World<'_> {
    fn ball(&self) -> (Vector, Vector) {
        let ball = &self.physics.bodies[self.ball];
        (ball.translation(), ball.linvel())
    }

    /// How deep the ball is in the tile.
    fn depth(&self) -> f32 {
        let tile = self.piece(BIG).position();
        let local = tile.rotation.inverse() * (self.ball().0 - tile.translation);
        RADIUS - (local.abs() - TILE_HALF).max(Vector::ZERO).length()
    }
}

#[test]
fn a_ball_knocks_a_light_piece_out_of_its_way_and_does_not_feel_it() {
    // Flat on the floor and lower than the ball's middle, which would press it down and stop.
    let lies = Vector::new(-20.0, 0.2, -20.0);
    for (speed, least, most) in [(2.0, 0.3, 8.0), (15.0, 5.0, 12.0), (40.0, 15.0, 30.0)] {
        for aside in [-0.8, -0.3, 0.0, 0.5] {
            let start = lies + Vector::new(aside, RADIUS - 0.2, -4.0);
            let [with, without] = with_tile(lies, start, Vector::Z * speed);
            let (mut world, mut empty) = (World::new(&with), World::new(&without));
            world.blast(lies, 1);
            assert_eq!(world.pieces(), [BIG]);
            let mut deepest = f32::MIN;
            for tick in 0..60 * 6 {
                world.step();
                empty.step();
                assert_eq!(world.ball(), empty.ball(), "{speed} m/s, {aside} m aside, tick {tick}");
                deepest = deepest.max(world.depth());
            }
            let went = (world.piece(BIG).translation() - lies).length();
            println!("{speed} m/s, {aside} m aside: the tile went {went} m and was {deepest} m in the ball");
            assert!((least..most).contains(&went), "{speed} m/s, {aside} m aside: {went} m");
            assert!(
                deepest < 0.02,
                "{speed} m/s, {aside} m aside: {deepest} m inside the ball"
            );
            assert!(world.piece(BIG).is_sleeping(), "it comes to rest");
        }
    }
}

#[test]
fn a_ball_that_starts_against_a_light_piece_moves_it() {
    let lies = Vector::new(-20.0, 0.2, -20.0);
    let start = lies + Vector::new(0.0, RADIUS - 0.2, -TILE_HALF.z - RADIUS);
    let [with, _] = with_tile(lies, start, Vector::ZERO);
    let mut world = World::new(&with);
    world.blast(lies, 1);
    world.run(120);
    assert!(world.piece(BIG).is_sleeping(), "a ball that stands does nothing to it");
    let before = world.piece(BIG).translation();
    for _ in 0..60 {
        let (at, velocity) = world.ball();
        world.put_ball(at, velocity + Vector::Z * 0.1);
        world.step();
        assert!(world.depth() < 0.02, "{} m inside the ball", world.depth());
    }
    let went = (world.piece(BIG).translation() - before).length();
    assert!(went > 1.0, "{went}");
}

#[test]
fn a_ball_that_is_put_down_in_a_light_piece_pushes_it_out_gently() {
    let lies = Vector::new(-20.0, 0.2, -20.0);
    let start = lies + Vector::new(0.1, RADIUS - 0.2, -0.7);
    let [with, _] = with_tile(lies, start, Vector::ZERO);
    let mut world = World::new(&with);
    world.blast(lies, 1);
    assert!(world.depth() > 0.3, "{}", world.depth());
    world.run(180);
    let went = (world.piece(BIG).translation() - lies).length();
    assert!(
        world.depth() < 0.05 && went < 1.0,
        "{} m inside, went {went} m",
        world.depth()
    );
    assert!(world.piece(BIG).is_sleeping());
}

#[test]
fn a_light_piece_that_falls_on_the_ball_slides_off_it() {
    let start = Vector::new(-20.0, RADIUS, -20.0);
    let hung = start + Vector::new(0.1, 3.0, 0.0);
    let [with, without] = with_tile(hung, start, Vector::ZERO);
    let (mut world, mut empty) = (World::new(&with), World::new(&without));
    world.blast(hung, 1);
    for tick in 0..60 * 8 {
        world.step();
        empty.step();
        assert_eq!(world.ball(), empty.ball(), "tick {tick}");
        assert!(world.depth() < 0.1, "{} m inside the ball at {tick}", world.depth());
    }
    assert!(world.piece(BIG).translation().y < 0.5, "it lies on the floor");
    assert!(world.piece(BIG).is_sleeping());
}

#[test]
fn a_heavy_piece_still_lies_on_a_light_one() {
    // Light pieces are nothing only to what knocks them away.
    let lies = Vector::new(-20.0, 0.2, -20.0);
    let hung = lies + Vector::Y * 1.0;
    let built = build_with(&[
        (TILE, lies, TILE_HALF, false),
        (BOARD, hung, Vector::new(1.0, 0.2, 0.5), false),
    ]);
    let mut world = World::new(&built);
    world.blast(lies + Vector::Y * 0.5, 1);
    assert_eq!(world.pieces(), [0, BIG]);
    world.run(60 * 6);
    let board = world.piece(0).translation().y;
    assert!((0.55..0.65).contains(&board), "on the tile it is 0.6 m up, not {board}");
    assert!(world.piece(0).is_sleeping() && world.piece(BIG).is_sleeping());
}

#[test]
fn a_piece_of_several_boxes_is_as_hard_to_turn_on_every_system() {
    let hung = Vector::new(-6.0, 6.0, 0.0);
    let built = build_with(&[(STONE, hung, Vector::splat(1.0), false)]);
    let mut world = World::new(&built);
    world.blast(hung, 1);
    let collider = &world.physics.colliders[world.piece(0).colliders()[0]];
    let own = collider.mass_properties();
    // As hard as Rapier finds it, which asks the system for cosines on the way.
    let mut rapiers = collider.shape().mass_properties(1.0);
    rapiers.set_mass(80.0, true);
    assert!((own.mass() - 80.0).abs() < 1e-3);
    assert!((own.local_com - rapiers.local_com).length() < 1e-4);
    let (a, b) = (own.reconstruct_inertia_matrix(), rapiers.reconstruct_inertia_matrix());
    let differ = (a - b).to_cols_array().map(f32::abs).into_iter().fold(0.0, f32::max);
    let most = b.to_cols_array().into_iter().fold(0.0, f32::max);
    assert!(differ < most * 1e-5, "{a} is not {b}");
    // And to the last bit the same wherever this runs, or copies of a world go different ways when it turns.
    let turned = own.principal_inertia_local_frame;
    let numbers = [own.local_com.to_array(), own.inv_principal_inertia.to_array()].concat();
    let numbers = numbers.into_iter().chain(turned.to_array());
    let bits: Vec<String> = numbers.map(|number| format!("{:08x}", number.to_bits())).collect();
    assert_eq!(
        bits.join(" "),
        "3f5880bb be9ce436 3da6c406 3bcc3cf3 3b6dbad4 3b3d4628 3d1e9171 bc144f6a 3ea09c37 3f72dd7d"
    );
}

#[test]
fn mended_everything_is_as_it_was() {
    let built = build();
    let mut world = World::new(&built);
    let hits_wall = |world: &mut World| {
        world.put_ball(Vector::Y * RADIUS, Vector::Z * 10.0);
        world.run(90);
        world.physics.bodies[world.ball].translation().z < 6.0
    };
    assert!(hits_wall(&mut world));
    world.blast(BEFORE_WALL, 1);
    world.blast(Vector::new(6.0, 0.5, 0.0), 2);
    assert_eq!(world.rubble.broken, [true, true]);
    world.run(60);
    world.destruction.mend(&mut world.rubble, &mut world.physics);
    assert_eq!(world.rubble.broken, [false, false]);
    assert!(world.pieces().is_empty());
    assert!(hits_wall(&mut world));
    // The cone is back, and still not in the way.
    world.put_ball(Vector::new(3.0, RADIUS, 0.0), Vector::X * 10.0);
    world.run(30);
    assert!(world.rubble.broken[CONE] && !world.rubble.broken[WALL]);
    assert!(world.physics.bodies[world.ball].linvel().x > 9.0);
}

#[test]
fn the_oldest_pieces_make_way() {
    let built = build();
    let mut world = World::new(&built);
    for shot in 1..=20 {
        world.blast(BEFORE_WALL, shot);
        world.run(5);
        world.rubble.broken[WALL] = false;
    }
    let ids = |slots: std::ops::Range<usize>| slots.map(|slot| world.rubble.pieces[slot].map(|piece| piece.id));
    let newest = ids(0..BIG + SMALL).flatten().max().unwrap();
    assert!(newest > 30);
    let light: Vec<_> = ids(BIG..BIG + SMALL).map(Option::unwrap).collect();
    assert!(
        light.iter().all(|id| *id + 3 * SMALL as u32 > newest),
        "{light:?} of {newest}"
    );
}

#[test]
fn a_copy_and_a_loaded_world_go_on_the_same() {
    let built = build();
    let mut world = World::new(&built);
    world.put_ball(Vector::Y * RADIUS, Vector::X * 10.0);
    world.blast(BEFORE_WALL, 1);
    world.run(30);
    let bytes = postcard::to_stdvec(&(&world.rubble, &world.physics)).unwrap();
    let (rubble, physics): (Rubble, PhysicsWorld) = postcard::from_bytes(&bytes).unwrap();
    assert!(world.destruction.fits(&rubble));
    let mut others = [
        World {
            physics,
            rubble,
            ..World::new(&built)
        },
        World {
            physics: copy_of(&world.physics),
            rubble: world.rubble.clone(),
            ..World::new(&built)
        },
    ];
    for tick in 0..300 {
        for world in others.iter_mut().chain([&mut world]) {
            if tick == 100 {
                let block = world.piece(0).translation();
                world.blast(block, 2);
            }
            world.step();
        }
        for other in &others {
            assert_eq!(other.hash(), world.hash(), "tick {tick}");
        }
    }
    assert_eq!(world.rubble.broken, [true, true]);
    assert_eq!(world.pieces().len(), 4);
}

#[test]
fn what_makes_no_sense_is_refused() {
    let built = build();
    let world = World::new(&built);
    let mut kinds: Vec<BreakableKind> = serde_json::from_str(KINDS).unwrap();
    kinds[0].pieces[0].shatters[0].piece = 0;
    assert!(check_kinds(&kinds).is_err(), "a block that breaks into itself");
    let mut other = world.rubble.clone();
    other.broken.pop();
    assert!(!world.destruction.fits(&other));
    let mut other = world.rubble.clone();
    other.pieces[0] = Some(Piece {
        id: 1,
        kind: 9,
        piece: 0,
        owner: 0,
        just_placed: false,
    });
    assert!(!world.destruction.fits(&other));
}
