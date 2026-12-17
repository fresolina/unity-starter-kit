// Shapes that surface generators scatter and cut: distances, and cells round scattered points. All wrap with the tile.
#ifndef PROCEDURAL_MATERIALS_SHAPES_INCLUDED
#define PROCEDURAL_MATERIALS_SHAPES_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsNoise.hlsl"

float2 DtRotate(float2 p, float angle) {
    float s, c;
    sincos(angle, s, c);
    return float2(c * p.x + s * p.y, c * p.y - s * p.x);
}

// Distance from p to the segment from a to b.
float DtSegment(float2 p, float2 a, float2 b) {
    float2 pa = p - a, ba = b - a;
    float t = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-12));
    return length(pa - ba * t);
}

// How many cells round the nearest one are looked at for the nearest border: 2 finds it exactly. A shader that draws in every
// pixel may define 1 before including this, which misses a border only where points are very uneven.
#ifndef DT_VORONOI_REACH
#define DT_VORONOI_REACH 2
#endif

// The cell of a point among scattered points, one in each cell of a grid of count over the tile.
struct DtCell {
    float edge;     // metres to the nearest border of the cell
    float2 local;   // metres from the cell's point
    float2 towards; // the unit vector from there to the nearest border, at right angles to it
    float3 hash;    // the cell's random values
};

// uv runs 0 to 1 over the tile, size is the tile in metres. jitter 0 is a grid, 1 scatters each point over its whole
// cell. The border distance is exact (Inigo Quilez's two passes), so joints and cracks keep their width.
DtCell DtVoronoi(float2 uv, int2 count, float2 size, float jitter, uint salt) {
    float2 x = uv * count;
    int2 home = (int2)floor(x);
    float2 f = x - home;
    float2 cell = size / count;
    float best = 1e9;
    int2 mg = 0;
    float2 mr = 0.0;
    float3 mh = 0.0;
    [loop] for (int j = -1; j <= 1; j++) {
        [loop] for (int i = -1; i <= 1; i++) {
            int2 g = int2(i, j);
            float3 h = DtHash(DtWrap(home + g, count), salt);
            float2 r = (g + 0.5 + (h.xy - 0.5) * jitter - f) * cell;
            float d = dot(r, r);
            if (d < best) {
                best = d;
                mg = g;
                mr = r;
                mh = h;
            }
        }
    }
    float edge = 1e9;
    float2 towards = 0.0;
    [loop] for (int j = -DT_VORONOI_REACH; j <= DT_VORONOI_REACH; j++) {
        [loop] for (int i = -DT_VORONOI_REACH; i <= DT_VORONOI_REACH; i++) {
            int2 g = mg + int2(i, j);
            float3 h = DtHash(DtWrap(home + g, count), salt);
            float2 r = (g + 0.5 + (h.xy - 0.5) * jitter - f) * cell;
            float2 away = r - mr;
            float far = dot(away, away);
            if (far > 1e-8) {
                float border = dot(0.5 * (mr + r), away / sqrt(far));
                if (border < edge) {
                    edge = border;
                    towards = away / sqrt(far);
                }
            }
        }
    }
    DtCell o;
    o.edge = edge;
    o.local = -mr;
    o.towards = towards;
    // Three values for the cell, apart from the point's place (which mh.xy gave). Written per component: as one vector
    // expression the D3D11 compiler dropped the mh.z term, and x was always 0.
    o.hash = float3(mh.z, frac(mh.z * 17.0 + mh.x * 0.37), frac(mh.z * 263.0 + mh.x * 0.71));
    return o;
}

#endif
