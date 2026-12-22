//! What breaks into what: data that a game exports with its levels.

use lsk_net::rapier3d::prelude::*;
use serde::{Deserialize, Serialize};

/// A place or a size, with its numbers by name in a level file.
#[derive(Clone, Copy, Debug, Serialize, Deserialize)]
pub struct Point {
    pub x: f32,
    pub y: f32,
    pub z: f32,
}

impl From<Point> for Vector {
    fn from(p: Point) -> Self {
        Vector::new(p.x, p.y, p.z)
    }
}

/// A kind of thing that breaks, such as a wall, a tree or a cone. Speeds are in metres per second, the spin in
/// radians per second.
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct BreakableKind {
    pub up_min: f32,
    pub up_max: f32,
    /// The way the game prefers for pieces; negative is the opposite way.
    pub towards_min: f32,
    pub towards_max: f32,
    pub side: f32,
    pub spin: f32,
    /// How much of those speeds the heavy pieces get.
    pub big_share: f32,
    /// How much farther from an explosion than others it still breaks: a tree behind a wall falls when the
    /// wall is hit.
    pub reach: f32,
    /// A tall one does not fly apart: its heavy pieces topple, starting this fast in radians per second.
    /// 0 for one that flies.
    pub topple_speed: f32,
    /// How often it topples the preferred way rather than the opposite one, 0 to 1.
    pub topple_chance: f32,
    pub pieces: Vec<BreakablePiece>,
}

#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct BreakablePiece {
    /// From the centre of the whole box, in its own directions.
    pub centre: Point,
    /// What it is made of; their centres are from its own.
    pub boxes: Vec<PieceBox>,
    pub mass: f32,
    /// Heavy: it is in the way, and comes apart when it is hit again.
    pub big: bool,
    /// It is there as soon as the whole breaks, not only when a heavy piece is hit again.
    pub flies: bool,
    /// What a heavy one breaks into when it is hit again.
    pub shatters: Vec<Shard>,
}

#[derive(Clone, Copy, Debug, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PieceBox {
    pub centre: Point,
    pub half_extents: Point,
}

#[derive(Clone, Copy, Debug, Serialize, Deserialize)]
pub struct Shard {
    /// Index into the pieces of the same breakable.
    pub piece: u8,
    /// From the centre of the piece that breaks, in its own directions.
    pub centre: Point,
}

/// Refuses kinds that [`Destruction`](crate::Destruction) could not work with.
pub fn check_kinds(kinds: &[BreakableKind]) -> Result<(), String> {
    if kinds.len() > u8::MAX as usize {
        return Err("there are too many kinds of breakable".into());
    }
    for kind in kinds {
        // A light piece that shattered would never end.
        let known = |piece: &BreakablePiece| {
            let light = |shard: &Shard| kind.pieces.get(shard.piece as usize).is_some_and(|into| !into.big);
            !piece.boxes.is_empty() && (piece.big || piece.shatters.is_empty()) && piece.shatters.iter().all(light)
        };
        if kind.pieces.len() > u8::MAX as usize || !kind.pieces.iter().all(known) {
            return Err("a breakable's pieces make no sense".into());
        }
    }
    Ok(())
}

impl BreakablePiece {
    /// The middle of its weight, which is spread evenly over its boxes.
    pub(crate) fn balance(&self) -> Vector {
        let (mut sum, mut volume) = (Vector::ZERO, 0.0);
        for part in &self.boxes {
            let half = part.half_extents;
            let size = half.x * half.y * half.z;
            sum += Vector::from(part.centre) * size;
            volume += size;
        }
        sum / volume
    }

    pub(crate) fn shape(&self) -> SharedShape {
        let cuboid = |half: Vector| SharedShape::cuboid(half.x, half.y, half.z);
        match self.boxes.as_slice() {
            [only] if Vector::from(only.centre) == Vector::ZERO => cuboid(only.half_extents.into()),
            boxes => SharedShape::compound(
                (boxes.iter())
                    .map(|part| {
                        (
                            Pose::from_translation(part.centre.into()),
                            cuboid(part.half_extents.into()),
                        )
                    })
                    .collect(),
            ),
        }
    }

    /// How far `point` is from the nearest of its boxes; 0 inside one.
    pub(crate) fn distance(&self, pose: &Pose, point: Vector) -> f32 {
        (self.nearest(pose, point) - point).length()
    }

    /// How far it reaches from its origin, at most.
    pub(crate) fn reach(&self) -> f32 {
        let corners = self
            .boxes
            .iter()
            .map(|part| Vector::from(part.centre).abs() + Vector::from(part.half_extents));
        corners.map(|corner| corner.length()).fold(0.0, f32::max)
    }

    /// The place in its boxes that is nearest to `point`: that itself inside one.
    pub(crate) fn nearest(&self, pose: &Pose, point: Vector) -> Vector {
        let local = pose.rotation.inverse() * (point - pose.translation);
        let places = self.boxes.iter().map(|part| {
            let (centre, half) = (Vector::from(part.centre), Vector::from(part.half_extents));
            centre + (local - centre).clamp(-half, half)
        });
        let nearest = places.min_by(|a, b| (*a - local).length().total_cmp(&(*b - local).length()));
        pose.translation + pose.rotation * nearest.expect("a piece has boxes")
    }
}

/// How far `point` is from a box; 0 inside it.
pub(crate) fn distance_to_box(pose: &Pose, half: Vector, point: Vector) -> f32 {
    let local = pose.rotation.inverse() * (point - pose.translation);
    (local.abs() - half).max(Vector::ZERO).length()
}
