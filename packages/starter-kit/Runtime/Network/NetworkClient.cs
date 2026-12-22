using System;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// Connection to the kit's game server (<c>server/</c> in the repository) for the demo's arena:
    /// a <see cref="RaceClient"/> on a <see cref="NetworkLink"/>, over the demo's native world
    /// (<see cref="LskWorldApi"/>). The client runs the same Rapier simulation as the server, a few
    /// ticks ahead of it, so the local player's input shows at once. The server sends what happened
    /// (whose input changed when) rather than where things are, and the client replays from the
    /// tick in question when that differs from what it assumed.
    /// <para>
    /// Feed it input with <see cref="SetInput"/> (or add a <see cref="NetworkPlayerInput"/>), and
    /// read <see cref="Bodies"/> to draw the world (or add a <see cref="NetworkWorldView"/>).
    /// Desktop and the Editor connect over UDP, a WebGL player over WebTransport.
    /// </para>
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public class NetworkClient : MonoBehaviour {
        /// <summary>Button bit for <see cref="SetInput"/>.</summary>
        public const uint JumpButton = DemoInput.Jump;

        [SerializeField, Tooltip("Server name or address.")]
        string _host = "127.0.0.1";
        [SerializeField, Tooltip("The server's UDP port: desktop and the Editor.")]
        int _udpPort = 7777;
        [SerializeField, Tooltip("The server's WebTransport port: WebGL players.")]
        int _webPort = 7778;
        [SerializeField, Tooltip("WebGL only. The hash a server with a self-signed certificate prints at start, 64 hex digits. Leave empty for a server with a real certificate.")]
        string _certificateHash = "";
        [SerializeField] bool _connectOnStart = true;

        RaceClient _race;
        NetworkLink _link;
        readonly byte[] _input = new byte[DemoInput.Size];
        NetworkBody[] _bodies = Array.Empty<NetworkBody>();
        int _bodyCount;
        NetworkState _state;
        NetworkStats _stats;
        NetworkTraffic _counted;
        float _rateWindow;
        long _sentInWindow, _receivedInWindow, _packetsSentInWindow, _packetsReceivedInWindow;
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

        /// <summary>The race client itself, for what this component does not show; null when the plugin is missing.</summary>
        public RaceClient Race => _race;

        /// <summary>Payload bytes per second over the last second, without UDP or QUIC overhead.</summary>
        public int BytesSentPerSecond { get; private set; }
        public int BytesReceivedPerSecond { get; private set; }

        /// <summary>Datagrams per second over the last second.</summary>
        public int PacketsSentPerSecond { get; private set; }
        public int PacketsReceivedPerSecond { get; private set; }

        /// <summary>Payload bytes since the last <see cref="Connect"/>.</summary>
        public long TotalBytesSent => _counted.BytesOut;
        public long TotalBytesReceived => _counted.BytesIn;

        /// <summary>How this client reaches the server: "UDP" or "WebTransport", with the address.</summary>
        public string ServerAddress => NetworkTransports.Describe(_host, _udpPort, _webPort);

        /// <summary>
        /// Asks the server to report on itself once a second, for a debug display. Costs about 20
        /// bytes a second while on, so leave it off unless something is showing
        /// <see cref="ServerInfo"/>.
        /// </summary>
        public bool DebugInfo {
            get => _debugInfo;
            set {
                _debugInfo = value;
                if (_race != null) _race.WantsServerInfo = value;
            }
        }

        /// <summary>The server's latest report on itself; null until one arrives, and while <see cref="DebugInfo"/> is off.</summary>
        public NetworkServerInfo? ServerInfo => _hasServerInfo && _debugInfo ? _serverInfo : null;

        /// <summary>Index into <see cref="Bodies"/> of the body this client controls, or -1 while not connected.</summary>
        public int LocalBodyId => _state == NetworkState.Connected ? _race.Slot : -1;

        /// <summary>
        /// Every moving body at its pose for this frame: the player slots first, then the props.
        /// Check <see cref="NetworkBodyFlags.Active"/>; an unused player slot is listed but absent.
        /// Refreshed in Update, so read it from LateUpdate or a later script.
        /// </summary>
        public ReadOnlySpan<NetworkBody> Bodies => new(_bodies, 0, _bodyCount);

        /// <summary>The pieces the arena is built from. The same on every peer, and needs no connection.</summary>
        public static NetworkBody[] ReadArena() => LskDemo.ReadArena();

        /// <summary>
        /// Runs the simulation's scripted self-check and returns a hash of the exact result. The
        /// server prints the same number for <c>lsk-server --selftest &lt;ticks&gt;</c> when both
        /// compute the same physics.
        /// </summary>
        public static uint DeterminismCheck(uint ticks) => LskDemo.DeterminismCheck(ticks);

        void Awake() {
            uint abi;
            try {
                abi = LskDemo.LibraryAbi();
            } catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) {
                Debug.LogError($"The network plugin (lsk_plugin) is not available on this platform: {e.Message}", this);
                enabled = false;
                return;
            }
            if (abi != LskDemo.AbiVersion) {
                Debug.LogError($"The network plugin is version {abi}, but this code needs {LskDemo.AbiVersion}. Rebuild it with server/build-plugin.ps1.", this);
                enabled = false;
                return;
            }
            try {
                _race = new RaceClient(LskWorldApi.Instance, ReadOnlySpan<byte>.Empty);
            } catch (InvalidOperationException e) {
                Debug.LogError($"The network plugin does not fit this client: {e.Message}", this);
                enabled = false;
                return;
            }
            _bodies = new NetworkBody[_race.BodyCount];
            _race.WantsServerInfo = _debugInfo;
        }

        void Start() {
            if (_connectOnStart) Connect();
        }

        /// <summary>Connects to <see cref="Host"/>, dropping any connection there is.</summary>
        public void Connect() {
            if (_race == null) return;
            CloseLink();
            _link = new NetworkLink(NetworkTransports.Open(_host, _udpPort, _webPort, _certificateHash)) { Race = _race };
            _counted = default;
            // The nonce tells this session's replies from those meant for an earlier one.
            _race.Connect((uint)Guid.NewGuid().GetHashCode());
            RefreshState();
        }

        /// <summary>Leaves the server.</summary>
        public void Disconnect() {
            if (_race == null) return;
            _race.Disconnect();
            CloseLink();
            RefreshState();
        }

        /// <summary>
        /// The local player's controls from the next tick on.
        /// </summary>
        /// <param name="move">Wish direction in world space (x, z), up to length 1.</param>
        /// <param name="buttons">Held buttons, such as <see cref="JumpButton"/>.</param>
        public void SetInput(Vector2 move, uint buttons) {
            if (_race == null) return;
            DemoInput.Encode(move, buttons, _input);
            _race.SetInput(_input);
        }

        void Update() {
            if (_race == null) return;

            _link?.Receive();
            // Unscaled: the server's clock does not slow down when the game's does.
            _race.Update(Time.unscaledDeltaTime);
            _link?.Flush();
            CountTraffic();

            if (_link is { HasFailed: true } && _state is NetworkState.Connecting or NetworkState.Connected) _race.Disconnect();
            RefreshState();
            if (_state is not (NetworkState.Connecting or NetworkState.Connected)) CloseLink();

            ReadBodies();
            _stats = _race.Stats;
            _hasServerInfo = _state == NetworkState.Connected && _race.TryGetServerInfo(out _serverInfo);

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

        /// <summary>Shapes and flags from the drawn world, poses from the client's view (interpolated, corrections blended).</summary>
        void ReadBodies() {
            try {
                _bodyCount = LskDemo.ReadBodies(_race.PredictedWorld, _bodies);
            } catch (NativeWorldException mistake) {
                _race.Fail(mistake);
                _bodyCount = 0;
            }
            int local = LocalBodyId;
            for (int i = 0; i < _bodyCount; i++) {
                ref NetworkBody body = ref _bodies[i];
                _race.GetViewPose(i, out body.Position, out body.Rotation);
                if (i == local) body.Flags |= NetworkBodyFlags.Local;
            }
        }

        void CountTraffic() {
            if (_link == null) return;
            NetworkTraffic now = _link.Traffic;
            _sentInWindow += now.BytesOut - _counted.BytesOut;
            _receivedInWindow += now.BytesIn - _counted.BytesIn;
            _packetsSentInWindow += now.PacketsOut - _counted.PacketsOut;
            _packetsReceivedInWindow += now.PacketsIn - _counted.PacketsIn;
            _counted = now;
        }

        void RefreshState() {
            NetworkState state = _race.State;
            if (state == _state) return;
            _state = state;
            StateChanged?.Invoke(state);
        }

        /// <summary>Sends what is queued (a goodbye, say) and closes the socket.</summary>
        void CloseLink() {
            if (_link == null) return;
            _link.Flush();
            CountTraffic();
            _link.Dispose();
            _link = null;
        }

        void OnDestroy() {
            if (_race == null) return;
            // Tell the server, so the slot is free at once rather than after its timeout.
            _race.Disconnect();
            CloseLink();
            _race.Dispose();
            _race = null;
        }
    }
}
