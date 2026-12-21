using System;

namespace Acurati.StarterKit {
    /// <summary>What a server says of itself to anyone who asks (PROTOCOL.md, "Discovery"). Points into the datagram it was read from.</summary>
    public readonly ref struct Announcement {
        /// <summary>The query's nonce.</summary>
        public readonly uint Nonce;
        /// <summary>The server's protocol version: a client of another one cannot join.</summary>
        public readonly byte Version;
        /// <summary>Random per server process: one server heard at two addresses has one id.</summary>
        public readonly uint Id;
        /// <summary>Players on a one-world server; members in all rooms on a room server.</summary>
        public readonly byte Players;
        /// <summary>Player slots on a one-world server; rooms in use on a room server.</summary>
        public readonly byte MaxPlayers;
        /// <summary>Up to the game (a map's name); at most <see cref="NetProtocol.MaxDescription"/> bytes.</summary>
        public readonly ReadOnlySpan<byte> Description;

        public Announcement(uint nonce, byte version, uint id, byte players, byte maxPlayers, ReadOnlySpan<byte> description) {
            Nonce = nonce;
            Version = version;
            Id = id;
            Players = players;
            MaxPlayers = maxPlayers;
            Description = description;
        }
    }

    /// <summary>The discovery messages: <c>QUERY</c> (0x05) and <c>SERVER</c> (0x87).</summary>
    public static class DiscoveryMessages {
        /// <summary>A query, padded to <see cref="NetProtocol.QuerySize"/> bytes. May be broadcast.</summary>
        public static int EncodeQuery(Span<byte> buffer, uint nonce) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.Query);
            w.U32(NetProtocol.Magic);
            w.U32(nonce);
            w.PadTo(NetProtocol.QuerySize);
            return w.Length;
        }

        /// <summary>A server's answer (for tests and fake servers): the description is cut to <see cref="NetProtocol.MaxDescription"/>.</summary>
        public static int EncodeAnnouncement(Span<byte> buffer, uint nonce, byte version, uint id, byte players, byte maxPlayers, ReadOnlySpan<byte> description) {
            var w = new PacketWriter(buffer);
            w.U8(NetProtocol.Server);
            w.U32(nonce);
            w.U8(version);
            w.U32(id);
            w.U8(players);
            w.U8(maxPlayers);
            w.Bytes(description, NetProtocol.MaxDescription);
            return w.Length;
        }

        /// <summary>Reads an answer to a query, type byte included; false for anything else.</summary>
        public static bool TryDecodeAnnouncement(ReadOnlySpan<byte> data, out Announcement server) {
            var r = new PacketReader(data);
            bool ok = r.U8() == NetProtocol.Server;
            uint nonce = r.U32();
            byte version = r.U8();
            uint id = r.U32();
            byte players = r.U8();
            byte max = r.U8();
            ReadOnlySpan<byte> description = r.Bytes(NetProtocol.MaxDescription);
            server = new Announcement(nonce, version, id, players, max, description);
            return ok && !r.Failed;
        }

        /// <summary>Reads a query (for tests and fake servers); false for anything else, or one under <see cref="NetProtocol.QuerySize"/> bytes, which a server does not answer.</summary>
        public static bool TryDecodeQuery(ReadOnlySpan<byte> data, out uint nonce) {
            var r = new PacketReader(data);
            bool ok = r.U8() == NetProtocol.Query && r.U32() == NetProtocol.Magic;
            nonce = r.U32();
            return ok && !r.Failed && data.Length >= NetProtocol.QuerySize;
        }
    }
}
