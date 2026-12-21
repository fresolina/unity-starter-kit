using System;

namespace Acurati.StarterKit {
    /// <summary>The fixed part of an <c>UPDATE</c> (0x03): what a client tells the server besides its input changes.</summary>
    public struct UpdateHeader {
        /// <summary>The newest tick the client has simulated an input for.</summary>
        public uint Now;
        /// <summary>The client holds the server's world as of this tick; <see cref="NetProtocol.NoWorld"/> while it has none.</summary>
        public uint Ack;
        /// <summary>Which state transfer that world came from.</summary>
        public byte Epoch;
        /// <summary>A hash of that world at <see cref="HashTick"/> follows (flag 1).</summary>
        public bool HasHash;
        public uint HashTick, Hash;
        /// <summary>The client cannot go on from what it has (flag 2).</summary>
        public bool WantsState;
        /// <summary>A debug display is up: keep the INFO messages coming (flag 8).</summary>
        public bool WantsInfo;
        /// <summary>A state transfer is in progress (flag 4): its epoch and the chunks received without a gap.</summary>
        public bool Loading;
        public byte LoadingEpoch;
        public ushort LoadingHave;
    }

    /// <summary>One chunk of a world state (<c>STATE</c>, 0x85). Points into the datagram.</summary>
    public readonly ref struct StateChunk {
        public readonly byte Epoch;
        public readonly ushort Total;
        public readonly ushort Index;
        public readonly ReadOnlySpan<byte> Data;

        public StateChunk(byte epoch, ushort total, ushort index, ReadOnlySpan<byte> data) {
            Epoch = epoch;
            Total = total;
            Index = index;
            Data = data;
        }
    }

    public enum NetEventKind : byte {
        /// <summary>The player in <see cref="NetEvent.Slot"/> holds these controls from now on (codes 0x00 to 0x0F).</summary>
        Input,
        /// <summary>The player in the slot is gone (0x10 to 0x1F).</summary>
        Leave,
        /// <summary>A player with this profile has taken the slot (0x20 to 0x2F).</summary>
        Join,
        /// <summary>The world is this, exactly (0xFF): every peer rebuilds its world from these bytes.</summary>
        Keyframe,
    }

    /// <summary>One event of an <see cref="EventsMessage"/>. Points into the datagram.</summary>
    public readonly ref struct NetEvent {
        public readonly uint Tick;
        public readonly NetEventKind Kind;
        /// <summary>The player slot; 0 for a keyframe.</summary>
        public readonly byte Slot;
        /// <summary>The input bytes, the profile, or the keyframe's bytes; empty for a leave.</summary>
        public readonly ReadOnlySpan<byte> Payload;

        public NetEvent(uint tick, NetEventKind kind, byte slot, ReadOnlySpan<byte> payload) {
            Tick = tick;
            Kind = kind;
            Slot = slot;
            Payload = payload;
        }
    }

    /// <summary>An event to encode (tests and fake servers).</summary>
    public struct ServerEvent {
        public uint Tick;
        public NetEventKind Kind;
        public byte Slot;
        public byte[] Payload;

        public ServerEvent(uint tick, NetEventKind kind, byte slot, byte[] payload = null) {
            Tick = tick;
            Kind = kind;
            Slot = slot;
            Payload = payload ?? Array.Empty<byte>();
        }
    }

    /// <summary>Walks the events of an <see cref="EventsMessage"/> in message order, allocating nothing.</summary>
    public ref struct EventCursor {
        readonly ReadOnlySpan<byte> _data;
        readonly uint _from;
        readonly int _inputSize;
        int _at;
        int _left;

        internal EventCursor(ReadOnlySpan<byte> data, int count, uint from, int inputSize) {
            _data = data;
            _from = from;
            _inputSize = inputSize;
            _at = 0;
            _left = count;
        }

        /// <summary>The next event without moving past it; false when there are no more.</summary>
        public bool TryPeek(out NetEvent next) => Read(_at, out next, out _);

        /// <summary>The next event, moving past it; false when there are no more.</summary>
        public bool TryNext(out NetEvent next) {
            if (!Read(_at, out next, out int end)) return false;
            _at = end;
            _left--;
            return true;
        }

        bool Read(int at, out NetEvent next, out int end) {
            next = default;
            end = at;
            if (_left <= 0) return false;
            var r = new PacketReader(_data.Slice(at));
            bool ok = RaceMessages.ReadEvent(ref r, _from, _inputSize, out next);
            end = _data.Length - r.Remaining.Length;
            return ok;
        }
    }

