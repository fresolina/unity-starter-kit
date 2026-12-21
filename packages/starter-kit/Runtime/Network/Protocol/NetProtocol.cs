namespace Acurati.StarterKit {
    /// <summary>
    /// The constants of the kit's network protocol, each with the name the Rust code gives it
    /// (<c>server/net/src</c>). The normative description of every message, rule and timing is
    /// <c>server/PROTOCOL.md</c>; the golden vectors in <c>Tests/Editor/ProtocolVectors.txt</c>,
    /// written by the Rust encoders, hold this code to the server's bytes.
    /// </summary>
    public static class NetProtocol {
        /// <summary><c>MAGIC</c>: "LSK1" as a little-endian u32.</summary>
        public const uint Magic = 0x314B534C;
        /// <summary><c>VERSION</c>: bumped on any change to any message.</summary>
        public const byte Version = 7;
        /// <summary><c>TICK_HZ</c>: simulation steps per second.</summary>
        public const int TickHz = 60;
        /// <summary><c>TICK_DT</c>: seconds per step, the same <c>float</c> as Rust's <c>1.0 / 60 as f32</c>.</summary>
        public const float TickDt = 1f / 60f;
        /// <summary><c>REPORT_INTERVAL</c>: the server sends news at most every this many ticks.</summary>
        public const int ReportInterval = 3;
        /// <summary><c>MAX_PLAYERS</c>: player slots; the player in slot s is body s.</summary>
        public const int MaxPlayers = 16;
        /// <summary><c>MAX_DATAGRAM</c>: the largest datagram either end sends, with one exception (an oversized first tick of events).</summary>
        public const int MaxDatagram = 1100;
        /// <summary>The largest UDP payload: what a desktop client must be able to receive.</summary>
        public const int MaxUdpDatagram = 65507;
        /// <summary><c>MAX_PROFILE</c>: most bytes of a player's profile.</summary>
        public const int MaxProfile = 48;
        /// <summary><c>QUERY_SIZE</c>: a query is padded to this, and a shorter one is not answered.</summary>
        public const int QuerySize = 64;
        /// <summary><c>MAX_DESCRIPTION</c>: most bytes of a server's description.</summary>
        public const int MaxDescription = QuerySize - 13;
        /// <summary><c>MAX_INPUT_CHANGES</c>: most input changes in one update; the newest are kept.</summary>
        public const int MaxInputChanges = 32;
        /// <summary><c>MAX_INPUT_SIZE</c>: most bytes of one input (the largest update must fit a datagram).</summary>
        public const int MaxInputSize = 31;
        /// <summary><c>NO_WORLD</c>: an update's ack while the client has no world.</summary>
        public const uint NoWorld = 0xFFFFFFFF;
        /// <summary><c>LEAD_UNKNOWN</c>: an events message's lead before the server has heard the client's clock.</summary>
        public const sbyte LeadUnknown = -128;
        /// <summary><c>HASH_INTERVAL</c>: worlds are hashed and compared at every multiple of this tick.</summary>
        public const int HashInterval = 60;
        /// <summary><c>STATE_CHUNK_SIZE</c>: bytes of a world state per chunk.</summary>
        public const int StateChunkSize = 1000;
        /// <summary><c>MAX_STATE_CHUNKS</c>: more chunks than this is not a state.</summary>
        public const int MaxStateChunks = 4096;
        /// <summary><c>EVENTS_HEADER</c>: bytes of an events message before its first event.</summary>
        public const int EventsHeader = 11;

        // Message types, client to server.
        public const byte Hello = 0x01;
        public const byte Connect = 0x02;
        public const byte Update = 0x03;
        public const byte Disconnect = 0x04;
        public const byte Query = 0x05;
        public const byte RoomRequest = 0x06;

        // Message types, server to client.
        public const byte Challenge = 0x81;
        public const byte Welcome = 0x82;
        public const byte Events = 0x83;
        public const byte Denied = 0x84;
        public const byte State = 0x85;
        public const byte Info = 0x86;
        public const byte Server = 0x87;
        public const byte RoomChallenge = 0x88;
        public const byte RoomState = 0x89;
        public const byte RoomDenied = 0x8A;
        public const byte RoomList = 0x8B;
        public const byte RoomCatalog = 0x8C;
        public const byte RoomLeft = 0x8D;

        // Reasons of a race denial.
        public const byte DeniedVersion = 1;
        public const byte DeniedFull = 2;
        public const byte DeniedNotInvited = 3;

        // Update flags.
        public const byte UpdateHasHash = 1;
        public const byte UpdateWantsState = 2;
        public const byte UpdateLoading = 4;
        public const byte UpdateWantsInfo = 8;

        // Event codes.
        public const byte EventLeave = 0x10;
        public const byte EventJoin = 0x20;
        public const byte EventKeyframe = 0xFF;

        // Rooms.
        /// <summary><c>MAX_SETTINGS</c>: a room's settings, opaque to the netcode.</summary>
        public const int MaxSettings = 16;
        /// <summary><c>MAX_MEMBER_BYTES</c>: what a member carries besides its profile (a vote).</summary>
        public const int MaxMemberBytes = 12;
        /// <summary><c>MAX_RACE_BYTES</c>: what a room's race is (which map).</summary>
        public const int MaxRaceBytes = 8;
        /// <summary><c>MAX_STATUS</c>: a race's status (a lap count).</summary>
        public const int MaxStatus = 8;
        /// <summary><c>MAX_LISTING</c>: one line of the public list (an owner's name).</summary>
        public const int MaxListing = 32;
        public const int RoomsPerPage = 15;
        /// <summary><c>MAX_CATALOG</c>: the game's server-wide catalogue (the maps it has).</summary>
        public const int MaxCatalog = 1024;
        /// <summary>Room numbers have six digits and never a leading zero.</summary>
        public const uint RoomFirst = 100_000;
        public const uint RoomLast = 999_999;
        /// <summary><c>ROOM_REQUEST_HEADER</c>: bytes of every room request before its operation's body.</summary>
        public const int RoomRequestHeader = 17;
        public const int RoomStateMax = 57 + MaxPlayers * 64;
        public const int RoomListMax = 10 + RoomsPerPage * 66;
        public const int RoomCatalogMax = 7 + MaxCatalog;
        /// <summary>A list request is padded to the largest answer, so the answer is never larger.</summary>
        public const int ListRequestSize = RoomListMax;
        /// <summary>A catalogue request likewise.</summary>
        public const int CatalogRequestSize = RoomCatalogMax;

        public const byte OpCreate = 1;
        public const byte OpJoin = 2;
        public const byte OpLeave = 3;
        public const byte OpReady = 4;
        public const byte OpProfile = 5;
        public const byte OpMemberBytes = 6;
        public const byte OpSettings = 7;
        public const byte OpKeepalive = 8;
        public const byte OpList = 9;
        public const byte OpCatalog = 10;
        public const byte OpKick = 11;

        // Reasons of a room denial.
        public const byte RoomNoRoom = 1;
        public const byte RoomFull = 2;
        /// <summary>Too many wrong numbers or new rooms from this address: the retry seconds say for how long.</summary>
        public const byte RoomRateLimited = 3;
        /// <summary>Malformed, refused by the game, or not possible in the room's phase.</summary>
        public const byte RoomBadRequest = 4;
        /// <summary>Too many rooms or sessions, on the server or from this address.</summary>
        public const byte RoomServerFull = 5;
        public const byte RoomNotOwner = 6;
        /// <summary>The server speaks another protocol version. Frozen across all versions.</summary>
        public const byte RoomVersion = 7;
        /// <summary>Kicked from that room recently: the retry seconds say for how long.</summary>
        public const byte RoomBanned = 8;

        public const byte PhaseLobby = 0;
        public const byte PhaseCountdown = 1;
        public const byte PhaseRacing = 2;

        public const byte MemberReady = 1;
        public const byte MemberInRace = 2;
        public const byte MemberOwner = 4;

        /// <summary>A race message from the server (0x81 to 0x86): the race client's.</summary>
        public static bool IsRaceMessage(byte type) => type >= Challenge && type <= Info;

        /// <summary>A lobby message from the server (0x88 to 0x8D): the lobby client's.</summary>
        public static bool IsLobbyMessage(byte type) => type >= RoomChallenge && type <= RoomLeft;

        /// <summary>Room requests that are numbered, handled once, and answered with their number.</summary>
        public static bool IsSequencedOp(byte op) => op is >= OpCreate and <= OpSettings or OpKick;
    }
}
