// Shapes for the per pixel shaders: cheaper than the baked generators' (ProceduralMaterialsShapes.hlsl), and filtered for the size of a
// pixel. reach is the metres across a pixel.
#ifndef PROCEDURAL_MATERIALS_FAST_SHAPES_INCLUDED
#define PROCEDURAL_MATERIALS_FAST_SHAPES_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastNoise.hlsl"

// The cell of a Voronoi scatter that a point lies in, one point in each cell of a grid of count over the tile.
struct DtFastCell {
    float edge;          // metres to the nearest border of the cell
    float2 centre;       // the uv of the cell's point
    float value;         // the cell's random value, 0 to 1
    float2 across;       // the uv of the point of the cell across that border
    float acrossValue;   // and its value
};

// jitter 0 is a grid, 1 scatters each point over its whole cell. The nearest point is looked for among the nine round the pixel
// and the nearest border is the closest bisector to another of the same nine: a border near the pixel is always to one of them,
// which a search around the nearest point, that has to hash its eight neighbours again, does not always find. Cells that are
// longer one way than the other are a scatter in a square grid stretched: the points are picked in cells, and only the distance to
// a border is worked out in metres. uv within one tile of 0 to 1, or a little outside.
DtFastCell DtFastVoronoi(float2 uv, int2 count, float jitter, uint salt) {
    float2 x = uv * count;
    int2 home = (int2)floor(x);
    float2 f = x - home;
    float2 cell = _Tile.xy / count;
    // Each point's place from the pixel in cells, its random value, and its squared distance.
    float2 points[9];
    float values[9];
    float distances[9];
    float best = 1e9;
    int nearest = 0;
    float2 mr = 0.0;
    float mz = 0.0;
    [unroll] for (int j = -1; j <= 1; j++) {
        [unroll] for (int i = -1; i <= 1; i++) {
            int k = (j + 1) * 3 + i + 1;
            float3 h = DtFast3(DtWrapOnce(home + int2(i, j), count), salt);
            float2 r = int2(i, j) + 0.5 + (h.xy - 0.5) * jitter - f;
            float d = dot(r, r);
            points[k] = r;
            values[k] = h.z;
            distances[k] = d;
            if (d < best) {
                best = d;
                nearest = k;
                mr = r;
                mz = h.z;
            }
        }
    }
    // The border to another point is where the pixel is as far from both, in cells: (|r|^2 - |mr|^2) / 2 along the line between the
    // points, whose length in metres is that of the line in cells divided by the cell's size.
    float edge2 = 1e9;
    float2 other = 0.0;
    float oz = 0.0;
    [unroll] for (int k = 0; k < 9; k++) {
        float2 away = (points[k] - mr) / cell;
        float gap = distances[k] - best;
        float border2 = gap * gap / (4.0 * max(dot(away, away), 1e-12));
        if (k != nearest && border2 < edge2) {
            edge2 = border2;
            other = points[k];
            oz = values[k];
        }
    }
    DtFastCell o;
    o.edge = sqrt(edge2);
    o.centre = uv + mr / count;
    o.value = mz;
    o.across = uv + other / count;
    o.acrossValue = oz;
    return o;
}

// A line of a given half width along a distance of zero, such as a crack between two cells: how much of the line a pixel sees,
// and its profile across. A line thinner than a pixel is spread over about one and keeps its area, not its contrast.
struct DtFastLine {
    float shape;    // the line's profile, 0 to 1 whatever its width: its colour
    float cover;    // how much of it the pixel sees, 0 to 1: how strong it is
};

DtFastLine DtFastStripe(float distance, float half, float soft, float reach) {
    float blur = 0.8 * reach;
    float seen = sqrt(half * half + blur * blur);
    DtFastLine o;
    float width = max(soft, blur);
    o.shape = 1.0 - smoothstep(seen - width, seen + width, distance);
    o.cover = half / seen;
    return o;
}

// A dense layer of long thin things, such as grass blades or needles: a grid of long cells turned by an angle, one thing to a
// cell, which the caller draws inside it, so that a layer costs one hash however thick it lies. Layers turned differently lie
// across one another. Each column of cells is shifted along by its own amount, so that no rows show. The grid does not repeat
// with the tile: m is in metres, not wrapped.
struct DtFastStrand {
    int2 cell;      // the cell, to hash
    float s;        // along the cell, -0.5 to 0.5
    float t;        // across it from its middle, in metres
};

DtFastStrand DtFastStrands(float2 m, float angle, float2 size) {
    float2 axis;
    sincos(angle, axis.y, axis.x);
    float2 p = float2(dot(m, axis), dot(m, float2(-axis.y, axis.x)));
    float column = floor(p.y / size.y);
    float along = p.x / size.x + frac(column * 0.6180339 + angle);
    DtFastStrand o;
    o.cell = int2(floor(along), column);
    o.s = frac(along) - 0.5;
    o.t = p.y - (column + 0.5) * size.y;
    return o;
}

#endif
