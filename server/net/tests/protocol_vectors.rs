//! Every message of the protocol, byte for byte, for the kit's C# client: built here with the
//! Rust encoders and written as hex to `packages/starter-kit/Tests/Editor/ProtocolVectors.txt`,
//! which `ProtocolVectorTests.cs` reads to check that the C# codec writes and reads exactly these
//! bytes. The file must match what this test would write, so a change of the protocol fails here
//! until the file is written again and the C# side is brought along:
//!
//! ```text
//! LSK_VECTORS=write cargo test -p lsk-net --test protocol_vectors
//! ```
//!
//! Every line is also decoded back here with the Rust decoders (and encoded again, which must give
//! the same bytes), and every `bad_` line must fail to decode. The handshake replies that a client
//! reads field by field carry the outcome a client must reach: `-> <state> <slot> <next>`, checked
//! here on a `ClientCore` and in C# on a `RaceClient`.
//!
//! Format: `#` comments; `version 7`; `input_size <n>` starts a block of the lines built with an
//! input of that many bytes; then `<name> <hex>`. A line's key is (input size, name). Values come
//! from the constants below and from `fill(count, start)`, bytes counting up from `start` and
//! wrapping, which the C# test makes the same way.

use lsk_net::client::{ClientCore, ClientState};
use lsk_net::protocol::{
    self, Announcement, Event, ListEntry, NO_WORLD, Reader, RoomHeader, RoomOp, RoomStateHead, ServerInfo, StateChunk,
    Update,
};
use lsk_net::simulation::PlayerInput;
use lsk_net::world::{Input, World};
use lsk_net::{MAX_DATAGRAM, MAX_PLAYERS};
use std::fmt::Write as _;
use std::path::PathBuf;

const NONCE: u32 = 0x1122_3344;
const TOKEN: u32 = 0xAABB_CCDD;
const FINGERPRINT: u32 = 0x0102_0304;
const SERVER_ID: u32 = 0xCAFE_F00D;

/// `count` bytes counting up from `start`, wrapping.
fn fill(count: usize, start: u8) -> Vec<u8> {
    (0..count).map(|i| start.wrapping_add(i as u8)).collect()
}

/// An input whose bytes are `fill(SIZE, start)`: every codec here is a plain byte copy.
fn input<I: PlayerInput>(start: u8) -> I {
    I::decode(&mut Reader::new(&fill(I::SIZE, start))).expect("SIZE bytes are an input")
}

/// A test input of four bytes, as Racetastic's is.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
struct Wide([u8; 4]);

impl PlayerInput for Wide {
    const SIZE: usize = 4;
    fn encode(&self, out: &mut Vec<u8>) {
        out.extend_from_slice(&self.0);
    }
    fn decode(reader: &mut Reader) -> Option<Self> {
        Some(Self(reader.take(4)?.try_into().ok()?))
    }
}

/// A test input of one byte.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
struct Narrow(u8);

impl PlayerInput for Narrow {
    const SIZE: usize = 1;
    fn encode(&self, out: &mut Vec<u8>) {
        out.push(self.0);
    }
    fn decode(reader: &mut Reader) -> Option<Self> {
        reader.u8().map(Self)
    }
}

/// How a line is decoded back.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Kind {
    Query,
    Server,
    Hello,
    Connect,
    Disconnect,
    Update,
    Events,
    State,
    Info,
    RoomRequest,
    RoomChallenge,
    RoomDenied,
    RoomLeft,
    RoomCatalog,
    RoomList,
    RoomState,
    /// A reply a client reads leniently; checked by the outcome on a client instead.
    Handshake,
}

struct Line {
    name: &'static str,
    kind: Kind,
    bytes: Vec<u8>,
    /// For handshake replies: the state, slot and next datagram a client must come to.
    outcome: Option<&'static str>,
}

fn line(name: &'static str, kind: Kind, bytes: Vec<u8>) -> Line {
    Line {
        name,
        kind,
        bytes,
        outcome: None,
    }
}

fn handshake(name: &'static str, bytes: Vec<u8>, outcome: &'static str) -> Line {
    Line {
        name,
        kind: Kind::Handshake,
        bytes,
        outcome: Some(outcome),
    }
}

fn out(write: impl FnOnce(&mut Vec<u8>)) -> Vec<u8> {
    let mut out = Vec::new();
    write(&mut out);
    out
}

fn update<I: PlayerInput>(update: Update<I>) -> Vec<u8> {
    out(|o| protocol::encode_update(o, &update))
}

fn events<I: PlayerInput>(from: u32, to: u32, lead: i8, input_ack: u32, events: &[(u32, Event<I>)]) -> Vec<u8> {
    out(|o| {
        protocol::encode_events(o, from, to, lead, input_ack, events.iter());
    })
}

fn chunk(epoch: u8, total: u16, index: u16, data: &[u8]) -> Vec<u8> {
    out(|o| {
        protocol::encode_state_chunk(
            o,
            &StateChunk {
                epoch,
                total,
                index,
                data,
            },
        )
    })
}

