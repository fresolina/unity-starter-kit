using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace Acurati.BakedGi {
    /// <summary>
    /// A prototype of room-local storage (Docs/baked-gi/design.md, Room chunks): a bake split into an index, which stays
    /// resident, and a chunk per room with its light, probes and masks. The atlases stay shared: a chunk names its blocks by
    /// ID, and the index says where each lies. Nothing loads it yet; <see cref="BakedGiBake"/> is what the volume reads.
    /// A room's ID follows from where it stands, a chart's from its geometry, and a block's from the charts in it and where
    /// they lie, so none of them follow the order rooms or charts are listed in.
    /// </summary>
    sealed class BakedGiChunks {
        const ulong ExteriorId = 1ul;

        /// <summary>A chart's rect in the light texture, its gutter included, and the ID of its geometry.</summary>
        internal struct Chart {
            public ulong Id;
            public RectInt Rect;
        }

        /// <summary>The bake without its parts and masks, and the directory below. It stays resident.</summary>
        internal byte[] Index { get; private set; }
        /// <summary>Per room of the bake, the exterior last: its chunk's ID.</summary>
        internal ulong[] RoomIds;
        /// <summary>Per block of the light texture that a chunk names: its ID.</summary>
        internal readonly Dictionary<int, ulong> BlockIds = new();
        /// <summary>
        /// The chunks of mask blocks that several rooms' pixels share, one per set of rooms: a chunk's ID, and the IDs of the
        /// rooms any of which needs it.
        /// </summary>
        internal readonly SortedDictionary<ulong, ulong[]> Shared = new();
        internal readonly SortedDictionary<ulong, byte[]> Chunks = new();

        internal static BakedGiChunks Split(BakedGiBake bake, IReadOnlyList<Chart> charts) {
            var chunks = new BakedGiChunks { RoomIds = Enumerable.Range(0, bake.RoomCount).Select(r => RoomId(bake, r)).ToArray() };
            if (chunks.RoomIds.Distinct().Count() != bake.RoomCount) {
                throw new InvalidOperationException("Two rooms share a chunk ID: rooms without a layout need names of their own.");
            }
            foreach (int block in bake.Parts.SelectMany(p => p.Blocks).Concat(bake.MaskBlocks.Select(m => m.Block)).Distinct()) {
                chunks.BlockIds[block] = BlockId(bake, block, charts);
            }
            var owner = bake.MaskBlocks.ToLookup(m => chunks.ChunkOf(bake, m.Block));
            foreach (ulong id in chunks.RoomIds.Concat(chunks.Shared.Keys)) {
                int room = Array.IndexOf(chunks.RoomIds, id);
                BakedGiBake.Part[] parts = bake.Parts.Where(p => p.Room == room).OrderBy(p => p.Layer).ToArray();
                BakedGiBake.MaskRoom[] maskRooms = bake.MaskRooms.Where(m => m.Room == room).OrderBy(m => m.Lamp).ToArray();
                BakedGiBake.MaskBlock[] masks = owner[id].OrderBy(m => chunks.BlockIds[m.Block]).ToArray();
                if (parts.Length + maskRooms.Length + masks.Length > 0) {
                    chunks.Chunks.Add(id, chunks.Write(parts, masks, maskRooms));
                }
            }
            chunks.Index = chunks.WriteIndex(bake);
            return Open(chunks.Index, chunks.Chunks);
        }

        /// <summary>The reader's side: the directory from an index, over the chunks at hand.</summary>
        internal static BakedGiChunks Open(byte[] index, IEnumerable<KeyValuePair<ulong, byte[]>> stored) {
            var chunks = new BakedGiChunks { Index = index };
            using var reader = new BinaryReader(new MemoryStream(index), Encoding.UTF8);
            reader.ReadBytes(reader.ReadInt32());
            chunks.RoomIds = ReadCounted<ulong>(reader);
            for (int b = reader.ReadInt32(); b > 0; b--) {
                chunks.BlockIds.Add(reader.ReadInt32(), reader.ReadUInt64());
            }
            for (int s = reader.ReadInt32(); s > 0; s--) {
                chunks.Shared.Add(reader.ReadUInt64(), ReadCounted<ulong>(reader));
            }
            foreach (KeyValuePair<ulong, byte[]> chunk in stored) {
                chunks.Chunks.Add(chunk.Key, chunk.Value);
            }
            return chunks;
        }

        /// <summary>A bake holding the chunks of the rooms <paramref name="resident"/>, and those shared with them.</summary>
        internal BakedGiBake Join(IReadOnlyCollection<ulong> resident) {
            using var index = new BinaryReader(new MemoryStream(Index), Encoding.UTF8);
            BakedGiBake bake = BakedGiBake.FromBytes(index.ReadBytes(index.ReadInt32()));
            Dictionary<ulong, int> blocks = BlockIds.ToDictionary(b => b.Value, b => b.Key);
            var parts = new List<BakedGiBake.Part>();
            var masks = new List<BakedGiBake.MaskBlock>();
            var maskRooms = new List<BakedGiBake.MaskRoom>();
            foreach (ulong id in resident.Concat(Shared.Where(s => s.Value.Any(resident.Contains)).Select(s => s.Key))) {
                if (Chunks.TryGetValue(id, out byte[] bytes)) {
                    Read(bytes, Array.IndexOf(RoomIds, id), blocks, parts, masks, maskRooms);
                }
            }
            bake.Parts = parts.OrderBy(p => p.Layer).ThenBy(p => p.Room).ToArray();
            bake.MaskBlocks = masks.OrderBy(m => m.Block).ToArray();
            bake.MaskRooms = maskRooms.OrderBy(m => m.Lamp).ThenBy(m => m.Room).ToArray();
            return bake;
        }

        // The room whose pixels the block holds; the exterior's beside one room's counts as that room's, as it is always
        // there to be seen. Of several rooms: a chunk of that set of rooms.
        ulong ChunkOf(BakedGiBake bake, int block) {
            int first = bake.BlockRooms[block];
            if (first >= 0) return RoomIds[first];
            int exterior = bake.RoomCount - 1;
            ulong[] rooms = Enumerable.Range((-1 - first) * BakedGiBake.BlockPixels, BakedGiBake.BlockPixels)
                .Select(i => (int)bake.MixedRooms[i]).Where(r => r < exterior).Distinct().Select(r => RoomIds[r])
                .OrderBy(id => id).ToArray();
            if (rooms.Length < 2) return rooms.Length == 0 ? RoomIds[exterior] : rooms[0];
            ulong chunk = BakedGiBake.Hash(Encoding.UTF8.GetBytes(string.Join(" ", rooms)));
            Shared[chunk] = rooms;
            return chunk;
        }

        byte[] WriteIndex(BakedGiBake bake) {
            BakedGiBake.Part[] parts = bake.Parts;
            BakedGiBake.MaskBlock[] masks = bake.MaskBlocks;
            BakedGiBake.MaskRoom[] maskRooms = bake.MaskRooms;
            (bake.Parts, bake.MaskBlocks, bake.MaskRooms) =
                (Array.Empty<BakedGiBake.Part>(), Array.Empty<BakedGiBake.MaskBlock>(), Array.Empty<BakedGiBake.MaskRoom>());
            byte[] rest = bake.ToBytes();
            (bake.Parts, bake.MaskBlocks, bake.MaskRooms) = (parts, masks, maskRooms);

            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.UTF8)) {
                writer.Write(rest.Length);
                writer.Write(rest);
                WriteCounted(writer, RoomIds);
                writer.Write(BlockIds.Count);
                foreach (KeyValuePair<int, ulong> block in BlockIds.OrderBy(b => b.Key)) {
                    writer.Write(block.Key);
                    writer.Write(block.Value);
                }
                writer.Write(Shared.Count);
                foreach (KeyValuePair<ulong, ulong[]> shared in Shared) {
                    writer.Write(shared.Key);
                    WriteCounted(writer, shared.Value);
                }
            }
            return stream.ToArray();
        }

        // A block is written by its ID, and a part keeps its blocks in the bake's order, which follows the records: a chunk's
        // bytes hold nothing of where the atlas puts them.
        byte[] Write(BakedGiBake.Part[] parts, BakedGiBake.MaskBlock[] masks, BakedGiBake.MaskRoom[] maskRooms) {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.UTF8)) {
                writer.Write(parts.Length);
                foreach (BakedGiBake.Part part in parts) {
                    writer.Write(part.Layer);
                    WriteCounted(writer, part.Switches);
                    WriteCounted(writer, part.Blocks.Select(b => BlockIds[b]).ToArray());
                    for (int v = 0; v < part.VariantCount; v++) {
                        BakedGiBake.WriteArray(writer, part.Pixels[v]);
                        BakedGiBake.WriteArray(writer, part.SH[v]);
                    }
                }
                writer.Write(masks.Length);
                foreach (BakedGiBake.MaskBlock mask in masks) {
                    writer.Write(BlockIds[mask.Block]);
                    BakedGiBake.WriteArray(writer, mask.Lamps);
                    writer.Write(mask.Constant);
                    WriteCounted(writer, mask.Switches);
                    writer.Write(mask.Tiles.Length);
                    foreach (byte[] tile in mask.Tiles) {
                        writer.Write(tile);
                    }
                }
                writer.Write(maskRooms.Length);
                foreach (BakedGiBake.MaskRoom room in maskRooms) {
                    writer.Write(room.Lamp);
                    WriteCounted(writer, room.Switches);
                    writer.Write(room.Values);
                }
            }
            return stream.ToArray();
        }

        static void Read(byte[] bytes, int room, Dictionary<ulong, int> blocks, List<BakedGiBake.Part> parts,
                List<BakedGiBake.MaskBlock> masks, List<BakedGiBake.MaskRoom> maskRooms) {
            using var reader = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
            for (int p = reader.ReadInt32(); p > 0; p--) {
                var part = new BakedGiBake.Part { Layer = reader.ReadInt32(), Room = room, Switches = ReadCounted<int>(reader) };
                part.Blocks = ReadCounted<ulong>(reader).Select(id => blocks[id]).ToArray();
                part.Pixels = new uint[part.VariantCount][];
                part.SH = new Vector4[part.VariantCount][];
                for(int v = 0; v < part.VariantCount; v++) {
                    part.Pixels[v] = BakedGiBake.ReadArray<uint>(reader, part.Blocks.Length * BakedGiBake.BlockPixels);
                    part.SH[v] = BakedGiBake.ReadArray<Vector4>(reader, 3);
                }
                parts.Add(part);
            }
            for (int m = reader.ReadInt32(); m > 0; m--) {
                var mask = new BakedGiBake.MaskBlock { Block = blocks[reader.ReadUInt64()] };
                mask.Lamps = BakedGiBake.ReadArray<ushort>(reader, BakedGiBake.MaskChannels);
                mask.Constant = reader.ReadUInt32();
                mask.Switches = ReadCounted<int>(reader);
                mask.Tiles = new byte[reader.ReadInt32()][];
                for (int v = 0; v < mask.Tiles.Length; v++) {
                    mask.Tiles[v] = reader.ReadBytes(BakedGiBake.MaskTileSide * BakedGiBake.MaskTileSide * BakedGiBake.MaskChannels);
                }
                masks.Add(mask);
            }
            for (int m = reader.ReadInt32(); m > 0; m--) {
                var seen = new BakedGiBake.MaskRoom { Lamp = reader.ReadInt32(), Room = room, Switches = ReadCounted<int>(reader) };
                seen.Values = reader.ReadBytes(1 << seen.Switches.Length);
                maskRooms.Add(seen);
            }
        }

        // Its boxes to the millimetre; without a layout, its name. The exterior is one of its own.
        static ulong RoomId(BakedGiBake bake, int room) {
            if (room == bake.RoomCount - 1) {
                return ExteriorId;
            }
            string key = bake.Layout == null
                ? bake.RoomNames[room]
                : string.Join(";", bake.Layout.Boxes.Where(b => b.Room == room)
                    .Select(b => $"{Millimetres(b.Bounds.min)} {Millimetres(b.Bounds.max)}").OrderBy(s => s, StringComparer.Ordinal));
            return BakedGiBake.Hash(Encoding.UTF8.GetBytes(key));
        }

        static Vector3Int Millimetres(Vector3 v) => Vector3Int.RoundToInt(v * 1000f);

        // The charts that reach into the block, each with where the block lies from it. A block no chart reaches is named
        // by its place.
        static ulong BlockId(BakedGiBake bake, int block, IReadOnlyList<Chart> charts) {
            var area = new RectInt(block % bake.BlocksWide * BakedGiBake.BlockSide, block / bake.BlocksWide * BakedGiBake.BlockSide,
                BakedGiBake.BlockSide, BakedGiBake.BlockSide);
            string key = string.Join(";", charts.Where(c => c.Rect.Overlaps(area))
                .Select(c => $"{c.Id} {area.x - c.Rect.x} {area.y - c.Rect.y}").OrderBy(s => s, StringComparer.Ordinal));
            return BakedGiBake.Hash(Encoding.UTF8.GetBytes(key.Length > 0 ? key : $"at {block}"));
        }

        static void WriteCounted<T>(BinaryWriter writer, T[] values) where T : unmanaged {
            writer.Write(values.Length);
            BakedGiBake.WriteArray(writer, values);
        }

        static T[] ReadCounted<T>(BinaryReader reader) where T : unmanaged => BakedGiBake.ReadArray<T>(reader, reader.ReadInt32());
    }
}
