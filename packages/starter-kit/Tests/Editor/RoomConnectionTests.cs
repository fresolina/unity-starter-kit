using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Acurati.StarterKit.Tests {
    /// <summary>
    /// Lobby and race together: <see cref="RoomConnection"/>s against the real room server of
    /// <c>lsk_test</c>, from making a room to a second race, and the handoff rule on its own.
    /// </summary>
    public class RoomConnectionTests {
        const uint Countdown = 120, RaceLength = 600;

        /// <summary>A room server and players joined by in-memory transports, one tick of delay each way.</summary>
        sealed class Rooms : IDisposable {
            public readonly TestServer Server;
            public readonly uint RaceTicks;
            public readonly List<RoomConnection> Players = new();
            readonly List<QueueTransport> _transports = new();
            /// <summary>Datagrams from the server to drop: (player, bytes).</summary>
            public Func<int, byte[], bool> DropDown;
            /// <summary>The race worlds' hashes, by (room, tick), to check the players' against.</summary>
            public readonly Dictionary<(uint, uint), uint> Truth = new();
            public int Started, Ended;

            public Rooms(uint raceTicks = RaceLength) {
                RaceTicks = raceTicks;
                Server = TestServer.Rooms(99, Countdown, raceTicks);
            }

            public RoomConnection Add(string name) {
                var transport = new QueueTransport();
                // The race's game data for the test rooms: the demo's world, which needs none.
                var player = new RoomConnection(transport, LsktWorldApi.Instance, room => Array.Empty<byte>(), (ulong)(0x1000 + Players.Count)) {
                    Profile = Encoding.ASCII.GetBytes(name),
                };
                player.RaceStarted += race => {
                    race.Clock = null;
                    Started++;
                };
                player.RaceEnded += _ => Ended++;
                Players.Add(player);
                _transports.Add(transport);
                return player;
            }

            public void Step() {
                for (int i = 0; i < Players.Count; i++) {
                    foreach (byte[] datagram in _transports[i].Sent) Server.Receive((uint)i, datagram);
                    _transports[i].Sent.Clear();
                }
                Server.Tick();
                foreach (uint number in Server.RoomNumbers()) {
                    if (Server.TryState(number, out TestServerState state)) Truth[(number, state.Tick)] = state.SyncHash;
                }
                while (Server.TryPoll(out uint peer, out ReadOnlySpan<byte> datagram)) {
                    byte[] bytes = datagram.ToArray();
                    if (DropDown != null && DropDown((int)peer, bytes)) continue;
                    _transports[(int)peer].Inbox.Enqueue(bytes);
                }
                foreach (RoomConnection player in Players) player.Update(NetProtocol.TickDt);
            }

            public void RunUntil(int most, string what, Func<bool> done) {
                for (int i = 0; i < most; i++) {
                    if (done()) return;
                    Step();
                }
                Assert.Fail($"not in {most} ticks: {what}");
            }

            public void Run(int ticks) {
                for (int i = 0; i < ticks; i++) Step();
            }

            /// <summary>The player's race world is the room's race world of the same tick, bit for bit.</summary>
            public void AssertInSync(int player) {
                RaceClient race = Players[player].Race;
                Assert.That(race, Is.Not.Null, $"player {player} is in no race");
                Assert.That(race.ConfirmedWorld, Is.Not.EqualTo(IntPtr.Zero), $"player {player} has no race world");
                uint tick = LsktWorldApi.Instance.Tick(race.ConfirmedWorld);
                uint number = Players[player].Lobby.Room.Number;
                Assert.That(Truth.TryGetValue((number, tick), out uint hash), Is.True, $"the race was never at tick {tick}");
                Assert.That(LsktWorldApi.Instance.SyncHash(race.ConfirmedWorld), Is.EqualTo(hash), $"player {player} differs from the race at tick {tick}");
            }

            public void Dispose() {
                foreach (RoomConnection player in Players) player.Dispose();
                Server.Dispose();
            }
        }

        static bool InRace(RoomConnection player, byte raceNo) =>
            player.Lobby.Room is { Phase: NetProtocol.PhaseRacing } room && room.RaceNo == raceNo && player.Race is { State: NetworkState.Connected } race
            && race.ConfirmedWorld != IntPtr.Zero;

        static int MemberIndex(RoomConnection player) => player.Lobby.Room.You;

        [Test]
        public void RoomConnectionAgainstTheRoomServer() {
            using var rooms = new Rooms();
            RoomConnection anna = rooms.Add("Anna"), bert = rooms.Add("Bert"), cleo = rooms.Add("Cleo");

            // Anna makes a public room for four.
            anna.Lobby.Create(true, 4, new byte[] { 1 }, anna.Profile, new byte[] { 1 });
            rooms.RunUntil(60, "Anna in her room", () => anna.Lobby.State == LobbyState.InRoom);
            uint number = anna.Lobby.Room.Number;
            Assert.That(number, Is.InRange(NetProtocol.RoomFirst, NetProtocol.RoomLast));

            // Bert finds it on the list; Cleo gets a number wrong first.
            bert.Lobby.RequestList(0);
            rooms.RunUntil(120, "the room on the list", () => bert.Lobby.List.Count == 1);
            Assert.That(bert.Lobby.List.Entries[0].Number, Is.EqualTo(number));
            Assert.That(bert.Lobby.List.Entries[0].Listing.ToArray(), Is.EqualTo(anna.Profile), "the test game lists the owner's name");
            bert.Lobby.StopList();
            bert.Lobby.Join(number, bert.Profile, new byte[] { 2 });
            uint wrong = number == NetProtocol.RoomLast ? NetProtocol.RoomFirst : number + 1;
            cleo.Lobby.Join(wrong, cleo.Profile, new byte[] { 3 });
            rooms.RunUntil(60, "Cleo refused", () => cleo.Lobby.State == LobbyState.Denied);
            Assert.That(cleo.Lobby.DeniedReason, Is.EqualTo(NetProtocol.RoomNoRoom));
            cleo.Lobby.Join(number, cleo.Profile, new byte[] { 3 });
            rooms.RunUntil(60, "everyone in the room", () => bert.Lobby.State == LobbyState.InRoom && cleo.Lobby.State == LobbyState.InRoom
                && anna.Lobby.Room.MemberCount == 3);

            // Ready: three of four, so a countdown, then the race on all three.
            foreach (RoomConnection player in rooms.Players) player.Lobby.SetReady(true);
            rooms.RunUntil(60, "the countdown", () => anna.Lobby.Room.Phase == NetProtocol.PhaseCountdown);
            Assert.That(anna.Lobby.Room.CountdownTicks, Is.GreaterThan(0));
            Assert.That(anna.Race, Is.Null);
            byte firstRace = 0;
            rooms.RunUntil((int)Countdown + 120, "racing", () => {
                if (anna.Lobby.Room.Phase != NetProtocol.PhaseRacing) return false;
                firstRace = anna.Lobby.Room.RaceNo;
                return rooms.Players.TrueForAll(p => InRace(p, firstRace));
            });
            Assert.That(rooms.Started, Is.EqualTo(3));
            foreach (RoomConnection player in rooms.Players) {
                Assert.That(player.Race.Slot, Is.EqualTo(MemberIndex(player)), "the slot is the member index");
            }
            rooms.Run(200);
            for (int i = 0; i < 3; i++) rooms.AssertInSync(i);

            // The race ends: everyone is back in the lobby, nobody ready, no race client left.
            rooms.RunUntil((int)rooms.RaceTicks + 120, "the end of the race", () => anna.Lobby.Room.Phase == NetProtocol.PhaseLobby);
            rooms.Run(10);
            Assert.That(rooms.Ended, Is.EqualTo(3));
            foreach (RoomConnection player in rooms.Players) {
                Assert.That(player.Race, Is.Null);
                Assert.That(player.Lobby.Room.Phase, Is.EqualTo(NetProtocol.PhaseLobby));
                foreach (LobbyMember member in player.Lobby.Room.Members) Assert.That(member.Ready, Is.False);
            }

            // A second race whose countdown Cleo never hears: every lobby message to her is lost until
            // the race runs, and she joins it when she hears that it does.
            rooms.DropDown = (player, bytes) => player == 2 && NetProtocol.IsLobbyMessage(bytes[0]);
            foreach (RoomConnection player in rooms.Players) player.Lobby.SetReady(true);
            rooms.RunUntil((int)Countdown + 240, "the second race", () => anna.Lobby.Room.Phase == NetProtocol.PhaseRacing && anna.Lobby.Room.RaceNo != firstRace);
            byte secondRace = anna.Lobby.Room.RaceNo;
            rooms.DropDown = null;
            rooms.RunUntil(180, "everyone in the second race", () => rooms.Players.TrueForAll(p => InRace(p, secondRace)));
            rooms.Run(120);
            for (int i = 0; i < 3; i++) rooms.AssertInSync(i);

            // After the race, Anna kicks Bert, who may not come back for a while.
            rooms.RunUntil((int)rooms.RaceTicks + 120, "the end of the second race", () => anna.Lobby.Room.Phase == NetProtocol.PhaseLobby);
            byte bertIndex = (byte)MemberIndex(bert);
            anna.Lobby.Kick(bertIndex);
            rooms.RunUntil(60, "Bert out", () => bert.Lobby.State == LobbyState.Left);
            bert.Lobby.Join(number, bert.Profile, new byte[] { 2 });
            rooms.RunUntil(60, "Bert refused", () => bert.Lobby.State == LobbyState.Denied);
            Assert.That(bert.Lobby.DeniedReason, Is.EqualTo(NetProtocol.RoomBanned));
            Assert.That(bert.Lobby.DeniedRetrySeconds, Is.GreaterThan(0));

            // Cleo closes the game: she is out of the room at once, not after a timeout.
            cleo.Dispose();
            rooms.RunUntil(10, "Cleo gone", () => anna.Lobby.Room.MemberCount == 1);
        }

        [Test]
        public void APlayerWhoMissesTheLobbyBetweenTwoRacesJoinsTheSecond() {
            using var rooms = new Rooms(raceTicks: 300);
            RoomConnection anna = rooms.Add("Anna"), bert = rooms.Add("Bert");
            anna.Lobby.Create(false, 3, default, anna.Profile, default);
            rooms.RunUntil(60, "Anna in her room", () => anna.Lobby.State == LobbyState.InRoom);
            bert.Lobby.Join(anna.Lobby.Room.Number, bert.Profile, default);
            rooms.RunUntil(60, "Bert in the room", () => bert.Lobby.State == LobbyState.InRoom && anna.Lobby.Room.MemberCount == 2);
            anna.Lobby.SetReady(true);
            bert.Lobby.SetReady(true);
            byte first = 0;
            rooms.RunUntil((int)Countdown + 120, "the first race", () => {
                first = anna.Lobby.Room.RaceNo;
                return InRace(anna, first) && InRace(bert, first);
            });

            // From now until the second race runs, Bert hears nothing of the lobby: he never sees the
            // first race end, so his room still says Racing the first race and his race client stays
            // (silent, once the race is over). The races are short, so his lobby does not give up.
            rooms.DropDown = (player, bytes) => player == 1 && NetProtocol.IsLobbyMessage(bytes[0]);
            RaceClient old = bert.Race;
            rooms.RunUntil((int)rooms.RaceTicks + 120, "the end of the first race", () => anna.Lobby.Room.Phase != NetProtocol.PhaseRacing);
            Assert.That(bert.Race, Is.SameAs(old));
            anna.Lobby.SetReady(true);
            bert.Lobby.SetReady(true);
            rooms.RunUntil((int)Countdown + 240, "the second race", () => anna.Lobby.Room.Phase == NetProtocol.PhaseRacing && anna.Lobby.Room.RaceNo != first);
            Assert.That(bert.Race, Is.SameAs(old), "the old race client was not kept while the lobby was silent");
            byte second = anna.Lobby.Room.RaceNo;
            rooms.DropDown = null;
            rooms.RunUntil(180, "Bert in the second race", () => InRace(bert, second));
            Assert.That(bert.Race, Is.Not.SameAs(old), "a new race number alone is a new race");
            Assert.That(old.PredictedWorld, Is.EqualTo(IntPtr.Zero), "the old race client was not disposed");
            rooms.Run(120);
            rooms.AssertInSync(1);
        }

        [Test]
        public void RaceNumberZeroIsARace() {
            // The room's 256th race is number 0, the first this member sees: it must start one.
            var transport = new QueueTransport();
            using var player = new RoomConnection(transport, LsktWorldApi.Instance, room => Array.Empty<byte>(), 5);
            RaceClient started = null;
            player.RaceStarted += race => started = race;
            player.Lobby.Join(123_456, default, default);
            player.Update(NetProtocol.TickDt);
            Assert.That(RoomMessages.TryDecodeRequestHeader(transport.Sent[0], out RoomHeader join), Is.True);

            var room = new RoomView { Number = 123_456, Revision = 9, Phase = NetProtocol.PhaseRacing, RaceNo = 0, You = 2, Max = 4 };
            LobbyMember me = room.AddMember();
            me.Index = 2;
            me.Flags = NetProtocol.MemberInRace;
            var buffer = new byte[NetProtocol.MaxDatagram];
            int length = RoomMessages.EncodeState(buffer, player.Lobby.Nonce, join.Seq, room);
            transport.Inbox.Enqueue(buffer.AsSpan(0, length).ToArray());
            player.Update(NetProtocol.TickDt);
            Assert.That(started, Is.Not.Null);
            Assert.That(player.Race, Is.SameAs(started));
            Assert.That(player.Race.State, Is.EqualTo(NetworkState.Connecting));
            // Its hello went out on the same transport.
            Assert.That(transport.Sent.Exists(d => d[0] == NetProtocol.Hello), Is.True);

            // A game that cannot race it is asked once, not every frame, and waits in the lobby.
            var declined = new QueueTransport();
            int asked = 0;
            using var watcher = new RoomConnection(declined, LsktWorldApi.Instance, _ => {
                asked++;
                return null;
            }, 6);
            watcher.Lobby.Join(123_456, default, default);
            watcher.Update(NetProtocol.TickDt);
            RoomMessages.TryDecodeRequestHeader(declined.Sent[0], out join);
            length = RoomMessages.EncodeState(buffer, watcher.Lobby.Nonce, join.Seq, room);
            for (int i = 0; i < 5; i++) {
                declined.Inbox.Enqueue(buffer.AsSpan(0, length).ToArray());
                watcher.Update(NetProtocol.TickDt);
            }
            Assert.That(asked, Is.EqualTo(1));
            Assert.That(watcher.Race, Is.Null);

            // Nor every frame when the library cannot make the world of what it is given.
            var refused = new QueueTransport();
            using var stuck = new RoomConnection(refused, LsktWorldApi.Instance, _ => new byte[4], 7);
            stuck.Lobby.Join(123_456, default, default);
            stuck.Update(NetProtocol.TickDt);
            RoomMessages.TryDecodeRequestHeader(refused.Sent[0], out join);
            length = RoomMessages.EncodeState(buffer, stuck.Lobby.Nonce, join.Seq, room);
            LogAssert.Expect(LogType.Exception, new Regex("takes 3 bytes, not 4"));
            for (int i = 0; i < 5; i++) {
                refused.Inbox.Enqueue(buffer.AsSpan(0, length).ToArray());
                stuck.Update(NetProtocol.TickDt);
            }
            Assert.That(stuck.Race, Is.Null);
        }
    }
}
