using System;
using System.Runtime.InteropServices;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// The demo's world (the arena of <c>server/plugin</c>, library <c>lsk_plugin</c>) behind
    /// <see cref="INativeWorldApi"/>: a DLL next to this file on desktop, linked into the player on
    /// WebGL. Its game data is empty: the arena is compiled in.
    /// </summary>
    public sealed class LskWorldApi : INativeWorldApi {
#if UNITY_WEBGL && !UNITY_EDITOR
        const string Library = "__Internal";
#else
        const string Library = "lsk_plugin";
#endif

        /// <summary>The one instance; the class holds no state.</summary>
        [NoAutoStaticsCleanup] // Stateless, so nothing to reset between play sessions.
        public static readonly LskWorldApi Instance = new();

        LskWorldApi() { }

        public uint Abi() => lsk_world_abi();
        public IntPtr Create(ReadOnlySpan<byte> gameData) => lsk_world_new(ref MemoryMarshal.GetReference(gameData), (uint)gameData.Length);
        public void Free(IntPtr world) => lsk_world_free(world);
        public void Info(IntPtr world, out NativeWorldInfo info) {
            info = default;
            lsk_world_info(world, ref info);
        }
        public IntPtr Clone(IntPtr source) => lsk_world_clone(source);
        public void Copy(IntPtr destination, IntPtr source) => lsk_world_copy(destination, source);
        public bool Load(IntPtr destination, IntPtr basis, ReadOnlySpan<byte> state) =>
            lsk_world_load(destination, basis, ref MemoryMarshal.GetReference(state), (uint)state.Length) != 0;
        public int Save(IntPtr world, Span<byte> buffer) =>
            (int)lsk_world_save(world, ref MemoryMarshal.GetReference(buffer), (uint)buffer.Length);
        public bool LoadKeyframe(IntPtr destination, IntPtr basis, uint tick, ReadOnlySpan<byte> keyframe) =>
            lsk_world_load_keyframe(destination, basis, tick, ref MemoryMarshal.GetReference(keyframe), (uint)keyframe.Length) != 0;
        public uint Tick(IntPtr world) => lsk_world_tick(world);
        public uint SyncHash(IntPtr world) => lsk_world_sync_hash(world);
        public uint ActiveMask(IntPtr world) => lsk_world_active_mask(world);
        public void SetActive(IntPtr world, int slot, bool active) => lsk_world_set_active(world, (uint)slot, active ? 1u : 0u);
        public void SetProfile(IntPtr world, int slot, ReadOnlySpan<byte> profile) =>
            lsk_world_set_profile(world, (uint)slot, ref MemoryMarshal.GetReference(profile), (uint)profile.Length);
        public void SetInput(IntPtr world, int slot, ReadOnlySpan<byte> input) => lsk_world_set_input(world, (uint)slot, ref MemoryMarshal.GetReference(input), (uint)input.Length);
        public void GetInput(IntPtr world, int slot, Span<byte> input) => lsk_world_get_input(world, (uint)slot, ref MemoryMarshal.GetReference(input), (uint)input.Length);
        public void Step(IntPtr world) => lsk_world_step(world);
        public uint Predict(IntPtr world, int slot, ReadOnlySpan<byte> input) => lsk_world_predict(world, (uint)slot, ref MemoryMarshal.GetReference(input), (uint)input.Length);
        public int ReadPoses(IntPtr world, Span<NetworkPose> poses) =>
            (int)lsk_world_read_poses(world, ref MemoryMarshal.GetReference(poses), (uint)poses.Length);
        public uint AwakeCount(IntPtr world) => lsk_world_awake_count(world);

        [DllImport(Library)] static extern uint lsk_world_abi();
        [DllImport(Library)] static extern IntPtr lsk_world_new(ref byte data, uint length);
        [DllImport(Library)] static extern void lsk_world_free(IntPtr world);
        [DllImport(Library)] static extern void lsk_world_info(IntPtr world, ref NativeWorldInfo info);
        [DllImport(Library)] static extern IntPtr lsk_world_clone(IntPtr source);
        [DllImport(Library)] static extern void lsk_world_copy(IntPtr destination, IntPtr source);
        [DllImport(Library)] static extern uint lsk_world_load(IntPtr destination, IntPtr basis, ref byte bytes, uint length);
        [DllImport(Library)] static extern uint lsk_world_save(IntPtr world, ref byte buffer, uint capacity);
        [DllImport(Library)] static extern uint lsk_world_load_keyframe(IntPtr destination, IntPtr basis, uint tick, ref byte bytes, uint length);
        [DllImport(Library)] static extern uint lsk_world_tick(IntPtr world);
        [DllImport(Library)] static extern uint lsk_world_sync_hash(IntPtr world);
        [DllImport(Library)] static extern uint lsk_world_active_mask(IntPtr world);
        [DllImport(Library)] static extern void lsk_world_set_active(IntPtr world, uint slot, uint active);
        [DllImport(Library)] static extern void lsk_world_set_profile(IntPtr world, uint slot, ref byte bytes, uint length);
        [DllImport(Library)] static extern void lsk_world_set_input(IntPtr world, uint slot, ref byte input, uint length);
        [DllImport(Library)] static extern void lsk_world_get_input(IntPtr world, uint slot, ref byte input, uint length);
        [DllImport(Library)] static extern void lsk_world_step(IntPtr world);
        [DllImport(Library)] static extern uint lsk_world_predict(IntPtr world, uint slot, ref byte input, uint length);
        [DllImport(Library)] static extern uint lsk_world_read_poses(IntPtr world, ref NetworkPose poses, uint capacity);
        [DllImport(Library)] static extern uint lsk_world_awake_count(IntPtr world);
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

    /// <summary>The demo's own read-outs of <c>lsk_plugin</c>, besides the world interface.</summary>
    public static class LskDemo {
#if UNITY_WEBGL && !UNITY_EDITOR
        const string Library = "__Internal";
#else
        const string Library = "lsk_plugin";
#endif

        /// <summary>What <c>lsk_abi_version</c> must return for this C# code.</summary>
        public const uint AbiVersion = 6;

        /// <summary>The plugin's version of its own functions (not the world interface's).</summary>
        public static uint LibraryAbi() => lsk_abi_version();

        /// <summary>
        /// Every body of a world (the player slots first, then the props): shape, size and flags,
        /// and the pose of the world's current tick. Returns how many were written; 0 for a null
        /// world.
        /// </summary>
        public static int ReadBodies(IntPtr world, Span<NetworkBody> bodies) =>
            (int)lsk_world_read_bodies(world, ref MemoryMarshal.GetReference(bodies), (uint)bodies.Length);

        /// <summary>The pieces the arena is built from. The same on every peer.</summary>
        public static NetworkBody[] ReadArena() {
            var pieces = new NetworkBody[lsk_static_count()];
            lsk_read_statics(ref MemoryMarshal.GetReference(pieces.AsSpan()), (uint)pieces.Length);
            return pieces;
        }

        /// <summary>The scripted determinism check: <c>lsk-server --selftest &lt;ticks&gt;</c> prints the same number when both compute the same physics.</summary>
        public static uint DeterminismCheck(uint ticks) => lsk_determinism_check(ticks);

        [DllImport(Library)] static extern uint lsk_abi_version();
        [DllImport(Library)] static extern uint lsk_world_read_bodies(IntPtr world, ref NetworkBody bodies, uint capacity);
        [DllImport(Library)] static extern uint lsk_static_count();
        [DllImport(Library)] static extern uint lsk_read_statics(ref NetworkBody bodies, uint capacity);
        [DllImport(Library)] static extern uint lsk_determinism_check(uint ticks);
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
