using System;

namespace Acurati.StarterKit {
    /// <summary>
    /// One transport to a server, shared by a <see cref="LobbyClient"/> and a <see cref="RaceClient"/>:
    /// every datagram that arrives goes to the one its type byte names (PROTOCOL.md, "One socket
    /// for lobby and race"): 0x81 to 0x86 to <see cref="Race"/>, 0x87 to
    /// <see cref="AnnouncementReceived"/>, 0x88 to 0x8D to <see cref="Lobby"/>, anything else is
    /// dropped. It counts the traffic, for the debug views.
    /// <para>
    /// Per frame, in this order: <see cref="Receive"/>, the lobby's and the race's
    /// <c>Update</c>, then <see cref="Flush"/>. Allocates nothing.
    /// </para>
    /// </summary>
    public sealed class NetworkLink : IDisposable {
        /// <summary>The receive buffer on WebGL, where a datagram is at most a QUIC datagram anyway.</summary>
        public const int WebReceiveBuffer = 2048;
        /// <summary>
        /// The receive buffer on desktop: the largest UDP datagram. A server sends an events
        /// message whose first tick does not fit <see cref="NetProtocol.MaxDatagram"/> whole; a
        /// smaller buffer would drop it, and the client could never get past that tick.
        /// </summary>
        public const int UdpReceiveBuffer = 65536;

        readonly byte[] _receive;
        readonly byte[] _send = new byte[NetProtocol.MaxDatagram];
        readonly bool _ownsTransport;
        NetworkTraffic _traffic, _lobbyTraffic, _raceTraffic;

        /// <param name="ownsTransport">Whether disposing of this link disposes of the transport too.</param>
        /// <param name="receiveBuffer">Bytes of the largest datagram to take; 0 for the platform's (<see cref="UdpReceiveBuffer"/>, <see cref="WebReceiveBuffer"/> on WebGL).</param>
        public NetworkLink(INetworkTransport transport, bool ownsTransport = true, int receiveBuffer = 0) {
            Transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _ownsTransport = ownsTransport;
#if UNITY_WEBGL && !UNITY_EDITOR
            const int platform = WebReceiveBuffer;
#else
            const int platform = UdpReceiveBuffer;
#endif
            _receive = new byte[receiveBuffer > 0 ? receiveBuffer : platform];
        }

        /// <summary>The transport; null once this link is disposed of.</summary>
        public INetworkTransport Transport { get; private set; }
        /// <summary>True once the transport cannot be used any more.</summary>
        public bool HasFailed => Transport == null || Transport.HasFailed;
        /// <summary>Gets the lobby messages; may be null.</summary>
        public LobbyClient Lobby { get; set; }
        /// <summary>Gets the race messages; may be null.</summary>
        public RaceClient Race { get; set; }

        /// <summary>Gets a server's answer to a query sent on this link. Valid only during the call.</summary>
        public delegate void AnnouncementHandler(in Announcement server);
        /// <summary>Gets every server answer (0x87) that arrives on this link.</summary>
        public AnnouncementHandler AnnouncementReceived { get; set; }

        /// <summary>Everything through this link, lobby and race together: what a debug view shows of the one socket.</summary>
        public NetworkTraffic Traffic => _traffic;
        /// <summary>The lobby's share of <see cref="Traffic"/>.</summary>
        public NetworkTraffic LobbyTraffic => _lobbyTraffic;
        /// <summary>The race's share of <see cref="Traffic"/>.</summary>
        public NetworkTraffic RaceTraffic => _raceTraffic;
        /// <summary>Datagrams of no type this link knows.</summary>
        public int Dropped { get; private set; }

        /// <summary>Takes everything that has arrived and hands each datagram to the client its type names.</summary>
        public void Receive() {
            if (Transport == null) return;
            int length;
            while ((length = Transport.Receive(_receive)) > 0) {
                Route(new ReadOnlySpan<byte>(_receive, 0, length));
                if (Transport == null) return;
            }
        }

        /// <summary>Routes one datagram as if it had arrived (for tests and wrapped transports).</summary>
        public void Route(ReadOnlySpan<byte> datagram) {
            if (datagram.Length == 0) return;
            _traffic.CountIn(datagram.Length);
            byte type = datagram[0];
            if (NetProtocol.IsRaceMessage(type)) {
                _raceTraffic.CountIn(datagram.Length);
                Race?.Receive(datagram);
            } else if (NetProtocol.IsLobbyMessage(type)) {
                _lobbyTraffic.CountIn(datagram.Length);
                Lobby?.Receive(datagram);
            } else if (type == NetProtocol.Server) {
                if (AnnouncementReceived != null && DiscoveryMessages.TryDecodeAnnouncement(datagram, out Announcement server)) {
                    AnnouncementReceived(server);
                }
            } else {
                Dropped++;
            }
        }

        /// <summary>Sends what the lobby has to say, then what the race has.</summary>
        public void Flush() {
            if (Lobby != null) {
                while (Lobby.Outgoing.TryDequeue(out byte[] data, out int length)) {
                    _lobbyTraffic.CountOut(length);
                    SendRaw(data, length);
                }
            }
            if (Race != null) {
                while (Race.Outgoing.TryDequeue(out byte[] data, out int length)) {
                    _raceTraffic.CountOut(length);
                    SendRaw(data, length);
                }
            }
        }

        /// <summary>Sends one datagram now (a farewell, a query), counted in <see cref="Traffic"/>.</summary>
        public void Send(ReadOnlySpan<byte> datagram) {
            if (Transport == null) return;
            datagram.CopyTo(_send);
            SendRaw(_send, datagram.Length);
        }

        void SendRaw(byte[] data, int length) {
            if (Transport == null) return;
            _traffic.CountOut(length);
            Transport.Send(data, length);
        }

        /// <summary>Lets go of the transport, disposing of it if this link owns it. Sends nothing: say goodbye first.</summary>
        public void Dispose() {
            if (Transport == null) return;
            if (_ownsTransport) Transport.Dispose();
            Transport = null;
            Lobby = null;
            Race = null;
            AnnouncementReceived = null;
        }
    }
}