/// The lines that depend on the input's size: written once per size.
fn input_lines<I: PlayerInput>() -> Vec<Line> {
    let mut v = Vec::new();
    v.push(line(
        "update_every_flag_and_changes",
        Kind::Update,
        update(Update::<I> {
            now: 5000,
            ack: 4990,
            epoch: 3,
            hash: Some((4980, 0xDEAD_BEEF)),
            wants_state: true,
            wants_info: true,
            loading: Some((4, 17)),
            changes: vec![(4995, input(0x11)), (5000, input(0x21))],
        }),
    ));
    v.push(line(
        "update_32_changes",
        Kind::Update,
        update(Update::<I> {
            now: 1000,
            ack: 990,
            epoch: 1,
            changes: (0..32u8).map(|k| (969 + k as u32, input(k))).collect(),
            ..Update::default()
        }),
    ));
    let one_input = events::<I>(40, 43, -3, 45, &[(41, Event::Input(2, input(0x30)))]);
    v.push(line("events_input", Kind::Events, one_input.clone()));
    v.push(line(
        "events_mixed",
        Kind::Events,
        events::<I>(
            40,
            400,
            -3,
            405,
            &[
                (40, Event::Keyframe(vec![1, 2, 3])),
                (41, Event::Input(2, input(0x30))),
                (41, Event::Leave(9)),
                (41, Event::Join(11, b"Frida".to_vec())),
                (300, Event::Input(15, input(0))),
            ],
        ),
    ));
    // Sixteen players changing their input every tick: cut at a tick boundary.
    let every_tick: Vec<(u32, Event<I>)> = (100..400u32)
        .flat_map(|tick| (0..MAX_PLAYERS as u8).map(move |slot| (tick, Event::Input(slot, input(tick as u8)))))
        .collect();
    let cut = events::<I>(100, 400, 2, 380, &every_tick);
    assert!(cut.len() <= MAX_DATAGRAM);
    v.push(line("events_cut_at_tick", Kind::Events, cut));
    v.push(line(
        "bad_events_truncated_input",
        Kind::Events,
        one_input[..one_input.len() - 1].to_vec(),
    ));
    v
}

fn discovery_lines() -> Vec<Line> {
    let server = |players: u8, max_players: u8, description: Vec<u8>| {
        out(|o| {
            protocol::encode_announcement(
                o,
                &Announcement {
                    nonce: NONCE,
                    version: protocol::VERSION,
                    id: SERVER_ID,
                    players,
                    max_players,
                    description,
                },
            )
        })
    };
    let normal = server(3, 16, fill(12, 0x41));
    let mut too_long = server(0, 8, vec![]);
    too_long.pop();
    too_long.push(52);
    too_long.extend(fill(52, 0x20));
    vec![
        line("query", Kind::Query, out(|o| protocol::encode_query(o, NONCE))),
        line("server", Kind::Server, normal.clone()),
        line("server_empty_description", Kind::Server, server(0, 8, vec![])),
        line("server_full_description", Kind::Server, server(1, 2, fill(51, 0x20))),
        line("server_description_cut", Kind::Server, server(1, 2, fill(60, 0x20))),
        line("bad_server_description_too_long", Kind::Server, too_long),
        line("bad_server_short", Kind::Server, normal[..normal.len() - 1].to_vec()),
    ]
}

