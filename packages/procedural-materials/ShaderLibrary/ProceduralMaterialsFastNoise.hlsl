// Noise for the per pixel shaders, cheaper than the baked textures' (ProceduralMaterialsNoise.hlsl): a hash on floats,
// which a GPU runs at full rate, and a wrap by compare instead of by division. It
// is computed, so it has no table, texture or repeat to show, and the same on every GPU. Lattice noise is
// still smooth between its cells: a shader that wants a sharp grain puts several octaves of it, or a threshold, on top.
#ifndef PROCEDURAL_MATERIALS_FAST_NOISE_INCLUDED
#define PROCEDURAL_MATERIALS_FAST_NOISE_INCLUDED

// The cell's wrapped x and y, for a cell at most one count outside 0 to count.
int2 DtWrapOnce(int2 cell, int2 count) {
    return int2(cell.x < 0 ? cell.x + count.x : (cell.x >= count.x ? cell.x - count.x : cell.x),
        cell.y < 0 ? cell.y + count.y : (cell.y >= count.y ? cell.y - count.y : cell.y));
}

// Hashes on floats, which a GPU runs at full rate: its 32 bit integer multiplies run at a quarter of it.
//
// The cheap one: a cell, the salt and the seed make one number, which two squarings spread over 0 to about 2400, and its
// fraction is the value. It is as even and as free of patterns as a good hash (the same share of values in every tenth, no
// pull between a cell and its neighbours) for lattices up to about 640 cells across. Past that a float cannot tell the
// cells apart and the values repeat: DtFast1Fine below does not, at twice the cost.
float DtFastChain(int2 cell, uint salt) {
    float phase = frac(salt * 0.3183099 + (uint)_Seed * 0.618034);
    float n = frac(dot(float2(cell), float2(0.7548777, 0.5698403)) + phase);
    n *= n + 33.33;
    return 2.0 * n * n;
}

// One value 0 to 1 for a lattice cell and a salt. The cell is taken as it is: wrap it first.
float DtFast1(int2 cell, uint salt) {
    return frac(DtFastChain(cell, salt));
}

// Two and three values 0 to 1 for the same cell: the number scaled by other irrational numbers, which at its size gives each a
// fraction of its own, as unrelated to the others' as the values of two cells are.
float2 DtFast2(int2 cell, uint salt) {
    return frac(DtFastChain(cell, salt) * float2(1.0, 0.6180339));
}

float3 DtFast3(int2 cell, uint salt) {
    return frac(DtFastChain(cell, salt) * float3(1.0, 0.6180339, 0.4142136));
}

