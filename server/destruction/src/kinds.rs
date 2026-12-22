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

    /// Gives a collider this piece's shape and mass.
    pub(crate) fn fit(&self, collider: &mut Collider) {
        let cuboid = |part: &PieceBox| {
            let half = part.half_extents;
            SharedShape::cuboid(half.x, half.y, half.z)
        };
        match self.boxes.as_slice() {
            [only] if Vector::from(only.centre) == Vector::ZERO => {
                collider.set_shape(cuboid(only));
                collider.set_mass(self.mass);
            }
            boxes => {
                let parts = boxes.iter();
                let parts = parts.map(|part| (Pose::from_translation(part.centre.into()), cuboid(part)));
                collider.set_shape(SharedShape::compound(parts.collect()));
                collider.set_mass_properties(self.mass_properties());
            }
        }
    }

    /// How heavy it is, where its middle is, and how hard it is to turn about which axes. For several boxes Rapier finds
    /// the axes with the `acos` and `cos` of the system, whose last digit differs from one system to the next, and
    /// copies of a world part when such a piece turns. This takes only `+ - * /` and square roots, which do not.
    fn mass_properties(&self) -> MassProperties {
        let middle = self.balance();
        let size = |part: &PieceBox| part.half_extents.x * part.half_extents.y * part.half_extents.z;
        let density = self.mass / self.boxes.iter().map(size).sum::<f32>();
        let mut inertia = [[0.0; 3]; 3];
        for part in &self.boxes {
            let mass = density * size(part);
            let half = Vector::from(part.half_extents).to_array();
            let off = (Vector::from(part.centre) - middle).to_array();
            // Along each direction: the box's own, and that of its place.
            let spread: [f32; 3] = std::array::from_fn(|i| half[i] * half[i] / 3.0 + off[i] * off[i]);
            for (i, row) in inertia.iter_mut().enumerate() {
                for (k, number) in row.iter_mut().enumerate() {
                    *number += mass
                        * if i == k {
                            spread[(i + 1) % 3] + spread[(i + 2) % 3]
                        } else {
                            -off[i] * off[k]
                        };
                }
            }
        }
        let (inertia, axes) = principal_axes(inertia);
        MassProperties::with_principal_inertia_frame(middle, self.mass, inertia, axes)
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

/// The turn to the axes along which a symmetric matrix has numbers on its diagonal only, and those numbers: Jacobi's method,
/// which turns about one axis after the other, each time so far that one number beside the diagonal goes.
fn principal_axes(mut matrix: [[f32; 3]; 3]) -> (Vector, Rotation) {
    let mut axes = [[1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0]];
    // Each round leaves about the square of what the one before did. After five an f32 has no room for the rest.
    for _ in 0..6 {
        for (i, k) in [(0, 1), (0, 2), (1, 2)] {
            if matrix[i][k] == 0.0 {
                continue;
            }
            let ratio = (matrix[k][k] - matrix[i][i]) / (2.0 * matrix[i][k]);
            let tangent = 1.0f32.copysign(ratio) / (ratio.abs() + (ratio * ratio + 1.0).sqrt());
            let cosine = 1.0 / (tangent * tangent + 1.0).sqrt();
            let sine = tangent * cosine;
            for row in matrix.iter_mut().chain(&mut axes) {
                (row[i], row[k]) = (cosine * row[i] - sine * row[k], sine * row[i] + cosine * row[k]);
            }
            let (one, other) = (Vector::from(matrix[i]), Vector::from(matrix[k]));
            matrix[i] = (one * cosine - other * sine).to_array();
            matrix[k] = (one * sine + other * cosine).to_array();
        }
    }
    let axis = |k: usize| Vector::new(axes[0][k], axes[1][k], axes[2][k]);
    let turned = Rotation::from_mat3(&Matrix::from_cols(axis(0), axis(1), axis(2)));
    (
        Vector::new(matrix[0][0], matrix[1][1], matrix[2][2]),
        turned.normalize(),
    )
}

/// How far `point` is from a box; 0 inside it.
pub(crate) fn distance_to_box(pose: &Pose, half: Vector, point: Vector) -> f32 {
    let local = pose.rotation.inverse() * (point - pose.translation);
    (local.abs() - half).max(Vector::ZERO).length()
}
