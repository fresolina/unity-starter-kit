#ifndef PRECOMPUTED_RADIOSITY_COMMON_INCLUDED
#define PRECOMPUTED_RADIOSITY_COMMON_INCLUDED

// Shared by the radiosity compute passes. Mirrors RadiosityData.cs (layouts) and HemiOct.cs (directions): keep them
// identical.

#define RADIOSITY_CELLS 16u          // RadiosityData.VisibilityCells
#define RADIOSITY_CLUSTER_SLOTS 16u  // RadiosityData.ClusterSlots
#define RADIOSITY_PARENT_SLOTS 16u   // RadiosityData.ParentSlots
#define RADIOSITY_NO_TEXEL 0xFFFFFFFFu

uint2 RadiosityPackHalf3(float3 v) {
    return uint2(f32tof16(v.x) | (f32tof16(v.y) << 16), f32tof16(v.z));
}

float3 RadiosityUnpackHalf3(uint2 p) {
    return float3(f16tof32(p.x), f16tof32(p.x >> 16), f16tof32(p.y));
}

float4 RadiosityUnpackHalf4(uint2 p) {
    return float4(f16tof32(p.x), f16tof32(p.x >> 16), f16tof32(p.y), f16tof32(p.y >> 16));
}

// HemiOct.Basis.
void RadiosityBasis(float3 n, out float3 t, out float3 b) {
    t = abs(n.y) < 0.99 ? normalize(cross(float3(0.0, 1.0, 0.0), n)) : normalize(float3(1.0, 0.0, 0.0) - n * n.x);
    b = cross(n, t);
}

// HemiOct.Encode: a direction's place on a texel's visibility map, 0-1 on each axis.
float2 RadiosityHemiOct(float3 d, float3 n) {
    float3 t, b;
    RadiosityBasis(n, t, b);
    float3 l = float3(dot(d, t), dot(d, b), max(dot(d, n), 0.0));
    l /= abs(l.x) + abs(l.y) + l.z + 1e-12;
    return float2(l.x + l.y, l.x - l.y) * 0.5 + 0.5;
}

// RadiosityData.DecodeDistance: the visibility map's nearest hit, in metres; 255 is nothing hit.
float RadiosityDecodeDistance(uint value) {
    return value == 255u ? 1e30 : exp2((float)value / 16.0) - 1.0;
}

#endif
