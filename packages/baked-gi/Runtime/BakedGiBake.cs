using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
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
        const int Version = 7;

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
        public MaskBlock[] MaskBlocks = Array.Empty<MaskBlock>();
        public MaskRoom[] MaskRooms = Array.Empty<MaskRoom>();

        public int RoomCount => RoomNames.Length;
        internal BakedGiLayout Layout;
        internal BakedGiRenderMesh[] RenderMeshes = Array.Empty<BakedGiRenderMesh>();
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
        public static ulong Hash(byte[] bytes) {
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
                if (RenderMeshes.Length > 0) BakedGiRenderMesh.Write(writer, RenderMeshes);
            }
            return stream.ToArray();
        }

        /// <summary>Reads a bake written by <see cref="ToBytes"/>; throws <see cref="InvalidDataException"/> if it is not one.</summary>
        public static BakedGiBake FromBytes(byte[] bytes) {
            using var reader = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
            try {
                if (reader.ReadUInt32() != Magic) {
                    throw new InvalidDataException("This is not baked GI.");
                }
                int version = reader.ReadInt32();
                if (version != Version) {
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
                bake.MaskBlocks = new MaskBlock[reader.ReadInt32()];
                for (int m = 0; m < bake.MaskBlocks.Length; m++) {
                    var mask = new MaskBlock { Block = reader.ReadInt32() };
                    mask.Lamps = ReadArray<ushort>(reader, MaskChannels);
                    mask.Constant = reader.ReadUInt32();
                    mask.Switches = ReadArray<int>(reader, reader.ReadInt32());
                    mask.Tiles = new byte[reader.ReadInt32()][];
                    for (int v = 0; v < mask.Tiles.Length; v++) {
                        mask.Tiles[v] = ReadArray<byte>(reader, MaskTileSide * MaskTileSide * MaskChannels);
                    }
                    bake.MaskBlocks[m] = mask;
                }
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
                    if (reader.BaseStream.Position < reader.BaseStream.Length) {
                        if (reader.ReadUInt32() != BakedGiRenderMesh.Tag) throw new InvalidDataException("Unknown Baked GI topology.");
                        bake.RenderMeshes = BakedGiRenderMesh.Read(reader, bake.ReceiverUv);
                    }
                }
                return bake;
            } catch (EndOfStreamException) {
                throw new InvalidDataException("The baked GI ends early: bake it again.");
            }
        }

        internal static void WriteArray<T>(BinaryWriter writer, T[] values) where T : unmanaged =>
            writer.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(values)));

        internal static T[] ReadArray<T>(BinaryReader reader, int count) where T : unmanaged {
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
