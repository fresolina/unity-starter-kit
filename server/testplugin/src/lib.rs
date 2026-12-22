//! A library for the kit's C# client tests only (loaded by the Unity Editor's tests, never by a
//! player): the real server ([`ServerCore`] and [`RoomServer`]), the reference clients
//! ([`ClientCore`] and [`LobbyClient`]) and a test world, behind a C interface, so the C# client
//! can be run against the server and compared with the Rust client step by step.
//!
//! The world is [`Flagged`]: the demo's arena with some bodies flagged as teleported, exported as
//! `lskt_world_*`. Its game data is that of [`Flagged::from_data`].
//!
//! Peers are `u32` at this boundary and `usize` inside (the room server's rate limits are defined
//! for `usize`). Every pointer may be null, which makes a call do nothing (or return 0).

use lsk_net::MAX_PLAYERS;
use lsk_net::client::{ClientCore, ClientStats};
use lsk_net::lobby::LobbyClient;
use lsk_net::protocol::{self, Reader, RoomStateHead};
use lsk_net::rooms::{LobbyView, RoomGame, RoomLimits, RoomServer, Start};
use lsk_net::server::ServerCore;
use lsk_net::simulation::{PlayerInput, Simulation};
use lsk_net::testing::Flagged;
use lsk_net::world::Input;
use lsk_net::world_abi::{slice, unity_pose};
use std::collections::VecDeque;

lsk_net::export_world_abi! {
    prefix: "lskt",
    world: lsk_net::testing::Flagged,
    new: lsk_net::testing::Flagged::from_data,
    pose: lsk_net::world_abi::unity_pose,
}

/// The bytes at `(ptr, len)`, or the empty slice for a null pointer.
unsafe fn bytes<'a>(ptr: *const u8, len: u32) -> &'a [u8] {
    unsafe { slice(ptr, len) }.unwrap_or(&[])
}

/// Copies `packet` to `buffer` if it fits; returns its length, or 0 when it does not fit.
unsafe fn copy_out(packet: &[u8], buffer: *mut u8, capacity: u32) -> u32 {
    if buffer.is_null() || packet.len() > capacity as usize {
        return 0;
    }
    unsafe { std::ptr::copy_nonoverlapping(packet.as_ptr(), buffer, packet.len()) };
    packet.len() as u32
}

unsafe fn write<T>(out: *mut T, value: T) {
    if let Some(out) = unsafe { out.as_mut() } {
        *out = value;
    }
}

unsafe fn write_pose(position: *mut [f32; 3], rotation: *mut [f32; 4], pose: ([f32; 3], [f32; 4])) {
    unsafe {
        write(position, pose.0);
        write(rotation, pose.1);
    }
}

// ---------------------------------------------------------------------------------------------
// The rooms game: everything passes; all ready and full starts at once, all ready otherwise after
// a countdown. A member whose bytes are [0] does not race. A race is over after `race_ticks`.
// ---------------------------------------------------------------------------------------------

pub struct TestRooms {
    countdown_ticks: u32,
    race_ticks: u32,
}

impl RoomGame for TestRooms {
    type World = Flagged;

    fn settings(&mut self, requested: &[u8], _: u8) -> Option<Vec<u8>> {
        Some(requested.to_vec())
    }
    fn profile(&mut self, requested: &[u8]) -> Option<Vec<u8>> {
        Some(requested.to_vec())
    }
    fn member_bytes(&mut self, _: &[u8], requested: &[u8]) -> Option<Vec<u8>> {
        Some(requested.to_vec())
    }
    fn start(&mut self, lobby: &LobbyView) -> Start {
        if !lobby.members.iter().all(|member| member.ready) {
            Start::Not
        } else if lobby.members.len() >= lobby.max_members as usize {
            Start::Now
        } else {
            Start::After(self.countdown_ticks)
        }
    }
    fn create_world(&mut self, lobby: &LobbyView, _: u64) -> Result<(Flagged, Vec<u8>, u16), String> {
        let racers = lobby
            .members
            .iter()
            .filter(|member| member.bytes != [0u8].as_slice())
            .fold(0u16, |mask, member| mask | 1 << member.index);
        Ok((Flagged::from_data(&[])?, vec![7], racers))
    }
    fn race_status(&self, world: &Flagged) -> (Vec<u8>, bool) {
        let tick = world.tick();
        (vec![(tick / 600) as u8], tick >= self.race_ticks)
    }
    fn listing(&self, lobby: &LobbyView) -> Vec<u8> {
        lobby
            .members
            .iter()
            .find(|member| member.owner)
            .map_or(Vec::new(), |member| member.profile.to_vec())
    }
    fn catalog(&self) -> &[u8] {
        b"the test catalogue"
    }
}

