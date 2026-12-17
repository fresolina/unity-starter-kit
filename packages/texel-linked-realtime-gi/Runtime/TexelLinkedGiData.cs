using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// A volume's baked data, as the bake writes it into a <c>.bytes</c> asset and the runtime reads it: occlusion and
    /// materials, never light. A header, then the arrays in the order of the fields below, little-endian; the file holds
    /// that packed with deflate behind a header of its own (<see cref="Pack"/>). Mirrors the buffers of
    /// TexelLinkedGiUpdate.compute.
    /// </summary>
    sealed class TexelLinkedGiData {
        const uint Magic = 0x31474C54; // "TLG1"
        const int Version = 8;
        const uint PackedMagic = 0x5A474C54; // "TLGZ"
        const int PackedVersion = 1;
        const int PackedHeader = 16;
        // A packed file unpacks to at most this many times its size, or it is damaged.
        const long MaxExpansion = 64;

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
        /// <summary>
        /// Texels whose links are stored together, slot by slot, so that a wave of the gather reads neighbouring words; a
        /// block has as many slots as the texel in it with the most links (TEXEL_LINKED_GI_LINK_BLOCK).
        /// </summary>
        public const int LinkBlock = 64;
        /// <summary>Cells per side of a probe site's map of how far it sees, over the sphere (octahedral).</summary>
        public const int ProbeCells = 16;
        public const int ProbeDistanceWords = ProbeCells * ProbeCells / 4;
        /// <summary>Contact occlusion values per side of a light texture pixel (Docs/texel-linked-realtime-gi/design.md, Ambient occlusion).</summary>
        public const int AoSide = 4;
        /// <summary>Words of a pixel's block of AoSide x AoSide bytes.</summary>
        public const int AoBlockWords = AoSide * AoSide / 4;
        /// <summary>A block whose every value is at least this is open, and not kept.</summary>
        public const byte AoOpen = 250;

        public int TexelCount;
        /// <summary>
        /// Senders (Docs/texel-linked-realtime-gi/design.md, Senders: a pyramid per chart): the texels first, then each level
        /// of the pyramid in turn, each node its children's area-weighted mean. Links point at nodes.
        /// </summary>
        public int NodeCount;
        public int AtlasWidth;
        public int AtlasHeight;
        public int PaddingCount;
        /// <summary>Interior rooms (Docs/texel-linked-realtime-gi/design.md, Rooms and openings); the exterior is room RoomCount.</summary>
        public int RoomCount;
        /// <summary>Entries of <see cref="OpeningSky"/>.</summary>
        public int OpeningSkyCount;
        public int ProbeCount;
        /// <summary>Light texture pixels with contact occlusion: entries of <see cref="AoPixels"/>.</summary>
        public int AoCount;
        /// <summary>Vertices of <see cref="GiVertices"/>, three a triangle.</summary>
        public int GiVertexCount;
        /// <summary>Emission groups (TexelLinkedGiEmission), group 0 the texels in none: the top 16 bits of a texel's second emission word.</summary>
        public int EmissionGroupCount = 1;
        /// <summary>The lights the bake settled layers of (Mixed lights), in the order of the volume's list of them.</summary>
        public int BakedLightCount;
        /// <summary>Layers settled in the bake: entries of <see cref="BakedLayers"/>.</summary>
        public int BakedLayerCount;
        /// <summary>Per level of the pyramid, its first node, and <see cref="NodeCount"/> at the end; level 0 is the texels.</summary>
        public uint[] LevelFirst = Array.Empty<uint>();
        /// <summary>Per texel: its centroid (xyz) and its area in square metres (w).</summary>
        public Vector4[] TexelPositions = Array.Empty<Vector4>();
        /// <summary>Per texel: its normal (xyz).</summary>
        public Vector4[] TexelNormals = Array.Empty<Vector4>();
        /// <summary>Per texel: its albedo, rgb halves in two words (r | g &lt;&lt; 16, b).</summary>
        public uint[] TexelAlbedo = Array.Empty<uint>();
        /// <summary>Per texel: its emission, laid out as the albedo, with its emission group in the top 16 bits of the second word.</summary>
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
        /// <summary>Per block of <see cref="LinkBlock"/> texels, two words: its first link slot, and its slots.</summary>
        public uint[] LinkBlocks = Array.Empty<uint>();
        /// <summary>
        /// Link slots, two words each: the node, and its weight (unorm16, 0 for an empty slot) with the openings its rays
        /// crossed above it (first opening in bits 16-23, second in 24-31, 0xFF for none). Slot k of the texel at lane l of
        /// its block is at the block's first slot + k * <see cref="LinkBlock"/> + l.
        /// </summary>
        public uint[] Links = Array.Empty<uint>();
        /// <summary>
        /// Per node from <see cref="TexelCount"/> on, <see cref="ChildSlots"/> pairs of words: a child node and its share of
        /// the node's area (a float's bits), <see cref="NoNode"/> for an empty slot.
        /// </summary>
        public uint[] NodeChildren = Array.Empty<uint>();
        /// <summary>Per texel: its room, RoomCount for the exterior.</summary>
        public uint[] TexelRooms = Array.Empty<uint>();
        /// <summary>
        /// Per texel, how it lies against anything standing on its surface. Bits 0 to 8: the neighbouring texels on its own
        /// side, bit (dy + 1) * 3 + dx + 1 for the texel whose light texture pixel is (dx, dy) from its own; direct light
        /// landing on it is shared only with these. Bits 16 to 31: the parts of its pixel, 4 x 4 (x fastest), that lie on the
        /// other side or under something (a split or partly buried texel); direct light landing there goes to the texels
        /// across instead.
        /// </summary>
        public uint[] TexelSides = Array.Empty<uint>();
        /// <summary>
        /// Per room, then the exterior, its first texel, and the texel count at the end: the texels lie in order of room, so
        /// that a layer keeps its light per room in one block (Docs/texel-linked-realtime-gi/design.md, Layers).
        /// </summary>
        public uint[] RoomFirst = Array.Empty<uint>();
        /// <summary>
        /// Per room, then the exterior, <see cref="ReachWords"/> words: a bit per room its texels link to, which a light
        /// lighting it can bounce into.
        /// </summary>
        public uint[] RoomReach = Array.Empty<uint>();
        /// <summary>
        /// Per layer settled in the bake, <see cref="BakedLayerWords"/> words: its kind (TexelLinkedGiLayer.LayerKind), its
        /// source (a sky pattern, an emission group, or the light's place in the volume's list), its slots in
        /// <see cref="BakedLight"/>, then <see cref="ReachWords"/> words of a bit per room it is kept in.
        /// </summary>
        public uint[] BakedLayers = Array.Empty<uint>();
        /// <summary>Per baked layer, three vectors: its light's position and kind (w), its direction and range (w), its spot's outer and inner angles.</summary>
        public Vector4[] BakedPoses = Array.Empty<Vector4>();
        /// <summary>The baked layers' light, layer by layer, each room it is kept in in turn: per texel, rgb halves in two words.</summary>
        public uint[] BakedLight = Array.Empty<uint>();
        /// <summary>
        /// The sky a texel sees through openings, per texel and path, four words: the texel, the path (first | second
        /// &lt;&lt; 8), and its share and summed directions as four halves (as <see cref="TexelSky"/>).
        /// </summary>
        public uint[] OpeningSky = Array.Empty<uint>();
        /// <summary>Per padding or invalid pixel of the light texture, two words: the pixel (x | y &lt;&lt; 16) and the texel it copies.</summary>
        public uint[] Padding = Array.Empty<uint>();
        /// <summary>
        /// Per room and then the exterior, two words: a hash of what its part of the bake depends on (its receivers' and
        /// blockers' geometry, materials and placement, its openings, the bake's settings), to tell when the scene has moved on.
        /// </summary>
        public uint[] RoomHashes = Array.Empty<uint>();
        /// <summary>Per probe site (Docs/texel-linked-realtime-gi/design.md, Probes): its position (xyz) and room (w).</summary>
        public Vector4[] ProbePositions = Array.Empty<Vector4>();
        /// <summary>Per probe site, its sky as <see cref="TexelSky"/>, over the whole sphere.</summary>
        public uint[] ProbeSky = Array.Empty<uint>();
        /// <summary>Per probe site, two words: its first link and its link count.</summary>
        public uint[] ProbeLinkRanges = Array.Empty<uint>();
        /// <summary>
        /// Probe links, three words each: the node; its weight (unorm16) with its path above it, as <see cref="Links"/>; the
        /// mean of its rays' directions, octahedral in two 12-bit unorms, and its length (0 to 1) in the top 8 bits.
        /// </summary>
        public uint[] ProbeLinks = Array.Empty<uint>();
        /// <summary>Per probe site, <see cref="ProbeDistanceWords"/> words: how far it sees, a byte a cell (<see cref="EncodeDistance"/>).</summary>
        public uint[] ProbeDistances = Array.Empty<uint>();
        /// <summary>Per light texture pixel with contact occlusion: the pixel, x | y &lt;&lt; 16.</summary>
        public uint[] AoPixels = Array.Empty<uint>();
        /// <summary>
        /// Per entry of <see cref="AoPixels"/>, its <see cref="AoSide"/> x <see cref="AoSide"/> values, row by row, a byte each
        /// (255 open), in <see cref="AoBlockWords"/> words.
        /// </summary>
        public uint[] AoBlocks = Array.Empty<uint>();
        /// <summary>
        /// The static geometry as the runtime draws it from each light (Docs/texel-linked-realtime-gi/design.md, Direct light: drawn
        /// from each light), three vectors a vertex, three vertices a triangle: its position in the world (xyz), and 1 for a
        /// receiver, 0 for a blocker without texels (w); its place in the light texture, in pixels (xy); its triangle's
        /// geometric normal (xyz).
        /// </summary>
        public Vector4[] GiVertices = Array.Empty<Vector4>();

        /// <summary>The blocks as bytes, <see cref="AoSide"/> squared a pixel.</summary>
        public byte[] AoBytes() {
            var bytes = new byte[AoBlocks.Length * 4];
            Buffer.BlockCopy(AoBlocks, 0, bytes, 0, bytes.Length);
            return bytes;
        }

        /// <summary>Words of a bit per room, the exterior included.</summary>
        public static int ReachWords(int roomCount) => (roomCount + 1 + 31) / 32;

        /// <summary>Words per entry of <see cref="BakedLayers"/>.</summary>
        public int BakedLayerWords => 3 + ReachWords(RoomCount);

        /// <summary>
        /// Per room, then the exterior, its first texel, and the texel count at the end; from <see cref="RoomFirst"/>, or
        /// worked out from <see cref="TexelRooms"/>, which must then be in order of room.
        /// </summary>
        public int[] RoomRanges() {
            int rooms = RoomCount + 1;
            var first = new int[rooms + 1];
            if (RoomFirst.Length == rooms + 1) {
                for (int r = 0; r <= rooms; r++) {
                    first[r] = (int)RoomFirst[r];
                }
                return first;
            }
            int t = 0;
            for (int r = 0; r < rooms; r++) {
                first[r] = t;
                while (t < TexelCount && TexelRooms[t] == r) {
                    t++;
                }
            }
            first[rooms] = t;
            if (t != TexelCount) {
                throw new InvalidDataException("Baked Texel Linked GI data whose texels are not in order of room. Bake again.");
            }
            return first;
        }

        /// <summary>Whether any texel of an emission group glows.</summary>
        public bool Glows(int group) {
            for (int t = 0; t < TexelCount; t++) {
                if ((TexelEmission[t * 2 + 1] >> 16) == (uint)group && ((TexelEmission[t * 2] & 0x7FFF7FFFu) != 0u || (TexelEmission[t * 2 + 1] & 0x7FFFu) != 0u)) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>A layer the bake settled, as <see cref="BakedLayers"/> and <see cref="BakedPoses"/> hold it.</summary>
        public readonly struct BakedLayer {
            public readonly TexelLinkedGiLayer.LayerKind Kind;
            /// <summary>Its sky pattern, emission group, or light's place in the volume's list of baked lights.</summary>
            public readonly int Source;
            /// <summary>Its texels in <see cref="TexelLinkedGiData.BakedLight"/>: those of the rooms it is kept in.</summary>
            public readonly int Slots;
            public readonly bool[] Rooms;
            /// <summary>For a light's layer, the light as it was drawn, in white.</summary>
            public readonly TexelLinkedGiLights.Source Light;

            public BakedLayer(TexelLinkedGiLayer.LayerKind kind, int source, int slots, bool[] rooms, TexelLinkedGiLights.Source light) {
                Kind = kind;
                Source = source;
                Slots = slots;
                Rooms = rooms;
                Light = light;
            }
        }

        public BakedLayer Baked(int index) {
            int words = BakedLayerWords, at = index * words;
            var rooms = new bool[RoomCount + 1];
            for (int r = 0; r <= RoomCount; r++) {
                rooms[r] = (BakedLayers[at + 3 + r / 32] & (1u << (r % 32))) != 0u;
            }
            Vector4 a = BakedPoses[index * 3], b = BakedPoses[index * 3 + 1], c = BakedPoses[index * 3 + 2];
            var light = new TexelLinkedGiLights.Source {
                Kind = (TexelLinkedGiLights.Kind)Mathf.RoundToInt(a.w), Position = a, Forward = b, Range = b.w, SpotAngle = c.x,
                InnerSpotAngle = c.y, Colour = Color.white,
            };
            return new BakedLayer((TexelLinkedGiLayer.LayerKind)BakedLayers[at], (int)BakedLayers[at + 1], (int)BakedLayers[at + 2], rooms, light);
        }

        /// <summary>Adds a layer the bake settled, with its light per texel of its rooms, room by room.</summary>
        public void AddBaked(BakedLayer layer, uint[] light) {
            int words = BakedLayerWords;
            var entry = new uint[words];
            entry[0] = (uint)layer.Kind;
            entry[1] = (uint)layer.Source;
            entry[2] = (uint)(light.Length / 2);
            for (int r = 0; r <= RoomCount; r++) {
                if (layer.Rooms[r]) {
                    entry[3 + r / 32] |= 1u << (r % 32);
                }
            }
            TexelLinkedGiLights.Source s = layer.Light;
            BakedLayers = Concat(BakedLayers, entry);
            BakedPoses = Concat(BakedPoses, new[] {
                new Vector4(s.Position.x, s.Position.y, s.Position.z, (int)s.Kind), new Vector4(s.Forward.x, s.Forward.y, s.Forward.z, s.Range),
                new Vector4(s.SpotAngle, s.InnerSpotAngle, 0f, 0f),
            });
            BakedLight = Concat(BakedLight, light);
            BakedLayerCount++;
        }

        static T[] Concat<T>(T[] a, T[] b) {
            var all = new T[a.Length + b.Length];
            Array.Copy(a, all, a.Length);
            Array.Copy(b, 0, all, a.Length, b.Length);
            return all;
        }

        /// <summary>The levels of the pyramid, the texels' included.</summary>
        public int LevelCount => Mathf.Max(LevelFirst.Length - 1, 0);

        /// <summary>The link slots of the block holding a texel.</summary>
        public int LinkSlots(int texel) => (int)LinkBlocks[(texel / LinkBlock) * 2 + 1];

        /// <summary>A texel's link in a slot: false for an empty slot.</summary>
        public bool Link(int texel, int slot, out int node, out float weight, out int path) {
            int block = texel / LinkBlock;
            int at = ((int)LinkBlocks[block * 2] + slot * LinkBlock + texel % LinkBlock) * 2;
            uint word = Links[at + 1];
            node = (int)Links[at];
            weight = (word & 0xFFFFu) / 65535f;
            path = (int)(word >> 16);
            return (word & 0xFFFFu) != 0u;
        }

        /// <summary>A texel's links, for tests and tools.</summary>
        public IEnumerable<(int node, float weight, int path)> LinksOf(int texel) {
            for (int slot = 0; slot < LinkSlots(texel); slot++) {
                if (Link(texel, slot, out int node, out float weight, out int path)) {
                    yield return (node, weight, path);
                }
            }
        }

        /// <summary>A node's child in a slot and its share of the node's area: false for an empty slot or a texel.</summary>
        public bool Child(int node, int slot, out int child, out float share) {
            child = -1;
            share = 0f;
            if (node < TexelCount) {
                return false;
            }
            int at = ((node - TexelCount) * ChildSlots + slot) * 2;
            if (NodeChildren[at] == NoNode) {
                return false;
            }
            child = (int)NodeChildren[at];
            share = BitConverter.Int32BitsToSingle((int)NodeChildren[at + 1]);
            return true;
        }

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

        /// <summary>The data as the file holds it: <see cref="ToBytes"/> packed with deflate behind a header.</summary>
        public byte[] Pack() {
            byte[] data = ToBytes();
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) {
                writer.Write(PackedMagic);
                writer.Write(PackedVersion);
                writer.Write(data.Length);
                writer.Write(0);
            }
            using (var deflate = new DeflateStream(stream, System.IO.Compression.CompressionLevel.Optimal, true)) {
                deflate.Write(data, 0, data.Length);
            }
            byte[] packed = stream.ToArray();
            BitConverter.GetBytes(packed.Length - PackedHeader).CopyTo(packed, 12);
            return packed;
        }

        public byte[] ToBytes() {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream)) {
                writer.Write(Magic);
                writer.Write(Version);
                writer.Write(TexelCount);
                writer.Write(NodeCount);
                writer.Write(AtlasWidth);
                writer.Write(AtlasHeight);
                writer.Write(PaddingCount);
                writer.Write(RoomCount);
                writer.Write(OpeningSkyCount);
                writer.Write(ProbeCount);
                writer.Write(AoCount);
                writer.Write(GiVertexCount);
                writer.Write(EmissionGroupCount);
                writer.Write(BakedLightCount);
                writer.Write(BakedLayerCount);
                writer.Write(BakedLight.Length);
                writer.Write(LevelFirst.Length);
                writer.Write(Links.Length);
                writer.Write(ProbeLinks.Length);
                writer.Write(VisibilityCells);
                writer.Write(ChildSlots);
                writer.Write(LinkBlock);
                Write(writer, LevelFirst);
                Write(writer, TexelPositions);
                Write(writer, TexelNormals);
                Write(writer, TexelAlbedo);
                Write(writer, TexelEmission);
                Write(writer, TexelSky);
                Write(writer, TexelPixels);
                Write(writer, Visibility);
                Write(writer, LinkBlocks);
                Write(writer, Links);
                Write(writer, NodeChildren);
                Write(writer, TexelRooms);
                Write(writer, TexelSides);
                Write(writer, RoomFirst);
                Write(writer, RoomReach);
                Write(writer, OpeningSky);
                Write(writer, Padding);
                Write(writer, RoomHashes);
                Write(writer, ProbePositions);
                Write(writer, ProbeSky);
                Write(writer, ProbeLinkRanges);
                Write(writer, ProbeLinks);
                Write(writer, ProbeDistances);
                Write(writer, AoPixels);
                Write(writer, AoBlocks);
                Write(writer, GiVertices);
                Write(writer, BakedLayers);
                Write(writer, BakedPoses);
                Write(writer, BakedLight);
            }
            return stream.ToArray();
        }

        /// <summary>The data from a file's bytes, packed (<see cref="Pack"/>) or not; a damaged or cut off file is refused.</summary>
        public static TexelLinkedGiData FromBytes(byte[] bytes) {
            if (bytes.Length >= 4 && BitConverter.ToUInt32(bytes, 0) == PackedMagic) {
                bytes = Unpack(bytes);
            }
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
                AtlasWidth = reader.Int(),
                AtlasHeight = reader.Int(),
                PaddingCount = reader.Int(),
                RoomCount = reader.Int(),
                OpeningSkyCount = reader.Int(),
                ProbeCount = reader.Int(),
                AoCount = reader.Int(),
                GiVertexCount = reader.Int(),
                EmissionGroupCount = reader.Int(),
                BakedLightCount = reader.Int(),
                BakedLayerCount = reader.Int(),
            };
            int bakedLightWords = reader.Int();
            int levels = reader.Int(), linkWords = reader.Int(), probeLinkWords = reader.Int();
            if (reader.Int() != VisibilityCells || reader.Int() != ChildSlots || reader.Int() != LinkBlock) {
                throw new InvalidDataException("Baked Texel Linked GI data of another layout. Bake again.");
            }
            int texels = data.TexelCount;
            int blocks = (texels + LinkBlock - 1) / LinkBlock;
            data.LevelFirst = reader.UInts(levels);
            data.TexelPositions = reader.Vectors(texels);
            data.TexelNormals = reader.Vectors(texels);
            data.TexelAlbedo = reader.UInts(texels * 2);
            data.TexelEmission = reader.UInts(texels * 2);
            data.TexelSky = reader.UInts(texels * 2);
            data.TexelPixels = reader.UInts(texels);
            data.Visibility = reader.UInts(texels * VisibilityWordsPerTexel);
            data.LinkBlocks = reader.UInts(blocks * 2);
            data.Links = reader.UInts(linkWords);
            data.NodeChildren = reader.UInts(Mathf.Max(data.NodeCount - texels, 0) * ChildSlots * 2);
            data.TexelRooms = reader.UInts(texels);
            data.TexelSides = reader.UInts(texels);
            data.RoomFirst = reader.UInts(data.RoomCount + 2);
            data.RoomReach = reader.UInts((data.RoomCount + 1) * ReachWords(data.RoomCount));
            data.OpeningSky = reader.UInts(data.OpeningSkyCount * 4);
            data.Padding = reader.UInts(data.PaddingCount * 2);
            data.RoomHashes = reader.UInts((data.RoomCount + 1) * 2);
            data.ProbePositions = reader.Vectors(data.ProbeCount);
            data.ProbeSky = reader.UInts(data.ProbeCount * 2);
            data.ProbeLinkRanges = reader.UInts(data.ProbeCount * 2);
            data.ProbeLinks = reader.UInts(probeLinkWords);
            data.ProbeDistances = reader.UInts(data.ProbeCount * ProbeDistanceWords);
            data.AoPixels = reader.UInts(data.AoCount);
            data.AoBlocks = reader.UInts(data.AoCount * AoBlockWords);
            data.GiVertices = reader.Vectors(data.GiVertexCount * 3);
            data.BakedLayers = reader.UInts(data.BakedLayerCount * data.BakedLayerWords);
            data.BakedPoses = reader.Vectors(data.BakedLayerCount * 3);
            data.BakedLight = reader.UInts(bakedLightWords);
            reader.End();
            return data;
        }

        static byte[] Unpack(byte[] bytes) {
            if (bytes.Length < PackedHeader) {
                throw new InvalidDataException("Baked Texel Linked GI data is cut short. Bake again.");
            }
            int version = BitConverter.ToInt32(bytes, 4), length = BitConverter.ToInt32(bytes, 8), packed = BitConverter.ToInt32(bytes, 12);
            if (version != PackedVersion) {
                throw new InvalidDataException($"Baked Texel Linked GI data packed as version {version}, which this package does not read. Bake again.");
            }
            if (packed != bytes.Length - PackedHeader || length < 0 || length > (long)packed * MaxExpansion) {
                throw new InvalidDataException("Baked Texel Linked GI data is cut short or damaged. Bake again.");
            }
            var data = new byte[length];
            using var deflate = new DeflateStream(new MemoryStream(bytes, PackedHeader, packed, false), CompressionMode.Decompress);
            int read = 0;
            while (read < length) {
                int n = deflate.Read(data, read, length - read);
                if (n <= 0) {
                    throw new InvalidDataException("Baked Texel Linked GI data is cut short or damaged. Bake again.");
                }
                read += n;
            }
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
                if (_offset + 4 > _bytes.Length) {
                    throw new InvalidDataException("Baked Texel Linked GI data is cut short. Bake again.");
                }
                uint value = BitConverter.ToUInt32(_bytes, _offset);
                _offset += 4;
                return value;
            }

            public int Int() => (int)UInt();

            public uint[] UInts(int count) {
                if (count < 0) {
                    throw new InvalidDataException("Baked Texel Linked GI data is damaged. Bake again.");
                }
                var values = new uint[count];
                Take(values, count * 4L);
                return values;
            }

            public Vector4[] Vectors(int count) {
                if (count < 0) {
                    throw new InvalidDataException("Baked Texel Linked GI data is damaged. Bake again.");
                }
                var floats = new float[count * 4];
                Take(floats, count * 16L);
                var values = new Vector4[count];
                for (int i = 0; i < count; i++) {
                    values[i] = new Vector4(floats[i * 4], floats[i * 4 + 1], floats[i * 4 + 2], floats[i * 4 + 3]);
                }
                return values;
            }

            public void End() {
                if (_offset != _bytes.Length) {
                    throw new InvalidDataException("Baked Texel Linked GI data runs on past its end. Bake again.");
                }
            }

            void Take(Array destination, long byteCount) {
                if (_offset + byteCount > _bytes.Length) {
                    throw new InvalidDataException("Baked Texel Linked GI data is cut short. Bake again.");
                }
                Buffer.BlockCopy(_bytes, _offset, destination, 0, (int)byteCount);
                _offset += (int)byteCount;
            }
        }
    }
}
