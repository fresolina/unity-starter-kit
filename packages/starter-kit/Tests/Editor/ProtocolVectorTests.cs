using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Unity.Scripting.LifecycleManagement;

namespace Acurati.StarterKit.Tests {
    /// <summary>
    /// The C# codec against the Rust one: <c>ProtocolVectors.txt</c> holds every message of the
    /// protocol as the Rust encoders write it (written by <c>server/net/tests/protocol_vectors.rs</c>).
    /// For each line, encoding the same values in C# gives exactly those bytes, decoding them gives
    /// exactly those values, and a <c>bad_</c> line does not decode. Handshake replies are given to
    /// a <see cref="RaceClient"/>, which must come to the outcome the Rust client came to.
    /// </summary>
    public class ProtocolVectorTests {
        const string Path = "Packages/com.acurati.starter-kit/Tests/Editor/ProtocolVectors.txt";
        const uint Nonce = 0x11223344;
        const uint Token = 0xAABBCCDD;
        const uint Fingerprint = 0x01020304;
        const uint ServerId = 0xCAFEF00D;

        public sealed class Vector {
            public int InputSize;
            public string Name;
            public byte[] Bytes;
            public string Outcome;

            public override string ToString() => $"{Name} ({InputSize})";
        }

        [NoAutoStaticsCleanup] // The file, read once; the same in every play session.
        static List<Vector> s_vectors;
        [NoAutoStaticsCleanup]
        static int s_version = -1;

        static List<Vector> Vectors() {
            if (s_vectors != null) return s_vectors;
            var vectors = new List<Vector>();
            int size = 0;
            foreach (string raw in File.ReadAllLines(System.IO.Path.GetFullPath(Path))) {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                string[] parts = line.Split(' ');
                if (parts[0] == "version") {
                    s_version = int.Parse(parts[1], CultureInfo.InvariantCulture);
                } else if (parts[0] == "input_size") {
                    size = int.Parse(parts[1], CultureInfo.InvariantCulture);
                } else {
                    vectors.Add(new Vector {
                        InputSize = size,
                        Name = parts[0],
                        Bytes = Hex(parts[1]),
                        Outcome = parts.Length > 3 && parts[2] == "->" ? string.Join(" ", parts, 3, parts.Length - 3) : null,
                    });
                }
            }
            s_vectors = vectors;
            return vectors;
        }

        static IEnumerable<TestCaseData> Cases() => Vectors().Select(v => new TestCaseData(v).SetName($"{Group(v.Name)}: {v.Name} (input {v.InputSize})"));

        static string Group(string name) {
            string bare = name.StartsWith("bad_") ? name.Substring(4) : name;
            if (bare.StartsWith("query") || bare.StartsWith("server")) return "Discovery";
            if (bare.StartsWith("room_state") || bare.StartsWith("room_list") || bare.StartsWith("room_catalog")) return "Lobby answers";
            if (bare.StartsWith("request_") || bare.StartsWith("room_")) return "Lobby requests";
            // bad_state_ lines are race state chunks; a bad room state is bad_room_state_.
            if ((bare.StartsWith("state_") && !bare.StartsWith("state_chunk") && !name.StartsWith("bad_")) || bare.StartsWith("list") || bare.StartsWith("catalog")) return "Lobby answers";
            if (bare.StartsWith("hello") || bare.StartsWith("connect") || bare.StartsWith("disconnect") || bare.StartsWith("update")) return "Race client";
            return "Race server";
        }

        [Test]
        public void TheFileIsThisProtocolVersion() {
            Vectors();
            Assert.That(s_version, Is.EqualTo(NetProtocol.Version));
        }

        [Test]
        public void EveryCaseHasItsLineAndEveryLineItsCase() {
            var inFile = new HashSet<string>(Vectors().Select(v => $"{v.InputSize} {v.Name}"));
            var claimed = new HashSet<string>();
            foreach (string name in Handled) claimed.Add($"3 {name}");
            foreach (int size in new[] { 3, 4, 1 }) {
                foreach (string name in InputHandled) claimed.Add($"{size} {name}");
            }
            Assert.That(inFile.Except(claimed), Is.Empty, "lines no test checks");
            Assert.That(claimed.Except(inFile), Is.Empty, "tests whose line is missing");
            Assert.That(Vectors().Count, Is.EqualTo(inFile.Count), "a key appears twice");
        }

        [TestCaseSource(nameof(Cases))]
        public void IsWrittenAndReadExactly(Vector v) {
            if (v.Outcome != null) {
                CheckHandshake(v);
            } else if (InputHandled.Contains(v.Name)) {
                CheckInputDependent(v);
            } else {
                Assert.That(v.InputSize, Is.EqualTo(3), "only the input-dependent lines repeat per input size");
                Check(v);
            }
        }

        // ---------------------------------------------------------------------------------------

