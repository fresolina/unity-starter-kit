using UnityEngine;

namespace Lotec.StarterKit.Samples {
    /// <summary>
    /// On-screen readout for the network demo: where the connection is, what the netcode is doing,
    /// and a field to connect somewhere else. A debug overlay, so it is drawn with IMGUI rather
    /// than built as game UI.
    /// <para>
    /// In a browser the page address can say where the server is:
    /// <c>?server=play.example.com</c>, and for a server with a self-signed certificate also
    /// <c>&amp;cert=</c> followed by the hash it prints at start.
    /// </para>
    /// </summary>
    public class NetworkDemoHud : MonoBehaviour {
        [SerializeField] NetworkClient _client;
        [SerializeField, Tooltip("Ticks the determinism check runs for. 0 leaves the check out.")]
        int _determinismTicks = 600;

        string _host;
        string _determinism;
        GUIStyle _label, _panel;
        Texture2D _backdrop;

        void Awake() {
            if (_client == null) _client = GetComponent<NetworkClient>();
#if UNITY_WEBGL && !UNITY_EDITOR
            // Before the client's Start, which connects.
            if (_client != null) ApplyAddress(Application.absoluteURL);
#endif
        }

        void Start() {
            if (_client == null || !_client.enabled) return;
            _host = _client.Host;
            if (_determinismTicks > 0) {
                // The server prints the same number for `lsk-server --selftest <ticks>`.
                _determinism = $"{NetworkClient.DeterminismCheck((uint)_determinismTicks):x8}";
            }
        }

        void OnGUI() {
            if (_client == null || !_client.enabled) return;
            if (_label == null) {
                _label = new GUIStyle(GUI.skin.label) { richText = true };
                _label.normal.textColor = Color.white;
                // The default box is too faint to read text on over a bright sky.
                _backdrop = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
                _backdrop.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.7f));
                _backdrop.Apply();
                _panel = new GUIStyle(GUI.skin.box) { padding = new RectOffset(10, 10, 8, 8) };
                _panel.normal.background = _backdrop;
            }

            GUILayout.BeginArea(new Rect(12, 12, 340, 230), _panel);
            NetworkState state = _client.State;
            GUILayout.Label($"<b>{Describe(state)}</b>", _label);

            if (state == NetworkState.Connected) {
                NetworkStats stats = _client.Stats;
                GUILayout.Label(
                    $"Player {_client.LocalBodyId}   tick {stats.Tick}\n" +
                    $"Round trip {stats.RoundTripMs:0} ms   input lead {stats.Lead} ticks\n" +
                    $"Server tick {stats.ConfirmedTick}   snapshots {stats.Snapshots}\n" +
                    $"Corrections {stats.Corrections} ({stats.ReplayedTicks} ticks replayed)\n" +
                    $"Down {_client.BytesReceivedPerSecond} B/s   up {_client.BytesSentPerSecond} B/s",
                    _label);
                if (GUILayout.Button("Disconnect")) _client.Disconnect();
                GUILayout.Label("WASD or left stick to move, Space to jump.\nHold the right mouse button to turn the camera.", _label);
            } else if (state != NetworkState.Connecting) {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Server", GUILayout.Width(50));
                _host = GUILayout.TextField(_host ?? "");
                GUILayout.EndHorizontal();
                if (GUILayout.Button("Connect")) {
                    _client.Host = _host.Trim();
                    _client.Connect();
                }
                if (state == NetworkState.Disconnected) {
                    GUILayout.Label("Start the server from the repository's server folder:\n<b>cargo run --release -p lsk-server</b>", _label);
                }
            }
            if (_determinism != null) GUILayout.Label($"Determinism check ({_determinismTicks} ticks): {_determinism}", _label);
            GUILayout.EndArea();
        }

        /// <summary>Takes <c>server</c> and <c>cert</c> from a page address's query string.</summary>
        void ApplyAddress(string url) {
            int query = url.IndexOf('?');
            if (query < 0) return;
            foreach (string pair in url[(query + 1)..].Split('&', '#')) {
                int equals = pair.IndexOf('=');
                if (equals < 0) continue;
                string value = System.Uri.UnescapeDataString(pair[(equals + 1)..]);
                switch (pair[..equals]) {
                    case "server": _client.Host = value; break;
                    case "cert": _client.CertificateHash = value; break;
                }
            }
        }

        void OnDestroy() {
            if (_backdrop != null) Destroy(_backdrop);
        }

        static string Describe(NetworkState state) => state switch {
            NetworkState.Idle => "Not connected",
            NetworkState.Connecting => "Connecting...",
            NetworkState.Connected => "Connected",
            NetworkState.Disconnected => "No connection to the server",
            NetworkState.ServerFull => "The server is full",
            NetworkState.VersionMismatch => "The server runs another version",
            _ => state.ToString(),
        };
    }
}
