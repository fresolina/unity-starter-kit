using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace Acurati.BakedGi {
    /// <summary>
    /// Everything a volume needs at runtime (Docs/baked-gi/design.md, Baked data), and nothing it needs only to bake: the
    /// light texture's size, each receiver's UV1 in it, contact occlusion, the rooms, and the baked layers, each a light
    /// texture at unit strength with its rooms' probes, in every state of the switches it depends on. Written by the Editor
    /// into a <c>.bakedgi.bytes</c> asset, little-endian.
    /// </summary>
    sealed class BakedGiBake {
        const uint Magic = 0x4B474B42; // "BKGK"
        const int Version = 1;

        /// <summary>The most rooms, the exterior included, and the most switches a bake holds.</summary>
        public const int MaxRooms = 33;
        public const int MaxSwitches = 4;
        /// <summary>Contact occlusion's values per light texture pixel and axis.</summary>
        public const int AoSide = 4;

        public enum Source { Emission = 0, Sky = 1, Light = 2 }

        public sealed class Layer {
            public Source Source;
            /// <summary>The sky's pattern (0 to 3: the patterns 1, 1 + x, 1 + y and 1 + z), or a light's index in the volume's baked lights.</summary>
            public int Index;
            /// <summary>A light's placement when it was baked.</summary>
            public BakedGiPlacement Placement;
            /// <summary>A bit per switch whose state changes this layer. It is baked once for each combination of those.</summary>
            public uint SwitchMask;
            /// <summary>Per variant, the light texture's pixels, R11G11B10, row by row. Variant bit k is the k-th set bit of <see cref="SwitchMask"/>: 1 open.</summary>
            public uint[][] Images = Array.Empty<uint[]>();
            /// <summary>Per variant, the rooms' probes: per room three float4, SH L1 (xyz) and L0 (w) per colour.</summary>
            public Vector4[][] RoomSH = Array.Empty<Vector4[]>();

            public int VariantCount => 1 << BitCount(SwitchMask);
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
        public byte[] RoomVoxels = Array.Empty<byte>();
        public const byte NoRoom = 255;
        public string[] SwitchNames = Array.Empty<string>();
        public Layer[] Layers = Array.Empty<Layer>();

        public int RoomCount => RoomNames.Length;

        /// <summary>The room holding a point, or -1 where the grid knows none (in a wall, in a doorway, outside it).</summary>
        public int RoomAt(Vector3 point) {
            if (RoomVoxels.Length == 0) {
                return -1;
            }
            Vector3 g = (point - RoomOrigin) / RoomSpacing;
            int x = Mathf.FloorToInt(g.x), y = Mathf.FloorToInt(g.y), z = Mathf.FloorToInt(g.z);
            if (x < 0 || y < 0 || z < 0 || x >= RoomDims.x || y >= RoomDims.y || z >= RoomDims.z) {
                return -1;
            }
            byte room = RoomVoxels[x + RoomDims.x * (y + RoomDims.y * z)];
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

        public static int BitCount(uint mask) {
            int count = 0;
            for (; mask != 0u; mask &= mask - 1u) {
                count++;
            }
            return count;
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
                    foreach (Vector2 uv in uvs) {
                        writer.Write(uv.x);
                        writer.Write(uv.y);
                    }
                }
                writer.Write(AoPixels.Length);
                foreach (uint pixel in AoPixels) {
                    writer.Write(pixel);
                }
                writer.Write(AoBlocks);
                writer.Write(RoomNames.Length);
                foreach (string name in RoomNames) {
                    writer.Write(name);
                }
                writer.Write(RoomOrigin.x); writer.Write(RoomOrigin.y); writer.Write(RoomOrigin.z);
                writer.Write(RoomDims.x); writer.Write(RoomDims.y); writer.Write(RoomDims.z);
                writer.Write(RoomSpacing);
                writer.Write(RoomVoxels.Length);
                writer.Write(RoomVoxels);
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
                    writer.Write(layer.SwitchMask);
                    for (int v = 0; v < layer.VariantCount; v++) {
                        foreach (uint word in layer.Images[v]) {
                            writer.Write(word);
                        }
                        foreach (Vector4 value in layer.RoomSH[v]) {
                            writer.Write(value.x); writer.Write(value.y); writer.Write(value.z); writer.Write(value.w);
                        }
                    }
                }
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
                    var uvs = new Vector2[reader.ReadInt32()];
                    for (int i = 0; i < uvs.Length; i++) {
                        uvs[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                    }
                    bake.ReceiverUv[r] = uvs;
                }
                bake.AoPixels = new uint[reader.ReadInt32()];
                for (int i = 0; i < bake.AoPixels.Length; i++) {
                    bake.AoPixels[i] = reader.ReadUInt32();
                }
                bake.AoBlocks = reader.ReadBytes(bake.AoPixels.Length * AoSide * AoSide);
                bake.RoomNames = new string[reader.ReadInt32()];
                for (int i = 0; i < bake.RoomNames.Length; i++) {
                    bake.RoomNames[i] = reader.ReadString();
                }
                bake.RoomOrigin = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                bake.RoomDims = new Vector3Int(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
                bake.RoomSpacing = reader.ReadSingle();
                bake.RoomVoxels = reader.ReadBytes(reader.ReadInt32());
                bake.SwitchNames = new string[reader.ReadInt32()];
                for (int i = 0; i < bake.SwitchNames.Length; i++) {
                    bake.SwitchNames[i] = reader.ReadString();
                }
                bake.Layers = new Layer[reader.ReadInt32()];
                int pixels = bake.Width * bake.Height;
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
                    layer.SwitchMask = reader.ReadUInt32();
                    layer.Images = new uint[layer.VariantCount][];
                    layer.RoomSH = new Vector4[layer.VariantCount][];
                    for (int v = 0; v < layer.VariantCount; v++) {
                        var image = new uint[pixels];
                        for (int i = 0; i < pixels; i++) {
                            image[i] = reader.ReadUInt32();
                        }
                        layer.Images[v] = image;
                        var sh = new Vector4[bake.RoomCount * 3];
                        for (int i = 0; i < sh.Length; i++) {
                            sh[i] = new Vector4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        }
                        layer.RoomSH[v] = sh;
                    }
                    bake.Layers[l] = layer;
                }
                return bake;
            } catch (EndOfStreamException) {
                throw new InvalidDataException("The baked GI ends early: bake it again.");
            }
        }

        static void Write(BinaryWriter writer, Vector3 value) {
            writer.Write(value.x);
            writer.Write(value.y);
            writer.Write(value.z);
        }

        static Vector3 ReadVector3(BinaryReader reader) => new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
    }
}
