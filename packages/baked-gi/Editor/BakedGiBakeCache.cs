using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEngine;

namespace Acurati.BakedGi.Editor {
    /// <summary>What a source gives a room in one state of the doors: the room's blocks' pixels, and its probe.</summary>
    sealed class BakedGiRoomLight {
        public uint[] Pixels;
        public Vector4[] SH;
    }

    /// <summary>What a shadow mask tile under one lamp found.</summary>
    sealed class BakedGiMaskSeen {
        /// <summary>Per texel its visibility, or a value over 255 where it does not count.</summary>
        public ushort[] Texels;
        /// <summary>Per room, the sum and number of the texels that count.</summary>
        public (int room, int sum, int count)[] Rooms;
        public bool Any;
        /// <summary>How much of the lamp reaches the tile, at brightness 1.</summary>
        public float Score;
    }

    /// <summary>
    /// What a bake traced, kept under Library for Bake Changes: per source and state of the doors its light per room, per
    /// shadow mask tile and lamp what it saw, and what both need of the built geometry. A source's light does not depend
    /// on which others are traced with it, so what is kept is what a full bake would trace again. Entries are keyed by
    /// what they depend on beyond <see cref="Global"/>; a cache of another Global, or a damaged one, is not read.
    /// </summary>
    sealed class BakedGiBakeCache {
        const uint Magic = 0x43474B42; // "BKGC"
        // The magic, the global key and the hash of the compressed rest.
        const int HeaderBytes = 20;

        internal sealed class Light {
            /// <summary>The brightest value the source gives anywhere, known with the doors open.</summary>
            public float Peak;
            public Dictionary<int, BakedGiRoomLight> Rooms;
        }

        /// <summary>What is read from the engine once per bake.</summary>
        internal sealed class Setup {
            public byte[] Ao;
            public int[] RoomByCell, PixelRooms;
            public int RoomCount;
        }

        /// <summary>Per covered block of the light texture, the triangle at each mask texel and the surfaces' bounds.</summary>
        internal sealed class MaskShape {
            public Dictionary<int, int[]> Triangles = new Dictionary<int, int[]>();
            public Dictionary<int, Bounds> Bounds = new Dictionary<int, Bounds>();
        }

        // What was loaded, and what this bake used or traced: only the latter is written.
        readonly Dictionary<ulong, Light> _oldLights = new Dictionary<ulong, Light>(), _lights = new Dictionary<ulong, Light>();
        readonly Dictionary<ulong, BakedGiMaskSeen> _oldMasks = new Dictionary<ulong, BakedGiMaskSeen>(),
            _masks = new Dictionary<ulong, BakedGiMaskSeen>();

        /// <summary>What every entry depends on: the built geometry, the rays, the solver and the GPU.</summary>
        internal readonly ulong Global;
        internal Setup Engine;
        internal MaskShape Shape;
        /// <summary>The lamps with masks, by their key.</summary>
        internal HashSet<ulong> Lamps = new HashSet<ulong>();

        internal BakedGiBakeCache(ulong global) => Global = global;

        internal bool Empty => _oldLights.Count == 0;

