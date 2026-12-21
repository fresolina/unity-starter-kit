//! The client end of a room server's lobby, without any I/O: making, finding and joining rooms,
//! Ready, and what the room looks like. The race itself is a
//! [`ClientCore`](crate::client::ClientCore) on the same socket, made when the room state says
//! this client races; the lobby messages and the race messages have types apart, so each end
//! ignores the other's.
//!
//! Requests that change something are numbered and queued: only the oldest unanswered one is on
//! the wire, sent again after 0.15 s, 0.3 s and then every 0.6 s until the server answers it. A
//! change of car or vote made while one is queued replaces it rather than queueing behind it.
//!
//! **This is the reference implementation of the lobby client of `server/PROTOCOL.md` (section 9).**
//! The kit's C# `LobbyClient` (`packages/starter-kit/Runtime/Network`) is a port of it, and its
//! differential test requires the two to send the same datagrams and hold the same room: change both
//! together.

use crate::protocol::{self, RoomHeader, RoomOp};
use std::collections::VecDeque;

pub use crate::protocol::{ListEntry, LobbyMember, RoomView};

/// The numbers are part of the plugin's C interface.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u8)]
pub enum LobbyState {
    Idle = 0,
    /// Asked to make or join a room; no answer yet.
    Joining = 1,
    InRoom = 2,
    /// The create or join was refused: see [`LobbyClient::denied`].
    Denied = 3,
    /// The server stopped answering.
    Disconnected = 4,
    /// Left, kicked, or the room was closed.
    Left = 5,
}

/// Resend intervals of a request, in seconds: after the first send, after the second, and after
/// every one since.
const RESEND: [f32; 3] = [0.15, 0.3, 0.6];
/// While in a room the server hears from us this often.
const KEEPALIVE: f32 = 0.5;
/// After this long without a word from the server, it is gone.
const GIVE_UP: f32 = 15.0;
/// The list is asked for again this often while it is wanted; the catalogue too, until it comes.
const LIST_INTERVAL: f32 = 1.0;
/// Nonces kept from earlier memberships, never to be used again.
const RECENT_NONCES: usize = 4;

struct Queued {
    seq: u16,
    op: RoomOp,
    sends: usize,
    /// Seconds until it is (re)sent, once it is at the head of the queue.
    timer: f32,
}

/// Seq comparison that survives wrapping: `a` is `b` or newer.
fn at_least(a: u16, b: u16) -> bool {
    (a.wrapping_sub(b) as i16) >= 0
}

pub struct LobbyClient {
    rng: u64,
    nonce: u32,
    recent: VecDeque<u32>,
    /// What the server's challenge said; per address, so kept across memberships.
    token: u32,
    next_seq: u16,
    /// The newest request the server says it handled.
    applied: u16,
    /// The create or join of the current membership.
    join_seq: u16,
    state: LobbyState,
    denied: (u8, u8),
    room: Option<RoomView>,
    /// The countdown in ticks, run down locally between room states.
    countdown: f32,
    queue: VecDeque<Queued>,
    keepalive_timer: f32,
    silence: f32,
    list_page: Option<u16>,
    list_timer: f32,
    list: (u16, u16, Vec<ListEntry>),
    catalog_wanted: bool,
    catalog_timer: f32,
    catalog: Option<Vec<u8>>,
    outgoing: VecDeque<Vec<u8>>,
    sending: Vec<u8>,
}

impl LobbyClient {
    /// `seed` should be random (it makes the nonces, which tell this client's memberships apart).
    pub fn new(seed: u64) -> Self {
        let mut client = Self {
            rng: seed ^ 0x9E37_79B9_7F4A_7C15,
            nonce: 0,
            recent: VecDeque::new(),
            token: 0,
            next_seq: 1,
            applied: 0,
            join_seq: 0,
            state: LobbyState::Idle,
            denied: (0, 0),
            room: None,
            countdown: 0.0,
            queue: VecDeque::new(),
            keepalive_timer: 0.0,
            silence: 0.0,
            list_page: None,
            list_timer: 0.0,
            list: (0, 0, Vec::new()),
            catalog_wanted: false,
            catalog_timer: 0.0,
            catalog: None,
            outgoing: VecDeque::new(),
            sending: Vec::new(),
        };
        if client.rng == 0 {
            client.rng = 1;
        }
        client.nonce = client.draw_nonce();
        client
    }

    /// For tests of sequence numbers wrapping: the next request is numbered `seq`. Only on a
    /// client that has sent nothing yet.
    #[doc(hidden)]
    pub fn start_seq_for_tests(&mut self, seq: u16) {
        if self.state == LobbyState::Idle && self.queue.is_empty() {
            self.next_seq = seq;
            self.applied = seq.wrapping_sub(1);
        }
    }

