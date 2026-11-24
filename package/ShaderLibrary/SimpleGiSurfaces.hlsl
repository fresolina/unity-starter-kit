#ifndef SIMPLE_GI_SURFACES_INCLUDED
#define SIMPLE_GI_SURFACES_INCLUDED

// The connected surfaces each face of a box sees, and their texels: where a texel lies and what it is. Mirrors
// FaceSurfaces and TexelLayout in Runtime/: keep them identical. Declares the buffers it reads.
//
// Every cell of a face's coverage belongs to a connected surface (a byte per cell, laid out as the coverage, or
// SG_SURFACE_NONE for a cell that sees none). A face's outside has a texel per surface in each texel patch, or one texel
// of SG_SURFACE_NONE gathered on the face itself where a patch sees no surface: per patch an entry with its first texel,
// its texel count and the surfaces of its first three texels, and per texel its face, side, surface and patch. A box's
// patch entries are its faces' patches in order, row by row with u fastest; its texels are its outside texels in the
// same order, then for an open box its inside texels, one per patch (FaceTexels).

#include "Packages/com.acurati.simple-gi/ShaderLibrary/SimpleGiBoxes.hlsl"

#define SG_SURFACE_NONE 255u
#define SG_TEXEL_INSIDE_BIT 8u // TexelLayout.InsideBit

StructuredBuffer<uint2> _SgBoxPatches;  // per box: its first patch entry (x) and its outside texel count (y)
StructuredBuffer<uint2> _SgPatchTexels; // per patch: its first texel (x); its texel count (bits 0-7) and its first three texels' surfaces (y)
StructuredBuffer<uint2> _SgTexelInfo;   // per texel: face, inside, surface and patch (x); a cell of its surface in its patch (y, bits 0-15) and its box (y, bits 16-31)
StructuredBuffer<uint> _SgCellSurfaces; // per box and face: each cell's surface, a byte, laid out as the coverage

uint SgTexelFace(uint info) {
    return info & 7u;
}

bool SgTexelInside(uint info) {
    return (info & SG_TEXEL_INSIDE_BIT) != 0u;
}

uint SgTexelSurface(uint info) {
    return (info >> 4) & 0xFFu;
}

uint2 SgTexelPatch(uint info) {
    return uint2((info >> 12) & 0xFFu, (info >> 20) & 0xFFu);
}

// The box a texel belongs to, from the second word of its info.
uint SgTexelBox(uint infoY) {
    return infoY >> 16;
}

// The coverage cell of a face at a box-space point, clamped onto the face.
uint2 SgCellAt(uint face, float3 boxPoint, float3 halfSize) {
    float2 cell = floor(SgFaceCoordinates(face, boxPoint, halfSize) * (float)SG_COVERAGE_CELLS);
    return min((uint2)max(cell, 0.0), SG_COVERAGE_CELLS - 1u);
}

// The surface a face's cell belongs to, or SG_SURFACE_NONE.
uint SgCellSurface(uint box, uint face, uint2 cell) {
    uint i = cell.y * SG_COVERAGE_CELLS + cell.x;
    uint word = box * SG_COVERAGE_WORDS_PER_BOX + face * SG_COVERAGE_WORDS_PER_FACE + (i >> 2);
    return (_SgCellSurfaces[word] >> (8u * (i & 3u))) & 0xFFu;
}

// The patch a cell belongs to, along each side: the one its centre lies in (FaceSurfaces.PatchOfCell).
uint2 SgPatchOfCell(uint2 cell, uint2 grid) {
    return min(((2u * cell + 1u) * grid) / (2u * SG_COVERAGE_CELLS), grid - 1u);
}

// The first cell of a patch along one side, the first whose centre lies in it (FaceSurfaces.FirstCellOfPatch). The next
// patch's first cell is this one's end.
uint SgFirstCellOfPatch(uint patch, uint patches) {
    return (2u * SG_COVERAGE_CELLS * patch + patches - 1u) / (2u * patches);
}

// A face's first patch entry.
uint SgFacePatches(uint box, uint3 counts, uint face) {
    uint first = _SgBoxPatches[box].x;
    for (uint f = 0u; f < face; f++) {
        uint2 grid = SgFaceGrid(counts, f);
        first += grid.x * grid.y;
    }
    return first;
}

// The texel of a surface in a patch, given the patch's entry, if the patch has one; texel is otherwise the patch's first.
// SG_SURFACE_NONE takes any: the patch's first texel, if it has one.
bool SgPatchTexelOf(uint2 entry, uint surface, out uint texel) {
    uint count = entry.y & 0xFFu;
    texel = entry.x;
    for (uint k = 0u; k < count; k++) {
        uint s = k < 3u ? (entry.y >> (8u * (k + 1u))) & 0xFFu : SgTexelSurface(_SgTexelInfo[entry.x + k].x);
        if (s == surface || surface == SG_SURFACE_NONE) {
            texel = entry.x + k;
            return true;
        }
    }
    return false;
}

// The outside texel for a face's cell: its surface's texel in the cell's patch. A cell that sees a surface always has
// one, since every surface of a patch gets a texel there (TexelLayout). A cell that sees none (a sliver of the mesh its
// coverage missed) takes its patch's first texel: the face texel of a patch that sees nothing. Only a patch with no
// cells at all has no texel; then the box's first stands in, which nothing should ask for.
uint SgOutsideTexel(uint box, uint2 boxTexels, uint face, uint2 cell) {
    uint3 counts = SgTexelCounts(boxTexels);
    uint2 grid = SgFaceGrid(counts, face);
    uint2 patch = SgPatchOfCell(cell, grid);
    uint2 entry = _SgPatchTexels[SgFacePatches(box, counts, face) + patch.y * grid.x + patch.x];
    if ((entry.y & 0xFFu) == 0u) {
        return boxTexels.x;
    }
    uint texel;
    SgPatchTexelOf(entry, SgCellSurface(box, face, cell), texel);
    return texel;
}

// The first texel of a face's inside (open boxes): after the box's outside texels, one per patch.
uint SgInsideFirstTexel(uint box, uint2 boxTexels, uint face) {
    uint3 counts = SgTexelCounts(boxTexels);
    uint first = boxTexels.x + _SgBoxPatches[box].y;
    for (uint f = 0u; f < face; f++) {
        uint2 grid = SgFaceGrid(counts, f);
        first += grid.x * grid.y;
    }
    return first;
}

// The inside texel of a face that contains a box-space point (clamped onto the face).
uint SgInsideTexelAt(uint box, uint2 boxTexels, uint face, float3 boxPoint, float3 halfSize) {
    uint2 grid = SgFaceGrid(SgTexelCounts(boxTexels), face);
    float2 cell = floor(SgFaceCoordinates(face, boxPoint, halfSize) * (float2)grid);
    uint2 index = min((uint2)max(cell, 0.0), grid - 1u);
    return SgInsideFirstTexel(box, boxTexels, face) + index.x + index.y * grid.x;
}

// All of a box's texels: its outside ones, and one per patch inside if it is open.
uint SgBoxTexelCount(uint box, uint2 boxTexels) {
    return _SgBoxPatches[box].y + (SgBoxOpen(boxTexels) ? SgTexelsPerSide(SgTexelCounts(boxTexels)) : 0u);
}

#endif