// ---------------------------------------------------------------------------------------------
// Servers.
// ---------------------------------------------------------------------------------------------

enum Core {
    One(Box<ServerCore<usize, Flagged>>),
    Rooms(Box<RoomServer<usize, TestRooms>>),
}

pub struct TestServer {
    core: Core,
    /// What the server sent, oldest first: (peer, bytes).
    outbox: VecDeque<(u32, Vec<u8>)>,
}

impl TestServer {
    fn race(&self, room: u32) -> Option<&ServerCore<usize, Flagged>> {
        match (&self.core, room) {
            (Core::One(core), 0) => Some(core),
            (Core::Rooms(rooms), number) if number != 0 => rooms.race(number),
            _ => None,
        }
    }
}

/// What a test reads of a server's world. Matches `TestServerState` in C#.
#[repr(C)]
pub struct LskTestServerState {
    pub tick: u32,
    pub sync_hash: u32,
    pub players: u32,
    pub active_mask: u32,
    pub transfers: u32,
    pub keyframes: u32,
    pub desyncs: u32,
}

/// A one-world server of [`Flagged`] made from `data`, admitting `max_players`.
///
/// # Safety
/// `data`: `len` readable bytes or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_server_new(max_players: u32, data: *const u8, len: u32) -> *mut TestServer {
    let world = Flagged::from_data(unsafe { bytes(data, len) }).expect("a test's own data");
    Box::into_raw(Box::new(TestServer {
        core: Core::One(Box::new(ServerCore::new(world, max_players as usize))),
        outbox: VecDeque::new(),
    }))
}

/// A room server of [`TestRooms`], its room numbers drawn from `seed`.
#[unsafe(no_mangle)]
pub extern "C" fn lsk_test_rooms_new(seed: u64, countdown_ticks: u32, race_ticks: u32) -> *mut TestServer {
    let game = TestRooms {
        countdown_ticks,
        race_ticks,
    };
    Box::into_raw(Box::new(TestServer {
        core: Core::Rooms(Box::new(RoomServer::with_seed(game, RoomLimits::default(), seed))),
        outbox: VecDeque::new(),
    }))
}

/// # Safety
/// `server` from `lsk_test_server_new` or `lsk_test_rooms_new`, not used afterwards.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_server_free(server: *mut TestServer) {
    if !server.is_null() {
        drop(unsafe { Box::from_raw(server) });
    }
}

/// Hands the server a datagram from `peer`; `verified` as WebTransport would say.
///
/// # Safety
/// A live server or null; `data`: `len` readable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_server_receive(
    server: *mut TestServer,
    peer: u32,
    verified: u32,
    data: *const u8,
    len: u32,
) {
    let Some(TestServer { core, outbox }) = (unsafe { server.as_mut() }) else {
        return;
    };
    let data = unsafe { bytes(data, len) };
    let mut send = |to: &usize, bytes: &[u8]| outbox.push_back((*to as u32, bytes.to_vec()));
    match core {
        Core::One(core) => core.handle_packet(peer as usize, verified != 0, data, &mut send),
        Core::Rooms(rooms) => rooms.handle_packet(peer as usize, verified != 0, data, &mut send),
    }
}

/// One tick of the server.
///
/// # Safety
/// A live server or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_server_tick(server: *mut TestServer) {
    let Some(TestServer { core, outbox }) = (unsafe { server.as_mut() }) else {
        return;
    };
    let mut send = |to: &usize, bytes: &[u8]| outbox.push_back((*to as u32, bytes.to_vec()));
    match core {
        Core::One(core) => core.tick(&mut send),
        Core::Rooms(rooms) => rooms.tick(&mut send),
    }
}

/// The oldest datagram the server sent and nobody has taken: its length (0 when there is none, or
/// when it does not fit, in which case it is dropped), and the peer it is for.
///
/// # Safety
/// A live server or null; `buffer`: `capacity` writable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_server_poll(
    server: *mut TestServer,
    peer: *mut u32,
    buffer: *mut u8,
    capacity: u32,
) -> u32 {
    let Some(server) = (unsafe { server.as_mut() }) else {
        return 0;
    };
    let Some((to, packet)) = server.outbox.pop_front() else {
        return 0;
    };
    unsafe {
        write(peer, to);
        copy_out(&packet, buffer, capacity)
    }
}

