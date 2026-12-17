#ifndef PRECOMPUTED_TEXEL_LINKED_GI_COMMON_INCLUDED
#define PRECOMPUTED_TEXEL_LINKED_GI_COMMON_INCLUDED

// Shared by the update's compute passes. Mirrors TexelLinkedGiData.cs (layouts) and HemiOct.cs (directions): keep them
// identical.

#define TEXEL_LINKED_GI_CELLS 16u          // TexelLinkedGiData.VisibilityCells
#define TEXEL_LINKED_GI_CHILD_SLOTS 4u     // TexelLinkedGiData.ChildSlots
#define TEXEL_LINKED_GI_NO_NODE 0xFFFFFFFFu  // TexelLinkedGiData.NoNode
#define TEXEL_LINKED_GI_LINK_BLOCK 64u     // TexelLinkedGiData.LinkBlock

uint2 TexelLinkedGiPackHalf3(float3 v) {
    return uint2(f32tof16(v.x) | (f32tof16(v.y) << 16), f32tof16(v.z));
}

float3 TexelLinkedGiUnpackHalf3(uint2 p) {
    return float3(f16tof32(p.x), f16tof32(p.x >> 16), f16tof32(p.y));
}

float4 TexelLinkedGiUnpackHalf4(uint2 p) {
    return float4(f16tof32(p.x), f16tof32(p.x >> 16), f16tof32(p.y), f16tof32(p.y >> 16));
}

// HemiOct.Basis.
void TexelLinkedGiBasis(float3 n, out float3 t, out float3 b) {
    t = abs(n.y) < 0.99 ? normalize(cross(float3(0.0, 1.0, 0.0), n)) : normalize(float3(1.0, 0.0, 0.0) - n * n.x);
    b = cross(n, t);
}

// HemiOct.Encode: a direction's place on a texel's visibility map, 0-1 on each axis.
float2 TexelLinkedGiHemiOct(float3 d, float3 n) {
    float3 t, b;
    TexelLinkedGiBasis(n, t, b);
    float3 l = float3(dot(d, t), dot(d, b), max(dot(d, n), 0.0));
    l /= abs(l.x) + abs(l.y) + l.z + 1e-12;
    return float2(l.x + l.y, l.x - l.y) * 0.5 + 0.5;
}

// TexelLinkedGiData.DecodeDistance: the visibility map's nearest hit, in metres; 255 is nothing hit.
float TexelLinkedGiDecodeDistance(uint value) {
    return value == 255u ? 1e30 : exp2((float)value / 16.0) - 1.0;
}

#endif