        [NoAutoStaticsCleanup]
        static readonly string[] InputHandled = {
            "update_every_flag_and_changes", "update_32_changes", "events_input", "events_mixed", "events_cut_at_tick",
            "bad_events_truncated_input",
        };

        [NoAutoStaticsCleanup]
        static readonly string[] Handled = {
            "query", "server", "server_empty_description", "server_full_description", "server_description_cut",
            "bad_server_description_too_long", "bad_server_short",
            "hello_empty_profile", "hello_full_profile", "hello_profile_cut", "connect", "disconnect",
            "update_no_world", "update_hash", "update_wants_state", "update_wants_info", "update_loading",
            "update_40_changes_keeps_newest_32", "update_change_far_back", "bad_update_33_changes", "bad_update_short_flags",
            "challenge", "welcome", "denied_version", "denied_full", "denied_not_invited", "denied_no_reason",
            "denied_trailing_bytes", "welcome_trailing_bytes", "welcome_no_rate", "welcome_rate_30", "welcome_slot_16",
            "challenge_short", "challenge_trailing_bytes", "challenge_other_nonce",
            "events_quiet", "events_leave", "events_join", "events_join_full_profile", "events_keyframe", "events_lead_unknown",
            "events_input_ack_clamped_high", "events_input_ack_clamped_low", "events_first_tick_oversized",
            "bad_events_unknown_code", "bad_events_from_underflow", "bad_events_profile_too_long", "bad_events_keyframe_truncated",
            "state_chunk", "state_chunk_last_short", "state_chunk_full", "bad_state_index_past_total", "bad_state_total_zero",
            "bad_state_too_many_chunks", "bad_state_data_too_long", "info", "bad_info_short",
            "request_create", "request_create_private_empty", "request_create_full", "request_join", "request_leave",
            "request_ready_on", "request_ready_off", "request_profile", "request_profile_cut", "request_member_bytes",
            "request_settings", "request_keepalive", "request_list", "request_catalog", "request_kick",
            "bad_room_header_short", "bad_room_wrong_magic", "bad_room_ready_flag_2", "bad_room_profile_49",
            "room_challenge", "room_denied", "room_denied_version", "room_left", "catalog", "catalog_empty", "catalog_full",
            "bad_room_catalog_1025", "list", "list_empty", "list_full", "bad_room_list_16_entries",
            "state_lobby", "state_countdown", "state_racing", "state_full", "bad_room_state_17_members",
            "bad_room_state_settings_17", "bad_room_state_race_9", "bad_room_state_status_9", "bad_room_state_member_profile_49",
            "bad_room_state_member_bytes_13", "bad_room_list_settings_17", "bad_room_list_status_9", "bad_room_list_listing_33",
            "bad_room_challenge_short", "bad_room_denied_short", "bad_room_left_short",
        };

