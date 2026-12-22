using System;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// A world library stopped at a mistake in its Rust code (a panic): a bug, and the message says in which file and line.
    /// The world it was working on may be half way through a tick, so free it, or copy another over it, and use it for nothing else.
    /// </summary>
    public sealed class NativeWorldException : Exception {
        public NativeWorldException(string message) : base(message) { }
    }

    /// <summary>What <c>P_world_functions</c> points at. The layout matches <c>WorldFunctions</c> in Rust.</summary>
    [StructLayout(LayoutKind.Sequential)]
    unsafe struct NativeWorldFunctions {
#pragma warning disable 0649 // Only the library writes them.
        public uint Abi;
        public uint* Fault;
        public delegate* unmanaged[Cdecl]<byte*, uint, uint> Error;
        public delegate* unmanaged[Cdecl]<byte*, uint, IntPtr> New;
        public delegate* unmanaged[Cdecl]<IntPtr, void> Free;
        public delegate* unmanaged[Cdecl]<IntPtr, NativeWorldInfo*, void> Info;
        public delegate* unmanaged[Cdecl]<IntPtr, IntPtr> Clone;
        public delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void> Copy;
        public delegate* unmanaged[Cdecl]<IntPtr, IntPtr, byte*, uint, uint> Load;
        public delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, uint> Save;
        public delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, byte*, uint, uint> LoadKeyframe;
        public delegate* unmanaged[Cdecl]<IntPtr, uint> Tick;
        public delegate* unmanaged[Cdecl]<IntPtr, uint> SyncHash;
        public delegate* unmanaged[Cdecl]<IntPtr, uint> ActiveMask;
        public delegate* unmanaged[Cdecl]<IntPtr, uint, uint, void> SetActive;
        public delegate* unmanaged[Cdecl]<IntPtr, uint, byte*, uint, void> SetProfile;
        public delegate* unmanaged[Cdecl]<IntPtr, uint, byte*, uint, void> SetInput;
        public delegate* unmanaged[Cdecl]<IntPtr, uint, byte*, uint, void> GetInput;
        public delegate* unmanaged[Cdecl]<IntPtr, void> Step;
        public delegate* unmanaged[Cdecl]<IntPtr, uint, byte*, uint, uint> Predict;
        public delegate* unmanaged[Cdecl]<IntPtr, NetworkPose*, uint, uint> ReadPoses;
        public delegate* unmanaged[Cdecl]<IntPtr, uint> AwakeCount;
#pragma warning restore 0649
    }

    /// <summary>
    /// The C functions of a game's native world: the one part of a network client that is Rust, so that it steps bit for bit as the
    /// server's (PROTOCOL.md, "Versions and compatibility"). A game exports them with <c>lsk_net::export_world_abi!</c> and declares only
    /// the one that returns them all as a table, <c>P_world_functions</c>, and one for a table of its own: <see cref="LskWorldApi"/> is the
    /// example. The Editor uses a copy of the library, which can change between play sessions (<c>EditorLibrary</c>), so an object of
    /// this class belongs to one table and its worlds. Everything else of the client (<see cref="RaceClient"/>) is C#.
    /// <para>
    /// A null world handle makes any call do nothing (returning 0 or false); an empty span is the empty slice; an input span of any
    /// length but <see cref="NativeWorldInfo.InputSize"/> is ignored by the library. Call <see cref="Abi"/> first
    /// (<see cref="NativeWorld.CheckAbi"/>). One thread at a time for the whole library, as its worlds share what tells of a mistake. Any
    /// call may throw <see cref="NativeWorldException"/>, but <see cref="Free"/>.
    /// </para>
    /// </summary>
    public sealed unsafe class NativeWorldApi {
        readonly string _library;
        readonly NativeWorldFunctions* _functions;

        /// <param name="library">The library's name, for messages.</param>
        /// <param name="functions">What its <c>P_world_functions</c> returned; zero where there is no library, and then <see cref="Abi"/> is 0.</param>
        public NativeWorldApi(string library, IntPtr functions) {
            _library = library;
            _functions = (NativeWorldFunctions*)functions;
        }

        /// <summary><paramref name="latest"/> while the library's table is still the same, else one for the new table: for a game's property that gives its world.</summary>
        public static NativeWorldApi Latest(ref NativeWorldApi latest, string library, IntPtr functions) =>
            latest != null && latest._functions == (void*)functions ? latest : latest = new NativeWorldApi(library, functions);

        public override string ToString() => _library;

        /// <summary>The world interface's version, <see cref="NativeWorld.AbiVersion"/>.</summary>
        public uint Abi() => _functions == null ? 0 : _functions->Abi;

        /// <summary>An untouched world from the game's data (a map); <see cref="IntPtr.Zero"/> when the data is not a world of this game, and <see cref="TakeError"/> then says why.</summary>
        public IntPtr Create(ReadOnlySpan<byte> gameData) {
            fixed (byte* data = gameData) return Checked(_functions->New(data, (uint)gameData.Length));
        }

        /// <summary>Why <see cref="Create"/> refused the data; empty when there is nothing to say.</summary>
        public string TakeError() {
            const int Longest = 4096;
            byte* text = stackalloc byte[Longest];
            return Encoding.UTF8.GetString(text, (int)_functions->Error(text, Longest));
        }

        public void Free(IntPtr world) => _functions->Free(world);

        public void Info(IntPtr world, out NativeWorldInfo info) {
            info = default;
            fixed (NativeWorldInfo* to = &info) _functions->Info(world, to);
            ThrowIfFailed();
        }

        /// <summary>A new world sharing nothing mutable with <paramref name="source"/>; the game data is not parsed again.</summary>
        public IntPtr Clone(IntPtr source) => Checked(_functions->Clone(source));

        /// <summary><paramref name="destination"/> becomes an exact copy, stepping bit-identically. Nothing when both are one.</summary>
        public void Copy(IntPtr destination, IntPtr source) {
            _functions->Copy(destination, source);
            ThrowIfFailed();
        }

        /// <summary>A world state (<c>to_bytes</c>) on top of <paramref name="basis"/>; false when the bytes are not a state (destination unchanged). Basis may be the destination.</summary>
        public bool Load(IntPtr destination, IntPtr basis, ReadOnlySpan<byte> state) {
            fixed (byte* bytes = state) return Checked(_functions->Load(destination, basis, bytes, (uint)state.Length)) != 0;
        }

        /// <summary>The world's state length; the bytes are written only if they fit.</summary>
        public int Save(IntPtr world, Span<byte> buffer) {
            fixed (byte* bytes = buffer) return (int)Checked(_functions->Save(world, bytes, (uint)buffer.Length));
        }

        /// <summary>The world of <paramref name="tick"/> from a keyframe; false when the bytes are not one.</summary>
        public bool LoadKeyframe(IntPtr destination, IntPtr basis, uint tick, ReadOnlySpan<byte> keyframe) {
            fixed (byte* bytes = keyframe) return Checked(_functions->LoadKeyframe(destination, basis, tick, bytes, (uint)keyframe.Length)) != 0;
        }

        /// <summary>Steps taken so far.</summary>
        public uint Tick(IntPtr world) => Checked(_functions->Tick(world));
        /// <summary>Equal on two peers at one tick means they are in sync.</summary>
        public uint SyncHash(IntPtr world) => Checked(_functions->SyncHash(world));
        /// <summary>A bit per player slot in use.</summary>
        public uint ActiveMask(IntPtr world) => Checked(_functions->ActiveMask(world));

        public void SetActive(IntPtr world, int slot, bool active) {
            _functions->SetActive(world, (uint)slot, active ? 1u : 0u);
            ThrowIfFailed();
        }

        /// <summary>At most <see cref="NetProtocol.MaxProfile"/> bytes; an empty profile is applied too.</summary>
        public void SetProfile(IntPtr world, int slot, ReadOnlySpan<byte> profile) {
            fixed (byte* bytes = profile) _functions->SetProfile(world, (uint)slot, bytes, (uint)profile.Length);
            ThrowIfFailed();
        }

        /// <summary>Exactly <see cref="NativeWorldInfo.InputSize"/> bytes; nothing otherwise.</summary>
        public void SetInput(IntPtr world, int slot, ReadOnlySpan<byte> input) {
            fixed (byte* bytes = input) _functions->SetInput(world, (uint)slot, bytes, (uint)input.Length);
            ThrowIfFailed();
        }

        /// <summary>The slot's input into a span of exactly <see cref="NativeWorldInfo.InputSize"/> bytes; nothing written otherwise.</summary>
        public void GetInput(IntPtr world, int slot, Span<byte> input) {
            fixed (byte* bytes = input) _functions->GetInput(world, (uint)slot, bytes, (uint)input.Length);
            ThrowIfFailed();
        }

        /// <summary>One tick.</summary>
        public void Step(IntPtr world) {
            _functions->Step(world);
            ThrowIfFailed();
        }

        /// <summary>The slot's input, a step, and the sync hash after it, in one call. An empty input steps with the slot's input unchanged; any other length but <see cref="NativeWorldInfo.InputSize"/> does nothing and returns 0.</summary>
        public uint Predict(IntPtr world, int slot, ReadOnlySpan<byte> input) {
            fixed (byte* bytes = input) return Checked(_functions->Predict(world, (uint)slot, bytes, (uint)input.Length));
        }

        /// <summary>Every body's pose of the current tick, not interpolated; returns how many were written.</summary>
        public int ReadPoses(IntPtr world, Span<NetworkPose> poses) {
            fixed (NetworkPose* to = poses) return (int)Checked(_functions->ReadPoses(world, to, (uint)poses.Length));
        }

        /// <summary>For debug displays.</summary>
        public uint AwakeCount(IntPtr world) => Checked(_functions->AwakeCount(world));

        /// <summary>Throws when a call into the library has stopped at a mistake since the last look. The calls here do it themselves; do it after a function of the game's own.</summary>
        /// <exception cref="NativeWorldException">With the mistake's text.</exception>
        public void ThrowIfFailed() {
            if (*_functions->Fault != 0) throw new NativeWorldException($"{_library} stopped at a mistake: {TakeError()}");
        }

        T Checked<T>(T result) where T : unmanaged {
            ThrowIfFailed();
            return result;
        }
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
        public const uint AbiVersion = 2;

        /// <exception cref="ArgumentException">The data is not a world of this game; the message says why.</exception>
        /// <exception cref="InvalidOperationException">The library's world interface is not <see cref="AbiVersion"/> (<see cref="CheckAbi"/>).</exception>
        public NativeWorld(NativeWorldApi api, ReadOnlySpan<byte> gameData) {
            Api = api ?? throw new ArgumentNullException(nameof(api));
            CheckAbi(api);
            Handle = api.Create(gameData);
            if (Handle == IntPtr.Zero) throw Refused(api, nameof(gameData));
            try {
                api.Info(Handle, out NativeWorldInfo info);
                Info = info;
            } catch {
                Dispose();
                throw;
            }
        }

        public NativeWorldApi Api { get; }
        /// <summary>The world; <see cref="IntPtr.Zero"/> once disposed.</summary>
        public IntPtr Handle { get; private set; }
        public NativeWorldInfo Info { get; }

        public void Dispose() {
            if (Handle == IntPtr.Zero) return;
            Api.Free(Handle);
            Handle = IntPtr.Zero;
        }

        /// <summary>For a <see cref="NativeWorldApi.Create"/> that returned nothing: that the data is not a world of this game, and why.</summary>
        internal static ArgumentException Refused(NativeWorldApi api, string parameter) =>
            new($"The game data is not a world of this game: {api.TakeError()}", parameter);

        /// <summary>
        /// Throws <see cref="InvalidOperationException"/> unless the library's world interface is
        /// <see cref="AbiVersion"/>. Called before any other function of a library, since their
        /// signatures and structs are what that version guards: <see cref="RaceClient"/> and
        /// <see cref="NativeWorld"/> do it themselves.
        /// </summary>
        public static void CheckAbi(NativeWorldApi api) {
            if (api == null) throw new ArgumentNullException(nameof(api));
            if (api.Abi() != AbiVersion) {
                throw new InvalidOperationException($"{api} has world interface {api.Abi()}, but this client needs {AbiVersion}. Rebuild the library from the same netcode.");
            }
        }

        /// <summary>
        /// Throws <see cref="InvalidOperationException"/>, naming the field, the library's value and
        /// the one expected, unless the library is one this client can run: the same world
        /// interface, protocol version, tick rate and player slots, a body per player slot at least,
        /// and an input of 1 to <see cref="NetProtocol.MaxInputSize"/> bytes. Checks a world's
        /// <c>P_world_info</c>, after <see cref="CheckAbi"/>.
        /// </summary>
        public static void CheckCompatible(NativeWorldApi api, in NativeWorldInfo info) {
            string library = api?.ToString() ?? "the world library";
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