fn race_lines() -> Vec<Line> {
    let mut v = Vec::new();
    // Client to server.
    let hello = |profile: Vec<u8>| out(|o| protocol::encode_hello(o, NONCE, FINGERPRINT, &profile));
    v.push(line("hello_empty_profile", Kind::Hello, hello(vec![])));
    v.push(line("hello_full_profile", Kind::Hello, hello(fill(48, 0x40))));
    v.push(line("hello_profile_cut", Kind::Hello, hello(fill(60, 0x40))));
    v.push(line(
        "connect",
        Kind::Connect,
        out(|o| protocol::encode_connect(o, NONCE, TOKEN, &fill(5, 0x40))),
    ));
    v.push(line(
        "disconnect",
        Kind::Disconnect,
        out(|o| protocol::encode_disconnect(o, NONCE)),
    ));
    v.push(line(
        "update_no_world",
        Kind::Update,
        update(Update::<Input> {
            now: 9,
            ack: NO_WORLD,
            ..Update::default()
        }),
    ));
    v.push(line(
        "update_hash",
        Kind::Update,
        update(Update::<Input> {
            now: 5000,
            ack: 4990,
            epoch: 3,
            hash: Some((4980, 0xDEAD_BEEF)),
            ..Update::default()
        }),
    ));
    v.push(line(
        "update_wants_state",
        Kind::Update,
        update(Update::<Input> {
            now: 100,
            ack: NO_WORLD,
            epoch: 1,
            wants_state: true,
            ..Update::default()
        }),
    ));
    v.push(line(
        "update_wants_info",
        Kind::Update,
        update(Update::<Input> {
            now: 200,
            ack: 190,
            epoch: 2,
            wants_info: true,
            ..Update::default()
        }),
    ));
    v.push(line(
        "update_loading",
        Kind::Update,
        update(Update::<Input> {
            now: 50,
            ack: NO_WORLD,
            loading: Some((4, 17)),
            ..Update::default()
        }),
    ));
    v.push(line(
        "update_40_changes_keeps_newest_32",
        Kind::Update,
        update(Update::<Input> {
            now: 1000,
            ack: 990,
            epoch: 1,
            changes: (0..40u8).map(|k| (961 + k as u32, input(k))).collect(),
            ..Update::default()
        }),
    ));
    v.push(line(
        "update_change_far_back",
        Kind::Update,
        update(Update::<Input> {
            now: 100_000,
            ack: 99_990,
            epoch: 1,
            changes: vec![(100, input(0x55))],
            ..Update::default()
        }),
    ));
    let mut too_many = update(Update::<Input> {
        now: 1000,
        ack: 990,
        epoch: 1,
        changes: (0..32u8).map(|k| (969 + k as u32, input(k))).collect(),
        ..Update::default()
    });
    too_many[11] = 33;
    too_many.extend([0, 0]);
    too_many.extend(fill(Input::SIZE, 0x60));
    v.push(line("bad_update_33_changes", Kind::Update, too_many));
    let short = update(Update::<Input> {
        now: 9,
        ack: NO_WORLD,
        ..Update::default()
    });
    v.push(line("bad_update_short_flags", Kind::Update, short[..10].to_vec()));

    // Server to client: the handshake, and what a client reading it field by field makes of it.
    let challenge = out(|o| protocol::encode_challenge(o, NONCE, TOKEN));
    let welcome = out(|o| protocol::encode_welcome(o, NONCE, 5));
    let denied = |reason: u8| out(|o| protocol::encode_denied(o, NONCE, reason));
    let nonce = NONCE.to_le_bytes();
    let with = |head: &[u8], tail: &[u8]| [head, tail].concat();
    v.push(handshake("challenge", challenge.clone(), "Connecting 0 connect"));
    v.push(handshake("welcome", welcome.clone(), "Connected 5 update"));
    v.push(handshake(
        "denied_version",
        denied(protocol::DENIED_VERSION),
        "VersionMismatch 0 none",
    ));
    v.push(handshake(
        "denied_full",
        denied(protocol::DENIED_FULL),
        "ServerFull 0 none",
    ));
    v.push(handshake(
        "denied_not_invited",
        denied(protocol::DENIED_NOT_INVITED),
        "NotInvited 0 none",
    ));
    v.push(handshake(
        "denied_no_reason",
        with(&[protocol::DENIED], &nonce),
        "VersionMismatch 0 none",
    ));
    v.push(handshake(
        "denied_trailing_bytes",
        with(&denied(protocol::DENIED_FULL), &[1, 2, 3]),
        "ServerFull 0 none",
    ));
    v.push(handshake(
        "welcome_trailing_bytes",
        with(&welcome, &[9, 9]),
        "Connected 5 update",
    ));
    v.push(handshake(
        "welcome_no_rate",
        with(&with(&[protocol::WELCOME], &nonce), &[5]),
        "Connecting 0 none",
    ));
    v.push(handshake(
        "welcome_rate_30",
        with(&with(&[protocol::WELCOME], &nonce), &[5, 30]),
        "VersionMismatch 0 none",
    ));
    v.push(handshake(
        "welcome_slot_16",
        with(&with(&[protocol::WELCOME], &nonce), &[16, 60]),
        "VersionMismatch 0 none",
    ));
    v.push(handshake(
        "challenge_short",
        challenge[..7].to_vec(),
        "Connecting 0 none",
    ));
    v.push(handshake(
        "challenge_trailing_bytes",
        with(&challenge, &[1]),
        "Connecting 0 connect",
    ));
    v.push(handshake(
        "challenge_other_nonce",
        out(|o| protocol::encode_challenge(o, NONCE.wrapping_add(1), TOKEN)),
        "Connecting 0 none",
    ));

    // Events.
    let quiet = |lead: i8| events::<Input>(1000, 1015, lead, 1017, &[]);
    v.push(line("events_quiet", Kind::Events, quiet(2)));
    v.push(line(
        "events_leave",
        Kind::Events,
        events::<Input>(40, 43, -3, 45, &[(41, Event::Leave(9))]),
    ));
    v.push(line(
        "events_join",
        Kind::Events,
        events::<Input>(40, 43, -3, 45, &[(40, Event::Join(11, b"Frida".to_vec()))]),
    ));
    v.push(line(
        "events_join_full_profile",
        Kind::Events,
        events::<Input>(40, 43, 0, 43, &[(42, Event::Join(15, fill(48, 0x40)))]),
    ));
    v.push(line(
        "events_keyframe",
        Kind::Events,
        events::<Input>(40, 43, 1, 44, &[(40, Event::Keyframe(fill(20, 0x70)))]),
    ));
    v.push(line("events_lead_unknown", Kind::Events, quiet(-128)));
    v.push(line(
        "events_input_ack_clamped_high",
        Kind::Events,
        events::<Input>(100, 110, 5, 110 + 40_000, &[]),
    ));
    v.push(line(
        "events_input_ack_clamped_low",
        Kind::Events,
        events::<Input>(49_990, 50_000, -5, 0, &[]),
    ));
    let oversized = events::<Input>(
        10,
        20,
        2,
        20,
        &[(10, Event::Keyframe(fill(1500, 0))), (11, Event::Input(1, input(0x30)))],
    );
    assert!(oversized.len() > MAX_DATAGRAM);
    v.push(line("events_first_tick_oversized", Kind::Events, oversized));
    let mut unknown = events::<Input>(40, 43, -3, 45, &[(41, Event::Leave(9))]);
    *unknown.last_mut().unwrap() = 0x30;
    v.push(line("bad_events_unknown_code", Kind::Events, unknown));
    let mut underflow = events::<Input>(0, 5, 0, 5, &[]);
    underflow[5..7].copy_from_slice(&10u16.to_le_bytes());
    v.push(line("bad_events_from_underflow", Kind::Events, underflow));
    let mut long_profile = events::<Input>(40, 43, -3, 45, &[(40, Event::Join(11, fill(48, 0x40)))]);
    // The profile's length byte follows the event's tick (2 bytes) and code (1 byte).
    long_profile[11 + 3] = 49;
    long_profile.push(0x70);
    v.push(line("bad_events_profile_too_long", Kind::Events, long_profile));
    let keyframe = events::<Input>(40, 43, 1, 44, &[(40, Event::Keyframe(fill(20, 0x70)))]);
    v.push(line(
        "bad_events_keyframe_truncated",
        Kind::Events,
        keyframe[..keyframe.len() - 1].to_vec(),
    ));

    // State transfer and server info.
    v.push(line("state_chunk", Kind::State, chunk(2, 3, 1, &fill(10, 0x50))));
    v.push(line(
        "state_chunk_last_short",
        Kind::State,
        chunk(2, 3, 2, &fill(7, 0x60)),
    ));
    v.push(line("state_chunk_full", Kind::State, chunk(9, 21, 20, &fill(1000, 0))));
    v.push(line(
        "bad_state_index_past_total",
        Kind::State,
        chunk(9, 21, 21, &fill(10, 0)),
    ));
    v.push(line("bad_state_total_zero", Kind::State, chunk(9, 0, 0, &fill(10, 0))));
    v.push(line(
        "bad_state_too_many_chunks",
        Kind::State,
        chunk(9, 4097, 0, &fill(10, 0)),
    ));
    v.push(line(
        "bad_state_data_too_long",
        Kind::State,
        chunk(9, 21, 0, &fill(1001, 0)),
    ));
    v.push(line(
        "info",
        Kind::Info,
        out(|o| {
            protocol::encode_info(
                o,
                &ServerInfo {
                    players: 3,
                    max_players: 16,
                    awake_bodies: 40,
                    tick_cost: 250,
                    uptime: 3600,
                    transfers: 5,
                    keyframes: 1,
                    desyncs: 2,
                    log_length: 17,
                },
            )
        }),
    ));
    let info = v.last().expect("info").bytes.clone();
    v.push(line("bad_info_short", Kind::Info, info[..info.len() - 1].to_vec()));
    v
}

