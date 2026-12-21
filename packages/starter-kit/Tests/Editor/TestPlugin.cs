using System;
using System.Runtime.InteropServices;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Acurati.StarterKit.Tests {
    /// <summary>
    /// The test world of <c>lsk_test</c> (<c>server/testplugin</c>): the demo's arena, identical in
    /// every byte and hash, that flags some bodies as teleported. Game data
    /// <c>[period, fingerprint_offset]</c>: a body is flagged on ticks where
    /// <c>(tick + id) % period == 0</c>; the offset changes the fingerprint.
    /// </summary>
    sealed class LsktWorldApi : INativeWorldApi {
        const string Library = TestNative.Library;
        [NoAutoStaticsCleanup] // Stateless.
        public static readonly LsktWorldApi Instance = new();

        public uint Abi() => lskt_world_abi();
        public IntPtr Create(ReadOnlySpan<byte> gameData) => lskt_world_new(ref MemoryMarshal.GetReference(gameData), (uint)gameData.Length);
        public void Free(IntPtr world) => lskt_world_free(world);
        public void Info(IntPtr world, out NativeWorldInfo info) {
            info = default;
            lskt_world_info(world, ref info);
        }
        public IntPtr Clone(IntPtr source) => lskt_world_clone(source);
        public void Copy(IntPtr destination, IntPtr source) => lskt_world_copy(destination, source);
        public bool Load(IntPtr destination, IntPtr basis, ReadOnlySpan<byte> state) =>
            lskt_world_load(destination, basis, ref MemoryMarshal.GetReference(state), (uint)state.Length) != 0;
        public int Save(IntPtr world, Span<byte> buffer) => (int)lskt_world_save(world, ref MemoryMarshal.GetReference(buffer), (uint)buffer.Length);
        public bool LoadKeyframe(IntPtr destination, IntPtr basis, uint tick, ReadOnlySpan<byte> keyframe) =>
            lskt_world_load_keyframe(destination, basis, tick, ref MemoryMarshal.GetReference(keyframe), (uint)keyframe.Length) != 0;
        public uint Tick(IntPtr world) => lskt_world_tick(world);
        public uint SyncHash(IntPtr world) => lskt_world_sync_hash(world);
        public uint ActiveMask(IntPtr world) => lskt_world_active_mask(world);
        public void SetActive(IntPtr world, int slot, bool active) => lskt_world_set_active(world, (uint)slot, active ? 1u : 0u);
        public void SetProfile(IntPtr world, int slot, ReadOnlySpan<byte> profile) =>
            lskt_world_set_profile(world, (uint)slot, ref MemoryMarshal.GetReference(profile), (uint)profile.Length);
        public void SetInput(IntPtr world, int slot, ReadOnlySpan<byte> input) => lskt_world_set_input(world, (uint)slot, ref MemoryMarshal.GetReference(input), (uint)input.Length);
        public void GetInput(IntPtr world, int slot, Span<byte> input) => lskt_world_get_input(world, (uint)slot, ref MemoryMarshal.GetReference(input), (uint)input.Length);
        public void Step(IntPtr world) => lskt_world_step(world);
        public uint Predict(IntPtr world, int slot, ReadOnlySpan<byte> input) => lskt_world_predict(world, (uint)slot, ref MemoryMarshal.GetReference(input), (uint)input.Length);
        public int ReadPoses(IntPtr world, Span<NetworkPose> poses) => (int)lskt_world_read_poses(world, ref MemoryMarshal.GetReference(poses), (uint)poses.Length);
        public uint AwakeCount(IntPtr world) => lskt_world_awake_count(world);

        [DllImport(Library)] static extern uint lskt_world_abi();
        [DllImport(Library)] static extern IntPtr lskt_world_new(ref byte data, uint length);
        [DllImport(Library)] static extern void lskt_world_free(IntPtr world);
        [DllImport(Library)] static extern void lskt_world_info(IntPtr world, ref NativeWorldInfo info);
        [DllImport(Library)] static extern IntPtr lskt_world_clone(IntPtr source);
        [DllImport(Library)] static extern void lskt_world_copy(IntPtr destination, IntPtr source);
        [DllImport(Library)] static extern uint lskt_world_load(IntPtr destination, IntPtr basis, ref byte bytes, uint length);
        [DllImport(Library)] static extern uint lskt_world_save(IntPtr world, ref byte buffer, uint capacity);
        [DllImport(Library)] static extern uint lskt_world_load_keyframe(IntPtr destination, IntPtr basis, uint tick, ref byte bytes, uint length);
        [DllImport(Library)] static extern uint lskt_world_tick(IntPtr world);
        [DllImport(Library)] static extern uint lskt_world_sync_hash(IntPtr world);
        [DllImport(Library)] static extern uint lskt_world_active_mask(IntPtr world);
        [DllImport(Library)] static extern void lskt_world_set_active(IntPtr world, uint slot, uint active);
        [DllImport(Library)] static extern void lskt_world_set_profile(IntPtr world, uint slot, ref byte bytes, uint length);
        [DllImport(Library)] static extern void lskt_world_set_input(IntPtr world, uint slot, ref byte input, uint length);
        [DllImport(Library)] static extern void lskt_world_get_input(IntPtr world, uint slot, ref byte input, uint length);
        [DllImport(Library)] static extern void lskt_world_step(IntPtr world);
        [DllImport(Library)] static extern uint lskt_world_predict(IntPtr world, uint slot, ref byte input, uint length);
        [DllImport(Library)] static extern uint lskt_world_read_poses(IntPtr world, ref NetworkPose poses, uint capacity);
        [DllImport(Library)] static extern uint lskt_world_awake_count(IntPtr world);
    }

    /// <summary>What a test reads of a server's world. Matches <c>LskTestServerState</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct TestServerState {
        public uint Tick, SyncHash, Players, ActiveMask, Transfers, Keyframes, Desyncs;
    }

    /// <summary>The Rust client's counters, as compared with <see cref="NetworkStats"/>. Matches <c>LskStats</c> of the test plugin.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct TestClientStats {
        public uint Tick, ConfirmedTick, Packets, Snapshots, Corrections, ReplayedTicks;
        public int Lead;
        public float RoundTripMs, TimeScale;
        public uint AwakeBodies, Players, PendingInputs, LoadingHave, LoadingTotal, LastReplayTicks;
    }

    /// <summary>The C interface of <c>lsk_test</c>: the real server, and the reference Rust clients.</summary>
    static class TestNative {
        public const string Library = "lsk_test";

        [DllImport(Library)] public static extern IntPtr lsk_test_server_new(uint maxPlayers, ref byte data, uint length);
        [DllImport(Library)] public static extern IntPtr lsk_test_rooms_new(ulong seed, uint countdownTicks, uint raceTicks);
        [DllImport(Library)] public static extern void lsk_test_server_free(IntPtr server);
        [DllImport(Library)] public static extern void lsk_test_server_receive(IntPtr server, uint peer, uint verified, ref byte data, uint length);
        [DllImport(Library)] public static extern void lsk_test_server_tick(IntPtr server);
        [DllImport(Library)] public static extern uint lsk_test_server_poll(IntPtr server, out uint peer, ref byte buffer, uint capacity);
        [DllImport(Library)] public static extern void lsk_test_server_disconnect(IntPtr server, uint peer);
        [DllImport(Library)] public static extern void lsk_test_server_request_keyframe(IntPtr server);
        [DllImport(Library)] public static extern void lsk_test_server_set_keyframe_interval(IntPtr server, uint ticks);
        [DllImport(Library)] public static extern void lsk_test_server_set_tick_cost(IntPtr server, uint microseconds);
        [DllImport(Library)] public static extern void lsk_test_server_set_description(IntPtr server, ref byte text, uint length);
        [DllImport(Library)] public static extern uint lsk_test_server_state(IntPtr server, uint room, out TestServerState state);
        [DllImport(Library)] public static extern uint lsk_test_server_pose(IntPtr server, uint room, uint id, out Vector3 position, out Quaternion rotation);
        [DllImport(Library)] public static extern uint lsk_test_room_numbers(IntPtr server, ref uint numbers, uint capacity);

        [DllImport(Library)] public static extern IntPtr lsk_test_client_new(ref byte data, uint length);
        [DllImport(Library)] public static extern void lsk_test_client_free(IntPtr client);
        [DllImport(Library)] public static extern void lsk_test_client_connect(IntPtr client, uint nonce);
        [DllImport(Library)] public static extern void lsk_test_client_disconnect(IntPtr client);
        [DllImport(Library)] public static extern void lsk_test_client_set_input(IntPtr client, ref byte input);
        [DllImport(Library)] public static extern void lsk_test_client_set_profile(IntPtr client, ref byte profile, uint length);
        [DllImport(Library)] public static extern void lsk_test_client_set_wants_info(IntPtr client, uint wants);
        [DllImport(Library)] public static extern uint lsk_test_client_update(IntPtr client, float deltaTime);
        [DllImport(Library)] public static extern void lsk_test_client_receive(IntPtr client, ref byte data, uint length);
        [DllImport(Library)] public static extern uint lsk_test_client_poll_send(IntPtr client, ref byte buffer, uint capacity);
        [DllImport(Library)] public static extern uint lsk_test_client_state(IntPtr client);
        [DllImport(Library)] public static extern uint lsk_test_client_slot(IntPtr client);
        [DllImport(Library)] public static extern void lsk_test_client_stats(IntPtr client, out TestClientStats stats);
        [DllImport(Library)] public static extern uint lsk_test_client_confirmed(IntPtr client, out uint tick, out uint hash);
        [DllImport(Library)] public static extern void lsk_test_client_predicted(IntPtr client, out uint tick, out uint hash);
        [DllImport(Library)] public static extern void lsk_test_client_corrupt_confirmed(IntPtr client, uint slot, ref byte input);
        [DllImport(Library)] public static extern void lsk_test_client_view_pose(IntPtr client, uint id, out Vector3 position, out Quaternion rotation);
        [DllImport(Library)] public static extern float lsk_test_client_view_fraction(IntPtr client);
        [DllImport(Library)] public static extern void lsk_test_client_predicted_pose(IntPtr client, uint id, out Vector3 position, out Quaternion rotation);

        [DllImport(Library)] public static extern IntPtr lsk_test_lobby_new(ulong seed);
        [DllImport(Library)] public static extern void lsk_test_lobby_free(IntPtr lobby);
        [DllImport(Library)] public static extern void lsk_test_lobby_start_seq(IntPtr lobby, ushort seq);
        [DllImport(Library)] public static extern void lsk_test_lobby_create(IntPtr lobby, uint isPublic, byte max, ref byte settings, uint settingsLength, ref byte profile, uint profileLength, ref byte member, uint memberLength);
        [DllImport(Library)] public static extern void lsk_test_lobby_join(IntPtr lobby, uint number, ref byte profile, uint profileLength, ref byte member, uint memberLength);
        [DllImport(Library)] public static extern void lsk_test_lobby_leave(IntPtr lobby);
        [DllImport(Library)] public static extern uint lsk_test_lobby_farewell(IntPtr lobby, ref byte buffer, uint capacity);
        [DllImport(Library)] public static extern void lsk_test_lobby_set_ready(IntPtr lobby, uint ready);
        [DllImport(Library)] public static extern void lsk_test_lobby_set_profile(IntPtr lobby, ref byte profile, uint length);
        [DllImport(Library)] public static extern void lsk_test_lobby_set_member_bytes(IntPtr lobby, ref byte member, uint length);
        [DllImport(Library)] public static extern void lsk_test_lobby_set_settings(IntPtr lobby, uint isPublic, byte max, ref byte settings, uint length);
        [DllImport(Library)] public static extern void lsk_test_lobby_kick(IntPtr lobby, byte member);
        [DllImport(Library)] public static extern void lsk_test_lobby_request_list(IntPtr lobby, ushort page);
        [DllImport(Library)] public static extern void lsk_test_lobby_stop_list(IntPtr lobby);
        [DllImport(Library)] public static extern void lsk_test_lobby_request_catalog(IntPtr lobby);
        [DllImport(Library)] public static extern uint lsk_test_lobby_receive(IntPtr lobby, ref byte data, uint length);
        [DllImport(Library)] public static extern void lsk_test_lobby_update(IntPtr lobby, float deltaTime);
        [DllImport(Library)] public static extern uint lsk_test_lobby_poll_send(IntPtr lobby, ref byte buffer, uint capacity);
        [DllImport(Library)] public static extern uint lsk_test_lobby_state(IntPtr lobby);
        [DllImport(Library)] public static extern uint lsk_test_lobby_nonce(IntPtr lobby);
        [DllImport(Library)] public static extern uint lsk_test_lobby_pending(IntPtr lobby);
        [DllImport(Library)] public static extern void lsk_test_lobby_denied(IntPtr lobby, out byte reason, out byte retry);
        [DllImport(Library)] public static extern uint lsk_test_lobby_room(IntPtr lobby, out ushort revision, out byte phase, out byte raceNo, out byte you, out uint countdownShown, out uint memberCount);
        [DllImport(Library)] public static extern uint lsk_test_lobby_room_bytes(IntPtr lobby, ref byte buffer, uint capacity);
        [DllImport(Library)] public static extern uint lsk_test_lobby_list_bytes(IntPtr lobby, ref byte buffer, uint capacity);
        [DllImport(Library)] public static extern uint lsk_test_lobby_catalog(IntPtr lobby, ref byte buffer, uint capacity);

        public static ref byte Ref(ReadOnlySpan<byte> span) => ref MemoryMarshal.GetReference(span);
        public static ref byte Ref(Span<byte> span) => ref MemoryMarshal.GetReference(span);
    }

    /// <summary>A server of <c>lsk_test</c>: one world, or rooms. Peers are numbers.</summary>
    sealed class TestServer : IDisposable {
        public IntPtr Handle { get; private set; }
        readonly byte[] _poll = new byte[NetworkLink.UdpReceiveBuffer];

        TestServer(IntPtr handle) => Handle = handle;

        /// <summary>A one-world server of the test world made from <paramref name="data"/>.</summary>
        public static TestServer OneWorld(int maxPlayers = NetProtocol.MaxPlayers, byte[] data = null) {
            data ??= Array.Empty<byte>();
            return new TestServer(TestNative.lsk_test_server_new((uint)maxPlayers, ref TestNative.Ref(data), (uint)data.Length));
        }

        /// <summary>A room server; its rooms count down <paramref name="countdownTicks"/> once all are ready, and races last <paramref name="raceTicks"/>.</summary>
        public static TestServer Rooms(ulong seed, uint countdownTicks, uint raceTicks) =>
            new(TestNative.lsk_test_rooms_new(seed, countdownTicks, raceTicks));

        public void Receive(uint peer, ReadOnlySpan<byte> data, bool verified = false) =>
            TestNative.lsk_test_server_receive(Handle, peer, verified ? 1u : 0u, ref TestNative.Ref(data), (uint)data.Length);

        public void Tick() => TestNative.lsk_test_server_tick(Handle);

        /// <summary>The next datagram the server sent; the span is valid until the next call.</summary>
        public bool TryPoll(out uint peer, out ReadOnlySpan<byte> datagram) {
            uint length = TestNative.lsk_test_server_poll(Handle, out peer, ref _poll[0], (uint)_poll.Length);
            datagram = new ReadOnlySpan<byte>(_poll, 0, (int)length);
            return length > 0;
        }

        public void Disconnect(uint peer) => TestNative.lsk_test_server_disconnect(Handle, peer);
        public void RequestKeyframe() => TestNative.lsk_test_server_request_keyframe(Handle);
        public void SetKeyframeInterval(uint ticks) => TestNative.lsk_test_server_set_keyframe_interval(Handle, ticks);
        public void SetTickCost(uint microseconds) => TestNative.lsk_test_server_set_tick_cost(Handle, microseconds);
        public void SetDescription(ReadOnlySpan<byte> text) => TestNative.lsk_test_server_set_description(Handle, ref TestNative.Ref(text), (uint)text.Length);

        /// <summary>The one world (room 0) or a room's race; false when there is none.</summary>
        public bool TryState(uint room, out TestServerState state) => TestNative.lsk_test_server_state(Handle, room, out state) != 0;

        public TestServerState State(uint room = 0) {
            if (!TryState(room, out TestServerState state)) throw new InvalidOperationException($"no world for room {room}");
            return state;
        }

        /// <summary>A body's pose in the server's world; true when the body counts in a comparison of drawn worlds.</summary>
        public bool Pose(uint room, int id, out Vector3 position, out Quaternion rotation) =>
            TestNative.lsk_test_server_pose(Handle, room, (uint)id, out position, out rotation) != 0;

        public uint[] RoomNumbers() {
            var numbers = new uint[256];
            uint count = TestNative.lsk_test_room_numbers(Handle, ref numbers[0], (uint)numbers.Length);
            Array.Resize(ref numbers, (int)Math.Min(count, (uint)numbers.Length));
            return numbers;
        }

        public void Dispose() {
            if (Handle == IntPtr.Zero) return;
            TestNative.lsk_test_server_free(Handle);
            Handle = IntPtr.Zero;
        }
    }

    /// <summary>The reference race client (Rust's <c>ClientCore</c> over the test world, measuring no time).</summary>
    sealed class RustRaceClient : IDisposable {
        public IntPtr Handle { get; private set; }

        public RustRaceClient(byte[] data = null) {
            data ??= Array.Empty<byte>();
            Handle = TestNative.lsk_test_client_new(ref TestNative.Ref(data), (uint)data.Length);
        }

        public void Connect(uint nonce) => TestNative.lsk_test_client_connect(Handle, nonce);
        public void Disconnect() => TestNative.lsk_test_client_disconnect(Handle);
        public void SetInput(ReadOnlySpan<byte> input) => TestNative.lsk_test_client_set_input(Handle, ref TestNative.Ref(input));
        public void SetProfile(ReadOnlySpan<byte> profile) => TestNative.lsk_test_client_set_profile(Handle, ref TestNative.Ref(profile), (uint)profile.Length);
        public bool WantsServerInfo { set => TestNative.lsk_test_client_set_wants_info(Handle, value ? 1u : 0u); }
        public int Update(float deltaTime) => (int)TestNative.lsk_test_client_update(Handle, deltaTime);
        public void Receive(ReadOnlySpan<byte> data) => TestNative.lsk_test_client_receive(Handle, ref TestNative.Ref(data), (uint)data.Length);
        public int PollSend(byte[] buffer) => (int)TestNative.lsk_test_client_poll_send(Handle, ref buffer[0], (uint)buffer.Length);
        public NetworkState State => (NetworkState)TestNative.lsk_test_client_state(Handle);
        public int Slot => (int)TestNative.lsk_test_client_slot(Handle);

        public TestClientStats Stats {
            get {
                TestNative.lsk_test_client_stats(Handle, out TestClientStats stats);
                return stats;
            }
        }

        public bool Confirmed(out uint tick, out uint hash) => TestNative.lsk_test_client_confirmed(Handle, out tick, out hash) != 0;
        public void Predicted(out uint tick, out uint hash) => TestNative.lsk_test_client_predicted(Handle, out tick, out hash);
        public void CorruptConfirmed(int slot, ReadOnlySpan<byte> input) => TestNative.lsk_test_client_corrupt_confirmed(Handle, (uint)slot, ref TestNative.Ref(input));
        public void ViewPose(int id, out Vector3 position, out Quaternion rotation) => TestNative.lsk_test_client_view_pose(Handle, (uint)id, out position, out rotation);
        public float ViewFraction => TestNative.lsk_test_client_view_fraction(Handle);
        public void PredictedPose(int id, out Vector3 position, out Quaternion rotation) => TestNative.lsk_test_client_predicted_pose(Handle, (uint)id, out position, out rotation);

        public void Dispose() {
            if (Handle == IntPtr.Zero) return;
            TestNative.lsk_test_client_free(Handle);
            Handle = IntPtr.Zero;
        }
    }

    /// <summary>The reference lobby client (Rust's <c>LobbyClient</c>).</summary>
    sealed class RustLobbyClient : IDisposable {
        public IntPtr Handle { get; private set; }

        public RustLobbyClient(ulong seed) => Handle = TestNative.lsk_test_lobby_new(seed);

        public void StartSeq(ushort seq) => TestNative.lsk_test_lobby_start_seq(Handle, seq);

        public void Create(bool isPublic, byte max, ReadOnlySpan<byte> settings, ReadOnlySpan<byte> profile, ReadOnlySpan<byte> member) =>
            TestNative.lsk_test_lobby_create(Handle, isPublic ? 1u : 0u, max, ref TestNative.Ref(settings), (uint)settings.Length,
                ref TestNative.Ref(profile), (uint)profile.Length, ref TestNative.Ref(member), (uint)member.Length);

        public void Join(uint number, ReadOnlySpan<byte> profile, ReadOnlySpan<byte> member) =>
            TestNative.lsk_test_lobby_join(Handle, number, ref TestNative.Ref(profile), (uint)profile.Length, ref TestNative.Ref(member), (uint)member.Length);

        public void Leave() => TestNative.lsk_test_lobby_leave(Handle);
        public int Farewell(byte[] buffer) => (int)TestNative.lsk_test_lobby_farewell(Handle, ref buffer[0], (uint)buffer.Length);
        public void SetReady(bool ready) => TestNative.lsk_test_lobby_set_ready(Handle, ready ? 1u : 0u);
        public void SetProfile(ReadOnlySpan<byte> profile) => TestNative.lsk_test_lobby_set_profile(Handle, ref TestNative.Ref(profile), (uint)profile.Length);
        public void SetMemberBytes(ReadOnlySpan<byte> member) => TestNative.lsk_test_lobby_set_member_bytes(Handle, ref TestNative.Ref(member), (uint)member.Length);
        public void SetSettings(bool isPublic, byte max, ReadOnlySpan<byte> settings) =>
            TestNative.lsk_test_lobby_set_settings(Handle, isPublic ? 1u : 0u, max, ref TestNative.Ref(settings), (uint)settings.Length);
        public void Kick(byte member) => TestNative.lsk_test_lobby_kick(Handle, member);
        public void RequestList(ushort page) => TestNative.lsk_test_lobby_request_list(Handle, page);
        public void StopList() => TestNative.lsk_test_lobby_stop_list(Handle);
        public void RequestCatalog() => TestNative.lsk_test_lobby_request_catalog(Handle);
        public bool Receive(ReadOnlySpan<byte> data) => TestNative.lsk_test_lobby_receive(Handle, ref TestNative.Ref(data), (uint)data.Length) != 0;
        public void Update(float deltaTime) => TestNative.lsk_test_lobby_update(Handle, deltaTime);
        public int PollSend(byte[] buffer) => (int)TestNative.lsk_test_lobby_poll_send(Handle, ref buffer[0], (uint)buffer.Length);
        public LobbyState State => (LobbyState)TestNative.lsk_test_lobby_state(Handle);
        public uint Nonce => TestNative.lsk_test_lobby_nonce(Handle);
        public int Pending => (int)TestNative.lsk_test_lobby_pending(Handle);

        public (byte reason, byte retry) Denied {
            get {
                TestNative.lsk_test_lobby_denied(Handle, out byte reason, out byte retry);
                return (reason, retry);
            }
        }

        public bool Room(out ushort revision, out byte phase, out byte raceNo, out byte you, out uint countdownShown, out uint memberCount) =>
            TestNative.lsk_test_lobby_room(Handle, out revision, out phase, out raceNo, out you, out countdownShown, out memberCount) != 0;

        public byte[] RoomBytes() => Read(TestNative.lsk_test_lobby_room_bytes);
        public byte[] ListBytes() => Read(TestNative.lsk_test_lobby_list_bytes);

        /// <summary>The catalogue held; null when there is none.</summary>
        public byte[] Catalog() {
            var buffer = new byte[NetProtocol.MaxDatagram];
            uint length = TestNative.lsk_test_lobby_catalog(Handle, ref buffer[0], (uint)buffer.Length);
            if (length == uint.MaxValue) return null;
            Array.Resize(ref buffer, (int)length);
            return buffer;
        }

        delegate uint Reader(IntPtr lobby, ref byte buffer, uint capacity);

        byte[] Read(Reader read) {
            var buffer = new byte[NetProtocol.MaxDatagram];
            uint length = read(Handle, ref buffer[0], (uint)buffer.Length);
            Array.Resize(ref buffer, (int)length);
            return buffer;
        }

        public void Dispose() {
            if (Handle == IntPtr.Zero) return;
            TestNative.lsk_test_lobby_free(Handle);
            Handle = IntPtr.Zero;
        }
    }
}
