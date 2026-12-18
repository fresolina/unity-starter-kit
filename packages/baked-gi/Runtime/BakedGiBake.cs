using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace Acurati.BakedGi {
    /// <summary>
    /// Everything a volume needs at runtime (Docs/baked-gi/design.md, Baked data), and nothing it needs only to bake: the
    /// light texture's size, each receiver's UV1 in it, contact occlusion, the rooms, the sources of light, and per source and
    /// room it reaches, what it gives that room at unit strength: blocks of the light texture and the room's probe, in every
    /// state of the switches that change it. Written by the Editor into a <c>.bakedgi.bytes</c> asset, little-endian.
    /// </summary>
    sealed class BakedGiBake {
        const uint Magic = 0x4B474B42; // "BKGK"
        const int Version = 8;
        // The file the player ships: a header around the data above, deflated. The data alone still reads.
        const uint PackedMagic = 0x5A474B42; // "BKGZ"
        const int PackedVersion = 1;
        const int Deflate = 1;
        const int PackedHeader = 5 * sizeof(int);
        // The most deflate can expand by: a length past it is not believed.
        const int MaxExpansion = 1032;

        /// <summary>Contact occlusion's values per light texture pixel and axis.</summary>
        public const int AoSide = 4;
        /// <summary>The light is stored in square blocks of the light texture, this many pixels a side.</summary>
        public const int BlockSide = 8;
        public const int BlockPixels = BlockSide * BlockSide;

        /// <summary>Shadow mask texels per light texture pixel and axis.</summary>
        public const int MaskScale = 4;
        /// <summary>A mask tile's texels per side: a block's, and one around them for the bilinear fetch.</summary>
        public const int MaskTileSide = BlockSide * MaskScale + 2;
        /// <summary>The lamps a block's mask holds.</summary>
        public const int MaskChannels = 4;

        /// <summary>The shadow mask of one block of the light texture.</summary>
        public sealed class MaskBlock {
            public int Block;
            /// <summary>The lamps it holds, one per channel: 1 + an index into <see cref="MaskLamps"/>, or 0.</summary>
            public ushort[] Lamps = new ushort[MaskChannels];
            /// <summary>Without tiles, each lamp's visibility over the whole block, a byte per channel.</summary>
            public uint Constant;
            /// <summary>The switches whose state changes its tiles, ascending.</summary>
            public int[] Switches = Array.Empty<int>();
            /// <summary>Per variant (bit k: the k-th switch, 1 open), <see cref="MaskTileSide"/> squared texels of a byte per channel.</summary>
            public byte[][] Tiles = Array.Empty<byte[]>();
        }

        /// <summary>How much of a room sees a lamp, for what has no texels.</summary>
        public sealed class MaskRoom {
            public int Lamp;
            public int Room;
            public int[] Switches = Array.Empty<int>();
            public byte[] Values = Array.Empty<byte>();
        }

        public enum Source { Emission = 0, Sky = 1, Light = 2 }

        public sealed class Layer {
            public Source Source;
            /// <summary>The sky's pattern (0 to 3: the patterns 1, 1 + x, 1 + y and 1 + z), or a light's index in the volume's baked lights.</summary>
            public int Index;
            /// <summary>A light's placement when it was baked.</summary>
            public BakedGiPlacement Placement;
            /// <summary>
            /// A light's strength when it was baked (<see cref="BakedGiPlacement.Strength"/>): what its layer is multiplied by while
            /// the light is on. Changing the light's colour or intensity afterwards does not change the indirect light.
            /// </summary>
            public Vector3 Strength;
        }

        /// <summary>What one layer gives one room.</summary>
        public sealed class Part {
            public int Layer;
            public int Room;
            /// <summary>The switches whose state changes this part, ascending. It is baked once for each combination of those.</summary>
            public int[] Switches = Array.Empty<int>();
            /// <summary>The light texture's blocks it lights, x + y times <see cref="BlocksWide"/>.</summary>
            public int[] Blocks = Array.Empty<int>();
            /// <summary>
            /// Per variant, its blocks' pixels, R11G11B10, <see cref="BlockPixels"/> a block, row by row; the pixels of other
            /// rooms are black. Variant bit k is the k-th of <see cref="Switches"/>: 1 open.
            /// </summary>
            public uint[][] Pixels = Array.Empty<uint[]>();
            /// <summary>Per variant, the room's probe: three float4, SH L1 (xyz) and L0 (w) per colour.</summary>
            public Vector4[][] SH = Array.Empty<Vector4[]>();

            public int VariantCount => 1 << Switches.Length;
        }

        /// <summary>A hash of the build the bake was made on.</summary>
        public ulong BuildHash;
        public int Width, Height;
        /// <summary>Per receiver, its UV1 per vertex, placed in the light texture's atlas.</summary>
        public Vector2[][] ReceiverUv = Array.Empty<Vector2[]>();
        /// <summary>Contact occlusion, sparse: the light texture pixels (x | y &lt;&lt; 16) that hold some, and per pixel <see cref="AoSide"/> squared bytes, 255 open.</summary>
        public uint[] AoPixels = Array.Empty<uint>();
        public byte[] AoBlocks = Array.Empty<byte>();
        /// <summary>The rooms, the exterior last, and the grid that finds a room at a point: per voxel, x fastest, a room or <see cref="NoRoom"/>.</summary>
        public string[] RoomNames = Array.Empty<string>();
        public Vector3 RoomOrigin;
        public Vector3Int RoomDims;
        public float RoomSpacing;
        public ushort[] RoomVoxels = Array.Empty<ushort>();
        public const ushort NoRoom = ushort.MaxValue;
        /// <summary>Per room, the area of its surfaces in square metres and their mean albedo (linear): none for the exterior.</summary>
        public float[] RoomArea = Array.Empty<float>();
        public Vector3[] RoomAlbedo = Array.Empty<Vector3>();
        /// <summary>
        /// Per block of the light texture, x fastest, the room of its pixels; or, where they are of several, -1 - n, with the
        /// rooms of its pixels at n times <see cref="BlockPixels"/> in <see cref="MixedRooms"/>.
        /// </summary>
        public int[] BlockRooms = Array.Empty<int>();
        public ushort[] MixedRooms = Array.Empty<ushort>();
        public string[] SwitchNames = Array.Empty<string>();
        public Layer[] Layers = Array.Empty<Layer>();
        public Part[] Parts = Array.Empty<Part>();
        /// <summary>The lamps with shadow masks (the point and spot lights): each an index into the volume's baked lights.</summary>
        public int[] MaskLamps = Array.Empty<int>();
        // A player starting with masks off keeps only the compressed tile payload until first enable.
        byte[] _deferredTiles;
        internal int DeferredTileBytes => _deferredTiles?.Length ?? 0;

        public MaskBlock[] MaskBlocks = Array.Empty<MaskBlock>();
        public MaskRoom[] MaskRooms = Array.Empty<MaskRoom>();

        public int RoomCount => RoomNames.Length;
        internal BakedGiLayout Layout;
        // An empty UV slot means the scene mesh already carries atlas UV1.
        internal bool HasSceneMeshes => Array.Exists(ReceiverUv, uv => uv.Length == 0);
        public int BlocksWide => (Width + BlockSide - 1) / BlockSide;
        public int BlocksHigh => (Height + BlockSide - 1) / BlockSide;

        /// <summary>The room holding a point, or -1 where the grid knows none (in a wall, in a doorway, outside it).</summary>
        public int RoomAt(Vector3 point) {
            if (Layout != null) return Layout.RoomAt(point);
            if (RoomVoxels.Length == 0) {
                return -1;
            }
            Vector3 g = (point - RoomOrigin) / RoomSpacing;
            int x = Mathf.FloorToInt(g.x), y = Mathf.FloorToInt(g.y), z = Mathf.FloorToInt(g.z);
            if (x < 0 || y < 0 || z < 0 || x >= RoomDims.x || y >= RoomDims.y || z >= RoomDims.z) {
                return -1;
            }
            ushort room = RoomVoxels[x + RoomDims.x * (y + RoomDims.y * z)];
            return room == NoRoom ? -1 : room;
        }

        /// <summary>FNV-1a over bytes.</summary>
        public static ulong Hash(byte[] bytes) => Hash(bytes.AsSpan());

        internal static ulong Hash(ReadOnlySpan<byte> bytes) {
            ulong hash = 14695981039346656037ul;
            foreach (byte b in bytes) {
                hash = (hash ^ b) * 1099511628211ul;
            }
            return hash;
        }

        public byte[] ToBytes() {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.UTF8)) {
                writer.Write(Magic);
                writer.Write(Version);
                writer.Write(BuildHash);
                writer.Write(Width);
                writer.Write(Height);
                writer.Write(ReceiverUv.Length);
                foreach (Vector2[] uvs in ReceiverUv) {
                    writer.Write(uvs.Length);
                    WriteArray(writer, uvs);
                }
                writer.Write(AoPixels.Length);
                WriteArray(writer, AoPixels);
                writer.Write(AoBlocks);
                writer.Write(RoomNames.Length);
                foreach (string name in RoomNames) {
                    writer.Write(name);
                }
                Write(writer, RoomOrigin);
                writer.Write(RoomDims.x); writer.Write(RoomDims.y); writer.Write(RoomDims.z);
                writer.Write(RoomSpacing);
                writer.Write(RoomVoxels.Length);
                WriteArray(writer, RoomVoxels);
                writer.Write(RoomArea.Length);
                WriteArray(writer, RoomArea);
                WriteArray(writer, RoomAlbedo);
                writer.Write(BlockRooms.Length);
                WriteArray(writer, BlockRooms);
                writer.Write(MixedRooms.Length);
                WriteArray(writer, MixedRooms);
                writer.Write(SwitchNames.Length);
                foreach (string name in SwitchNames) {
                    writer.Write(name);
                }
                writer.Write(Layers.Length);
                foreach (Layer layer in Layers) {
                    writer.Write((int)layer.Source);
                    writer.Write(layer.Index);
                    writer.Write((int)layer.Placement.Type);
                    Write(writer, layer.Placement.Position);
                    Write(writer, layer.Placement.Forward);
                    writer.Write(layer.Placement.Range);
                    writer.Write(layer.Placement.SpotAngle);
                    writer.Write(layer.Placement.InnerSpotAngle);
                    Write(writer, layer.Strength);
                }
                writer.Write(Parts.Length);
                foreach (Part part in Parts) {
                    writer.Write(part.Layer);
                    writer.Write(part.Room);
                    writer.Write(part.Switches.Length);
                    WriteArray(writer, part.Switches);
                    writer.Write(part.Blocks.Length);
                    WriteArray(writer, part.Blocks);
                    for (int v = 0; v < part.VariantCount; v++) {
                        WriteArray(writer, part.Pixels[v]);
                        WriteArray(writer, part.SH[v]);
                    }
                }
                writer.Write(MaskLamps.Length);
                WriteArray(writer, MaskLamps);
                writer.Write(MaskBlocks.Length);
                foreach (MaskBlock mask in MaskBlocks) {
                    writer.Write(mask.Block);
                    WriteArray(writer, mask.Lamps);
                    writer.Write(mask.Constant);
                    writer.Write(mask.Switches.Length);
                    WriteArray(writer, mask.Switches);
                    writer.Write(mask.Tiles.Length);
                    foreach (byte[] tile in mask.Tiles) {
                        writer.Write(tile);
                    }
                }
                writer.Write(MaskRooms.Length);
                foreach (MaskRoom room in MaskRooms) {
                    writer.Write(room.Lamp);
                    writer.Write(room.Room);
                    writer.Write(room.Switches.Length);
                    WriteArray(writer, room.Switches);
                    writer.Write(room.Values);
                }
                Layout?.Write(writer);
            }
            return stream.ToArray();
        }

        /// <summary><see cref="ToBytes"/> in the compressed container that the Editor writes: lossless.</summary>
        public static byte[] Pack(byte[] data) {
            using var stream = new MemoryStream();
            stream.Write(new byte[PackedHeader], 0, PackedHeader);
            using (var deflate = new DeflateStream(stream, System.IO.Compression.CompressionLevel.Optimal, true)) {
                deflate.Write(data, 0, data.Length);
            }
            byte[] packed = stream.ToArray();
            MemoryMarshal.Cast<byte, int>(packed.AsSpan(0, PackedHeader))[0] = unchecked((int)PackedMagic);
            MemoryMarshal.Cast<byte, int>(packed.AsSpan(0, PackedHeader))[1] = PackedVersion;
            MemoryMarshal.Cast<byte, int>(packed.AsSpan(0, PackedHeader))[2] = Deflate;
            MemoryMarshal.Cast<byte, int>(packed.AsSpan(0, PackedHeader))[3] = data.Length;
            MemoryMarshal.Cast<byte, int>(packed.AsSpan(0, PackedHeader))[4] = packed.Length - PackedHeader;
            return packed;
        }

        // The data in a packed file, decompressed as it is read: the whole of it is never held. A cut off or made up header
        // is refused before anything is allocated for it.
        static Stream Open(byte[] bytes) {
            if (bytes.Length < sizeof(int) || BitConverter.ToUInt32(bytes, 0) != PackedMagic) {
                return new MemoryStream(bytes, false);
            }
            if (bytes.Length < PackedHeader) {
                throw new InvalidDataException("The baked GI ends early: bake it again.");
            }
            int version = BitConverter.ToInt32(bytes, 4), codec = BitConverter.ToInt32(bytes, 8);
            if (version != PackedVersion || codec != Deflate) {
                throw new InvalidDataException($"The baked GI is packed as version {version}, codec {codec}, which this package does not read: bake it again.");
            }
            int length = BitConverter.ToInt32(bytes, 12), packed = BitConverter.ToInt32(bytes, 16);
            if (packed != bytes.Length - PackedHeader || length < 0 || length > (long)packed * MaxExpansion) {
                throw new InvalidDataException("The baked GI ends early or is damaged: bake it again.");
            }
            return new Unpacked(new BufferedStream(Inflate(bytes, PackedHeader, packed), 1 << 16), length);
        }

        // A release web player traps in DeflateStream, both ways: there the file is inflated in C#, and the mask tiles
        // kept for later stay as they are, which takes more memory.
