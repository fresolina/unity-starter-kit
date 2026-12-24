using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    // The probes (Docs/texel-linked-realtime-gi/design.md, Probes and Moving objects): after a bounce, each site's light gathered through its links into SH L1, and what of
    // it came through each opening that the site sees by itself; then each reader's, from the few sites near it (TexelLinkedGiSites). While nothing changes and nothing
    // moves, neither runs; without a reader in a room or outdoors near an opening to one, neither ever does.
    sealed partial class TexelLinkedGiRuntime {
        /// <summary>Vectors a probe holds, one a colour: SH L1 as light received from a direction (xyz) and L0 (w).</summary>
        public const int ProbeVectors = 3;
        /// <summary>
        /// Vectors a reader's light takes: the probe of the room it stands in; that of what lies beyond the openings near it; how much of a surface's view
        /// they fill, for one facing n: dot(n, xyz) + w, those to the left and those to the right; and outdoors, how much of the first is URP's ambient light instead (x),
        /// and by how much of itself the second is brighter to the right than on average, and darker to the left, for each colour (yzw).
        /// </summary>
        public const int ReaderVectors = 2 * ProbeVectors + 3;

        /// <summary>A reader, laid out as TexelLinkedGiUpdate.compute's ReaderPlace.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct ReaderPlace {
            /// <summary>The first of its parts, how many of these are of the room it stands in, and how many after them of the room beyond its openings.</summary>
            public uint First, Own, Beyond;
            /// <summary>
            /// How much of the light beyond is that room's own, and not what the sites of its room see of it: all of it in an open opening, 1. The mean of what lies to the left
            /// and to the right; <see cref="CrossingSide"/> is half of how much more it is to the right.
            /// </summary>
            public float Crossing;
            /// <summary>What the openings fill of the view of its surface, by where that faces: the reader's seventh vector and its eighth.</summary>
            public Vector4 Left, Right;
            /// <summary>
            /// Of what is left out of the light of its own room, and of that of the room beyond, where its sites see it: the directions the openings lie in (xyz), and their
            /// share of all round (w).
            /// </summary>
            public Vector4 OwnSees, BeyondSees;
            /// <summary>Outdoors, how much of its own light is the open sky's, and not that of the sites before the openings.</summary>
            public float OpenSky;
            public float CrossingSide;
            /// <summary>Nothing: to a multiple of 16 bytes, as Vulkan and the web round a structure up to.</summary>
            public Vector2 Rest;
        }

        readonly ProfilingSampler _probesSampler = new ProfilingSampler("TexelLinkedGi.Probes");
        readonly ProfilingSampler _readersSampler = new ProfilingSampler("TexelLinkedGi.Readers");
        int _probesKernel;
        int _readersKernel;
        int _probeCount;
        GraphicsBuffer _probeRooms;
        GraphicsBuffer _probeSky;
        GraphicsBuffer _probeLinkRanges;
        GraphicsBuffer _probeLinks;
        GraphicsBuffer _probes;
        GraphicsBuffer _readerPlaces;
        GraphicsBuffer _readerParts;
        ReaderPlace[] _newPlaces;
        List<TexelLinkedGiSites.Part> _newParts;
        bool _probesStale = true;
        bool _readersMoved;

        void CreateProbes(TexelLinkedGiData data) {
            _probesKernel = _compute.FindKernel("CSProbes");
            _readersKernel = _compute.FindKernel("CSReaders");
            Sites = new TexelLinkedGiSites(data);
            ProbeCount = data.ProbeCount;
            // Behind the sites' probes one for each opening that a site sees: of its links those through the opening, a run of them, and no sky.
            int seen = data.ProbeOpenings.Length / TexelLinkedGiData.ProbeOpeningWords;
            _probeCount = ProbeCount + seen;
            uint[] rooms = new uint[_probeCount], sky = new uint[_probeCount * 2], ranges = new uint[_probeCount * 2];
            data.ProbeSky.CopyTo(sky, 0);
            data.ProbeLinkRanges.CopyTo(ranges, 0);
            for (int site = 0; site < ProbeCount; site++) {
                rooms[site] = (uint)data.ProbePositions[site].w;
                for (uint entry = data.ProbeOpeningFirst[site]; entry < data.ProbeOpeningFirst[site + 1]; entry++) {
                    uint probe = (uint)ProbeCount + entry, at = entry * TexelLinkedGiData.ProbeOpeningWords;
                    rooms[probe] = rooms[site];
                    ranges[probe * 2] = data.ProbeOpenings[at + 1];
                    ranges[probe * 2 + 1] = data.ProbeOpenings[at] >> 8;
                }
            }
            _probeRooms = Buffer(rooms, 4);
            _probeSky = Buffer(sky, 8);
            _probeLinkRanges = Buffer(ranges, 8);
            _probeLinks = Buffer(data.ProbeLinks, 12);
            _probes = Buffer(new Vector4[Mathf.Max(_probeCount, 1) * ProbeVectors], 16);
            CreateReaderBuffers(64);
            CreatePartsBuffer(1024);
        }

        void CreateReaderBuffers(int readers) {
            _readerPlaces?.Release();
            ReaderLight?.Release();
            _readerPlaces = new GraphicsBuffer(GraphicsBuffer.Target.Structured, readers, Marshal.SizeOf<ReaderPlace>()) { name = "TexelLinkedGi Reader Places" };
            ReaderLight = new GraphicsBuffer(GraphicsBuffer.Target.Structured, readers * ReaderVectors, 16) { name = "TexelLinkedGi Reader Light" };
            ReaderLight.SetData(new Vector4[readers * ReaderVectors]);
        }

        void CreatePartsBuffer(int parts) {
            _readerParts?.Release();
            _readerParts = new GraphicsBuffer(GraphicsBuffer.Target.Structured, parts, Marshal.SizeOf<TexelLinkedGiSites.Part>()) { name = "TexelLinkedGi Reader Parts" };
        }

        /// <summary>The probe sites, for finding those near a reader.</summary>
        public TexelLinkedGiSites Sites { get; private set; }
        /// <summary>Probe sites in all.</summary>
        public int ProbeCount { get; private set; }
        /// <summary>Readers, each with <see cref="ReaderVectors"/> vectors of <see cref="ReaderLight"/>.</summary>
        public int ReaderCount { get; private set; }
        /// <summary>The readers' light, read by Texel Linked GI/Lit. Another buffer once there are more readers than it holds.</summary>
        public GraphicsBuffer ReaderLight { get; private set; }
        /// <summary>Times the readers' light was worked out: for tests.</summary>
        public int ReaderUpdates { get; private set; }

        /// <summary>Says where the readers take their light from. Both lists are read at the next update.</summary>
        public void SetReaders(ReaderPlace[] places, int count, List<TexelLinkedGiSites.Part> parts) {
            if (count * ReaderVectors > ReaderLight.count) {
                CreateReaderBuffers(Mathf.NextPowerOfTwo(count));
            }
            if (parts.Count > _readerParts.count) {
                CreatePartsBuffer(Mathf.NextPowerOfTwo(parts.Count));
            }
            _newPlaces = places;
            _newParts = parts;
            ReaderCount = count;
            _readersMoved = true;
        }

        // After the bounce, if there was one: the probes' light when the light changed, then the readers' when it did or one moved.
        void RecordReaders(CommandBuffer commands) {
            if (ReaderCount == 0 || _probeCount == 0 || !(_probesStale || _readersMoved)) {
                return;
            }
            commands.SetComputeVectorArrayParam(_compute, Ids.Sky, _skyVectors);
            if (_probesStale) {
                commands.SetComputeIntParam(_compute, Ids.ProbeCount, _probeCount);
                commands.SetComputeBufferParam(_compute, _probesKernel, Ids.ProbeRooms, _probeRooms);
                commands.SetComputeBufferParam(_compute, _probesKernel, Ids.ProbeSky, _probeSky);
                commands.SetComputeBufferParam(_compute, _probesKernel, Ids.ProbeLinkRanges, _probeLinkRanges);
                commands.SetComputeBufferParam(_compute, _probesKernel, Ids.ProbeLinks, _probeLinks);
                commands.SetComputeBufferParam(_compute, _probesKernel, Ids.Outgoing, _outgoing);
                commands.SetComputeBufferParam(_compute, _probesKernel, Ids.Doorways, _doorways);
                commands.SetComputeBufferParam(_compute, _probesKernel, Ids.WritableProbes, _probes);
                Dispatch(commands, _probesSampler, _probesKernel, CeilDiv(_probeCount, GroupSize), 1, 1);
                _probesStale = false;
            }
            if (_readersMoved) {
                commands.SetBufferData(_readerPlaces, _newPlaces, 0, 0, ReaderCount);
                if (_newParts.Count > 0) {
                    commands.SetBufferData(_readerParts, _newParts);
                }
                _readersMoved = false;
            }
            commands.SetComputeIntParam(_compute, Ids.ReaderCount, ReaderCount);
            commands.SetComputeBufferParam(_compute, _readersKernel, Ids.Probes, _probes);
            commands.SetComputeBufferParam(_compute, _readersKernel, Ids.ReaderPlaces, _readerPlaces);
            commands.SetComputeBufferParam(_compute, _readersKernel, Ids.ReaderParts, _readerParts);
            commands.SetComputeBufferParam(_compute, _readersKernel, Ids.WritableReaders, ReaderLight);
            Dispatch(commands, _readersSampler, _readersKernel, CeilDiv(ReaderCount, GroupSize), 1, 1);
            ReaderUpdates++;
        }

        void DisposeProbes() {
            _readerPlaces?.Release();
            _readerPlaces = null;
            _readerParts?.Release();
            _readerParts = null;
            ReaderLight?.Release();
            ReaderLight = null;
        }
    }
}