        static void Check(Vector v) {
            byte[] b = v.Bytes;
            switch (v.Name) {
                // Discovery.
                case "query": {
                    Encodes(b, o => DiscoveryMessages.EncodeQuery(o, Nonce));
                    Assert.That(DiscoveryMessages.TryDecodeQuery(b, out uint nonce), Is.True);
                    Assert.That(nonce, Is.EqualTo(Nonce));
                    return;
                }
                case "server": Server(b, 3, 16, Fill(12, 0x41), Fill(12, 0x41)); return;
                case "server_empty_description": Server(b, 0, 8, Fill(0, 0), Fill(0, 0)); return;
                case "server_full_description": Server(b, 1, 2, Fill(51, 0x20), Fill(51, 0x20)); return;
                case "server_description_cut": Server(b, 1, 2, Fill(60, 0x20), Fill(51, 0x20)); return;
                case "bad_server_description_too_long":
                case "bad_server_short":
                    Assert.That(DiscoveryMessages.TryDecodeAnnouncement(b, out _), Is.False);
                    return;

                // Race, client to server.
                case "hello_empty_profile": Hello(b, Fill(0, 0), Fill(0, 0)); return;
                case "hello_full_profile": Hello(b, Fill(48, 0x40), Fill(48, 0x40)); return;
                case "hello_profile_cut": Hello(b, Fill(60, 0x40), Fill(48, 0x40)); return;
                case "connect": {
                    Encodes(b, o => RaceMessages.EncodeConnect(o, Nonce, Token, Fill(5, 0x40)));
                    Assert.That(RaceMessages.TryDecodeConnect(b, out uint nonce, out uint token, out ReadOnlySpan<byte> profile), Is.True);
                    Assert.That((nonce, token), Is.EqualTo((Nonce, Token)));
                    Assert.That(profile.ToArray(), Is.EqualTo(Fill(5, 0x40)));
                    return;
                }
                case "disconnect": {
                    Encodes(b, o => RaceMessages.EncodeDisconnect(o, Nonce));
                    Assert.That(RaceMessages.TryDecodeDisconnect(b, out uint nonce) && nonce == Nonce, Is.True);
                    return;
                }
                case "update_no_world": Update(b, 3, new UpdateHeader { Now = 9, Ack = NetProtocol.NoWorld }); return;
                case "update_hash": Update(b, 3, new UpdateHeader { Now = 5000, Ack = 4990, Epoch = 3, HasHash = true, HashTick = 4980, Hash = 0xDEADBEEF }); return;
                case "update_wants_state": Update(b, 3, new UpdateHeader { Now = 100, Ack = NetProtocol.NoWorld, Epoch = 1, WantsState = true }); return;
                case "update_wants_info": Update(b, 3, new UpdateHeader { Now = 200, Ack = 190, Epoch = 2, WantsInfo = true }); return;
                case "update_loading": Update(b, 3, new UpdateHeader { Now = 50, Ack = NetProtocol.NoWorld, Loading = true, LoadingEpoch = 4, LoadingHave = 17 }); return;
                case "update_40_changes_keeps_newest_32": {
                    var ticks = Enumerable.Range(0, 40).Select(k => 961u + (uint)k).ToArray();
                    byte[] inputs = Enumerable.Range(0, 40).SelectMany(k => Fill(3, (byte)k)).ToArray();
                    // What arrives is the newest 32.
                    Update(b, 3, new UpdateHeader { Now = 1000, Ack = 990, Epoch = 1 }, ticks, inputs, ticks.Skip(8).ToArray(), inputs.Skip(8 * 3).ToArray());
                    return;
                }
                case "update_change_far_back":
                    // 99 900 ticks back is sent as the most a change can say, 65 535.
                    Update(b, 3, new UpdateHeader { Now = 100_000, Ack = 99_990, Epoch = 1 }, new[] { 100u }, Fill(3, 0x55), new[] { 100_000u - 65_535u }, Fill(3, 0x55));
                    return;
                case "bad_update_33_changes":
                case "bad_update_short_flags":
                    Assert.That(RaceMessages.TryDecodeUpdate(b, 3, out _, new uint[32], new byte[32 * 3], out _), Is.False);
                    return;

                // Events.
                case "events_quiet": Events(b, 3, 1000, 1015, 2, 1017, 1017); return;
                case "events_lead_unknown": Events(b, 3, 1000, 1015, -128, 1017, 1017); return;
                case "events_leave": Events(b, 3, 40, 43, -3, 45, 45, new ServerEvent(41, NetEventKind.Leave, 9)); return;
                case "events_join": Events(b, 3, 40, 43, -3, 45, 45, new ServerEvent(40, NetEventKind.Join, 11, Encoding.ASCII.GetBytes("Frida"))); return;
                case "events_join_full_profile": Events(b, 3, 40, 43, 0, 43, 43, new ServerEvent(42, NetEventKind.Join, 15, Fill(48, 0x40))); return;
                case "events_keyframe": Events(b, 3, 40, 43, 1, 44, 44, new ServerEvent(40, NetEventKind.Keyframe, 0, Fill(20, 0x70))); return;
                case "events_input_ack_clamped_high": Events(b, 3, 100, 110, 5, 110 + 40_000, 110 + 32_767); return;
                case "events_input_ack_clamped_low": Events(b, 3, 49_990, 50_000, -5, 0, 50_000 - 32_768); return;
                case "events_first_tick_oversized": {
                    var events = new[] { new ServerEvent(10, NetEventKind.Keyframe, 0, Fill(1500, 0)), new ServerEvent(11, NetEventKind.Input, 1, Fill(3, 0x30)) };
                    var buffer = new byte[4096];
                    int length = RaceMessages.EncodeEvents(buffer, 10, 20, 2, 20, events, 3, out uint completeTo);
                    Assert.That(buffer.AsSpan(0, length).ToArray(), Is.EqualTo(b));
                    Assert.That(completeTo, Is.EqualTo(11u), "the first tick goes whole; the next waits");
                    Assert.That(b.Length, Is.GreaterThan(NetProtocol.MaxDatagram));
                    Decoded(b, 3, 10, 11, 2, 20, events.Take(1).ToArray());
                    return;
                }
                case "bad_events_unknown_code":
                case "bad_events_from_underflow":
                case "bad_events_profile_too_long":
                case "bad_events_keyframe_truncated":
                    Assert.That(RaceMessages.TryDecodeEvents(b, 3, out _), Is.False);
                    return;

                // Race, server to client.
                case "state_chunk": Chunk(b, 2, 3, 1, Fill(10, 0x50)); return;
                case "state_chunk_last_short": Chunk(b, 2, 3, 2, Fill(7, 0x60)); return;
                case "state_chunk_full": Chunk(b, 9, 21, 20, Fill(1000, 0)); return;
                case "bad_state_index_past_total":
                case "bad_state_total_zero":
                case "bad_state_too_many_chunks":
                case "bad_state_data_too_long":
                    Assert.That(RaceMessages.TryDecodeStateChunk(b, out _), Is.False);
                    return;
                case "info": {
                    var info = new NetworkServerInfo {
                        Players = 3, MaxPlayers = 16, AwakeBodies = 40, TickCostMicroseconds = 250, UptimeSeconds = 3600,
                        StatesSent = 5, Keyframes = 1, Mismatches = 2, EventsHeld = 17,
                    };
                    Encodes(b, o => RaceMessages.EncodeInfo(o, info));
                    Assert.That(RaceMessages.TryDecodeInfo(b, out NetworkServerInfo read), Is.True);
                    Assert.That(read, Is.EqualTo(info));
                    return;
                }
                case "bad_info_short":
                    Assert.That(RaceMessages.TryDecodeInfo(b, out _), Is.False);
                    return;

                // Lobby, client to server.
                case "request_create": Request(b, 1, NetProtocol.OpCreate, r => { r.Public = true; r.Max = 8; r.Settings.Set(Fill(2, 0x10)); r.Profile.Set(Fill(5, 0x40)); r.Bytes.Set(Fill(9, 0x80)); }); return;
                case "request_create_private_empty": Request(b, 2, NetProtocol.OpCreate, r => r.Max = 2); return;
                case "request_create_full": Request(b, 3, NetProtocol.OpCreate, r => { r.Public = true; r.Max = 16; r.Settings.Set(Fill(16, 0x10)); r.Profile.Set(Fill(48, 0x40)); r.Bytes.Set(Fill(12, 0x80)); }); return;
                case "request_join": Request(b, 4, NetProtocol.OpJoin, r => { r.Number = 482_913; r.Profile.Set(Fill(5, 0x40)); r.Bytes.Set(Fill(9, 0x80)); }); return;
                case "request_leave": Request(b, 5, NetProtocol.OpLeave, _ => { }); return;
                case "request_ready_on": Request(b, 6, NetProtocol.OpReady, r => r.Ready = true); return;
                case "request_ready_off": Request(b, 7, NetProtocol.OpReady, _ => { }); return;
                case "request_profile": Request(b, 8, NetProtocol.OpProfile, r => r.Profile.Set(Fill(48, 0x40))); return;
                case "request_profile_cut": Request(b, 9, NetProtocol.OpProfile, r => r.Profile.Set(Fill(60, 0x40))); return;
                case "request_member_bytes": Request(b, 10, NetProtocol.OpMemberBytes, r => r.Bytes.Set(Fill(12, 0x80))); return;
                case "request_settings": Request(b, 11, NetProtocol.OpSettings, r => { r.Max = 16; r.Settings.Set(Fill(16, 0x10)); }); return;
                case "request_keepalive": Request(b, 0xFFFF, NetProtocol.OpKeepalive, r => r.Acked = 0xBEEF); return;
                case "request_list": Request(b, 0, NetProtocol.OpList, r => r.Page = 3); return;
                case "request_catalog": Request(b, 0, NetProtocol.OpCatalog, _ => { }); return;
                case "request_kick": Request(b, 0x8000, NetProtocol.OpKick, r => r.Member = 5); return;
                case "bad_room_header_short":
                case "bad_room_wrong_magic":
                    Assert.That(RoomMessages.TryDecodeRequestHeader(b, out _), Is.False);
                    return;
                case "bad_room_ready_flag_2":
                case "bad_room_profile_49": {
                    Assert.That(RoomMessages.TryDecodeRequestHeader(b, out RoomHeader header), Is.True);
                    Assert.That(RoomMessages.TryDecodeRequest(header.Op, b.AsSpan(NetProtocol.RoomRequestHeader), new RoomRequest()), Is.False);
                    return;
                }

                // Lobby, server to client.
                case "room_challenge": {
                    Encodes(b, o => RoomMessages.EncodeChallenge(o, Nonce, Token));
                    Assert.That(RoomMessages.TryDecodeChallenge(b, out uint nonce, out uint token), Is.True);
                    Assert.That((nonce, token), Is.EqualTo((Nonce, Token)));
                    return;
                }
                case "room_denied": Denied(b, 4, NetProtocol.RoomRateLimited, 42); return;
                case "room_denied_version":
                    Denied(b, 0, NetProtocol.RoomVersion, 0);
                    // Frozen across all versions: type, nonce, seq 0, reason 7, 0.
                    Assert.That(b, Is.EqualTo(new byte[] { 0x8A, 0x44, 0x33, 0x22, 0x11, 0, 0, 7, 0 }));
                    return;
                case "room_left": {
                    Encodes(b, o => RoomMessages.EncodeLeft(o, Nonce, 5));
                    Assert.That(RoomMessages.TryDecodeLeft(b, out uint nonce, out ushort seq), Is.True);
                    Assert.That((nonce, seq), Is.EqualTo((Nonce, (ushort)5)));
                    return;
                }
                case "bad_room_challenge_short":
                    Assert.That(RoomMessages.TryDecodeChallenge(b, out _, out _), Is.False);
                    return;
                case "bad_room_denied_short":
                    Assert.That(RoomMessages.TryDecodeDenied(b, out _, out _, out _, out _), Is.False);
                    return;
                case "bad_room_left_short":
                    Assert.That(RoomMessages.TryDecodeLeft(b, out _, out _), Is.False);
                    return;
                case "catalog": Catalog(b, Fill(300, 0), Fill(300, 0)); return;
                case "catalog_empty": Catalog(b, Fill(0, 0), Fill(0, 0)); return;
                case "catalog_full": Catalog(b, Fill(1024, 7), Fill(1024, 7)); return;
                case "bad_room_catalog_1025":
                    Assert.That(RoomMessages.TryDecodeCatalog(b, out _, out _), Is.False);
                    return;
                case "list": {
                    var list = new RoomList { Page = 1, Total = 17 };
                    Entry(list.Add(), 482_913, 3, 8, NetProtocol.PhaseLobby, Fill(1, 0), Fill(0, 0), Encoding.ASCII.GetBytes("Anna"));
                    Entry(list.Add(), 999_999, 16, 16, NetProtocol.PhaseRacing, Fill(16, 0x10), Fill(8, 0x20), Fill(32, 0x30));
                    List(b, list);
                    return;
                }
                case "list_empty": List(b, new RoomList()); return;
                case "list_full": {
                    var list = new RoomList { Page = 0xFFFF, Total = 0xFFFF };
                    for (int i = 0; i < NetProtocol.RoomsPerPage; i++) Entry(list.Add(), 100_000 + (uint)i, (byte)i, 16, (byte)(i % 3), Fill(16, (byte)i), Fill(8, (byte)i), Fill(32, (byte)i));
                    List(b, list);
                    return;
                }
                case "bad_room_list_16_entries":
                case "bad_room_list_settings_17":
                case "bad_room_list_status_9":
                case "bad_room_list_listing_33":
                    Assert.That(RoomMessages.TryDecodeList(b, out _, new RoomList()), Is.False);
                    return;
                case "state_lobby": {
                    var room = new RoomView { Number = 482_913, Revision = 7, Max = 8, Public = true };
                    room.Settings.Set(Fill(1, 0));
                    Member(room, 0, NetProtocol.MemberReady | NetProtocol.MemberOwner, Fill(5, 0x40), Fill(9, 0x80));
                    State(b, 4, room);
                    return;
                }
                case "state_countdown": {
                    var room = new RoomView { Number = 654_321, Revision = 0xFFFF, Phase = NetProtocol.PhaseCountdown, CountdownTicks = 300, RaceNo = 255, You = 5, Owner = 7, Max = 3 };
                    Member(room, 0, NetProtocol.MemberReady, Fill(0, 0), Fill(0, 0));
                    Member(room, 5, NetProtocol.MemberReady, Fill(3, 1), Fill(1, 2));
                    Member(room, 7, NetProtocol.MemberReady | NetProtocol.MemberOwner, Fill(48, 0x40), Fill(12, 0x80));
                    State(b, 0x8001, room);
                    return;
                }
                case "state_racing": {
                    var room = new RoomView { Number = 100_000, Revision = 2, Phase = NetProtocol.PhaseRacing, RaceNo = 1, You = 1, Max = 4, Public = true };
                    room.Settings.Set(Fill(1, 0));
                    room.Race.Set(Fill(8, 0x20));
                    room.Status.Set(Fill(3, 0x30));
                    Member(room, 0, NetProtocol.MemberInRace | NetProtocol.MemberOwner, Fill(5, 0x40), Fill(9, 0x80));
                    Member(room, 1, NetProtocol.MemberInRace, Fill(4, 0x50), Fill(9, 0x90));
                    Member(room, 2, 0, Fill(3, 0x60), Fill(9, 0xA0));
                    State(b, 3, room);
                    return;
                }
                case "state_full": {
                    var room = new RoomView { Number = 999_999, Revision = 0x1234, Phase = NetProtocol.PhaseCountdown, CountdownTicks = 0xFFFF, RaceNo = 0x9A, You = 15, Owner = 3, Max = 16, Public = true };
                    room.Settings.Set(Fill(16, 0x10));
                    room.Race.Set(Fill(8, 0x20));
                    room.Status.Set(Fill(8, 0x30));
                    for (int i = 0; i < 16; i++) Member(room, (byte)i, (byte)(i % 8), Fill(48, (byte)i), Fill(12, (byte)i));
                    State(b, 0x5678, room);
                    Assert.That(b.Length, Is.EqualTo(NetProtocol.RoomStateMax));
                    return;
                }
                case "bad_room_state_17_members":
                case "bad_room_state_settings_17":
                case "bad_room_state_race_9":
                case "bad_room_state_status_9":
                case "bad_room_state_member_profile_49":
                case "bad_room_state_member_bytes_13":
                    Assert.That(RoomMessages.TryDecodeState(b, out _, out _, new RoomView()), Is.False);
                    return;
                default:
                    Assert.Fail($"no test reads the line {v.Name}");
                    return;
            }
        }

