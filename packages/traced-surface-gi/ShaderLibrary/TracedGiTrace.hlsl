#ifndef TRACED_SURFACE_GI_TRACE_INCLUDED
#define TRACED_SURFACE_GI_TRACE_INCLUDED

// Rays against the static triangles, in compute (Docs/traced-surface-gi/design.md, Frame step 4). Mirrors GpuBvh.cs: the hierarchy is
// depth-first, each node two uint4, (min.xyz, skip) and (max.xyz, leaf), floats as bits. A ray walks it without a
// stack: into a node's first child (the next node) when it hits the node's box, to its skip link (the node after its
// subtree) when it misses it or has tested a leaf's triangles. Each node is visited at most once, so the loop is bounded
// by the node count. The nearest hit clips the ray as it goes; the first hit stops at any.
//
// No front-to-back order: a stackless walk visits the first child first, whichever is nearer. Ordered traversal, wide
// nodes and quantised bounds are for later, measured (Docs/traced-surface-gi/design.md, Data).

#define TRACED_GI_NO_TRIANGLE 0xFFFFFFFFu

StructuredBuffer<uint4> _TracedGiBvhNodes;
// Per triangle, three: its first vertex, its edge to the second, its edge to the third (xyz).
StructuredBuffer<float4> _TracedGiBvhTriangles;
// The whole scene's nodes: 0 to this. The cells' hierarchies follow (Docs/traced-surface-gi/design.md, Cells), each a range of nodes.
uint _TracedGiBvhNodeCount;
// Per cell, its first node and the node after its last; none when the volume is not split into rooms.
StructuredBuffer<uint2> _TracedGiCellNodes;
uint _TracedGiCellCount;

struct TracedGiHit {
    uint tri;
    float t;
    // Barycentric weights of the triangle's second and third vertices.
    float u;
    float v;
    // The ray struck the side the triangle's normal points away from (Unity winds front faces clockwise).
    bool backFace;
};

bool TracedGiSlab(float3 boxMin, float3 boxMax, float3 origin, float3 inverse, float tMax) {
    float3 t1 = (boxMin - origin) * inverse;
    float3 t2 = (boxMax - origin) * inverse;
    float3 tNear = min(t1, t2);
    float3 tFar = max(t1, t2);
    float near = max(max(tNear.x, tNear.y), max(tNear.z, 0.0));
    float far = min(min(tFar.x, tFar.y), min(tFar.z, tMax));
    return near <= far;
}

// Moller-Trumbore. Returns the distance, or a negative value for no hit within (0, tMax).
float TracedGiIntersect(uint tri, float3 origin, float3 direction, float tMax, out float u, out float v, out bool backFace) {
    float3 v0 = _TracedGiBvhTriangles[tri * 3].xyz;
    float3 e1 = _TracedGiBvhTriangles[tri * 3 + 1].xyz;
    float3 e2 = _TracedGiBvhTriangles[tri * 3 + 2].xyz;
    float3 p = cross(direction, e2);
    float det = dot(e1, p);
    u = 0.0;
    v = 0.0;
    backFace = det < 0.0;
    // One exit: FXC inlines a function with returns inside branches and then warns that its value may be used
    // uninitialized.
    float hit = -1.0;
    if (abs(det) >= 1e-12) {
        float inverseDet = 1.0 / det;
        float3 s = origin - v0;
        u = dot(s, p) * inverseDet;
        float3 q = cross(s, e1);
        v = dot(direction, q) * inverseDet;
        float t = dot(e2, q) * inverseDet;
        bool inside = u >= 0.0 && v >= 0.0 && u + v <= 1.0 && t > 0.0 && t < tMax;
        hit = inside ? t : -1.0;
    }
    return hit;
}

float3 TracedGiInverse(float3 direction) {
    float3 safe = abs(direction) < 1e-12 ? (direction < 0.0 ? -1e-12 : 1e-12) : direction;
    return 1.0 / safe;
}

#if defined(TRACED_GI_MOVABLE_SLAB)
// The closed doors, up to TracedGiVolume.MaxDoorways.
uint _TracedGiSlabCount;
float4 _TracedGiSlabMins[4];
float4 _TracedGiSlabMaxs[4];

bool TracedGiHitsMovableSlab(float3 origin, float3 direction, float tMax) {
    if (_TracedGiSlabCount == 0u || tMax <= 0.001) return false;
    float3 from = origin + direction * 0.001, inverse = TracedGiInverse(direction);
    [loop]
    for (uint i = 0u; i < _TracedGiSlabCount; i++) {
        if (TracedGiSlab(_TracedGiSlabMins[i].xyz, _TracedGiSlabMaxs[i].xyz, from, inverse, tMax - 0.001)) return true;
    }
    return false;
}
#endif

