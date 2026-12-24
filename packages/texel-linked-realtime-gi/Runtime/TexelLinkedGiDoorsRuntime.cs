using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    // Doors (Docs/texel-linked-realtime-gi/design.md, Rooms and openings): each opening's openness, which scales the links whose rays
    // crossed it and the sky seen through it, and the meshes of door leaves, drawn into each light's view as blockers.
    sealed partial class TexelLinkedGiRuntime {
        /// <summary>
        /// Openings a volume can have: a link's path names two in a byte each, 0xFF for none, and the bake's GPU trace keeps
        /// six bits of each.
        /// </summary>
        public const int MaxOpenings = 63;
        const int NoOpening = 0xFF;

        /// <summary>A mesh drawn into the lights' views, where it hides what lies behind it: a door's leaf.</summary>
        public sealed class Blocker {
            public Mesh Mesh { get; internal set; }
            public Matrix4x4 Matrix { get; internal set; }
            /// <summary>Its bounds in the world; empty while it is off.</summary>
            public Bounds Bounds { get; internal set; }
            public bool On { get; internal set; }
        }

        readonly float[] _openness = new float[NoOpening + 1];
        readonly List<Blocker> _blockers = new List<Blocker>();
        readonly ProfilingSampler _skySampler = new ProfilingSampler("TexelLinkedGi.Sky");
        readonly ProfilingSampler _roomLightSampler = new ProfilingSampler("TexelLinkedGi.RoomLight");
        int _skyKernel;
        GraphicsBuffer _opennessBuffer;
        GraphicsBuffer _openingSky;
        GraphicsBuffer _openingSkyRanges;
        GraphicsBuffer _skyNow;
        bool _opennessChanged;
        int _roomLightKernel;
        int _rooms;
        GraphicsBuffer _roomFirst;
        GraphicsBuffer _roomLight;
        Vector4[] _roomLightValues;
        bool _roomLightPending;
        bool _roomLightStale = true;
        System.Action<AsyncGPUReadbackRequest> _onRoomLight;

        void CreateDoors(TexelLinkedGiData data, Leaf[] leaves) {
            _skyKernel = _compute.FindKernel("CSSky");
            System.Array.Fill(_openness, 1f);
            _opennessBuffer = Buffer(_openness, 4);
            _openingSky = Buffer(data.OpeningSky, 16);
            // Per texel, its entries of the opening sky: the bake lists them texel by texel.
            var ranges = new uint[Mathf.Max(TexelCount, 1) * 2];
            for (int e = 0; e < data.OpeningSkyCount; e++) {
                int texel = (int)data.OpeningSky[e * 4];
                if (ranges[texel * 2 + 1] == 0u) {
                    ranges[texel * 2] = (uint)e;
                }
                ranges[texel * 2 + 1]++;
            }
            _openingSkyRanges = Buffer(ranges, 8);
            _skyNow = Buffer(new Vector4[Mathf.Max(TexelCount, 1)], 16);
            _roomLightKernel = _compute.FindKernel("CSRoomLight");
            _rooms = data.RoomCount + 1;
            _roomFirst = Buffer(System.Array.ConvertAll(data.RoomRanges(), first => (uint)first), 4);
            _roomLight = Buffer(new Vector4[_rooms + leaves.Length * 2], 16);
            _roomLightValues = new Vector4[_rooms + leaves.Length * 2];
            RoomLight = new Vector3[_rooms];
            CreateDoorLight(data, leaves);
            _onRoomLight = OnRoomLight;
            // The sky as the doors stand is made at the first update.
            _opennessChanged = true;
        }

        public IReadOnlyList<Blocker> Blockers => _blockers;

        /// <summary>
        /// Per room, then the exterior: the mean bounce light its texels receive, by area, as last read back from the GPU, a
        /// few frames behind.
        /// </summary>
        public Vector3[] RoomLight { get; private set; }
        /// <summary>Counts the read backs of <see cref="RoomLight"/>: it changed when this did.</summary>
        public int RoomLightVersion { get; private set; }

        // After the light changed: each room's mean light and its largest change, read back without waiting, one read at a time;
        // a change during a read is read after it.
        void RecordRoomLight(CommandBuffer commands) {
            if (_roomLightStale && !_roomLightPending && SystemInfo.supportsAsyncGPUReadback) {
                RecordRoomSums(commands);
            }
        }

        // Each room's mean light as the last gather left it, and from it what the room sees at each opening; with a read back
        // when one is due.
        void RecordRoomSums(CommandBuffer commands) {
            commands.SetComputeBufferParam(_compute, _roomLightKernel, Ids.RoomFirst, _roomFirst);
            commands.SetComputeBufferParam(_compute, _roomLightKernel, Ids.TexelPositions, _positions);
            commands.SetComputeBufferParam(_compute, _roomLightKernel, Ids.Incoming, _incoming);
            commands.SetComputeBufferParam(_compute, _roomLightKernel, Ids.Direct, _direct);
            commands.SetComputeBufferParam(_compute, _roomLightKernel, Ids.Openness, _opennessBuffer);
            commands.SetComputeBufferParam(_compute, _roomLightKernel, Ids.Leaves, _leaves);
            commands.SetComputeBufferParam(_compute, _roomLightKernel, Ids.WritableRoomLight, _roomLight);
            commands.SetComputeBufferParam(_compute, _roomLightKernel, Ids.WritableDoorways, _doorways);
            Dispatch(commands, _roomLightSampler, _roomLightKernel, _rooms, 1, 1);
            _summedAfter = Gathers;
            if (!_roomLightStale || _roomLightPending || !SystemInfo.supportsAsyncGPUReadback) {
                return;
            }
            _roomLightStale = false;
            RecordDoorLight(commands);
            commands.RequestAsyncReadback(_roomLight, _onRoomLight);
            _gathered.CopyTo(_asked, 0);
            _roomLightPending = true;
        }

        void OnRoomLight(AsyncGPUReadbackRequest request) {
            _roomLightPending = false;
            if (request.hasError || _roomLightValues == null) {
                return;
            }
            request.GetData<Vector4>().CopyTo(_roomLightValues);
            for (int r = 0; r < _rooms; r++) {
                RoomLight[r] = _roomLightValues[r];
            }
            ReadDoorLight();
            RoomLightVersion++;
            Settle(_roomLightValues);
        }

        /// <summary>How far an opening stands open, 0 shut to 1 open, in the volume's order of openings.</summary>
        public float Openness(int opening) => _openness[opening];

        /// <summary>
        /// Sets how far an opening stands open. A change of more than <see cref="Tolerance"/>, or to shut or open, bounces the
        /// light again; the bounce follows over the next updates.
        /// </summary>
        public void SetOpenness(int opening, float open) {
            if (opening < 0 || opening >= MaxOpenings) {
                return;
            }
            open = Mathf.Clamp01(open);
            float old = _openness[opening];
            bool ends = (open == 0f || open == 1f) && open != old;
            if (ends || Mathf.Abs(open - old) > Tolerance) {
                _openness[opening] = open;
                _opennessChanged = true;
                Work();
            }
        }

        /// <summary>Adds a blocker; the lights that reach it are drawn again at the next update.</summary>
        public Blocker AddBlocker(Mesh mesh, Matrix4x4 matrix) {
            var blocker = new Blocker();
            _blockers.Add(blocker);
            SetBlocker(blocker, mesh, matrix, mesh != null);
            return blocker;
        }

        /// <summary>
        /// Moves a blocker, or turns it on or off; the lights that reach where it was or where it is now are drawn again at
        /// the next update.
        /// </summary>
        public void SetBlocker(Blocker blocker, Mesh mesh, Matrix4x4 matrix, bool on) {
            on &= mesh != null;
            Bounds old = blocker.Bounds;
            bool wasOn = blocker.On;
            blocker.Mesh = mesh;
            blocker.Matrix = matrix;
            blocker.On = on;
            blocker.Bounds = on ? WorldBounds(mesh.bounds, matrix) : new Bounds();
            if (wasOn) {
                LeafMoved(old);
            }
            if (on) {
                LeafMoved(blocker.Bounds);
            }
        }

        public void RemoveBlocker(Blocker blocker) {
            if (blocker != null && _blockers.Remove(blocker) && blocker.On) {
                LeafMoved(blocker.Bounds);
            }
        }

        // Every light whose range reaches the box is drawn again there (TexelLinkedGiRedraw.cs).
        void LeafMoved(Bounds bounds) {
            foreach (DrawnLight light in _lights) {
                TexelLinkedGiLights.Source source = light.Source;
                if (source.Kind == TexelLinkedGiLights.Kind.Directional || bounds.SqrDistance(source.Position) <= source.Range * source.Range) {
                    if (light.HasMoved) {
                        light.Moved.Encapsulate(bounds);
                    } else {
                        light.Moved = bounds;
                        light.HasMoved = true;
                    }
                }
            }
        }

        static Bounds WorldBounds(Bounds local, Matrix4x4 matrix) {
            var bounds = new Bounds(matrix.MultiplyPoint3x4(local.center), Vector3.zero);
            for (int corner = 0; corner < 8; corner++) {
                Vector3 offset = Vector3.Scale(local.extents, new Vector3((corner & 1) != 0 ? 1f : -1f, (corner & 2) != 0 ? 1f : -1f, (corner & 4) != 0 ? 1f : -1f));
                bounds.Encapsulate(matrix.MultiplyPoint3x4(local.center + offset));
            }
            return bounds;
        }

        // Before a gather: after a door moved, the openness uploaded, and the sky each texel sees with the doors as they stand;
        // and what each room sees at each opening.
        void RecordDoors(CommandBuffer commands) {
            bool changed = _opennessChanged;
            if (changed) {
                RecordOpenness(commands);
                _opennessChanged = false;
            }
            // A leaf's light otherwise follows the rooms' as it is read back, and at the latest after a few gathers: made anew
            // for every one, it cost a seventh of the update.
            if (changed || (LeavesSend() && Gathers - _summedAfter >= LeafInterval)) {
                RecordRoomSums(commands);
            }
        }

        void RecordOpenness(CommandBuffer commands) {
            commands.SetBufferData(_opennessBuffer, _openness);
            commands.SetComputeBufferParam(_compute, _skyKernel, Ids.TexelSky, _sky);
            commands.SetComputeBufferParam(_compute, _skyKernel, Ids.OpeningSky, _openingSky);
            commands.SetComputeBufferParam(_compute, _skyKernel, Ids.OpeningSkyRanges, _openingSkyRanges);
            commands.SetComputeBufferParam(_compute, _skyKernel, Ids.Openness, _opennessBuffer);
            commands.SetComputeBufferParam(_compute, _skyKernel, Ids.WritableSkyNow, _skyNow);
            Dispatch(commands, _skySampler, _skyKernel, CeilDiv(TexelCount, GroupSize), 1, 1);
        }

        // The blockers that reach into the light's view being drawn: depth only, no texels.
        void DrawBlockers(CommandBuffer commands) {
            foreach (Blocker blocker in _blockers) {
                if (!blocker.On || !InView(blocker.Bounds)) {
                    continue;
                }
                for (int sub = 0; sub < blocker.Mesh.subMeshCount; sub++) {
                    commands.DrawMesh(blocker.Mesh, blocker.Matrix, _idMaterial, sub, BlockerPass);
                }
            }
        }
    }
}