/// A transport saying `peer`'s session ended.
///
/// # Safety
/// A live server or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_server_disconnect(server: *mut TestServer, peer: u32) {
    match unsafe { server.as_mut() }.map(|server| &mut server.core) {
        Some(Core::One(core)) => core.disconnect_peer(&(peer as usize)),
        Some(Core::Rooms(rooms)) => rooms.disconnect_peer(&(peer as usize)),
        None => {}
    }
}

/// # Safety
/// A live server or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_server_request_keyframe(server: *mut TestServer) {
    if let Some(Core::One(core)) = unsafe { server.as_mut() }.map(|server| &mut server.core) {
        core.request_keyframe();
    }
}

/// # Safety
/// A live server or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_server_set_keyframe_interval(server: *mut TestServer, ticks: u32) {
    if let Some(Core::One(core)) = unsafe { server.as_mut() }.map(|server| &mut server.core) {
        core.set_keyframe_interval(ticks);
    }
}

/// # Safety
/// A live server or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_server_set_tick_cost(server: *mut TestServer, microseconds: u32) {
    match unsafe { server.as_mut() }.map(|server| &mut server.core) {
        Some(Core::One(core)) => core.set_tick_cost(microseconds),
        Some(Core::Rooms(rooms)) => rooms.set_tick_cost(microseconds),
        None => {}
    }
}

/// What the server answers a query with.
///
/// # Safety
/// A live server or null; `text`: `len` readable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_server_set_description(server: *mut TestServer, text: *const u8, len: u32) {
    let text = unsafe { bytes(text, len) };
    match unsafe { server.as_mut() }.map(|server| &mut server.core) {
        Some(Core::One(core)) => core.set_description(text),
        Some(Core::Rooms(rooms)) => rooms.set_description(text),
        None => {}
    }
}

/// The world of the one-world server (`room` 0) or of a room's race: 1, or 0 when there is none.
///
/// # Safety
/// A live server or null; `out` writable or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_server_state(
    server: *const TestServer,
    room: u32,
    out: *mut LskTestServerState,
) -> u32 {
    let Some(core) = unsafe { server.as_ref() }.and_then(|server| server.race(room)) else {
        return 0;
    };
    let world = core.world();
    let stats = core.stats();
    unsafe {
        write(
            out,
            LskTestServerState {
                tick: world.tick(),
                sync_hash: world.sync_hash(),
                players: core.player_count() as u32,
                active_mask: world.active_mask() as u32,
                transfers: stats.transfers,
                keyframes: stats.keyframes,
                desyncs: stats.desyncs,
            },
        );
    }
    1
}

/// A body's pose in the server's world, in Unity's coordinates. Returns 1 when the body counts in
/// a comparison of drawn worlds (a prop, or a player in the world), else 0.
///
/// # Safety
/// A live server or null; the outputs writable or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_server_pose(
    server: *const TestServer,
    room: u32,
    id: u32,
    position: *mut [f32; 3],
    rotation: *mut [f32; 4],
) -> u32 {
    let Some(core) = unsafe { server.as_ref() }.and_then(|server| server.race(room)) else {
        return 0;
    };
    let world = core.world();
    let id = id as usize;
    if id >= world.body_count() {
        return 0;
    }
    let (p, r) = world.pose(id);
    unsafe { write_pose(position, rotation, unity_pose(p, r)) };
    (id >= MAX_PLAYERS || world.is_active(id)) as u32
}

/// The numbers of the rooms there are, in order (up to `capacity`); returns how many there are.
///
/// # Safety
/// A live server or null; `out`: `capacity` writable values.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_room_numbers(server: *const TestServer, out: *mut u32, capacity: u32) -> u32 {
    let Some(Core::Rooms(rooms)) = unsafe { server.as_ref() }.map(|server| &server.core) else {
        return 0;
    };
    let numbers = rooms.room_numbers();
    if !out.is_null() {
        for (index, number) in numbers.iter().take(capacity as usize).enumerate() {
            unsafe { out.add(index).write(*number) };
        }
    }
    numbers.len() as u32
}

// ---------------------------------------------------------------------------------------------
// The reference race client: ClientCore over Flagged, measuring no time.
// ---------------------------------------------------------------------------------------------

