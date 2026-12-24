using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    // What lights a door's leaf (Docs/texel-linked-realtime-gi/design.md, Rooms and openings): the bounce light on the wall round its doorway, on each
    // of its two sides. The mean of a whole room is no measure of it: outdoors that is the open ground's, under the whole sky. There the leaf sends back
    // the wall's light too, and not the mean's as in a room (TexelLinkedGiLeaves.cs).
    sealed partial class TexelLinkedGiRuntime {
        // How far from the doorway's edge the wall is looked at, in metres: the exterior's texels are a metre.
        const float BesideDoor = 1f;
        // How far a texel may lie before the wall's face, for a wall of logs, and behind it, where the shut leaf hides it; and how nearly it
        // must face as the wall does.
        const float BeforeWall = 0.35f, BehindFace = 0.05f, FacesAlike = 0.7f;

        readonly ProfilingSampler _doorLightSampler = new ProfilingSampler("TexelLinkedGi.DoorLight");
        int _doorLightKernel;
        GraphicsBuffer _doorSides;
        GraphicsBuffer _doorTexels;
        // Per side, an opening's front and then its back: its room, and whether the wall there has texels.
        int[] _sideRooms;
        bool[] _sideHasWall;
        Vector3[] _doorLight;

        /// <summary>
        /// The bounce light on the wall round a door, on its front side (0) or its back (1), as last read back from the GPU, a few frames
        /// behind; its room's mean light where no wall with texels is beside it.
        /// </summary>
        public Vector3 DoorLight(int opening, int side) {
            int index = opening * 2 + side;
            return index < _doorLight.Length ? _doorLight[index] : Vector3.zero;
        }

        void CreateDoorLight(TexelLinkedGiData data, Leaf[] leaves) {
            _doorLightKernel = _compute.FindKernel("CSDoorLight");
            int sides = leaves.Length * 2;
            _doorLight = new Vector3[sides];
            _sideRooms = new int[sides];
            _sideHasWall = new bool[sides];
            int[] roomFirst = data.RoomRanges();
            var ranges = new uint[sides * 2];
            var texels = new List<uint>();
            for (int side = 0; side < sides; side++) {
                Leaf leaf = leaves[side / 2];
                int room = _sideRooms[side] = side % 2 == 0 ? leaf.Rooms.x : leaf.Rooms.y;
                int first = texels.Count / 2;
                if (leaf.Doorway.Exists && room >= 0 && room < _rooms) {
                    FindWall(data, leaf.Doorway, side % 2 == 0 ? -1f : 1f, roomFirst[room], roomFirst[room + 1], texels);
                }
                ranges[side * 2] = (uint)first;
                ranges[side * 2 + 1] = (uint)(texels.Count / 2 - first);
                _sideHasWall[side] = texels.Count / 2 > first;
            }
            _doorSides = Buffer(ranges, 8);
            _doorTexels = Buffer(texels.ToArray(), 8);
        }

        // The texels of the wall round a doorway on the side its outward direction times `towards` looks into, the nearest counting most, their
        // shares adding up to 1.
        static void FindWall(TexelLinkedGiData data, TexelLinkedGiDoorway doorway, float towards, int first, int end, List<uint> texels) {
            int start = texels.Count;
            float sum = 0f;
            for (int t = first; t < end; t++) {
                if (Vector3.Dot(data.TexelNormals[t], doorway.Outward) * towards < FacesAlike) {
                    continue;
                }
                Vector3 from = (Vector3)data.TexelPositions[t] - doorway.Middle;
                float off = Vector3.Dot(from, doorway.Outward) * towards - doorway.HalfDepth;
                float beside = Mathf.Max(Mathf.Abs(Vector3.Dot(from, doorway.Right)) - doorway.Half.x, 0f);
                float above = Mathf.Max(Mathf.Abs(Vector3.Dot(from, doorway.Up)) - doorway.Half.y, 0f);
                float near = 1f - Mathf.Sqrt(beside * beside + above * above) / BesideDoor;
                if (off > BeforeWall || off < -BehindFace || near <= 0f) {
                    continue;
                }
                float share = near * near * data.TexelPositions[t].w;
                sum += share;
                texels.Add((uint)t);
                texels.Add((uint)BitConverter.SingleToInt32Bits(share));
            }
            if (sum <= 0f) {
                texels.RemoveRange(start, texels.Count - start);
            }
            for (int i = start; i < texels.Count; i += 2) {
                texels[i + 1] = (uint)BitConverter.SingleToInt32Bits(BitConverter.Int32BitsToSingle((int)texels[i + 1]) / sum);
            }
        }

        // After the rooms' mean light, each time, and before either is read back.
        void RecordDoorLight(CommandBuffer commands) {
            if (Array.IndexOf(_sideHasWall, true) < 0) {
                return;
            }
            commands.SetComputeIntParam(_compute, Ids.DoorSideCount, _doorLight.Length);
            commands.SetComputeIntParam(_compute, Ids.DoorSidesAt, _rooms);
            commands.SetComputeBufferParam(_compute, _doorLightKernel, Ids.DoorSides, _doorSides);
            commands.SetComputeBufferParam(_compute, _doorLightKernel, Ids.DoorTexels, _doorTexels);
            commands.SetComputeBufferParam(_compute, _doorLightKernel, Ids.Incoming, _incoming);
            commands.SetComputeBufferParam(_compute, _doorLightKernel, Ids.Direct, _direct);
            commands.SetComputeBufferParam(_compute, _doorLightKernel, Ids.Openness, _opennessBuffer);
            commands.SetComputeBufferParam(_compute, _doorLightKernel, Ids.Leaves, _leaves);
            commands.SetComputeBufferParam(_compute, _doorLightKernel, Ids.WritableRoomLight, _roomLight);
            commands.SetComputeBufferParam(_compute, _doorLightKernel, Ids.WritableDoorways, _doorways);
            Dispatch(commands, _doorLightSampler, _doorLightKernel, CeilDiv(_doorLight.Length, GroupSize), 1, 1);
        }

        void ReadDoorLight() {
            for (int side = 0; side < _doorLight.Length; side++) {
                int room = _sideRooms[side];
                _doorLight[side] = _sideHasWall[side] ? (Vector3)_roomLightValues[_rooms + side]
                    : room >= 0 && room < _rooms ? RoomLight[room] : Vector3.zero;
            }
        }
    }
}
