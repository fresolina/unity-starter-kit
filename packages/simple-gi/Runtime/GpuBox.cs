using System.Runtime.InteropServices;
using UnityEngine;

namespace Acurati.SimpleGi {
    /// <summary>
    /// One box as the ray test reads it: the world-to-box transform and the half size, 64 bytes,
    /// one cache line. Mirrors <c>SgBox</c> in <c>ShaderLibrary/SimpleGiBoxes.hlsl</c>.
    /// </summary>
    /// <remarks>
    /// Each row holds one of the box's axes in world space (xyz) and minus that axis dotted with the
    /// centre (w), so a world point <c>p</c> is at <c>dot(row.xyz, p) + row.w</c> along that axis.
    /// The ray test is then a transform plus a slab test, with nothing to rebuild per test.
    /// Faces are numbered 0 = +X, 1 = -X, 2 = +Y, 3 = -Y, 4 = +Z, 5 = -Z, in the box's own axes.
    /// </remarks>
    [StructLayout(LayoutKind.Sequential)]
    struct GpuBox {
        public const int Stride = 64;
        public const int FacesPerBox = 6;

        public Vector4 Row0;
        public Vector4 Row1;
        public Vector4 Row2;
        /// <summary>Half size along each axis in metres (xyz); w is 1 for a box that takes part, 0 for one that is switched off.</summary>
        public Vector4 HalfSize;

        public bool Enabled => HalfSize.w > 0.5f;

        /// <summary>A box at <paramref name="center"/> with orthonormal axes and half sizes.</summary>
        public static GpuBox FromAxes(Vector3 center, Vector3 axisX, Vector3 axisY, Vector3 axisZ, Vector3 halfSize) {
            return new GpuBox {
                Row0 = new Vector4(axisX.x, axisX.y, axisX.z, -Vector3.Dot(axisX, center)),
                Row1 = new Vector4(axisY.x, axisY.y, axisY.z, -Vector3.Dot(axisY, center)),
                Row2 = new Vector4(axisZ.x, axisZ.y, axisZ.z, -Vector3.Dot(axisZ, center)),
                HalfSize = new Vector4(halfSize.x, halfSize.y, halfSize.z, 1f),
            };
        }

        public Vector3 Axis(int axis) {
            Vector4 row = axis == 0 ? Row0 : axis == 1 ? Row1 : Row2;
            return new Vector3(row.x, row.y, row.z);
        }

        public Vector3 Center =>
            -(Axis(0) * Row0.w + Axis(1) * Row1.w + Axis(2) * Row2.w);

        /// <summary>The outward normal of face <paramref name="face"/> in world space.</summary>
        public Vector3 FaceNormal(int face) => Axis(face >> 1) * ((face & 1) == 0 ? 1f : -1f);

        public Vector3 ToBox(Vector3 worldPoint) => new Vector3(
            Vector3.Dot(Axis(0), worldPoint) + Row0.w,
            Vector3.Dot(Axis(1), worldPoint) + Row1.w,
            Vector3.Dot(Axis(2), worldPoint) + Row2.w);

        public Vector3 DirectionToBox(Vector3 worldDirection) => new Vector3(
            Vector3.Dot(Axis(0), worldDirection),
            Vector3.Dot(Axis(1), worldDirection),
            Vector3.Dot(Axis(2), worldDirection));
    }

    /// <summary>
    /// Four values stored as half floats in two 32-bit words, the layout the GPU buffers use
    /// (<c>uint2</c> in HLSL; <c>StructuredBuffer&lt;half&gt;</c> is unreliable on some graphics APIs).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    struct PackedHalf4 {
        public const int Stride = 8;

        public uint XY;
        public uint ZW;

        public static PackedHalf4 From(Vector4 value) => new PackedHalf4 {
            XY = Mathf.FloatToHalf(value.x) | ((uint)Mathf.FloatToHalf(value.y) << 16),
            ZW = Mathf.FloatToHalf(value.z) | ((uint)Mathf.FloatToHalf(value.w) << 16),
        };

        public Vector4 ToVector4() => new Vector4(
            Mathf.HalfToFloat((ushort)(XY & 0xFFFF)),
            Mathf.HalfToFloat((ushort)(XY >> 16)),
            Mathf.HalfToFloat((ushort)(ZW & 0xFFFF)),
            Mathf.HalfToFloat((ushort)(ZW >> 16)));
    }
}
