using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// The C functions of a game's native world: the one part of a network client that is Rust, so
    /// that it steps bit for bit as the server's (PROTOCOL.md, "Versions and compatibility"). A
    /// game exports them with <c>lsk_net::export_world_abi!</c> and implements this interface with
    /// <c>[DllImport]</c>s of its own library, one stateless object per game; the kit's is
    /// <see cref="LskWorldApi"/>. Everything else of the client (<see cref="RaceClient"/>) is C#.
    /// <para>
    /// A null world handle makes any call do nothing (returning 0 or false); an empty span is the
    /// empty slice; an input span of any length but <see cref="NativeWorldInfo.InputSize"/> is
    /// ignored by the library (an implementation passes the span's length, never just its pointer).
    /// Call <c>Abi</c> first (<see cref="NativeWorld.CheckAbi"/>). One thread at a time per world.
    /// </para>
    /// </summary>
    public interface INativeWorldApi {
        /// <summary><c>P_world_abi</c>: the world interface's version, <see cref="NativeWorld.AbiVersion"/>.</summary>
        uint Abi();
        /// <summary><c>P_world_new</c>: an untouched world from the game's data (a map); <see cref="IntPtr.Zero"/> when the data is not a world of this game.</summary>
        IntPtr Create(ReadOnlySpan<byte> gameData);
        /// <summary><c>P_world_free</c>.</summary>
        void Free(IntPtr world);
        /// <summary><c>P_world_info</c>.</summary>
        void Info(IntPtr world, out NativeWorldInfo info);
        /// <summary><c>P_world_clone</c>: a new world sharing nothing mutable with <paramref name="source"/>; the game data is not parsed again.</summary>
        IntPtr Clone(IntPtr source);
        /// <summary><c>P_world_copy</c>: <paramref name="destination"/> becomes an exact copy, stepping bit-identically. Nothing when both are one.</summary>
        void Copy(IntPtr destination, IntPtr source);
        /// <summary><c>P_world_load</c>: a world state (<c>to_bytes</c>) on top of <paramref name="basis"/>; false when the bytes are not a state (destination unchanged). Basis may be the destination.</summary>
        bool Load(IntPtr destination, IntPtr basis, ReadOnlySpan<byte> state);
        /// <summary><c>P_world_save</c>: the world's state length; the bytes are written only if they fit.</summary>
        int Save(IntPtr world, Span<byte> buffer);
        /// <summary><c>P_world_load_keyframe</c>: the world of <paramref name="tick"/> from a keyframe; false when the bytes are not one.</summary>
        bool LoadKeyframe(IntPtr destination, IntPtr basis, uint tick, ReadOnlySpan<byte> keyframe);
        /// <summary><c>P_world_tick</c>: steps taken so far.</summary>
        uint Tick(IntPtr world);
        /// <summary><c>P_world_sync_hash</c>: equal on two peers at one tick means they are in sync.</summary>
        uint SyncHash(IntPtr world);
        /// <summary><c>P_world_active_mask</c>: a bit per player slot in use.</summary>
        uint ActiveMask(IntPtr world);
        /// <summary><c>P_world_set_active</c>.</summary>
        void SetActive(IntPtr world, int slot, bool active);
        /// <summary><c>P_world_set_profile</c>: at most <see cref="NetProtocol.MaxProfile"/> bytes; an empty profile is applied too.</summary>
        void SetProfile(IntPtr world, int slot, ReadOnlySpan<byte> profile);
        /// <summary><c>P_world_set_input</c>: exactly <see cref="NativeWorldInfo.InputSize"/> bytes; nothing otherwise.</summary>
        void SetInput(IntPtr world, int slot, ReadOnlySpan<byte> input);
        /// <summary><c>P_world_get_input</c>: the slot's input into a span of exactly <see cref="NativeWorldInfo.InputSize"/> bytes; nothing written otherwise.</summary>
        void GetInput(IntPtr world, int slot, Span<byte> input);
        /// <summary><c>P_world_step</c>: one tick.</summary>
        void Step(IntPtr world);
        /// <summary><c>P_world_predict</c>: the slot's input, a step, and the sync hash after it, in one call. An empty input steps with the slot's input unchanged; any other length but <see cref="NativeWorldInfo.InputSize"/> does nothing and returns 0.</summary>
        uint Predict(IntPtr world, int slot, ReadOnlySpan<byte> input);
        /// <summary><c>P_world_read_poses</c>: every body's pose of the current tick, not interpolated; returns how many were written.</summary>
        int ReadPoses(IntPtr world, Span<NetworkPose> poses);
        /// <summary><c>P_world_awake_count</c>: for debug displays.</summary>
        uint AwakeCount(IntPtr world);
    }

    /// <summary>What a world library says of itself. Matches <c>LskWorldInfo</c> in Rust.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeWorldInfo {
        public uint Abi, ProtocolVersion, TickRate, MaxPlayers, InputSize, BodyCount, Fingerprint;
        /// <summary>A correction of the drawn world up to this many metres is blended out; a larger one is shown at once.</summary>
        public float MaxBlendedCorrection;
    }

    [Flags]
    public enum NetworkPoseFlags : uint {
        None = 0,
        /// <summary>A prop, or a player slot in use.</summary>
        Active = 1,
        /// <summary>Placed by the last step rather than moved: drawn where it is, with nothing blended in.</summary>
        Teleported = 2,
    }

    /// <summary>One body's pose in the game's drawing space. 32 bytes; matches <c>LskPose</c> in Rust.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NetworkPose {
        public Vector3 Position;
        public Quaternion Rotation;
        public NetworkPoseFlags Flags;

        public readonly bool Has(NetworkPoseFlags flag) => (Flags & flag) != 0;
    }

    /// <summary>One world handle with its functions; frees it on <see cref="Dispose"/>. For a game's own read-outs and for tests.</summary>
    public sealed class NativeWorld : IDisposable {
        /// <summary>The world interface (<c>WORLD_ABI</c>) this C# code is written against.</summary>
        public const uint AbiVersion = 1;

        /// <exception cref="ArgumentException">The data is not a world of this game.</exception>
        /// <exception cref="InvalidOperationException">The library's world interface is not <see cref="AbiVersion"/> (<see cref="CheckAbi"/>).</exception>
        public NativeWorld(INativeWorldApi api, ReadOnlySpan<byte> gameData) {
            Api = api ?? throw new ArgumentNullException(nameof(api));
            CheckAbi(api);
            Handle = api.Create(gameData);
            if (Handle == IntPtr.Zero) throw new ArgumentException("The game data is not a world of this game.", nameof(gameData));
            api.Info(Handle, out NativeWorldInfo info);
            Info = info;
        }

        public INativeWorldApi Api { get; }
        /// <summary>The world; <see cref="IntPtr.Zero"/> once disposed.</summary>
        public IntPtr Handle { get; private set; }
        public NativeWorldInfo Info { get; }

        public void Dispose() {
            if (Handle == IntPtr.Zero) return;
            Api.Free(Handle);
            Handle = IntPtr.Zero;
        }

        /// <summary>
        /// Throws <see cref="InvalidOperationException"/> unless <c>P_world_abi</c> is
        /// <see cref="AbiVersion"/>, or the library has no such function. Called before any other
        /// function of a library, since their signatures and structs are what that version
        /// guards: <see cref="RaceClient"/> and <see cref="NativeWorld"/> do it themselves.
        /// </summary>
        public static void CheckAbi(INativeWorldApi api) {
            if (api == null) throw new ArgumentNullException(nameof(api));
            uint abi;
            try {
                abi = api.Abi();
            } catch (EntryPointNotFoundException e) {
                throw new InvalidOperationException($"{api.GetType().Name}'s library has no world interface version (P_world_abi): it is not a world library of this netcode.", e);
            }
            if (abi != AbiVersion) {
                throw new InvalidOperationException($"{api.GetType().Name} has world interface {abi}, but this client needs {AbiVersion}. Rebuild the library from the same netcode.");
            }
        }

        /// <summary>
        /// Throws <see cref="InvalidOperationException"/>, naming the field, the library's value and
        /// the one expected, unless the library is one this client can run: the same world
        /// interface, protocol version, tick rate and player slots, a body per player slot at least,
        /// and an input of 1 to <see cref="NetProtocol.MaxInputSize"/> bytes. Checks a world's
        /// <c>P_world_info</c>, after <see cref="CheckAbi"/>.
        /// </summary>
        public static void CheckCompatible(INativeWorldApi api, in NativeWorldInfo info) {
            string library = api?.GetType().Name ?? "the world library";
            Check(info.Abi == AbiVersion, "world interface", info.Abi, AbiVersion);
            Check(info.ProtocolVersion == NetProtocol.Version, "protocol version", info.ProtocolVersion, NetProtocol.Version);
            Check(info.TickRate == NetProtocol.TickHz, "tick rate", info.TickRate, NetProtocol.TickHz);
            Check(info.MaxPlayers == NetProtocol.MaxPlayers, "player slots", info.MaxPlayers, NetProtocol.MaxPlayers);
            if (info.BodyCount < NetProtocol.MaxPlayers) {
                throw new InvalidOperationException($"{library} has {info.BodyCount} bodies, fewer than the {NetProtocol.MaxPlayers} player slots: the player in slot s must be body s.");
            }
            if (info.InputSize < 1 || info.InputSize > NetProtocol.MaxInputSize) {
                throw new InvalidOperationException($"{library} has an input of {info.InputSize} bytes; the protocol carries 1 to {NetProtocol.MaxInputSize}.");
            }

            void Check(bool ok, string field, uint value, long expected) {
                if (!ok) throw new InvalidOperationException($"{library} has {field} {value}, but this client needs {expected}. Rebuild the library from the same netcode.");
            }
        }
    }
}
