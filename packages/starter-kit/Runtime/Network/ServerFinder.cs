using System;
using System.Collections.Generic;
using System.Text;

namespace Acurati.StarterKit {
    /// <summary>A server a <see cref="ServerFinder"/> has heard (PROTOCOL.md, "Discovery").</summary>
    public sealed class FoundServer {
        /// <summary>Random per server process: one server heard at two addresses is one server, kept at the first.</summary>
        public uint Id;
        public string Host;
        public int Port;
        public byte Version;
        /// <summary>It speaks this client's protocol version: one that does not cannot be joined.</summary>
        public bool Compatible;
        /// <summary>Players and slots on a one-world server; members in all rooms and rooms in use on a room server.</summary>
        public int Players, MaxPlayers;
        /// <summary>The description as UTF-8 text; what it says is up to the game.</summary>
        public string Description;
        public byte[] DescriptionBytes;
        /// <summary>From the last question to its answer.</summary>
        public float RoundTripMs;
        /// <summary>When it last answered, in the time given to <see cref="ServerFinder.Update"/>.</summary>
        public float LastHeard;
    }

    /// <summary>
    /// Finds servers: asks once a second, through its probes, and keeps a list of those that
    /// answer; one not heard for <see cref="ForgetAfter"/> seconds is dropped. On desktop it asks
    /// this computer, every local network's broadcast address and the known hosts over UDP; on
    /// WebGL, where browsers cannot broadcast, one WebTransport session per known host. Call
    /// <see cref="Update"/> every frame.
    /// </summary>
    public sealed class ServerFinder : IDisposable {
        public const float AskInterval = 1f;
        public const float ForgetAfter = 3.5f;

        readonly IServerProbe[] _probes;
        readonly float[] _askedAt;
        readonly List<FoundServer> _servers = new();
        readonly byte[] _query = new byte[NetProtocol.QuerySize];
        readonly byte[] _receive = new byte[2048];
        readonly uint _nonce;
        float _nextAsk = float.NegativeInfinity;

        /// <param name="knownHosts">Servers elsewhere, as <c>host</c> or <c>host:port</c> (the port <paramref name="udpPort"/> or <paramref name="webPort"/> when none is named).</param>
        /// <param name="certificateHash">WebGL: the SHA-256 of a self-signed development server's certificate; empty for a trusted one.</param>
        public ServerFinder(IReadOnlyList<string> knownHosts, int udpPort, int webPort, string certificateHash = "")
            : this(PlatformProbes(knownHosts, udpPort, webPort, certificateHash)) { }

        /// <summary>A finder over the given probes (disposed with it).</summary>
        public ServerFinder(IReadOnlyList<IServerProbe> probes) {
            _probes = new IServerProbe[probes.Count];
            for (int i = 0; i < _probes.Length; i++) _probes[i] = probes[i];
            _askedAt = new float[_probes.Length];
            _nonce = (uint)Guid.NewGuid().GetHashCode();
            DiscoveryMessages.EncodeQuery(_query, _nonce);
        }

        /// <summary>The servers that answer, in the order they were found.</summary>
        public IReadOnlyList<FoundServer> Servers => _servers;

        /// <summary>Asks again when it is time, and takes in the answers. <paramref name="now"/> is in seconds, unscaled.</summary>
        public void Update(float now) {
            if (now >= _nextAsk) {
                _nextAsk = now + AskInterval;
                for (int i = 0; i < _probes.Length; i++) {
                    _probes[i].Ask(_query);
                    _askedAt[i] = now;
                }
            }
            for (int i = 0; i < _probes.Length; i++) {
                while (_probes[i].TryReceive(_receive, out int length, out string host, out int port)) {
                    // Not an answer, or not to us.
                    if (!DiscoveryMessages.TryDecodeAnnouncement(_receive.AsSpan(0, length), out Announcement server) || server.Nonce != _nonce) continue;
                    Hear(server, host, port, now, now - _askedAt[i]);
                }
            }
            for (int i = _servers.Count - 1; i >= 0; i--) {
                if (now - _servers[i].LastHeard > ForgetAfter) _servers.RemoveAt(i);
            }
        }

        /// <summary>Closes every probe.</summary>
        public void Dispose() {
            foreach (IServerProbe probe in _probes) probe.Dispose();
        }

        void Hear(in Announcement answer, string host, int port, float now, float roundTrip) {
            FoundServer server = null;
            foreach (FoundServer known in _servers) {
                if (known.Id == answer.Id) {
                    server = known;
                    break;
                }
            }
            if (server == null) {
                // The address it is first heard at stays, though it may answer from others too.
                server = new FoundServer { Id = answer.Id, Host = host, Port = port };
                _servers.Add(server);
            }
            server.Version = answer.Version;
            server.Compatible = answer.Version == NetProtocol.Version;
            server.Players = answer.Players;
            server.MaxPlayers = answer.MaxPlayers;
            if (server.DescriptionBytes == null || !answer.Description.SequenceEqual(server.DescriptionBytes)) {
                server.DescriptionBytes = answer.Description.ToArray();
                server.Description = Encoding.UTF8.GetString(server.DescriptionBytes);
            }
            server.RoundTripMs = roundTrip * 1000f;
            server.LastHeard = now;
        }

        /// <summary>Splits <c>host:port</c>; without a port it is <paramref name="defaultPort"/>.</summary>
        public static void SplitAddress(string address, int defaultPort, out string host, out int port) {
            host = address;
            port = defaultPort;
            int colon = address.LastIndexOf(':');
            // One colon only: an IPv6 address has several and is taken whole.
            if (colon > 0 && address.IndexOf(':') == colon && ushort.TryParse(address.Substring(colon + 1), out ushort given)) {
                host = address.Substring(0, colon);
                port = given;
            }
        }

        static IReadOnlyList<IServerProbe> PlatformProbes(IReadOnlyList<string> knownHosts, int udpPort, int webPort, string certificateHash) {
#if UNITY_WEBGL && !UNITY_EDITOR
            var probes = new List<IServerProbe>();
            if (knownHosts != null) {
                foreach (string known in knownHosts) {
                    if (string.IsNullOrWhiteSpace(known)) continue;
                    SplitAddress(known.Trim(), webPort, out string host, out int port);
                    probes.Add(new TransportProbe(new WebTransportTransport(host, port, certificateHash), host, port));
                }
            }
            return probes;
#else
            return new IServerProbe[] { new UdpBroadcastProbe(knownHosts, udpPort) };
#endif
        }
    }
}