    /// <summary>An <c>EVENTS</c> message (0x83): everything that happened in the ticks <see cref="From"/> to <see cref="To"/>. Points into the datagram.</summary>
    public readonly ref struct EventsMessage {
        public readonly uint From;
        /// <summary>The client may simulate up to this tick: there are no events before it but these.</summary>
        public readonly uint To;
        /// <summary>How many ticks early the client's last update arrived; <see cref="NetProtocol.LeadUnknown"/> before the server has heard one.</summary>
        public readonly sbyte Lead;
        /// <summary>The newest <c>now</c> the server has received from this client.</summary>
        public readonly uint InputAck;
        public readonly int Count;
        readonly ReadOnlySpan<byte> _events;
        readonly int _inputSize;

        public EventsMessage(uint from, uint to, sbyte lead, uint inputAck, int count, ReadOnlySpan<byte> events, int inputSize) {
            From = from;
            To = to;
            Lead = lead;
            InputAck = inputAck;
            Count = count;
            _events = events;
            _inputSize = inputSize;
        }

        /// <summary>The events, in message order (tick order, as the server applied them).</summary>
        public EventCursor Events => new(_events, Count, From, _inputSize);
    }

    /// <summary>
    /// Encoders and decoders of the race messages, both directions, byte for byte as
    /// <c>server/net/src/protocol.rs</c> (PROTOCOL.md, "Race session"). Encoders write into a span
    /// and return the length; decoders take the whole datagram, type byte included, and return
    /// false exactly where the Rust decoder returns <c>None</c>. Inputs are opaque bytes of the
    /// world's input size, passed to every function that needs it.
    /// </summary>
    public static class RaceMessages {
        // Client to server.