        static void CheckInputDependent(Vector v) {
            byte[] b = v.Bytes;
            int n = v.InputSize;
            switch (v.Name) {
                case "update_every_flag_and_changes": {
                    var header = new UpdateHeader {
                        Now = 5000, Ack = 4990, Epoch = 3, HasHash = true, HashTick = 4980, Hash = 0xDEADBEEF, WantsState = true,
                        WantsInfo = true, Loading = true, LoadingEpoch = 4, LoadingHave = 17,
                    };
                    var ticks = new[] { 4995u, 5000u };
                    byte[] inputs = Fill(n, 0x11).Concat(Fill(n, 0x21)).ToArray();
                    Update(b, n, header, ticks, inputs, ticks, inputs);
                    return;
                }
                case "update_32_changes": {
                    var ticks = Enumerable.Range(0, 32).Select(k => 969u + (uint)k).ToArray();
                    byte[] inputs = Enumerable.Range(0, 32).SelectMany(k => Fill(n, (byte)k)).ToArray();
                    Update(b, n, new UpdateHeader { Now = 1000, Ack = 990, Epoch = 1 }, ticks, inputs, ticks, inputs);
                    return;
                }
                case "events_input": Events(b, n, 40, 43, -3, 45, 45, new ServerEvent(41, NetEventKind.Input, 2, Fill(n, 0x30))); return;
                case "events_mixed":
                    Events(b, n, 40, 400, -3, 405, 405,
                        new ServerEvent(40, NetEventKind.Keyframe, 0, new byte[] { 1, 2, 3 }),
                        new ServerEvent(41, NetEventKind.Input, 2, Fill(n, 0x30)),
                        new ServerEvent(41, NetEventKind.Leave, 9),
                        new ServerEvent(41, NetEventKind.Join, 11, Encoding.ASCII.GetBytes("Frida")),
                        new ServerEvent(300, NetEventKind.Input, 15, Fill(n, 0)));
                    return;
                case "events_cut_at_tick": {
                    var events = new List<ServerEvent>();
                    for (uint tick = 100; tick < 400; tick++) {
                        for (byte slot = 0; slot < NetProtocol.MaxPlayers; slot++) events.Add(new ServerEvent(tick, NetEventKind.Input, slot, Fill(n, (byte)tick)));
                    }
                    var buffer = new byte[4096];
                    int length = RaceMessages.EncodeEvents(buffer, 100, 400, 2, 380, events.ToArray(), n, out uint completeTo);
                    Assert.That(buffer.AsSpan(0, length).ToArray(), Is.EqualTo(b));
                    Assert.That(length, Is.LessThanOrEqualTo(NetProtocol.MaxDatagram));
                    Assert.That(completeTo, Is.GreaterThan(100u).And.LessThan(400u));
                    Decoded(b, n, 100, completeTo, 2, 380, events.Where(e => e.Tick < completeTo).ToArray());
                    return;
                }
                case "bad_events_truncated_input":
                    Assert.That(RaceMessages.TryDecodeEvents(b, n, out _), Is.False);
                    return;
                default:
                    Assert.Fail($"no test reads the line {v.Name}");
                    return;
            }
        }

