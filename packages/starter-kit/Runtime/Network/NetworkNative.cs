using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>Collider shape of a <see cref="NetworkBody"/>.</summary>
    public enum NetworkShape : uint {
        /// <summary><see cref="NetworkBody.Dimensions"/> are half extents.</summary>
        Box = 0,
        /// <summary><see cref="NetworkBody.Dimensions"/>.x is the radius.</summary>
        Sphere = 1,
        /// <summary>Upright: x is the radius, y half the height of the cylinder part.</summary>
        Capsule = 2,
    }

    [Flags]
    public enum NetworkBodyFlags : uint {
        None = 0,
        /// <summary>In the world. A player slot nobody uses is not.</summary>
        Active = 1,
        /// <summary>At rest; the simulation skips it until something touches it.</summary>
        Sleeping = 2,
        Player = 4,
        /// <summary>The player this client controls.</summary>
        Local = 8,
        /// <summary>Part of the arena; never moves.</summary>
        Static = 16,
    }

    /// <summary>
    /// One simulated body as the native library reports it, in Unity world space. The layout
    /// matches <c>LskBody</c> in the Rust plugin.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NetworkBody {
        public uint Id;
        public NetworkShape Shape;
        public NetworkBodyFlags Flags;
        public Vector3 Dimensions;
        public Vector3 Position;
        public Quaternion Rotation;

        public readonly bool Has(NetworkBodyFlags flag) => (Flags & flag) != 0;
    }

    /// <summary>Counters from the client's netcode. The layout matches <c>LskStats</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NetworkStats {
        /// <summary>The tick of the world that is drawn: the prediction, a little ahead of the server.</summary>
        public uint Tick;
        /// <summary>How far the server's account of events has been followed.</summary>
        public uint ConfirmedTick;
        /// <summary>Event packets received.</summary>
        public uint Packets;
        /// <summary>
        /// Whole worlds received from the server: the state this client joined with, which makes
        /// it 1. More means the server replaced this client's world because it had gone wrong.
        /// Other players joining do not count: they cost this client one small event.
        /// </summary>
        public uint Snapshots;
        /// <summary>Times the prediction turned out wrong and was rebuilt from the server's account.</summary>
        public uint Corrections;
        /// <summary>Ticks simulated again by those rebuilds.</summary>
        public uint ReplayedTicks;
        /// <summary>How many ticks early the server last heard from us.</summary>
        public int Lead;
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
        /// Microseconds to step the server's world (the confirmed one) by one tick, averaged. The
        /// timings in this struct are 0 where the platform gives the plugin no clock (WebGL).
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
    /// The server's report on itself, sent once a second while <see cref="NetworkClient.DebugInfo"/>
    /// is on. For display only. The layout matches <c>LskServerInfo</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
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

    /// <summary>
    /// The Rust plugin (<c>server/plugin</c>): the same simulation and protocol code the server
    /// runs. A DLL next to this file on desktop; linked into the player on WebGL.
    /// </summary>
    static class NetworkNative {
#if UNITY_WEBGL && !UNITY_EDITOR
        const string Library = "__Internal";
#else
        const string Library = "lsk_plugin";
#endif

        /// <summary>What <see cref="lsk_abi_version"/> must return for this C# code.</summary>
        public const uint AbiVersion = 5;

        [DllImport(Library)] public static extern uint lsk_abi_version();
        [DllImport(Library)] public static extern uint lsk_tick_rate();
        [DllImport(Library)] public static extern uint lsk_max_datagram();
        [DllImport(Library)] public static extern uint lsk_determinism_check(uint ticks);

        [DllImport(Library)] public static extern IntPtr lsk_client_new();
        [DllImport(Library)] public static extern void lsk_client_free(IntPtr client);
        [DllImport(Library)] public static extern void lsk_client_connect(IntPtr client, uint nonce);
        [DllImport(Library)] public static extern void lsk_client_disconnect(IntPtr client);
        [DllImport(Library)] public static extern uint lsk_client_state(IntPtr client);
        [DllImport(Library)] public static extern uint lsk_client_slot(IntPtr client);
        [DllImport(Library)] public static extern void lsk_client_set_input(IntPtr client, float moveX, float moveZ, uint buttons);
        [DllImport(Library)] public static extern uint lsk_client_update(IntPtr client, float deltaTime);
        [DllImport(Library)] public static extern void lsk_client_receive(IntPtr client, byte[] data, uint length);
        [DllImport(Library)] public static extern uint lsk_client_poll_send(IntPtr client, byte[] buffer, uint capacity);
        [DllImport(Library)] public static extern void lsk_client_stats(IntPtr client, out NetworkStats stats);
        [DllImport(Library)] public static extern void lsk_client_set_debug(IntPtr client, uint debug);
        [DllImport(Library)] public static extern uint lsk_client_server_info(IntPtr client, out NetworkServerInfo info);

        [DllImport(Library)] public static extern uint lsk_body_count();
        [DllImport(Library)] public static extern uint lsk_client_read_bodies(IntPtr client, [Out] NetworkBody[] bodies, uint capacity);
        [DllImport(Library)] public static extern uint lsk_static_count();
        [DllImport(Library)] public static extern uint lsk_read_statics([Out] NetworkBody[] bodies, uint capacity);
    }
}