    fn draw_nonce(&mut self) -> u32 {
        loop {
            self.rng ^= self.rng << 13;
            self.rng ^= self.rng >> 7;
            self.rng ^= self.rng << 17;
            let nonce = (self.rng >> 32) as u32;
            if nonce != 0 && nonce != self.nonce && !self.recent.contains(&nonce) {
                return nonce;
            }
        }
    }

    /// The current lobby session, which is also the membership's identity.
    pub fn nonce(&self) -> u32 {
        self.nonce
    }

    pub fn state(&self) -> LobbyState {
        self.state
    }

    /// Why the create or join was refused (a `ROOM_` reason), and the seconds to wait if the
    /// server said.
    pub fn denied(&self) -> (u8, u8) {
        self.denied
    }

    /// The room, once in one.
    pub fn room(&self) -> Option<&RoomView> {
        self.room.as_ref()
    }

    /// Requests not yet answered.
    pub fn pending(&self) -> usize {
        self.queue.len()
    }

    /// The newest page of the public list: page, public rooms in all, the rooms on it.
    pub fn list(&self) -> (u16, u16, &[ListEntry]) {
        (self.list.0, self.list.1, &self.list.2)
    }

    pub fn catalog(&self) -> Option<&[u8]> {
        self.catalog.as_deref()
    }

    /// A new membership: a new nonce, nothing queued, no room.
    fn begin(&mut self, op: RoomOp) {
        if self.recent.len() == RECENT_NONCES {
            self.recent.pop_front();
        }
        self.recent.push_back(self.nonce);
        self.nonce = self.draw_nonce();
        self.queue.clear();
        self.room = None;
        self.countdown = 0.0;
        self.silence = 0.0;
        self.denied = (0, 0);
        self.state = LobbyState::Joining;
        self.join_seq = self.next_seq;
        self.applied = self.next_seq.wrapping_sub(1);
        self.push(op);
    }

    pub fn create(&mut self, public: bool, max: u8, settings: &[u8], profile: &[u8], bytes: &[u8]) {
        self.begin(RoomOp::Create {
            public,
            max,
            settings: settings.to_vec(),
            profile: profile.to_vec(),
            bytes: bytes.to_vec(),
        });
    }

    pub fn join(&mut self, number: u32, profile: &[u8], bytes: &[u8]) {
        self.begin(RoomOp::Join {
            number,
            profile: profile.to_vec(),
            bytes: bytes.to_vec(),
        });
    }

    fn in_room(&self) -> bool {
        matches!(self.state, LobbyState::Joining | LobbyState::InRoom)
    }

    /// Leaves the room once the server has the requests queued before. For leaving at once (the
    /// game is closing) use [`farewell`](Self::farewell).
    pub fn leave(&mut self) {
        if self.in_room() {
            self.push(RoomOp::Leave);
        }
    }

    /// A leave to send now, for when there is no time to wait for an answer. The room is left
    /// here at once. While a create or join is still unanswered the leave carries its new nonce,
    /// which the server takes as the end of the previous membership too, and the create or join,
    /// should it arrive after, as already handled.
    pub fn farewell(&mut self) -> Option<Vec<u8>> {
        if !self.in_room() {
            return None;
        }
        let seq = self.take_seq();
        let mut packet = Vec::new();
        protocol::encode_room_request(&mut packet, &self.header(seq, protocol::OP_LEAVE), &RoomOp::Leave);
        self.state = LobbyState::Left;
        self.queue.clear();
        self.room = None;
        Some(packet)
    }

    pub fn set_ready(&mut self, ready: bool) {
        if self.in_room() {
            self.push(RoomOp::Ready(ready));
        }
    }

    pub fn set_profile(&mut self, profile: &[u8]) {
        if self.in_room() {
            self.push(RoomOp::Profile(profile.to_vec()));
        }
    }

    pub fn set_member_bytes(&mut self, bytes: &[u8]) {
        if self.in_room() {
            self.push(RoomOp::MemberBytes(bytes.to_vec()));
        }
    }

    /// The owner's change of the room.
    pub fn set_settings(&mut self, public: bool, max: u8, settings: &[u8]) {
        if self.in_room() {
            self.push(RoomOp::Settings {
                public,
                max,
                settings: settings.to_vec(),
            });
        }
    }

    /// The owner's removal of a member, by index.
    pub fn kick(&mut self, member: u8) {
        if self.in_room() {
            self.push(RoomOp::Kick(member));
        }
    }

