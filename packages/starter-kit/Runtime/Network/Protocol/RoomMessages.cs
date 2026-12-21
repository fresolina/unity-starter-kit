using System;
using static Acurati.StarterKit.NetProtocol;

namespace Acurati.StarterKit {
    /// <summary>
    /// The lobby messages of a room server, byte for byte as <c>server/net/src/protocol.rs</c>
    /// has them (PROTOCOL.md, "Lobby"): what a client asks (<c>ROOM_REQUEST</c>, 0x06) and what
    /// the server answers (0x88 to 0x8D). Decoders take the whole datagram, type byte included,
    /// and read into objects that are reused, so reading allocates nothing.
    /// </summary>
    public static class RoomMessages {

        // Requests

        /// <summary>Writes a request into <paramref name="buffer"/> and returns its length. The op is the request's own.</summary>
        public static int EncodeRequest(Span<byte> buffer, in RoomHeader header, RoomRequest request) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.RoomRequest);
            w.U32(Magic);
            w.U8(header.Version);
            w.U32(header.Nonce);
            w.U32(header.Token);
            w.U16(header.Seq);
            w.U8(request.Op);
            switch (request.Op) {
                case OpCreate:
                    w.Flag(request.Public);
                    w.U8(request.Max);
                    w.Bytes(request.Settings.Span, MaxSettings);
                    w.Bytes(request.Profile.Span, MaxProfile);
                    w.Bytes(request.Bytes.Span, MaxMemberBytes);
                    break;
                case OpJoin:
                    w.U32(request.Number);
                    w.Bytes(request.Profile.Span, MaxProfile);
                    w.Bytes(request.Bytes.Span, MaxMemberBytes);
                    break;
                case OpReady:
                    w.Flag(request.Ready);
                    break;
                case OpProfile:
                    w.Bytes(request.Profile.Span, MaxProfile);
                    break;
                case OpMemberBytes:
                    w.Bytes(request.Bytes.Span, MaxMemberBytes);
                    break;
                case OpSettings:
                    w.Flag(request.Public);
                    w.U8(request.Max);
                    w.Bytes(request.Settings.Span, MaxSettings);
                    break;
                case OpKeepalive:
                    w.U16(request.Acked);
                    break;
                case OpList:
                    w.U16(request.Page);
                    w.PadTo(ListRequestSize);
                    break;
                case OpCatalog:
                    w.PadTo(CatalogRequestSize);
                    break;
                case OpKick:
                    w.U8(request.Member);
                    break;
            }
            return w.Length;
        }

        /// <summary>Reads the header of a request, type byte included. False for anything shorter than the header, of another type or with the wrong magic.</summary>
        public static bool TryDecodeRequestHeader(ReadOnlySpan<byte> data, out RoomHeader header) {
            header = default;
            if (data.Length < NetProtocol.RoomRequestHeader) return false;
            var r = new PacketReader(data);
            if (r.U8() != NetProtocol.RoomRequest || r.U32() != Magic) return false;
            header = new RoomHeader(r.U8(), r.U32(), r.U32(), r.U16(), r.U8());
            return !r.Failed;
        }

        /// <summary>Reads an operation's body, the bytes after the header, into <paramref name="into"/>. False when it is malformed; <paramref name="into"/> is then undefined.</summary>
        public static bool TryDecodeRequest(byte op, ReadOnlySpan<byte> body, RoomRequest into) {
            var r = new PacketReader(body);
            into.Clear(op);
            switch (op) {
                case OpCreate:
                    into.Public = r.Flag();
                    into.Max = r.U8();
                    into.Settings.Set(r.Bytes(MaxSettings));
                    into.Profile.Set(r.Bytes(MaxProfile));
                    into.Bytes.Set(r.Bytes(MaxMemberBytes));
                    break;
                case OpJoin:
                    into.Number = r.U32();
                    into.Profile.Set(r.Bytes(MaxProfile));
                    into.Bytes.Set(r.Bytes(MaxMemberBytes));
                    break;
                case OpLeave:
                case OpCatalog:
                    break;
                case OpReady:
                    into.Ready = r.Flag();
                    break;
                case OpProfile:
                    into.Profile.Set(r.Bytes(MaxProfile));
                    break;
                case OpMemberBytes:
                    into.Bytes.Set(r.Bytes(MaxMemberBytes));
                    break;
                case OpSettings:
                    into.Public = r.Flag();
                    into.Max = r.U8();
                    into.Settings.Set(r.Bytes(MaxSettings));
                    break;
                case OpKeepalive:
                    into.Acked = r.U16();
                    break;
                case OpList:
                    into.Page = r.U16();
                    break;
                case OpKick:
                    into.Member = r.U8();
                    break;
                default:
                    return false;
            }
            return !r.Failed;
        }

        // Answers

        /// <summary>A room challenge: the token every request from this address must carry.</summary>
        public static int EncodeChallenge(Span<byte> buffer, uint nonce, uint token) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.RoomChallenge);
            w.U32(nonce);
            w.U32(token);
            return w.Length;
        }

        /// <param name="seq">The request refused; 0 for <see cref="DeniedVersion"/>.</param>
        /// <param name="retrySeconds">For <see cref="DeniedRateLimited"/> and <see cref="DeniedBanned"/>.</param>
        public static int EncodeDenied(Span<byte> buffer, uint nonce, ushort seq, byte reason, byte retrySeconds) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.RoomDenied);
            w.U32(nonce);
            w.U16(seq);
            w.U8(reason);
            w.U8(retrySeconds);
            return w.Length;
        }

        /// <param name="seq">The newest request handled.</param>
        public static int EncodeLeft(Span<byte> buffer, uint nonce, ushort seq) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.RoomLeft);
            w.U32(nonce);
            w.U16(seq);
            return w.Length;
        }

        /// <summary>The catalogue is cut to <see cref="MaxCatalog"/> bytes.</summary>
        public static int EncodeCatalog(Span<byte> buffer, uint nonce, ReadOnlySpan<byte> catalog) {
            if (catalog.Length > MaxCatalog) catalog = catalog.Slice(0, MaxCatalog);
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.RoomCatalog);
            w.U32(nonce);
            w.U16((ushort)catalog.Length);
            w.Raw(catalog);
            return w.Length;
        }

        /// <summary>A room as one member is told it. The countdown is sent as 16 bits; at most 16 members.</summary>
        public static int EncodeState(Span<byte> buffer, uint nonce, ushort applied, RoomView view) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.RoomState);
            w.U32(nonce);
            w.U32(view.Number);
            w.U16(view.Revision);
            w.U16(applied);
            w.U8(view.Phase);
            w.U16((ushort)view.CountdownTicks);
            w.U8(view.RaceNo);
            w.U8(view.You);
            w.U8(view.Owner);
            w.U8(view.Max);
            w.Flag(view.Public);
            w.Bytes(view.Settings.Span, MaxSettings);
            w.Bytes(view.Race.Span, MaxRaceBytes);
            w.Bytes(view.Status.Span, MaxStatus);
            int count = Math.Min(view.MemberCount, MaxPlayers);
            w.U8((byte)count);
            for (int i = 0; i < count; i++) {
                LobbyMember member = view.Members[i];
                w.U8(member.Index);
                w.U8(member.Flags);
                w.Bytes(member.Profile.Span, MaxProfile);
                w.Bytes(member.Bytes.Span, MaxMemberBytes);
            }
            return w.Length;
        }

        /// <summary>A page of the public rooms; at most <see cref="RoomsPerPage"/> of them.</summary>
        public static int EncodeList(Span<byte> buffer, uint nonce, RoomList list) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.RoomList);
            w.U32(nonce);
            w.U16(list.Page);
            w.U16(list.Total);
            int count = Math.Min(list.Count, RoomsPerPage);
            w.U8((byte)count);
            for (int i = 0; i < count; i++) {
                ListEntry entry = list.Entries[i];
                w.U32(entry.Number);
                w.U8(entry.Members);
                w.U8(entry.Max);
                w.U8(entry.Phase);
                w.Bytes(entry.Settings.Span, MaxSettings);
                w.Bytes(entry.Status.Span, MaxStatus);
                w.Bytes(entry.Listing.Span, MaxListing);
            }
            return w.Length;
        }

        /// <summary>Reads a room challenge, type byte included.</summary>
        public static bool TryDecodeChallenge(ReadOnlySpan<byte> data, out uint nonce, out uint token) {
            var r = new PacketReader(data);
            bool ok = r.U8() == NetProtocol.RoomChallenge;
            nonce = r.U32();
            token = r.U32();
            return ok && !r.Failed;
        }

        /// <summary>Reads a room denial, type byte included.</summary>
        public static bool TryDecodeDenied(ReadOnlySpan<byte> data, out uint nonce, out ushort seq, out byte reason, out byte retrySeconds) {
            var r = new PacketReader(data);
            bool ok = r.U8() == NetProtocol.RoomDenied;
            nonce = r.U32();
            seq = r.U16();
            reason = r.U8();
            retrySeconds = r.U8();
            return ok && !r.Failed;
        }

        /// <summary>Reads a room-left message, type byte included.</summary>
        public static bool TryDecodeLeft(ReadOnlySpan<byte> data, out uint nonce, out ushort seq) {
            var r = new PacketReader(data);
            bool ok = r.U8() == NetProtocol.RoomLeft;
            nonce = r.U32();
            seq = r.U16();
            return ok && !r.Failed;
        }

        /// <summary><paramref name="catalog"/> points into <paramref name="data"/>.</summary>
        public static bool TryDecodeCatalog(ReadOnlySpan<byte> data, out uint nonce, out ReadOnlySpan<byte> catalog) {
            var r = new PacketReader(data);
            bool ok = r.U8() == NetProtocol.RoomCatalog;
            nonce = r.U32();
            int length = r.U16();
            catalog = default;
            if (!ok || r.Failed || length > MaxCatalog) return false;
            catalog = r.Take(length);
            return !r.Failed;
        }

        /// <summary>Reads a room state into <paramref name="into"/>. False when it is malformed; <paramref name="into"/> is then undefined.</summary>
        public static bool TryDecodeState(ReadOnlySpan<byte> data, out uint nonce, out ushort applied, RoomView into) {
            var r = new PacketReader(data);
            bool ok = r.U8() == NetProtocol.RoomState;
            nonce = r.U32();
            into.Number = r.U32();
            into.Revision = r.U16();
            applied = r.U16();
            into.Phase = r.U8();
            into.CountdownTicks = r.U16();
            into.RaceNo = r.U8();
            into.You = r.U8();
            into.Owner = r.U8();
            into.Max = r.U8();
            into.Public = r.U8() != 0;
            into.Settings.Set(r.Bytes(MaxSettings));
            into.Race.Set(r.Bytes(MaxRaceBytes));
            into.Status.Set(r.Bytes(MaxStatus));
            int count = r.U8();
            into.ClearMembers();
            if (!ok || r.Failed || count > MaxPlayers) return false;
            for (int i = 0; i < count; i++) {
                LobbyMember member = into.AddMember();
                member.Index = r.U8();
                member.Flags = r.U8();
                member.Profile.Set(r.Bytes(MaxProfile));
                member.Bytes.Set(r.Bytes(MaxMemberBytes));
            }
            return !r.Failed;
        }

        /// <summary>Reads a page of the list into <paramref name="into"/>. False when it is malformed; <paramref name="into"/> is then undefined.</summary>
        public static bool TryDecodeList(ReadOnlySpan<byte> data, out uint nonce, RoomList into) {
            var r = new PacketReader(data);
            bool ok = r.U8() == NetProtocol.RoomList;
            nonce = r.U32();
            into.Page = r.U16();
            into.Total = r.U16();
            int count = r.U8();
            into.Clear();
            if (!ok || r.Failed || count > RoomsPerPage) return false;
            for (int i = 0; i < count; i++) {
                ListEntry entry = into.Add();
                entry.Number = r.U32();
                entry.Members = r.U8();
                entry.Max = r.U8();
                entry.Phase = r.U8();
                entry.Settings.Set(r.Bytes(MaxSettings));
                entry.Status.Set(r.Bytes(MaxStatus));
                entry.Listing.Set(r.Bytes(MaxListing));
            }
            return !r.Failed;
        }
    }

    /// <summary>The fixed start of every room request.</summary>
    public readonly struct RoomHeader {
        public readonly byte Version;
        /// <summary>The lobby session: a new one for every create and join.</summary>
        public readonly uint Nonce;
        /// <summary>What the server's challenge said, or 0 before it has said anything.</summary>
        public readonly uint Token;
        /// <summary>The request's number.</summary>
        public readonly ushort Seq;
        public readonly byte Op;

        public RoomHeader(byte version, uint nonce, uint token, ushort seq, byte op) {
            Version = version;
            Nonce = nonce;
            Token = token;
            Seq = seq;
            Op = op;
        }
    }

    /// <summary>A few bytes kept in a buffer of their own, so that reading a message allocates nothing.</summary>
    public sealed class RoomBytes {
        readonly byte[] _data;

        public RoomBytes(int capacity) => _data = new byte[capacity];

        public int Capacity => _data.Length;
        public int Length { get; private set; }
        public ReadOnlySpan<byte> Span => new(_data, 0, Length);

        /// <summary>Copies <paramref name="bytes"/> in, cut to the capacity.</summary>
        public void Set(ReadOnlySpan<byte> bytes) {
            int length = Math.Min(bytes.Length, _data.Length);
            bytes.Slice(0, length).CopyTo(_data);
            Length = length;
        }

        public void Clear() => Length = 0;

        public bool SameAs(ReadOnlySpan<byte> bytes) => Span.SequenceEqual(bytes);

        public byte[] ToArray() => Span.ToArray();
    }

    /// <summary>What a room request asks for: its op and the fields that op uses.</summary>
    public sealed class RoomRequest {
        public byte Op;
        /// <summary>Create, settings.</summary>
        public bool Public;
        /// <summary>Create, settings: the room's size, 2 to 16.</summary>
        public byte Max;
        /// <summary>Join.</summary>
        public uint Number;
        public bool Ready;
        /// <summary>Keepalive: the newest room revision received.</summary>
        public ushort Acked;
        /// <summary>List.</summary>
        public ushort Page;
        /// <summary>Kick: the member's index.</summary>
        public byte Member;
        public readonly RoomBytes Settings = new(NetProtocol.MaxSettings);
        public readonly RoomBytes Profile = new(NetProtocol.MaxProfile);
        public readonly RoomBytes Bytes = new(NetProtocol.MaxMemberBytes);

        public void Clear(byte op) {
            Op = op;
            Public = Ready = false;
            Max = Member = 0;
            Number = 0;
            Acked = Page = 0;
            Settings.Clear();
            Profile.Clear();
            Bytes.Clear();
        }

        public void CopyFrom(RoomRequest other) {
            Op = other.Op;
            Public = other.Public;
            Max = other.Max;
            Number = other.Number;
            Ready = other.Ready;
            Acked = other.Acked;
            Page = other.Page;
            Member = other.Member;
            Settings.Set(other.Settings.Span);
            Profile.Set(other.Profile.Span);
            Bytes.Set(other.Bytes.Span);
        }
    }

    /// <summary>One member of a room, as its members see it.</summary>
    public sealed class LobbyMember {
        /// <summary>Fixed while the member stays; also its slot in the room's race. Not a row number: indices can have gaps and exceed the room's size.</summary>
        public byte Index;
        /// <summary><see cref="NetProtocol.MemberReady"/>, <see cref="NetProtocol.MemberInRace"/>, <see cref="NetProtocol.MemberOwner"/>.</summary>
        public byte Flags;
        public readonly RoomBytes Profile = new(NetProtocol.MaxProfile);
        public readonly RoomBytes Bytes = new(NetProtocol.MaxMemberBytes);

        public bool Ready => (Flags & NetProtocol.MemberReady) != 0;
        public bool InRace => (Flags & NetProtocol.MemberInRace) != 0;
        public bool Owner => (Flags & NetProtocol.MemberOwner) != 0;

        public void CopyFrom(LobbyMember other) {
            Index = other.Index;
            Flags = other.Flags;
            Profile.Set(other.Profile.Span);
            Bytes.Set(other.Bytes.Span);
        }
    }

    /// <summary>
    /// A room as one of its members is told it. <see cref="LobbyClient.Room"/> is one the client
    /// reuses: it is valid until the client's next <c>Receive</c> or <c>Update</c>, members and
    /// byte fields included, so read it each frame and never keep it; copy it with
    /// <see cref="CopyFrom"/> into a view of your own to keep it.
    /// </summary>
    public sealed class RoomView {
        readonly LobbyMember[] _members = new LobbyMember[NetProtocol.MaxPlayers];

        /// <summary>Changes when a public room is made private.</summary>
        public uint Number;
        /// <summary>Changes with anything in here but the countdown's ticking.</summary>
        public ushort Revision;
        /// <summary>One of the <c>Phase</c> values of <see cref="NetProtocol"/>.</summary>
        public byte Phase;
        /// <summary>Ticks to the start, in a countdown; 0 in a countdown means waiting for the server to have room for another race.</summary>
        public uint CountdownTicks;
        /// <summary>Counts the races started in this room, wrapping.</summary>
        public byte RaceNo;
        /// <summary>The recipient's member index.</summary>
        public byte You;
        public byte Owner;
        public byte Max;
        public bool Public;
        public readonly RoomBytes Settings = new(NetProtocol.MaxSettings);
        /// <summary>What the race is, while racing.</summary>
        public readonly RoomBytes Race = new(NetProtocol.MaxRaceBytes);
        /// <summary>How it is going, while racing.</summary>
        public readonly RoomBytes Status = new(NetProtocol.MaxStatus);

        public RoomView() {
            for (int i = 0; i < _members.Length; i++) _members[i] = new LobbyMember();
        }

        public int MemberCount { get; private set; }
        /// <summary>In index order.</summary>
        public ReadOnlySpan<LobbyMember> Members => new(_members, 0, MemberCount);

        public void ClearMembers() => MemberCount = 0;

        /// <summary>The next member, to fill in; there is room for 16.</summary>
        public LobbyMember AddMember() => _members[MemberCount++];

        public void CopyFrom(RoomView other) {
            Number = other.Number;
            Revision = other.Revision;
            Phase = other.Phase;
            CountdownTicks = other.CountdownTicks;
            RaceNo = other.RaceNo;
            You = other.You;
            Owner = other.Owner;
            Max = other.Max;
            Public = other.Public;
            Settings.Set(other.Settings.Span);
            Race.Set(other.Race.Span);
            Status.Set(other.Status.Span);
            MemberCount = 0;
            foreach (LobbyMember member in other.Members) AddMember().CopyFrom(member);
        }
    }

    /// <summary>One public room in the list.</summary>
    public sealed class ListEntry {
        public uint Number;
        public byte Members;
        public byte Max;
        public byte Phase;
        public readonly RoomBytes Settings = new(NetProtocol.MaxSettings);
        public readonly RoomBytes Status = new(NetProtocol.MaxStatus);
        /// <summary>Up to the game (the owner's name, say).</summary>
        public readonly RoomBytes Listing = new(NetProtocol.MaxListing);

        public void CopyFrom(ListEntry other) {
            Number = other.Number;
            Members = other.Members;
            Max = other.Max;
            Phase = other.Phase;
            Settings.Set(other.Settings.Span);
            Status.Set(other.Status.Span);
            Listing.Set(other.Listing.Span);
        }
    }

    /// <summary>
    /// A page of the public rooms, in number order. <see cref="LobbyClient.List"/> is one the client
    /// reuses: it is valid until the client's next <c>Receive</c> or <c>Update</c>, entries
    /// included, so never keep it; copy it with <see cref="CopyFrom"/> into a list of your own to
    /// keep it.
    /// </summary>
    public sealed class RoomList {
        readonly ListEntry[] _entries = new ListEntry[NetProtocol.RoomsPerPage];

        public ushort Page;
        /// <summary>Public rooms in all, on every page.</summary>
        public ushort Total;

        public RoomList() {
            for (int i = 0; i < _entries.Length; i++) _entries[i] = new ListEntry();
        }

        public int Count { get; private set; }
        public ReadOnlySpan<ListEntry> Entries => new(_entries, 0, Count);

        public void Clear() => Count = 0;

        /// <summary>The next entry, to fill in; there is room for a page.</summary>
        public ListEntry Add() => _entries[Count++];

        public void CopyFrom(RoomList other) {
            Page = other.Page;
            Total = other.Total;
            Count = 0;
            foreach (ListEntry entry in other.Entries) Add().CopyFrom(entry);
        }
    }
}