fn room_request(seq: u16, op: RoomOp) -> Vec<u8> {
    let header = RoomHeader {
        version: protocol::VERSION,
        nonce: NONCE,
        token: TOKEN,
        seq,
        op: op.code(),
    };
    out(|o| protocol::encode_room_request(o, &header, &op))
}

type Member = (u8, u8, Vec<u8>, Vec<u8>);

fn room_state(head: &RoomStateHead, members: &[Member]) -> Vec<u8> {
    out(|o| {
        let members = members
            .iter()
            .map(|(index, flags, profile, bytes)| (*index, *flags, &profile[..], &bytes[..]));
        protocol::encode_room_state(o, head, members)
    })
}

fn head<'a>(settings: &'a [u8], race: &'a [u8], status: &'a [u8]) -> RoomStateHead<'a> {
    RoomStateHead {
        nonce: NONCE,
        number: 0,
        revision: 0,
        applied: 0,
        phase: protocol::PHASE_LOBBY,
        countdown_ticks: 0,
        race_no: 0,
        you: 0,
        owner: 0,
        max: 0,
        public: false,
        settings,
        race,
        status,
    }
}

fn lobby_lines() -> Vec<Line> {
    use Kind::*;
    use protocol::{MEMBER_IN_RACE as IN_RACE, MEMBER_OWNER as OWNER, MEMBER_READY as READY};
    let mut v = Vec::new();

    // Client to server.
    let create = |seq, public, max, settings, profile, bytes| {
        room_request(
            seq,
            RoomOp::Create {
                public,
                max,
                settings,
                profile,
                bytes,
            },
        )
    };
    v.push(line(
        "request_create",
        RoomRequest,
        create(1, true, 8, fill(2, 0x10), fill(5, 0x40), fill(9, 0x80)),
    ));
    v.push(line(
        "request_create_private_empty",
        RoomRequest,
        create(2, false, 2, vec![], vec![], vec![]),
    ));
    v.push(line(
        "request_create_full",
        RoomRequest,
        create(3, true, 16, fill(16, 0x10), fill(48, 0x40), fill(12, 0x80)),
    ));
    v.push(line(
        "request_join",
        RoomRequest,
        room_request(
            4,
            RoomOp::Join {
                number: 482_913,
                profile: fill(5, 0x40),
                bytes: fill(9, 0x80),
            },
        ),
    ));
    v.push(line("request_leave", RoomRequest, room_request(5, RoomOp::Leave)));
    v.push(line(
        "request_ready_on",
        RoomRequest,
        room_request(6, RoomOp::Ready(true)),
    ));
    v.push(line(
        "request_ready_off",
        RoomRequest,
        room_request(7, RoomOp::Ready(false)),
    ));
    v.push(line(
        "request_profile",
        RoomRequest,
        room_request(8, RoomOp::Profile(fill(48, 0x40))),
    ));
    // Longer than a profile may be: cut to its first 48 bytes.
    v.push(line(
        "request_profile_cut",
        RoomRequest,
        room_request(9, RoomOp::Profile(fill(60, 0x40))),
    ));
    v.push(line(
        "request_member_bytes",
        RoomRequest,
        room_request(10, RoomOp::MemberBytes(fill(12, 0x80))),
    ));
    v.push(line(
        "request_settings",
        RoomRequest,
        room_request(
            11,
            RoomOp::Settings {
                public: false,
                max: 16,
                settings: fill(16, 0x10),
            },
        ),
    ));
    v.push(line(
        "request_keepalive",
        RoomRequest,
        room_request(0xFFFF, RoomOp::Keepalive { acked: 0xBEEF }),
    ));
    v.push(line(
        "request_list",
        RoomRequest,
        room_request(0, RoomOp::List { page: 3 }),
    ));
    v.push(line("request_catalog", RoomRequest, room_request(0, RoomOp::Catalog)));
    v.push(line("request_kick", RoomRequest, room_request(0x8000, RoomOp::Kick(5))));
    let leave = room_request(5, RoomOp::Leave);
    v.push(line(
        "bad_room_header_short",
        RoomRequest,
        leave[..protocol::ROOM_REQUEST_HEADER - 1].to_vec(),
    ));
    let mut wrong_magic = leave.clone();
    wrong_magic[1] ^= 0xFF;
    v.push(line("bad_room_wrong_magic", RoomRequest, wrong_magic));
    let mut ready_2 = room_request(6, RoomOp::Ready(true));
    *ready_2.last_mut().unwrap() = 2;
    v.push(line("bad_room_ready_flag_2", RoomRequest, ready_2));
    let mut profile_49 = room_request(8, RoomOp::Profile(fill(48, 0x40)));
    profile_49[protocol::ROOM_REQUEST_HEADER] = 49;
    profile_49.push(0x70);
    v.push(line("bad_room_profile_49", RoomRequest, profile_49));

    // Server to client.
    v.push(line(
        "room_challenge",
        RoomChallenge,
        out(|o| protocol::encode_room_challenge(o, NONCE, TOKEN)),
    ));
    v.push(line(
        "room_denied",
        RoomDenied,
        out(|o| protocol::encode_room_denied(o, NONCE, 4, protocol::ROOM_RATE_LIMITED, 42)),
    ));
    v.push(line(
        "room_denied_version",
        RoomDenied,
        out(|o| protocol::encode_room_denied(o, NONCE, 0, protocol::ROOM_VERSION, 0)),
    ));
    v.push(line(
        "room_left",
        RoomLeft,
        out(|o| protocol::encode_room_left(o, NONCE, 5)),
    ));
    v.push(line(
        "catalog",
        RoomCatalog,
        out(|o| protocol::encode_room_catalog(o, NONCE, &fill(300, 0))),
    ));
    v.push(line(
        "catalog_empty",
        RoomCatalog,
        out(|o| protocol::encode_room_catalog(o, NONCE, &[])),
    ));
    v.push(line(
        "catalog_full",
        RoomCatalog,
        out(|o| protocol::encode_room_catalog(o, NONCE, &fill(1024, 7))),
    ));
    let mut catalog_1025 = out(|o| protocol::encode_room_catalog(o, NONCE, &fill(1024, 7)));
    catalog_1025[5..7].copy_from_slice(&1025u16.to_le_bytes());
    catalog_1025.push(0);
    v.push(line("bad_room_catalog_1025", RoomCatalog, catalog_1025));

    let entries = [
        ListEntry {
            number: 482_913,
            members: 3,
            max: 8,
            phase: protocol::PHASE_LOBBY,
            settings: fill(1, 0),
            status: vec![],
            listing: b"Anna".to_vec(),
        },
        ListEntry {
            number: 999_999,
            members: 16,
            max: 16,
            phase: protocol::PHASE_RACING,
            settings: fill(16, 0x10),
            status: fill(8, 0x20),
            listing: fill(32, 0x30),
        },
    ];
    v.push(line(
        "list",
        RoomList,
        out(|o| protocol::encode_room_list(o, NONCE, 1, 17, &entries)),
    ));
    v.push(line(
        "list_empty",
        RoomList,
        out(|o| protocol::encode_room_list(o, NONCE, 0, 0, &[])),
    ));
    let full: Vec<ListEntry> = (0..protocol::ROOMS_PER_PAGE as u8)
        .map(|i| ListEntry {
            number: 100_000 + u32::from(i),
            members: i,
            max: 16,
            phase: i % 3,
            settings: fill(16, i),
            status: fill(8, i),
            listing: fill(32, i),
        })
        .collect();
    let list_full = out(|o| protocol::encode_room_list(o, NONCE, 0xFFFF, 0xFFFF, &full));
    v.push(line("list_full", RoomList, list_full.clone()));
    // A sixteenth entry: the count says 16, which no page holds.
    let mut list_16 = list_full;
    list_16[9] = 16;
    let one = protocol::ListEntry {
        number: 100_015,
        members: 0,
        max: 2,
        phase: 0,
        settings: vec![],
        status: vec![],
        listing: vec![],
    };
    list_16.extend(&out(|o| protocol::encode_room_list(o, NONCE, 0, 0, &[one]))[10..]);
    v.push(line("bad_room_list_16_entries", RoomList, list_16));

    let settings = fill(1, 0);
    v.push(line(
        "state_lobby",
        RoomState,
        room_state(
            &RoomStateHead {
                number: 482_913,
                revision: 7,
                applied: 4,
                max: 8,
                public: true,
                ..head(&settings, &[], &[])
            },
            &[(0, READY | OWNER, fill(5, 0x40), fill(9, 0x80))],
        ),
    ));
    v.push(line(
        "state_countdown",
        RoomState,
        room_state(
            &RoomStateHead {
                number: 654_321,
                revision: 0xFFFF,
                applied: 0x8001,
                phase: protocol::PHASE_COUNTDOWN,
                countdown_ticks: 300,
                race_no: 255,
                you: 5,
                owner: 7,
                max: 3,
                ..head(&[], &[], &[])
            },
            &[
                (0, READY, vec![], vec![]),
                (5, READY, fill(3, 1), fill(1, 2)),
                (7, READY | OWNER, fill(48, 0x40), fill(12, 0x80)),
            ],
        ),
    ));
    let (race, status) = (fill(8, 0x20), fill(3, 0x30));
    v.push(line(
        "state_racing",
        RoomState,
        room_state(
            &RoomStateHead {
                number: 100_000,
                revision: 2,
                applied: 3,
                phase: protocol::PHASE_RACING,
                race_no: 1,
                you: 1,
                max: 4,
                public: true,
                ..head(&settings, &race, &status)
            },
            &[
                (0, IN_RACE | OWNER, fill(5, 0x40), fill(9, 0x80)),
                (1, IN_RACE, fill(4, 0x50), fill(9, 0x90)),
                (2, 0, fill(3, 0x60), fill(9, 0xA0)),
            ],
        ),
    ));
    let (settings, race, status) = (fill(16, 0x10), fill(8, 0x20), fill(8, 0x30));
    let members: Vec<Member> = (0..16u8).map(|i| (i, i % 8, fill(48, i), fill(12, i))).collect();
    let full_head = RoomStateHead {
        number: 999_999,
        revision: 0x1234,
        applied: 0x5678,
        phase: protocol::PHASE_COUNTDOWN,
        countdown_ticks: 0xFFFF,
        race_no: 0x9A,
        you: 15,
        owner: 3,
        max: 16,
        public: true,
        ..head(&settings, &race, &status)
    };
    let state_full = room_state(&full_head, &members);
    v.push(line("state_full", RoomState, state_full.clone()));
    // A seventeenth member: the count says 17, which no room holds.
    let count_at = state_full.len() - members.iter().map(|(_, _, p, b)| 4 + p.len() + b.len()).sum::<usize>() - 1;
    let mut state_17 = state_full;
    state_17[count_at] = 17;
    state_17.extend([16, 0, 0, 0]);
    v.push(line("bad_room_state_17_members", RoomState, state_17));
    // One field a byte past its limit (the encoder would cut it), the rest as in a sound state.
    let state_with = |settings: &[u8], race: &[u8], status: &[u8], profile: &[u8], bytes: &[u8]| {
        raw_state(settings, race, status, &[(0, READY, profile.to_vec(), bytes.to_vec())])
    };
    let (one, small) = (fill(1, 0), fill(2, 0x50));
    v.push(line(
        "bad_room_state_settings_17",
        RoomState,
        state_with(&fill(17, 0x10), &one, &one, &small, &small),
    ));
    v.push(line(
        "bad_room_state_race_9",
        RoomState,
        state_with(&one, &fill(9, 0x20), &one, &small, &small),
    ));
    v.push(line(
        "bad_room_state_status_9",
        RoomState,
        state_with(&one, &one, &fill(9, 0x30), &small, &small),
    ));
    v.push(line(
        "bad_room_state_member_profile_49",
        RoomState,
        state_with(&one, &one, &one, &fill(49, 0x40), &small),
    ));
    v.push(line(
        "bad_room_state_member_bytes_13",
        RoomState,
        state_with(&one, &one, &one, &small, &fill(13, 0x80)),
    ));
    v.push(line(
        "bad_room_list_settings_17",
        RoomList,
        raw_list(&fill(17, 0x10), &one, &one),
    ));
    v.push(line(
        "bad_room_list_status_9",
        RoomList,
        raw_list(&one, &fill(9, 0x20), &one),
    ));
    v.push(line(
        "bad_room_list_listing_33",
        RoomList,
        raw_list(&one, &one, &fill(33, 0x30)),
    ));

    // Shorter by a byte than the fixed size.
    let challenge = out(|o| protocol::encode_room_challenge(o, NONCE, TOKEN));
    v.push(line(
        "bad_room_challenge_short",
        RoomChallenge,
        challenge[..challenge.len() - 1].to_vec(),
    ));
    let denied = out(|o| protocol::encode_room_denied(o, NONCE, 4, protocol::ROOM_RATE_LIMITED, 42));
    v.push(line(
        "bad_room_denied_short",
        RoomDenied,
        denied[..denied.len() - 1].to_vec(),
    ));
    let left = out(|o| protocol::encode_room_left(o, NONCE, 5));
    v.push(line("bad_room_left_short", RoomLeft, left[..left.len() - 1].to_vec()));
    v
}