type Client = ClientCore<Flagged>;

/// Matches `TestClientStats` in C#.
#[repr(C)]
pub struct LskStats {
    pub tick: u32,
    pub confirmed_tick: u32,
    pub packets: u32,
    pub snapshots: u32,
    pub corrections: u32,
    pub replayed_ticks: u32,
    pub lead: i32,
    pub round_trip_ms: f32,
    pub time_scale: f32,
    pub awake_bodies: u32,
    pub players: u32,
    pub pending_inputs: u32,
    pub loading_have: u32,
    pub loading_total: u32,
    pub last_replay_ticks: u32,
}

/// # Safety
/// `data`: `len` readable bytes or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_new(data: *const u8, len: u32) -> *mut Client {
    let mut client = ClientCore::new(Flagged::from_data(unsafe { bytes(data, len) }).expect("a test's own data"));
    client.set_clock(None);
    Box::into_raw(Box::new(client))
}

/// # Safety
/// From `lsk_test_client_new`, not used afterwards.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_free(client: *mut Client) {
    if !client.is_null() {
        drop(unsafe { Box::from_raw(client) });
    }
}

/// # Safety
/// A live client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_connect(client: *mut Client, nonce: u32) {
    if let Some(client) = unsafe { client.as_mut() } {
        client.connect(nonce);
    }
}

/// # Safety
/// A live client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_disconnect(client: *mut Client) {
    if let Some(client) = unsafe { client.as_mut() } {
        client.disconnect();
    }
}

/// # Safety
/// A live client or null; `input`: 3 readable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_set_input(client: *mut Client, input: *const u8) {
    let bytes = unsafe { bytes(input, Input::SIZE as u32) };
    if let (Some(client), Some(input)) = (unsafe { client.as_mut() }, Input::decode(&mut Reader::new(bytes))) {
        client.set_input(input);
    }
}

/// # Safety
/// A live client or null; `profile`: `len` readable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_set_profile(client: *mut Client, profile: *const u8, len: u32) {
    if let Some(client) = unsafe { client.as_mut() } {
        client.set_profile(unsafe { bytes(profile, len) });
    }
}

/// # Safety
/// A live client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_set_wants_info(client: *mut Client, wants: u32) {
    if let Some(client) = unsafe { client.as_mut() } {
        client.set_wants_info(wants != 0);
    }
}

/// # Safety
/// A live client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_update(client: *mut Client, dt: f32) -> u32 {
    unsafe { client.as_mut() }.map_or(0, |client| client.update(dt))
}

/// # Safety
/// A live client or null; `data`: `len` readable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_receive(client: *mut Client, data: *const u8, len: u32) {
    if let Some(client) = unsafe { client.as_mut() } {
        client.receive(unsafe { bytes(data, len) });
    }
}

/// The next datagram the client sends: its length, 0 when there is none.
///
/// # Safety
/// A live client or null; `buffer`: `capacity` writable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_poll_send(client: *mut Client, buffer: *mut u8, capacity: u32) -> u32 {
    let Some(packet) = unsafe { client.as_mut() }.and_then(ClientCore::poll_send) else {
        return 0;
    };
    unsafe { copy_out(&packet, buffer, capacity) }
}

/// # Safety
/// A live client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_state(client: *const Client) -> u32 {
    unsafe { client.as_ref() }.map_or(0, |client| client.state() as u32)
}

/// # Safety
/// A live client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_slot(client: *const Client) -> u32 {
    unsafe { client.as_ref() }.map_or(0, |client| client.slot() as u32)
}

/// # Safety
/// A live client or null; `out` writable or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_stats(client: *const Client, out: *mut LskStats) {
    let Some(client) = (unsafe { client.as_ref() }) else {
        return;
    };
    let ClientStats {
        tick,
        confirmed_tick,
        packets,
        snapshots,
        corrections,
        replayed_ticks,
        lead,
        round_trip_ms,
        time_scale,
        awake_bodies,
        players,
        pending_inputs,
        loading_have,
        loading_total,
        last_replay_ticks,
        ..
    } = client.stats();
    unsafe {
        write(
            out,
            LskStats {
                tick,
                confirmed_tick,
                packets,
                snapshots,
                corrections,
                replayed_ticks,
                lead,
                round_trip_ms,
                time_scale,
                awake_bodies,
                players,
                pending_inputs,
                loading_have,
                loading_total,
                last_replay_ticks,
            },
        );
    }
}

