//! Quantised body state: what a snapshot carries per body, and what the client compares its
//! prediction against.

use rapier3d::prelude::{Rotation, Vector};

/// Position units per metre (1 mm steps, range ±32 m: the arena is 33 m across).
pub const POS_SCALE: f32 = 1024.0;
/// Linear velocity units per m/s (range ±128 m/s).
pub const LIN_SCALE: f32 = 256.0;
/// Angular velocity units per rad/s (range ±32 rad/s).
pub const ANG_SCALE: f32 = 1024.0;

/// Set on a body that is asleep. A sleeping body has no velocity.
pub const FLAG_SLEEPING: u8 = 1;

/// One body's state as sent on the wire.
#[derive(Clone, Copy, PartialEq, Eq, Default, Debug)]
pub struct QBody {
    pub pos: [i16; 3],
    /// Smallest-three quaternion: 2 bits for the dropped component, then 3 x 10 bits.
    pub rot: u32,
    pub lin: [i16; 3],
    pub ang: [i16; 3],
    pub flags: u8,
}

impl QBody {
    pub fn is_moving(&self) -> bool {
        self.lin != [0; 3] || self.ang != [0; 3]
    }

    /// True when this predicted state matches the server's within what quantisation and a
    /// different solver history can explain. Anything further apart is a misprediction.
    ///
    /// A body the server has put to sleep only has to be in the same place and nearly still:
    /// ours may still be settling the last millimetre, and rewinding it for that would only make
    /// it settle again.
    pub fn agrees_with(&self, server: &QBody) -> bool {
        const POS_TOLERANCE: i32 = 16; // 1.6 cm
        const LIN_TOLERANCE: i32 = 40; // 0.16 m/s
        const ANG_TOLERANCE: i32 = 160; // 0.16 rad/s
        const ROT_MIN_DOT: f32 = 0.9998; // about 2 degrees
        const SETTLING: i32 = 4;
        let within = |a: &[i16; 3], b: &[i16; 3], tolerance: i32| {
            a.iter().zip(b).all(|(a, b)| (*a as i32 - *b as i32).abs() <= tolerance)
        };
        let slack = if server.flags & FLAG_SLEEPING != 0 { SETTLING } else { 1 };
        within(&self.pos, &server.pos, POS_TOLERANCE)
            && within(&self.lin, &server.lin, LIN_TOLERANCE * slack)
            && within(&self.ang, &server.ang, ANG_TOLERANCE * slack)
            && (self.rot == server.rot
                || unpack_rotation(self.rot).dot(unpack_rotation(server.rot)).abs() >= ROT_MIN_DOT)
    }
}

fn quantise(value: f32, scale: f32) -> i16 {
    let scaled = (value * scale).round();
    // NaN (a body the solver lost) lands on 0 here; the world resets such bodies anyway.
    scaled.clamp(i16::MIN as f32, i16::MAX as f32) as i16
}

pub fn pack_vector(v: Vector, scale: f32) -> [i16; 3] {
    [quantise(v.x, scale), quantise(v.y, scale), quantise(v.z, scale)]
}

pub fn unpack_vector(q: [i16; 3], scale: f32) -> Vector {
    Vector::new(q[0] as f32 / scale, q[1] as f32 / scale, q[2] as f32 / scale)
}

const ROT_RANGE: f32 = std::f32::consts::FRAC_1_SQRT_2;
const ROT_MAX: f32 = 511.0;

pub fn pack_rotation(q: Rotation) -> u32 {
    let c = [q.x, q.y, q.z, q.w];
    let mut largest = 0;
    for i in 1..4 {
        if c[i].abs() > c[largest].abs() {
            largest = i;
        }
    }
    // q and -q are the same rotation: send the one whose dropped component is positive.
    let sign = if c[largest] < 0.0 { -1.0 } else { 1.0 };
    let mut packed = largest as u32;
    for (i, component) in c.iter().enumerate() {
        if i == largest {
            continue;
        }
        let unit = (component * sign / ROT_RANGE).clamp(-1.0, 1.0);
        let bits = (unit * ROT_MAX).round() as i32 + 512;
        packed = (packed << 10) | (bits as u32 & 0x3FF);
    }
    packed
}

pub fn unpack_rotation(packed: u32) -> Rotation {
    let largest = (packed >> 30) as usize;
    let mut c = [0.0f32; 4];
    let mut sum = 0.0;
    let mut shift = 20;
    for (i, slot) in c.iter_mut().enumerate() {
        if i == largest {
            continue;
        }
        let bits = ((packed >> shift) & 0x3FF) as i32 - 512;
        *slot = bits as f32 / ROT_MAX * ROT_RANGE;
        sum += *slot * *slot;
        shift -= 10;
    }
    c[largest] = (1.0 - sum).max(0.0).sqrt();
    Rotation::from_xyzw(c[0], c[1], c[2], c[3]).normalize()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rotation_survives_packing() {
        let samples = [
            Rotation::IDENTITY,
            Rotation::from_xyzw(0.5, 0.5, 0.5, 0.5),
            Rotation::from_xyzw(0.1, -0.7, 0.2, -0.68).normalize(),
            Rotation::from_xyzw(-0.9, 0.1, 0.3, 0.05).normalize(),
        ];
        for q in samples {
            let back = unpack_rotation(pack_rotation(q));
            assert!(q.dot(back).abs() > 0.99999, "{q:?} came back as {back:?}");
        }
    }

    #[test]
    fn vectors_clamp_instead_of_wrapping() {
        assert_eq!(
            pack_vector(Vector::new(1000.0, -1000.0, 0.5), POS_SCALE),
            [i16::MAX, i16::MIN, 512]
        );
    }
}