#if UNITY_WEBGL && !UNITY_EDITOR
        static Stream Inflate(byte[] bytes, int offset, int count) => new BakedGiInflate(bytes, offset, count);
        static Stream KeepTiles(Stream payload) => payload;
        static Stream KeptTiles(byte[] payload) => new MemoryStream(payload, false);
#else
        static Stream Inflate(byte[] bytes, int offset, int count) =>
            new DeflateStream(new MemoryStream(bytes, offset, count, false), CompressionMode.Decompress);
        static Stream KeepTiles(Stream payload) => new DeflateStream(payload, System.IO.Compression.CompressionLevel.Fastest, true);
        static Stream KeptTiles(byte[] payload) => Inflate(payload, 0, payload.Length);
#endif

        // A decompressed stream that knows its length and how far it is, as the reader asks.
        sealed class Unpacked : Stream {
            readonly Stream _source;
            long _position;
            public Unpacked(Stream source, long length) { _source = source; Length = length; }
            public override long Length { get; }
            public override long Position { get => _position; set => throw new NotSupportedException(); }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
            public override int Read(Span<byte> buffer) {
                int got = _source.Read(buffer.Slice(0, (int)Math.Min(buffer.Length, Length - _position)));
                _position += got;
                return got;
            }
            public bool HoldsMore => _source.ReadByte() >= 0;
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            protected override void Dispose(bool disposing) {
                if (disposing) _source.Dispose();
                base.Dispose(disposing);
            }
        }

        /// <summary>Reads a bake written by <see cref="ToBytes"/> or <see cref="Pack"/>; throws <see cref="InvalidDataException"/> if it is not one.</summary>
        public static BakedGiBake FromBytes(byte[] bytes) => ReadForUpload(bytes, false);

        const int TileBytes = MaskTileSide * MaskTileSide * MaskChannels;

        // Keeping just the tiles avoids decompressing the whole lighting file again on first enable.
        internal void RestoreMaskTiles() {
            if (_deferredTiles == null) return;
            using Stream inflate = KeptTiles(_deferredTiles);
            foreach (MaskBlock mask in MaskBlocks) {
                for (int v = 0; v < mask.Tiles.Length; v++) {
                    var tile = new byte[TileBytes];
                    ReadTile(inflate, tile);
                    mask.Tiles[v] = tile;
                }
            }
            _deferredTiles = null;
        }

        static void ReadTile(Stream source, byte[] tile) {
            for (int offset = 0; offset < tile.Length;) {
                int read = source.Read(tile, offset, tile.Length - offset);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
        }

        void ReadMasks(BinaryReader reader, bool defer) {
            Stream stream = reader.BaseStream;
            MaskBlocks = new MaskBlock[reader.ReadInt32()];
            using var payload = defer ? new MemoryStream() : null;
            byte[] scratch = defer ? new byte[TileBytes] : null;
            bool stored = false;
            using (Stream compressor = defer ? KeepTiles(payload) : null) {
                for (int m = 0; m < MaskBlocks.Length; m++) {
                    var mask = new MaskBlock { Block = reader.ReadInt32() };
                    mask.Lamps = ReadArray<ushort>(reader, MaskChannels);
                    mask.Constant = reader.ReadUInt32();
                    mask.Switches = ReadArray<int>(reader, reader.ReadInt32());
                    int variants = reader.ReadInt32();
                    if (variants < 0 || (long)variants * TileBytes > stream.Length - stream.Position)
                        throw new EndOfStreamException();
                    mask.Tiles = new byte[variants][];
                    for (int v = 0; v < variants; v++) {
                        if (defer) {
                            ReadTile(stream, scratch);
                            compressor.Write(scratch, 0, TileBytes);
                            stored = true;
                        } else {
                            mask.Tiles[v] = ReadArray<byte>(reader, TileBytes);
                        }
                    }
                    MaskBlocks[m] = mask;
                }
            }
            if (stored) _deferredTiles = payload.ToArray();
        }

        internal static BakedGiBake ReadForUpload(byte[] bytes, bool deferMaskTiles) {
            using Stream stream = Open(bytes);
            using var reader = new BinaryReader(stream, Encoding.UTF8);
            try {
                if (reader.ReadUInt32() != Magic) {
                    throw new InvalidDataException("This is not baked GI.");
                }
                int version = reader.ReadInt32();
                if (version != Version && version != 7) {
                    throw new InvalidDataException($"The baked GI is version {version}, this package reads {Version}: bake it again.");
                }
                var bake = new BakedGiBake { BuildHash = reader.ReadUInt64(), Width = reader.ReadInt32(), Height = reader.ReadInt32() };
                bake.ReceiverUv = new Vector2[reader.ReadInt32()][];
                for (int r = 0; r < bake.ReceiverUv.Length; r++) {
                    bake.ReceiverUv[r] = ReadArray<Vector2>(reader, reader.ReadInt32());
                }
                bake.AoPixels = ReadArray<uint>(reader, reader.ReadInt32());
                bake.AoBlocks = reader.ReadBytes(bake.AoPixels.Length * AoSide * AoSide);
                bake.RoomNames = new string[reader.ReadInt32()];
                for (int i = 0; i < bake.RoomNames.Length; i++) {
                    bake.RoomNames[i] = reader.ReadString();
                }
                bake.RoomOrigin = ReadVector3(reader);
                bake.RoomDims = new Vector3Int(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
                bake.RoomSpacing = reader.ReadSingle();
                bake.RoomVoxels = ReadArray<ushort>(reader, reader.ReadInt32());
                int areas = reader.ReadInt32();
                bake.RoomArea = ReadArray<float>(reader, areas);
                bake.RoomAlbedo = ReadArray<Vector3>(reader, areas);
                bake.BlockRooms = ReadArray<int>(reader, reader.ReadInt32());
                bake.MixedRooms = ReadArray<ushort>(reader, reader.ReadInt32());
                bake.SwitchNames = new string[reader.ReadInt32()];
                for (int i = 0; i < bake.SwitchNames.Length; i++) {
                    bake.SwitchNames[i] = reader.ReadString();
                }
                bake.Layers = new Layer[reader.ReadInt32()];
                for (int l = 0; l < bake.Layers.Length; l++) {
                    var layer = new Layer { Source = (Source)reader.ReadInt32(), Index = reader.ReadInt32() };
                    layer.Placement = new BakedGiPlacement {
                        Type = (UnityEngine.LightType)reader.ReadInt32(),
                        Position = ReadVector3(reader),
                        Forward = ReadVector3(reader),
                        Range = reader.ReadSingle(),
                        SpotAngle = reader.ReadSingle(),
                        InnerSpotAngle = reader.ReadSingle(),
                    };
                    layer.Strength = ReadVector3(reader);
                    bake.Layers[l] = layer;
                }
                bake.Parts = new Part[reader.ReadInt32()];
                for (int p = 0; p < bake.Parts.Length; p++) {
                    var part = new Part { Layer = reader.ReadInt32(), Room = reader.ReadInt32() };
                    part.Switches = ReadArray<int>(reader, reader.ReadInt32());
                    part.Blocks = ReadArray<int>(reader, reader.ReadInt32());
                    part.Pixels = new uint[part.VariantCount][];
                    part.SH = new Vector4[part.VariantCount][];
                    for (int v = 0; v < part.VariantCount; v++) {
                        part.Pixels[v] = ReadArray<uint>(reader, part.Blocks.Length * BlockPixels);
                        part.SH[v] = ReadArray<Vector4>(reader, 3);
                    }
                    bake.Parts[p] = part;
                }
                bake.MaskLamps = ReadArray<int>(reader, reader.ReadInt32());
                bake.ReadMasks(reader, deferMaskTiles);
                bake.MaskRooms = new MaskRoom[reader.ReadInt32()];
                for (int m = 0; m < bake.MaskRooms.Length; m++) {
                    var room = new MaskRoom { Lamp = reader.ReadInt32(), Room = reader.ReadInt32() };
                    room.Switches = ReadArray<int>(reader, reader.ReadInt32());
                    room.Values = ReadArray<byte>(reader, 1 << room.Switches.Length);
                    bake.MaskRooms[m] = room;
                }
                if (reader.BaseStream.Position < reader.BaseStream.Length) {
                    if (reader.ReadUInt32() != BakedGiLayout.Tag) throw new InvalidDataException("Unknown Baked GI layout.");
                    bake.Layout = BakedGiLayout.Read(reader, bake.RoomCount - 1);
                    if (bake.Layout.Portals.Length < bake.SwitchNames.Length) throw new InvalidDataException("Missing Baked GI switch endpoints.");
                    if (reader.BaseStream.Position < reader.BaseStream.Length)
                        throw new InvalidDataException("This bake embeds cut meshes. Bake again to move them into the player scene.");
                }
                if (stream is Unpacked unpacked && (unpacked.Position != unpacked.Length || unpacked.HoldsMore)) {
                    throw new InvalidDataException("The baked GI is not the length it says: bake it again.");
                }
                return bake;
            } catch (EndOfStreamException) {
                throw new InvalidDataException("The baked GI ends early: bake it again.");
            }
        }

        internal static void WriteArray<T>(BinaryWriter writer, T[] values) where T : unmanaged =>
            writer.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(values)));

        internal static T[] ReadArray<T>(BinaryReader reader, int count) where T : unmanaged {
            // No array is made for more than is left to read.
            if (count < 0 || (long)count * UnsafeUtility.SizeOf<T>() > reader.BaseStream.Length - reader.BaseStream.Position) {
                throw new EndOfStreamException();
            }
            var values = new T[count];
            Span<byte> bytes = MemoryMarshal.AsBytes(new Span<T>(values));
            for (int read = 0; read < bytes.Length;) {
                int got = reader.Read(bytes.Slice(read));
                if (got == 0) {
                    throw new EndOfStreamException();
                }
                read += got;
            }
            return values;
        }

        static void Write(BinaryWriter writer, Vector3 value) {
            writer.Write(value.x);
            writer.Write(value.y);
            writer.Write(value.z);
        }

        static Vector3 ReadVector3(BinaryReader reader) => new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
    }
}
