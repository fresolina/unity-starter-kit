using System;
using System.Runtime.InteropServices;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// The demo's library, <c>lsk_plugin</c> (<c>server/plugin</c>): its world for <see cref="RaceClient"/>, and the way to what the demo draws of
    /// it (<see cref="LskDemo"/>). A DLL beside this file on desktop, linked into the player on WebGL. A game of its own has a class like
    /// this one, and declares no more of its library than these two functions. Only a project with the scripting define
    /// <c>STARTERKIT_DEMO_WORLD</c>, as the kit's demo has, gets this library into its builds.
    /// </summary>
    public static class LskWorldApi {
        const string Library = "lsk_plugin";

        [NoAutoStaticsCleanup] // Says only where the library's functions are.
        static NativeWorldApi s_instance;

        /// <summary>The demo's world. Its game data is empty: the arena is compiled in.</summary>
        public static NativeWorldApi Instance => NativeWorldApi.Latest(ref s_instance, Library, WorldFunctions());

#if UNITY_EDITOR_WIN
        static IntPtr WorldFunctions() => Call("lsk_world_functions");
        internal static IntPtr DemoFunctions() => Call("lsk_functions");

        static unsafe IntPtr Call(string function) => ((delegate* unmanaged[Cdecl]<IntPtr>)EditorLibrary.Find(Library, function))();
#elif !STARTERKIT_DEMO_WORLD
        static IntPtr WorldFunctions() => throw new DllNotFoundException("The kit's demo world is only in builds with the scripting define STARTERKIT_DEMO_WORLD.");
        internal static IntPtr DemoFunctions() => WorldFunctions();
#elif UNITY_WEBGL
        [DllImport("__Internal", EntryPoint = "lsk_world_functions")] static extern IntPtr WorldFunctions();
        [DllImport("__Internal", EntryPoint = "lsk_functions")] internal static extern IntPtr DemoFunctions();
#else
        [DllImport(Library, EntryPoint = "lsk_world_functions")] static extern IntPtr WorldFunctions();
        [DllImport(Library, EntryPoint = "lsk_functions")] internal static extern IntPtr DemoFunctions();
#endif
    }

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
    /// One body of the demo's world, in Unity world space. The layout matches <c>LskBody</c> in
    /// the Rust plugin.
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

    /// <summary>The demo's own read-outs of <c>lsk_plugin</c>, besides the world interface. A mistake in one is a <see cref="NativeWorldException"/>.</summary>
    public static unsafe class LskDemo {
        /// <summary>What the library must say its version is for this C# code.</summary>
        public const uint AbiVersion = 7;

        /// <summary>What <c>lsk_functions</c> points at. The layout matches <c>DemoFunctions</c> in Rust.</summary>
        [StructLayout(LayoutKind.Sequential)]
        struct Functions {
#pragma warning disable 0649 // Only the library writes them.
            public uint Version;
            public delegate* unmanaged[Cdecl]<IntPtr, NetworkBody*, uint, uint> ReadBodies;
            public delegate* unmanaged[Cdecl]<uint> StaticCount;
            public delegate* unmanaged[Cdecl]<NetworkBody*, uint, uint> ReadStatics;
            public delegate* unmanaged[Cdecl]<uint, uint> DeterminismCheck;
#pragma warning restore 0649
        }

        static Functions* Library => (Functions*)LskWorldApi.DemoFunctions();

        /// <summary>The plugin's version of its own functions (not the world interface's).</summary>
        public static uint LibraryAbi() => Library->Version;

        /// <summary>
        /// Every body of a world (the player slots first, then the props): shape, size and flags,
        /// and the pose of the world's current tick. Returns how many were written; 0 for a null
        /// world.
        /// </summary>
        public static int ReadBodies(IntPtr world, Span<NetworkBody> bodies) {
            fixed (NetworkBody* to = bodies) return (int)Checked(Library->ReadBodies(world, to, (uint)bodies.Length));
        }

        /// <summary>The pieces the arena is built from. The same on every peer.</summary>
        public static NetworkBody[] ReadArena() {
            var pieces = new NetworkBody[Checked(Library->StaticCount())];
            fixed (NetworkBody* to = pieces) Checked(Library->ReadStatics(to, (uint)pieces.Length));
            return pieces;
        }

        /// <summary>The scripted determinism check: <c>lsk-server --selftest &lt;ticks&gt;</c> prints the same number when both compute the same physics.</summary>
        public static uint DeterminismCheck(uint ticks) => Checked(Library->DeterminismCheck(ticks));

        static uint Checked(uint result) {
            LskWorldApi.Instance.ThrowIfFailed();
            return result;
        }
    }

    /// <summary>The demo world's input: three bytes, as <c>world::Input</c> encodes it.</summary>
    public static class DemoInput {
        public const int Size = 3;
        /// <summary>Button bit: jump.</summary>
        public const uint Jump = 1;

        /// <summary>
        /// <paramref name="move"/> is the wish direction on the ground in Unity world space (x, z),
        /// each -1 to 1; z is flipped into the simulation's space. Rounded half away from zero, as
        /// Rust's <c>round</c>.
        /// </summary>
        public static void Encode(Vector2 move, uint buttons, Span<byte> into) {
            into[0] = (byte)Quantise(move.x);
            into[1] = (byte)Quantise(-move.y);
            into[2] = (byte)buttons;
        }

        static sbyte Quantise(float value) {
            if (float.IsNaN(value)) return 0;
            float scaled = (float)(Math.Clamp(value, -1f, 1f) * 127f);
            return (sbyte)Math.Round(scaled, MidpointRounding.AwayFromZero);
        }
    }
}
