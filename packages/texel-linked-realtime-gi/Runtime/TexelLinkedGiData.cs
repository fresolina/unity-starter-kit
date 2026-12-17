using System;
using System.IO;
using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// A volume's baked data, as the bake writes it into a <c>.bytes</c> asset and the runtime reads it: occlusion and
    /// materials, never light. A header, then the arrays in the order of the fields below, little-endian. Mirrors the
    /// buffers of TexelLinkedGiUpdate.compute.
    /// </summary>
    sealed class TexelLinkedGiData {
        const uint Magic = 0x31474C54; // "TLG1"
        const int Version = 4;

        /// <summary>Directions per side of a texel's visibility map (TEXEL_LINKED_GI_CELLS).</summary>
        public const int VisibilityCells = 16;
        public const int CellsPerTexel = VisibilityCells * VisibilityCells;
        /// <summary>A cell is 16 bits (nearest hit, sky share), two to a word.</summary>
        public const int VisibilityWordsPerTexel = CellsPerTexel / 2;
        /// <summary>Child slots per node above the texels: a node merges at most 2 x 2 blocks (TEXEL_LINKED_GI_CHILD_SLOTS).</summary>
        public const int ChildSlots = 4;
        /// <summary>Marks an empty child slot.</summary>
        public const uint NoNode = 0xFFFFFFFFu;
        /// <summary>A link's path when its rays crossed no opening.</summary>
        public const uint NoPath = 0xFFFFu;

        public int TexelCount;
        /// <summary>
        /// Senders (Docs/texel-linked-realtime-gi/design.md, Senders: a pyramid per chart): the texels first, then each level
        /// of the pyramid in turn, each node its children's area-weighted mean. Links point at nodes.
        /// </summary>
        public int NodeCount;
        public int LinksPerTexel;
        public int AtlasWidth;
        public int AtlasHeight;
        public int PaddingCount;
        /// <summary>Interior rooms (Docs/texel-linked-realtime-gi/design.md, Rooms and openings); the exterior is room RoomCount.</summary>
        public int RoomCount;
        /// <summary>Entries of <see cref="OpeningSky"/>.</summary>
        public int OpeningSkyCount;
        /// <summary>Per level of the pyramid, its first node, and <see cref="NodeCount"/> at the end; level 0 is the texels.</summary>
        public uint[] LevelFirst = Array.Empty<uint>();
        /// <summary>Per texel: its centroid (xyz) and its area in square metres (w).</summary>
        public Vector4[] TexelPositions = Array.Empty<Vector4>();
        /// <summary>Per texel: its normal (xyz).</summary>
        public Vector4[] TexelNormals = Array.Empty<Vector4>();
        /// <summary>Per texel: its albedo, rgb halves in two words (r | g &lt;&lt; 16, b).</summary>
        public uint[] TexelAlbedo = Array.Empty<uint>();
        /// <summary>Per texel: its emission, laid out as the albedo.</summary>
        public uint[] TexelEmission = Array.Empty<uint>();
        /// <summary>
        /// Per texel, four halves in two words: the share of its rays that escaped to the sky, and the sum of the escaped
        /// rays' directions divided by the number of rays (xyz). With the sky's SH L1 they give the sky light it receives.
        /// Escapes through openings are counted here too, as if every door were open, and listed in <see cref="OpeningSky"/>.
        /// </summary>
        public uint[] TexelSky = Array.Empty<uint>();
        /// <summary>Per texel: its pixel in the light texture, x | y &lt;&lt; 16.</summary>
        public uint[] TexelPixels = Array.Empty<uint>();
        /// <summary>
        /// Per texel, <see cref="VisibilityWordsPerTexel"/> words: its visibility map, a cell per direction (hemi-octahedral
        /// around its normal, <see cref="HemiOct"/>), each the nearest hit (low byte, <see cref="EncodeDistance"/>) and the
        /// share of its rays that reached the sky (high byte, 0-255).
        /// </summary>
        public uint[] Visibility = Array.Empty<uint>();
        /// <summary>
        /// Slot by slot: link k of texel p at k * TexelCount + p, the node (low 16 bits) and its weight (unorm16), a weight
        /// of 0 for an empty slot.
        /// </summary>
        public uint[] Links = Array.Empty<uint>();
        /// <summary>
        /// Slot by slot as <see cref="Links"/>: the openings the link's rays crossed, the first (low byte) and the second
        /// (high byte), 0xFF for none; <see cref="NoPath"/> for none at all.
        /// </summary>
        public uint[] LinkPaths = Array.Empty<uint>();
        /// <summary>
        /// Per node from <see cref="TexelCount"/> on, <see cref="ChildSlots"/> words: a child node (low 16 bits) and its share
        /// of the node's area (a half, high 16 bits), <see cref="NoNode"/> for an empty slot.
        /// </summary>
        public uint[] NodeChildren = Array.Empty<uint>();
        /// <summary>Per texel: its room, RoomCount for the exterior.</summary>
        public uint[] TexelRooms = Array.Empty<uint>();
        /// <summary>
        /// The sky a texel sees through openings, per texel and path, four words: the texel, the path (as
        /// <see cref="LinkPaths"/>), and its share and summed directions as four halves (as <see cref="TexelSky"/>).
        /// </summary>
        public uint[] OpeningSky = Array.Empty<uint>();
        /// <summary>Per padding or invalid pixel of the light texture, two words: the pixel (x | y &lt;&lt; 16) and the texel it copies.</summary>
        public uint[] Padding = Array.Empty<uint>();

        /// <summary>The levels of the pyramid, the texels' included.</summary>
        public int LevelCount => Mathf.Max(LevelFirst.Length - 1, 0);

        /// <summary>A distance in metres as the visibility map's byte: 16 steps per doubling of 1 + d, rounded down, so a
        /// decoded nearest hit is never farther than the real one. 255 means nothing was hit.</summary>
        public static byte EncodeDistance(float metres) {
            if (float.IsInfinity(metres)) {
                return 255;
            }
            return (byte)Mathf.Clamp(Mathf.FloorToInt(16f * Mathf.Log(1f + Mathf.Max(metres, 0f), 2f)), 0, 254);
        }

        public static float DecodeDistance(byte value) =>
            value == 255 ? float.PositiveInfinity : Mathf.Pow(2f, value / 16f) - 1f;

        public byte[] ToBytes() {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream)) {
                writer.Write(Magic);
                writer.Write(Version);
                writer.Write(TexelCount);
                writer.Write(NodeCount);
                writer.Write(LinksPerTexel);
                writer.Write(AtlasWidth);
                writer.Write(AtlasHeight);
                writer.Write(PaddingCount);
                writer.Write(RoomCount);
                writer.Write(OpeningSkyCount);
                writer.Write(LevelFirst.Length);
                writer.Write(VisibilityCells);
                writer.Write(ChildSlots);
                Write(writer, LevelFirst);
                Write(writer, TexelPositions);
                Write(writer, TexelNormals);
                Write(writer, TexelAlbedo);
                Write(writer, TexelEmission);
                Write(writer, TexelSky);
                Write(writer, TexelPixels);
                Write(writer, Visibility);
                Write(writer, Links);
                Write(writer, LinkPaths);
                Write(writer, NodeChildren);
                Write(writer, TexelRooms);
                Write(writer, OpeningSky);
                Write(writer, Padding);
            }
            return stream.ToArray();
        }

        public static TexelLinkedGiData FromBytes(byte[] bytes) {
            var reader = new Reader(bytes);
            if (reader.UInt() != Magic) {
                throw new InvalidDataException("Not baked Texel Linked GI data.");
            }
            int version = reader.Int();
            if (version != Version) {
                throw new InvalidDataException($"Baked Texel Linked GI data of version {version}; this package reads version {Version}. Bake again.");
            }
            var data = new TexelLinkedGiData {
                TexelCount = reader.Int(),
                NodeCount = reader.Int(),
                LinksPerTexel = reader.Int(),
                AtlasWidth = reader.Int(),
                AtlasHeight = reader.Int(),
                PaddingCount = reader.Int(),
                RoomCount = reader.Int(),
                OpeningSkyCount = reader.Int(),
            };
            int levels = reader.Int();
            if (reader.Int() != VisibilityCells || reader.Int() != ChildSlots) {
                throw new InvalidDataException("Baked Texel Linked GI data of another layout. Bake again.");
            }
            int texels = data.TexelCount;
            data.LevelFirst = reader.UInts(levels);
            data.TexelPositions = reader.Vectors(texels);
            data.TexelNormals = reader.Vectors(texels);
            data.TexelAlbedo = reader.UInts(texels * 2);
            data.TexelEmission = reader.UInts(texels * 2);
            data.TexelSky = reader.UInts(texels * 2);
            data.TexelPixels = reader.UInts(texels);
            data.Visibility = reader.UInts(texels * VisibilityWordsPerTexel);
            data.Links = reader.UInts(texels * data.LinksPerTexel);
            data.LinkPaths = reader.UInts(texels * data.LinksPerTexel);
            data.NodeChildren = reader.UInts(Mathf.Max(data.NodeCount - texels, 0) * ChildSlots);
            data.TexelRooms = reader.UInts(texels);
            data.OpeningSky = reader.UInts(data.OpeningSkyCount * 4);
            data.Padding = reader.UInts(data.PaddingCount * 2);
            return data;
        }

        static void Write(BinaryWriter writer, Vector4[] values) {
            foreach (Vector4 v in values) {
                writer.Write(v.x);
                writer.Write(v.y);
                writer.Write(v.z);
                writer.Write(v.w);
            }
        }

        static void Write(BinaryWriter writer, uint[] values) {
            var bytes = new byte[values.Length * 4];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            writer.Write(bytes);
        }

        sealed class Reader {
            readonly byte[] _bytes;
            int _offset;

            public Reader(byte[] bytes) {
                _bytes = bytes;
            }

            public uint UInt() {
                uint value = BitConverter.ToUInt32(_bytes, _offset);
                _offset += 4;
                return value;
            }

            public int Int() => (int)UInt();

            public uint[] UInts(int count) {
                var values = new uint[count];
                Take(values, count * 4);
                return values;
            }

            public Vector4[] Vectors(int count) {
                var floats = new float[count * 4];
                Take(floats, count * 16);
                var values = new Vector4[count];
                for (int i = 0; i < count; i++) {
                    values[i] = new Vector4(floats[i * 4], floats[i * 4 + 1], floats[i * 4 + 2], floats[i * 4 + 3]);
                }
                return values;
            }

            void Take(Array destination, int byteCount) {
                if (_offset + byteCount > _bytes.Length) {
                    throw new InvalidDataException("Baked Texel Linked GI data is cut short. Bake again.");
                }
                Buffer.BlockCopy(_bytes, _offset, destination, 0, byteCount);
                _offset += byteCount;
            }
        }
    }
}