        internal static ulong Key(Action<BinaryWriter> write) {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream)) {
                write(writer);
            }
            return BakedGiBake.Hash(stream.ToArray());
        }

        internal static ulong? GlobalKey(byte[] data, int raysPerTexel) {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(BakedGiBakeCache).Assembly);
            return GlobalKey(data, raysPerTexel, package?.resolvedPath);
        }

        // Without a complete solver fingerprint a clean bake is still safe, but reuse is not.
        internal static ulong? GlobalKey(byte[] data, int raysPerTexel, string root) {
            if (string.IsNullOrEmpty(root)) return null;
            try {
                var files = new List<string>();
                foreach (string folder in new[] { "Editor", "Runtime", "ShaderLibrary" }) {
                    string path = Path.Combine(root, folder);
                    if (!Directory.Exists(path)) return null;
                    int count = files.Count;
                    files.AddRange(Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                        .Where(f => Path.GetExtension(f) is ".cs" or ".compute" or ".hlsl"));
                    if (files.Count == count) return null;
                }
                return Key(writer => {
                    writer.Write(2); // fingerprint format
                    writer.Write(BakedGiBake.Hash(data));
                    writer.Write(raysPerTexel);
                    writer.Write(SystemInfo.graphicsDeviceName);
                    writer.Write(SystemInfo.graphicsDeviceVersion);
                    writer.Write(Application.unityVersion);
                    writer.Write((int)QualitySettings.activeColorSpace);
                    foreach (string file in files.OrderBy(f => f, StringComparer.Ordinal)) {
                        byte[] bytes = File.ReadAllBytes(file);
                        writer.Write(Path.GetRelativePath(root, file).Replace('\\', '/'));
                        writer.Write(bytes.Length);
                        writer.Write(bytes);
                    }
                });
            } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
                Debug.LogWarning($"Baked GI cannot read solver sources. Cache disabled. {e.Message}");
                return null;
            }
        }

        internal static string PathOf(UnityEngine.Object builtData) =>
            $"Library/BakedGI/{AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(builtData))}.responses";

        internal bool TryLight(ulong key, out Light light) {
            if (!_lights.TryGetValue(key, out light)) {
                if (!_oldLights.TryGetValue(key, out light)) {
                    return false;
                }
                _lights[key] = light;
            }
            return true;
        }

        internal void Add(ulong key, Light light) => _lights[key] = light;

        internal bool TryMask(ulong key, out BakedGiMaskSeen seen) {
            if (!_masks.TryGetValue(key, out seen)) {
                if (!_oldMasks.TryGetValue(key, out seen)) {
                    return false;
                }
                _masks[key] = seen;
            }
            return true;
        }

        internal void Add(ulong key, BakedGiMaskSeen seen) => _masks[key] = seen;

        internal byte[] ToBytes() {
            // Compressed as it is written: the light is mostly black or smooth, and shrinks some thirtyfold.
            var file = new MemoryStream();
            var header = new byte[HeaderBytes];
            file.Write(header);
            using (var writer = new BinaryWriter(new BufferedStream(new DeflateStream(file, System.IO.Compression.CompressionLevel.Fastest, true), 1 << 16))) {
                writer.Write(Engine != null);
                if (Engine != null) {
                    Write(writer, Engine.Ao);
                    Write(writer, Engine.RoomByCell);
                    Write(writer, Engine.PixelRooms);
                    writer.Write(Engine.RoomCount);
                }
                writer.Write(Shape != null);
                if (Shape != null) {
                    writer.Write(Shape.Triangles.Count);
                    foreach (KeyValuePair<int, int[]> block in Shape.Triangles) {
                        Bounds bounds = Shape.Bounds[block.Key];
                        writer.Write(block.Key);
                        Write(writer, block.Value);
                        Write(writer, new[] { bounds.center, bounds.extents });
                    }
                }
                Write(writer, Lamps.ToArray());
                writer.Write(_lights.Count);
                foreach (KeyValuePair<ulong, Light> entry in _lights) {
                    writer.Write(entry.Key);
                    writer.Write(entry.Value.Peak);
                    writer.Write(entry.Value.Rooms.Count);
                    foreach (KeyValuePair<int, BakedGiRoomLight> room in entry.Value.Rooms) {
                        writer.Write(room.Key);
                        Write(writer, room.Value.Pixels);
                        Write(writer, room.Value.SH);
                    }
                }
                writer.Write(_masks.Count);
                foreach (KeyValuePair<ulong, BakedGiMaskSeen> entry in _masks) {
                    writer.Write(entry.Key);
                    Write(writer, entry.Value.Texels);
                    Write(writer, entry.Value.Rooms.SelectMany(r => new[] { r.room, r.sum, r.count }).ToArray());
                    writer.Write(entry.Value.Any);
                    writer.Write(entry.Value.Score);
                }
            }
            byte[] bytes = file.ToArray();
            BitConverter.TryWriteBytes(bytes.AsSpan(0), Magic);
            BitConverter.TryWriteBytes(bytes.AsSpan(4), Global);
            BitConverter.TryWriteBytes(bytes.AsSpan(12), BakedGiBake.Hash(bytes.AsSpan(HeaderBytes)));
            return bytes;
        }

        /// <summary>The cache in these bytes if it is of this <paramref name="global"/> and whole; else an empty one.</summary>
        internal static BakedGiBakeCache FromBytes(byte[] bytes, ulong global) {
            var cache = new BakedGiBakeCache(global);
            if (bytes == null || bytes.Length < HeaderBytes || BitConverter.ToUInt32(bytes, 0) != Magic ||
                    BitConverter.ToUInt64(bytes, 4) != global ||
                    BitConverter.ToUInt64(bytes, 12) != BakedGiBake.Hash(bytes.AsSpan(HeaderBytes))) {
                return cache;
            }
            var compressed = new MemoryStream(bytes, HeaderBytes, bytes.Length - HeaderBytes);
            using var reader = new BinaryReader(new BufferedStream(new DeflateStream(compressed, CompressionMode.Decompress), 1 << 16));
            if (reader.ReadBoolean()) {
                cache.Engine = new Setup {
                    Ao = Read<byte>(reader), RoomByCell = Read<int>(reader), PixelRooms = Read<int>(reader), RoomCount = reader.ReadInt32(),
                };
            }
            if (reader.ReadBoolean()) {
                cache.Shape = new MaskShape();
                for (int i = reader.ReadInt32(); i > 0; i--) {
                    int block = reader.ReadInt32();
                    cache.Shape.Triangles[block] = Read<int>(reader);
                    Vector3[] box = Read<Vector3>(reader);
                    cache.Shape.Bounds[block] = new Bounds { center = box[0], extents = box[1] };
                }
            }
            cache.Lamps = new HashSet<ulong>(Read<ulong>(reader));
            for (int i = reader.ReadInt32(); i > 0; i--) {
                ulong key = reader.ReadUInt64();
                var light = new Light { Peak = reader.ReadSingle(), Rooms = new Dictionary<int, BakedGiRoomLight>() };
                for (int r = reader.ReadInt32(); r > 0; r--) {
                    int room = reader.ReadInt32();
                    light.Rooms[room] = new BakedGiRoomLight { Pixels = Read<uint>(reader), SH = Read<Vector4>(reader) };
                }
                cache._oldLights[key] = light;
            }
            for (int i = reader.ReadInt32(); i > 0; i--) {
                ulong key = reader.ReadUInt64();
                ushort[] texels = Read<ushort>(reader);
                int[] rooms = Read<int>(reader);
                cache._oldMasks[key] = new BakedGiMaskSeen {
                    Texels = texels, Any = reader.ReadBoolean(), Score = reader.ReadSingle(),
                    Rooms = Enumerable.Range(0, rooms.Length / 3).Select(r => (rooms[r * 3], rooms[r * 3 + 1], rooms[r * 3 + 2])).ToArray(),
                };
            }
            return cache;
        }

        static void Write<T>(BinaryWriter writer, T[] array) where T : unmanaged {
            writer.Write(array.Length);
            writer.Write(MemoryMarshal.AsBytes(array.AsSpan()));
        }

        static T[] Read<T>(BinaryReader reader) where T : unmanaged {
            var array = new T[reader.ReadInt32()];
            Span<byte> bytes = MemoryMarshal.AsBytes(array.AsSpan());
            for (int read = 0; read < bytes.Length;) {
                int more = reader.Read(bytes.Slice(read));
                if (more == 0) {
                    throw new EndOfStreamException();
                }
                read += more;
            }
            return array;
        }
    }
}