// A hash for lattices of any size (after Dave Hoskins' hash without sine): the cell and salt make a point on the plane
// whose fraction is taken on each axis, so that cells thousands across still differ.
float DtFast1Fine(int2 cell, uint salt) {
    float2 point2 = float2(cell) + float2(salt * 17.0 + (uint)_Seed * 53.0, salt * 31.0 + (uint)_Seed * 29.0);
    float3 p3 = frac(point2.xyx * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

// The cells of a noise around a point: the cell and the next one each way, wrapped once, and where in it the point lies,
// eased so that the noise has no creases at the cells' edges. uv within one tile of 0 to 1, or a little outside.
struct DtLattice {
    int2 i0;
    int2 i1;
    float2 f;
};

DtLattice DtFastLattice(float2 uv, int2 count) {
    float2 x = uv * count;
    float2 fl = floor(x);
    DtLattice l;
    l.f = x - fl;
    l.f = l.f * l.f * (3.0 - 2.0 * l.f);
    l.i0 = DtWrapOnce((int2)fl, count);
    l.i1 = int2(l.i0.x + 1 >= count.x ? 0 : l.i0.x + 1, l.i0.y + 1 >= count.y ? 0 : l.i0.y + 1);
    return l;
}

// The four corners' values to one, -1 to 1.
float DtFastBlend(DtLattice l, float a, float b, float c, float d) {
    return lerp(lerp(a, b, l.f.x), lerp(c, d, l.f.x), l.f.y) * 2.0 - 1.0;
}

float2 DtFastBlend2(DtLattice l, float2 a, float2 b, float2 c, float2 d) {
    return lerp(lerp(a, b, l.f.x), lerp(c, d, l.f.x), l.f.y) * 2.0 - 1.0;
}

// Value noise, -1 to 1, repeating over the tile with count cells (up to 640 across: see DtFastChain).
float DtFastNoise(float2 uv, int2 count, uint salt) {
    DtLattice l = DtFastLattice(uv, count);
    return DtFastBlend(l, DtFast1(l.i0, salt), DtFast1(int2(l.i1.x, l.i0.y), salt), DtFast1(int2(l.i0.x, l.i1.y), salt), DtFast1(l.i1, salt));
}

// Two noises, each -1 to 1, on the same lattice: they have the same cells, and in them unrelated values. It costs little more than
// one noise, and saves a second one for two fields that can have cells of the same size.
float2 DtFastNoise2(float2 uv, int2 count, uint salt) {
    DtLattice l = DtFastLattice(uv, count);
    return DtFastBlend2(l, DtFast2(l.i0, salt), DtFast2(int2(l.i1.x, l.i0.y), salt), DtFast2(int2(l.i0.x, l.i1.y), salt), DtFast2(l.i1, salt));
}

// Value noise for lattices of any size.
float DtFastNoiseFine(float2 uv, int2 count, uint salt) {
    DtLattice l = DtFastLattice(uv, count);
    return DtFastBlend(l, DtFast1Fine(l.i0, salt), DtFast1Fine(int2(l.i1.x, l.i0.y), salt), DtFast1Fine(int2(l.i0.x, l.i1.y), salt), DtFast1Fine(l.i1, salt));
}

float DtFastFbm(float2 uv, int2 count, uint salt, int octaves) {
    float amplitude = 0.5, sum = 0.0;
    [unroll] for (int k = 0; k < octaves; k++) {
        sum += amplitude * DtFastNoise(uv, count, salt + (uint)k);
        count *= 2;
        amplitude *= 0.5;
    }
    return sum;
}

// Round specks scattered over the tile: one in a cell at most, with its centre and radius from the cell's hash, so it
// stays inside the cell and no neighbour is looked at. Crisp where noise is soft, and without the lattice's slants. count
// cells over the tile, share of cells with a speck, size its largest radius in cells (up to 0.3), reach the metres across a
// pixel. The edge is as soft as the pixel is wide, and a speck smaller than a pixel keeps its area and not its contrast: it is
// spread over about a pixel, so that it does not blink as it crosses the pixel centres when the camera moves, as a speck that is
// only sampled does. Returns 0 to 1.
float DtFastDots(float2 uv, int2 count, uint salt, float share, float size, float reach) {
    float2 x = uv * count;
    int2 i = (int2)floor(x);
    float2 f = x - i;
    float3 h = DtFast3(DtWrapOnce(i, count), salt);
    float2 cell = _Tile.xy / count;
    float radius = size * (0.4 + 0.6 * h.z / share) * min(cell.x, cell.y);
    float distance = length((f - (0.3 + 0.4 * h.xy)) * cell);
    // What a pixel sees of it: the speck widened by the filter, with as much of its contrast as its area is of the widened one.
    float blur = 0.8 * reach;
    float seen = sqrt(radius * radius + blur * blur);
    float kept = radius * radius / (radius * radius + 1.2 * blur * blur);
    float soft = max(blur, 0.3 * radius);
    return step(h.z, share) * kept * (1.0 - smoothstep(seen - soft, seen + soft, distance));
}

// Noise with as many octaves as the eye can tell apart: an octave whose cells are under two pixels is left out, and the one
// before fades in, so that there is always detail at the size of a pixel, however close the camera comes, and nothing that
// would shimmer. reach is the metres across a pixel; persistence how much of each octave is kept for the next (0.5 is the
// fractal sum above, more keeps the fine grain strong). About -1 to 1.
float DtFastFbmReach(float2 uv, int2 count, uint salt, int octaves, float reach, float persistence) {
    float amplitude = 1.0 - persistence, sum = 0.0;
    [loop] for (int k = 0; k < octaves; k++) {
        float cell = _Tile.x / count.x;
        if (cell < 1.5 * reach) {
            break;
        }
        float fade = smoothstep(1.5 * reach, 4.0 * reach, cell);
        // Past 640 cells across the cheap hash runs out of different values.
        float n;
        if (max(count.x, count.y) <= 640) {
            n = DtFastNoise(uv, count, salt + (uint)k);
        } else {
            n = DtFastNoiseFine(uv, count, salt + (uint)k);
        }
        sum += amplitude * fade * n;
        count *= 2;
        amplitude *= persistence;
    }
    return sum;
}

#endif
