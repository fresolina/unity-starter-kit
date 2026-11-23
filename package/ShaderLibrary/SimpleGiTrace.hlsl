#ifndef SIMPLE_GI_TRACE_INCLUDED
#define SIMPLE_GI_TRACE_INCLUDED

// The compute tracing backend: every ray tests a flat list of boxes. SgTraceRay and SgOccluded are
// the only functions a hardware ray tracing backend replaces; everything else is shared.

#include "Packages/com.acurati.simple-gi/ShaderLibrary/SimpleGiBoxes.hlsl"

StructuredBuffer<SgBox> _SgBoxes;
uint _SgBoxCount;

struct SgHit {
    float t;   // distance to the hit, or the ray's maximum distance on a miss
    uint box;  // SG_NO_BOX on a miss
    uint face; // 0..5, or SG_FACE_INSIDE when the ray started inside the box
};

// The nearest box the ray hits before tMax. Mirrors BoxRay.Trace in Runtime/BoxRay.cs.
SgHit SgTraceRay(float3 origin, float3 direction, float tMax) {
    SgHit hit;
    hit.t = tMax;
    hit.box = SG_NO_BOX;
    hit.face = 0u;
    for (uint i = 0u; i < _SgBoxCount; i++) {
        SgBox b = _SgBoxes[i];
        if (!SgBoxEnabled(b)) {
            continue;
        }
        float t;
        uint face;
        if (SgIntersectBox(b, origin, direction, hit.t, t, face)) {
            hit.t = t;
            hit.box = i;
            hit.face = face;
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
        if (SgIntersectBox(b, origin, direction, tMax, t, face)) {
            return true;
        }
    }
    return false;
}

#endif
