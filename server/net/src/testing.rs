//! For the kit's own tests (this crate's, and the C# client's through `server/testplugin`); not
//! part of the netcode's interface.

use crate::simulation::Simulation;
use crate::world::{Input, World};
use rapier3d::prelude::{Rotation, Vector};

/// The demo's [`World`], identical in every byte, hash and pose, except that it says some bodies
/// were [`teleported`](Simulation::teleported) (and, on request, has another fingerprint): a
/// body is flagged on every tick where `(tick + id) % period == 0`.
#[derive(Clone)]
pub struct Flagged {
    pub world: World,
    /// Ticks between a body's teleports; 0 for never.
    pub period: u32,
    /// Added to the world's fingerprint, to make a client the server turns away.
    pub fingerprint_offset: u32,
    /// The step after this tick stops at a mistake (a panic), as a bug in a game's rules would; 0 for never.
    pub fails_at: u32,
}

impl Flagged {
    /// From game data `[period, fingerprint_offset, fails_at]`, a byte missing meaning 0: `[]` is
    /// exactly the demo's world. More bytes are no world.
    pub fn from_data(data: &[u8]) -> Result<Self, String> {
        if data.len() > 3 {
            return Err(format!("the test world takes 3 bytes, not {}", data.len()));
        }
        let number = |at: usize| data.get(at).copied().unwrap_or(0) as u32;
        Ok(Self {
            world: World::new(),
            period: number(0),
            fingerprint_offset: number(1),
            fails_at: number(2),
        })
    }

    fn with(&self, world: World) -> Self {
        Self {
            world,
            period: self.period,
            fingerprint_offset: self.fingerprint_offset,
            fails_at: self.fails_at,
        }
    }
}

impl Simulation for Flagged {
    type Input = Input;

    fn fingerprint(&self) -> u32 {
        Simulation::fingerprint(&self.world).wrapping_add(self.fingerprint_offset)
    }
    fn tick(&self) -> u32 {
        Simulation::tick(&self.world)
    }
    fn step(&mut self) {
        if self.fails_at != 0 && self.tick() == self.fails_at {
            panic!("the test world was told to fail at tick {}", self.fails_at);
        }
        Simulation::step(&mut self.world)
    }
    fn active_mask(&self) -> u16 {
        Simulation::active_mask(&self.world)
    }
    fn set_player_active(&mut self, slot: usize, active: bool) {
        Simulation::set_player_active(&mut self.world, slot, active)
    }
    fn set_player_profile(&mut self, slot: usize, profile: &[u8]) {
        Simulation::set_player_profile(&mut self.world, slot, profile)
    }
    fn input(&self, slot: usize) -> Input {
        Simulation::input(&self.world, slot)
    }
    fn set_input(&mut self, slot: usize, input: Input) {
        Simulation::set_input(&mut self.world, slot, input)
    }
    fn body_count(&self) -> usize {
        Simulation::body_count(&self.world)
    }
    fn pose(&self, id: usize) -> (Vector, Rotation) {
        Simulation::pose(&self.world, id)
    }
    fn teleported(&self, id: usize) -> bool {
        self.period != 0 && (self.tick() as usize + id).is_multiple_of(self.period as usize)
    }
    fn awake_count(&self) -> usize {
        Simulation::awake_count(&self.world)
    }
    fn sync_hash(&self) -> u32 {
        Simulation::sync_hash(&self.world)
    }
    fn to_bytes(&self) -> Vec<u8> {
        Simulation::to_bytes(&self.world)
    }
    fn load(&self, bytes: &[u8]) -> Option<Self> {
        Simulation::load(&self.world, bytes).map(|world| self.with(world))
    }
    fn to_keyframe(&self) -> Option<Vec<u8>> {
        Simulation::to_keyframe(&self.world)
    }
    fn load_keyframe(&self, tick: u32, bytes: &[u8]) -> Option<Self> {
        Simulation::load_keyframe(&self.world, tick, bytes).map(|world| self.with(world))
    }
}