// The nearest triangle the ray hits within tMax, in the hierarchy whose nodes run from root to end. hit.tri is
// TRACED_GI_NO_TRIANGLE for a miss.
bool TracedGiTraceNearestIn(uint root, uint end, float3 origin, float3 direction, float tMax, out TracedGiHit hit) {
    hit.tri = TRACED_GI_NO_TRIANGLE;
    hit.t = tMax;
    hit.u = 0.0;
    hit.v = 0.0;
    hit.backFace = false;
    float3 inverse = TracedGiInverse(direction);
    uint node = root;
    for (uint step = 0; step < end - root && node < end; step++) {
        uint4 a = _TracedGiBvhNodes[node * 2];
        uint4 b = _TracedGiBvhNodes[node * 2 + 1];
        if (!TracedGiSlab(asfloat(a.xyz), asfloat(b.xyz), origin, inverse, hit.t)) {
            node = a.w;
            continue;
        }
        if (b.w == 0u) {
            node++;
            continue;
        }
        uint first = b.w >> 3, count = b.w & 7u;
        for (uint i = first; i < first + count; i++) {
            float u, v;
            bool back;
            float t = TracedGiIntersect(i, origin, direction, hit.t, u, v, back);
            if (t >= 0.0) {
                hit.tri = i;
                hit.t = t;
                hit.u = u;
                hit.v = v;
                hit.backFace = back;
            }
        }
        node = a.w;
    }
    return hit.tri != TRACED_GI_NO_TRIANGLE;
}

// The nearest triangle in the whole scene.
bool TracedGiTraceNearest(float3 origin, float3 direction, float tMax, out TracedGiHit hit) {
    return TracedGiTraceNearestIn(0u, _TracedGiBvhNodeCount, origin, direction, tMax, hit);
}

// The nearest triangle for a ray from a surface in a cell (Docs/traced-surface-gi/design.md, Cells): first among the triangles bordering
// that cell's room; a ray that hits none there has left the room through an opening, and goes on into the whole scene,
// where its first hit is whatever lies beyond the opening. A cell past _TracedGiCellCount (none) traces the whole scene.
bool TracedGiTraceNearestFromCell(uint cell, float3 origin, float3 direction, float tMax, out TracedGiHit hit) {
    // One exit: the compiler cannot follow an out parameter through early returns.
    uint2 range = cell < _TracedGiCellCount ? _TracedGiCellNodes[cell] : uint2(0u, 0u);
    bool found = TracedGiTraceNearestIn(range.x, range.y, origin, direction, tMax, hit);
    if (!found) {
        found = TracedGiTraceNearest(origin, direction, tMax, hit);
    }
#if defined(TRACED_GI_MOVABLE_SLAB)
    if (TracedGiHitsMovableSlab(origin, direction, hit.t)) {
        hit.backFace = true; // An opaque hit without a surface texel.
        found = true;
    }
#endif
    return found;
}

// Whether the ray hits any triangle within tMax in the hierarchy whose nodes run from root to end: a shadow ray, which
// stops at the first hit it finds.
bool TracedGiTraceAnyIn(uint root, uint end, float3 origin, float3 direction, float tMax) {
    float3 inverse = TracedGiInverse(direction);
    uint node = root;
    for (uint step = 0; step < end - root && node < end; step++) {
        uint4 a = _TracedGiBvhNodes[node * 2];
        uint4 b = _TracedGiBvhNodes[node * 2 + 1];
        if (!TracedGiSlab(asfloat(a.xyz), asfloat(b.xyz), origin, inverse, tMax)) {
            node = a.w;
            continue;
        }
        if (b.w == 0u) {
            node++;
            continue;
        }
        uint first = b.w >> 3, count = b.w & 7u;
        for (uint i = first; i < first + count; i++) {
            float u, v;
            bool back;
            if (TracedGiIntersect(i, origin, direction, tMax, u, v, back) >= 0.0) {
                return true;
            }
        }
        node = a.w;
    }
    return false;
}

// Whether the ray hits any triangle within tMax in the whole scene.
bool TracedGiTraceAny(float3 origin, float3 direction, float tMax) {
#if defined(TRACED_GI_MOVABLE_SLAB)
    if (TracedGiHitsMovableSlab(origin, direction, tMax)) {
        return true;
    }
#endif
    return TracedGiTraceAnyIn(0u, _TracedGiBvhNodeCount, origin, direction, tMax);
}

// A shadow ray from a surface in a cell towards a light in lightCell (Docs/traced-surface-gi/design.md, Cells): the triangles bordering the
// surface's room first, any of which shades it; missing them all, it is lit when the light is in that room too, and else
// has left through an opening and goes on into the whole scene. A cell past _TracedGiCellCount (none) traces the whole
// scene.
bool TracedGiTraceAnyFromCell(uint cell, uint lightCell, float3 origin, float3 direction, float tMax) {
    bool inCell = cell < _TracedGiCellCount;
    uint2 range = inCell ? _TracedGiCellNodes[cell] : uint2(0u, 0u);
    bool blocked = TracedGiTraceAnyIn(range.x, range.y, origin, direction, tMax);
    if (!blocked) {
#if defined(TRACED_GI_MOVABLE_SLAB)
        blocked = TracedGiHitsMovableSlab(origin, direction, tMax);
#endif
        if (!blocked && !(inCell && lightCell == cell)) {
            blocked = TracedGiTraceAnyIn(0u, _TracedGiBvhNodeCount, origin, direction, tMax);
        }
    }
    return blocked;
}

// A ray's origin moved off its surface along the normal by a few units in the last place of its coordinates
// (Waechter and Binder, Ray Tracing Gems, chapter 6). Mirrors TracedGiBuilder.OffsetRayOrigin.
float3 TracedGiOffsetRayOrigin(float3 p, float3 n) {
    const float origin = 1.0 / 32.0;
    const float floatScale = 1.0 / 65536.0;
    const float intScale = 256.0;
    int3 ofi = int3(intScale * n);
    float3 pi = asfloat(asint(p) + (p < 0.0 ? -ofi : ofi));
    return abs(p) < origin ? p + floatScale * n : pi;
}

#endif
