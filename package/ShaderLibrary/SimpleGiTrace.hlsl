#ifndef SIMPLE_GI_TRACE_INCLUDED
#define SIMPLE_GI_TRACE_INCLUDED

// The compute tracing backend: every ray tests a flat list of boxes. SgTraceRay and SgOccluded are
// the only functions a hardware ray tracing backend replaces; everything else is shared.

#include "Packages/com.acurati.simple-gi/ShaderLibrary/SimpleGiSurfaces.hlsl"

StructuredBuffer<SgBox> _SgBoxes;
StructuredBuffer<uint2> _SgBoxTexels;  // per box: first texel, texel counts, and whether it is open (SgBoxOpen)
StructuredBuffer<uint> _SgBoxCoverage; // per box and face: the depth of its mesh's nearest surface per cell (SgCoverageCell)
uint _SgBoxCount;

struct SgHit {
    float t;     // distance to the hit, or the ray's maximum distance on a miss
    uint box;    // SG_NO_BOX on a miss
    uint face;   // 0..5, or SG_FACE_INSIDE when the ray started inside a closed box
    bool inside; // the ray hit the face from inside an open box
    uint2 cell;  // the face's coverage cell the hit was found in, which names the surface hit (SgOutsideTexel)
};

// The coverage byte of a face's cell: the depth of its nearest surface, or SG_COVERAGE_EMPTY.
uint SgCoverageDepthAt(uint box, uint face, uint2 cell) {
    uint i = cell.y * SG_COVERAGE_CELLS + cell.x;
    uint word = box * SG_COVERAGE_WORDS_PER_BOX + face * SG_COVERAGE_WORDS_PER_FACE + (i >> 2);
    return (_SgBoxCoverage[word] >> (8u * (i & 3u))) & 0xFFu;
}

// The coverage byte of a face's cell at a box-space point.
uint SgCoverageDepth(uint box, uint face, float3 boxPoint, float3 halfSize) {
    return SgCoverageDepthAt(box, face, SgCellAt(face, boxPoint, halfSize));
}

// Where the ray hits box i before tMax. A closed box is solid (SgIntersectBox). An open box stops a ray only at
// its mesh's surfaces as its faces see them: where the ray enters through a face, at the depth of that cell's
// surface (the face's outside), or else at the surface the face it leaves through sees, if that lies ahead of the
// ray's start (reached from behind: the face's inside). A ray starting inside it is stopped only on the way out.
// The cell is the one where the ray crosses the face, so a slanting ray reads it a little off its true path; it is also
// the hit's cell, whose surface's light the hit reads.
bool SgHitBox(uint i, SgBox b, float3 origin, float3 direction, float tMax, out float tHit, out uint face, out bool inside,
    out uint2 cell) {
    tHit = 0.0;
    face = 0u;
    inside = false;
    cell = 0u;
    bool hit = false;
    if (!SgBoxOpen(_SgBoxTexels[i])) {
        float closedHit;
        uint closedFace;
        hit = SgIntersectBox(b, origin, direction, tMax, closedHit, closedFace);
        tHit = closedHit;
        face = closedFace;
        if (hit && face < SG_FACES_PER_BOX) {
            cell = SgCellAt(face, SgToBox(b, origin + direction * tHit), b.halfSize.xyz);
        }
    } else {
        float3 o = SgToBox(b, origin);
        float3 d = SgDirectionToBox(b, direction);
        float3 h = b.halfSize.xyz;
        float3 inverse = float3(1.0 / SgNudge(d.x), 1.0 / SgNudge(d.y), 1.0 / SgNudge(d.z));
        float3 t0 = (-h - o) * inverse;
        float3 t1 = (h - o) * inverse;
        float3 tNear3 = min(t0, t1);
        float3 tFar3 = max(t0, t1);
        float tNear = max(max(tNear3.x, tNear3.y), tNear3.z);
        float tFar = min(min(tFar3.x, tFar3.y), tFar3.z);
        if (tNear <= tFar && tFar > 0.0 && tNear < tMax) {
            float tStart = max(tNear, 0.0);
            float tEnd = min(tFar, tMax);
            if (tNear > 0.0) {
                uint axis = tNear == tNear3.x ? 0u : (tNear == tNear3.y ? 1u : 2u);
                // Travelling along +axis, the ray enters through the -axis face (odd index), and the reverse.
                uint entry = axis * 2u + (SgComponent(d, axis) > 0.0 ? 1u : 0u);
                uint2 entryCell = SgCellAt(entry, o + d * tNear, h);
                uint depth = SgCoverageDepthAt(i, entry, entryCell);
                if (depth != SG_COVERAGE_EMPTY) {
                    float t = (SgCoverageSurface(entry, depth, h) - SgComponent(o, axis)) / SgNudge(SgComponent(d, axis));
                    if (t >= tStart && t <= tEnd) {
                        tHit = t;
                        face = entry;
                        cell = entryCell;
                        hit = true;
                    }
                }
            }
            if (!hit) {
                uint axis = tFar == tFar3.x ? 0u : (tFar == tFar3.y ? 1u : 2u);
                uint exit = axis * 2u + (SgComponent(d, axis) > 0.0 ? 0u : 1u);
                uint2 exitCell = SgCellAt(exit, o + d * tFar, h);
                uint depth = SgCoverageDepthAt(i, exit, exitCell);
                if (depth != SG_COVERAGE_EMPTY) {
                    float t = (SgCoverageSurface(exit, depth, h) - SgComponent(o, axis)) / SgNudge(SgComponent(d, axis));
                    if (t >= tStart && t <= tEnd) {
                        tHit = t;
                        face = exit;
                        inside = true;
                        cell = exitCell;
                        hit = true;
                    }
                }
            }
        }
    }
    return hit;
}

// The nearest box the ray hits before tMax. For closed boxes it mirrors BoxRay.Trace in Runtime/BoxRay.cs.
SgHit SgTraceRay(float3 origin, float3 direction, float tMax) {
    SgHit hit;
    hit.t = tMax;
    hit.box = SG_NO_BOX;
    hit.face = 0u;
    hit.inside = false;
    hit.cell = 0u;
    for (uint i = 0u; i < _SgBoxCount; i++) {
        SgBox b = _SgBoxes[i];
        if (!SgBoxEnabled(b)) {
            continue;
        }
        float t;
        uint face;
        bool inside;
        uint2 cell;
        if (SgHitBox(i, b, origin, direction, hit.t, t, face, inside, cell)) {
            hit.t = t;
            hit.box = i;
            hit.face = face;
            hit.inside = inside;
            hit.cell = cell;
        }
    }
    return hit;
}

// Whether any box blocks the ray before tMax; stops at the first one.
bool SgOccluded(float3 origin, float3 direction, float tMax) {
    for (uint i = 0u; i < _SgBoxCount; i++) {
        SgBox b = _SgBoxes[i];
        if (!SgBoxEnabled(b)) {
            continue;
        }
        float t;
        uint face;
        bool inside;
        uint2 cell;
        if (SgHitBox(i, b, origin, direction, tMax, t, face, inside, cell)) {
            return true;
        }
    }
    return false;
}

#endif
