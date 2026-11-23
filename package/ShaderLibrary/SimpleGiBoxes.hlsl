#ifndef SIMPLE_GI_BOXES_INCLUDED
#define SIMPLE_GI_BOXES_INCLUDED

// Shared by every Simple GI shader and by both tracing backends. No engine includes, so it can be
// included anywhere.

// One box as the ray test reads it, 64 bytes. Mirrors GpuBox in Runtime/GpuBox.cs.
// Each row holds one of the box's axes in world space (xyz) and minus that axis dotted with the
// centre (w), so a world point p is at dot(row.xyz, p) + row.w along that axis.
struct SgBox {
    float4 row0;
    float4 row1;
    float4 row2;
    float4 halfSize; // xyz: half size in metres; w: 1 when the box takes part, 0 when switched off
};

// Faces are numbered 0 = +X, 1 = -X, 2 = +Y, 3 = -Y, 4 = +Z, 5 = -Z, in the box's own axes.
#define SG_FACES_PER_BOX 6u
// The face reported when a ray starts inside a box.
#define SG_FACE_INSIDE 6u
#define SG_NO_BOX 0xFFFFFFFFu
// A direction component this close to zero is nudged away from it, keeping its sign, so the slab
// test never divides 0 by 0. Must match BoxRay.ParallelEpsilon.
#define SG_PARALLEL_EPSILON 1e-20
#define SG_MAX_HALF 65504.0

bool SgBoxEnabled(SgBox b) {
    return b.halfSize.w > 0.5;
}

float SgComponent(float3 v, uint axis) {
    return axis == 0u ? v.x : (axis == 1u ? v.y : v.z);
}

float3 SgBoxAxis(SgBox b, uint axis) {
    return axis == 0u ? b.row0.xyz : (axis == 1u ? b.row1.xyz : b.row2.xyz);
}

float3 SgBoxCenter(SgBox b) {
    return -(b.row0.xyz * b.row0.w + b.row1.xyz * b.row1.w + b.row2.xyz * b.row2.w);
}

// The outward normal of a face in world space.
float3 SgFaceNormal(SgBox b, uint face) {
    return SgBoxAxis(b, face >> 1) * ((face & 1u) == 0u ? 1.0 : -1.0);
}

float3 SgToBox(SgBox b, float3 worldPoint) {
    return float3(
        dot(b.row0.xyz, worldPoint) + b.row0.w,
        dot(b.row1.xyz, worldPoint) + b.row1.w,
        dot(b.row2.xyz, worldPoint) + b.row2.w);
}

float3 SgDirectionToBox(SgBox b, float3 worldDirection) {
    return float3(dot(b.row0.xyz, worldDirection), dot(b.row1.xyz, worldDirection), dot(b.row2.xyz, worldDirection));
}

float SgNudge(float value) {
    return value + (value >= 0.0 ? SG_PARALLEL_EPSILON : -SG_PARALLEL_EPSILON);
}

// Where the ray enters the box, if before tMax. A ray that starts inside the box hits it at
// distance 0 on SG_FACE_INSIDE. Mirrors BoxRay.Intersect in Runtime/BoxRay.cs: keep them identical.
bool SgIntersectBox(SgBox b, float3 origin, float3 direction, float tMax, out float tHit, out uint face) {
    float3 o = SgToBox(b, origin);
    float3 d = SgDirectionToBox(b, direction);
    float3 inverse = float3(1.0 / SgNudge(d.x), 1.0 / SgNudge(d.y), 1.0 / SgNudge(d.z));
    float3 t0 = (-b.halfSize.xyz - o) * inverse;
    float3 t1 = (b.halfSize.xyz - o) * inverse;
    float3 tNear3 = min(t0, t1);
    float3 tFar3 = max(t0, t1);
    float tNear = max(max(tNear3.x, tNear3.y), tNear3.z);
    float tFar = min(min(tFar3.x, tFar3.y), tFar3.z);

    tHit = 0.0;
    face = 0u;
    if (tNear > tFar || tFar <= 0.0 || tNear >= tMax) {
        return false;
    }
    if (tNear <= 0.0) {
        face = SG_FACE_INSIDE;
        return true;
    }
    uint axis = tNear == tNear3.x ? 0u : (tNear == tNear3.y ? 1u : 2u);
    // A ray travelling along +axis enters through the box's -axis face (odd index), and the reverse.
    face = axis * 2u + (SgComponent(d, axis) > 0.0 ? 1u : 0u);
    tHit = tNear;
    return true;
}

// Four values as half floats in two words (StructuredBuffer<half> is unreliable on some APIs).
uint2 SgPackHalf4(float4 value) {
    return uint2(
        f32tof16(value.x) | (f32tof16(value.y) << 16),
        f32tof16(value.z) | (f32tof16(value.w) << 16));
}

float4 SgUnpackHalf4(uint2 packed) {
    return float4(f16tof32(packed.x), f16tof32(packed.x >> 16), f16tof32(packed.y), f16tof32(packed.y >> 16));
}

// A face cache entry: the indirect irradiance as three halves, and in the top 16 bits the number of
// updates averaged into it so far.
uint2 SgPackFace(float3 irradiance, uint updateCount) {
    irradiance = clamp(irradiance, 0.0, SG_MAX_HALF);
    return uint2(
        f32tof16(irradiance.r) | (f32tof16(irradiance.g) << 16),
        f32tof16(irradiance.b) | (min(updateCount, 65535u) << 16));
}

float3 SgFaceIrradiance(uint2 packed) {
    return float3(f16tof32(packed.x), f16tof32(packed.x >> 16), f16tof32(packed.y));
}

uint SgFaceUpdateCount(uint2 packed) {
    return packed.y >> 16;
}

// PCG hash: one well-mixed 32-bit value per input.
uint SgHash(uint value) {
    uint state = value * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
}

// A uniform random number in [0, 1), advancing the state.
float SgRandom01(inout uint state) {
    state = SgHash(state);
    return (state >> 8) * (1.0 / 16777216.0);
}

#endif
