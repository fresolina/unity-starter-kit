using System;
using System.Net;
using System.Net.Sockets;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// Carries datagrams between a <see cref="NetworkClient"/> and the server. Unreliable and
    /// unordered by contract: the protocol above expects loss.
    /// </summary>
    public interface INetworkTransport : IDisposable {
        /// <summary>True once the connection cannot be used any more.</summary>
        bool HasFailed { get; }

        /// <summary>Sends one datagram, or drops it if the transport is not ready.</summary>
        void Send(byte[] data, int length);

        /// <summary>Copies the next received datagram into the buffer. Returns its length, 0 when there is none.</summary>
        int Receive(byte[] buffer);
    }

    /// <summary>Plain UDP, for desktop and the Editor. Polled from the main thread; never blocks.</summary>
    public sealed class UdpTransport : INetworkTransport {
        // Windows reports an ICMP "port unreachable" as an error on the next receive, which would
        // make a server that is not up yet look like a broken socket. This switches that off.
        const int SioUdpConnReset = -1744830452;

        readonly Socket _socket;

        public bool HasFailed { get; private set; }

        public UdpTransport(string host, int port) {
            try {
                if (!IPAddress.TryParse(host, out IPAddress address)) {
                    IPAddress[] addresses = Dns.GetHostAddresses(host);
                    if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
                    address = addresses[0];
                }
                _socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp) { Blocking = false };
                if (Application.platform is RuntimePlatform.WindowsEditor or RuntimePlatform.WindowsPlayer) {
                    _socket.IOControl(SioUdpConnReset, new byte[] { 0 }, null);
                }
                _socket.Connect(new IPEndPoint(address, port));
            } catch (SocketException e) {
                Debug.LogWarning($"Cannot reach {host}:{port} over UDP: {e.Message}");
                HasFailed = true;
            }
        }

        public void Send(byte[] data, int length) {
            if (HasFailed) return;
            try {
                _socket.Send(data, 0, length, SocketFlags.None);
            } catch (SocketException e) when (IsTransient(e)) {
                // A full buffer or a host that is not answering yet: the datagram is lost, as any may be.
            } catch (SocketException e) {
                Debug.LogWarning($"UDP send failed: {e.Message}");
                HasFailed = true;
            }
        }

        public int Receive(byte[] buffer) {
            if (HasFailed) return 0;
            try {
                return _socket.Available > 0 ? _socket.Receive(buffer) : 0;
            } catch (SocketException e) when (IsTransient(e)) {
                return 0;
            } catch (SocketException e) {
                Debug.LogWarning($"UDP receive failed: {e.Message}");
                HasFailed = true;
                return 0;
            }
        }

        static bool IsTransient(SocketException e) =>
            e.SocketErrorCode is SocketError.WouldBlock or SocketError.ConnectionReset
                or SocketError.ConnectionRefused or SocketError.MessageSize;

        public void Dispose() => _socket?.Dispose();
    }

#if UNITY_WEBGL && !UNITY_EDITOR
    /// <summary>
    /// WebTransport datagrams, for browsers: the same bytes as <see cref="UdpTransport"/>, inside
    /// a QUIC connection the browser manages. Implemented in <c>LskWebTransport.jslib</c>.
    /// </summary>
    public sealed class WebTransportTransport : INetworkTransport {
        const int StateClosed = 2;

        [DllImport("__Internal")] static extern int LskWebTransport_Open(string url, string certificateHash);
        [DllImport("__Internal")] static extern int LskWebTransport_State(int id);
        [DllImport("__Internal")] static extern void LskWebTransport_Send(int id, byte[] data, int length);
        [DllImport("__Internal")] static extern int LskWebTransport_Receive(int id, byte[] buffer, int capacity);
        [DllImport("__Internal")] static extern void LskWebTransport_Close(int id);

        readonly int _id;

        public bool HasFailed => LskWebTransport_State(_id) == StateClosed;

        /// <param name="certificateHash">
        /// SHA-256 of the server's certificate as 64 hex digits, for a self-signed development
        /// server. Empty when the certificate is one the browser trusts.
        /// </param>
        public WebTransportTransport(string host, int port, string certificateHash) {
            _id = LskWebTransport_Open($"https://{host}:{port}/", certificateHash ?? "");
        }

        public void Send(byte[] data, int length) => LskWebTransport_Send(_id, data, length);

        public int Receive(byte[] buffer) => LskWebTransport_Receive(_id, buffer, buffer.Length);

        public void Dispose() => LskWebTransport_Close(_id);
    }
#endif
}
