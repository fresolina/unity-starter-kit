// Noise for the per pixel shaders, cheaper than the baked textures' (DynamicTexturesNoise.hlsl): a hash on floats,
// which a GPU runs at full rate, and a wrap by compare instead of by division. It
// is computed, so it has no table, texture or repeat to show, and the same on every GPU. Lattice noise is
// still smooth between its cells: a shader that wants a sharp grain puts several octaves of it, or a threshold, on top.
#ifndef DYNAMIC_TEXTURES_FAST_NOISE_INCLUDED
#define DYNAMIC_TEXTURES_FAST_NOISE_INCLUDED

// The cell's wrapped x and y, for a cell at most one count outside 0 to count.
int2 DtWrapOnce(int2 cell, int2 count) {
    return int2(cell.x < 0 ? cell.x + count.x : (cell.x >= count.x ? cell.x - count.x : cell.x),
        cell.y < 0 ? cell.y + count.y : (cell.y >= count.y ? cell.y - count.y : cell.y));
}

// A hash on floats (after Dave Hoskins' hash without sine), which a GPU runs at full rate: its 32 bit integer multiplies run
// at a quarter of it. A cell and a salt give a point on the plane that is far from the next salt's.
float2 DtFastPoint(int2 cell, uint salt) {
    return float2(cell) + float2(salt * 17.0 + (uint)_Seed * 53.0, salt * 31.0 + (uint)_Seed * 29.0);
}

// One value 0 to 1 for a lattice cell and a salt. The cell is taken as it is: wrap it first.
float DtFast1(int2 cell, uint salt) {
    float3 p3 = frac(DtFastPoint(cell, salt).xyx * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

// Three values 0 to 1.
float3 DtFast3(int2 cell, uint salt) {
    float3 p3 = frac(DtFastPoint(cell, salt).xyx * float3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yxz + 33.33);
    return frac((p3.xxy + p3.yzz) * p3.zyx);
}

// Value noise, -1 to 1, repeating over the tile with count cells. uv within one tile of 0 to 1, or a little outside.
float DtFastNoise(float2 uv, int2 count, uint salt) {
    float2 x = uv * count;
    float2 fl = floor(x);
    float2 f = x - fl;
    f = f * f * (3.0 - 2.0 * f);
    // The cell and the next one, each wrapped once.
    int2 i0 = DtWrapOnce((int2)fl, count);
    int2 i1 = int2(i0.x + 1 >= count.x ? 0 : i0.x + 1, i0.y + 1 >= count.y ? 0 : i0.y + 1);
    float a = DtFast1(i0, salt);
    float b = DtFast1(int2(i1.x, i0.y), salt);
    float c = DtFast1(int2(i0.x, i1.y), salt);
    float d = DtFast1(i1, salt);
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y) * 2.0 - 1.0;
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
// pixel, which softens the edge by as much. Returns 0 to 1.
float DtFastDots(float2 uv, int2 count, uint salt, float share, float size, float reach) {
    float2 x = uv * count;
    int2 i = (int2)floor(x);
    float2 f = x - i;
    float3 h = DtFast3(DtWrapOnce(i, count), salt);
    float2 cell = _Tile.xy / count;
    float radius = size * (0.4 + 0.6 * h.z / share) * min(cell.x, cell.y);
    float distance = length((f - (0.3 + 0.4 * h.xy)) * cell);
    float soft = max(0.6 * reach, 0.3 * radius);
    return step(h.z, share) * (1.0 - smoothstep(radius - soft, radius + soft, distance));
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
        sum += amplitude * smoothstep(1.5 * reach, 4.0 * reach, cell) * DtFastNoise(uv, count, salt + (uint)k);
        count *= 2;
        amplitude *= persistence;
    }
    return sum;
}

#endif