/// The confirmed world's tick and hash: 1, or 0 when there is none yet.
///
/// # Safety
/// A live client or null; the outputs writable or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_confirmed(client: *const Client, tick: *mut u32, hash: *mut u32) -> u32 {
    let Some(world) = unsafe { client.as_ref() }.and_then(ClientCore::confirmed_world) else {
        return 0;
    };
    unsafe {
        write(tick, world.tick());
        write(hash, world.sync_hash());
    }
    1
}

/// The predicted world's tick and hash.
///
/// # Safety
/// A live client or null; the outputs writable or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_predicted(client: *const Client, tick: *mut u32, hash: *mut u32) {
    if let Some(client) = unsafe { client.as_ref() } {
        unsafe {
            write(tick, client.world().tick());
            write(hash, client.world().sync_hash());
        }
    }
}

/// Puts something the server never said into the confirmed world: `slot`'s input.
///
/// # Safety
/// A live client or null; `input`: 3 readable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_corrupt_confirmed(client: *mut Client, slot: u32, input: *const u8) {
    let bytes = unsafe { bytes(input, Input::SIZE as u32) };
    if let (Some(world), Some(input)) = (
        unsafe { client.as_mut() }.and_then(ClientCore::confirmed_world_mut),
        Input::decode(&mut Reader::new(bytes)),
    ) && (slot as usize) < MAX_PLAYERS
    {
        world.set_input(slot as usize, input);
    }
}

/// Where the client draws a body this frame, in Unity's coordinates.
///
/// # Safety
/// A live client or null; the outputs writable or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_view_pose(
    client: *const Client,
    id: u32,
    position: *mut [f32; 3],
    rotation: *mut [f32; 4],
) {
    if let Some(client) = unsafe { client.as_ref() }
        && (id as usize) < client.world().body_count()
    {
        let pose = client.view_pose(id as usize);
        unsafe { write_pose(position, rotation, unity_pose(pose.position, pose.rotation)) };
    }
}

/// # Safety
/// A live client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_view_fraction(client: *const Client) -> f32 {
    unsafe { client.as_ref() }.map_or(0.0, ClientCore::view_fraction)
}

/// A body's pose in the predicted world, in Unity's coordinates.
///
/// # Safety
/// A live client or null; the outputs writable or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_client_predicted_pose(
    client: *const Client,
    id: u32,
    position: *mut [f32; 3],
    rotation: *mut [f32; 4],
) {
    if let Some(client) = unsafe { client.as_ref() }
        && (id as usize) < client.world().body_count()
    {
        let (p, r) = client.world().pose(id as usize);
        unsafe { write_pose(position, rotation, unity_pose(p, r)) };
    }
}

// ---------------------------------------------------------------------------------------------
// The reference lobby client.
// ---------------------------------------------------------------------------------------------

#[unsafe(no_mangle)]
pub extern "C" fn lsk_test_lobby_new(seed: u64) -> *mut LobbyClient {
    Box::into_raw(Box::new(LobbyClient::new(seed)))
}

/// # Safety
/// From `lsk_test_lobby_new`, not used afterwards.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_free(lobby: *mut LobbyClient) {
    if !lobby.is_null() {
        drop(unsafe { Box::from_raw(lobby) });
    }
}

/// Runs `action` on a live lobby client; nothing for null.
unsafe fn with_lobby(lobby: *mut LobbyClient, action: impl FnOnce(&mut LobbyClient)) {
    if let Some(lobby) = unsafe { lobby.as_mut() } {
        action(lobby);
    }
}

/// # Safety
/// A live lobby client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_start_seq(lobby: *mut LobbyClient, seq: u16) {
    unsafe { with_lobby(lobby, |lobby| lobby.start_seq_for_tests(seq)) }
}

/// # Safety
/// A live lobby client or null; each byte pointer: its length in readable bytes.
#[unsafe(no_mangle)]
#[allow(clippy::too_many_arguments)]
pub unsafe extern "C" fn lsk_test_lobby_create(
    lobby: *mut LobbyClient,
    public: u32,
    max: u8,
    settings: *const u8,
    settings_len: u32,
    profile: *const u8,
    profile_len: u32,
    member: *const u8,
    member_len: u32,
) {
    let (settings, profile, member) = unsafe {
        (
            bytes(settings, settings_len),
            bytes(profile, profile_len),
            bytes(member, member_len),
        )
    };
    unsafe { with_lobby(lobby, |lobby| lobby.create(public != 0, max, settings, profile, member)) }
}

