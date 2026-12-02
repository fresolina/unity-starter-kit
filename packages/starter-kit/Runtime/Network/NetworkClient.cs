using System;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>Where a <see cref="NetworkClient"/> is with its server. The values match the plugin's.</summary>
    public enum NetworkState {
        Idle = 0,
        Connecting = 1,
        Connected = 2,
        /// <summary>The server stopped answering, could not be reached, or we left.</summary>
        Disconnected = 3,
        ServerFull = 4,
        /// <summary>The server runs another version of the protocol or the simulation.</summary>
        VersionMismatch = 5,
    }

    /// <summary>
    /// Connection to the kit's Rust game server (<c>server/</c> in the repository). Runs the same
    /// Rapier simulation as the server, a few ticks ahead of it, so the local player's input shows
    /// at once. The server sends what happened (whose input changed when) rather than where things
    /// are, and the client replays from the tick in question when that differs from what it assumed.
    /// <para>
    /// Feed it input with <see cref="SetInput"/> (or add a <see cref="NetworkPlayerInput"/>), and
    /// read <see cref="Bodies"/> to draw the world (or add a <see cref="NetworkWorldView"/>).
    /// Desktop and the Editor connect over UDP, a WebGL player over WebTransport.
    /// </para>
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public class NetworkClient : MonoBehaviour {
        /// <summary>Button bit for <see cref="SetInput"/>.</summary>
        public const uint JumpButton = 1;

        [SerializeField, Tooltip("Server name or address.")]
        string _host = "127.0.0.1";
        [SerializeField, Tooltip("The server's UDP port: desktop and the Editor.")]
        int _udpPort = 7777;
        [SerializeField, Tooltip("The server's WebTransport port: WebGL players.")]
        int _webPort = 7778;
        [SerializeField, Tooltip("WebGL only. The hash a server with a self-signed certificate prints at start, 64 hex digits. Leave empty for a server with a real certificate.")]
        string _certificateHash = "";
        [SerializeField] bool _connectOnStart = true;

        IntPtr _client;
        INetworkTransport _transport;
        byte[] _buffer;
        NetworkBody[] _bodies = Array.Empty<NetworkBody>();
        int _bodyCount;
        NetworkState _state;
        NetworkStats _stats;
        float _rateWindow;
        int _sentInWindow, _receivedInWindow, _packetsSentInWindow, _packetsReceivedInWindow;
        NetworkServerInfo _serverInfo;
        bool _hasServerInfo, _debugInfo;

        public string Host {
            get => _host;
            set => _host = value;
        }

        /// <summary>The server's UDP port, used by desktop players and the Editor.</summary>
        public int UdpPort {
            get => _udpPort;
            set => _udpPort = value;
        }

        /// <summary>The server's WebTransport port, used by WebGL players.</summary>
        public int WebPort {
            get => _webPort;
            set => _webPort = value;
        }

        /// <summary>
        /// WebGL only: the hash a server with a self-signed certificate prints at start, as 64 hex
        /// digits. Empty for a server whose certificate the browser trusts.
        /// </summary>
        public string CertificateHash {
            get => _certificateHash;
            set => _certificateHash = value;
        }

        public NetworkState State => _state;

        /// <summary>Raised when <see cref="State"/> changes.</summary>
        public event Action<NetworkState> StateChanged;

        public NetworkStats Stats => _stats;

        /// <summary>Payload bytes per second over the last second, without UDP or QUIC overhead.</summary>
        public int BytesSentPerSecond { get; private set; }
        public int BytesReceivedPerSecond { get; private set; }

        /// <summary>Datagrams per second over the last second.</summary>
        public int PacketsSentPerSecond { get; private set; }
        public int PacketsReceivedPerSecond { get; private set; }

        /// <summary>Payload bytes since the last <see cref="Connect"/>.</summary>
        public long TotalBytesSent { get; private set; }
        public long TotalBytesReceived { get; private set; }

        /// <summary>How this client reaches the server: "UDP" or "WebTransport", with the address.</summary>
        public string ServerAddress {
            get {
#if UNITY_WEBGL && !UNITY_EDITOR
                return $"{_host}:{_webPort} (WebTransport)";
#else
                return $"{_host}:{_udpPort} (UDP)";
#endif
            }
        }

        /// <summary>
        /// Asks the server to report on itself once a second, for a debug display. Costs about 20
        /// bytes a second while on, so leave it off unless something is showing
        /// <see cref="ServerInfo"/>.
        /// </summary>
        public bool DebugInfo {
            get => _debugInfo;
            set {
                _debugInfo = value;
                if (_client != IntPtr.Zero) NetworkNative.lsk_client_set_debug(_client, value ? 1u : 0u);
            }
        }

        /// <summary>The server's latest report on itself; null until one arrives, and while <see cref="DebugInfo"/> is off.</summary>
        public NetworkServerInfo? ServerInfo => _hasServerInfo && _debugInfo ? _serverInfo : null;

        /// <summary>Index into <see cref="Bodies"/> of the body this client controls, or -1 while not connected.</summary>
        public int LocalBodyId => _state == NetworkState.Connected ? (int)NetworkNative.lsk_client_slot(_client) : -1;

        /// <summary>
        /// Every moving body at its pose for this frame: the player slots first, then the props.
        /// Check <see cref="NetworkBodyFlags.Active"/>; an unused player slot is listed but absent.
        /// Refreshed in Update, so read it from LateUpdate or a later script.
        /// </summary>
        public ReadOnlySpan<NetworkBody> Bodies => new(_bodies, 0, _bodyCount);

        /// <summary>The pieces the arena is built from. The same on every peer, and needs no connection.</summary>
        public static NetworkBody[] ReadArena() {
            var pieces = new NetworkBody[NetworkNative.lsk_static_count()];
            NetworkNative.lsk_read_statics(pieces, (uint)pieces.Length);
            return pieces;
        }

        /// <summary>
        /// Runs the simulation's scripted self-check and returns a hash of the exact result. The
        /// server prints the same number for <c>lsk-server --selftest &lt;ticks&gt;</c> when both
        /// compute the same physics.
        /// </summary>
        public static uint DeterminismCheck(uint ticks) => NetworkNative.lsk_determinism_check(ticks);

        void Awake() {
            uint abi;
            try {
                abi = NetworkNative.lsk_abi_version();
            } catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) {
                Debug.LogError($"The network plugin (lsk_plugin) is not available on this platform: {e.Message}", this);
                enabled = false;
                return;
            }
            if (abi != NetworkNative.AbiVersion) {
                Debug.LogError($"The network plugin is version {abi}, but this code needs {NetworkNative.AbiVersion}. Rebuild it with server/build-plugin.ps1.", this);
                enabled = false;
                return;
            }
            _client = NetworkNative.lsk_client_new();
            _buffer = new byte[NetworkNative.lsk_max_datagram()];
            _bodies = new NetworkBody[NetworkNative.lsk_body_count()];
            if (_debugInfo) NetworkNative.lsk_client_set_debug(_client, 1);
        }

        void Start() {
            if (_connectOnStart) Connect();
        }

        /// <summary>Connects to <see cref="Host"/>, dropping any connection there is.</summary>
        public void Connect() {
            if (_client == IntPtr.Zero) return;
            CloseTransport();
#if UNITY_WEBGL && !UNITY_EDITOR
            _transport = new WebTransportTransport(_host, _webPort, _certificateHash);
#else
            _transport = new UdpTransport(_host, _udpPort);
#endif
            // The nonce tells this session's replies from those meant for an earlier one.
            TotalBytesSent = TotalBytesReceived = 0;
            NetworkNative.lsk_client_connect(_client, (uint)Guid.NewGuid().GetHashCode());
            RefreshState();
        }

        /// <summary>Leaves the server.</summary>
        public void Disconnect() {
            if (_client == IntPtr.Zero) return;
            NetworkNative.lsk_client_disconnect(_client);
            FlushOutgoing();
            CloseTransport();
            RefreshState();
        }

        /// <summary>
        /// The local player's controls from the next tick on.
        /// </summary>
        /// <param name="move">Wish direction in world space (x, z), up to length 1.</param>
        /// <param name="buttons">Held buttons, such as <see cref="JumpButton"/>.</param>
        public void SetInput(Vector2 move, uint buttons) {
            if (_client != IntPtr.Zero) NetworkNative.lsk_client_set_input(_client, move.x, move.y, buttons);
        }

        void Update() {
            if (_client == IntPtr.Zero) return;

            if (_transport != null) {
                int length;
                while ((length = _transport.Receive(_buffer)) > 0) {
                    _receivedInWindow += length;
                    _packetsReceivedInWindow++;
                    TotalBytesReceived += length;
                    NetworkNative.lsk_client_receive(_client, _buffer, (uint)length);
                }
            }
            // Unscaled: the server's clock does not slow down when the game's does.
            NetworkNative.lsk_client_update(_client, Time.unscaledDeltaTime);
            FlushOutgoing();

            if (_transport is { HasFailed: true } && _state is NetworkState.Connecting or NetworkState.Connected) {
                NetworkNative.lsk_client_disconnect(_client);
            }
            RefreshState();
            if (_state is not (NetworkState.Connecting or NetworkState.Connected)) CloseTransport();

            _bodyCount = (int)NetworkNative.lsk_client_read_bodies(_client, _bodies, (uint)_bodies.Length);
            NetworkNative.lsk_client_stats(_client, out _stats);
            _hasServerInfo = _state == NetworkState.Connected && NetworkNative.lsk_client_server_info(_client, out _serverInfo) != 0;

            _rateWindow += Time.unscaledDeltaTime;
            if (_rateWindow >= 1f) {
                BytesSentPerSecond = Mathf.RoundToInt(_sentInWindow / _rateWindow);
                BytesReceivedPerSecond = Mathf.RoundToInt(_receivedInWindow / _rateWindow);
                PacketsSentPerSecond = Mathf.RoundToInt(_packetsSentInWindow / _rateWindow);
                PacketsReceivedPerSecond = Mathf.RoundToInt(_packetsReceivedInWindow / _rateWindow);
                _rateWindow = 0f;
                _sentInWindow = _receivedInWindow = _packetsSentInWindow = _packetsReceivedInWindow = 0;
            }
        }

        void FlushOutgoing() {
            uint length;
            while ((length = NetworkNative.lsk_client_poll_send(_client, _buffer, (uint)_buffer.Length)) > 0) {
                if (_transport == null) continue;
                _sentInWindow += (int)length;
                _packetsSentInWindow++;
                TotalBytesSent += length;
                _transport.Send(_buffer, (int)length);
            }
        }

        void RefreshState() {
            var state = (NetworkState)NetworkNative.lsk_client_state(_client);
            if (state == _state) return;
            _state = state;
            StateChanged?.Invoke(state);
        }

        void CloseTransport() {
            _transport?.Dispose();
            _transport = null;
        }

        void OnDestroy() {
            if (_client == IntPtr.Zero) return;
            // Tell the server, so the slot is free at once rather than after its timeout.
            NetworkNative.lsk_client_disconnect(_client);
            FlushOutgoing();
            CloseTransport();
            NetworkNative.lsk_client_free(_client);
            _client = IntPtr.Zero;
        }
    }
}