        /// <summary>A handshake reply as a client in Connecting with nonce <see cref="Nonce"/> takes it.</summary>
        static void CheckHandshake(Vector v) {
            byte[] b = v.Bytes;
            switch (v.Name) {
                case "challenge": Encodes(b, o => RaceMessages.EncodeChallenge(o, Nonce, Token)); break;
                case "welcome": Encodes(b, o => RaceMessages.EncodeWelcome(o, Nonce, 5)); break;
                case "denied_version": Encodes(b, o => RaceMessages.EncodeDenied(o, Nonce, NetProtocol.DeniedVersion)); break;
                case "denied_full": Encodes(b, o => RaceMessages.EncodeDenied(o, Nonce, NetProtocol.DeniedFull)); break;
                case "denied_not_invited": Encodes(b, o => RaceMessages.EncodeDenied(o, Nonce, NetProtocol.DeniedNotInvited)); break;
                case "denied_no_reason":
                    Assert.That(RaceMessages.TryDecodeDenied(b, out _, out bool hasReason, out _), Is.True);
                    Assert.That(hasReason, Is.False);
                    break;
                case "welcome_no_rate":
                    Assert.That(RaceMessages.TryDecodeWelcome(b, out _, out _, out _), Is.False);
                    break;
                case "challenge_short":
                    Assert.That(RaceMessages.TryDecodeChallenge(b, out _, out _), Is.False);
                    break;
            }

            using var client = new RaceClient(LskWorldApi.Instance, ReadOnlySpan<byte>.Empty) { Clock = null };
            client.Connect(Nonce);
            client.Update(0f);
            while (client.Outgoing.TryDequeue(out _, out _)) { }
            client.Receive(b);
            client.Update(0f);
            int slot = client.State == NetworkState.Connected ? client.Slot : 0;
            string next = !client.Outgoing.TryDequeue(out byte[] packet, out _) ? "none" : packet[0] switch {
                NetProtocol.Hello => "hello",
                NetProtocol.Connect => "connect",
                NetProtocol.Update => "update",
                NetProtocol.Disconnect => "disconnect",
                _ => $"type {packet[0]:x2}",
            };
            Assert.That($"{client.State} {slot} {next}", Is.EqualTo(v.Outcome));
        }