/// A room state written field by field, without the encoder's cutting, so that a field can be
/// longer than the protocol allows. Checked against the encoder for sound fields.
fn raw_state(settings: &[u8], race: &[u8], status: &[u8], members: &[Member]) -> Vec<u8> {
    let mut o = room_state(&head(&[], &[], &[]), &[]);
    // The fixed part: type, nonce, number, revision, applied, phase, countdown, race number, you,
    // owner, max, public.
    o.truncate(21);
    for field in [settings, race, status] {
        o.push(field.len() as u8);
        o.extend_from_slice(field);
    }
    o.push(members.len() as u8);
    for (index, flags, profile, bytes) in members {
        o.extend_from_slice(&[*index, *flags, profile.len() as u8]);
        o.extend_from_slice(profile);
        o.push(bytes.len() as u8);
        o.extend_from_slice(bytes);
    }
    o
}

/// A page of one room written field by field, as [`raw_state`].
fn raw_list(settings: &[u8], status: &[u8], listing: &[u8]) -> Vec<u8> {
    let mut o = out(|o| protocol::encode_room_list(o, NONCE, 0, 1, &[]));
    o[9] = 1;
    o.extend_from_slice(&123_456u32.to_le_bytes());
    o.extend_from_slice(&[2, 4, protocol::PHASE_LOBBY]);
    for field in [settings, status, listing] {
        o.push(field.len() as u8);
        o.extend_from_slice(field);
    }
    o
}