    /// Asks for a page of the public list, and again every second until [`stop_list`](Self::stop_list).
    pub fn request_list(&mut self, page: u16) {
        self.list_page = Some(page);
        self.list_timer = 0.0;
    }

    pub fn stop_list(&mut self) {
        self.list_page = None;
    }

    /// Asks for the server's catalogue, every second until it comes.
    pub fn request_catalog(&mut self) {
        if self.catalog.is_none() {
            self.catalog_wanted = true;
            self.catalog_timer = 0.0;
        }
    }

    fn take_seq(&mut self) -> u16 {
        let seq = self.next_seq;
        self.next_seq = self.next_seq.wrapping_add(1);
        seq
    }

    fn header(&self, seq: u16, op: u8) -> RoomHeader {
        RoomHeader {
            version: protocol::VERSION,
            nonce: self.nonce,
            token: self.token,
            seq,
            op,
        }
    }

    /// Queues a numbered request. A car, vote or settings change replaces one of its kind that
    /// is queued and not yet on the wire; a Ready only replaces the Ready at the very end, so the
    /// order of Ready and anything else is kept.
    fn push(&mut self, op: RoomOp) {
        let code = op.code();
        let replaces = matches!(
            code,
            protocol::OP_PROFILE | protocol::OP_MEMBER_BYTES | protocol::OP_SETTINGS
        );
        if replaces && let Some(queued) = self.queue.iter_mut().skip(1).find(|queued| queued.op.code() == code) {
            queued.op = op;
            return;
        }
        if code == protocol::OP_READY
            && self.queue.len() > 1
            && let Some(last) = self.queue.back_mut()
            && last.op.code() == code
        {
            last.op = op;
            return;
        }
        let seq = self.take_seq();
        self.queue.push_back(Queued {
            seq,
            op,
            sends: 0,
            timer: 0.0,
        });
    }

    fn send_request(&mut self, seq: u16, op: &RoomOp) {
        let mut packet = Vec::new();
        protocol::encode_room_request(&mut packet, &self.header(seq, op.code()), op);
        self.outgoing.push_back(packet);
    }

    /// Handles one datagram. True if it was a lobby message (whether or not it was for us), so
    /// the caller can hand anything else to the race client.
    pub fn receive(&mut self, data: &[u8]) -> bool {
        let Some(&kind) = data.first() else {
            return false;
        };
        if !(protocol::ROOM_CHALLENGE..=protocol::ROOM_LEFT).contains(&kind) {
            return false;
        }
        match kind {
            protocol::ROOM_CHALLENGE => {
                if let Some((nonce, token)) = protocol::decode_room_challenge(data)
                    && nonce == self.nonce
                {
                    self.token = token;
                    self.silence = 0.0;
                    // Ask again at once, with the token.
                    if let Some(head) = self.queue.front_mut() {
                        head.timer = 0.0;
                    }
                    self.list_timer = 0.0;
                    self.catalog_timer = 0.0;
                }
            }
            protocol::ROOM_STATE => {
                if let Some((nonce, applied, view)) = protocol::decode_room_state(data)
                    && nonce == self.nonce
                {
                    self.receive_state(applied, view);
                }
            }
            protocol::ROOM_DENIED => {
                if let Some((nonce, seq, reason, retry)) = protocol::decode_room_denied(data)
                    && nonce == self.nonce
                {
                    self.silence = 0.0;
                    let head = self.queue.front().map(|queued| (queued.seq, queued.op.code()));
                    if reason == protocol::ROOM_VERSION {
                        self.refuse(reason, retry);
                    } else if let Some((head_seq, code)) = head
                        && head_seq == seq
                    {
                        if matches!(code, protocol::OP_CREATE | protocol::OP_JOIN) {
                            self.refuse(reason, retry);
                        } else {
                            // A later request refused: the membership goes on without it.
                            self.queue.pop_front();
                            self.applied = seq;
                        }
                    }
                }
            }
            protocol::ROOM_LEFT => {
                if let Some((nonce, _)) = protocol::decode_room_left(data)
                    && nonce == self.nonce
                {
                    self.silence = 0.0;
                    if self.in_room() {
                        self.state = LobbyState::Left;
                        self.queue.clear();
                        self.room = None;
                    }
                }
            }
            protocol::ROOM_LIST => {
                if let Some((nonce, page, total, entries)) = protocol::decode_room_list(data)
                    && nonce == self.nonce
                {
                    self.list = (page, total, entries);
                }
            }
            protocol::ROOM_CATALOG => {
                if let Some((nonce, catalog)) = protocol::decode_room_catalog(data)
                    && nonce == self.nonce
                {
                    self.catalog = Some(catalog);
                    self.catalog_wanted = false;
                }
            }
            _ => {}
        }
        true
    }

