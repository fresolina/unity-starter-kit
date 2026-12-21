using System;
using System.Collections.Generic;

namespace Acurati.StarterKit {
    /// <summary>The numbers are the kit's (<c>lsk_net::lobby::LobbyState</c>).</summary>
    public enum LobbyState : byte {
        Idle = 0,
        /// <summary>Asked to make or join a room; no answer yet.</summary>
        Joining = 1,
        InRoom = 2,
        /// <summary>The create or join was refused: see <see cref="LobbyClient.DeniedReason"/>.</summary>
        Denied = 3,
        /// <summary>The server stopped answering.</summary>
        Disconnected = 4,
        /// <summary>Left, kicked, or the room was closed.</summary>
        Left = 5,
    }

    /// <summary>
    /// The client end of a room server's lobby, without any I/O: making, finding and joining rooms,
    /// Ready, and what the room looks like (PROTOCOL.md, "Lobby"). A port of
    /// <c>lsk_net::lobby::LobbyClient</c> (<c>server/net/src/lobby.rs</c>) that behaves the same,
    /// message for message; the test <c>LobbyClientMatchesTheRustClient</c> holds them to that. The
    /// race itself is a <see cref="RaceClient"/> on the same socket (see <see cref="NetworkLink"/>
    /// and <see cref="RoomConnection"/>); lobby and race messages have types apart.
    /// <para>
    /// Requests that change something are numbered and queued: only the oldest unanswered one is
    /// on the wire, sent again after 0.15 s, 0.3 s and then every 0.6 s until the server answers
    /// it. A change of car or vote made while one is queued replaces it rather than queueing
    /// behind it.
    /// </para>
    /// <para>
    /// Every frame: <see cref="Receive"/> whatever arrived, then <see cref="Update"/>, then send
    /// what <see cref="Outgoing"/> holds. That allocates nothing once the room and the list have
    /// been seen.
    /// </para>
    /// </summary>
    public sealed class LobbyClient {
        /// <summary>Resend intervals of a request, in seconds: after the first send, after the second, and after every one since.</summary>
        [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // Constant values; nothing to reset.
        public static readonly float[] Resend = { 0.15f, 0.3f, 0.6f };
        /// <summary>While in a room the server hears from us this often.</summary>
        public const float KeepaliveInterval = 0.5f;
        /// <summary>After this long without a word from the server, it is gone.</summary>
        public const float GiveUpSeconds = 15f;
        /// <summary>The list is asked for again this often while it is wanted; the catalogue too, until it comes.</summary>
        public const float ListInterval = 1f;
        /// <summary>Nonces kept from earlier memberships, never to be used again.</summary>
        public const int RecentNonces = 4;

        sealed class Queued {
            public ushort Seq;
            public readonly RoomRequest Request = new();
            public int Sends;
            /// <summary>Seconds until it is (re)sent, once it is at the head of the queue.</summary>
            public float Timer;
        }


        ulong _rng;
        uint _nonce;
        readonly uint[] _recent = new uint[RecentNonces];
        int _recentCount;
        /// <summary>What the server's challenge said; per address, so kept across memberships.</summary>
        uint _token;
        ushort _nextSeq = 1;
        /// <summary>The newest request the server says it handled.</summary>
        ushort _applied;
        /// <summary>The create or join of the current membership.</summary>
        ushort _joinSeq;
        LobbyState _state = LobbyState.Idle;
        RoomView _room = new();
        /// <summary>Where a room state is read into before it is known to be newer.</summary>
        RoomView _incoming = new();
        bool _hasRoom;
        /// <summary>The countdown in ticks, run down locally between room states.</summary>
        float _countdown;
        readonly List<Queued> _queue = new();
        readonly Stack<Queued> _freeRequests = new();
        float _keepaliveTimer;
        float _silence;
        bool _listWanted;
        ushort _listPage;
        float _listTimer;
        RoomList _list = new();
        RoomList _incomingList = new();
        bool _catalogWanted;
        float _catalogTimer;
        readonly RoomBytes _catalog = new(NetProtocol.MaxCatalog);
        bool _hasCatalog;
        /// <summary>For the requests that are never queued: keepalive, list, catalogue.</summary>
        readonly RoomRequest _unqueued = new();

        /// <param name="seed">Should be random: it makes the nonces, which tell this client's memberships apart.</param>
        public LobbyClient(ulong seed) {
            _rng = seed ^ 0x9E37_79B9_7F4A_7C15UL;
            if (_rng == 0) _rng = 1;
            _nonce = DrawNonce();
        }

        /// <summary>A seed for <see cref="LobbyClient(ulong)"/> that differs from one run to the next.</summary>
        public static ulong RandomSeed() {
            byte[] bytes = Guid.NewGuid().ToByteArray();
            return BitConverter.ToUInt64(bytes, 0) ^ BitConverter.ToUInt64(bytes, 8);
        }

        /// <summary>The current lobby session, which is also the membership's identity.</summary>
        public uint Nonce => _nonce;
        /// <summary>Where this client is with its membership.</summary>
        public LobbyState State => _state;
        /// <summary>Requests to send to the server.</summary>
        public PacketQueue Outgoing { get; } = new();
        /// <summary>Why the create or join was refused: one of the <c>Room</c> reasons of <see cref="NetProtocol"/> (<see cref="NetProtocol.RoomNoRoom"/> to <see cref="NetProtocol.RoomBanned"/>).</summary>
        public byte DeniedReason { get; private set; }
        /// <summary>The seconds to wait before trying again, if the server said.</summary>
        public byte DeniedRetrySeconds { get; private set; }
        /// <summary>
        /// The room, once in one; null otherwise. Its countdown runs down between the server's states.
        /// A reused object: valid until the next <see cref="Receive"/> or <see cref="Update"/>, which
        /// may write it over with a newer state; read it each frame and never keep it (copy it with
        /// <see cref="RoomView.CopyFrom"/> to keep it).
        /// </summary>
        public RoomView Room => _hasRoom ? _room : null;
        /// <summary>Requests not yet answered.</summary>
        public int Pending => _queue.Count;
        /// <summary>
        /// The newest page of the public list. A reused object, as <see cref="Room"/>: valid until the
        /// next <see cref="Receive"/> or <see cref="Update"/>; copy it with <see cref="RoomList.CopyFrom"/>
        /// to keep it.
        /// </summary>
        public RoomList List => _list;
        /// <summary>The server's catalogue, once it has come; null until then.</summary>
        public RoomBytes Catalog => _hasCatalog ? _catalog : null;

        /// <summary>For tests of sequence numbers wrapping (lobby.rs: start_seq_for_tests): the next request is numbered <paramref name="seq"/>. Only on a client that has sent nothing yet.</summary>
        internal void StartSeqForTests(ushort seq) {
            if (_state != LobbyState.Idle || _queue.Count > 0) return;
            _nextSeq = seq;
            _applied = (ushort)(seq - 1);
        }

        uint DrawNonce() {
            while (true) {
                _rng ^= _rng << 13;
                _rng ^= _rng >> 7;
                _rng ^= _rng << 17;
                uint nonce = (uint)(_rng >> 32);
                if (nonce != 0 && nonce != _nonce && Array.IndexOf(_recent, nonce, 0, _recentCount) < 0) return nonce;
            }
        }

        void RememberNonce(uint nonce) {
            if (_recentCount == RecentNonces) {
                Array.Copy(_recent, 1, _recent, 0, RecentNonces - 1);
                _recentCount--;
            }
            _recent[_recentCount++] = nonce;
        }

        bool InRoom => _state is LobbyState.Joining or LobbyState.InRoom;

        /// <summary>A new membership: a new nonce, nothing queued, no room. Returns the request to fill in.</summary>
        RoomRequest Begin(byte op) {
            RememberNonce(_nonce);
            _nonce = DrawNonce();
            ClearQueue();
            _hasRoom = false;
            _countdown = 0f;
            _silence = 0f;
            DeniedReason = DeniedRetrySeconds = 0;
            _state = LobbyState.Joining;
            _joinSeq = _nextSeq;
            _applied = (ushort)(_nextSeq - 1);
            Queued queued = Enqueue();
            queued.Request.Clear(op);
            return queued.Request;
        }

        /// <param name="max">The room's size, 2 to 16.</param>
        public void Create(bool isPublic, byte max, ReadOnlySpan<byte> settings, ReadOnlySpan<byte> profile, ReadOnlySpan<byte> bytes) {
            RoomRequest request = Begin(NetProtocol.OpCreate);
            request.Public = isPublic;
            request.Max = max;
            request.Settings.Set(settings);
            request.Profile.Set(profile);
            request.Bytes.Set(bytes);
        }

        /// <summary>Joins the room with this number (a new membership, with a new nonce). <paramref name="bytes"/> are the member's own (a vote), at most <see cref="NetProtocol.MaxMemberBytes"/>.</summary>
        public void Join(uint number, ReadOnlySpan<byte> profile, ReadOnlySpan<byte> bytes) {
            RoomRequest request = Begin(NetProtocol.OpJoin);
            request.Number = number;
            request.Profile.Set(profile);
            request.Bytes.Set(bytes);
        }

        /// <summary>Leaves the room once the server has the requests queued before. For leaving at once (the game is closing) use <see cref="Farewell"/>.</summary>
        public void Leave() {
            if (InRoom) Push(NetProtocol.OpLeave);
        }

        /// <summary>
        /// Writes a leave to send now, for when there is no time to wait for an answer, and returns
        /// its length; 0 when not in a room. The room is left here at once. While a create or join
        /// is still unanswered the leave carries its new nonce, which the server takes as the end
        /// of the previous membership too, and the create or join, should it arrive after, as
        /// already handled.
        /// </summary>
        public int Farewell(Span<byte> buffer) {
            if (!InRoom) return 0;
            ushort seq = TakeSeq();
            _unqueued.Clear(NetProtocol.OpLeave);
            int length = RoomMessages.EncodeRequest(buffer, Header(seq, NetProtocol.OpLeave), _unqueued);
            _state = LobbyState.Left;
            ClearQueue();
            _hasRoom = false;
            return length;
        }

        /// <summary>Ready or not for the next race; queued behind earlier requests.</summary>
        public void SetReady(bool ready) {
            if (InRoom) Push(NetProtocol.OpReady).Ready = ready;
        }

        /// <summary>What everybody is told of this member (a name, a car); replaces a change of it still queued.</summary>
        public void SetProfile(ReadOnlySpan<byte> profile) {
            if (InRoom) Push(NetProtocol.OpProfile).Profile.Set(profile);
        }

        /// <summary>The member's own bytes (a vote); replaces a change of them still queued.</summary>
        public void SetMemberBytes(ReadOnlySpan<byte> bytes) {
            if (InRoom) Push(NetProtocol.OpMemberBytes).Bytes.Set(bytes);
        }

        /// <summary>The owner's change of the room.</summary>
        public void SetSettings(bool isPublic, byte max, ReadOnlySpan<byte> settings) {
            if (!InRoom) return;
            RoomRequest request = Push(NetProtocol.OpSettings);
            request.Public = isPublic;
            request.Max = max;
            request.Settings.Set(settings);
        }

        /// <summary>The owner's removal of a member, by index.</summary>
        public void Kick(byte member) {
            if (InRoom) Push(NetProtocol.OpKick).Member = member;
        }

        /// <summary>Asks for a page of the public list, and again every second until <see cref="StopList"/>.</summary>
        public void RequestList(ushort page) {
            _listWanted = true;
            _listPage = page;
            _listTimer = 0f;
        }

        public void StopList() => _listWanted = false;

        /// <summary>Asks for the server's catalogue, every second until it comes.</summary>
        public void RequestCatalog() {
            if (_hasCatalog) return;
            _catalogWanted = true;
            _catalogTimer = 0f;
        }

        ushort TakeSeq() => _nextSeq++;

        RoomHeader Header(ushort seq, byte op) => new(NetProtocol.Version, _nonce, _token, seq, op);

        Queued Enqueue() {
            Queued queued = _freeRequests.Count > 0 ? _freeRequests.Pop() : new Queued();
            queued.Seq = TakeSeq();
            queued.Sends = 0;
            queued.Timer = 0f;
            _queue.Add(queued);
            return queued;
        }

        void Dequeue() {
            _freeRequests.Push(_queue[0]);
            _queue.RemoveAt(0);
        }

        void ClearQueue() {
            foreach (Queued queued in _queue) _freeRequests.Push(queued);
            _queue.Clear();
        }

        /// <summary>
        /// Queues a numbered request and returns it to fill in. A car, vote or settings change
        /// replaces one of its kind that is queued and not yet on the wire; a Ready only replaces
        /// the Ready at the very end, so the order of Ready and anything else is kept.
        /// </summary>
        RoomRequest Push(byte op) {
            if (op is NetProtocol.OpProfile or NetProtocol.OpMemberBytes or NetProtocol.OpSettings) {
                for (int i = 1; i < _queue.Count; i++) {
                    if (_queue[i].Request.Op != op) continue;
                    _queue[i].Request.Clear(op);
                    return _queue[i].Request;
                }
            }
            if (op == NetProtocol.OpReady && _queue.Count > 1 && _queue[_queue.Count - 1].Request.Op == op) {
                RoomRequest last = _queue[_queue.Count - 1].Request;
                last.Clear(op);
                return last;
            }
            Queued queued = Enqueue();
            queued.Request.Clear(op);
            return queued.Request;
        }

        void SendRequest(ushort seq, RoomRequest request) {
            Span<byte> packet = Outgoing.Begin();
            Outgoing.Commit(RoomMessages.EncodeRequest(packet, Header(seq, request.Op), request));
        }

        /// <summary>Handles one datagram. True if it was a lobby message (whether or not it was for us), so the caller can hand anything else to the race client.</summary>
        public bool Receive(ReadOnlySpan<byte> data) {
            if (data.Length == 0 || !NetProtocol.IsLobbyMessage(data[0])) return false;
            switch (data[0]) {
                case NetProtocol.RoomChallenge:
                    if (RoomMessages.TryDecodeChallenge(data, out uint nonce, out uint token) && nonce == _nonce) {
                        _token = token;
                        _silence = 0f;
                        // Ask again at once, with the token.
                        if (_queue.Count > 0) _queue[0].Timer = 0f;
                        _listTimer = 0f;
                        _catalogTimer = 0f;
                    }
                    break;
                case NetProtocol.RoomState:
                    if (RoomMessages.TryDecodeState(data, out nonce, out ushort applied, _incoming) && nonce == _nonce) {
                        ReceiveState(applied);
                    }
                    break;
                case NetProtocol.RoomDenied:
                    if (RoomMessages.TryDecodeDenied(data, out nonce, out ushort seq, out byte reason, out byte retry) && nonce == _nonce) {
                        _silence = 0f;
                        if (reason == NetProtocol.RoomVersion) {
                            Refuse(reason, retry);
                        } else if (_queue.Count > 0 && _queue[0].Seq == seq) {
                            if (_queue[0].Request.Op is NetProtocol.OpCreate or NetProtocol.OpJoin) {
                                Refuse(reason, retry);
                            } else {
                                // A later request refused: the membership goes on without it.
                                Dequeue();
                                _applied = seq;
                            }
                        }
                    }
                    break;
                case NetProtocol.RoomLeft:
                    if (RoomMessages.TryDecodeLeft(data, out nonce, out _) && nonce == _nonce) {
                        _silence = 0f;
                        if (InRoom) {
                            _state = LobbyState.Left;
                            ClearQueue();
                            _hasRoom = false;
                        }
                    }
                    break;
                case NetProtocol.RoomList:
                    if (RoomMessages.TryDecodeList(data, out nonce, _incomingList) && nonce == _nonce) {
                        (_list, _incomingList) = (_incomingList, _list);
                    }
                    break;
                case NetProtocol.RoomCatalog:
                    if (RoomMessages.TryDecodeCatalog(data, out nonce, out ReadOnlySpan<byte> catalog) && nonce == _nonce) {
                        _catalog.Set(catalog);
                        _hasCatalog = true;
                        _catalogWanted = false;
                    }
                    break;
            }
            return true;
        }

        void Refuse(byte reason, byte retry) {
            if (!InRoom && _state != LobbyState.Idle) return;
            _state = LobbyState.Denied;
            DeniedReason = reason;
            DeniedRetrySeconds = retry;
            ClearQueue();
            _hasRoom = false;
        }

        /// <summary>Seq comparison that survives wrapping: <paramref name="a"/> is <paramref name="b"/> or newer.</summary>
        static bool AtLeast(ushort a, ushort b) => (short)(ushort)(a - b) >= 0;

        /// <summary>The state just read into <see cref="_incoming"/>.</summary>
        void ReceiveState(ushort applied) {
            if (!InRoom) return;
            _silence = 0f;
            if (_state == LobbyState.Joining) {
                if (!AtLeast(applied, _joinSeq)) return;
                _state = LobbyState.InRoom;
            }
            if (AtLeast(applied, _applied)) _applied = applied;
            while (_queue.Count > 0 && AtLeast(applied, _queue[0].Seq)) Dequeue();
            bool newer = !_hasRoom || AtLeast(_incoming.Revision, _room.Revision);
            if (!newer) return;
            if (!_hasRoom || _room.Revision != _incoming.Revision) {
                // Acknowledge it soon, so the server stops repeating it.
                _keepaliveTimer = Math.Min(_keepaliveTimer, 0.05f);
            }
            _countdown = _incoming.CountdownTicks;
            (_room, _incoming) = (_incoming, _room);
            _hasRoom = true;
        }

        /// <summary>Advances by <paramref name="deltaTime"/> seconds: resends, keep-alives, the list, the countdown and the timeout. Receive everything that has arrived first.</summary>
        public void Update(float deltaTime) {
            // lobby.rs: update. Every float operation is rounded where Rust's f32 is.
            if (InRoom) {
                _silence = (float)(_silence + deltaTime);
                if (_silence > GiveUpSeconds) {
                    _state = LobbyState.Disconnected;
                    ClearQueue();
                    _hasRoom = false;
                }
            }
            if (_hasRoom && _room.Phase == NetProtocol.PhaseCountdown) {
                _countdown = Math.Max((float)(_countdown - (float)(deltaTime * NetProtocol.TickHz)), 0f);
                _room.CountdownTicks = (uint)MathF.Ceiling(_countdown);
            }

            if (_queue.Count > 0) {
                Queued head = _queue[0];
                head.Timer = (float)(head.Timer - deltaTime);
                if (head.Timer <= 0f) {
                    head.Timer = Resend[Math.Min(head.Sends, Resend.Length - 1)];
                    head.Sends++;
                    SendRequest(head.Seq, head.Request);
                }
            }

            if (_state == LobbyState.InRoom) {
                _keepaliveTimer = (float)(_keepaliveTimer - deltaTime);
                if (_keepaliveTimer <= 0f) {
                    _keepaliveTimer = KeepaliveInterval;
                    _unqueued.Clear(NetProtocol.OpKeepalive);
                    _unqueued.Acked = _hasRoom ? _room.Revision : (ushort)0;
                    SendRequest(_applied, _unqueued);
                }
            }

            if (_listWanted) {
                _listTimer = (float)(_listTimer - deltaTime);
                if (_listTimer <= 0f) {
                    _listTimer = ListInterval;
                    _unqueued.Clear(NetProtocol.OpList);
                    _unqueued.Page = _listPage;
                    SendRequest(0, _unqueued);
                }
            }
            if (_catalogWanted && !_hasCatalog) {
                _catalogTimer = (float)(_catalogTimer - deltaTime);
                if (_catalogTimer <= 0f) {
                    _catalogTimer = ListInterval;
                    _unqueued.Clear(NetProtocol.OpCatalog);
                    SendRequest(0, _unqueued);
                }
            }
        }
    }
}
