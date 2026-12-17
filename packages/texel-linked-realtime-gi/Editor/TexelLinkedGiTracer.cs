using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// The bake's rays on the GPU (Docs/texel-linked-realtime-gi/design.md, Rays): the static triangles in Baked GI's
    /// stackless hierarchy (<see cref="GpuBvh"/>), and rays made per texel as <see cref="TexelLinkedGiRays"/> makes them on
    /// the CPU, traced a slice of texels at a time; or rays given, for probes and tests. Each ray comes back as a record:
    /// the triangle it hit, by its index in the list the hierarchy was built from, its distance and barycentrics, a back
    /// face, and the openings it crossed before it ended. Mirrors Editor/Resources/TexelLinkedGi/TexelLinkedGiTrace.compute.
    /// </summary>
    sealed class TexelLinkedGiTracer : IDisposable {
        const string ShaderPath = "TexelLinkedGi/TexelLinkedGiTrace";
        const int GroupSize = 64;
        const int MaxGroups = 65535;
        const int WordsPerRecord = 4;
        public const uint NoTriangle = 0xFFFFFFFFu;
        public const uint NoOpening = 0xFFu;
        /// <summary>The most openings a ray's record can name: an opening's index fits in a byte, less NoOpening.</summary>
        public const int MaxOpenings = 255;

        /// <summary>One ray's record.</summary>
        public struct Ray {
            /// <summary>The triangle it hit, as listed when the tracer was made, or <see cref="NoTriangle"/>.</summary>
            public uint Triangle;
            /// <summary>Its distance to the hit; its longest distance when it hit nothing.</summary>
            public float T;
            /// <summary>The hit's barycentrics, to 1 / 65,535.</summary>
            public float U;
            public float V;
            public bool BackFace;
            /// <summary>The first and second opening it crossed before it ended, nearest first, or <see cref="NoOpening"/>.</summary>
            public uint FirstOpening;
            public uint SecondOpening;
        }

        /// <summary>
        /// A trace's records as they came back, four words a ray, each read when asked for: turning them all into
        /// <see cref="Ray"/>s at once took as long as tracing them. They hold the tracer's own array: they are good until
        /// it traces again.
        /// </summary>
        public readonly struct Records {
            readonly uint[] _words;
            readonly int[] _order;

            public int Count { get; }

            internal Records(uint[] words, int count, int[] order) {
                _words = words;
                _order = order;
                Count = count;
            }

            public Ray this[int i] {
                get {
                    int w = i * WordsPerRecord;
                    uint triangle = _words[w];
                    uint uv = _words[w + 2];
                    uint flags = _words[w + 3];
                    return new Ray {
                        Triangle = triangle == NoTriangle ? NoTriangle : (uint)_order[triangle],
                        T = BitConverter.Int32BitsToSingle((int)_words[w + 1]),
                        U = (uv & 0xFFFFu) * (1f / 65535f),
                        V = (uv >> 16) * (1f / 65535f),
                        BackFace = (flags & 0x80000000u) != 0u,
                        FirstOpening = flags & 0xFFu,
                        SecondOpening = (flags >> 8) & 0xFFu,
                    };
                }
            }
        }

        readonly ComputeShader _shader;
        readonly int _texelKernel;
        readonly int _rayKernel;
        readonly GraphicsBuffer _nodes;
        readonly GraphicsBuffer _triangles;
        readonly GraphicsBuffer _openings;
        readonly int[] _order;
        readonly int _nodeCount;
        readonly int _openingCount;
        GraphicsBuffer _records;
        uint[] _words = Array.Empty<uint>();

        /// <summary>Whether this machine can trace on the GPU.</summary>
        public static bool Supported => SystemInfo.supportsComputeShaders && Resources.Load<ComputeShader>(ShaderPath) != null;

        /// <summary>
        /// A tracer of the triangles over <paramref name="vertices"/>, three <paramref name="indices"/> each, and the openings,
        /// all relative to <paramref name="origin"/>, as the rays it will trace.
        /// </summary>
        public TexelLinkedGiTracer(IReadOnlyList<Vector3> vertices, IReadOnlyList<int> indices, IReadOnlyList<TexelLinkedGiOpening> openings,
            Vector3 origin = default) {
            if (openings.Count > MaxOpenings) {
                throw new InvalidOperationException($"{openings.Count} openings; a volume holds at most {MaxOpenings}.");
            }
            _shader = Resources.Load<ComputeShader>(ShaderPath);
            _texelKernel = _shader.FindKernel("CSTrace");
            _rayKernel = _shader.FindKernel("CSTraceRays");
            (uint[] nodes, Vector4[] triangles, int[] order) = GpuBvh.Build(vertices, indices);
            _order = order;
            _nodeCount = nodes.Length / 8;
            _nodes = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, nodes.Length / 4), 16);
            if (nodes.Length > 0) {
                _nodes.SetData(nodes);
            }
            _triangles = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, triangles.Length), 16);
            if (triangles.Length > 0) {
                _triangles.SetData(triangles);
            }
            _openingCount = openings.Count;
            var packed = new Vector4[Mathf.Max(1, openings.Count) * 4];
            for (int o = 0; o < openings.Count; o++) {
                (_, Vector3 up, Vector3 right, Vector3 outward) = openings[o].Frame();
                Vector3 centre = openings[o].Centre - origin;
                Vector2 size = openings[o].Size;
                packed[o * 4] = new Vector4(centre.x, centre.y, centre.z, size.x * 0.5f);
                packed[o * 4 + 1] = new Vector4(right.x, right.y, right.z, size.y * 0.5f);
                packed[o * 4 + 2] = up;
                packed[o * 4 + 3] = outward;
            }
            _openings = new GraphicsBuffer(GraphicsBuffer.Target.Structured, packed.Length, 16);
            _openings.SetData(packed);
        }

        /// <summary>
        /// Traces every texel's rays: per texel its first sample point, its sample point count and its pattern
        /// (<see cref="TexelLinkedGiRays.Pattern"/>), the sample points' positions and normals, and the rays per texel. Ray r
        /// of a texel leaves from its sample point r modulo their count. Records come back texel by texel, ray by ray.
        /// </summary>
        public Records Trace(IReadOnlyList<(int first, int count, uint pattern)> texels, Vector4[] samplePositions, Vector4[] sampleNormals,
            int rays, float maxDistance) {
            int total = texels.Count * rays;
            if (total == 0) {
                return new Records(_words, 0, _order);
            }
            var info = new uint[texels.Count * 4];
            for (int t = 0; t < texels.Count; t++) {
                info[t * 4] = (uint)texels[t].first;
                info[t * 4 + 1] = (uint)texels[t].count;
                info[t * 4 + 2] = texels[t].pattern;
            }
            int columns = TexelLinkedGiRays.Columns(rays);
            using var texelBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, texels.Count, 16);
            using var positionBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, samplePositions.Length), 16);
            using var normalBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, sampleNormals.Length), 16);
            texelBuffer.SetData(info);
            positionBuffer.SetData(samplePositions);
            normalBuffer.SetData(sampleNormals);
            _shader.SetBuffer(_texelKernel, "_Texels", texelBuffer);
            _shader.SetBuffer(_texelKernel, "_SamplePositions", positionBuffer);
            _shader.SetBuffer(_texelKernel, "_SampleNormals", normalBuffer);
            _shader.SetInt("_TexelCount", texels.Count);
            _shader.SetInt("_Rays", rays);
            _shader.SetInt("_Columns", columns);
            _shader.SetInt("_PatternRows", (rays + columns - 1) / columns);
            _shader.SetFloat("_MaxDistance", maxDistance);
            return Run(_texelKernel, total);
        }

        /// <summary>Traces rays given: per ray its origin and longest distance (w), and its direction.</summary>
        public Records TraceRays(Vector4[] origins, Vector4[] directions) {
            int total = origins.Length;
            if (total == 0) {
                return new Records(_words, 0, _order);
            }
            using var originBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, total, 16);
            using var directionBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, total, 16);
            originBuffer.SetData(origins);
            directionBuffer.SetData(directions);
            _shader.SetBuffer(_rayKernel, "_RayOrigins", originBuffer);
            _shader.SetBuffer(_rayKernel, "_RayDirections", directionBuffer);
            _shader.SetInt("_RayCount", total);
            return Run(_rayKernel, total);
        }

        Records Run(int kernel, int total) {
            // One buffer and one array for every slice, grown as slices grow: a new 64 MB array a slice kept the garbage
            // collector busy. Every ray writes its own slot, so nothing is read from an earlier slice.
            if (_records == null || _records.count < total) {
                _records?.Dispose();
                _records = new GraphicsBuffer(GraphicsBuffer.Target.Structured, total, 16);
            }
            if (_words.Length < total * WordsPerRecord) {
                _words = new uint[total * WordsPerRecord];
            }
            _shader.SetBuffer(kernel, "_BvhNodes", _nodes);
            _shader.SetBuffer(kernel, "_BvhTriangles", _triangles);
            _shader.SetInt("_BvhNodeCount", _nodeCount);
            _shader.SetBuffer(kernel, "_Openings", _openings);
            _shader.SetInt("_OpeningCount", _openingCount);
            _shader.SetBuffer(kernel, "_Records", _records);
            // Rows of at most MaxGroups groups: a dispatch has at most that many on an axis.
            int groups = (total + GroupSize - 1) / GroupSize;
            int columns = Mathf.Min(groups, MaxGroups);
            _shader.SetInt("_RowRays", columns * GroupSize);
            _shader.Dispatch(kernel, columns, (groups + columns - 1) / columns, 1);
            _records.GetData(_words, 0, 0, total * WordsPerRecord);
            return new Records(_words, total, _order);
        }

        public void Dispose() {
            _nodes?.Dispose();
            _triangles?.Dispose();
            _openings?.Dispose();
            _records?.Dispose();
        }
    }
}
