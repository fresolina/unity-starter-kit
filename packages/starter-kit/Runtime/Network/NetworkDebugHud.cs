using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace Acurati.StarterKit {
    /// <summary>
    /// A debug panel for a <see cref="NetworkClient"/>: the connection, what the netcode is doing,
    /// how the server is doing, a traffic graph, and a field to connect somewhere else. Built in
    /// UI Toolkit and styled by the kit's sheets (<c>NetworkHud.uss</c>), so a <see cref="UiTheme"/>
    /// recolours it with the rest of the UI. A key folds it down to one line.
    /// <para>
    /// In a browser the page address can say where the server is:
    /// <c>?server=play.example.com</c>, and for a server with a self-signed certificate also
    /// <c>&amp;cert=</c> followed by the hash it prints at start.
    /// </para>
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public class NetworkDebugHud : MonoBehaviour {
        const string Hud = "lsk-nethud";
        const int GraphSeconds = 60;
        const float RefreshInterval = 0.25f;

        [SerializeField] NetworkClient _client;
        [SerializeField, Tooltip("Skin for this panel. Empty follows UiTheme.Current.")]
        UiTheme _theme;
        [SerializeField, Tooltip("Show everything at start; otherwise only the status line until the toggle key is pressed.")]
        bool _startExpanded = true;
        [SerializeField, Tooltip("Ticks the determinism check runs for. 0 leaves the check out.")]
        int _determinismTicks = 600;
        [SerializeField] InputActionProperty _toggle = new(InputActionFactory.Button("Toggle Network Panel", "<Keyboard>/f3"));

        UIDocument _document;
        PanelSettings _panelSettings;
        VisualElement _root, _body, _dot, _progress, _progressFill, _serverSection;
        Label _status, _summary, _hint;
        TextField _host;
        Button _connect;
        TrafficGraph _graph;
        readonly Dictionary<string, Label> _values = new();
        float _nextRefresh, _nextSample;
        bool _expanded, _editingHost;

        void Awake() {
            if (_client == null) _client = GetComponent<NetworkClient>();
#if UNITY_WEBGL && !UNITY_EDITOR
            // Before the client's Start, which connects.
            if (_client != null) ApplyAddress(Application.absoluteURL);
#endif
            _document = GetComponent<UIDocument>();
            _panelSettings = _document.panelSettings != null ? Instantiate(_document.panelSettings) : CreatePanelSettings();
            _panelSettings.hideFlags = HideFlags.DontSave;
            LocalizationFonts.Apply(_panelSettings);
            _document.panelSettings = _panelSettings;
            UiEventSystem.Ensure();
            _expanded = _startExpanded;
            Build();
        }

        static PanelSettings CreatePanelSettings() {
            var settings = ScriptableObject.CreateInstance<PanelSettings>();
            settings.name = "Network Debug Panel";
            settings.themeStyleSheet = Resources.Load<ThemeStyleSheet>(PlayerHud.ThemeResource);
            // Debug text stays one size whatever the window is, so numbers remain readable in a
            // small game view. Update steps the scale up on large screens.
            settings.scaleMode = PanelScaleMode.ConstantPixelSize;
            // Above the HUD (10), under the settings menu (100).
            settings.sortingOrder = 20;
            return settings;
        }

        void OnEnable() {
            InputActionFactory.Enable(_toggle);
            UiTheme.CurrentChanged += OnThemeChanged;
            if (_client != null) _client.DebugInfo = _expanded;
            // UIDocument rebuilds its root when re-enabled; put the panel back under it.
            if (_root != null && _root.parent != _document.rootVisualElement) _document.rootVisualElement.Add(_root);
        }

        void OnDisable() {
            InputActionFactory.Disable(_toggle);
            UiTheme.CurrentChanged -= OnThemeChanged;
            if (_client != null) _client.DebugInfo = false;
            StopEditingHost();
        }

        void OnDestroy() {
            if (_panelSettings != null) Destroy(_panelSettings);
        }

        void OnThemeChanged(UiTheme _) => ApplyTheme();

        void ApplyTheme() => UiTheme.Apply(_root, _theme != null ? _theme : UiTheme.Current, "Common", "NetworkHud");

        void Build() {
            _root = new VisualElement { name = "NetworkDebugHud", pickingMode = PickingMode.Ignore };
            _root.AddToClassList(Hud);
            ApplyTheme();
            _document.rootVisualElement.Add(_root);

            VisualElement header = Add(_root, "header");
            _dot = Add(header, "dot");
            _status = AddLabel(header, "status", "");
            _summary = AddLabel(header, "summary", "");
            _hint = AddLabel(header, "key", "");

            // Scrolls when the window is too short for all of it.
            var scroll = new ScrollView(ScrollViewMode.Vertical) { horizontalScrollerVisibility = ScrollerVisibility.Hidden };
            scroll.AddToClassList(Hud + "__body");
            _root.Add(scroll);
            _body = scroll;
            _root.RegisterCallback<GeometryChangedEvent>(_ => FitToPanel());
            _document.rootVisualElement.RegisterCallback<GeometryChangedEvent>(_ => FitToPanel());

            VisualElement connectRow = Add(_body, "connect");
            _host = new TextField { value = _client != null ? _client.Host : "", isDelayed = false };
            _host.AddToClassList(Hud + "__host");
            _host.RegisterCallback<FocusInEvent>(_ => StartEditingHost());
            _host.RegisterCallback<FocusOutEvent>(_ => StopEditingHost());
            _host.RegisterCallback<KeyDownEvent>(e => {
                if (e.keyCode is KeyCode.Return or KeyCode.KeypadEnter) {
                    ConnectToHost();
                    _host.Blur();
                }
            }, TrickleDown.TrickleDown);
            connectRow.Add(_host);
            _connect = new Button(OnConnectClicked);
            _connect.AddToClassList(Hud + "__button");
            connectRow.Add(_connect);

            _progress = Add(_body, "progress");
            _progressFill = Add(_progress, "progress-fill");

            VisualElement connection = AddSection("Connection");
            AddRow(connection, "Server");
            AddRow(connection, "Round trip");
            AddRow(connection, "Input lead");
            AddRow(connection, "Down");
            AddRow(connection, "Up");
            AddRow(connection, "Total");
            _graph = new TrafficGraph(GraphSeconds);
            _graph.AddToClassList(Hud + "__graph");
            connection.Add(_graph);
            VisualElement legend = Add(connection, "legend");
            AddLabel(legend, "legend-down", "down");
            AddLabel(legend, "legend-up", "up");
            _values["Graph scale"] = AddLabel(legend, "legend-scale", "");

            VisualElement simulation = AddSection("Simulation");
            AddRow(simulation, "Tick");
            AddRow(simulation, "Corrections");
            AddRow(simulation, "Last replay");
            AddRow(simulation, "Step cost");
            AddRow(simulation, "Unconfirmed inputs");
            AddRow(simulation, "Snapshots");
            AddRow(simulation, "Bodies");
            AddRow(simulation, "Players");
            if (_determinismTicks > 0 && _client != null && _client.enabled) {
                // The server prints the same number for `lsk-server --selftest <ticks>`.
                Label row = AddRow(simulation, "Determinism");
                try {
                    row.text = $"{NetworkClient.DeterminismCheck((uint)_determinismTicks):x8} ({_determinismTicks} ticks)";
                } catch (NativeWorldException mistake) {
                    // The panel is there to see such things with.
                    Debug.LogException(mistake, this);
                }
            }

            _serverSection = AddSection("Server");
            AddRow(_serverSection, "Players online");
            AddRow(_serverSection, "Tick cost");
            AddRow(_serverSection, "Bodies awake");
            AddRow(_serverSection, "States sent");
            AddRow(_serverSection, "World mismatches");
            AddRow(_serverSection, "Keyframes");
            AddRow(_serverSection, "Events held");
            AddRow(_serverSection, "Uptime");

            AddLabel(_body, "help", "WASD or left stick to move, Space to jump.\nHold the right mouse button to turn the camera.");

            SetExpanded(_expanded);
            Refresh();
        }

        static VisualElement Add(VisualElement parent, string part) {
            var element = new VisualElement { pickingMode = PickingMode.Ignore };
            element.AddToClassList($"{Hud}__{part}");
            parent.Add(element);
            return element;
        }

        static Label AddLabel(VisualElement parent, string part, string text) {
            var label = new Label(text) { pickingMode = PickingMode.Ignore };
            label.AddToClassList($"{Hud}__{part}");
            parent.Add(label);
            return label;
        }

        VisualElement AddSection(string title) {
            VisualElement section = Add(_body, "section");
            AddLabel(section, "section-title", title);
            return section;
        }

        Label AddRow(VisualElement section, string name) {
            VisualElement row = Add(section, "row");
            AddLabel(row, "name", name);
            Label value = AddLabel(row, "value", "");
            _values[name] = value;
            return value;
        }

        void Set(string name, string text) {
            Label label = _values[name];
            if (label.text != text) label.text = text;
        }

        void SetExpanded(bool expanded) {
            _expanded = expanded;
            _body.style.display = expanded ? DisplayStyle.Flex : DisplayStyle.None;
            _root.EnableInClassList(Hud + "--folded", !expanded);
            _hint.text = $"{ToggleKeyName()} {(expanded ? "hide" : "details")}";
            // The server only reports on itself while somebody is looking.
            if (_client != null && isActiveAndEnabled) _client.DebugInfo = expanded;
            if (!expanded) StopEditingHost();
        }

        string ToggleKeyName() {
            InputAction action = _toggle.action;
            return action != null && action.bindings.Count > 0 ? action.GetBindingDisplayString(0) : "";
        }

        // Typing an address must not also walk the player about.
        void StartEditingHost() {
            if (_editingHost) return;
            _editingHost = true;
            GameplayInput.Block(this);
        }

        void StopEditingHost() {
            if (!_editingHost) return;
            _editingHost = false;
            GameplayInput.Unblock(this);
        }

        void OnConnectClicked() {
            if (_client == null) return;
            if (_client.State is NetworkState.Connecting or NetworkState.Connected) _client.Disconnect();
            else ConnectToHost();
        }

        void ConnectToHost() {
            if (_client == null) return;
            string host = _host.value.Trim();
            if (host.Length == 0) return;
            _client.Host = host;
            _client.Connect();
            _graph.Reset();
        }

        void Update() {
            if (_client == null || !_client.enabled) return;
            // Typing in the address field can press the toggle key's letter; a function key cannot,
            // but the binding is the game's to change.
            if (!_editingHost && _toggle.action.WasPressedThisFrame()) SetExpanded(!_expanded);

            float now = Time.unscaledTime;
            if (now >= _nextSample) {
                // Once a second, in step with the client's own per-second figures.
                _nextSample = now + 1f;
                _graph.Push(_client.BytesReceivedPerSecond, _client.BytesSentPerSecond);
            }
            if (now >= _nextRefresh) {
                _nextRefresh = now + RefreshInterval;
                Refresh();
            }
        }

        void Refresh() {
            // Whole steps only, so text stays crisp: 1 up to 1440p, 2 from there.
            _panelSettings.scale = Screen.height >= 1800 ? 2f : 1f;
            if (_client == null || !_client.enabled) {
                _status.text = "No network client";
                return;
            }

            NetworkState state = _client.State;
            NetworkStats stats = _client.Stats;
            bool connected = state == NetworkState.Connected;
            bool busy = state is NetworkState.Connecting or NetworkState.Connected;
            bool loading = stats.LoadingTotal > 0;

            _status.text = state switch {
                NetworkState.Idle => "Not connected",
                NetworkState.Connecting => "Connecting...",
                NetworkState.Connected when loading => "Receiving the world...",
                NetworkState.Connected => "Connected",
                NetworkState.Disconnected => "No connection to the server",
                NetworkState.ServerFull => "The server is full",
                NetworkState.VersionMismatch => "The server runs another version",
                _ => state.ToString(),
            };
            SetState(connected && !loading ? "ok" : busy ? "busy" : state == NetworkState.Idle ? "idle" : "bad");
            _summary.text = connected
                ? Inv($"{stats.RoundTripMs:0} ms, {Rate(_client.BytesReceivedPerSecond)} down, {Rate(_client.BytesSentPerSecond)} up")
                : "";
            if (!_expanded) return;

            _connect.text = busy ? "Disconnect" : "Connect";
            _host.SetEnabled(!busy);
            if (busy && !_editingHost && _host.value != _client.Host) _host.SetValueWithoutNotify(_client.Host);

            _progress.style.display = loading || state == NetworkState.Connecting ? DisplayStyle.Flex : DisplayStyle.None;
            _progressFill.style.width = Length.Percent(loading ? 100f * stats.LoadingHave / stats.LoadingTotal : 0f);

            Set("Server", _client.ServerAddress);
            Set("Round trip", connected ? Inv($"{stats.RoundTripMs:0} ms") : "-");
            Set("Input lead", connected ? Inv($"{stats.Lead} ticks early, clock x{stats.TimeScale:0.00}") : "-");
            Set("Down", Inv($"{Rate(_client.BytesReceivedPerSecond)} in {_client.PacketsReceivedPerSecond} packets"));
            Set("Up", Inv($"{Rate(_client.BytesSentPerSecond)} in {_client.PacketsSentPerSecond} packets"));
            Set("Total", $"{Size(_client.TotalBytesReceived)} down, {Size(_client.TotalBytesSent)} up");
            Set("Graph scale", $"last {GraphSeconds} s, peak {Rate(_graph.Peak)}");

            Set("Tick", connected
                ? Inv($"{stats.Tick}, server {stats.ConfirmedTick} ({(long)stats.Tick - stats.ConfirmedTick} behind)")
                : "-");
            Set("Corrections", Inv($"{stats.Corrections} ({stats.ReplayedTicks} ticks replayed)"));
            Set("Last replay", stats.LastReplayTicks == 0
                ? "-"
                : Inv($"{stats.LastReplayTicks} ticks in {Micro(stats.LastReplayMicroseconds)}, worst {Micro(stats.WorstReplayMicroseconds)}"));
            // What each world costs per tick against the sixtieth of a second a tick has to spend.
            float stepCost = stats.ConfirmedStepMicroseconds + stats.PredictedStepMicroseconds;
            Set("Step cost", connected && stepCost > 0f
                ? Inv($"{Micro(stats.ConfirmedStepMicroseconds)} + {Micro(stats.PredictedStepMicroseconds)}, {100f * stepCost / TickMicroseconds:0.0} % of a tick")
                : "not measured");
            Set("Unconfirmed inputs", stats.PendingInputs.ToString());
            Set("Snapshots", stats.Snapshots.ToString());
            Set("Bodies", Inv($"{stats.AwakeBodies} awake of {InWorld(_client.Bodies)}"));
            Set("Players", connected ? Inv($"{stats.Players}, you are player {_client.LocalBodyId}") : "-");

            NetworkServerInfo? info = _client.ServerInfo;
            _serverSection.style.display = info.HasValue ? DisplayStyle.Flex : DisplayStyle.None;
            if (info is { } server) {
                Set("Players online", $"{server.Players} of {server.MaxPlayers}");
                Set("Tick cost", server.TickCostMicroseconds > 0
                    ? Inv($"{Micro(server.TickCostMicroseconds)}, {100f * server.TickCostMicroseconds / TickMicroseconds:0.0} % of a tick")
                    : "not measured");
                Set("Bodies awake", server.AwakeBodies.ToString());
                Set("States sent", server.StatesSent.ToString());
                Set("World mismatches", server.Mismatches.ToString());
                Set("Keyframes", server.Keyframes.ToString());
                Set("Events held", server.EventsHeld.ToString());
                Set("Uptime", Duration(server.UptimeSeconds));
                _values["World mismatches"].EnableInClassList(Hud + "__value--bad", server.Mismatches > 0);
            }
        }

        void SetState(string state) {
            foreach (string known in s_states) _dot.EnableInClassList($"{Hud}__dot--{known}", known == state);
        }

        static readonly string[] s_states = { "ok", "busy", "idle", "bad" };

        // A debug readout: the same digits whatever the system's language, to compare with logs.
        static string Inv(FormattableString text) => FormattableString.Invariant(text);

        /// <summary>A tick has a sixtieth of a second to spend.</summary>
        const float TickMicroseconds = 1e6f / 60f;

        static string Micro(float microseconds) =>
            microseconds < 1000f ? Inv($"{microseconds:0} µs") : Inv($"{microseconds / 1000f:0.00} ms");

        static string Rate(float bytesPerSecond) =>
            bytesPerSecond < 1000f ? Inv($"{bytesPerSecond:0} B/s") : Inv($"{bytesPerSecond / 1000f:0.0} kB/s");

        /// <summary>Bodies that are in the world: the props, and the player slots in use.</summary>
        static int InWorld(ReadOnlySpan<NetworkBody> bodies) {
            int count = 0;
            foreach (NetworkBody body in bodies) {
                if (body.Has(NetworkBodyFlags.Active)) count++;
            }
            return count;
        }

        /// <summary>Keeps the panel inside a window too short for it; its body then scrolls.</summary>
        void FitToPanel() {
            float available = _document.rootVisualElement.resolvedStyle.height;
            if (float.IsNaN(available) || available <= 0f) return;
            _root.style.maxHeight = available - 2f * _root.resolvedStyle.top;
        }

        static string Size(long bytes) => bytes switch {
            < 1000 => $"{bytes} B",
            < 1_000_000 => Inv($"{bytes / 1e3:0.0} kB"),
            _ => Inv($"{bytes / 1e6:0.00} MB"),
        };

        static string Duration(uint seconds) {
            TimeSpan span = TimeSpan.FromSeconds(seconds);
            return span.TotalHours >= 1 ? $"{(int)span.TotalHours} h {span.Minutes} min"
                : span.TotalMinutes >= 1 ? $"{span.Minutes} min {span.Seconds} s"
                : $"{span.Seconds} s";
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        /// <summary>Takes <c>server</c> and <c>cert</c> from a page address's query string.</summary>
        void ApplyAddress(string url) {
            int query = url.IndexOf('?');
            if (query < 0) return;
            foreach (string pair in url[(query + 1)..].Split('&', '#')) {
                int equals = pair.IndexOf('=');
                if (equals < 0) continue;
                string value = Uri.UnescapeDataString(pair[(equals + 1)..]);
                switch (pair[..equals]) {
                    case "server": _client.Host = value; break;
                    case "cert": _client.CertificateHash = value; break;
                }
            }
        }
#endif

        /// <summary>Bytes per second received and sent over the last minute, as two lines.</summary>
        sealed class TrafficGraph : VisualElement {
            static readonly CustomStyleProperty<Color> s_downColor = new("--lsk-nethud-down");
            static readonly CustomStyleProperty<Color> s_upColor = new("--lsk-nethud-up");

            readonly float[] _down, _up;
            int _next, _count;
            Color _downColor = new(0.42f, 0.71f, 1f), _upColor = new(1f, 0.72f, 0.35f);

            /// <summary>The largest value on show: what the top of the graph stands for.</summary>
            public float Peak { get; private set; }

            public TrafficGraph(int samples) {
                _down = new float[samples];
                _up = new float[samples];
                pickingMode = PickingMode.Ignore;
                generateVisualContent += Draw;
                RegisterCallback<CustomStyleResolvedEvent>(e => {
                    if (e.customStyle.TryGetValue(s_downColor, out Color down)) _downColor = down;
                    if (e.customStyle.TryGetValue(s_upColor, out Color up)) _upColor = up;
                    MarkDirtyRepaint();
                });
            }

            public void Push(float down, float up) {
                _down[_next] = down;
                _up[_next] = up;
                _next = (_next + 1) % _down.Length;
                _count = Mathf.Min(_count + 1, _down.Length);
                Peak = 0f;
                for (int i = 0; i < _down.Length; i++) Peak = Mathf.Max(Peak, Mathf.Max(_down[i], _up[i]));
                MarkDirtyRepaint();
            }

            public void Reset() {
                Array.Clear(_down, 0, _down.Length);
                Array.Clear(_up, 0, _up.Length);
                _next = _count = 0;
                Peak = 0f;
                MarkDirtyRepaint();
            }

            void Draw(MeshGenerationContext context) {
                if (_count < 2) return;
                Rect area = contentRect;
                // Never scale a quiet connection up to fill the graph: 100 B/s of keep-alives
                // should look like the trickle it is.
                float top = Mathf.Max(Peak, 500f);
                Line(context.painter2D, _down, _downColor, area, top);
                Line(context.painter2D, _up, _upColor, area, top);
            }

            void Line(Painter2D painter, float[] values, Color color, Rect area, float top) {
                painter.strokeColor = color;
                painter.lineWidth = 1.5f;
                painter.lineJoin = LineJoin.Round;
                painter.BeginPath();
                int length = values.Length;
                for (int i = 0; i < _count; i++) {
                    // Oldest on the left, the newest sample at the right edge.
                    float value = values[(_next - _count + i + length) % length];
                    var point = new Vector2(
                        area.xMax - (_count - 1 - i) * area.width / (length - 1),
                        area.yMax - Mathf.Clamp01(value / top) * area.height);
                    if (i == 0) painter.MoveTo(point);
                    else painter.LineTo(point);
                }
                painter.Stroke();
            }
        }
    }
}
