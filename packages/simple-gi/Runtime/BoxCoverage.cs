using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Acurati.SimpleGi {
    /// <summary>
    /// Where each box's mesh lies within it, seen from each of its six faces: per face a <see cref="Cells"/> x
    /// <see cref="Cells"/> grid (u, v as for texels) of the depth of the nearest surface below the face, a byte
    /// each (0 at the face, <see cref="Deepest"/> at the opposite face, <see cref="Empty"/> for none), drawn on the
    /// GPU. A box whose mesh does not fill it is open: rays pass through it where it has no surface and reach the
    /// surfaces at their depth, so a ring of walls, a courtyard, an arch or a table does not act as a solid block.
    /// Mirrors SgCoverageCell in ShaderLibrary/SimpleGiBoxes.hlsl.
    /// </summary>
    [AutoStaticsCleanup]
    static partial class BoxCoverage {
        /// <summary>Cells along each side of a face (SG_COVERAGE_CELLS).</summary>
        public const int Cells = 32;
        public const int WordsPerFace = Cells * Cells / 4;
        public const int WordsPerBox = 6 * WordsPerFace;
        public const byte Empty = 255;
        public const byte Deepest = 254;
        /// <summary>A box whose every cell has a surface within this depth of its face is closed: solid, as before.</summary>
        public const byte ClosedDepth = 3;
        /// <summary>Pixels along each side of a drawn face; a cell takes the nearest surface of its pixels.</summary>
        public const int CaptureSize = 128;
        public const string DrawShaderResourcePath = "SimpleGi/SimpleGiCoverageDraw";
        public const string ComputeResourcePath = "SimpleGi/SimpleGiCoverage";

        /// <summary>Every cell of every face with a surface at the face: solid boxes, as before coverage is captured.</summary>
        public static uint[] AllCovered(int boxCount) => new uint[boxCount * WordsPerBox];

        public static byte Depth(uint[] words, int box, int face, int u, int v) {
            int cell = v * Cells + u;
            return (byte)(words[box * WordsPerBox + face * WordsPerFace + cell / 4] >> (8 * (cell % 4)));
        }

        public static void SetDepth(uint[] words, int box, int face, int u, int v, byte depth) {
            int cell = v * Cells + u;
            int index = box * WordsPerBox + face * WordsPerFace + cell / 4;
            int shift = 8 * (cell % 4);
            words[index] = (words[index] & ~(0xFFu << shift)) | ((uint)depth << shift);
        }

        /// <summary>Whether the box's mesh leaves any cell of any face without a surface right at the face.</summary>
        public static bool IsOpen(uint[] words, int box) {
            for (int i = box * WordsPerBox; i < (box + 1) * WordsPerBox; i++) {
                uint word = words[i];
                for (int b = 0; b < 4; b++) {
                    if (((word >> (8 * b)) & 0xFFu) > ClosedDepth) {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>Tests set this to take the path of a platform that cannot wait for the GPU.</summary>
        internal static bool ForceLater;

        /// <summary>Whether the GPU cannot be waited for here (WebGPU), so that coverage must be captured with <see cref="CaptureLater"/>.</summary>
        public static bool MustReadLater => ForceLater || SystemInfo.graphicsDeviceType == GraphicsDeviceType.WebGPU;

        /// <summary>
        /// Draws every switched-on box's renderer from each of its box's faces and returns the coverage of all boxes,
        /// <see cref="WordsPerBox"/> words each. Switched-off boxes and boxes without a renderer stay solid. Waits for
        /// the GPU once, which is fine when boxes are collected and must not happen per frame.
        /// </summary>
        public static uint[] Capture(IReadOnlyList<Renderer> renderers, IReadOnlyList<int> subMeshCounts, GpuBox[] boxes,
            Material draw, ComputeShader pack) {
            uint[] words = AllCovered(boxes.Length);
            if (boxes.Length == 0) {
                return words;
            }
            GraphicsBuffer buffer = Draw(renderers, subMeshCounts, boxes, draw, pack);
            buffer.GetData(words);
            buffer.Release();
            return words;
        }

        /// <summary>
        /// The same as <see cref="Capture"/> without waiting: <paramref name="done"/> gets the coverage some frames later, or
        /// null if it could not be read. With no boxes it is called at once.
        /// </summary>
        public static void CaptureLater(IReadOnlyList<Renderer> renderers, IReadOnlyList<int> subMeshCounts, GpuBox[] boxes,
            Material draw, ComputeShader pack, Action<uint[]> done) {
            if (boxes.Length == 0) {
                done(AllCovered(0));
                return;
            }
            GraphicsBuffer buffer = Draw(renderers, subMeshCounts, boxes, draw, pack);
            AsyncGPUReadback.Request(buffer, request => {
                uint[] words = request.hasError ? null : request.GetData<uint>().ToArray();
                buffer.Release();
                done(words);
            });
        }

        /// <summary>Draws and packs the coverage on the GPU, into a buffer the caller reads and releases.</summary>
        static GraphicsBuffer Draw(IReadOnlyList<Renderer> renderers, IReadOnlyList<int> subMeshCounts, GpuBox[] boxes,
            Material draw, ComputeShader pack) {
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, boxes.Length * WordsPerBox, sizeof(uint));
            buffer.SetData(AllCovered(boxes.Length));
            // A browser may not draw to 16-bit normalised; a half is as good for a depth that ends up in a byte.
            GraphicsFormat format = SystemInfo.IsFormatSupported(GraphicsFormat.R16_UNorm, GraphicsFormatUsage.Render)
                ? GraphicsFormat.R16_UNorm : GraphicsFormat.R16_SFloat;
            RenderTexture target = RenderTexture.GetTemporary(
                new RenderTextureDescriptor(CaptureSize, CaptureSize, format, GraphicsFormat.D24_UNorm_S8_UInt));
            int kernel = pack.FindKernel("CSPackCoverage");
            var commands = new CommandBuffer { name = "Simple GI Coverage" };
            for (int box = 0; box < boxes.Length; box++) {
                if (!boxes[box].Enabled || renderers[box] == null) {
                    continue;
                }
                for (int face = 0; face < GpuBox.FacesPerBox; face++) {
                    commands.SetRenderTarget(target);
                    commands.ClearRenderTarget(true, true, Color.white);
                    FaceView(boxes[box], face, out Matrix4x4 view, out Matrix4x4 projection);
                    commands.SetViewProjectionMatrices(view, projection);
                    int axis = face / 2;
                    Vector3 axisVector = boxes[box].Axis(axis);
                    commands.SetGlobalVector(Ids.CaptureAxis, new Vector4(axisVector.x, axisVector.y, axisVector.z, face % 2 == 0 ? 1f : -1f));
                    Vector3 center = boxes[box].Center;
                    commands.SetGlobalVector(Ids.CaptureCenter, new Vector4(center.x, center.y, center.z, boxes[box].HalfSize[axis]));
                    for (int subMesh = 0; subMesh < subMeshCounts[box]; subMesh++) {
                        commands.DrawRenderer(renderers[box], draw, subMesh, 0);
                    }
                    commands.SetComputeTextureParam(pack, kernel, Ids.Capture, target);
                    commands.SetComputeBufferParam(pack, kernel, Ids.Coverage, buffer);
                    commands.SetComputeIntParam(pack, Ids.Offset, (box * GpuBox.FacesPerBox + face) * WordsPerFace);
                    commands.DispatchCompute(pack, kernel, WordsPerFace / 64, 1, 1);
                }
            }
            Graphics.ExecuteCommandBuffer(commands);
            commands.Release();
            RenderTexture.ReleaseTemporary(target);
            return buffer;
        }

        /// <summary>
        /// A camera looking straight into a box through one face, framing it exactly: x across the face's u axis, y
        /// across its v axis (as SgFaceCoordinates, the same for both faces of an axis), so a pixel's position is the
        /// cell's. The view looks down -z, so z points out through the face (a mirrored view for - faces, which does
        /// not matter with both sides of every triangle drawn).
        /// </summary>
        static void FaceView(GpuBox box, int face, out Matrix4x4 view, out Matrix4x4 projection) {
            int axis = face / 2;
            int u = (axis + 1) % 3;
            int v = (axis + 2) % 3;
            float sign = face % 2 == 0 ? 1f : -1f;
            Vector3 outward = box.Axis(axis) * sign;
            Vector3 across = box.Axis(u);
            Vector3 up = box.Axis(v);
            Vector3 halfSize = box.HalfSize;
            const float margin = 0.5f;
            Vector3 eye = box.Center + outward * (halfSize[axis] + margin);
            view = Matrix4x4.identity;
            view.SetRow(0, new Vector4(across.x, across.y, across.z, -Vector3.Dot(across, eye)));
            view.SetRow(1, new Vector4(up.x, up.y, up.z, -Vector3.Dot(up, eye)));
            view.SetRow(2, new Vector4(outward.x, outward.y, outward.z, -Vector3.Dot(outward, eye)));
            projection = Matrix4x4.Ortho(-halfSize[u], halfSize[u], -halfSize[v], halfSize[v],
                margin * 0.5f, 2f * halfSize[axis] + margin * 1.5f);
        }

        static class Ids {
            public static readonly int Capture = Shader.PropertyToID("_SgCoverageCapture");
            public static readonly int Coverage = Shader.PropertyToID("_SgBoxCoverage");
            public static readonly int Offset = Shader.PropertyToID("_SgCoverageOffset");
            public static readonly int CaptureAxis = Shader.PropertyToID("_SgCaptureAxis");
            public static readonly int CaptureCenter = Shader.PropertyToID("_SgCaptureCenter");
        }
    }
}