/// # Safety
/// A live lobby client or null; each byte pointer: its length in readable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_join(
    lobby: *mut LobbyClient,
    number: u32,
    profile: *const u8,
    profile_len: u32,
    member: *const u8,
    member_len: u32,
) {
    let (profile, member) = unsafe { (bytes(profile, profile_len), bytes(member, member_len)) };
    unsafe { with_lobby(lobby, |lobby| lobby.join(number, profile, member)) }
}

/// # Safety
/// A live lobby client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_leave(lobby: *mut LobbyClient) {
    unsafe { with_lobby(lobby, LobbyClient::leave) }
}

/// The farewell's length, 0 when there is none (not in a room).
///
/// # Safety
/// A live lobby client or null; `buffer`: `capacity` writable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_farewell(lobby: *mut LobbyClient, buffer: *mut u8, capacity: u32) -> u32 {
    let Some(packet) = unsafe { lobby.as_mut() }.and_then(LobbyClient::farewell) else {
        return 0;
    };
    unsafe { copy_out(&packet, buffer, capacity) }
}

/// # Safety
/// A live lobby client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_set_ready(lobby: *mut LobbyClient, ready: u32) {
    unsafe { with_lobby(lobby, |lobby| lobby.set_ready(ready != 0)) }
}

/// # Safety
/// A live lobby client or null; `profile`: `len` readable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_set_profile(lobby: *mut LobbyClient, profile: *const u8, len: u32) {
    let profile = unsafe { bytes(profile, len) };
    unsafe { with_lobby(lobby, |lobby| lobby.set_profile(profile)) }
}

/// # Safety
/// A live lobby client or null; `member`: `len` readable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_set_member_bytes(lobby: *mut LobbyClient, member: *const u8, len: u32) {
    let member = unsafe { bytes(member, len) };
    unsafe { with_lobby(lobby, |lobby| lobby.set_member_bytes(member)) }
}

/// # Safety
/// A live lobby client or null; `settings`: `len` readable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_set_settings(
    lobby: *mut LobbyClient,
    public: u32,
    max: u8,
    settings: *const u8,
    len: u32,
) {
    let settings = unsafe { bytes(settings, len) };
    unsafe { with_lobby(lobby, |lobby| lobby.set_settings(public != 0, max, settings)) }
}

/// # Safety
/// A live lobby client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_kick(lobby: *mut LobbyClient, member: u8) {
    unsafe { with_lobby(lobby, |lobby| lobby.kick(member)) }
}

/// # Safety
/// A live lobby client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_request_list(lobby: *mut LobbyClient, page: u16) {
    unsafe { with_lobby(lobby, |lobby| lobby.request_list(page)) }
}

/// # Safety
/// A live lobby client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_stop_list(lobby: *mut LobbyClient) {
    unsafe { with_lobby(lobby, LobbyClient::stop_list) }
}

/// # Safety
/// A live lobby client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_request_catalog(lobby: *mut LobbyClient) {
    unsafe { with_lobby(lobby, LobbyClient::request_catalog) }
}

/// 1 when the datagram was a lobby message, ours or not.
///
/// # Safety
/// A live lobby client or null; `data`: `len` readable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_receive(lobby: *mut LobbyClient, data: *const u8, len: u32) -> u32 {
    let data = unsafe { bytes(data, len) };
    unsafe { lobby.as_mut() }.is_some_and(|lobby| lobby.receive(data)) as u32
}

/// # Safety
/// A live lobby client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_update(lobby: *mut LobbyClient, dt: f32) {
    unsafe { with_lobby(lobby, |lobby| lobby.update(dt)) }
}

/// The next datagram the lobby client sends: its length, 0 when there is none.
///
/// # Safety
/// A live lobby client or null; `buffer`: `capacity` writable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_poll_send(lobby: *mut LobbyClient, buffer: *mut u8, capacity: u32) -> u32 {
    let Some(packet) = unsafe { lobby.as_mut() }.and_then(LobbyClient::poll_send) else {
        return 0;
    };
    unsafe { copy_out(packet, buffer, capacity) }
}

/// # Safety
/// A live lobby client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_state(lobby: *const LobbyClient) -> u32 {
    unsafe { lobby.as_ref() }.map_or(0, |lobby| lobby.state() as u32)
}

