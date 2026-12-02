#ifndef SIMPLE_GI_SAMPLE_INCLUDED
#define SIMPLE_GI_SAMPLE_INCLUDED

// Reading the face cache at a surface: the lookup Simple GI/Lit's fragment shader uses.
// Declares the buffers it reads; do not include it together with SimpleGiTrace.hlsl.

#include "Packages/com.acurati.simple-gi/ShaderLibrary/SimpleGiSurfaces.hlsl"

StructuredBuffer<SgBox> _SgBoxes;
StructuredBuffer<uint2> _SgBoxTexels;  // per box: first texel and texel counts (SgTexelCounts)
StructuredBuffer<uint2> _SgFaceCache;  // per texel
StructuredBuffer<uint> _SgBoxCoverage; // per box and face: the depth of its mesh's nearest surface per cell
uint _SgBoxCount;

// Whether a surface point of an open box that faces a face lies behind another part of the box's mesh, as seen
// from that face, rather than being the surface the face sees there: then its light comes from inside the box.
// The surface the face sees is the nearest one within the coverage cell, so the point may lie a little deeper
// on a slanting surface: up to two cells' width plus a 64th of the box's depth still counts as the same surface.
bool SgBehindSurface(uint box, uint face, float3 boxPoint, float3 halfSize) {
    uint shift;
    uint word = SgCoverageCell(box, face, boxPoint, halfSize, shift);
    uint depth = (_SgBoxCoverage[word] >> shift) & 0xFFu;
    if (depth == SG_COVERAGE_EMPTY) {
        return false;
    }
    uint axis = face >> 1;
    float h = SgComponent(halfSize, axis);
    float side = (face & 1u) == 0u ? 1.0 : -1.0;
    float pointDepth = h - side * SgComponent(boxPoint, axis);
    float surfaceDepth = 2.0 * h * (float)depth / SG_COVERAGE_DEEPEST;
    float cell = 2.0 * max(SgComponent(halfSize, (axis + 1u) % 3u), SgComponent(halfSize, (axis + 2u) % 3u)) / SG_COVERAGE_CELLS;
    return pointDepth > surfaceDepth + 2.0 * cell + 2.0 * h / 64.0;
}

// The box a renderer's value names (Renderer.SetShaderUserValue: box index + 1), or SG_NO_BOX for a
// renderer Simple GI does not cover (value 0) or a value left over from a larger set of boxes.
uint SgRendererBox(uint rendererValue) {
    return (rendererValue == 0u || rendererValue > _SgBoxCount) ? SG_NO_BOX : rendererValue - 1u;
}

// A face's light at a box-space point: bilinear between the centres of its four nearest patches, held constant past
// the outer patch centres. Inside, every patch has one texel. Outside, each patch has a texel per connected surface, and
// only the point's own surface counts: patches without it drop out and the others are weighted up, so light is never
// blended across a step in depth (a wall, a ledge, an edge). If none of the four has it, the texel of the point's own
// cell's patch, which always has it, is the answer.
float3 SgFaceLight(uint box, uint2 boxTexels, uint face, float3 boxPoint, float3 halfSize, bool inside) {
    uint3 counts = SgTexelCounts(boxTexels);
    uint2 grid = SgFaceGrid(counts, face);
    float2 position = clamp(SgFaceCoordinates(face, boxPoint, halfSize) * (float2)grid - 0.5, 0.0, (float2)(grid - 1u));
    uint2 low = (uint2)position;
    uint2 high = min(low + 1u, grid - 1u);
    float2 f = position - (float2)low;
    float3 result;
    if (inside) {
        uint first = SgInsideFirstTexel(box, boxTexels, face);
        float3 a = SgFaceIrradiance(_SgFaceCache[first + low.x + low.y * grid.x]);
        float3 b = SgFaceIrradiance(_SgFaceCache[first + high.x + low.y * grid.x]);
        float3 c = SgFaceIrradiance(_SgFaceCache[first + low.x + high.y * grid.x]);
        float3 d = SgFaceIrradiance(_SgFaceCache[first + high.x + high.y * grid.x]);
        result = lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
    } else {
        uint2 cell = SgCellAt(face, boxPoint, halfSize);
        uint surface = SgCellSurface(box, face, cell);
        uint patches = SgFacePatches(box, counts, face);
        uint2 corners[4] = { low, uint2(high.x, low.y), uint2(low.x, high.y), high };
        float weights[4] = { (1.0 - f.x) * (1.0 - f.y), f.x * (1.0 - f.y), (1.0 - f.x) * f.y, f.x * f.y };
        float3 light = 0.0;
        float weight = 0.0;
        [unroll]
        for (uint k = 0u; k < 4u; k++) {
            uint texel;
            if (SgPatchTexelOf(_SgPatchTexels[patches + corners[k].y * grid.x + corners[k].x], surface, texel)) {
                light += weights[k] * SgFaceIrradiance(_SgFaceCache[texel]);
                weight += weights[k];
            }
        }
        result = weight > 1e-4 ? light / weight : SgFaceIrradiance(_SgFaceCache[SgOutsideTexel(box, boxTexels, face, cell)]);
    }
    return result;
}

// A face's weight is the normal's squared component along its axis less this, so a face whose share of the light
// would be small is not read at all: each face read costs about ten buffer reads, and without it a normal-mapped wall,
// whose normals tilt a little every way, read all three faces at almost every pixel. Subtracting rather than cutting
// off lets a face's share fall to 0 smoothly as the normal turns away from it, with no seam where it stops being read.
#define SG_MIN_FACE_WEIGHT 0.1

// The indirect light a surface point with this normal receives from its box's faces: for each axis, the
// face on the normal's side, read at the point's position across it and weighted by the normal's squared
// component along that axis less SG_MIN_FACE_WEIGHT. The weights are scaled to sum to 1, so a normal facing a face
// straight on gets exactly that face's light there (an ambient cube per point), and one within about 18 degrees of it
// reads only that face. Faces with no weight are not read.
// In an open box, a surface the face on its normal's side does not see, because another part of the mesh lies in
// between (the courtyard side of a ring of walls, seen from the far wall's face), faces the box's inside: it reads
// the inside of the opposite face, which gathers light looking the same way as its normal. Coverage decides, not
// which half of the box the point is in: a flat mesh lies right on its box's middle.
float3 SgBoxIrradiance(uint box, float3 positionWS, float3 normalWS) {
    SgBox b = _SgBoxes[box];
    uint2 boxTexels = _SgBoxTexels[box];
    bool open = SgBoxOpen(boxTexels);
    float3 p = SgToBox(b, positionWS);
    float3 n = SgDirectionToBox(b, normalWS);
    // A unit normal has a squared component of at least a third along some axis, so the sum stays above 0.
    float3 weight = max(n * n - SG_MIN_FACE_WEIGHT, 0.0);
    weight /= weight.x + weight.y + weight.z;
    float3 light = 0.0;
    [unroll]
    for (uint axis = 0u; axis < 3u; axis++) {
        float w = SgComponent(weight, axis);
        if (w > 0.0) {
            uint facing = axis * 2u + (SgComponent(n, axis) >= 0.0 ? 0u : 1u);
            bool inside = open && SgBehindSurface(box, facing, p, b.halfSize.xyz);
            uint face = inside ? (facing ^ 1u) : facing;
            light += w * SgFaceLight(box, boxTexels, face, p, b.halfSize.xyz, inside);
        }
    }
    return light;
}

#endif
