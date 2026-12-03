// Noise for the surface generators: from integer hashes, so the same on every GPU, and repeating with the tile, so a
// texture has no seam. uv runs 0 to 1 over the tile.
#ifndef DYNAMIC_TEXTURES_NOISE_INCLUDED
#define DYNAMIC_TEXTURES_NOISE_INCLUDED

// A material's shader declares it in its material buffer instead.
#ifndef DYNAMIC_TEXTURES_SEED_DECLARED
float _Seed;
#endif

uint3 DtPcg(uint3 v) {
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    v ^= v >> 16;
    v.x += v.y * v.z;
    v.y += v.z * v.x;
    v.z += v.x * v.y;
    return v;
}

// Three values 0 to 1 for a cell and a salt.
float3 DtHash(int2 cell, uint salt) {
    uint3 h = DtPcg(uint3(uint2(cell + 0x10000), salt + (uint)_Seed * 7919u));
    return (h >> 8) * (1.0 / 16777216.0);
}

// One value 0 to 1 for a cell and a salt: a third of the work of DtHash.
float DtHash1(int2 cell, uint salt) {
    uint x = (uint)(cell.x + 0x10000) * 1597334677u ^ (uint)(cell.y + 0x10000) * 3812015801u;
    x = (x ^ (salt + (uint)_Seed * 7919u)) * 747796405u + 2891336453u;
    x = ((x >> ((x >> 28) + 4)) ^ x) * 277803737u;
    return (((x >> 22) ^ x) >> 8) * (1.0 / 16777216.0);
}

// More values 0 to 1 from one that was not used otherwise.
float3 DtSpread(float value) {
    return frac(value * float3(1.0, 17.0, 263.0));
}

int2 DtWrap(int2 cell, int2 count) {
    return ((cell % count) + count) % count;
}

// Value noise, -1 to 1, with count cells over the tile.
float DtNoise(float2 uv, int2 count, uint salt) {
    float2 x = uv * count;
    int2 i = (int2)floor(x);
    float2 f = x - i;
    f = f * f * (3.0 - 2.0 * f);
    float a = DtHash(DtWrap(i, count), salt).x;
    float b = DtHash(DtWrap(i + int2(1, 0), count), salt).x;
    float c = DtHash(DtWrap(i + int2(0, 1), count), salt).x;
    float d = DtHash(DtWrap(i + int2(1, 1), count), salt).x;
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y) * 2.0 - 1.0;
}

float DtFbm(float2 uv, int2 count, uint salt, int octaves) {
    float amplitude = 0.5, sum = 0.0;
    for (int k = 0; k < octaves; k++) {
        sum += amplitude * DtNoise(uv, count, salt + (uint)k);
        count *= 2;
        amplitude *= 0.5;
    }
    return sum;
}

// Cells of about a size in metres over a tile of a size in metres, at least one.
int2 DtCells(float2 tile, float2 size) {
    return max((int2)round(tile / size), 1);
}

// Distance to a rectangle with rounded corners, negative inside.
float DtRoundedBox(float2 p, float2 halfSize, float radius) {
    float2 q = abs(p) - halfSize + radius;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
}

#endif
