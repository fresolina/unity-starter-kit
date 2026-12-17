// Where the stones of StoneGenerator lie, shared by the baked and the per pixel shader. Courses of one height; in each,
// joints at every module (half a module further along in every other course), and between two such joints one stone,
// two side by side, or one beside two on top of each other.
//
// Include after ProceduralMaterialsNoise.hlsl, with _Stone declared: module width and height, joint, depth.
#ifndef PROCEDURAL_MATERIALS_STONE_LAYOUT_INCLUDED
#define PROCEDURAL_MATERIALS_STONE_LAYOUT_INCLUDED

struct DtStone {
    int2 cell;          // the module: along the course and the course
    int part;           // the stone within it, 0 to 2
    float2 local;       // metres from the stone's middle
    float2 size;        // the stone's width and height, the joint left out
};

// p in metres, moved by the outline's unevenness. wrap is the tile's count of modules and courses, or 0 for a wall
// without repeats.
DtStone DtStoneAt(float2 p, int2 wrap) {
    DtStone s;
    float row = floor(p.y / _Stone.y);
    float x = p.x / _Stone.x + 0.5 * ((int)row & 1);
    s.cell = int2((int)floor(x), (int)row);
    int2 id = wrap.x > 0 ? DtWrap(s.cell, max(wrap, 1)) : s.cell;
    float3 h = DtHash(id, 11);
    // From the module's lower left corner.
    float2 q = float2(frac(x) * _Stone.x, p.y - row * _Stone.y);
    float2 low = 0.0, high = _Stone.xy;
    s.part = 0;
    if (h.x > 0.3) {
        // Split across, well off the middle, so that a wall that ends half way along a module does not end in a
        // sliver of a stone. The joint leans.
        float share = h.y < 0.5 ? 0.28 + 0.14 * h.y : 0.65 + 0.14 * (h.y - 0.5);
        float cut = share * _Stone.x + (h.z - 0.5) * 0.25 * (q.y - 0.5 * _Stone.y);
        bool right = q.x > cut;
        if (right) {
            low.x = cut;
            s.part = 1;
        } else {
            high.x = cut;
        }
        // The longer of the two sometimes holds two small stones on top of each other.
        if (h.x > 0.68 && (share > 0.5) != right) {
            float up = (0.4 + 0.2 * frac(h.x * 31.0)) * _Stone.y + (frac(h.y * 57.0) - 0.5) * 0.2 * (q.x - 0.5 * (low.x + high.x));
            if (q.y > up) {
                low.y = up;
                s.part = 2;
            } else {
                high.y = up;
            }
        }
    }
    s.size = high - low - _Stone.z;
    s.local = q - 0.5 * (low + high);
    return s;
}

#endif
