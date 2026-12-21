using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Acurati.StarterKit.Tests {
    /// <summary>The seeded generator of <c>loopback.rs</c>, so a run here draws exactly what one there does.</summary>
    sealed class HarnessRng {
        ulong _state;

        public HarnessRng(ulong seed) => _state = seed;

        /// <summary>0 to 1, from the top 24 bits.</summary>
        public float Next() {
            _state ^= _state << 13;
            _state ^= _state >> 7;
            _state ^= _state << 17;
            return (float)(_state >> 40) / 16777216f;
        }
    }

    /// <summary>A simulated network: one-way delay in ticks and how much it varies (any variation reorders), loss and duplication.</summary>
    sealed class LinkConditions {
        public uint Delay, Jitter;
        public float Loss, Duplication;

        public static LinkConditions Clean(uint delay) => new() { Delay = delay };
    }

    /// <summary>A client the harness drives: the C# <see cref="RaceClient"/>, or the Rust reference.</summary>
    abstract class HarnessClient : IDisposable {
        public abstract void Receive(ReadOnlySpan<byte> datagram);
        public abstract void SetInput(ReadOnlySpan<byte> input);
        public abstract int Update(float deltaTime);
        /// <summary>The next datagram it sends, copied into <paramref name="buffer"/>; 0 when none.</summary>
        public abstract int PollSend(byte[] buffer);
        public abstract NetworkState State { get; }
        public abstract int Slot { get; }
        /// <summary>The confirmed world's tick and hash; false when there is none.</summary>
        public abstract bool Confirmed(out uint tick, out uint hash);
        public abstract void Predicted(out uint tick, out uint hash);
        /// <summary>A body's pose in the predicted world (not the view pose).</summary>
        public abstract void PredictedPose(int id, out Vector3 position);
        /// <summary>Bodies of its world.</summary>
        public abstract int BodyCount { get; }
        public abstract void Dispose();
    }

    sealed class CSharpClient : HarnessClient {
        public readonly RaceClient Race;
        public readonly INativeWorldApi Api;
        readonly NetworkPose[] _poses;

        public CSharpClient(INativeWorldApi api, byte[] data = null) {
            Api = api;
            Race = new RaceClient(api, data ?? Array.Empty<byte>()) { Clock = null };
            _poses = new NetworkPose[Race.BodyCount];
        }

        public override void Receive(ReadOnlySpan<byte> datagram) => Race.Receive(datagram);
        public override void SetInput(ReadOnlySpan<byte> input) => Race.SetInput(input);
        public override int Update(float deltaTime) => Race.Update(deltaTime);

        public override int PollSend(byte[] buffer) {
            if (!Race.Outgoing.TryDequeue(out byte[] data, out int length)) return 0;
            Buffer.BlockCopy(data, 0, buffer, 0, length);
            return length;
        }

        public override NetworkState State => Race.State;
        public override int Slot => Race.Slot;
        public override int BodyCount => Race.BodyCount;

        public override bool Confirmed(out uint tick, out uint hash) {
            IntPtr world = Race.ConfirmedWorld;
            tick = hash = 0;
            if (world == IntPtr.Zero) return false;
            tick = Api.Tick(world);
            hash = Api.SyncHash(world);
            return true;
        }

        public override void Predicted(out uint tick, out uint hash) {
            tick = Api.Tick(Race.PredictedWorld);
            hash = Api.SyncHash(Race.PredictedWorld);
        }

        public override void PredictedPose(int id, out Vector3 position) {
            Api.ReadPoses(Race.PredictedWorld, _poses);
            position = _poses[id].Position;
        }

        public override void Dispose() => Race.Dispose();
    }

    sealed class RustClient : HarnessClient {
        public readonly RustRaceClient Race;
        readonly int _bodies;

        public RustClient(byte[] data = null) {
            Race = new RustRaceClient(data);
            using var world = new NativeWorld(LsktWorldApi.Instance, data ?? Array.Empty<byte>());
            _bodies = (int)world.Info.BodyCount;
        }

        public override void Receive(ReadOnlySpan<byte> datagram) => Race.Receive(datagram);
        public override void SetInput(ReadOnlySpan<byte> input) => Race.SetInput(input);
        public override int Update(float deltaTime) => Race.Update(deltaTime);
        public override int PollSend(byte[] buffer) => Race.PollSend(buffer);
        public override NetworkState State => Race.State;
        public override int Slot => Race.Slot;
        public override int BodyCount => _bodies;
        public override bool Confirmed(out uint tick, out uint hash) => Race.Confirmed(out tick, out hash);
        public override void Predicted(out uint tick, out uint hash) => Race.Predicted(out tick, out hash);
        public override void PredictedPose(int id, out Vector3 position) => Race.PredictedPose(id, out position, out _);
        public override void Dispose() => Race.Dispose();
    }

    /// <summary>
    /// A server and clients in one process, joined by a simulated network: the C# port of
    /// <c>loopback.rs</c>'s <c>Harness</c>, drawing the same random numbers in the same order. One
    /// <see cref="Step"/> is one tick of real time for everybody, in three phases so that a test can
    /// watch the clients' part alone (<see cref="ClientPhase"/>, which allocates nothing).
    /// </summary>
    sealed class NetworkHarness : IDisposable {
        const int MaxSendsPerFrame = 64;

        public readonly TestServer Server;
        public readonly List<HarnessClient> Clients = new();
        public LinkConditions Link;
        readonly HarnessRng _rng = new(0x9E37_79B9_7F4A_7C15);
        readonly Func<HarnessClient> _make;
        public uint Now;
        /// <summary>The time each client is updated with; 1/60 by default.</summary>
        public Func<uint, float> FrameTime = _ => NetProtocol.TickDt;
        /// <summary>Datagrams to drop before the network sees them (no random number is drawn for them): (client, bytes).</summary>
        public Func<int, byte[], bool> DropUp, DropDown;

        readonly List<(uint at, int peer, byte[] bytes)> _toServer = new();
        readonly List<(uint at, int peer, byte[] bytes)> _toClient = new();
        readonly List<List<byte[]>> _due = new();
        readonly byte[][] _sends = new byte[MaxSendsPerFrame][];
        readonly int[] _sendClient = new int[MaxSendsPerFrame];
        readonly int[] _sendLength = new int[MaxSendsPerFrame];
        int _sendCount;

        public long BytesDown, BytesUp, PacketsDown, PacketsUp;
        public readonly Dictionary<int, long> BytesTo = new();
        /// <summary>The server's hash at every tick, to check clients against.</summary>
        public readonly Dictionary<uint, uint> Truth = new();

        public NetworkHarness(TestServer server, LinkConditions link, Func<HarnessClient> make) {
            Server = server;
            Link = link;
            _make = make;
            for (int i = 0; i < MaxSendsPerFrame; i++) _sends[i] = new byte[NetProtocol.MaxDatagram];
        }

        /// <summary>A harness of C# clients over the demo's world against a one-world server.</summary>
        public static NetworkHarness OfCSharp(int clients, LinkConditions link, INativeWorldApi api = null, int maxPlayers = NetProtocol.MaxPlayers) {
            api ??= LskWorldApi.Instance;
            var harness = new NetworkHarness(TestServer.OneWorld(maxPlayers), link, () => new CSharpClient(api));
            for (int i = 0; i < clients; i++) harness.Join();
            return harness;
        }

        /// <summary>A new client, connecting with nonce 1000 plus its index, as in <c>loopback.rs</c>.</summary>
        public int Join(HarnessClient client = null) {
            client ??= _make();
            switch (client) {
                case CSharpClient c: c.Race.Connect(1000 + (uint)Clients.Count); break;
                case RustClient r: r.Race.Connect(1000 + (uint)Clients.Count); break;
            }
            Clients.Add(client);
            _due.Add(new List<byte[]>());
            return Clients.Count - 1;
        }

        /// <summary>The clients vanish without a word, and what was on its way to them with them.</summary>
        public void RemoveAllClients() {
            foreach (HarnessClient client in Clients) client?.Dispose();
            Clients.Clear();
            _due.Clear();
            _toClient.Clear();
        }

        /// <summary>Delivers <paramref name="datagram"/> to a client this tick, before its update, past the network.</summary>
        public void Inject(int client, byte[] datagram) => _due[client].Add(datagram);

        /// <summary>Arrival ticks for one datagram: none if it is lost, two if it is duplicated.</summary>
        void Arrivals(List<(uint, int, byte[])> into, int peer, byte[] bytes) {
            if (_rng.Next() < Link.Loss) return;
            int copies = _rng.Next() < Link.Duplication ? 2 : 1;
            for (int i = 0; i < copies; i++) {
                uint jitter = (uint)(float)(_rng.Next() * (float)(Link.Jitter + 1));
                into.Add((Now + Link.Delay + Math.Min(jitter, Link.Jitter), peer, bytes));
            }
        }

        /// <summary>One tick of real time for everybody: the input of each client is <paramref name="input"/>(client, tick).</summary>
        public void Step(Func<int, uint, byte[]> input) {
            ServerPhase();
            ClientPhase(input);
            NetworkPhase();
        }

        public void Run(int ticks, Func<int, uint, byte[]> input) {
            for (int i = 0; i < ticks; i++) Step(input);
        }

        /// <summary>The server takes what has arrived and ticks; what it sends goes on the network; what is due reaches the clients' inboxes.</summary>
        public void ServerPhase() {
            Now++;
            for (int i = 0; i < _toServer.Count;) {
                (uint at, int peer, byte[] bytes) = _toServer[i];
                if (at > Now) {
                    i++;
                    continue;
                }
                _toServer.RemoveAt(i);
                Server.Receive((uint)peer, bytes);
            }
            Server.Tick();
            // A room server has no world of its own (room 0).
            if (Server.TryState(0, out TestServerState state)) Truth[state.Tick] = state.SyncHash;
            while (Server.TryPoll(out uint to, out ReadOnlySpan<byte> datagram)) {
                byte[] bytes = datagram.ToArray();
                BytesDown += bytes.Length;
                BytesTo.TryGetValue((int)to, out long sent);
                BytesTo[(int)to] = sent + bytes.Length;
                PacketsDown++;
                if (DropDown != null && DropDown((int)to, bytes)) continue;
                Arrivals(_toClient, (int)to, bytes);
            }
            for (int i = 0; i < _toClient.Count;) {
                (uint at, int peer, byte[] bytes) = _toClient[i];
                if (at > Now) {
                    i++;
                    continue;
                }
                _toClient.RemoveAt(i);
                // A client the test has taken away gets nothing.
                if (peer < Clients.Count && Clients[peer] != null) _due[peer].Add(bytes);
            }
        }

        /// <summary>Each client takes what reached it, gets its input and runs a frame; what it sends is kept for <see cref="NetworkPhase"/>. Allocates nothing of its own.</summary>
        public void ClientPhase(Func<int, uint, byte[]> input) {
            _sendCount = 0;
            float dt = FrameTime(Now);
            for (int index = 0; index < Clients.Count; index++) {
                HarnessClient client = Clients[index];
                if (client == null) continue;
                List<byte[]> due = _due[index];
                for (int i = 0; i < due.Count; i++) client.Receive(due[i]);
                due.Clear();
                client.SetInput(input(index, Now));
                client.Update(dt);
                int length;
                while (_sendCount < MaxSendsPerFrame && (length = client.PollSend(_sends[_sendCount])) > 0) {
                    _sendClient[_sendCount] = index;
                    _sendLength[_sendCount] = length;
                    _sendCount++;
                }
            }
        }

        /// <summary>What the clients sent this frame, in order: datagram <paramref name="i"/> of <see cref="SentCount"/>.</summary>
        public int SentCount => _sendCount;
        public (int client, byte[] bytes) Sent(int i) => (_sendClient[i], _sends[i].AsSpan(0, _sendLength[i]).ToArray());

        /// <summary>What the clients sent goes on the network.</summary>
        public void NetworkPhase() {
            for (int i = 0; i < _sendCount; i++) {
                byte[] bytes = _sends[i].AsSpan(0, _sendLength[i]).ToArray();
                BytesUp += bytes.Length;
                PacketsUp++;
                if (DropUp != null && DropUp(_sendClient[i], bytes)) continue;
                Arrivals(_toServer, _sendClient[i], bytes);
            }
            _sendCount = 0;
        }

        /// <summary>A client's confirmed world is the server's of the same tick, bit for bit.</summary>
        public void AssertInSync(int client) {
            Assert(Clients[client].Confirmed(out uint tick, out uint hash), $"client {client} has no world");
            Assert(Truth.TryGetValue(tick, out uint server), $"the server was never at tick {tick}");
            Assert(hash == server, $"client {client} differs from the server at tick {tick}");
        }

        /// <summary>The largest distance between a client's predicted body and the server's, over props and the players in the world.</summary>
        public float WorstGap(int client, uint room = 0) {
            HarnessClient c = Clients[client];
            float worst = 0f;
            int bodies = c.BodyCount;
            for (int id = 0; id < bodies; id++) {
                if (!Server.Pose(room, id, out Vector3 server, out _)) continue;
                c.PredictedPose(id, out Vector3 drawn);
                worst = Math.Max(worst, Vector3.Distance(server, drawn));
            }
            return worst;
        }

        static void Assert(bool ok, string message) {
            if (!ok) throw new NUnit.Framework.AssertionException(message);
        }

        public void Dispose() {
            foreach (HarnessClient client in Clients) client?.Dispose();
            Server.Dispose();
        }
    }

    /// <summary>The inputs of <c>loopback.rs</c>, as bytes of the demo's three-byte input.</summary>
    static class HarnessInput {
        [NoAutoStaticsCleanup] // Constant inputs.
        static readonly byte[] s_idle = new byte[DemoInput.Size];
        [NoAutoStaticsCleanup]
        static readonly byte[][] s_busy = BuildBusy();

        public static byte[] Idle(int client, uint tick) => s_idle;

        /// <summary>Runs around, into the crates and the balls, jumping now and then.</summary>
        public static byte[] Busy(int client, uint tick) {
            uint phase = (tick / 50 + (uint)client * 3) % 6;
            return s_busy[phase * 2 + (tick % 70 < 4 ? 1u : 0u)];
        }

        public static byte[] Of(sbyte moveX, sbyte moveZ, byte buttons) => new[] { (byte)moveX, (byte)moveZ, buttons };

        static byte[][] BuildBusy() {
            var moves = new (sbyte, sbyte)[] { (0, -127), (90, -90), (-127, 0), (0, -127), (127, 40), (-60, 127) };
            var inputs = new byte[12][];
            for (int i = 0; i < 6; i++) {
                inputs[i * 2] = Of(moves[i].Item1, moves[i].Item2, 0);
                inputs[i * 2 + 1] = Of(moves[i].Item1, moves[i].Item2, 1);
            }
            return inputs;
        }
    }
}