        // ---------------------------------------------------------------------------------------

        delegate int Encoder(Span<byte> buffer);

        static void Encodes(byte[] expected, Encoder encode) {
            var buffer = new byte[4096];
            int length = encode(buffer);
            Assert.That(buffer.AsSpan(0, length).ToArray(), Is.EqualTo(expected), "the C# encoder writes other bytes than Rust's");
        }

        static void Server(byte[] b, byte players, byte max, byte[] description, byte[] read) {
            Encodes(b, o => DiscoveryMessages.EncodeAnnouncement(o, Nonce, NetProtocol.Version, ServerId, players, max, description));
            Assert.That(DiscoveryMessages.TryDecodeAnnouncement(b, out Announcement server), Is.True);
            Assert.That((server.Nonce, server.Version, server.Id, server.Players, server.MaxPlayers), Is.EqualTo((Nonce, NetProtocol.Version, ServerId, players, max)));
            Assert.That(server.Description.ToArray(), Is.EqualTo(read));
        }

        static void Hello(byte[] b, byte[] profile, byte[] read) {
            Encodes(b, o => RaceMessages.EncodeHello(o, Nonce, Fingerprint, profile));
            Assert.That(RaceMessages.TryDecodeHello(b, out uint magic, out byte version, out uint nonce, out uint fingerprint, out ReadOnlySpan<byte> got), Is.True);
            Assert.That((magic, version, nonce, fingerprint), Is.EqualTo((NetProtocol.Magic, NetProtocol.Version, Nonce, Fingerprint)));
            Assert.That(got.ToArray(), Is.EqualTo(read));
        }

