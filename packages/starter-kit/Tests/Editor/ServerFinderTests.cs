using System;
using System.Collections.Generic;
using System.Text;
using NUnit.Framework;

namespace Acurati.StarterKit.Tests {
    /// <summary>Finding servers: <see cref="ServerFinder"/> over probes that reach scripted servers and the real one.</summary>
    public class ServerFinderTests {
        /// <summary>A transport to a pretend server that answers every query it is sent.</summary>
        sealed class AnsweringTransport : INetworkTransport {
            public byte Version = NetProtocol.Version;
            public uint Id;
            public byte Players, MaxPlayers = 8;
            public string Description = "";
            public bool Silent;
            public int Asked;
            readonly Queue<byte[]> _answers = new();

            public bool HasFailed => false;

            public void Send(byte[] data, int length) {
                Asked++;
                if (Silent || !DiscoveryMessages.TryDecodeQuery(data.AsSpan(0, length), out uint nonce)) return;
                var answer = new byte[NetProtocol.QuerySize];
                int size = DiscoveryMessages.EncodeAnnouncement(answer, nonce, Version, Id, Players, MaxPlayers, Encoding.UTF8.GetBytes(Description));
                _answers.Enqueue(answer.AsSpan(0, size).ToArray());
                // Somebody else's answer on the same address is not ours.
                size = DiscoveryMessages.EncodeAnnouncement(answer, nonce + 1, Version, Id + 1000, 0, 0, default);
                _answers.Enqueue(answer.AsSpan(0, size).ToArray());
            }

            public int Receive(byte[] buffer) {
                if (_answers.Count == 0) return 0;
                byte[] next = _answers.Dequeue();
                next.CopyTo(buffer, 0);
                return next.Length;
            }

            public void Dispose() { }
        }

        [Test]
        public void ServersAreFoundOnceAndForgottenWhenTheyGoQuiet() {
            var mill = new AnsweringTransport { Id = 7, Players = 2, Description = "The old mill" };
            var millAgain = new AnsweringTransport { Id = 7, Players = 2, Description = "The old mill" };
            var old = new AnsweringTransport { Id = 9, Version = 6, Description = "Old" };
            using var finder = new ServerFinder(new IServerProbe[] {
                new TransportProbe(mill, "10.0.0.5", 7777),
                // The same server heard at a second address.
                new TransportProbe(millAgain, "192.168.1.5", 7777),
                new TransportProbe(old, "10.0.0.9", 7777),
            });
            finder.Update(0f);
            Assert.That(finder.Servers.Count, Is.EqualTo(2), "one server per id, and nobody else's answers");
            FoundServer found = finder.Servers[0];
            Assert.That((found.Id, found.Host, found.Port), Is.EqualTo((7u, "10.0.0.5", 7777)), "kept at the first address it was heard at");
            Assert.That((found.Players, found.MaxPlayers, found.Description, found.Compatible), Is.EqualTo((2, 8, "The old mill", true)));
            Assert.That(finder.Servers[1].Compatible, Is.False, "a server of protocol 6");

            // Asked once a second.
            finder.Update(0.5f);
            Assert.That(mill.Asked, Is.EqualTo(1));
            finder.Update(1f);
            Assert.That(mill.Asked, Is.EqualTo(2));

            // The old one stops answering: forgotten 3.5 s after it was last heard.
            old.Silent = true;
            for (float now = 1.5f; now <= 4.4f; now += 0.5f) finder.Update(now);
            Assert.That(finder.Servers.Count, Is.EqualTo(2));
            finder.Update(4.6f);
            Assert.That(finder.Servers.Count, Is.EqualTo(1));
            Assert.That(finder.Servers[0].Id, Is.EqualTo(7));
        }

        /// <summary>A transport to the real server of <c>lsk_test</c>, as one peer.</summary>
        sealed class ServerTransport : INetworkTransport {
            readonly TestServer _server;
            readonly Queue<byte[]> _answers = new();

            public ServerTransport(TestServer server) => _server = server;

            public bool HasFailed => false;

            public void Send(byte[] data, int length) {
                _server.Receive(1, data.AsSpan(0, length));
                while (_server.TryPoll(out uint _, out ReadOnlySpan<byte> answer)) _answers.Enqueue(answer.ToArray());
            }

            public int Receive(byte[] buffer) {
                if (_answers.Count == 0) return 0;
                byte[] next = _answers.Dequeue();
                next.CopyTo(buffer, 0);
                return next.Length;
            }

            public void Dispose() { }
        }

        [Test]
        public void TheRealServerAnswersAQuery() {
            using var server = TestServer.OneWorld(12);
            server.SetDescription(Encoding.UTF8.GetBytes("Arena\nTest server"));
            using var finder = new ServerFinder(new IServerProbe[] { new TransportProbe(new ServerTransport(server), "127.0.0.1", 7777) });
            finder.Update(0f);
            Assert.That(finder.Servers.Count, Is.EqualTo(1));
            FoundServer found = finder.Servers[0];
            Assert.That((found.Version, found.Compatible, found.Players, found.MaxPlayers), Is.EqualTo((NetProtocol.Version, true, 0, 12)));
            Assert.That(found.Description, Is.EqualTo("Arena\nTest server"));

            using var rooms = TestServer.Rooms(3, 60, 60);
            rooms.SetDescription(Encoding.UTF8.GetBytes("Rooms"));
            using var roomFinder = new ServerFinder(new IServerProbe[] { new TransportProbe(new ServerTransport(rooms), "127.0.0.1", 7777) });
            roomFinder.Update(0f);
            Assert.That(roomFinder.Servers.Count, Is.EqualTo(1));
            Assert.That((roomFinder.Servers[0].Players, roomFinder.Servers[0].MaxPlayers, roomFinder.Servers[0].Description), Is.EqualTo((0, 0, "Rooms")),
                "a room server: members in all rooms, rooms in use");
        }

        [Test]
        public void AddressesAreSplitIntoHostAndPort() {
            ServerFinder.SplitAddress("example.com:7000", 7777, out string host, out int port);
            Assert.That((host, port), Is.EqualTo(("example.com", 7000)));
            ServerFinder.SplitAddress("example.com", 7777, out host, out port);
            Assert.That((host, port), Is.EqualTo(("example.com", 7777)));
            ServerFinder.SplitAddress("::1", 7777, out host, out port);
            Assert.That((host, port), Is.EqualTo(("::1", 7777)), "an IPv6 address is taken whole");
        }
    }
}
