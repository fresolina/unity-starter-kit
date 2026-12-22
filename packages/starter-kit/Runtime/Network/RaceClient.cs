using System;
using System.Diagnostics;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// The client end of a race (a server's world), without any I/O: the handshake, following the
    /// server, predicting ahead of it, and the pose to draw. A port of <c>ClientCore</c>
    /// (<c>server/net/src/client.rs</c>), function by function and in its order of operations, so
    /// the two behave identically datagram for datagram; the test <c>RaceClientMatchesTheRustClient</c>
    /// holds them to that. The protocol is <c>server/PROTOCOL.md</c>.
    /// <para>
    /// The client keeps two copies of the game's native world (<see cref="NativeWorldApi"/>, the
    /// only Rust on a client): the <b>confirmed</b> world applies only what the server said
    /// happened, at the ticks it said, and so is the server's world exactly, a little in the past;
    /// the <b>predicted</b> world is drawn, a few ticks ahead, with this player's input applied at
    /// once. Each time the confirmed world moves on it is compared with what the prediction held at
    /// that tick; when they differ, the prediction is copied afresh from the confirmed world and
    /// the ticks since are replayed with the inputs recorded.
    /// </para>
    /// <para>
    /// Every frame: <see cref="Receive"/> each datagram that came, <see cref="Update"/>, then send
    /// what <see cref="Outgoing"/> holds (<see cref="NetworkLink"/> does the first and last).
    /// Allocates nothing in steady state.
    /// </para>
    /// </summary>
    public sealed class RaceClient : IDisposable {
        /// <summary>Ticks of inputs and predicted hashes kept: how far ahead of the confirmed world the prediction may run before it is restarted (2 s).</summary>
        public const int Window = 128;
        /// <summary>How many ticks ahead of the server the newest input should arrive: the jitter buffer.</summary>
        public const int TargetLead = 2;
        /// <summary>Seconds between hellos (or connects) while connecting, and between updates while the world is on its way.</summary>
        public const float HelloInterval = 0.25f;
        /// <summary>Seconds of silence after which the server is gone (counted from <see cref="Connect"/> while connecting).</summary>
        public const float Timeout = 5f;
        /// <summary>Never simulate more than this much time in one update, however long the frame took.</summary>
        public const float MaxCatchUp = 0.25f;
        /// <summary>With nothing to say, the server still hears from the client this often (in ticks).</summary>
        public const int KeepaliveTicks = 15;
        /// <summary>An input change the server has not confirmed is repeated this often (in ticks).</summary>
        public const int ResendTicks = 3;
        /// <summary>A correction is blended out by this factor per tick.</summary>
        public const float OffsetDecay = 0.85f;
        /// <summary>Packets that could not be used in a row before asking the server for the state again.</summary>
        public const int GapsBeforeAsking = 20;

        const int ChangeRingStart = 1024;

        readonly NativeWorldApi _api;
        readonly NativeWorldInfo _info;
        readonly int _inputSize;
        IntPtr _blank, _confirmed, _predicted;
        bool _hasConfirmed, _disposed;
        uint _predictedTick, _confirmedTick;

        NetworkState _state;
        uint _nonce;
        bool _hasToken;
        uint _token;
        float _helloTimer, _silence;
        int _slot;
        bool _synced;
        float _accumulator, _timeScale;
        uint _stall, _leadCooldown;

        readonly byte[] _defaultInput, _currentInput, _lastSentInput;
        // Our input for each recent tick, to replay; the label uint.MaxValue is "none".
        readonly uint[] _inputTicks = new uint[Window];
        readonly byte[] _inputBytes;
        // The predicted world's hash at each recent tick.
        readonly uint[] _hashTicks = new uint[Window];
        readonly uint[] _hashes = new uint[Window];
        // Input changes the server has not confirmed, oldest first. Never drops one, so the count
        // is always Rust's changes.len(). Changes pile up only while the server confirms nothing:
        // the server goes on sending events for up to its 5 s timeout with its last lead, so a
        // stale negative error may advance 30 ticks per 30 predicted, at most 2 x 5 x 60 x 1.05 =
        // 630 ticks; then this client's own 5 s timeout, 315 more; plus one jump of 30. About 975,
        // within the 1024 it starts with; it doubles if that is ever wrong.
        uint[] _changeTicks;
        byte[] _changeInputs;
        int _changeHead, _changeCount;
        readonly uint[] _sendTicks = new uint[NetProtocol.MaxInputChanges];
        readonly byte[] _sendInputs;

        uint _ticksSinceSend;
        bool _ackDue;
        bool _hasHashReport;
        uint _hashReportTick, _hashReport;
        uint _unusablePackets;
        byte _epoch;

        // A state arriving in chunks.
        bool _loading;
        byte _loadingEpoch;
        int _loadingTotal, _loadingHave;
        byte[] _loadBuffer = Array.Empty<byte>();
        int[] _chunkLength = Array.Empty<int>();
        bool[] _chunkHave = Array.Empty<bool>();
        bool _wantsState;

        // Poses of the predicted world: _current is always ReadPoses(_predicted) when a public
        // method returns; _previous is the tick before, to interpolate from.
        NetworkPose[] _previous, _current;
        readonly Vector3[] _offsets;
        readonly Quaternion[] _turns;
        readonly Vector3[] _beforePositions;
        readonly Quaternion[] _beforeRotations;

        NetworkStats _stats;
        bool _hasServerInfo, _wantsInfo;
        NetworkServerInfo _serverInfo;
        byte[] _profile = Array.Empty<byte>();

        /// <summary>
        /// Makes the blank, confirmed and predicted worlds from the game's data (parsed once: the
        /// other two are clones).
        /// </summary>
        /// <exception cref="ArgumentException">The data is not a world of this game; the message says why.</exception>
        /// <exception cref="InvalidOperationException">The library is not one this client can run (<see cref="NativeWorld.CheckAbi"/>, then <see cref="NativeWorld.CheckCompatible"/>).</exception>
        public RaceClient(NativeWorldApi api, ReadOnlySpan<byte> gameData) {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            // Before any other call: their signatures and structs are what this version guards.
            NativeWorld.CheckAbi(api);
            _blank = api.Create(gameData);
            if (_blank == IntPtr.Zero) throw NativeWorld.Refused(api, nameof(gameData));
            Outgoing = new PacketQueue();
            Clock = Stopwatch.GetTimestamp;
            try {
                api.Info(_blank, out _info);
                NativeWorld.CheckCompatible(api, _info);
                _confirmed = api.Clone(_blank);
                _predicted = api.Clone(_blank);
                _inputSize = (int)_info.InputSize;
                int bodies = (int)_info.BodyCount;

                _defaultInput = new byte[_inputSize];
                api.GetInput(_blank, 0, _defaultInput);
                _currentInput = new byte[_inputSize];
                _lastSentInput = new byte[_inputSize];
                _inputBytes = new byte[Window * _inputSize];
                _changeTicks = new uint[ChangeRingStart];
                _changeInputs = new byte[ChangeRingStart * _inputSize];
                _sendInputs = new byte[NetProtocol.MaxInputChanges * _inputSize];
                _previous = new NetworkPose[bodies];
                _current = new NetworkPose[bodies];
                _offsets = new Vector3[bodies];
                _turns = new Quaternion[bodies];
                _beforePositions = new Vector3[bodies];
                _beforeRotations = new Quaternion[bodies];
                Reset();
            } catch {
                Dispose();
                throw;
            }
        }

        /// <summary>Where this client is with its server.</summary>
        public NetworkState State => _state;
        /// <summary>
        /// The mistake in the game's Rust code that ended this race for this client (also logged, as the bug it is); null while there was
        /// none. The state is <see cref="NetworkState.Disconnected"/> then and nothing is drawn of the worlds; <see cref="Connect"/> starts afresh.
        /// </summary>
        public NativeWorldException Fault { get; private set; }
        /// <summary>This client's player slot, which is also its body's index. Meaningful once <see cref="NetworkState.Connected"/>.</summary>
        public int Slot => _slot;
        /// <summary>Bytes of one input of this world.</summary>
        public int InputSize => _inputSize;
        /// <summary>Bodies of this world: the player slots first.</summary>
        public int BodyCount => _current.Length;
        /// <summary>What the world library said of itself.</summary>
        public NativeWorldInfo WorldInfo => _info;
        /// <summary>
        /// The world that is drawn, for the game's read-outs. <see cref="IntPtr.Zero"/> once
        /// disposed and after a <see cref="Fault"/> (the world interface treats it as a no-op), so a stale
        /// read cannot touch freed memory. Read it each frame and never keep it: a <see cref="RoomConnection"/> disposes a
        /// race's client right after <see cref="RoomConnection.RaceEnded"/>.
        /// </summary>
        public IntPtr PredictedWorld => _disposed || Fault != null ? IntPtr.Zero : _predicted;
        /// <summary>The server's world as far as it is known here; <see cref="IntPtr.Zero"/> until the first state, once disposed, and after a <see cref="Fault"/>.</summary>
        public IntPtr ConfirmedWorld => _disposed || Fault != null || !_hasConfirmed ? IntPtr.Zero : _confirmed;
        /// <summary>Datagrams to send to the server.</summary>
        public PacketQueue Outgoing { get; }

        /// <summary>
        /// The timer for the step and replay timings in <see cref="Stats"/>, in
        /// <see cref="Stopwatch"/> ticks; <see cref="Stopwatch.GetTimestamp"/> by default, null to
        /// measure nothing. Kept across <see cref="Connect"/>.
        /// </summary>
        public Func<long> Clock { get; set; }

        /// <summary>What every player is told of this one (a name, a car): at most <see cref="NetProtocol.MaxProfile"/> bytes, sent when connecting. Kept across <see cref="Connect"/>.</summary>
        public void SetProfile(ReadOnlySpan<byte> profile) => _profile = profile.ToArray();

        /// <summary>
        /// Asks the server to report on itself once a second (about 20 bytes a second) while a
        /// debug display is up. Off by default; kept across <see cref="Connect"/>.
        /// </summary>
        public bool WantsServerInfo {
            get => _wantsInfo;
            set {
                // client.rs: set_wants_info
                if (value && !_wantsInfo) _ackDue = true;
                _wantsInfo = value;
                if (!value) _hasServerInfo = false;
            }
        }

        /// <summary>The server's latest report on itself; false until one came, and while <see cref="WantsServerInfo"/> is off. For display only.</summary>
        public bool TryGetServerInfo(out NetworkServerInfo info) {
            info = _serverInfo;
            return _hasServerInfo;
        }

        /// <summary>Counters for debug displays.</summary>
        public NetworkStats Stats {
            get {
                // client.rs: stats
                NetworkStats stats = _stats;
                stats.TimeScale = _timeScale;
                try {
                    stats.AwakeBodies = _api.AwakeCount(PredictedWorld);
                    stats.Players = PopCount(_api.ActiveMask(PredictedWorld));
                } catch (NativeWorldException mistake) {
                    Fail(mistake);
                }
                stats.PendingInputs = (uint)_changeCount;
                stats.LoadingHave = _loading ? (uint)_loadingHave : 0;
                stats.LoadingTotal = _loading ? (uint)_loadingTotal : 0;
                return stats;
            }
        }

        /// <summary>
        /// Starts connecting, from scratch. <paramref name="nonce"/> should be random: it tells
        /// this session's replies from those meant for an earlier one on the same address. The
        /// input is reset to the world's default.
        /// </summary>
        public void Connect(uint nonce) {
            if (_disposed) return;
            // client.rs: connect
            Reset();
            _nonce = nonce;
            _state = NetworkState.Connecting;
            _helloTimer = HelloInterval;
        }

        /// <summary>Tells the server this client is leaving (only when connected); send <see cref="Outgoing"/> after.</summary>
        public void Disconnect() {
            // client.rs: disconnect
            if (_state == NetworkState.Connected) {
                Span<byte> packet = Outgoing.Begin();
                Outgoing.Commit(RaceMessages.EncodeDisconnect(packet, _nonce));
            }
            if (_state is NetworkState.Connected or NetworkState.Connecting) _state = NetworkState.Disconnected;
        }

        /// <summary>The controls to apply from the next tick on: <see cref="InputSize"/> bytes.</summary>
        public void SetInput(ReadOnlySpan<byte> input) {
            if (input.Length != _inputSize) throw new ArgumentException($"An input of this world is {_inputSize} bytes, not {input.Length}.", nameof(input));
            input.CopyTo(_currentInput);
        }

        /// <summary>Advances by <paramref name="deltaTime"/> seconds of real time (unscaled). Returns the ticks predicted.</summary>
        public int Update(float deltaTime) {
            try {
                return Advance(deltaTime);
            } catch (NativeWorldException mistake) {
                Fail(mistake);
                return 0;
            }
        }

        /// <summary>Handles one datagram from the server; anything that is not a race message, or not for this state, is ignored.</summary>
        public void Receive(ReadOnlySpan<byte> datagram) {
            try {
                Take(datagram);
            } catch (NativeWorldException mistake) {
                Fail(mistake);
            }
        }

        /// <summary>
        /// Ends this race over a mistake in the game's Rust code (<see cref="Fault"/>). Its own calls do that by themselves; it is for a
        /// function of the game's own that threw while it read <see cref="PredictedWorld"/>. The world may be half way through a tick
        /// then, so it is never stepped or drawn again.
        /// </summary>
        public void Fail(NativeWorldException mistake) {
            Fault = mistake;
            UnityEngine.Debug.LogException(mistake);
            Disconnect();
        }

        int Advance(float deltaTime) {
            if (_disposed) return 0;
            // client.rs: update. A frame that took seconds is not seconds of silence, and not
            // worth simulating in full either.
            float dt = Math.Clamp(deltaTime, 0f, MaxCatchUp);
            switch (_state) {
                case NetworkState.Connecting:
                    _silence = (float)(_silence + dt);
                    _helloTimer = (float)(_helloTimer + dt);
                    if (_silence > Timeout) {
                        _state = NetworkState.Disconnected;
                    } else if (_helloTimer >= HelloInterval) {
                        _helloTimer = 0f;
                        Span<byte> packet = Outgoing.Begin();
                        int length = _hasToken
                            ? RaceMessages.EncodeConnect(packet, _nonce, _token, _profile)
                            : RaceMessages.EncodeHello(packet, _nonce, _info.Fingerprint, _profile);
                        Outgoing.Commit(length);
                    }
                    return 0;
                case NetworkState.Connected: {
                    _silence = (float)(_silence + dt);
                    if (_silence > Timeout) {
                        _state = NetworkState.Disconnected;
                        return 0;
                    }
                    if (!_synced) {
                        // No world yet: report what has arrived of it, and keep in touch.
                        _helloTimer = (float)(_helloTimer + dt);
                        if (_ackDue || _helloTimer >= HelloInterval) {
                            _helloTimer = 0f;
                            SendUpdate();
                        }
                        return 0;
                    }
                    _accumulator = Math.Min((float)(_accumulator + (float)(dt * _timeScale)), MaxCatchUp);
                    int ticks = 0;
                    while (_accumulator >= NetProtocol.TickDt) {
                        _accumulator = (float)(_accumulator - NetProtocol.TickDt);
                        if (_stall > 0) {
                            _stall--;
                            _ticksSinceSend++;
                        } else {
                            PredictTick();
                            ticks++;
                        }
                        SendIfDue();
                    }
                    return ticks;
                }
                default:
                    return 0;
            }
        }

        void Take(ReadOnlySpan<byte> datagram) {
            if (_disposed || datagram.Length == 0) return;
            // client.rs: receive
            switch (datagram[0]) {
                case NetProtocol.Challenge when _state == NetworkState.Connecting:
                    if (RaceMessages.TryDecodeChallenge(datagram, out uint nonce, out uint token) && nonce == _nonce) {
                        _hasToken = true;
                        _token = token;
                        // Answer at once rather than on the next resend.
                        _helloTimer = HelloInterval;
                    }
                    break;
                case NetProtocol.Welcome when _state == NetworkState.Connecting:
                    if (!RaceMessages.TryDecodeWelcome(datagram, out nonce, out byte slot, out byte rate) || nonce != _nonce) break;
                    if (slot >= NetProtocol.MaxPlayers || rate != NetProtocol.TickHz) {
                        _state = NetworkState.VersionMismatch;
                        break;
                    }
                    _slot = slot;
                    _state = NetworkState.Connected;
                    _silence = 0f;
                    // Ask for the world at once.
                    _helloTimer = HelloInterval;
                    break;
                case NetProtocol.Denied when _state == NetworkState.Connecting:
                    if (RaceMessages.TryDecodeDenied(datagram, out nonce, out bool hasReason, out byte reason) && nonce == _nonce) {
                        _state = !hasReason ? NetworkState.VersionMismatch : reason switch {
                            NetProtocol.DeniedFull => NetworkState.ServerFull,
                            NetProtocol.DeniedNotInvited => NetworkState.NotInvited,
                            _ => NetworkState.VersionMismatch,
                        };
                    }
                    break;
                case NetProtocol.Info when _state == NetworkState.Connected:
                    // The server goes on reporting for a moment after we stop asking; a report
                    // that arrives then would be shown, stale, the next time somebody looks.
                    if (_wantsInfo && RaceMessages.TryDecodeInfo(datagram, out NetworkServerInfo info)) {
                        _serverInfo = info;
                        _hasServerInfo = true;
                    }
                    break;
                case NetProtocol.State when _state == NetworkState.Connected:
                    if (RaceMessages.TryDecodeStateChunk(datagram, out StateChunk chunk)) ReceiveChunk(chunk);
                    break;
                case NetProtocol.Events when _state == NetworkState.Connected:
                    if (RaceMessages.TryDecodeEvents(datagram, _inputSize, out EventsMessage events)) ReceiveEvents(events);
                    break;
            }
        }

        /// <summary>How far this frame is from the last tick but one (0) to the last (1): for drawing what a game has besides bodies in step with <see cref="GetViewPose"/>.</summary>
        public float ViewFraction => Math.Clamp((float)(_accumulator / NetProtocol.TickDt), 0f, 1f);

        /// <summary>
        /// Where to draw a body this frame: interpolated between the last two predicted ticks, with
        /// a correction being blended out. A body the last step placed (teleported) is drawn where
        /// it is. The identity pose once disposed.
        /// </summary>
        public void GetViewPose(int body, out Vector3 position, out Quaternion rotation) {
            if (_disposed) {
                position = Vector3.zero;
                rotation = Quaternion.identity;
                return;
            }
            // client.rs: view_pose
            ref NetworkPose to = ref _current[body];
            if (to.Has(NetworkPoseFlags.Teleported)) {
                position = to.Position;
                rotation = to.Rotation;
                return;
            }
            float alpha = ViewFraction;
            ref NetworkPose from = ref _previous[body];
            position = Vector3.LerpUnclamped(from.Position, to.Position, alpha) + _offsets[body];
            rotation = _turns[body] * Quaternion.SlerpUnclamped(from.Rotation, to.Rotation, alpha);
        }

        /// <summary>Every body's view pose for this frame (<see cref="GetViewPose"/>), with the flags of the predicted world. Returns how many were written.</summary>
        public int ReadViewPoses(Span<NetworkPose> poses) {
            if (_disposed) return 0;
            int count = Math.Min(poses.Length, _current.Length);
            for (int i = 0; i < count; i++) {
                GetViewPose(i, out poses[i].Position, out poses[i].Rotation);
                poses[i].Flags = _current[i].Flags;
            }
            return count;
        }

        /// <summary>Frees the three worlds. Then the world properties are <see cref="IntPtr.Zero"/>, and nothing else does anything.</summary>
        public void Dispose() {
            if (_disposed) return;
            _disposed = true;
            _api.Free(_blank);
            _api.Free(_confirmed);
            _api.Free(_predicted);
            _blank = _confirmed = _predicted = IntPtr.Zero;
            Outgoing.Clear();
        }

        // -----------------------------------------------------------------------------------------

        /// <summary>Everything as client.rs's ClientCore::new has it, but the profile, the wish for server info and the clock.</summary>
        void Reset() {
            Fault = null;
            _state = NetworkState.Idle;
            _nonce = 0;
            _hasToken = false;
            _token = 0;
            _helloTimer = 0f;
            _silence = 0f;
            _slot = 0;
            _api.Copy(_predicted, _blank);
            _predictedTick = _api.Tick(_predicted);
            _hasConfirmed = false;
            _confirmedTick = 0;
            ReadCurrent();
            Array.Copy(_current, _previous, _current.Length);
            Array.Clear(_offsets, 0, _offsets.Length);
            Array.Fill(_turns, Quaternion.identity);
            _synced = false;
            _accumulator = 0f;
            _timeScale = 1f;
            _stall = 0;
            _leadCooldown = 0;
            _defaultInput.CopyTo(_currentInput, 0);
            _defaultInput.CopyTo(_lastSentInput, 0);
            Array.Fill(_inputTicks, uint.MaxValue);
            for (int i = 0; i < Window; i++) _defaultInput.CopyTo(_inputBytes, i * _inputSize);
            Array.Fill(_hashTicks, uint.MaxValue);
            Array.Clear(_hashes, 0, _hashes.Length);
            _changeHead = _changeCount = 0;
            _ticksSinceSend = 0;
            _ackDue = false;
            _hasHashReport = false;
            _unusablePackets = 0;
            _epoch = 0;
            _loading = false;
            _wantsState = false;
            Outgoing.Clear();
            _stats = default;
            _hasServerInfo = false;
        }

        /// <summary>client.rs: predict_tick. Simulates one new tick with the current input.</summary>
        void PredictTick() {
            uint tick = _predictedTick;
            int at = (int)(tick % Window);
            _inputTicks[at] = tick;
            _currentInput.CopyTo(_inputBytes, at * _inputSize);
            if (!_currentInput.AsSpan().SequenceEqual(_lastSentInput)) {
                _currentInput.CopyTo(_lastSentInput, 0);
                PushChange(tick, _currentInput);
                // The sooner the server has it, the less likely it applies it late.
                _ackDue = true;
            }
            long started = Now();
            // step_recorded: the pose before the step becomes the one to interpolate from.
            (_previous, _current) = (_current, _previous);
            PredictRecorded(_currentInput);
            ReadCurrent();
            Average(ref _stats.PredictedStepMicroseconds, ElapsedMicroseconds(started));
            for (int id = 0; id < _offsets.Length; id++) {
                _offsets[id] *= OffsetDecay;
                _turns[id] = Quaternion.Slerp(Quaternion.identity, _turns[id], OffsetDecay);
            }
            ForgetTeleportedCorrections();
            if (_leadCooldown > 0) _leadCooldown--;
            _ticksSinceSend++;
            _stats.Tick = _predictedTick;
        }

        /// <summary>Steps the prediction with an input and records its hash under the tick after the step.</summary>
        void PredictRecorded(ReadOnlySpan<byte> input) {
            uint hash = _api.Predict(_predicted, _slot, input);
            _predictedTick++;
            int at = (int)(_predictedTick % Window);
            _hashTicks[at] = _predictedTick;
            _hashes[at] = hash;
            CheckTick(_predicted, _predictedTick);
        }

        void ReadCurrent() => _api.ReadPoses(_predicted, _current);

        /// <summary>client.rs: send_if_due. Talks to the server only when there is something to say.</summary>
        void SendIfDue() {
            bool resend = _changeCount > 0 && _ticksSinceSend >= ResendTicks;
            if (_ackDue || resend || _ticksSinceSend >= KeepaliveTicks) SendUpdate();
        }

        /// <summary>client.rs: send_update.</summary>
        void SendUpdate() {
            var update = new UpdateHeader {
                // The newest tick an input was simulated for.
                Now = _predictedTick == 0 ? 0 : _predictedTick - 1,
                Ack = _hasConfirmed ? _confirmedTick : NetProtocol.NoWorld,
                Epoch = _epoch,
                Loading = _loading,
                LoadingEpoch = _loading ? _loadingEpoch : (byte)0,
                LoadingHave = _loading ? (ushort)_loadingHave : (ushort)0,
                HasHash = _hasHashReport,
                HashTick = _hashReportTick,
                Hash = _hashReport,
                WantsState = _wantsState,
                WantsInfo = _wantsInfo,
            };
            _hasHashReport = false;
            _wantsState = false;
            // Only the newest changes go (encode_update keeps the last 32).
            int count = Math.Min(_changeCount, NetProtocol.MaxInputChanges);
            int first = _changeCount - count;
            for (int i = 0; i < count; i++) {
                int at = (_changeHead + first + i) % _changeTicks.Length;
                _sendTicks[i] = _changeTicks[at];
                Buffer.BlockCopy(_changeInputs, at * _inputSize, _sendInputs, i * _inputSize, _inputSize);
            }
            Span<byte> packet = Outgoing.Begin();
            Outgoing.Commit(RaceMessages.EncodeUpdate(packet, update, _sendTicks.AsSpan(0, count), _sendInputs.AsSpan(0, count * _inputSize), _inputSize));
            _ticksSinceSend = 0;
            _ackDue = false;
        }

        /// <summary>client.rs: receive_chunk. Collects a complete world state; until the last chunk is in, whatever we have carries on.</summary>
        void ReceiveChunk(StateChunk chunk) {
            _silence = 0f;
            byte current = _loading ? _loadingEpoch : _epoch;
            if (chunk.Epoch != current || !_loading) {
                // Only a transfer started after the one we know of is news.
                if ((sbyte)(byte)(chunk.Epoch - current) <= 0) return;
                StartLoading(chunk.Epoch, chunk.Total);
            }
            if (chunk.Index >= _loadingTotal) return;
            if (!_chunkHave[chunk.Index]) {
                chunk.Data.CopyTo(_loadBuffer.AsSpan(chunk.Index * NetProtocol.StateChunkSize));
                _chunkLength[chunk.Index] = chunk.Data.Length;
                _chunkHave[chunk.Index] = true;
            }
            while (_loadingHave < _loadingTotal && _chunkHave[_loadingHave]) _loadingHave++;
            // Tell the server how far we are, so it sends the rest and nothing twice.
            _ackDue = true;
            if (_loadingHave < _loadingTotal) return;

            _loading = false;
            int length = 0;
            for (int i = 0; i < _loadingTotal; i++) {
                Buffer.BlockCopy(_loadBuffer, i * NetProtocol.StateChunkSize, _loadBuffer, length, _chunkLength[i]);
                length += _chunkLength[i];
            }
            if (_api.Load(_confirmed, _blank, _loadBuffer.AsSpan(0, length))) {
                _hasConfirmed = true;
                _confirmedTick = _api.Tick(_confirmed);
                _stats.ConfirmedTick = _confirmedTick;
                _stats.Snapshots++;
                _epoch = _loadingEpoch;
                _hasHashReport = false;
                _unusablePackets = 0;
                Resynchronise();
            } else {
                // Not a world. The server cannot know; ask it to start over.
                _wantsState = true;
            }
        }

        void StartLoading(byte epoch, int total) {
            _loading = true;
            _loadingEpoch = epoch;
            _loadingTotal = total;
            _loadingHave = 0;
            // Rare: once per transfer, and reused when large enough.
            if (_loadBuffer.Length < total * NetProtocol.StateChunkSize) _loadBuffer = new byte[total * NetProtocol.StateChunkSize];
            if (_chunkHave.Length < total) {
                _chunkHave = new bool[total];
                _chunkLength = new int[total];
            }
            Array.Clear(_chunkHave, 0, total);
        }

        /// <summary>client.rs: receive_events.</summary>
        void ReceiveEvents(in EventsMessage message) {
            _silence = 0f;
            _stats.Packets++;
            while (_changeCount > 0 && _changeTicks[_changeHead] <= message.InputAck) PopChange();

            EventCursor events = message.Events;
            // A keyframe at the start of a packet we are not past yet replaces whatever we have:
            // how the server puts us back on its own world.
            bool behind = !_hasConfirmed || _confirmedTick <= message.From;
            if (behind && events.TryPeek(out NetEvent first) && first.Tick == message.From && first.Kind == NetEventKind.Keyframe) {
                events.TryNext(out _);
                _hasConfirmed = _api.LoadKeyframe(_confirmed, _blank, message.From, first.Payload);
                if (_hasConfirmed) _confirmedTick = message.From;
                _stats.Snapshots++;
            }
            if (!_hasConfirmed) return; // Still waiting for the world.
            if (message.To <= _confirmedTick) return; // Old news: a duplicate, or overtaken.
            if (message.From > _confirmedTick) {
                // It starts after where we are: what happened in between is unknown. The server
                // repeats from what we acknowledge, so this should sort itself out.
                _unusablePackets++;
                if (_unusablePackets >= GapsBeforeAsking) {
                    _unusablePackets = 0;
                    _wantsState = true;
                    _ackDue = true;
                }
                return;
            }
            _unusablePackets = 0;

            // Events from before where we are have been applied already.
            uint start = _confirmedTick;
            while (events.TryPeek(out NetEvent early) && early.Tick < start) events.TryNext(out _);

            // Follow the server: its events at its ticks, nothing else.
            bool hadEvents = false;
            while (_confirmedTick < message.To) {
                uint tick = _confirmedTick;
                while (events.TryPeek(out NetEvent e) && e.Tick == tick) {
                    events.TryNext(out _);
                    hadEvents = true;
                    switch (e.Kind) {
                        case NetEventKind.Input:
                            _api.SetInput(_confirmed, e.Slot, e.Payload);
                            break;
                        case NetEventKind.Leave:
                            _api.SetActive(_confirmed, e.Slot, false);
                            break;
                        case NetEventKind.Join:
                            _api.SetActive(_confirmed, e.Slot, true);
                            _api.SetProfile(_confirmed, e.Slot, e.Payload);
                            break;
                        case NetEventKind.Keyframe:
                            _api.LoadKeyframe(_confirmed, _blank, tick, e.Payload);
                            _stats.Snapshots++;
                            break;
                    }
                }
                long started = Now();
                _api.Step(_confirmed);
                _confirmedTick++;
                Average(ref _stats.ConfirmedStepMicroseconds, ElapsedMicroseconds(started));
                CheckTick(_confirmed, _confirmedTick);
                if (_confirmedTick % NetProtocol.HashInterval == 0) {
                    _hasHashReport = true;
                    _hashReportTick = _confirmedTick;
                    _hashReport = _api.SyncHash(_confirmed);
                }
            }
            // Let the server stop repeating what we now have.
            _ackDue |= hadEvents;
            _stats.ConfirmedTick = _confirmedTick;
            Reconcile(message.Lead);
        }

        /// <summary>client.rs: reconcile. Brings the prediction in line with a confirmed world that has just moved on.</summary>
        void Reconcile(sbyte lead) {
            if (!_hasConfirmed) return;
            uint @base = _confirmedTick;
            uint now = _predictedTick;
            if (!_synced || @base > now || now - @base >= Window) {
                Resynchronise();
                return;
            }

            if (lead != NetProtocol.LeadUnknown) {
                _stats.Lead = lead;
                _stats.RoundTripMs = (float)((float)((float)Math.Max(0, (int)(now - @base) - lead) * NetProtocol.TickDt) * 1000f);
            }
            int at = (int)(@base % Window);
            if (_hashTicks[at] != @base || _hashes[at] != _api.SyncHash(_confirmed)) {
                // The prediction was wrong at this tick: start again from the truth and replay
                // our inputs since. Where each body is drawn now (drawn), to blend from.
                for (int id = 0; id < _current.Length; id++) {
                    _beforePositions[id] = _current[id].Position + _offsets[id];
                    _beforeRotations[id] = _turns[id] * _current[id].Rotation;
                }
                long started = Now();
                _api.Copy(_predicted, _confirmed);
                _predictedTick = @base;
                uint ticks = now - @base;
                if (ticks == 0) {
                    ReadCurrent();
                } else {
                    // Only the last two ticks' poses matter: read them, not every tick's.
                    for (uint tick = @base; tick + 1 < now; tick++) PredictRecorded(InputFor(tick));
                    _api.ReadPoses(_predicted, _previous);
                    PredictRecorded(InputFor(now - 1));
                    ReadCurrent();
                }
                float took = ElapsedMicroseconds(started);
                _stats.Corrections++;
                _stats.ReplayedTicks += ticks;
                _stats.LastReplayTicks = ticks;
                _stats.LastReplayMicroseconds = took;
                _stats.WorstReplayMicroseconds = Math.Max(_stats.WorstReplayMicroseconds, took);
                // Keep drawing each body where it was and let the difference fade.
                float most = _info.MaxBlendedCorrection;
                for (int id = 0; id < _current.Length; id++) {
                    Vector3 jump = _beforePositions[id] - _current[id].Position;
                    bool blend = jump.magnitude <= most;
                    _offsets[id] = blend ? jump : Vector3.zero;
                    _turns[id] = blend ? Normalize(_beforeRotations[id] * Quaternion.Inverse(_current[id].Rotation)) : Quaternion.identity;
                }
                ForgetTeleportedCorrections();
            }
            if (lead != NetProtocol.LeadUnknown) SteerClock(lead);
        }

        /// <summary>The input recorded for a tick, or the current one where none is.</summary>
        ReadOnlySpan<byte> InputFor(uint tick) {
            int at = (int)(tick % Window);
            return _inputTicks[at] == tick ? _inputBytes.AsSpan(at * _inputSize, _inputSize) : (ReadOnlySpan<byte>)_currentInput;
        }

        /// <summary>client.rs: resynchronise. Starts the prediction from the confirmed world.</summary>
        void Resynchronise() {
            if (!_hasConfirmed) return;
            _api.Copy(_predicted, _confirmed);
            _predictedTick = _confirmedTick;
            ReadCurrent();
            _synced = true;
            _stall = 0;
            _accumulator = 0f;
            _timeScale = 1f;
            _changeHead = _changeCount = 0;
            // The server holds our input as the confirmed world has it; anything else is a change.
            _api.GetInput(_confirmed, _slot, _lastSentInput);
            Array.Fill(_hashTicks, uint.MaxValue);
            Array.Clear(_hashes, 0, _hashes.Length);
            // Start a little ahead; the server's lead reports pull us the rest of the way.
            Advance(TargetLead + 2);
            Array.Copy(_current, _previous, _current.Length);
            Array.Clear(_offsets, 0, _offsets.Length);
            Array.Fill(_turns, Quaternion.identity);
            _ackDue = true;
        }

        /// <summary>client.rs: advance. Simulates extra ticks right now, to get further ahead of the server.</summary>
        void Advance(int ticks) {
            for (int i = 0; i < ticks; i++) PredictTick();
            _leadCooldown = 30;
            _ackDue = true;
        }

        /// <summary>client.rs: steer_clock. Small errors by running the clock slightly fast or slow, large ones by jumping.</summary>
        void SteerClock(int lead) {
            int error = lead - TargetLead;
            if (_leadCooldown == 0 && error <= -3) {
                Advance(Math.Min(-error, 30));
                _timeScale = 1f;
            } else if (_leadCooldown == 0 && error >= 6) {
                _stall = (uint)Math.Min(error, 30);
                _leadCooldown = 30 + _stall;
                _timeScale = 1f;
            } else {
                _timeScale = Math.Clamp((float)(1f - (float)(0.01f * error)), 0.95f, 1.05f);
            }
        }

        /// <summary>A body the last step placed is drawn where it is now, with no correction blended into it.</summary>
        void ForgetTeleportedCorrections() {
            for (int id = 0; id < _current.Length; id++) {
                if (!_current[id].Has(NetworkPoseFlags.Teleported)) continue;
                _offsets[id] = Vector3.zero;
                _turns[id] = Quaternion.identity;
            }
        }

        void PushChange(uint tick, ReadOnlySpan<byte> input) {
            if (_changeCount == _changeTicks.Length) GrowChanges();
            int at = (_changeHead + _changeCount) % _changeTicks.Length;
            _changeTicks[at] = tick;
            input.CopyTo(_changeInputs.AsSpan(at * _inputSize, _inputSize));
            _changeCount++;
        }

        void PopChange() {
            _changeHead = (_changeHead + 1) % _changeTicks.Length;
            _changeCount--;
        }

        void GrowChanges() {
            var ticks = new uint[_changeTicks.Length * 2];
            var inputs = new byte[ticks.Length * _inputSize];
            for (int i = 0; i < _changeCount; i++) {
                int at = (_changeHead + i) % _changeTicks.Length;
                ticks[i] = _changeTicks[at];
                Buffer.BlockCopy(_changeInputs, at * _inputSize, inputs, i * _inputSize, _inputSize);
            }
            _changeTicks = ticks;
            _changeInputs = inputs;
            _changeHead = 0;
        }

        static Quaternion Normalize(Quaternion q) {
            q.Normalize();
            return q;
        }

        static uint PopCount(uint value) {
            uint count = 0;
            for (; value != 0; value &= value - 1) count++;
            return count;
        }

        long Now() => Clock?.Invoke() ?? 0;

        /// <summary>Microseconds since <paramref name="started"/>, a value of <see cref="Now"/>.</summary>
        float ElapsedMicroseconds(long started) {
            if (Clock == null) return 0f;
            long elapsed = Math.Max(0, Now() - started);
            return (float)(elapsed * (1_000_000.0 / Stopwatch.Frequency));
        }

        /// <summary>Moves a running average a little towards a new sample.</summary>
        static void Average(ref float value, float sample) {
            value = value == 0f ? sample : (float)(value + (float)((float)(sample - value) * 0.05f));
        }

        /// <summary>The cached tick agrees with the world's (Editor only).</summary>
        [Conditional("UNITY_EDITOR")]
        void CheckTick(IntPtr world, uint tick) => UnityEngine.Debug.Assert(_api.Tick(world) == tick);
    }
}
