using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using NUnit.Framework.Constraints;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Acurati.StarterKit.Tests {
    /// <summary>
    /// The C# race client against the real server (<c>lsk_test</c>): ports of <c>loopback.rs</c>,
    /// whose truth is the server's own world at every tick, and a differential test that runs the
    /// Rust reference client and the C# one side by side through identical universes and requires
    /// every datagram and every number to be the same.
    /// </summary>
    public class RaceClientTests {
        [NoAutoStaticsCleanup] // Delegates of constant inputs.
        static readonly Func<int, uint, byte[]> Idle = HarnessInput.Idle;
        [NoAutoStaticsCleanup]
        static readonly Func<int, uint, byte[]> Busy = HarnessInput.Busy;

        static CSharpClient Client(NetworkHarness harness, int index) => (CSharpClient)harness.Clients[index];
        static NetworkStats StatsOf(NetworkHarness harness, int index) => Client(harness, index).Race.Stats;

        static bool IsActive(uint mask, int slot) => (mask & (1u << slot)) != 0;

        // ------------------------------------------------------------------------------------------
        // Truth: the C# client against the server, as loopback.rs runs the Rust one.
        // ------------------------------------------------------------------------------------------

        [Test]
        public void AClientConnectsThroughTheChallenge() {
            using var harness = NetworkHarness.OfCSharp(1, LinkConditions.Clean(2));
            harness.Run(30, Idle);
            Assert.That(harness.Clients[0].State, Is.EqualTo(NetworkState.Connected));
            TestServerState server = harness.Server.State();
            Assert.That(server.Players, Is.EqualTo(1));
            Assert.That(IsActive(server.ActiveMask, harness.Clients[0].Slot), Is.True);
            Assert.That(StatsOf(harness, 0).Snapshots, Is.EqualTo(1));
            harness.AssertInSync(0);
        }

        [Test]
        public void ALoneClientPredictsTheServerExactly() {
            using var harness = NetworkHarness.OfCSharp(1, LinkConditions.Clean(3));
            harness.Run(120, Idle);
            uint settled = StatsOf(harness, 0).Corrections;
            harness.Run(900, Busy);
            NetworkStats stats = StatsOf(harness, 0);
            Assert.That(stats.Corrections - settled, Is.EqualTo(0), "mispredicted while alone");
            Assert.That(stats.Snapshots, Is.EqualTo(1));
            harness.AssertInSync(0);
            harness.Run(300, Idle);
            Assert.That(harness.WorstGap(0), Is.EqualTo(0f));
        }

        [Test]
        public void ClientsFollowTheServerExactlyOverABadLink() {
            using var harness = NetworkHarness.OfCSharp(3, new LinkConditions { Delay = 3, Jitter = 4, Loss = 0.1f, Duplication = 0.1f });
            harness.Run(120, Idle);
            for (int round = 0; round < 30; round++) {
                harness.Run(40, Busy);
                for (int i = 0; i < 3; i++) {
                    Assert.That(harness.Clients[i].State, Is.EqualTo(NetworkState.Connected));
                    harness.AssertInSync(i);
                }
            }
            TestServerState server = harness.Server.State();
            Assert.That(server.Desyncs, Is.EqualTo(0));
            Assert.That((server.Transfers, server.Keyframes), Is.EqualTo((3u, 0u)), "one state each, the one it joined with");
            harness.Run(400, Idle);
            for (int i = 0; i < 3; i++) {
                harness.AssertInSync(i);
                Assert.That(harness.WorstGap(i), Is.LessThan(0.001f), $"client {i}");
            }
        }

        [Test]
        public void LateNewsOfAnEarlierTickRewindsThePrediction() {
            using var harness = NetworkHarness.OfCSharp(2, LinkConditions.Clean(12));
            harness.Run(240, Idle);
            NetworkStats before = StatsOf(harness, 0);
            byte[] right = HarnessInput.Of(127, 0, 0);
            harness.Run(60, (client, _) => client == 1 ? right : HarnessInput.Idle(client, 0));
            harness.Run(120, Idle);
            NetworkStats after = StatsOf(harness, 0);
            Assert.That(after.Corrections, Is.GreaterThan(before.Corrections), "the other player's turn went unnoticed");
            Assert.That(after.ReplayedTicks - before.ReplayedTicks, Is.GreaterThanOrEqualTo(12));
            harness.Run(300, Idle);
            for (int i = 0; i < 2; i++) {
                harness.AssertInSync(i);
                Assert.That(harness.WorstGap(i), Is.EqualTo(0f));
            }
        }

        [Test]
        public void ALateJoinerIsSentTheWorldAndNobodyElseIs() {
            using var harness = NetworkHarness.OfCSharp(1, LinkConditions.Clean(2));
            harness.Run(600, Busy);
            harness.Run(120, Idle);
            long before = harness.BytesTo[0];
            int joiner = harness.Join();
            harness.Run(120, Idle);
            Assert.That(harness.Clients[joiner].State, Is.EqualTo(NetworkState.Connected));
            Assert.That(StatsOf(harness, joiner).Snapshots, Is.EqualTo(1));
            Assert.That(StatsOf(harness, 0).Snapshots, Is.EqualTo(1), "the player already there was sent a world again");
            uint mask = LskWorldApi.Instance.ActiveMask(Client(harness, 0).Race.PredictedWorld);
            Assert.That(IsActive(mask, harness.Clients[joiner].Slot), Is.True, "the player already there does not see the newcomer");
            long cost = harness.BytesTo[0] - before;
            Assert.That(cost, Is.LessThan(150), "what the join cost the other player");
            Assert.That(harness.BytesTo[joiner], Is.LessThan(40_000));
            TestServerState server = harness.Server.State();
            Assert.That((server.Transfers, server.Keyframes), Is.EqualTo((2u, 0u)));
            harness.Run(600, Busy);
            harness.Run(300, Idle);
            for (int i = 0; i < 2; i++) {
                harness.AssertInSync(i);
                Assert.That(harness.WorstGap(i), Is.EqualTo(0f));
            }
            Assert.That(harness.Server.State().Desyncs, Is.EqualTo(0));
        }

        [Test]
        public void JoiningSurvivesALinkThatLosesAThirdOfEverything() {
            using var harness = NetworkHarness.OfCSharp(1, new LinkConditions { Delay = 4, Jitter = 6, Loss = 0.33f, Duplication = 0.1f });
            harness.Run(900, Busy);
            int joiner = harness.Join();
            harness.Run(600, Busy);
            Assert.That(harness.Clients[joiner].State, Is.EqualTo(NetworkState.Connected));
            Assert.That(StatsOf(harness, joiner).Snapshots, Is.EqualTo(1));
            harness.Run(300, Idle);
            for (int i = 0; i < 2; i++) harness.AssertInSync(i);
            Assert.That(harness.Server.State().Desyncs, Is.EqualTo(0));
        }

        [Test]
        public void AClientWhoseWorldGoesWrongIsSentANewOne() {
            using var harness = NetworkHarness.OfCSharp(2, LinkConditions.Clean(2));
            harness.Run(200, Busy);
            // Something the server never said: client 0's copy of the world now disagrees with it.
            RaceClient race = Client(harness, 0).Race;
            LskWorldApi.Instance.SetInput(race.ConfirmedWorld, harness.Clients[1].Slot, HarnessInput.Of(-127, -127, 1));
            harness.Run(300, Busy);
            TestServerState server = harness.Server.State();
            Assert.That(server.Desyncs, Is.GreaterThanOrEqualTo(1), "the server did not notice");
            Assert.That(server.Keyframes, Is.EqualTo(0));
            Assert.That(StatsOf(harness, 0).Snapshots, Is.EqualTo(2), "the broken client was not sent a new world");
            Assert.That(StatsOf(harness, 1).Snapshots, Is.EqualTo(1), "the healthy client was disturbed");
            harness.Run(200, Idle);
            for (int i = 0; i < 2; i++) harness.AssertInSync(i);
        }

        [Test]
        public void SnapshotsOnRequestAndOnASchedule() {
            using var harness = NetworkHarness.OfCSharp(2, new LinkConditions { Delay = 2, Jitter = 2, Loss = 0.05f });
            harness.Run(300, Busy);
            uint joined = harness.Server.State().Keyframes;
            uint seen = StatsOf(harness, 0).Snapshots;
            harness.Server.RequestKeyframe();
            harness.Run(120, Busy);
            Assert.That(harness.Server.State().Keyframes, Is.EqualTo(joined + 1));
            Assert.That(StatsOf(harness, 0).Snapshots, Is.EqualTo(seen + 1));
            harness.Server.SetKeyframeInterval(120);
            harness.Run(600, Busy);
            Assert.That(harness.Server.State().Keyframes, Is.GreaterThanOrEqualTo(joined + 5));
            harness.Run(200, Idle);
            for (int i = 0; i < 2; i++) harness.AssertInSync(i);
            Assert.That(harness.Server.State().Desyncs, Is.EqualTo(0));
        }

        [Test]
        public void AFullServerTurnsClientsAway() {
            using var harness = NetworkHarness.OfCSharp(NetProtocol.MaxPlayers + 1, LinkConditions.Clean(1));
            harness.Run(60, Idle);
            int connected = 0, full = 0;
            foreach (HarnessClient client in harness.Clients) {
                if (client.State == NetworkState.Connected) connected++;
                if (client.State == NetworkState.ServerFull) full++;
            }
            Assert.That((connected, full), Is.EqualTo((NetProtocol.MaxPlayers, 1)));
        }

        [Test]
        public void LeavingFreesTheSlotAndTheOthersSeeIt() {
            using var harness = NetworkHarness.OfCSharp(2, LinkConditions.Clean(1));
            harness.Run(60, Idle);
            int slot = harness.Clients[1].Slot;
            Client(harness, 1).Race.Disconnect();
            harness.Run(30, Idle);
            Assert.That(harness.Server.State().Players, Is.EqualTo(1));
            Assert.That(harness.Clients[1].State, Is.EqualTo(NetworkState.Disconnected));
            Assert.That(IsActive(LskWorldApi.Instance.ActiveMask(Client(harness, 0).Race.PredictedWorld), slot), Is.False);
            harness.AssertInSync(0);
        }

        [Test]
        public void ClientsAreToldHowTheServerIsDoing() {
            using var harness = NetworkHarness.OfCSharp(2, LinkConditions.Clean(2));
            harness.Server.SetTickCost(250);
            for (int i = 0; i < 2; i++) Client(harness, i).Race.WantsServerInfo = true;
            harness.Run(180, Busy);
            for (int i = 0; i < 2; i++) {
                RaceClient race = Client(harness, i).Race;
                Assert.That(race.TryGetServerInfo(out NetworkServerInfo info), Is.True, "no server info after three seconds");
                Assert.That((info.Players, info.MaxPlayers, info.TickCostMicroseconds), Is.EqualTo((2u, 16u, 250u)));
                Assert.That((info.StatesSent, info.Keyframes, info.Mismatches), Is.EqualTo((2u, 0u, 0u)));
                Assert.That(info.UptimeSeconds, Is.GreaterThanOrEqualTo(1));
                Assert.That(info.AwakeBodies, Is.GreaterThan(0));
                NetworkStats stats = race.Stats;
                Assert.That((stats.Players, stats.Snapshots, stats.LoadingTotal), Is.EqualTo((2u, 1u, 0u)));
                Assert.That(stats.AwakeBodies, Is.GreaterThan(0));
                // Not wanted any more: forgotten.
                race.WantsServerInfo = false;
                Assert.That(race.TryGetServerInfo(out _), Is.False);
            }
        }

        [Test]
        public void BandwidthStaysSmall() {
            using var harness = NetworkHarness.OfCSharp(2, LinkConditions.Clean(2));
            harness.Run(120, Idle);
            (float down, float up, float packetsDown, float packetsUp) Measure(int ticks, Func<int, uint, byte[]> input) {
                (long, long, long, long) start = (harness.BytesDown, harness.BytesUp, harness.PacketsDown, harness.PacketsUp);
                harness.Run(ticks, input);
                float PerClientSecond(long total, long from) => (total - from) / (ticks / 60f) / 2f;
                return (PerClientSecond(harness.BytesDown, start.Item1), PerClientSecond(harness.BytesUp, start.Item2),
                    PerClientSecond(harness.PacketsDown, start.Item3), PerClientSecond(harness.PacketsUp, start.Item4));
            }

            (float down, float up, float packetsDown, float packetsUp) = Measure(600, Busy);
            UnityEngine.Debug.Log($"active, per client: {down:0} B/s in {packetsDown:0.0} packets down, {up:0} B/s in {packetsUp:0.0} packets up");
            Assert.That(down, Is.LessThan(200f));
            Assert.That(up, Is.LessThan(200f));
            Assert.That(packetsDown < 12f && packetsUp < 12f, Is.True);

            harness.Run(120, Idle);
            (down, up, packetsDown, packetsUp) = Measure(600, Idle);
            Assert.That(down < 60f && up < 60f, Is.True, $"{down} B/s down, {up} B/s up at rest");
            Assert.That(packetsDown < 4.5f && packetsUp < 4.5f, Is.True);
        }

        [Test]
        public void AnEmptyServerKeepsItsWorldForWhoeverConnectsNext() {
            using var harness = NetworkHarness.OfCSharp(1, LinkConditions.Clean(1));
            harness.Run(600, Busy);
            int slot = harness.Clients[0].Slot;
            // The client vanishes without a word.
            harness.RemoveAllClients();
            harness.Run(400, Idle);
            TestServerState server = harness.Server.State();
            Assert.That(server.Players, Is.EqualTo(0));
            Assert.That(IsActive(server.ActiveMask, slot), Is.False, "the player who left is still standing there");

            // Time stops while nobody is there, and nothing is put back.
            uint tick = server.Tick;
            Assert.That(tick, Is.GreaterThan(600));
            using var fresh = new NativeWorld(LskWorldApi.Instance, ReadOnlySpan<byte>.Empty);
            var home = new NetworkPose[fresh.Info.BodyCount];
            LskWorldApi.Instance.ReadPoses(fresh.Handle, home);
            int KnockedAbout(Func<int, Vector3> pose) {
                int moved = 0;
                for (int id = NetProtocol.MaxPlayers; id < home.Length; id++) {
                    if (Vector3.Distance(pose(id), home[id].Position) > 0.25f) moved++;
                }
                return moved;
            }
            int movedOnServer = KnockedAbout(id => {
                harness.Server.Pose(0, id, out Vector3 p, out _);
                return p;
            });
            Assert.That(movedOnServer, Is.GreaterThan(0), "the test did not disturb anything");
            harness.Run(300, Idle);
            Assert.That(harness.Server.State().Tick, Is.EqualTo(tick));

            // Somebody connects: they find the arena as it was left.
            int newcomer = harness.Join();
            harness.Run(200, Idle);
            Assert.That(harness.Clients[newcomer].State, Is.EqualTo(NetworkState.Connected));
            harness.AssertInSync(newcomer);
            Assert.That(harness.WorstGap(newcomer), Is.EqualTo(0f));
            Assert.That(KnockedAbout(id => {
                harness.Clients[newcomer].PredictedPose(id, out Vector3 p);
                return p;
            }), Is.EqualTo(movedOnServer));
        }

        [Test]
        public void AReplayIsAsLongAsTheRoundTripAndIsTimed() {
            using var harness = NetworkHarness.OfCSharp(2, LinkConditions.Clean(6));
            for (int i = 0; i < 2; i++) Client(harness, i).Race.Clock = Stopwatch.GetTimestamp;
            harness.Run(240, Idle);
            NetworkStats before = StatsOf(harness, 0);
            byte[] busy = HarnessInput.Busy(1, 0);
            harness.Run(60, (client, _) => client == 1 ? busy : HarnessInput.Idle(client, 0));
            harness.Run(120, Idle);
            NetworkStats after = StatsOf(harness, 0);
            uint corrections = after.Corrections - before.Corrections;
            Assert.That(corrections, Is.GreaterThan(0), "the other player's move went unnoticed");
            uint perReplay = (after.ReplayedTicks - before.ReplayedTicks) / corrections;
            Assert.That(perReplay, Is.InRange(11, 16), "ticks per replay");
            Assert.That(after.ConfirmedStepMicroseconds > 0f && after.PredictedStepMicroseconds > 0f, Is.True);
            Assert.That(after.LastReplayMicroseconds > 0f && after.WorstReplayMicroseconds >= after.LastReplayMicroseconds, Is.True);
        }

        // ------------------------------------------------------------------------------------------
        // Cost and lifetime.
        // ------------------------------------------------------------------------------------------

        [NoAutoStaticsCleanup] // Only holds an allocation for a moment.
        static object s_kept;

        [Test]
        public void AllocationIsDetected() {
            // The positive control: the constraint below must see an allocation, or a measurement
            // that always reads 0 would let the next test pass for nothing.
            IConstraint constraint = Is.Not.AllocatingGCMemory();
            ConstraintResult result = constraint.Resolve().ApplyTo(new TestDelegate(() => s_kept = new object[16]));
            Assert.That(result.IsSuccess, Is.False, "an allocation went unseen");
            s_kept = null;
        }

        [Test]
        public void RaceClientDoesNotAllocateInSteadyState() {
            using var harness = NetworkHarness.OfCSharp(2, new LinkConditions { Delay = 3, Jitter = 2, Loss = 0.05f, Duplication = 0.05f });
            Func<int, uint, byte[]> busy = Busy;
            var clientPhase = new TestDelegate(() => harness.ClientPhase(busy));
            harness.Run(300, busy);
            NetworkStats before = StatsOf(harness, 0);
            IConstraint constraint = ((IResolveConstraint)Is.Not.AllocatingGCMemory()).Resolve();
            for (int frame = 0; frame < 600; frame++) {
                harness.ServerPhase();
                ConstraintResult result = constraint.ApplyTo(clientPhase);
                Assert.That(result.IsSuccess, Is.True, $"the clients allocated in frame {frame}");
                harness.NetworkPhase();
            }
            NetworkStats after = StatsOf(harness, 0);
            Assert.That(after.Corrections, Is.GreaterThan(before.Corrections), "no correction was measured");
            Assert.That(after.ReplayedTicks, Is.GreaterThan(before.ReplayedTicks), "no replay was measured");
        }

        [Test]
        public void AReplayOfTwentyTicksIsCheap() {
            using var harness = NetworkHarness.OfCSharp(2, LinkConditions.Clean(10));
            for (int i = 0; i < 2; i++) Client(harness, i).Race.Clock = Stopwatch.GetTimestamp;
            harness.Run(240, Idle);
            byte[] busy = HarnessInput.Busy(1, 0);
            harness.Run(60, (client, _) => client == 1 ? busy : HarnessInput.Idle(client, 0));
            harness.Run(60, Idle);
            NetworkStats stats = StatsOf(harness, 0);
            Assert.That(stats.LastReplayTicks, Is.GreaterThanOrEqualTo(18), "the round trip was meant to be 20 ticks");
            UnityEngine.Debug.Log($"A replay of {stats.LastReplayTicks} ticks took {stats.LastReplayMicroseconds:0} us (worst {stats.WorstReplayMicroseconds:0} us); a predicted step {stats.PredictedStepMicroseconds:0} us.");
            // A bound for a slow test machine, not a target.
            Assert.That(stats.LastReplayMicroseconds, Is.LessThan(5000f));
        }

        [Test]
        public void ADisposedClientHasNoWorldsAndDoesNothing() {
            var race = new RaceClient(LskWorldApi.Instance, ReadOnlySpan<byte>.Empty);
            Assert.That(race.PredictedWorld, Is.Not.EqualTo(IntPtr.Zero));
            race.Connect(5);
            race.Dispose();
            Assert.That(race.PredictedWorld, Is.EqualTo(IntPtr.Zero));
            Assert.That(race.ConfirmedWorld, Is.EqualTo(IntPtr.Zero));
            var poses = new NetworkPose[race.BodyCount];
            Assert.That(LskWorldApi.Instance.ReadPoses(race.PredictedWorld, poses), Is.EqualTo(0));
            Assert.That(LskDemo.ReadBodies(race.PredictedWorld, new NetworkBody[race.BodyCount]), Is.EqualTo(0));
            Assert.That(race.Update(1f), Is.EqualTo(0));
            race.Receive(new byte[] { NetProtocol.Welcome, 5, 0, 0, 0, 1, 60 });
            race.GetViewPose(0, out Vector3 position, out Quaternion rotation);
            Assert.That((position, rotation), Is.EqualTo((Vector3.zero, Quaternion.identity)));
            Assert.That(race.ReadViewPoses(poses), Is.EqualTo(0));
            race.Dispose();
        }

        /// <summary>A bug in the rules that only this client runs into: it leaves, the server and the others race on, and it can come back.</summary>
        [Test]
        public void AMistakeInTheWorldEndsTheRaceAndItCanBeJoinedAgain() {
            using var harness = new NetworkHarness(TestServer.OneWorld(), LinkConditions.Clean(2), () => new CSharpClient(LsktWorldApi.Instance));
            harness.Join();
            harness.Join(new CSharpClient(LsktWorldApi.Instance, new byte[] { 0, 0, 100 }));
            RaceClient race = Client(harness, 1).Race;
            harness.Run(60, Busy);
            Assert.That((race.State, race.Fault), Is.EqualTo((NetworkState.Connected, (NativeWorldException)null)));

            LogAssert.Expect(LogType.Exception, new Regex("told to fail at tick 100"));
            harness.Run(60, Busy);
            Assert.That(race.State, Is.EqualTo(NetworkState.Disconnected));
            Assert.That(race.Fault.Message, Does.Contain("testing.rs:"));
            Assert.That((race.PredictedWorld, race.ConfirmedWorld), Is.EqualTo((IntPtr.Zero, IntPtr.Zero)));
            Assert.That(harness.Server.State().Players, Is.EqualTo(1), "it said goodbye");
            harness.AssertInSync(0);

            race.Connect(77);
            harness.Run(120, Busy);
            Assert.That((race.State, race.Fault), Is.EqualTo((NetworkState.Connected, (NativeWorldException)null)));
            harness.AssertInSync(0);
            harness.AssertInSync(1);
        }

        [Test]
        public void AWorldTheClientCannotRunIsRefused() {
            var refusal = Assert.Throws<ArgumentException>(() => new RaceClient(new RefusingWorld(), ReadOnlySpan<byte>.Empty));
            Assert.That(refusal.Message, Does.Contain("refused on principle"));
            // Another world interface: refused before any other function is called, since their
            // signatures and the info struct may be different.
            var other = new RefusingWorld { AbiVersion = NativeWorld.AbiVersion + 1 };
            Assert.Throws<InvalidOperationException>(() => new RaceClient(other, ReadOnlySpan<byte>.Empty));
            Assert.Throws<InvalidOperationException>(() => new NativeWorld(other, ReadOnlySpan<byte>.Empty));
            Assert.That(other.Created, Is.False);
            var info = new NativeWorldInfo { Abi = NativeWorld.AbiVersion, ProtocolVersion = NetProtocol.Version, TickRate = 60, MaxPlayers = 16, InputSize = 3, BodyCount = 20 };
            NativeWorld.CheckCompatible(null, info);
            foreach (NativeWorldInfo wrong in new[] {
                         With(info, i => i.Abi = NativeWorld.AbiVersion + 1), With(info, i => i.ProtocolVersion = 6), With(info, i => i.TickRate = 30),
                         With(info, i => i.MaxPlayers = 8), With(info, i => i.BodyCount = 15), With(info, i => i.InputSize = 0),
                         With(info, i => i.InputSize = 32),
                     }) {
                Assert.Throws<InvalidOperationException>(() => NativeWorld.CheckCompatible(null, wrong));
            }
        }

        static NativeWorldInfo With(NativeWorldInfo info, Action<Box> change) {
            var box = new Box { Info = info };
            change(box);
            return box.Info;
        }

        sealed class Box {
            public NativeWorldInfo Info;
            public uint Abi { set => Info.Abi = value; }
            public uint ProtocolVersion { set => Info.ProtocolVersion = value; }
            public uint TickRate { set => Info.TickRate = value; }
            public uint MaxPlayers { set => Info.MaxPlayers = value; }
            public uint BodyCount { set => Info.BodyCount = value; }
            public uint InputSize { set => Info.InputSize = value; }
        }

        /// <summary>A world library whose game data is never a world; it can claim another world interface.</summary>
        sealed class RefusingWorld : INativeWorldApi {
            public uint AbiVersion = NativeWorld.AbiVersion;
            public bool Created;
            public uint Abi() => AbiVersion;
            public IntPtr Create(ReadOnlySpan<byte> gameData) {
                Created = true;
                return IntPtr.Zero;
            }
            public string TakeError() => "it is refused on principle";
            public void Free(IntPtr world) { }
            public void Info(IntPtr world, out NativeWorldInfo info) => info = default;
            public IntPtr Clone(IntPtr source) => IntPtr.Zero;
            public void Copy(IntPtr destination, IntPtr source) { }
            public bool Load(IntPtr destination, IntPtr basis, ReadOnlySpan<byte> state) => false;
            public int Save(IntPtr world, Span<byte> buffer) => 0;
            public bool LoadKeyframe(IntPtr destination, IntPtr basis, uint tick, ReadOnlySpan<byte> keyframe) => false;
            public uint Tick(IntPtr world) => 0;
            public uint SyncHash(IntPtr world) => 0;
            public uint ActiveMask(IntPtr world) => 0;
            public void SetActive(IntPtr world, int slot, bool active) { }
            public void SetProfile(IntPtr world, int slot, ReadOnlySpan<byte> profile) { }
            public void SetInput(IntPtr world, int slot, ReadOnlySpan<byte> input) { }
            public void GetInput(IntPtr world, int slot, Span<byte> input) { }
            public void Step(IntPtr world) { }
            public uint Predict(IntPtr world, int slot, ReadOnlySpan<byte> input) => 0;
            public int ReadPoses(IntPtr world, Span<NetworkPose> poses) => 0;
            public uint AwakeCount(IntPtr world) => 0;
        }

        [Test]
        public void AnEventsMessageWhoseFirstTickIsLargerThanADatagramReachesTheRaceWhole() {
            // The server sends a tick whole however large it is; the link must not cut it.
            byte[] events = new byte[4096];
            var keyframe = new ServerEvent(10, NetEventKind.Keyframe, 0, ProtocolVectorTests.Fill(1500, 0));
            int length = RaceMessages.EncodeEvents(events, 10, 20, 2, 20, new[] { keyframe }, 3, out _);
            Assert.That(length, Is.GreaterThan(NetProtocol.MaxDatagram));
            var transport = new QueueTransport();
            transport.Inbox.Enqueue(events.AsSpan(0, length).ToArray());
            using var race = new RaceClient(LskWorldApi.Instance, ReadOnlySpan<byte>.Empty) { Clock = null };
            using var link = new NetworkLink(transport) { Race = race };
            link.Receive();
            Assert.That(link.RaceTraffic.BytesIn, Is.EqualTo(length), "the datagram was cut or dropped");
            Assert.That(link.Dropped, Is.EqualTo(0));
        }

        // ------------------------------------------------------------------------------------------
        // Differential: the C# client and the Rust one in identical universes, compared every frame.
        // ------------------------------------------------------------------------------------------

        sealed class Scenario {
            public int Clients = 2;
            public LinkConditions Link = LinkConditions.Clean(2);
            public byte[] ClientData = Array.Empty<byte>();
            public byte[] ServerData = Array.Empty<byte>();
            public bool RoomServer;
            public int Frames = 600;
            public Func<int, uint, byte[]> Input = HarnessInput.Busy;
            public Func<uint, float> FrameTime;
            public Func<int, byte[], bool> DropUp, DropDown;
            /// <summary>Before a frame's step, in both universes: (frame, universe).</summary>
            public Action<int, Universe> Before;
        }

        /// <summary>One side of the comparison: a server and clients, all Rust or all C#.</summary>
        sealed class Universe {
            public NetworkHarness Harness;
            public bool IsCSharp;
            public LinkConditions Link => Harness.Link;

            public void Connect(int client, uint nonce) {
                if (IsCSharp) ((CSharpClient)Harness.Clients[client]).Race.Connect(nonce);
                else ((RustClient)Harness.Clients[client]).Race.Connect(nonce);
            }

            public void Disconnect(int client) {
                if (IsCSharp) ((CSharpClient)Harness.Clients[client]).Race.Disconnect();
                else ((RustClient)Harness.Clients[client]).Race.Disconnect();
            }

            public void WantsServerInfo(int client, bool wants) {
                if (IsCSharp) ((CSharpClient)Harness.Clients[client]).Race.WantsServerInfo = wants;
                else ((RustClient)Harness.Clients[client]).Race.WantsServerInfo = wants;
            }

            public void CorruptConfirmed(int client, int slot, byte[] input) {
                if (IsCSharp) {
                    var c = (CSharpClient)Harness.Clients[client];
                    c.Api.SetInput(c.Race.ConfirmedWorld, slot, input);
                } else {
                    ((RustClient)Harness.Clients[client]).Race.CorruptConfirmed(slot, input);
                }
            }
        }

        static void Differential(Scenario s) {
            Universe Make(bool csharp) {
                TestServer server = s.RoomServer ? TestServer.Rooms(7, 120, 600) : TestServer.OneWorld(NetProtocol.MaxPlayers, s.ServerData);
                var link = new LinkConditions { Delay = s.Link.Delay, Jitter = s.Link.Jitter, Loss = s.Link.Loss, Duplication = s.Link.Duplication };
                Func<HarnessClient> make = csharp ? () => new CSharpClient(LsktWorldApi.Instance, s.ClientData) : () => new RustClient(s.ClientData);
                var harness = new NetworkHarness(server, link, make) { DropUp = s.DropUp, DropDown = s.DropDown };
                if (s.FrameTime != null) harness.FrameTime = s.FrameTime;
                for (int i = 0; i < s.Clients; i++) harness.Join();
                return new Universe { Harness = harness, IsCSharp = csharp };
            }

            Universe rust = Make(false), csharp = Make(true);
            try {
                for (int frame = 0; frame < s.Frames; frame++) {
                    s.Before?.Invoke(frame, rust);
                    s.Before?.Invoke(frame, csharp);
                    rust.Harness.ServerPhase();
                    csharp.Harness.ServerPhase();
                    rust.Harness.ClientPhase(s.Input);
                    csharp.Harness.ClientPhase(s.Input);
                    CompareSends(frame, rust.Harness, csharp.Harness);
                    rust.Harness.NetworkPhase();
                    csharp.Harness.NetworkPhase();
                    for (int i = 0; i < rust.Harness.Clients.Count; i++) {
                        CompareClients(frame, i, (RustClient)rust.Harness.Clients[i], (CSharpClient)csharp.Harness.Clients[i]);
                    }
                }
            } finally {
                rust.Harness.Dispose();
                csharp.Harness.Dispose();
            }
        }

        static void CompareSends(int frame, NetworkHarness rust, NetworkHarness csharp) {
            if (rust.SentCount != csharp.SentCount) {
                Assert.Fail($"frame {frame}: Rust sent {rust.SentCount} datagrams, C# {csharp.SentCount}:\n{Sends(rust)}\nvs\n{Sends(csharp)}");
            }
            for (int i = 0; i < rust.SentCount; i++) {
                (int rustClient, byte[] rustBytes) = rust.Sent(i);
                (int csClient, byte[] csBytes) = csharp.Sent(i);
                // Each server draws its own tokens: a connect is compared without it.
                if (rustBytes.Length > 0 && rustBytes[0] == NetProtocol.Connect && csBytes.Length == rustBytes.Length) {
                    for (int b = 5; b < 9; b++) csBytes[b] = rustBytes[b];
                }
                if (rustClient != csClient || !rustBytes.AsSpan().SequenceEqual(csBytes)) {
                    Assert.Fail($"frame {frame}, datagram {i}: client {rustClient} in Rust sent {Hex(rustBytes)}, client {csClient} in C# sent {Hex(csBytes)}");
                }
            }
        }

        static string Sends(NetworkHarness harness) {
            var text = new StringBuilder();
            for (int i = 0; i < harness.SentCount; i++) {
                (int client, byte[] bytes) = harness.Sent(i);
                text.Append($"  client {client}: {Hex(bytes)}\n");
            }
            return text.ToString();
        }

        static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();

        /// <summary>Metres between where the two clients draw a body: float rounding of the same lerp.</summary>
        const float PositionTolerance = 2e-5f;
        /// <summary>
        /// Per quaternion component. glam's slerp (Rust's drawing) uses an approximate acos and, on
        /// x86, an SSE approximation of sine, so its rotations are off by up to a few 1e-4 (0.03
        /// degrees, measured) from an exact slerp, and differ between platforms. Drawing only:
        /// nothing of it reaches a world or a datagram, which are compared exactly.
        /// </summary>
        const float RotationTolerance = 1e-3f;

        static void CompareClients(int frame, int index, RustClient rust, CSharpClient csharp) {
            string where = $"frame {frame}, client {index}";
            Assert.That(csharp.State, Is.EqualTo(rust.State), $"{where}: state");
            if (rust.State == NetworkState.Connected) Assert.That(csharp.Slot, Is.EqualTo(rust.Slot), $"{where}: slot");
            bool rustHas = rust.Confirmed(out uint rustTick, out uint rustHash);
            bool csHas = csharp.Confirmed(out uint csTick, out uint csHash);
            Assert.That((csHas, csTick, csHash), Is.EqualTo((rustHas, rustTick, rustHash)), $"{where}: confirmed world (has, tick, hash)");
            rust.Predicted(out rustTick, out rustHash);
            csharp.Predicted(out csTick, out csHash);
            Assert.That((csTick, csHash), Is.EqualTo((rustTick, rustHash)), $"{where}: predicted world (tick, hash)");

            TestClientStats r = rust.Race.Stats;
            NetworkStats c = csharp.Race.Stats;
            var rustStats = (r.Tick, r.ConfirmedTick, r.Packets, r.Snapshots, r.Corrections, r.ReplayedTicks, r.LastReplayTicks, r.Lead, r.PendingInputs, r.LoadingHave, r.LoadingTotal, r.AwakeBodies, r.Players);
            var csStats = (c.Tick, c.ConfirmedTick, c.Packets, c.Snapshots, c.Corrections, c.ReplayedTicks, c.LastReplayTicks, c.Lead, c.PendingInputs, c.LoadingHave, c.LoadingTotal, c.AwakeBodies, c.Players);
            Assert.That(csStats, Is.EqualTo(rustStats), $"{where}: stats (tick, confirmed, packets, snapshots, corrections, replayed, last replay, lead, pending, loading have, loading total, awake, players)");
            Assert.That(c.RoundTripMs, Is.EqualTo(r.RoundTripMs), $"{where}: round trip");
            Assert.That(c.TimeScale, Is.EqualTo(r.TimeScale), $"{where}: time scale");
            Assert.That(csharp.Race.ViewFraction, Is.EqualTo(rust.Race.ViewFraction), $"{where}: view fraction");

            for (int id = 0; id < csharp.BodyCount; id++) {
                rust.Race.ViewPose(id, out Vector3 rustPosition, out Quaternion rustRotation);
                csharp.Race.GetViewPose(id, out Vector3 csPosition, out Quaternion csRotation);
                float gap = Vector3.Distance(rustPosition, csPosition);
                // q and -q are one rotation.
                float turn = Math.Min(QuaternionGap(rustRotation, csRotation), QuaternionGap(rustRotation, Negate(csRotation)));
                if (gap > PositionTolerance || turn > RotationTolerance) {
                    Assert.Fail($"{where}: body {id} is drawn at {csPosition:F6} {csRotation:F6} in C#, {rustPosition:F6} {rustRotation:F6} in Rust");
                }
            }
        }

        static float QuaternionGap(Quaternion a, Quaternion b) =>
            Math.Max(Math.Max(Math.Abs(a.x - b.x), Math.Abs(a.y - b.y)), Math.Max(Math.Abs(a.z - b.z), Math.Abs(a.w - b.w)));

        static Quaternion Negate(Quaternion q) => new(-q.x, -q.y, -q.z, -q.w);

        [Test]
        public void RaceClientMatchesTheRustClientOnACleanLink() => Differential(new Scenario());

        [Test]
        public void RaceClientMatchesTheRustClientOverABadLink() =>
            Differential(new Scenario { Clients = 3, Link = new LinkConditions { Delay = 3, Jitter = 4, Loss = 0.1f, Duplication = 0.1f }, Frames = 1200 });

        [Test]
        public void RaceClientMatchesTheRustClientWithALateJoiner() =>
            Differential(new Scenario {
                Clients = 1, Frames = 700,
                Before = (frame, u) => {
                    if (frame == 300) u.Harness.Join();
                },
            });

        [Test]
        public void RaceClientMatchesTheRustClientWhenItsWorldGoesWrong() =>
            Differential(new Scenario {
                Frames = 700,
                Before = (frame, u) => {
                    if (frame == 200) u.CorruptConfirmed(0, u.Harness.Clients[1].Slot, HarnessInput.Of(-127, -127, 1));
                },
            });

        [Test]
        public void RaceClientMatchesTheRustClientThroughKeyframes() =>
            Differential(new Scenario {
                Link = new LinkConditions { Delay = 2, Jitter = 2, Loss = 0.05f }, Frames = 1000,
                Before = (frame, u) => {
                    if (frame == 300) u.Harness.Server.RequestKeyframe();
                    if (frame == 420) u.Harness.Server.SetKeyframeInterval(120);
                },
            });

        [Test]
        public void RaceClientMatchesTheRustClientWithJitteryFrames() {
            var rng = new HarnessRng(12345);
            var frames = new float[1001];
            for (int i = 0; i < frames.Length; i++) frames[i] = 0.004f + rng.Next() * 0.031f;
            Differential(new Scenario { Link = LinkConditions.Clean(3), Frames = 900, FrameTime = now => frames[now % frames.Length] });
        }

        [Test]
        public void RaceClientMatchesTheRustClientWhenTheDelayJumps() =>
            Differential(new Scenario {
                Link = LinkConditions.Clean(3), Frames = 900,
                Before = (frame, u) => {
                    if (frame == 300) u.Link.Delay = 13;
                    if (frame == 600) u.Link.Delay = 3;
                },
            });

        [Test]
        public void RaceClientMatchesTheRustClientAfterAFrameOfTwoSeconds() =>
            Differential(new Scenario { Frames = 600, FrameTime = now => now == 300 ? 2f : NetProtocol.TickDt });

        [Test]
        public void RaceClientMatchesTheRustClientWhenTheServerGoesSilent() {
            bool silent = false;
            Differential(new Scenario {
                Frames = 750, DropDown = (_, _) => silent,
                Before = (frame, _) => silent = frame >= 300,
            });
        }

        [Test]
        public void RaceClientMatchesTheRustClientWhenTheServerOnlyChallenges() =>
            Differential(new Scenario { Clients = 1, Frames = 400, DropUp = (_, bytes) => bytes[0] == NetProtocol.Connect });

        [Test]
        public void RaceClientMatchesTheRustClientWhenNothingItSendsArrives() {
            bool cut = false;
            var inputs = new byte[256][];
            for (int i = 0; i < inputs.Length; i++) inputs[i] = HarnessInput.Of((sbyte)(i - 128), 5, 0);
            Differential(new Scenario {
                Frames = 950, DropUp = (client, _) => cut && client == 0,
                Input = (client, tick) => client == 0 && tick > 200 ? inputs[tick % 256] : HarnessInput.Idle(client, tick),
                Before = (frame, u) => {
                    cut = frame >= 200;
                    // The changes the server never confirms pile up past what a fixed ring of 512 would hold.
                    if (u.IsCSharp && frame == 760) Assert.That(((CSharpClient)u.Harness.Clients[0]).Race.Stats.PendingInputs, Is.GreaterThan(512));
                },
            });
        }

        [Test]
        public void RaceClientMatchesTheRustClientWhenServerInfoIsWantedOnAndOff() =>
            Differential(new Scenario {
                Frames = 400,
                Before = (frame, u) => {
                    if (frame == 100) u.WantsServerInfo(0, true);
                    if (frame == 200) u.WantsServerInfo(0, false);
                    if (frame == 250) u.WantsServerInfo(0, true);
                    if (frame == 260) u.WantsServerInfo(1, true);
                },
            });

        [Test]
        public void RaceClientMatchesTheRustClientWhenItLeavesAndComesBack() =>
            Differential(new Scenario {
                Frames = 700,
                Before = (frame, u) => {
                    // From Connecting (nothing is sent), then from Connected (a goodbye).
                    if (frame == 5) u.Disconnect(1);
                    if (frame == 10) u.Connect(1, 3000);
                    if (frame == 300) u.Disconnect(0);
                    if (frame == 310) u.Connect(0, 2000);
                },
            });

        [Test]
        public void RaceClientMatchesTheRustClientWhenNotInvited() =>
            Differential(new Scenario { Clients = 1, Frames = 60, RoomServer = true });

        [Test]
        public void RaceClientMatchesTheRustClientWhenTheWorldIsAnother() =>
            Differential(new Scenario { Clients = 1, Frames = 60, ClientData = new byte[] { 0, 1 } });

        /// <summary>The client's confirmed and predicted ticks, the same in both universes while they agree.</summary>
        static (uint confirmed, uint predicted) Ticks(Universe u, int client) {
            u.Harness.Clients[client].Confirmed(out uint confirmed, out _);
            u.Harness.Clients[client].Predicted(out uint predicted, out _);
            return (confirmed, predicted);
        }

        static byte[] Events(uint from, uint to, params ServerEvent[] events) {
            var buffer = new byte[4096];
            int length = RaceMessages.EncodeEvents(buffer, from, to, NetProtocol.LeadUnknown, 0, events, DemoInput.Size, out _);
            return buffer.AsSpan(0, length).ToArray();
        }

        [Test]
        public void RaceClientMatchesTheRustClientAfterTwentyPacketsItCannotUse() =>
            Differential(new Scenario {
                Clients = 1, Frames = 400,
                Before = (frame, u) => {
                    if (frame < 150 || frame >= 170) return;
                    (uint confirmed, _) = Ticks(u, 0);
                    u.Harness.Inject(0, Events(confirmed + 50, confirmed + 60));
                },
            });

        [Test]
        public void RaceClientMatchesTheRustClientWhenAStateIsNotAWorld() =>
            Differential(new Scenario {
                Clients = 1, Frames = 400,
                Before = (frame, u) => {
                    if (frame != 150) return;
                    var chunk = new byte[64];
                    int length = RaceMessages.EncodeStateChunk(chunk, 2, 1, 0, new byte[] { 1, 2, 3 });
                    u.Harness.Inject(0, chunk.AsSpan(0, length).ToArray());
                },
            });

        [Test]
        public void RaceClientMatchesTheRustClientWhenAKeyframeDoesNotLoad() =>
            Differential(new Scenario {
                Clients = 1, Frames = 300,
                Before = (frame, u) => {
                    if (frame != 150) return;
                    (uint confirmed, _) = Ticks(u, 0);
                    u.Harness.Inject(0, Events(confirmed, confirmed + 1, new ServerEvent(confirmed, NetEventKind.Keyframe, 0, new byte[] { 9, 9 })));
                },
            });

        [Test]
        public void RaceClientMatchesTheRustClientInReplaysOfNoTickAndOneTick() {
            uint corrections = 0;
            Differential(new Scenario {
                Frames = 500,
                Before = (frame, u) => {
                    if (u.IsCSharp && (frame == 201 || frame == 301)) {
                        // The frame after each injection: a rebuild of no tick, then of one.
                        NetworkStats stats = ((CSharpClient)u.Harness.Clients[0]).Race.Stats;
                        Assert.That(stats.Corrections, Is.EqualTo(corrections + 1), "the news did not rebuild the prediction");
                        Assert.That(stats.LastReplayTicks, Is.EqualTo(frame == 201 ? 0 : 1));
                    }
                    if (frame != 200 && frame != 300) return;
                    if (u.IsCSharp) corrections = ((CSharpClient)u.Harness.Clients[0]).Race.Stats.Corrections;
                    (uint confirmed, uint predicted) = Ticks(u, 0);
                    // News that reaches exactly as far as the prediction (nothing to replay), or one
                    // tick short of it, and that the prediction did not have.
                    uint to = frame == 200 ? predicted : predicted - 1;
                    u.Harness.Inject(0, Events(confirmed, to, new ServerEvent(confirmed, NetEventKind.Join, 15, new byte[] { 1 })));
                },
            });
        }

        [Test]
        public void RaceClientMatchesTheRustClientWithTeleportedBodies() =>
            Differential(new Scenario { ClientData = new byte[] { 7 }, ServerData = new byte[] { 7 }, Link = LinkConditions.Clean(3), Frames = 600 });
    }

    /// <summary>A transport of in-memory queues: what is sent is kept, what is in the inbox is received.</summary>
    sealed class QueueTransport : INetworkTransport {
        public readonly Queue<byte[]> Inbox = new();
        public readonly List<byte[]> Sent = new();
        public bool HasFailed { get; set; }

        public void Send(byte[] data, int length) => Sent.Add(data.AsSpan(0, length).ToArray());

        public int Receive(byte[] buffer) {
            if (Inbox.Count == 0) return 0;
            byte[] next = Inbox.Dequeue();
            if (next.Length > buffer.Length) return 0;
            next.CopyTo(buffer, 0);
            return next.Length;
        }

        public void Dispose() { }
    }
}