#[test]
fn the_raw_writers_write_what_the_encoders_do() {
    let members: Vec<Member> = vec![(0, 1, fill(48, 0x40), fill(12, 0x80)), (3, 6, vec![], fill(1, 9))];
    let (settings, race, status) = (fill(16, 0x10), fill(8, 0x20), fill(8, 0x30));
    assert_eq!(
        raw_state(&settings, &race, &status, &members),
        room_state(&head(&settings, &race, &status), &members)
    );
    let entry = ListEntry {
        number: 123_456,
        members: 2,
        max: 4,
        phase: protocol::PHASE_LOBBY,
        settings: fill(16, 0x10),
        status: fill(8, 0x20),
        listing: fill(32, 0x30),
    };
    assert_eq!(
        raw_list(&entry.settings, &entry.status, &entry.listing),
        out(|o| protocol::encode_room_list(o, NONCE, 0, 1, std::slice::from_ref(&entry)))
    );
}

// ---------------------------------------------------------------------------------------------
// Decoding back.
// ---------------------------------------------------------------------------------------------

fn decode_server(bytes: &[u8]) -> Option<Vec<u8>> {
    let server = protocol::decode_announcement(bytes)?;
    Some(out(|o| protocol::encode_announcement(o, &server)))
}

fn decode_hello(bytes: &[u8]) -> Option<Vec<u8>> {
    let mut r = Reader::new(bytes);
    (r.u8()? == protocol::HELLO).then_some(())?;
    let (magic, version, nonce, fingerprint) = (r.u32()?, r.u8()?, r.u32()?, r.u32()?);
    (magic == protocol::MAGIC && version == protocol::VERSION).then_some(())?;
    let profile = protocol::decode_profile(&mut r)?;
    Some(out(|o| protocol::encode_hello(o, nonce, fingerprint, &profile)))
}

