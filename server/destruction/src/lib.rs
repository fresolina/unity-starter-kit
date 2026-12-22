//! Things in a networked world that break: walls that fly to pieces, trees that topple, cones that
//! are knocked over, and the pieces that lie about afterwards. For any deterministic
//! [`Simulation`](lsk_net::simulation::Simulation) with a Rapier world.
//!
//! The pieces are a fixed number of bodies that exist from the start, switched off until something
//! breaks: the world then has the same bodies in the same order everywhere, and what the most
//! destructive game can cost is known. When all are in use the oldest is taken.
//!
//! A game uses it like this:
//!
//! 1. It has a list of [`BreakableKind`]s, from its level file, and checks it with [`check_kinds`].
//! 2. Building its world, it inserts a fixed body for each thing that breaks and describes it with a
//!    [`Breakable`]. After everything else it adds the bodies for the pieces with [`add_pieces`],
//!    and makes one [`Destruction`] of it all. That never changes, so copies of the world share it.
//! 3. A [`Rubble`] is what has happened so far. It is part of the world's state: the game clones and
//!    serialises it with the rest, gives it to its hash with [`Rubble::mix`], and turns away one from
//!    the network that is not [`Destruction::fits`].
//! 4. Every tick, before the physics: [`Destruction::tidy`], then [`Destruction::blast`] for each
//!    explosion, and [`Destruction::falling`]. After the physics: [`Destruction::landed_on`] for each
//!    body that a heavy piece hurts, and with those that knock things about [`Destruction::knock_away`], for the
//!    light pieces in their way, and [`Destruction::knock_over`].
//! 5. [`Destruction::mend`] makes everything whole again.
//!
//! The game decides who or what an owner is, what a hit does, and which way pieces fly by
//! preference: it passes a function from a place to a level direction, for example towards where
//! the players are.
//!
//! **Chance** comes from seeds that the game passes in, not from the world's own dice, so that the
//! pieces a client foresees are the right ones even while it does not know of a draw that somebody
//! else has caused. Make a seed of what caused the breaking (who, and which shot of theirs), different for each
//! cause, and leave its lowest 12 bits zero: they are for telling apart what one cause breaks.

mod destruction;
mod kinds;

pub use destruction::{
    Blast, Breakable, Destruction, Falling, Knocker, LIGHT_PIECES, Piece, Rubble, Tuning, add_pieces,
};
pub use kinds::{BreakableKind, BreakablePiece, PieceBox, Point, Shard, check_kinds};