    fn refuse(&mut self, reason: u8, retry: u8) {
        if self.in_room() || self.state == LobbyState::Idle {
            self.state = LobbyState::Denied;
            self.denied = (reason, retry);
            self.queue.clear();
            self.room = None;
        }
    }

    fn receive_state(&mut self, applied: u16, view: RoomView) {
        if !self.in_room() {
            return;
        }
        self.silence = 0.0;
        if self.state == LobbyState::Joining {
            if !at_least(applied, self.join_seq) {
                return;
            }
            self.state = LobbyState::InRoom;
        }
        if at_least(applied, self.applied) {
            self.applied = applied;
        }
        while self.queue.front().is_some_and(|queued| at_least(applied, queued.seq)) {
            self.queue.pop_front();
        }
        let newer = self
            .room
            .as_ref()
            .is_none_or(|room| (view.revision.wrapping_sub(room.revision) as i16) >= 0);
        if newer {
            if self.room.as_ref().is_none_or(|room| room.revision != view.revision) {
                // Acknowledge it soon, so the server stops repeating it.
                self.keepalive_timer = self.keepalive_timer.min(0.05);
            }
            self.countdown = view.countdown_ticks as f32;
            self.room = Some(view);
        }
    }

    /// Advances by `dt` seconds: resends, keep-alives, the list, the countdown and the timeout.
    /// Call [`receive`](Self::receive) for everything that has arrived first.
    pub fn update(&mut self, dt: f32) {
        if self.in_room() {
            self.silence += dt;
            if self.silence > GIVE_UP {
                self.state = LobbyState::Disconnected;
                self.queue.clear();
                self.room = None;
            }
        }
        if let Some(room) = self.room.as_mut()
            && room.phase == protocol::PHASE_COUNTDOWN
        {
            self.countdown = (self.countdown - dt * crate::TICK_HZ as f32).max(0.0);
            room.countdown_ticks = self.countdown.ceil() as u32;
        }

        if let Some(head) = self.queue.front_mut() {
            head.timer -= dt;
            if head.timer <= 0.0 {
                head.timer = RESEND[head.sends.min(RESEND.len() - 1)];
                head.sends += 1;
                let (seq, op) = (head.seq, head.op.clone());
                self.send_request(seq, &op);
            }
        }

        if self.state == LobbyState::InRoom {
            self.keepalive_timer -= dt;
            if self.keepalive_timer <= 0.0 {
                self.keepalive_timer = KEEPALIVE;
                let acked = self.room.as_ref().map_or(0, |room| room.revision);
                self.send_request(self.applied, &RoomOp::Keepalive { acked });
            }
        }

        if let Some(page) = self.list_page {
            self.list_timer -= dt;
            if self.list_timer <= 0.0 {
                self.list_timer = LIST_INTERVAL;
                self.send_request(0, &RoomOp::List { page });
            }
        }
        if self.catalog_wanted && self.catalog.is_none() {
            self.catalog_timer -= dt;
            if self.catalog_timer <= 0.0 {
                self.catalog_timer = LIST_INTERVAL;
                self.send_request(0, &RoomOp::Catalog);
            }
        }
    }