        static void Update(byte[] b, int n, UpdateHeader header) => Update(b, n, header, Array.Empty<uint>(), Array.Empty<byte>(), Array.Empty<uint>(), Array.Empty<byte>());

        static void Update(byte[] b, int n, UpdateHeader header, uint[] ticks, byte[] inputs, uint[] readTicks, byte[] readInputs) {
            Encodes(b, o => RaceMessages.EncodeUpdate(o, header, ticks, inputs, n));
            var gotTicks = new uint[NetProtocol.MaxInputChanges];
            var gotInputs = new byte[NetProtocol.MaxInputChanges * n];
            Assert.That(RaceMessages.TryDecodeUpdate(b, n, out UpdateHeader got, gotTicks, gotInputs, out int count), Is.True);
            Assert.That(got, Is.EqualTo(header));
            Assert.That(gotTicks.Take(count).ToArray(), Is.EqualTo(readTicks));
            Assert.That(gotInputs.Take(count * n).ToArray(), Is.EqualTo(readInputs));
        }

        static void Events(byte[] b, int n, uint from, uint to, sbyte lead, uint inputAck, uint readAck, params ServerEvent[] events) {
            var buffer = new byte[4096];
            int length = RaceMessages.EncodeEvents(buffer, from, to, lead, inputAck, events, n, out uint completeTo);
            Assert.That(buffer.AsSpan(0, length).ToArray(), Is.EqualTo(b), "the C# encoder writes other bytes than Rust's");
            Assert.That(completeTo, Is.EqualTo(to));
            Decoded(b, n, from, to, lead, readAck, events);
        }

        static void Decoded(byte[] b, int n, uint from, uint to, sbyte lead, uint inputAck, ServerEvent[] events) {
            Assert.That(RaceMessages.TryDecodeEvents(b, n, out EventsMessage message), Is.True);
            Assert.That((message.From, message.To, message.Lead, message.InputAck, message.Count), Is.EqualTo((from, to, lead, inputAck, events.Length)));
            EventCursor cursor = message.Events;
            foreach (ServerEvent expected in events) {
                Assert.That(cursor.TryNext(out NetEvent e), Is.True);
                Assert.That((e.Tick, e.Kind, e.Slot), Is.EqualTo((expected.Tick, expected.Kind, expected.Slot)));
                Assert.That(e.Payload.ToArray(), Is.EqualTo(expected.Payload));
            }
            Assert.That(cursor.TryNext(out _), Is.False);
        }

        static void Chunk(byte[] b, byte epoch, ushort total, ushort index, byte[] data) {
            Encodes(b, o => RaceMessages.EncodeStateChunk(o, epoch, total, index, data));
            Assert.That(RaceMessages.TryDecodeStateChunk(b, out StateChunk chunk), Is.True);
            Assert.That((chunk.Epoch, chunk.Total, chunk.Index), Is.EqualTo((epoch, total, index)));
            Assert.That(chunk.Data.ToArray(), Is.EqualTo(data));
        }