fn decode_update<I: PlayerInput>(bytes: &[u8]) -> Option<Vec<u8>> {
    let mut r = Reader::new(bytes);
    (r.u8()? == protocol::UPDATE).then_some(())?;
    let update = protocol::decode_update::<I>(&mut r)?;
    Some(out(|o| protocol::encode_update(o, &update)))
}

fn decode_events<I: PlayerInput>(bytes: &[u8]) -> Option<Vec<u8>> {
    let mut r = Reader::new(bytes);
    (r.u8()? == protocol::EVENTS).then_some(())?;
    let m = protocol::decode_events::<I>(&mut r)?;
    Some(events(m.from, m.to, m.lead, m.input_ack, &m.events))
}

/// Decodes and encodes again; None when the bytes are not that message.
fn decode<I: PlayerInput>(kind: Kind, bytes: &[u8]) -> Option<Vec<u8>> {
    let mut r = Reader::new(bytes);
    match kind {
        Kind::Query => {
            (r.u8()? == protocol::QUERY && r.u32()? == protocol::MAGIC).then_some(())?;
            let nonce = r.u32()?;
            (bytes.len() == protocol::QUERY_SIZE).then_some(())?;
            Some(out(|o| protocol::encode_query(o, nonce)))
        }
        Kind::Server => decode_server(bytes),
        Kind::Hello => decode_hello(bytes),
        Kind::Connect => {
            (r.u8()? == protocol::CONNECT).then_some(())?;
            let (nonce, token) = (r.u32()?, r.u32()?);
            let profile = protocol::decode_profile(&mut r)?;
            Some(out(|o| protocol::encode_connect(o, nonce, token, &profile)))
        }
        Kind::Disconnect => {
            (r.u8()? == protocol::DISCONNECT).then_some(())?;
            let nonce = r.u32()?;
            Some(out(|o| protocol::encode_disconnect(o, nonce)))
        }
        Kind::Update => decode_update::<I>(bytes),
        Kind::Handshake => None,
        Kind::Events => decode_events::<I>(bytes),
        Kind::State => {
            (r.u8()? == protocol::STATE).then_some(())?;
            let chunk = protocol::decode_state_chunk(&mut r)?;
            Some(out(|o| protocol::encode_state_chunk(o, &chunk)))
        }
        Kind::Info => {
            (r.u8()? == protocol::INFO).then_some(())?;
            let info = protocol::decode_info(&mut r)?;
            Some(out(|o| protocol::encode_info(o, &info)))
        }
        Kind::RoomRequest => {
            let header = protocol::decode_room_header(bytes)?;
            let op = protocol::decode_room_op(header.op, &bytes[protocol::ROOM_REQUEST_HEADER..])?;
            Some(out(|o| protocol::encode_room_request(o, &header, &op)))
        }
        Kind::RoomChallenge => {
            let (nonce, token) = protocol::decode_room_challenge(bytes)?;
            Some(out(|o| protocol::encode_room_challenge(o, nonce, token)))
        }
        Kind::RoomDenied => {
            let (nonce, seq, reason, retry) = protocol::decode_room_denied(bytes)?;
            Some(out(|o| protocol::encode_room_denied(o, nonce, seq, reason, retry)))
        }
        Kind::RoomLeft => {
            let (nonce, seq) = protocol::decode_room_left(bytes)?;
            Some(out(|o| protocol::encode_room_left(o, nonce, seq)))
        }
        Kind::RoomCatalog => {
            let (nonce, catalog) = protocol::decode_room_catalog(bytes)?;
            Some(out(|o| protocol::encode_room_catalog(o, nonce, &catalog)))
        }
        Kind::RoomList => {
            let (nonce, page, total, entries) = protocol::decode_room_list(bytes)?;
            Some(out(|o| protocol::encode_room_list(o, nonce, page, total, &entries)))
        }
        Kind::RoomState => {
            let (nonce, applied, view) = protocol::decode_room_state(bytes)?;
            let head = RoomStateHead {
                nonce,
                number: view.number,
                revision: view.revision,
                applied,
                phase: view.phase,
                countdown_ticks: view.countdown_ticks as u16,
                race_no: view.race_no,
                you: view.you,
                owner: view.owner,
                max: view.max,
                public: view.public,
                settings: &view.settings,
                race: &view.race,
                status: &view.status,
            };
            let members: Vec<Member> = view
                .members
                .iter()
                .map(|m| {
                    let flag = |on: bool, bit: u8| if on { bit } else { 0 };
                    let flags = flag(m.ready, protocol::MEMBER_READY)
                        | flag(m.in_race, protocol::MEMBER_IN_RACE)
                        | flag(m.owner, protocol::MEMBER_OWNER);
                    (m.index, flags, m.profile.clone(), m.bytes.clone())
                })
                .collect();
            Some(room_state(&head, &members))
        }
    }
}

