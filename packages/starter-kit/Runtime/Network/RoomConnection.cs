using System;

namespace Acurati.StarterKit {
    /// <summary>
    /// A room server's lobby and its races on one transport: a <see cref="LobbyClient"/>, and a
    /// <see cref="RaceClient"/> made whenever the room says this member races (PROTOCOL.md, "One
    /// socket for lobby and race"). A game drives the lobby through <see cref="Lobby"/> and reads
    /// <see cref="Race"/> each frame; the handoff between them is here.
    /// <para>
    /// The handoff: whenever the room is <see cref="NetProtocol.PhaseRacing"/> and this member is
    /// in the race, and there is no race client or the one there is was made for another
    /// <see cref="RoomView.RaceNo"/>, the old one is ended and a new one connects (a fresh nonce,
    /// the room's profile in the world). Room states are newest-revision only, so a client may
    /// never see the lobby between two races: a new race number alone means a new race. The race
    /// client is ended when the membership ends, the room leaves its race, or this member is no
    /// longer in it. One that is turned away or drops while the room still races stays (the game
    /// shows it) until the room moves on; <see cref="RejoinRace"/> tries again on demand.
    /// </para>
    /// </summary>
    public sealed class RoomConnection : IDisposable {
        /// <summary>A farewell is sent this many times: nothing waits for an answer to it, and one may be lost.</summary>
        public const int FarewellCopies = 3;

        /// <summary>
        /// The game data of the race's world for this room state (from its race bytes), or null when
        /// this client cannot race it (it then waits in the lobby). <paramref name="room"/> is the
        /// lobby's reused <see cref="LobbyClient.Room"/>: read it during the call and never keep it
        /// (copy it with <see cref="RoomView.CopyFrom"/>).
        /// </summary>
        public delegate byte[] RaceDataProvider(RoomView room);

        readonly INativeWorldApi _api;
        readonly RaceDataProvider _raceData;
        readonly byte[] _farewell = new byte[NetProtocol.MaxDatagram];
        ulong _rng;
        // race_no is a wrapping byte, so "no race yet" is -1, not a race number.
        int _raceNo = -1;
        int _declinedRaceNo = -1;
        bool _disposed;

        /// <param name="transport">The socket to the room server; disposed with this connection.</param>
        /// <param name="api">The game's world, which every race runs.</param>
        /// <param name="raceData">The game data of each race's world.</param>
        /// <param name="seed">Random: makes the lobby's nonces and the races'.</param>
        public RoomConnection(INetworkTransport transport, INativeWorldApi api, RaceDataProvider raceData, ulong seed) {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            _raceData = raceData ?? throw new ArgumentNullException(nameof(raceData));
            Link = new NetworkLink(transport);
            Lobby = new LobbyClient(seed);
            Link.Lobby = Lobby;
            _rng = (seed ^ 0xD1B5_4A32_D192_ED03UL) | 1;
        }

        /// <summary>The one socket, lobby and race together: its traffic is what a debug view shows.</summary>
        public NetworkLink Link { get; }
        /// <summary>The lobby: make, find and join rooms, Ready, the room as it is.</summary>
        public LobbyClient Lobby { get; }
        /// <summary>The race this member is in; null outside one. Read it each frame, never keep it.</summary>
        public RaceClient Race { get; private set; }
        /// <summary>What everybody is told of this player (a name, a car): give it to <see cref="LobbyClient.Create"/> or <see cref="LobbyClient.Join"/>; also sent in the race's handshake (the server takes the room's).</summary>
        public byte[] Profile { get; set; } = Array.Empty<byte>();

        /// <summary>A race client was made and has started connecting; before its first update.</summary>
        public event Action<RaceClient> RaceStarted;
        /// <summary>A race client is ending: the last moment its worlds are valid.</summary>
        public event Action<RaceClient> RaceEnded;

        /// <summary>Connects the current race client again, with a new nonce: after it was turned away or dropped while the room still races.</summary>
        public void RejoinRace() => Race?.Connect(NextNonce());

        /// <summary>Receives, runs the lobby, hands off to or from a race, runs the race, and sends: once per frame, with unscaled time.</summary>
        public void Update(float deltaTime) {
            if (_disposed) return;
            Link.Receive();
            Lobby.Update(deltaTime);
            Handoff();
            Race?.Update(deltaTime);
            Link.Flush();
        }

        /// <summary>The rule of <c>server/net/tests/rooms.rs</c>: a race client for this room's race, and only while there is one.</summary>
        void Handoff() {
            RoomView room = Lobby.State == LobbyState.InRoom ? Lobby.Room : null;
            bool racing = room != null && room.Phase == NetProtocol.PhaseRacing && InRace(room);
            if (!racing) {
                if (Race != null) EndRace();
                _declinedRaceNo = -1;
                return;
            }
            if (Race != null && room.RaceNo == _raceNo) return;
            if (Race == null && room.RaceNo == _declinedRaceNo) return;
            if (Race != null) EndRace();
            byte[] data = _raceData(room);
            if (data == null) {
                // This client cannot race it: wait in the lobby, and do not ask again for this race.
                _declinedRaceNo = room.RaceNo;
                return;
            }
            RaceClient race;
            try {
                race = new RaceClient(_api, data);
            } catch (Exception e) when (e is NativeWorldException or ArgumentException) {
                // The library stopped at a mistake while it made this race's world, or refused the data: as good as no data.
                UnityEngine.Debug.LogException(e);
                _declinedRaceNo = room.RaceNo;
                return;
            }
            race.SetProfile(Profile);
            race.Connect(NextNonce());
            Race = race;
            Link.Race = race;
            _raceNo = room.RaceNo;
            _declinedRaceNo = -1;
            RaceStarted?.Invoke(race);
        }

        static bool InRace(RoomView room) {
            foreach (LobbyMember member in room.Members) {
                if (member.Index == room.You) return member.InRace;
            }
            return false;
        }

        /// <summary>Says goodbye to the race's server (matched by nonce, so it cannot end a newer session), and lets the race client go.</summary>
        void EndRace() {
            RaceClient race = Race;
            race.Disconnect();
            Link.Flush();
            RaceEnded?.Invoke(race);
            Link.Race = null;
            Race = null;
            race.Dispose();
        }

        uint NextNonce() {
            while (true) {
                _rng ^= _rng << 13;
                _rng ^= _rng >> 7;
                _rng ^= _rng << 17;
                uint nonce = (uint)(_rng >> 32);
                if (nonce != 0) return nonce;
            }
        }

        /// <summary>Leaves the room at once (the farewell, <see cref="FarewellCopies"/> times), leaves the race, and closes the transport.</summary>
        public void Dispose() {
            if (_disposed) return;
            _disposed = true;
            int length = Lobby.Farewell(_farewell);
            for (int i = 0; i < FarewellCopies && length > 0; i++) Link.Send(_farewell.AsSpan(0, length));
            if (Race != null) EndRace();
            Link.Flush();
            Link.Dispose();
        }
    }
}
