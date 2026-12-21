using System;
using System.Collections.Generic;
#if !(UNITY_WEBGL && !UNITY_EDITOR)
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
#endif
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>Where a <see cref="ServerFinder"/> asks: one or more addresses it sends a query to and hears answers from.</summary>
    public interface IServerProbe : IDisposable {
        /// <summary>Sends the query to every address this probe asks.</summary>
        void Ask(ReadOnlySpan<byte> query);
        /// <summary>The next datagram that came, and where from; false when there is none.</summary>
        bool TryReceive(byte[] buffer, out int length, out string host, out int port);
    }

    /// <summary>Asks one server over any <see cref="INetworkTransport"/>: on WebGL, one WebTransport session per known host.</summary>
    public sealed class TransportProbe : IServerProbe {
        readonly INetworkTransport _transport;
        readonly byte[] _send = new byte[NetProtocol.QuerySize];
        readonly string _host;
        readonly int _port;

        /// <param name="transport">Disposed with this probe.</param>
        public TransportProbe(INetworkTransport transport, string host, int port) {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _host = host;
            _port = port;
        }

        public void Ask(ReadOnlySpan<byte> query) {
            if (_transport.HasFailed) return;
            query.CopyTo(_send);
            _transport.Send(_send, query.Length);
        }

        public bool TryReceive(byte[] buffer, out int length, out string host, out int port) {
            host = _host;
            port = _port;
            length = _transport.HasFailed ? 0 : _transport.Receive(buffer);
            return length > 0;
        }

        public void Dispose() => _transport.Dispose();
    }

#if !(UNITY_WEBGL && !UNITY_EDITOR)
    /// <summary>
    /// Asks over one unconnected UDP socket: this computer, every local network's broadcast
    /// address, and the known hosts (looked up in the background). Desktop and the Editor.
    /// </summary>
    public sealed class UdpBroadcastProbe : IServerProbe {
        // Windows reports an ICMP "port unreachable" as an error on the next receive; off.
        const int SioUdpConnReset = -1744830452;

        readonly Socket _socket;
        readonly List<EndPoint> _targets = new();
        readonly List<Task<IPAddress[]>> _lookups = new();
        readonly List<int> _lookupPorts = new();
        readonly byte[] _send = new byte[NetProtocol.QuerySize];
        EndPoint _from = new IPEndPoint(IPAddress.Any, 0);

        /// <param name="knownHosts">Servers elsewhere, as <c>host</c> or <c>host:port</c>.</param>
        /// <param name="port">The port servers listen on, and the known hosts' when they name none.</param>
        public UdpBroadcastProbe(IReadOnlyList<string> knownHosts, int port) {
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { Blocking = false, EnableBroadcast = true };
            if (Application.platform is RuntimePlatform.WindowsEditor or RuntimePlatform.WindowsPlayer) {
                _socket.IOControl(SioUdpConnReset, new byte[] { 0 }, null);
            }
            _socket.Bind(new IPEndPoint(IPAddress.Any, 0));
            _targets.Add(new IPEndPoint(IPAddress.Loopback, port));
            foreach (IPAddress address in BroadcastAddresses()) _targets.Add(new IPEndPoint(address, port));
            if (knownHosts == null) return;
            foreach (string known in knownHosts) {
                if (string.IsNullOrWhiteSpace(known)) continue;
                ServerFinder.SplitAddress(known.Trim(), port, out string host, out int knownPort);
                if (IPAddress.TryParse(host, out IPAddress address)) {
                    _targets.Add(new IPEndPoint(address, knownPort));
                } else {
                    _lookups.Add(Dns.GetHostAddressesAsync(host));
                    _lookupPorts.Add(knownPort);
                }
            }
        }

        /// <summary>Who is asked, for tests and debug displays.</summary>
        public IReadOnlyList<EndPoint> Targets => _targets;

        public void Ask(ReadOnlySpan<byte> query) {
            FinishLookups();
            query.CopyTo(_send);
            foreach (EndPoint target in _targets) {
                try {
                    _socket.SendTo(_send, query.Length, SocketFlags.None, target);
                } catch (SocketException) {
                    // A network that is not there at the moment; the others are asked all the same.
                }
            }
        }

        public bool TryReceive(byte[] buffer, out int length, out string host, out int port) {
            while (_socket.Available > 0) {
                try {
                    length = _socket.ReceiveFrom(buffer, ref _from);
                } catch (SocketException) {
                    // An earlier question that reached nobody, or a datagram too large: not an answer.
                    continue;
                }
                var from = (IPEndPoint)_from;
                host = from.Address.ToString();
                port = from.Port;
                return true;
            }
            length = 0;
            host = null;
            port = 0;
            return false;
        }

        public void Dispose() => _socket.Dispose();

        void FinishLookups() {
            for (int i = _lookups.Count - 1; i >= 0; i--) {
                if (!_lookups[i].IsCompleted) continue;
                // A name that is not found (no internet) is simply no server on the list.
                if (_lookups[i].Status == TaskStatus.RanToCompletion) {
                    foreach (IPAddress address in _lookups[i].Result) {
                        if (address.AddressFamily != AddressFamily.InterNetwork) continue;
                        _targets.Add(new IPEndPoint(address, _lookupPorts[i]));
                        break;
                    }
                }
                _lookups.RemoveAt(i);
                _lookupPorts.RemoveAt(i);
            }
        }

        /// <summary>The address that reaches everybody on the network <paramref name="address"/> is in.</summary>
        public static IPAddress BroadcastOf(IPAddress address, IPAddress mask) {
            byte[] bytes = address.GetAddressBytes();
            byte[] maskBytes = mask.GetAddressBytes();
            for (int i = 0; i < bytes.Length; i++) bytes[i] |= (byte)~maskBytes[i];
            return new IPAddress(bytes);
        }

        /// <summary>An address of this computer that other computers can reach: IPv4, not loopback, not link-local (169.254/16).</summary>
        public static bool IsUsable(IPAddress address) {
            if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address)) return false;
            byte[] bytes = address.GetAddressBytes();
            return !(bytes[0] == 169 && bytes[1] == 254);
        }

        static IEnumerable<IPAddress> BroadcastAddresses() {
            // The plain broadcast address goes out on one network only, whichever the system prefers.
            var found = new HashSet<IPAddress> { IPAddress.Broadcast };
            NetworkInterface[] networks;
            try {
                networks = NetworkInterface.GetAllNetworkInterfaces();
            } catch (NetworkInformationException) {
                return found;
            }
            foreach (NetworkInterface network in networks) {
                if (network.OperationalStatus != OperationalStatus.Up || network.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (UnicastIPAddressInformation unicast in network.GetIPProperties().UnicastAddresses) {
                    if (IsUsable(unicast.Address) && unicast.IPv4Mask != null) found.Add(BroadcastOf(unicast.Address, unicast.IPv4Mask));
                }
            }
            return found;
        }
    }
#endif
}