        static void Request(byte[] b, ushort seq, byte op, Action<RoomRequest> fill) {
            var request = new RoomRequest();
            request.Clear(op);
            fill(request);
            var header = new RoomHeader(NetProtocol.Version, Nonce, Token, seq, op);
            Encodes(b, o => RoomMessages.EncodeRequest(o, header, request));
            Assert.That(RoomMessages.TryDecodeRequestHeader(b, out RoomHeader read), Is.True);
            Assert.That(read, Is.EqualTo(header));
            var decoded = new RoomRequest();
            Assert.That(RoomMessages.TryDecodeRequest(read.Op, b.AsSpan(NetProtocol.RoomRequestHeader), decoded), Is.True);
            // What was read encodes to the same bytes: every field came through.
            Encodes(b, o => RoomMessages.EncodeRequest(o, read, decoded));
            Assert.That(NetProtocol.IsSequencedOp(op), Is.EqualTo(op is not (NetProtocol.OpKeepalive or NetProtocol.OpList or NetProtocol.OpCatalog)));
        }

        static void Denied(byte[] b, ushort seq, byte reason, byte retry) {
            Encodes(b, o => RoomMessages.EncodeDenied(o, Nonce, seq, reason, retry));
            Assert.That(RoomMessages.TryDecodeDenied(b, out uint nonce, out ushort readSeq, out byte readReason, out byte readRetry), Is.True);
            Assert.That((nonce, readSeq, readReason, readRetry), Is.EqualTo((Nonce, seq, reason, retry)));
        }

        static void Catalog(byte[] b, byte[] catalog, byte[] read) {
            Encodes(b, o => RoomMessages.EncodeCatalog(o, Nonce, catalog));
            Assert.That(RoomMessages.TryDecodeCatalog(b, out uint nonce, out ReadOnlySpan<byte> got), Is.True);
            Assert.That(nonce, Is.EqualTo(Nonce));
            Assert.That(got.ToArray(), Is.EqualTo(read));
        }

        static void Entry(ListEntry entry, uint number, byte members, byte max, byte phase, byte[] settings, byte[] status, byte[] listing) {
            entry.Number = number;
            entry.Members = members;
            entry.Max = max;
            entry.Phase = phase;
            entry.Settings.Set(settings);
            entry.Status.Set(status);
            entry.Listing.Set(listing);
        }

        static void List(byte[] b, RoomList list) {
            Encodes(b, o => RoomMessages.EncodeList(o, Nonce, list));
            var read = new RoomList();
            Assert.That(RoomMessages.TryDecodeList(b, out uint nonce, read), Is.True);
            Assert.That(nonce, Is.EqualTo(Nonce));
            Assert.That((read.Page, read.Total, read.Count), Is.EqualTo((list.Page, list.Total, list.Count)));
            Encodes(b, o => RoomMessages.EncodeList(o, nonce, read));
            // A copy to keep is the same list, byte for byte.
            var kept = new RoomList();
            kept.CopyFrom(read);
            Encodes(b, o => RoomMessages.EncodeList(o, nonce, kept));
        }

        static void Member(RoomView room, byte index, int flags, byte[] profile, byte[] bytes) {
            LobbyMember member = room.AddMember();
            member.Index = index;
            member.Flags = (byte)flags;
            member.Profile.Set(profile);
            member.Bytes.Set(bytes);
        }

        static void State(byte[] b, ushort applied, RoomView room) {
            Encodes(b, o => RoomMessages.EncodeState(o, Nonce, applied, room));
            var read = new RoomView();
            Assert.That(RoomMessages.TryDecodeState(b, out uint nonce, out ushort readApplied, read), Is.True);
            Assert.That((nonce, readApplied), Is.EqualTo((Nonce, applied)));
            Assert.That((read.Number, read.Revision, read.Phase, read.CountdownTicks, read.RaceNo, read.You, read.Owner, read.Max, read.Public, read.MemberCount),
                Is.EqualTo((room.Number, room.Revision, room.Phase, room.CountdownTicks, room.RaceNo, room.You, room.Owner, room.Max, room.Public, room.MemberCount)));
            Encodes(b, o => RoomMessages.EncodeState(o, nonce, readApplied, read));
            var kept = new RoomView();
            kept.CopyFrom(read);
            Encodes(b, o => RoomMessages.EncodeState(o, nonce, readApplied, kept));
        }

        /// <summary><paramref name="count"/> bytes counting up from <paramref name="start"/>, wrapping: the Rust test's <c>fill</c>.</summary>
        internal static byte[] Fill(int count, byte start) {
            var bytes = new byte[count];
            for (int i = 0; i < count; i++) bytes[i] = unchecked((byte)(start + i));
            return bytes;
        }

        static byte[] Hex(string hex) {
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = byte.Parse(hex.Substring(2 * i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return bytes;
        }
    }
}