/// What a client in Connecting with nonce [`NONCE`] makes of a handshake reply: its state, slot,
/// and the type of the datagram its next update (of no time) sends.
fn outcome(bytes: &[u8]) -> String {
    let mut client = ClientCore::new(World::new());
    client.connect(NONCE);
    client.update(0.0);
    while client.poll_send().is_some() {}
    client.receive(bytes);
    client.update(0.0);
    let state = match client.state() {
        ClientState::Idle => "Idle",
        ClientState::Connecting => "Connecting",
        ClientState::Connected => "Connected",
        ClientState::Disconnected => "Disconnected",
        ClientState::DeniedFull => "ServerFull",
        ClientState::DeniedVersion => "VersionMismatch",
        ClientState::DeniedNotInvited => "NotInvited",
    };
    let slot = if client.state() == ClientState::Connected {
        client.slot()
    } else {
        0
    };
    let next = match client.poll_send().as_deref().and_then(|packet| packet.first().copied()) {
        None => "none",
        Some(protocol::HELLO) => "hello",
        Some(protocol::CONNECT) => "connect",
        Some(protocol::UPDATE) => "update",
        Some(protocol::DISCONNECT) => "disconnect",
        Some(other) => panic!("a client sent type {other:#x}"),
    };
    format!("{state} {slot} {next}")
}

fn check<I: PlayerInput>(lines: &[Line]) {
    for line in lines {
        if line.kind == Kind::Handshake {
            assert_eq!(outcome(&line.bytes), line.outcome.unwrap(), "{}", line.name);
            continue;
        }
        let decoded = decode::<I>(line.kind, &line.bytes);
        if line.name.starts_with("bad_") {
            assert!(decoded.is_none(), "{} decodes", line.name);
            continue;
        }
        let decoded = decoded.unwrap_or_else(|| panic!("{} does not decode", line.name));
        if line.name.ends_with("_cut") {
            // A cut field decodes to its cut value, which encodes to the same bytes.
            assert_eq!(decoded, line.bytes, "{}", line.name);
        } else {
            assert_eq!(decoded, line.bytes, "{} encodes differently once decoded", line.name);
        }
    }
}

fn hex(bytes: &[u8]) -> String {
    bytes.iter().fold(String::new(), |mut text, byte| {
        let _ = write!(text, "{byte:02x}");
        text
    })
}

fn write_block(text: &mut String, size: usize, lines: &[Line]) {
    let _ = writeln!(text, "input_size {size}");
    for line in lines {
        match line.outcome {
            Some(outcome) => {
                let _ = writeln!(text, "{} {} -> {outcome}", line.name, hex(&line.bytes));
            }
            None => {
                let _ = writeln!(text, "{} {}", line.name, hex(&line.bytes));
            }
        }
    }
}

#[test]
fn the_largest_messages_are_as_large_as_the_protocol_says() {
    let lobby = lobby_lines();
    let race = race_lines();
    let size = |lines: &[Line], name: &str| lines.iter().find(|line| line.name == name).unwrap().bytes.len();
    assert_eq!(size(&lobby, "state_full"), protocol::ROOM_STATE_MAX);
    assert_eq!(size(&lobby, "list_full"), protocol::ROOM_LIST_MAX);
    assert_eq!(size(&lobby, "catalog_full"), protocol::ROOM_CATALOG_MAX);
    assert_eq!(size(&lobby, "request_list"), protocol::LIST_REQUEST_SIZE);
    assert_eq!(size(&lobby, "request_catalog"), protocol::CATALOG_REQUEST_SIZE);
    assert_eq!(size(&lobby, "request_leave"), protocol::ROOM_REQUEST_HEADER);
    assert_eq!(size(&race, "hello_empty_profile"), 15);
    assert_eq!(size(&race, "update_no_world"), 12);
    assert_eq!(size(&race, "events_quiet"), 11);
    assert_eq!(size(&race, "info"), 18);
    assert_eq!(size(&race, "state_chunk_full"), 1006);
    assert_eq!(size(&discovery_lines(), "query"), protocol::QUERY_SIZE);
    assert_eq!(
        size(&discovery_lines(), "server_full_description"),
        protocol::QUERY_SIZE,
        "an answer as large as the query"
    );
}

#[test]
fn the_csharp_tests_have_every_message_of_the_protocol() {
    let mut first: Vec<Line> = discovery_lines();
    first.extend(race_lines());
    first.extend(input_lines::<Input>());
    first.extend(lobby_lines());
    let wide = input_lines::<Wide>();
    let narrow = input_lines::<Narrow>();
    check::<Input>(&first);
    check::<Wide>(&wide);
    check::<Narrow>(&narrow);

    let mut text = String::from(
        "# Every message of the protocol (server/PROTOCOL.md), one per line: a name, then the bytes in hex.\n\
         # Written by server/net/tests/protocol_vectors.rs; read by ProtocolVectorTests.cs. Do not edit:\n\
         # LSK_VECTORS=write cargo test -p lsk-net --test protocol_vectors writes it again.\n\
         # A line's key is (input_size, name). bad_ lines must not decode. A handshake reply ends with\n\
         # -> <state> <slot> <next datagram>: what a client in Connecting with nonce 0x11223344 comes to.\n",
    );
    let _ = writeln!(text, "version {}", protocol::VERSION);
    write_block(&mut text, Input::SIZE, &first);
    write_block(&mut text, Wide::SIZE, &wide);
    write_block(&mut text, Narrow::SIZE, &narrow);

    let path: PathBuf = [
        env!("CARGO_MANIFEST_DIR"),
        "..",
        "..",
        "packages",
        "starter-kit",
        "Tests",
        "Editor",
        "ProtocolVectors.txt",
    ]
    .iter()
    .collect();
    let write = std::env::var("LSK_VECTORS").is_ok_and(|value| value == "write");
    if write {
        std::fs::write(&path, text).unwrap();
        return;
    }
    let existing = std::fs::read_to_string(&path)
        .unwrap_or_else(|_| panic!("{} is missing: write it with LSK_VECTORS=write", path.display()));
    assert!(
        existing.replace("\r\n", "\n") == text,
        "{} differs from the protocol: write it again with LSK_VECTORS=write and bring the C# codec along",
        path.display()
    );
}