/// # Safety
/// A live lobby client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_nonce(lobby: *const LobbyClient) -> u32 {
    unsafe { lobby.as_ref() }.map_or(0, LobbyClient::nonce)
}

/// # Safety
/// A live lobby client or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_pending(lobby: *const LobbyClient) -> u32 {
    unsafe { lobby.as_ref() }.map_or(0, |lobby| lobby.pending() as u32)
}

/// # Safety
/// A live lobby client or null; the outputs writable or null.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_denied(lobby: *const LobbyClient, reason: *mut u8, retry: *mut u8) {
    if let Some(lobby) = unsafe { lobby.as_ref() } {
        let (why, seconds) = lobby.denied();
        unsafe {
            write(reason, why);
            write(retry, seconds);
        }
    }
}

/// The room the client is in: 1, or 0 when it is in none.
///
/// # Safety
/// A live lobby client or null; the outputs writable or null.
#[unsafe(no_mangle)]
#[allow(clippy::too_many_arguments)]
pub unsafe extern "C" fn lsk_test_lobby_room(
    lobby: *const LobbyClient,
    revision: *mut u16,
    phase: *mut u8,
    race_no: *mut u8,
    you: *mut u8,
    countdown_shown: *mut u32,
    member_count: *mut u32,
) -> u32 {
    let Some(room) = unsafe { lobby.as_ref() }.and_then(LobbyClient::room) else {
        return 0;
    };
    unsafe {
        write(revision, room.revision);
        write(phase, room.phase);
        write(race_no, room.race_no);
        write(you, room.you);
        write(countdown_shown, room.countdown_ticks);
        write(member_count, room.members.len() as u32);
    }
    1
}

/// The room as the client holds it, encoded as a room state with its nonce and `applied` 0: for a
/// comparison of everything in it. 0 when it is in no room.
///
/// # Safety
/// A live lobby client or null; `buffer`: `capacity` writable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_room_bytes(lobby: *const LobbyClient, buffer: *mut u8, capacity: u32) -> u32 {
    let Some(lobby) = (unsafe { lobby.as_ref() }) else {
        return 0;
    };
    let Some(room) = lobby.room() else {
        return 0;
    };
    let head = RoomStateHead {
        nonce: lobby.nonce(),
        number: room.number,
        revision: room.revision,
        applied: 0,
        phase: room.phase,
        countdown_ticks: room.countdown_ticks.min(u16::MAX as u32) as u16,
        race_no: room.race_no,
        you: room.you,
        owner: room.owner,
        max: room.max,
        public: room.public,
        settings: &room.settings,
        race: &room.race,
        status: &room.status,
    };
    let flag = |on: bool, bit: u8| if on { bit } else { 0 };
    let members = room.members.iter().map(|member| {
        let flags = flag(member.ready, protocol::MEMBER_READY)
            | flag(member.in_race, protocol::MEMBER_IN_RACE)
            | flag(member.owner, protocol::MEMBER_OWNER);
        (member.index, flags, &member.profile[..], &member.bytes[..])
    });
    let mut out = Vec::new();
    protocol::encode_room_state(&mut out, &head, members);
    unsafe { copy_out(&out, buffer, capacity) }
}

/// The newest page of the public list as the client holds it, encoded as a list with its nonce.
///
/// # Safety
/// A live lobby client or null; `buffer`: `capacity` writable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_list_bytes(lobby: *const LobbyClient, buffer: *mut u8, capacity: u32) -> u32 {
    let Some(lobby) = (unsafe { lobby.as_ref() }) else {
        return 0;
    };
    let (page, total, entries) = lobby.list();
    let mut out = Vec::new();
    protocol::encode_room_list(&mut out, lobby.nonce(), page, total, entries);
    unsafe { copy_out(&out, buffer, capacity) }
}

/// The catalogue the client holds: its length and its bytes; 0xFFFFFFFF when it has none.
///
/// # Safety
/// A live lobby client or null; `buffer`: `capacity` writable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn lsk_test_lobby_catalog(lobby: *const LobbyClient, buffer: *mut u8, capacity: u32) -> u32 {
    match unsafe { lobby.as_ref() }.and_then(LobbyClient::catalog) {
        Some(catalog) => unsafe { copy_out(catalog, buffer, capacity) },
        None => u32::MAX,
    }
}