    /// The next datagram to send, if any.
    pub fn poll_send(&mut self) -> Option<&[u8]> {
        self.sending = self.outgoing.pop_front()?;
        Some(&self.sending)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn sent(client: &mut LobbyClient) -> Vec<(RoomHeader, RoomOp)> {
        let mut out = Vec::new();
        while let Some(packet) = client.poll_send() {
            let header = protocol::decode_room_header(packet).unwrap();
            let op = protocol::decode_room_op(header.op, &packet[protocol::ROOM_REQUEST_HEADER..]).unwrap();
            out.push((header, op));
        }
        out
    }

    fn state(nonce: u32, applied: u16, revision: u16) -> Vec<u8> {
        let mut out = Vec::new();
        let head = protocol::RoomStateHead {
            nonce,
            number: 123_456,
            revision,
            applied,
            phase: protocol::PHASE_LOBBY,
            countdown_ticks: 0,
            race_no: 0,
            you: 0,
            owner: 0,
            max: 4,
            public: false,
            settings: &[],
            race: &[],
            status: &[],
        };
        protocol::encode_room_state(&mut out, &head, std::iter::once((0, 0, &b"me"[..], &[][..])));
        out
    }

    /// A client in a room, with nothing queued.
    fn in_room() -> LobbyClient {
        let mut client = LobbyClient::new(42);
        client.join(123_456, b"me", &[]);
        client.update(0.0);
        let join = sent(&mut client);
        assert_eq!(join.len(), 1);
        let seq = join[0].0.seq;
        assert!(client.receive(&state(client.nonce(), seq, 1)));
        assert_eq!(client.state(), LobbyState::InRoom);
        assert_eq!(client.pending(), 0);
        client
    }

    #[test]
    fn car_changes_are_coalesced_and_ready_keeps_its_place() {
        let mut client = in_room();
        client.update(1.0);
        sent(&mut client);
        for car in 0..8u8 {
            client.set_profile(&[car]);
        }
        client.update(0.0);
        // The first change is on the wire; the other seven are one request behind it.
        assert_eq!(client.pending(), 2);
        let first = sent(&mut client);
        assert_eq!(first.len(), 1);
        assert_eq!(first[0].1, RoomOp::Profile(vec![0]));
        // The server handles the first: the second, now the head, carries the newest car.
        let seq = first[0].0.seq;
        client.receive(&state(client.nonce(), seq, 2));
        client.update(0.0);
        let second: Vec<_> = sent(&mut client)
            .into_iter()
            .filter(|(_, op)| matches!(op, RoomOp::Profile(_)))
            .collect();
        assert_eq!(second.len(), 1);
        assert_eq!(second[0].1, RoomOp::Profile(vec![7]));

        // Ready, then a car, then Ready again: the second Ready is not merged into the first.
        let mut client = in_room();
        client.set_ready(true);
        client.set_profile(&[1]);
        client.set_ready(false);
        client.set_ready(true);
        let ops: Vec<RoomOp> = client.queue.iter().map(|queued| queued.op.clone()).collect();
        assert_eq!(
            ops,
            vec![RoomOp::Ready(true), RoomOp::Profile(vec![1]), RoomOp::Ready(true)]
        );
    }

    #[test]
    fn a_state_counts_only_from_the_current_membership_and_after_the_join() {
        let mut client = LobbyClient::new(7);
        client.join(123_456, b"me", &[]);
        let first = client.nonce();
        client.update(0.0);
        let seq = sent(&mut client)[0].0.seq;
        // Joining another room before the first answered: a late state of the first is ignored.
        client.join(654_321, b"me", &[]);
        assert_ne!(client.nonce(), first);
        client.receive(&state(first, seq, 1));
        assert_eq!(client.state(), LobbyState::Joining);
        assert!(client.room().is_none());

        client.update(0.0);
        let seq = sent(&mut client)[0].0.seq;
        // A state of this membership that does not yet include the join does not count either.
        client.receive(&state(client.nonce(), seq.wrapping_sub(1), 1));
        assert_eq!(client.state(), LobbyState::Joining);
        client.receive(&state(client.nonce(), seq, 1));
        assert_eq!(client.state(), LobbyState::InRoom);
        // An older revision arriving late does not replace a newer one.
        client.receive(&state(client.nonce(), seq, 5));
        client.receive(&state(client.nonce(), seq, 4));
        assert_eq!(client.room().unwrap().revision, 5);
    }

    #[test]
    fn farewell_is_a_leave_and_leaves_at_once() {
        let mut client = in_room();
        let packet = client.farewell().unwrap();
        let header = protocol::decode_room_header(&packet).unwrap();
        assert_eq!(header.nonce, client.nonce());
        assert_eq!(
            protocol::decode_room_op(header.op, &packet[protocol::ROOM_REQUEST_HEADER..]),
            Some(RoomOp::Leave)
        );
        assert_eq!(client.state(), LobbyState::Left);
        assert!(client.farewell().is_none());
    }

    #[test]
    fn a_request_is_resent_until_answered_and_a_denied_join_stops() {
        let mut client = LobbyClient::new(3);
        client.join(100_000, b"me", &[]);
        let mut sends = 0;
        for _ in 0..80 {
            client.update(1.0 / 60.0);
            sends += sent(&mut client).len();
        }
        // At once, 0.15 s later, 0.3 s after that, then 0.6 s after that: about 1.1 s in.
        assert_eq!(sends, 4);
        let mut denied = Vec::new();
        protocol::encode_room_denied(&mut denied, client.nonce(), client.join_seq, protocol::ROOM_NO_ROOM, 0);
        assert!(client.receive(&denied));
        assert_eq!(client.state(), LobbyState::Denied);
        assert_eq!(client.denied(), (protocol::ROOM_NO_ROOM, 0));
        client.update(2.0);
        assert!(sent(&mut client).is_empty());
        // Race messages are not the lobby's.
        assert!(!client.receive(&[protocol::EVENTS, 0, 0]));
    }
}