        /// <summary>A HELLO: asks for a slot. The profile is cut to <see cref="NetProtocol.MaxProfile"/> bytes.</summary>
        public static int EncodeHello(Span<byte> buffer, uint nonce, uint fingerprint, ReadOnlySpan<byte> profile) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.Hello);
            w.U32(NetProtocol.Magic);
            w.U8(NetProtocol.Version);
            w.U32(nonce);
            w.U32(fingerprint);
            w.Bytes(profile, NetProtocol.MaxProfile);
            return w.Length;
        }

        /// <summary>A CONNECT: the hello again, with the challenge's token.</summary>
        public static int EncodeConnect(Span<byte> buffer, uint nonce, uint token, ReadOnlySpan<byte> profile) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.Connect);
            w.U32(nonce);
            w.U32(token);
            w.Bytes(profile, NetProtocol.MaxProfile);
            return w.Length;
        }

        /// <summary>A DISCONNECT: the server acts on it only under the session's nonce.</summary>
        public static int EncodeDisconnect(Span<byte> buffer, uint nonce) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.Disconnect);
            w.U32(nonce);
            return w.Length;
        }

        /// <summary>
        /// An update. The changes are <paramref name="changeTicks"/>, oldest first, with their
        /// inputs one after another in <paramref name="changeInputs"/>; of more than
        /// <see cref="NetProtocol.MaxInputChanges"/> only the newest are written. Each goes as the
        /// number of ticks before <c>Now</c>, at most 65535.
        /// </summary>
        public static int EncodeUpdate(Span<byte> buffer, in UpdateHeader update, ReadOnlySpan<uint> changeTicks, ReadOnlySpan<byte> changeInputs, int inputSize) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.Update);
            w.U32(update.Now);
            w.U32(update.Ack);
            w.U8(update.Epoch);
            byte flags = 0;
            if (update.HasHash) flags |= NetProtocol.UpdateHasHash;
            if (update.WantsState) flags |= NetProtocol.UpdateWantsState;
            if (update.WantsInfo) flags |= NetProtocol.UpdateWantsInfo;
            if (update.Loading) flags |= NetProtocol.UpdateLoading;
            w.U8(flags);
            if (update.HasHash) {
                w.U32(update.HashTick);
                w.U32(update.Hash);
            }
            if (update.Loading) {
                w.U8(update.LoadingEpoch);
                w.U16(update.LoadingHave);
            }
            // Keep the newest: the oldest are the ones most likely to have arrived already.
            int skip = Math.Max(0, changeTicks.Length - NetProtocol.MaxInputChanges);
            w.U8((byte)(changeTicks.Length - skip));
            for (int i = skip; i < changeTicks.Length; i++) {
                w.U16((ushort)Math.Min(update.Now - changeTicks[i], ushort.MaxValue));
                w.Raw(changeInputs.Slice(i * inputSize, inputSize));
            }
            return w.Length;
        }

        /// <summary>
        /// Reads an update (tests and fake servers) into <paramref name="changeTicks"/> and
        /// <paramref name="changeInputs"/>, which must hold <see cref="NetProtocol.MaxInputChanges"/>
        /// changes.
        /// </summary>
        public static bool TryDecodeUpdate(ReadOnlySpan<byte> data, int inputSize, out UpdateHeader update, Span<uint> changeTicks, Span<byte> changeInputs, out int changeCount) {
            var r = new PacketReader(data);
            update = default;
            changeCount = 0;
            bool ok = r.U8() == NetProtocol.Update;
            update.Now = r.U32();
            update.Ack = r.U32();
            update.Epoch = r.U8();
            byte flags = r.U8();
            update.HasHash = (flags & NetProtocol.UpdateHasHash) != 0;
            update.WantsState = (flags & NetProtocol.UpdateWantsState) != 0;
            update.WantsInfo = (flags & NetProtocol.UpdateWantsInfo) != 0;
            update.Loading = (flags & NetProtocol.UpdateLoading) != 0;
            if (update.HasHash) {
                update.HashTick = r.U32();
                update.Hash = r.U32();
            }
            if (update.Loading) {
                update.LoadingEpoch = r.U8();
                update.LoadingHave = r.U16();
            }
            int count = r.U8();
            if (!ok || r.Failed || count > NetProtocol.MaxInputChanges) return false;
            for (int i = 0; i < count; i++) {
                changeTicks[i] = update.Now - r.U16();
                r.Take(inputSize).CopyTo(changeInputs.Slice(i * inputSize, inputSize));
                if (r.Failed) return false;
            }
            changeCount = count;
            return true;
        }

        /// <summary>Reads a hello (tests and fake servers): every field present, the profile at most <see cref="NetProtocol.MaxProfile"/> bytes.</summary>
        public static bool TryDecodeHello(ReadOnlySpan<byte> data, out uint magic, out byte version, out uint nonce, out uint fingerprint, out ReadOnlySpan<byte> profile) {
            var r = new PacketReader(data);
            bool ok = r.U8() == NetProtocol.Hello;
            magic = r.U32();
            version = r.U8();
            nonce = r.U32();
            fingerprint = r.U32();
            profile = r.Bytes(NetProtocol.MaxProfile);
            return ok && !r.Failed;
        }

        /// <summary>Reads a connect (tests and fake servers).</summary>
        public static bool TryDecodeConnect(ReadOnlySpan<byte> data, out uint nonce, out uint token, out ReadOnlySpan<byte> profile) {
            var r = new PacketReader(data);
            bool ok = r.U8() == NetProtocol.Connect;
            nonce = r.U32();
            token = r.U32();
            profile = r.Bytes(NetProtocol.MaxProfile);
            return ok && !r.Failed;
        }

        /// <summary>Reads a disconnect (tests and fake servers).</summary>
        public static bool TryDecodeDisconnect(ReadOnlySpan<byte> data, out uint nonce) {
            var r = new PacketReader(data);
            bool ok = r.U8() == NetProtocol.Disconnect;
            nonce = r.U32();
            return ok && !r.Failed;
        }

        // Server to client: the handshake replies are read leniently, field by field, as client.rs
        // reads them. Trailing bytes are ignored.

        /// <summary>A challenge: false only when the type is another or the nonce or the token is missing.</summary>
        public static bool TryDecodeChallenge(ReadOnlySpan<byte> data, out uint nonce, out uint token) {
            var r = new PacketReader(data);
            bool ok = r.U8() == NetProtocol.Challenge;
            nonce = r.U32();
            token = r.U32();
            return ok && !r.Failed;
        }

        /// <summary>A welcome: false only when the type is another or the nonce, slot or tick rate is missing. The values are not checked here.</summary>
        public static bool TryDecodeWelcome(ReadOnlySpan<byte> data, out uint nonce, out byte slot, out byte tickRate) {
            var r = new PacketReader(data);
            bool ok = r.U8() == NetProtocol.Welcome;
            nonce = r.U32();
            slot = r.U8();
            tickRate = r.U8();
            return ok && !r.Failed;
        }

        /// <summary>A denial: false only when the type is another or the nonce is missing. A missing reason gives <paramref name="hasReason"/> false.</summary>
        public static bool TryDecodeDenied(ReadOnlySpan<byte> data, out uint nonce, out bool hasReason, out byte reason) {
            var r = new PacketReader(data);
            bool ok = r.U8() == NetProtocol.Denied;
            nonce = r.U32();
            hasReason = false;
            reason = 0;
            if (!ok || r.Failed) return false;
            reason = r.U8();
            hasReason = !r.Failed;
            return true;
        }

        /// <summary>The server's report on itself (INFO, 18 bytes).</summary>
        public static bool TryDecodeInfo(ReadOnlySpan<byte> data, out NetworkServerInfo info) {
            var r = new PacketReader(data);
            bool ok = r.U8() == NetProtocol.Info;
            info = new NetworkServerInfo {
                Players = r.U8(),
                MaxPlayers = r.U8(),
                AwakeBodies = r.U8(),
                TickCostMicroseconds = r.U16(),
                UptimeSeconds = r.U32(),
                StatesSent = r.U16(),
                Keyframes = r.U16(),
                Mismatches = r.U16(),
                EventsHeld = r.U16(),
            };
            return ok && !r.Failed;
        }

        /// <summary>A chunk: false unless 1 &lt;= total &lt;= <see cref="NetProtocol.MaxStateChunks"/>, index &lt; total and at most <see cref="NetProtocol.StateChunkSize"/> bytes.</summary>
        public static bool TryDecodeStateChunk(ReadOnlySpan<byte> data, out StateChunk chunk) {
            var r = new PacketReader(data);
            bool ok = r.U8() == NetProtocol.State;
            byte epoch = r.U8();
            ushort total = r.U16();
            ushort index = r.U16();
            ReadOnlySpan<byte> bytes = r.Remaining;
            chunk = new StateChunk(epoch, total, index, bytes);
            return ok && !r.Failed && total > 0 && total <= NetProtocol.MaxStateChunks && index < total
                && bytes.Length <= NetProtocol.StateChunkSize;
        }

        /// <summary>
        /// An events message. Every event is checked first, so a malformed one rejects the whole
        /// message, as in Rust; the events are then walked with <see cref="EventsMessage.Events"/>.
        /// No size limit: a first tick larger than a datagram is sent whole.
        /// </summary>
        public static bool TryDecodeEvents(ReadOnlySpan<byte> data, int inputSize, out EventsMessage message) {
            var r = new PacketReader(data);
            message = default;
            bool ok = r.U8() == NetProtocol.Events;
            uint to = r.U32();
            ushort back = r.U16();
            sbyte lead = (sbyte)r.U8();
            short ackOffset = r.I16();
            int count = r.U8();
            if (!ok || r.Failed || back > to) return false;
            uint from = to - back;
            long inputAck = Math.Max(0L, (long)to + ackOffset);
            ReadOnlySpan<byte> events = r.Remaining;
            for (int i = 0; i < count; i++) {
                if (!ReadEvent(ref r, from, inputSize, out _)) return false;
            }
            message = new EventsMessage(from, to, lead, (uint)inputAck, count, events, inputSize);
            return true;
        }

        /// <summary>Reads one event: u16 ticks after <paramref name="from"/>, a code, and its body.</summary>
        internal static bool ReadEvent(ref PacketReader r, uint from, int inputSize, out NetEvent next) {
            next = default;
            uint tick = unchecked(from + r.U16());
            byte code = r.U8();
            if (r.Failed) return false;
            ReadOnlySpan<byte> payload;
            NetEventKind kind;
            byte slot;
            if (code < NetProtocol.MaxPlayers) {
                kind = NetEventKind.Input;
                slot = code;
                payload = r.Take(inputSize);
            } else if (code >= NetProtocol.EventLeave && code < NetProtocol.EventLeave + NetProtocol.MaxPlayers) {
                kind = NetEventKind.Leave;
                slot = (byte)(code - NetProtocol.EventLeave);
                payload = default;
            } else if (code >= NetProtocol.EventJoin && code < NetProtocol.EventJoin + NetProtocol.MaxPlayers) {
                kind = NetEventKind.Join;
                slot = (byte)(code - NetProtocol.EventJoin);
                payload = r.Bytes(NetProtocol.MaxProfile);
            } else if (code == NetProtocol.EventKeyframe) {
                kind = NetEventKind.Keyframe;
                slot = 0;
                payload = r.Take(r.U16());
            } else {
                return false;
            }
            if (r.Failed) return false;
            next = new NetEvent(tick, kind, slot, payload);
            return true;
        }

        // Server to client, for tests and fake servers.

        /// <summary>A CHALLENGE (tests and fake servers).</summary>
        public static int EncodeChallenge(Span<byte> buffer, uint nonce, uint token) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.Challenge);
            w.U32(nonce);
            w.U32(token);
            return w.Length;
        }

        /// <summary>A welcome with the tick rate <see cref="NetProtocol.TickHz"/>.</summary>
        public static int EncodeWelcome(Span<byte> buffer, uint nonce, byte slot) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.Welcome);
            w.U32(nonce);
            w.U8(slot);
            w.U8(NetProtocol.TickHz);
            return w.Length;
        }

        /// <summary>A DENIED with a reason (tests and fake servers).</summary>
        public static int EncodeDenied(Span<byte> buffer, uint nonce, byte reason) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.Denied);
            w.U32(nonce);
            w.U8(reason);
            return w.Length;
        }

        /// <summary>18 bytes; each field is cut to its size on the wire.</summary>
        public static int EncodeInfo(Span<byte> buffer, in NetworkServerInfo info) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.Info);
            w.U8((byte)info.Players);
            w.U8((byte)info.MaxPlayers);
            w.U8((byte)info.AwakeBodies);
            w.U16((ushort)info.TickCostMicroseconds);
            w.U32(info.UptimeSeconds);
            w.U16((ushort)info.StatesSent);
            w.U16((ushort)info.Keyframes);
            w.U16((ushort)info.Mismatches);
            w.U16((ushort)info.EventsHeld);
            return w.Length;
        }

        /// <summary>One chunk of a world state (tests and fake servers).</summary>
        public static int EncodeStateChunk(Span<byte> buffer, byte epoch, ushort total, ushort index, ReadOnlySpan<byte> data) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.State);
            w.U8(epoch);
            w.U16(total);
            w.U16(index);
            w.Raw(data);
            return w.Length;
        }

        /// <summary>
        /// Writes the events of the ticks <paramref name="from"/> to <paramref name="to"/> that fit
        /// one datagram, as Rust's <c>encode_events</c>: a tick goes whole or not at all, and the
        /// first tick always goes whatever its size (so <paramref name="buffer"/> must hold it).
        /// <paramref name="completeTo"/> is the tick the message is complete up to, its <c>To</c>.
        /// The events must be in tick order and inside the range.
        /// </summary>
        public static int EncodeEvents(Span<byte> buffer, uint from, uint to, sbyte lead, uint inputAck, ReadOnlySpan<ServerEvent> events, int inputSize, out uint completeTo) {
            var w = new PacketWriter(buffer);
            w.PadTo(NetProtocol.EventsHeader);
            buffer[0] = NetProtocol.Events;
            int count = 0;
            completeTo = to;
            int tickStartLength = w.Length, tickStartCount = 0;
            bool hasCurrent = false;
            uint current = 0;
            foreach (ServerEvent e in events) {
                if (!hasCurrent || current != e.Tick) {
                    hasCurrent = true;
                    current = e.Tick;
                    tickStartLength = w.Length;
                    tickStartCount = count;
                }
                w.U16((ushort)(e.Tick - from));
                switch (e.Kind) {
                    case NetEventKind.Input:
                        w.U8(e.Slot);
                        w.Raw(e.Payload.AsSpan(0, inputSize));
                        break;
                    case NetEventKind.Leave:
                        w.U8((byte)(NetProtocol.EventLeave + e.Slot));
                        break;
                    case NetEventKind.Join:
                        w.U8((byte)(NetProtocol.EventJoin + e.Slot));
                        w.Bytes(e.Payload, NetProtocol.MaxProfile);
                        break;
                    case NetEventKind.Keyframe:
                        w.U8(NetProtocol.EventKeyframe);
                        w.U16((ushort)e.Payload.Length);
                        w.Raw(e.Payload);
                        break;
                }
                if ((w.Length > NetProtocol.MaxDatagram || count == byte.MaxValue) && tickStartLength > NetProtocol.EventsHeader) {
                    w.Length = tickStartLength;
                    count = tickStartCount;
                    completeTo = e.Tick;
                    break;
                }
                count++;
            }
            ushort back = (ushort)Math.Min(completeTo - from, ushort.MaxValue);
            long ackOffset = Math.Clamp((long)inputAck - completeTo, short.MinValue, short.MaxValue);
            w.U32At(1, completeTo);
            w.U16At(5, back);
            buffer[7] = (byte)lead;
            w.U16At(8, (ushort)(short)ackOffset);
            buffer[10] = (byte)count;
            return w.Length;
        }
    }
}
