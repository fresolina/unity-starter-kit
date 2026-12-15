// Noise for the per pixel shaders, cheaper than the baked textures' (DynamicTexturesNoise.hlsl): a hash of one integer
// multiplication round a word, which is a quarter of the work of DtPcg, and a wrap by compare instead of by division. It
// is computed, so it has no table, texture or repeat to show, and the same on every GPU. Lattice noise is
// still smooth between its cells: a shader that wants a sharp grain puts several octaves of it, or a threshold, on top.
#ifndef DYNAMIC_TEXTURES_FAST_NOISE_INCLUDED
#define DYNAMIC_TEXTURES_FAST_NOISE_INCLUDED

// The cell's wrapped x and y, for a cell at most one count outside 0 to count.
int2 DtWrapOnce(int2 cell, int2 count) {
    return cell + count * ((int2)(cell < 0) - (int2)(cell >= count));
}

uint DtFastHash(int2 cell, uint salt) {
    uint h = (uint)(cell.x + 0x1000) * 0x9E3779B1u ^ (uint)(cell.y + 0x1000) * 0x85EBCA77u
        ^ (salt + (uint)_Seed * 7919u) * 0xC2B2AE3Du;
    h ^= h >> 15;
    h *= 0x2C1B3C6Du;
    h ^= h >> 12;
    h *= 0x297A2D39u;
    h ^= h >> 15;
    return h;
}

// One value 0 to 1 for a lattice cell and a salt. The cell is taken as it is: wrap it first.
float DtFast1(int2 cell, uint salt) {
    return (DtFastHash(cell, salt) >> 8) * (1.0 / 16777216.0);
}

// Three values 0 to 1 (ten bits each).
float3 DtFast3(int2 cell, uint salt) {
    uint h = DtFastHash(cell, salt);
    return float3(h & 1023u, (h >> 10) & 1023u, h >> 20) * (1.0 / 1023.0);
}

// Value noise, -1 to 1, repeating over the tile with count cells. uv within one tile of 0 to 1, or a little outside.
float DtFastNoise(float2 uv, int2 count, uint salt) {
    float2 x = uv * count;
    int2 i = (int2)floor(x);
    float2 f = x - i;
    f = f * f * (3.0 - 2.0 * f);
    float a = DtFast1(DtWrapOnce(i, count), salt);
    float b = DtFast1(DtWrapOnce(i + int2(1, 0), count), salt);
    float c = DtFast1(DtWrapOnce(i + int2(0, 1), count), salt);
    float d = DtFast1(DtWrapOnce(i + int2(1, 1), count), salt);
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
