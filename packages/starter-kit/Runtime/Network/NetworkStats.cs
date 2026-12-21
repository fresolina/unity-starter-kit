namespace Acurati.StarterKit {
    /// <summary>Where a <see cref="RaceClient"/> is with its server. The numbers are <c>ClientState</c>'s in <c>client.rs</c>.</summary>
    public enum NetworkState {
        Idle = 0,
        Connecting = 1,
        Connected = 2,
        /// <summary>The server stopped answering, could not be reached, or we left.</summary>
        Disconnected = 3,
        ServerFull = 4,
        /// <summary>The server runs another version of the protocol or the simulation.</summary>
        VersionMismatch = 5,
        /// <summary>The server only admits players it expects (a room's race), and this is not one of them.</summary>
        NotInvited = 6,
    }

    /// <summary>Counters of a <see cref="RaceClient"/>, for debug displays.</summary>
    public struct NetworkStats {
        /// <summary>The tick of the world that is drawn: the prediction, a little ahead of the server.</summary>
        public uint Tick;
        /// <summary>How far the server's account of events has been followed.</summary>
        public uint ConfirmedTick;
        /// <summary>Event packets received.</summary>
        public uint Packets;
        /// <summary>
        /// Whole worlds received from the server: the state this client joined with, which makes
        /// it 1. More means the server replaced this client's world because it had gone wrong, or
        /// sent everyone a keyframe. Other players joining do not count: they cost this client one
        /// small event.
        /// </summary>
        public uint Snapshots;
        /// <summary>Times the prediction turned out wrong and was rebuilt from the server's account.</summary>
        public uint Corrections;
        /// <summary>Ticks simulated again by those rebuilds.</summary>
        public uint ReplayedTicks;
        /// <summary>How many ticks early the server last heard from us.</summary>
        public int Lead;
        /// <summary>Round trip estimate in milliseconds, from how far ahead of the confirmed world the prediction runs.</summary>
        public float RoundTripMs;
        /// <summary>How fast the client's clock is run to keep <see cref="Lead"/> on target; 1 is real time.</summary>
        public float TimeScale;
        /// <summary>Bodies the simulation has awake in the world that is drawn.</summary>
        public uint AwakeBodies;
        /// <summary>Player slots in use.</summary>
        public uint Players;
        /// <summary>Input changes the server has not confirmed receiving yet.</summary>
        public uint PendingInputs;
        /// <summary>Chunks received of a world state on its way, and chunks in all; both 0 when none is.</summary>
        public uint LoadingHave;
        public uint LoadingTotal;
        /// <summary>
        /// Microseconds to step the server's world (the confirmed one) by one tick, averaged; 0
        /// when the client has no <see cref="RaceClient.Clock"/>.
        /// </summary>
        public float ConfirmedStepMicroseconds;
        /// <summary>Microseconds to step the predicted world by one tick, averaged; includes its hash.</summary>
        public float PredictedStepMicroseconds;
        /// <summary>Ticks the latest rebuild of the prediction replayed.</summary>
        public uint LastReplayTicks;
        /// <summary>Microseconds that rebuild took, copying the confirmed world included.</summary>
        public float LastReplayMicroseconds;
        /// <summary>The slowest rebuild since connecting.</summary>
        public float WorstReplayMicroseconds;
    }

    /// <summary>
    /// The server's report on itself (the <c>INFO</c> message), sent once a second while
    /// <see cref="RaceClient.WantsServerInfo"/> is on. For display only.
    /// </summary>
    public struct NetworkServerInfo {
        public uint Players;
        public uint MaxPlayers;
        /// <summary>Bodies the server's simulation has awake.</summary>
        public uint AwakeBodies;
        /// <summary>Microseconds one tick takes on the server; 0 if it does not measure.</summary>
        public uint TickCostMicroseconds;
        /// <summary>Seconds the server has spent with at least one player connected.</summary>
        public uint UptimeSeconds;
        /// <summary>Complete world states sent to single clients: one per join, plus any repairs.</summary>
        public uint StatesSent;
        /// <summary>Snapshots the server forced on everyone at once.</summary>
        public uint Keyframes;
        /// <summary>Times a client's world was found to differ from the server's.</summary>
        public uint Mismatches;
        /// <summary>Events the server is holding until every client has confirmed them.</summary>
        public uint EventsHeld;
    }

    /// <summary>Payload bytes and datagrams through a <see cref="NetworkLink"/>, without IP, UDP or QUIC headers.</summary>
    public struct NetworkTraffic {
        public long BytesIn, BytesOut, PacketsIn, PacketsOut;

        /// <summary>Counts one datagram received.</summary>
        public void CountIn(int length) {
            BytesIn += length;
            PacketsIn++;
        }

        /// <summary>Counts one datagram sent.</summary>
        public void CountOut(int length) {
            BytesOut += length;
            PacketsOut++;
        }
    }
}
