using System;
using System.Collections.Generic;
using System.Text;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Acurati.StarterKit.Tests {
    /// <summary>
    /// The C# lobby client: the unit tests of <c>lobby.rs</c>, ported, and a differential test that
    /// drives it and the Rust <c>LobbyClient</c> with one scripted server and requires every
    /// datagram and everything they hold to be the same.
    /// </summary>
    public class LobbyClientTests {
        [NoAutoStaticsCleanup] // A constant.
        static readonly byte[] Me = Encoding.ASCII.GetBytes("me");

        static List<(RoomHeader header, RoomRequest request)> Sent(LobbyClient client) {
            var sent = new List<(RoomHeader, RoomRequest)>();
            while (client.Outgoing.TryDequeue(out byte[] data, out int length)) {
                var bytes = new ReadOnlySpan<byte>(data, 0, length);
                Assert.That(RoomMessages.TryDecodeRequestHeader(bytes, out RoomHeader header), Is.True);
                var request = new RoomRequest();
                Assert.That(RoomMessages.TryDecodeRequest(header.Op, bytes.Slice(NetProtocol.RoomRequestHeader), request), Is.True);
                sent.Add((header, request));
            }
            return sent;
        }

        static byte[] State(uint nonce, ushort applied, ushort revision) {
            var room = new RoomView { Number = 123_456, Revision = revision, Phase = NetProtocol.PhaseLobby, Max = 4 };
            LobbyMember member = room.AddMember();
            member.Profile.Set(Me);
            var buffer = new byte[NetProtocol.MaxDatagram];
            int length = RoomMessages.EncodeState(buffer, nonce, applied, room);
            return buffer.AsSpan(0, length).ToArray();
        }

        /// <summary>A client in a room, with nothing queued.</summary>
        static LobbyClient InRoom() {
            var client = new LobbyClient(42);
            client.Join(123_456, Me, default);
            client.Update(0f);
            var join = Sent(client);
            Assert.That(join.Count, Is.EqualTo(1));
            Assert.That(client.Receive(State(client.Nonce, join[0].header.Seq, 1)), Is.True);
            Assert.That(client.State, Is.EqualTo(LobbyState.InRoom));
            Assert.That(client.Pending, Is.EqualTo(0));
            return client;
        }

        [Test]
        public void CarChangesAreCoalescedAndReadyKeepsItsPlace() {
            LobbyClient client = InRoom();
            client.Update(1f);
            Sent(client);
            for (byte car = 0; car < 8; car++) client.SetProfile(new[] { car });
            client.Update(0f);
            // The first change is on the wire; the other seven are one request behind it.
            Assert.That(client.Pending, Is.EqualTo(2));
            var first = Sent(client);
            Assert.That(first.Count, Is.EqualTo(1));
            Assert.That(first[0].request.Profile.ToArray(), Is.EqualTo(new byte[] { 0 }));
            // The server handles the first: the second, now the head, carries the newest car.
            client.Receive(State(client.Nonce, first[0].header.Seq, 2));
            client.Update(0f);
            var second = Sent(client).FindAll(s => s.request.Op == NetProtocol.OpProfile);
            Assert.That(second.Count, Is.EqualTo(1));
            Assert.That(second[0].request.Profile.ToArray(), Is.EqualTo(new byte[] { 7 }));

            // Ready, then a car, then Ready again: the second Ready is not merged into the first,
            // and a third replaces the second.
            client = InRoom();
            client.SetReady(true);
            client.SetProfile(new byte[] { 1 });
            client.SetReady(false);
            client.SetReady(true);
            Assert.That(client.Pending, Is.EqualTo(3));
            var ops = new List<string>();
            for (int i = 0; i < 3; i++) {
                client.Update(0f);
                var sent = Sent(client).FindAll(s => s.request.Op != NetProtocol.OpKeepalive);
                Assert.That(sent.Count, Is.EqualTo(1));
                RoomRequest r = sent[0].request;
                ops.Add(r.Op == NetProtocol.OpReady ? $"ready {r.Ready}" : $"profile {r.Profile.Span[0]}");
                client.Receive(State(client.Nonce, sent[0].header.Seq, (ushort)(2 + i)));
            }
            Assert.That(ops, Is.EqualTo(new[] { "ready True", "profile 1", "ready True" }));
        }

        [Test]
        public void AStateCountsOnlyFromTheCurrentMembershipAndAfterTheJoin() {
            var client = new LobbyClient(7);
            client.Join(123_456, Me, default);
            uint first = client.Nonce;
            client.Update(0f);
            ushort seq = Sent(client)[0].header.Seq;
            // Joining another room before the first answered: a late state of the first is ignored.
            client.Join(654_321, Me, default);
            Assert.That(client.Nonce, Is.Not.EqualTo(first));
            client.Receive(State(first, seq, 1));
            Assert.That(client.State, Is.EqualTo(LobbyState.Joining));
            Assert.That(client.Room, Is.Null);

            client.Update(0f);
            seq = Sent(client)[0].header.Seq;
            // A state of this membership that does not yet include the join does not count either.
            client.Receive(State(client.Nonce, (ushort)(seq - 1), 1));
            Assert.That(client.State, Is.EqualTo(LobbyState.Joining));
            client.Receive(State(client.Nonce, seq, 1));
            Assert.That(client.State, Is.EqualTo(LobbyState.InRoom));
            // An older revision arriving late does not replace a newer one.
            client.Receive(State(client.Nonce, seq, 5));
            client.Receive(State(client.Nonce, seq, 4));
            Assert.That(client.Room.Revision, Is.EqualTo(5));
        }

        [Test]
        public void FarewellIsALeaveAndLeavesAtOnce() {
            LobbyClient client = InRoom();
            var buffer = new byte[NetProtocol.MaxDatagram];
            int length = client.Farewell(buffer);
            Assert.That(RoomMessages.TryDecodeRequestHeader(buffer.AsSpan(0, length), out RoomHeader header), Is.True);
            Assert.That(header.Nonce, Is.EqualTo(client.Nonce));
            Assert.That(header.Op, Is.EqualTo(NetProtocol.OpLeave));
            Assert.That(client.State, Is.EqualTo(LobbyState.Left));
            Assert.That(client.Farewell(buffer), Is.EqualTo(0));
        }

        [Test]
        public void ARequestIsResentUntilAnsweredAndADeniedJoinStops() {
            var client = new LobbyClient(3);
            client.Join(100_000, Me, default);
            int sends = 0;
            ushort seq = 0;
            for (int i = 0; i < 80; i++) {
                client.Update(1f / 60f);
                foreach ((RoomHeader header, RoomRequest _) in Sent(client)) {
                    sends++;
                    seq = header.Seq;
                }
            }
            // At once, 0.15 s later, 0.3 s after that, then 0.6 s after that: about 1.1 s in.
            Assert.That(sends, Is.EqualTo(4));
            var denied = new byte[16];
            int length = RoomMessages.EncodeDenied(denied, client.Nonce, seq, NetProtocol.RoomNoRoom, 0);
            Assert.That(client.Receive(denied.AsSpan(0, length)), Is.True);
            Assert.That(client.State, Is.EqualTo(LobbyState.Denied));
            Assert.That((client.DeniedReason, client.DeniedRetrySeconds), Is.EqualTo((NetProtocol.RoomNoRoom, (byte)0)));
            client.Update(2f);
            Assert.That(Sent(client), Is.Empty);
            // Race messages are not the lobby's.
            Assert.That(client.Receive(new byte[] { NetProtocol.Events, 0, 0 }), Is.False);
        }

        // ------------------------------------------------------------------------------------------
        // Differential: the C# lobby client and the Rust one, driven by one scripted server.
        // ------------------------------------------------------------------------------------------

        /// <summary>The two clients side by side; every frame compared.</summary>
        sealed class Pair : IDisposable {
            public readonly RustLobbyClient Rust;
            public readonly LobbyClient CSharp;
            public int Frame;
            /// <summary>The newest numbered request sent (the head of the queue on the wire).</summary>
            public ushort HeadSeq;
            public byte HeadOp;
            readonly byte[] _buffer = new byte[NetProtocol.MaxDatagram];

            public Pair(ulong seed, ushort startSeq) {
                Rust = new RustLobbyClient(seed);
                CSharp = new LobbyClient(seed);
                if (startSeq != 1) {
                    Rust.StartSeq(startSeq);
                    CSharp.StartSeqForTests(startSeq);
                }
                Compare();
            }

            public uint Nonce => CSharp.Nonce;

            public void Deliver(byte[] datagram) {
                bool rust = Rust.Receive(datagram);
                bool csharp = CSharp.Receive(datagram);
                Assert.That(csharp, Is.EqualTo(rust), $"frame {Frame}: whose message it is");
            }

            public void Do(Action<RustLobbyClient> rust, Action<LobbyClient> csharp) {
                rust(Rust);
                csharp(CSharp);
            }

            /// <summary>One frame: both update, then what they sent and what they hold must be the same.</summary>
            public void Step(float dt = 1f / 60f) {
                Rust.Update(dt);
                CSharp.Update(dt);
                while (true) {
                    int rustLength = Rust.PollSend(_buffer);
                    byte[] rust = _buffer.AsSpan(0, rustLength).ToArray();
                    bool csharpSent = CSharp.Outgoing.TryDequeue(out byte[] data, out int length);
                    byte[] csharp = csharpSent ? data.AsSpan(0, length).ToArray() : Array.Empty<byte>();
                    Assert.That(Hex(csharp), Is.EqualTo(Hex(rust)), $"frame {Frame}: a datagram");
                    if (rustLength == 0) break;
                    if (RoomMessages.TryDecodeRequestHeader(rust, out RoomHeader header) && NetProtocol.IsSequencedOp(header.Op)) {
                        HeadSeq = header.Seq;
                        HeadOp = header.Op;
                    }
                }
                Compare();
                Frame++;
            }

            public void Run(int frames, float dt = 1f / 60f) {
                for (int i = 0; i < frames; i++) Step(dt);
            }

            void Compare() {
                string where = $"frame {Frame}";
                Assert.That(CSharp.State, Is.EqualTo(Rust.State), $"{where}: state");
                Assert.That(CSharp.Nonce, Is.EqualTo(Rust.Nonce), $"{where}: nonce");
                Assert.That(CSharp.Pending, Is.EqualTo(Rust.Pending), $"{where}: pending");
                Assert.That((CSharp.DeniedReason, CSharp.DeniedRetrySeconds), Is.EqualTo(Rust.Denied), $"{where}: denial");
                bool rustRoom = Rust.Room(out ushort revision, out byte phase, out byte raceNo, out byte you, out uint countdown, out uint members);
                RoomView room = CSharp.Room;
                Assert.That(room != null, Is.EqualTo(rustRoom), $"{where}: in a room");
                if (room != null) {
                    Assert.That((room.Revision, room.Phase, room.RaceNo, room.You, room.CountdownTicks, (uint)room.MemberCount),
                        Is.EqualTo((revision, phase, raceNo, you, countdown, members)), $"{where}: room (revision, phase, race, you, countdown, members)");
                    int length = RoomMessages.EncodeState(_buffer, CSharp.Nonce, 0, room);
                    Assert.That(Hex(_buffer.AsSpan(0, length).ToArray()), Is.EqualTo(Hex(Rust.RoomBytes())), $"{where}: everything in the room");
                }
                int list = RoomMessages.EncodeList(_buffer, CSharp.Nonce, CSharp.List);
                Assert.That(Hex(_buffer.AsSpan(0, list).ToArray()), Is.EqualTo(Hex(Rust.ListBytes())), $"{where}: the list");
                byte[] catalog = Rust.Catalog();
                Assert.That(CSharp.Catalog == null, Is.EqualTo(catalog == null), $"{where}: has a catalogue");
                if (catalog != null) Assert.That(CSharp.Catalog.ToArray(), Is.EqualTo(catalog), $"{where}: the catalogue");
            }

            public void Dispose() => Rust.Dispose();
        }

        static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();

        static byte[] Encode(Func<byte[], int> encode) {
            var buffer = new byte[NetProtocol.MaxDatagram];
            return buffer.AsSpan(0, encode(buffer)).ToArray();
        }

        static byte[] Challenge(uint nonce, uint token) => Encode(b => RoomMessages.EncodeChallenge(b, nonce, token));
        static byte[] Denied(uint nonce, ushort seq, byte reason, byte retry = 0) => Encode(b => RoomMessages.EncodeDenied(b, nonce, seq, reason, retry));
        static byte[] Left(uint nonce, ushort seq) => Encode(b => RoomMessages.EncodeLeft(b, nonce, seq));
        static byte[] Catalog(uint nonce, byte[] bytes) => Encode(b => RoomMessages.EncodeCatalog(b, nonce, bytes));

        static byte[] Room(uint nonce, ushort applied, ushort revision, byte phase = NetProtocol.PhaseLobby, uint countdown = 0, byte raceNo = 0, int members = 2) {
            var room = new RoomView { Number = 482_913, Revision = revision, Phase = phase, CountdownTicks = countdown, RaceNo = raceNo, You = 1, Owner = 0, Max = 4, Public = true };
            room.Settings.Set(new byte[] { 1, 2 });
            for (int i = 0; i < members; i++) {
                LobbyMember member = room.AddMember();
                member.Index = (byte)i;
                member.Flags = (byte)(i == 0 ? NetProtocol.MemberOwner : NetProtocol.MemberReady);
                member.Profile.Set(Encoding.ASCII.GetBytes($"player {i}"));
                member.Bytes.Set(new[] { (byte)i });
            }
            return Encode(b => RoomMessages.EncodeState(b, nonce, applied, room));
        }

        static byte[] List(uint nonce, ushort page) {
            var list = new RoomList { Page = page, Total = 31 };
            for (int i = 0; i < 3; i++) {
                ListEntry entry = list.Add();
                entry.Number = 100_000 + (uint)i;
                entry.Members = (byte)(i + 1);
                entry.Max = 8;
                entry.Listing.Set(Encoding.ASCII.GetBytes($"room {i}"));
            }
            return Encode(b => RoomMessages.EncodeList(b, nonce, list));
        }

        /// <summary>Every rule of the lobby client the server can make it meet, in one script.</summary>
        static void Script(Pair p) {
            byte[] settings = { 1, 2 };
            // ROOM_VERSION while Idle: refused before anything was asked.
            p.Deliver(Denied(p.Nonce, 0, NetProtocol.RoomVersion));
            p.Step();

            // Create, and a challenge while two more requests are queued behind it.
            p.Do(r => r.Create(true, 4, settings, Me, new byte[] { 3 }), c => c.Create(true, 4, settings, Me, new byte[] { 3 }));
            p.Step();
            p.Do(r => r.SetReady(true), c => c.SetReady(true));
            p.Do(r => r.SetProfile(Encoding.ASCII.GetBytes("me 2")), c => c.SetProfile(Encoding.ASCII.GetBytes("me 2")));
            p.Run(5);
            p.Deliver(Challenge(p.Nonce, 0x5555));
            p.Step();
            ushort create = p.HeadSeq;
            // A state of another membership, then one that does not yet include the create, then the room.
            p.Deliver(Room(p.Nonce + 1, create, 3));
            p.Deliver(Room(p.Nonce, (ushort)(create - 1), 3));
            p.Step();
            p.Deliver(Room(p.Nonce, create, 3));
            p.Run(3);
            // An older revision still moves applied and the queue on.
            p.Deliver(Room(p.Nonce, p.HeadSeq, 2));
            p.Run(3);
            // A denial of a request that is not the head is nothing; of the head (not a create or join), it is dropped.
            p.Deliver(Denied(p.Nonce, (ushort)(p.HeadSeq + 5), NetProtocol.RoomBadRequest));
            p.Step();
            p.Deliver(Denied(p.Nonce, p.HeadSeq, NetProtocol.RoomNotOwner));
            p.Run(40);
            // Settings, member bytes, a kick; keep-alives run all along.
            p.Do(r => r.SetSettings(false, 3, new byte[] { 9 }), c => c.SetSettings(false, 3, new byte[] { 9 }));
            p.Do(r => r.SetMemberBytes(new byte[] { 4, 4 }), c => c.SetMemberBytes(new byte[] { 4, 4 }));
            p.Do(r => r.Kick(1), c => c.Kick(1));
            for (int i = 0; i < 3; i++) {
                p.Run(10);
                p.Deliver(Room(p.Nonce, p.HeadSeq, (ushort)(4 + i)));
            }
            // A countdown runs down between states.
            p.Deliver(Room(p.Nonce, p.HeadSeq, 10, NetProtocol.PhaseCountdown, 300));
            p.Run(70);
            p.Deliver(Room(p.Nonce, p.HeadSeq, 10, NetProtocol.PhaseCountdown, 200));
            p.Run(30, 0.05f);
            p.Deliver(Room(p.Nonce, p.HeadSeq, 11, NetProtocol.PhaseRacing, 0, 1));
            p.Run(10);
            // ROOM_VERSION in a room.
            p.Deliver(Denied(p.Nonce, 0, NetProtocol.RoomVersion));
            p.Run(10);

            // The list and the catalogue while wanted, and after.
            p.Do(r => r.RequestList(2), c => c.RequestList(2));
            p.Do(r => r.RequestCatalog(), c => c.RequestCatalog());
            p.Run(30);
            p.Deliver(Challenge(p.Nonce, 0x6666));
            p.Run(70);
            p.Deliver(List(p.Nonce, 2));
            p.Deliver(List(p.Nonce + 1, 3));
            p.Deliver(Catalog(p.Nonce, Encoding.ASCII.GetBytes("maps")));
            p.Run(70);
            p.Do(r => r.StopList(), c => c.StopList());
            p.Do(r => r.RequestCatalog(), c => c.RequestCatalog());
            p.Run(70);

            // Join, and left: kicked or the room closed.
            p.Do(r => r.Join(482_913, Me, default), c => c.Join(482_913, Me, default));
            p.Run(2);
            p.Deliver(Room(p.Nonce, p.HeadSeq, 1));
            p.Run(30);
            p.Deliver(Left(p.Nonce, p.HeadSeq));
            p.Run(10);

            // Memberships one after another: the nonces drawn, and the four retired ones.
            for (int i = 0; i < 6; i++) {
                if (i % 2 == 0) p.Do(r => r.Join(100_001, Me, default), c => c.Join(100_001, Me, default));
                else p.Do(r => r.Create(false, 2, default, Me, default), c => c.Create(false, 2, default, Me, default));
                p.Run(3);
            }
            p.Deliver(Room(p.Nonce, p.HeadSeq, 1));
            p.Run(5);
            // A join refused, then a leave through the queue, then a farewell.
            p.Do(r => r.Join(100_002, Me, default), c => c.Join(100_002, Me, default));
            p.Run(2);
            p.Deliver(Denied(p.Nonce, p.HeadSeq, NetProtocol.RoomBanned, 200));
            p.Run(5);
            p.Do(r => r.Join(100_003, Me, default), c => c.Join(100_003, Me, default));
            p.Run(2);
            p.Deliver(Room(p.Nonce, p.HeadSeq, 1));
            p.Do(r => r.Leave(), c => c.Leave());
            p.Run(5);
            p.Deliver(Left(p.Nonce, p.HeadSeq));
            p.Run(5);
            p.Do(r => r.Join(100_004, Me, default), c => c.Join(100_004, Me, default));
            p.Run(2);
            var rustFarewell = new byte[NetProtocol.MaxDatagram];
            var csharpFarewell = new byte[NetProtocol.MaxDatagram];
            int rustLength = p.Rust.Farewell(rustFarewell);
            int csharpLength = p.CSharp.Farewell(csharpFarewell);
            Assert.That(Hex(csharpFarewell.AsSpan(0, csharpLength).ToArray()), Is.EqualTo(Hex(rustFarewell.AsSpan(0, rustLength).ToArray())), "the farewell");
            p.Run(5);

            // Fifteen seconds of silence: the server is gone.
            p.Do(r => r.Join(100_005, Me, default), c => c.Join(100_005, Me, default));
            p.Run(2);
            p.Deliver(Room(p.Nonce, p.HeadSeq, 1));
            p.Run(160, 0.1f);
            Assert.That(p.CSharp.State, Is.EqualTo(LobbyState.Disconnected), "the script did not reach the silence");
        }

        [Test]
        public void LobbyClientMatchesTheRustClient() {
            using var pair = new Pair(0xC0FFEE, 1);
            Script(pair);
        }

        [Test]
        public void LobbyClientMatchesTheRustClientWhenSequenceNumbersWrap() {
            using var pair = new Pair(0xBADCAFE, 65530);
            Script(pair);
            Assert.That(pair.HeadSeq, Is.LessThan(100), "the numbers did not wrap");
        }
    }
}
