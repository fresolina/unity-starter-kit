using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    // The probes (Docs/texel-linked-realtime-gi/design.md, Probes and Moving objects): after a bounce, each site's light gathered through
    // its links into SH L1, and each reader's blended from the sites of its room around it. While nothing changes and nothing
    // moves, neither runs; without a reader in a room, neither ever does.
    sealed partial class TexelLinkedGiRuntime {
        /// <summary>Vectors a probe holds, one a colour: SH L1 as light received from a direction (xyz) and L0 (w).</summary>
        public const int ProbeVectors = 3;

        readonly ProfilingSampler _probesSampler = new ProfilingSampler("TexelLinkedGi.Probes");
        readonly ProfilingSampler _readersSampler = new ProfilingSampler("TexelLinkedGi.Readers");
        int _probesKernel;
        int _readersKernel;
        int _probeCount;
        GraphicsBuffer _probePositions;
        GraphicsBuffer _probeSky;
        GraphicsBuffer _probeLinkRanges;
        GraphicsBuffer _probeLinks;
        GraphicsBuffer _probeDistances;
        GraphicsBuffer _probeFirst;
        GraphicsBuffer _probes;
        GraphicsBuffer _readerPlaces;
        Vector4[] _places;
        bool _probesStale = true;
        bool _readersMoved;

        void CreateProbes(TexelLinkedGiData data) {
            _probesKernel = _compute.FindKernel("CSProbes");
            _readersKernel = _compute.FindKernel("CSReaders");
            _probeCount = data.ProbeCount;
            _probePositions = Buffer(data.ProbePositions, 16);
            _probeSky = Buffer(data.ProbeSky, 8);
            _probeLinkRanges = Buffer(data.ProbeLinkRanges, 8);
            _probeLinks = Buffer(data.ProbeLinks, 12);
            _probeDistances = Buffer(data.ProbeDistances, 4);
            // Per room, then the exterior, which has none, its first site, and their count at the end: the bake lists them room by room.
            var first = new uint[data.RoomCount + 2];
            foreach (Vector4 site in data.ProbePositions) {
                first[(int)site.w + 1]++;
            }
            for (int room = 1; room < first.Length; room++) {
                first[room] += first[room - 1];
            }
            _probeFirst = Buffer(first, 4);
            _probes = Buffer(new Vector4[Mathf.Max(_probeCount, 1) * ProbeVectors], 16);
            CreateReaderBuffers(64);
        }

        void CreateReaderBuffers(int readers) {
            _readerPlaces?.Release();
            ReaderLight?.Release();
            _readerPlaces = new GraphicsBuffer(GraphicsBuffer.Target.Structured, readers * 2, 16) { name = "TexelLinkedGi Reader Places" };
            ReaderLight = new GraphicsBuffer(GraphicsBuffer.Target.Structured, readers * ProbeVectors, 16) { name = "TexelLinkedGi Reader Light" };
            ReaderLight.SetData(new Vector4[readers * ProbeVectors]);
        }

        /// <summary>Probe sites in all.</summary>
        public int ProbeCount => _probeCount;
        /// <summary>Readers, each with <see cref="ProbeVectors"/> vectors of <see cref="ReaderLight"/>.</summary>
        public int ReaderCount { get; private set; }
        /// <summary>The readers' light, read by Texel Linked GI/Lit. Another buffer once there are more readers than it holds.</summary>
        public GraphicsBuffer ReaderLight { get; private set; }
        /// <summary>Times the readers' light was worked out: for tests.</summary>
        public int ReaderUpdates { get; private set; }

        /// <summary>
        /// Says where the readers stand, two vectors each: the middle and how far it reaches from there; and the two rooms it
        /// stands between, with the second's share. The array is read at the next update.
        /// </summary>
        public void SetReaders(Vector4[] places, int count) {
            if (count * ProbeVectors > ReaderLight.count) {
                CreateReaderBuffers(Mathf.NextPowerOfTwo(count));
            }
            _places = places;
            ReaderCount = count;
            _readersMoved = true;
        }

        // After the bounce, if there was one: the sites' light when the light changed, then the readers' when it did or one moved.
        void RecordReaders(CommandBuffer commands) {
            if (ReaderCount == 0 || _probeCount == 0 || !(_probesStale || _readersMoved)) {
                return;
            }
            commands.SetComputeVectorArrayParam(_compute, Ids.Sky, _skyVectors);
            if (_probesStale) {
                commands.SetComputeIntParam(_compute, Ids.ProbeCount, _probeCount);
                commands.SetComputeBufferParam(_compute, _probesKernel, Ids.ProbePositions, _probePositions);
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
                commands.SetBufferData(_readerPlaces, _places, 0, 0, ReaderCount * 2);
                _readersMoved = false;
            }
            commands.SetComputeIntParam(_compute, Ids.ReaderCount, ReaderCount);
            commands.SetComputeIntParam(_compute, Ids.Exterior, _rooms - 1);
            commands.SetComputeBufferParam(_compute, _readersKernel, Ids.ProbePositions, _probePositions);
            commands.SetComputeBufferParam(_compute, _readersKernel, Ids.ProbeDistances, _probeDistances);
            commands.SetComputeBufferParam(_compute, _readersKernel, Ids.ProbeFirst, _probeFirst);
            commands.SetComputeBufferParam(_compute, _readersKernel, Ids.Probes, _probes);
            commands.SetComputeBufferParam(_compute, _readersKernel, Ids.ReaderPlaces, _readerPlaces);
            commands.SetComputeBufferParam(_compute, _readersKernel, Ids.WritableReaders, ReaderLight);
            Dispatch(commands, _readersSampler, _readersKernel, CeilDiv(ReaderCount, GroupSize), 1, 1);
            ReaderUpdates++;
        }

        void DisposeProbes() {
            _readerPlaces?.Release();
            _readerPlaces = null;
            ReaderLight?.Release();
            ReaderLight = null;
        }
    }
}
