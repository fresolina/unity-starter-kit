using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.TexelLinkedGi {
    // What a shut door's leaf gives back (Docs/texel-linked-realtime-gi/design.md, Rooms and openings): a link that crossed a door reads, as
    // the door closes, the mean light of its own texel's room times the leaf's albedo instead of what lies beyond; outdoors, that of the wall round
    // the doorway (TexelLinkedGiDoorLight.cs).
    sealed partial class TexelLinkedGiRuntime {
        /// <summary>A door's leaf: the rooms on its two sides, and its albedo, linear; black sends nothing. And its doorway.</summary>
        public struct Leaf {
            public Vector2Int Rooms;
            public Vector3 Albedo;
            public TexelLinkedGiDoorway Doorway;
        }

        // Entries a room in the doorways' table: an opening each, and the last for no opening. CSRoomLight writes one a thread.
        const int Doorways = MaxOpenings + 1;
        // Gathers after which a leaf's light is worked out again at the latest.
        const int LeafInterval = 4;

        readonly Vector3[] _leafAlbedo = new Vector3[MaxOpenings];
        GraphicsBuffer _leaves;
        GraphicsBuffer _doorways;
        // The gathers there had been when the rooms' light was last worked out.
        int _summedAfter;

        void CreateLeaves(Leaf[] leaves) {
            // Per opening, its leaf's albedo as a float's bits each, and the rooms on its sides in 16 bits each.
            var packed = new uint[MaxOpenings * 4];
            for (int i = 0; i < leaves.Length && i < MaxOpenings; i++) {
                _leafAlbedo[i] = leaves[i].Albedo;
                for (int c = 0; c < 3; c++) {
                    packed[i * 4 + c] = (uint)BitConverter.SingleToInt32Bits(leaves[i].Albedo[c]);
                }
                packed[i * 4 + 3] = (uint)leaves[i].Rooms.x | ((uint)leaves[i].Rooms.y << 16);
            }
            _leaves = Buffer(packed, 16);
            _doorways = Buffer(new Vector4[_rooms * Doorways], 16);
        }

        // Whether a leaf sends light now: a door with a leaf that is not wide open.
        bool LeavesSend() {
            for (int i = 0; i < MaxOpenings; i++) {
                if (_openness[i] < 1f && _leafAlbedo[i] != Vector3.zero) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// The bake's links and blocks, with one link more per texel and door through which it sees the sky: the sky is no node,
        /// so without one no link reads that door's leaf. It points at <paramref name="darkNode"/>, which sends nothing, as
        /// the sky itself is read apart.
        /// </summary>
        static (uint[] links, uint[] blocks) LinksWithSkyDoors(TexelLinkedGiData data, Leaf[] leaves, int darkNode) {
            const int lanes = TexelLinkedGiData.LinkBlock;
            var added = new Dictionary<int, List<(int opening, float share)>>();
            for (int e = 0; e < data.OpeningSkyCount; e++) {
                int texel = (int)data.OpeningSky[e * 4], first = (int)(data.OpeningSky[e * 4 + 1] & 0xFFu);
                float share = Mathf.HalfToFloat((ushort)(data.OpeningSky[e * 4 + 2] & 0xFFFFu));
                if (first >= leaves.Length || leaves[first].Albedo == Vector3.zero || share <= 0f) {
                    continue;
                }
                if (!added.TryGetValue(texel, out List<(int opening, float share)> doors)) {
                    added.Add(texel, doors = new List<(int, float)>());
                }
                int known = doors.FindIndex(d => d.opening == first);
                if (known < 0) {
                    doors.Add((first, share));
                } else {
                    doors[known] = (first, doors[known].share + share);
                }
            }
            if (added.Count == 0) {
                return (data.Links, data.LinkBlocks);
            }
            var links = new List<uint>(data.Links.Length);
            var blocks = new uint[data.LinkBlocks.Length];
            for (int block = 0; block < blocks.Length / 2; block++) {
                int first = (int)data.LinkBlocks[block * 2], slots = (int)data.LinkBlocks[block * 2 + 1], start = links.Count;
                for (int i = 0; i < slots * lanes * 2; i++) {
                    links.Add(data.Links[first * 2 + i]);
                }
                for (int lane = 0; lane < lanes; lane++) {
                    if (!added.TryGetValue(block * lanes + lane, out List<(int opening, float share)> doors)) {
                        continue;
                    }
                    int slot = 0;
                    foreach ((int opening, float share) in doors) {
                        // Its next empty slot, or one more for the whole block.
                        while (slot < slots && (links[start + (slot * lanes + lane) * 2 + 1] & 0xFFFFu) != 0u) {
                            slot++;
                        }
                        if (slot == slots) {
                            for (int i = 0; i < lanes * 2; i++) {
                                links.Add(0u);
                            }
                            slots++;
                        }
                        int at = start + (slot * lanes + lane) * 2;
                        links[at] = (uint)darkNode;
                        links[at + 1] = (uint)Mathf.Clamp(Mathf.RoundToInt(share * 65535f), 1, 65535) | ((uint)opening << 16) | 0xFF000000u;
                        slot++;
                    }
                }
                blocks[block * 2] = (uint)(start / 2);
                blocks[block * 2 + 1] = (uint)slots;
            }
            return (links.ToArray(), blocks);
        }
    }
}
