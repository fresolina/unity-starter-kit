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
    // In uints, which a GPU divides faster than ints: shifted up by whole counts, so that a cell below 0 stays positive.
    return (int2)((uint2)(cell + count * 0x10000) % (uint2)count);
}

// DtWrap for a cell a little outside the tile, as a neighbour of a cell inside it: a compare and a subtraction instead of
// the division. The same cell as DtWrap gives, which it falls back to for a cell further out.
int2 DtWrapNear(int2 cell, int2 count) {
    int2 inside = cell + count * (int2)(cell < 0);
    inside -= count * (int2)(inside >= count);
    return all(inside >= 0 && inside < count) ? inside : DtWrap(cell, count);
}

// Value noise, -1 to 1, with count cells over the tile.
float DtNoise(float2 uv, int2 count, uint salt) {
    float2 x = uv * count;
    int2 i = (int2)floor(x);
    float2 f = x - i;
    f = f * f * (3.0 - 2.0 * f);
    float a = DtHash(DtWrapNear(i, count), salt).x;
    float b = DtHash(DtWrapNear(i + int2(1, 0), count), salt).x;
    float c = DtHash(DtWrapNear(i + int2(0, 1), count), salt).x;
    float d = DtHash(DtWrapNear(i + int2(1, 1), count), salt).x;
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

// How a board was sawn from its trunk: a point's place from the pith, x across the board and y deeper in, for a point x
// across and along the board from the piece's middle. About half the boards are cut from the trunk's side, and show
// nearly straight lines; the others near its middle. A trunk narrows towards its top, so along a board the cut comes
// steadily closer to the pith or further from it, which draws arches that all open one way. h is the piece's random
// values; ringScale widens or narrows its rings. A board without ends swings slowly in and out instead.
float2 DtSawnCut(float x, float along, float pieceLength, bool ends, float3 h, out float ringScale) {
    float3 k = frac(h.y * float3(37.0, 101.0, 419.0));
    float side = h.x < 0.5 ? -1.0 : 1.0;
    float across = x + (k.x < 0.45 ? side * (0.12 + 0.1 * k.y) : (h.x - 0.5) * 0.08);
    float taper = (k.z < 0.5 ? -1.0 : 1.0) * (0.008 + 0.022 * frac(k.z * 2.0));
    float travelled = ends ? along : sin(along / pieceLength * 6.2831853) * pieceLength / 6.2831853;
    ringScale = 0.8 + 0.55 * frac(k.y * 7.0);
    return float2(across, 0.022 + 0.035 * h.y + taper * travelled);
}

// Noise along a line, -1 to 1, with a cell per unit of x.
float DtNoise1(float x, int lane, uint salt) {
    int i = (int)floor(x);
    float f = x - i;
    f = f * f * (3.0 - 2.0 * f);
    return lerp(DtHash1(int2(lane, i), salt), DtHash1(int2(lane, i + 1), salt), f) * 2.0 - 1.0;
}

// The share of late wood, 0 to 1, at a phase counted in rings, soft by about soft. It builds up in each ring and ends
// fairly sharply. No two years are alike: rings differ in width and in strength, or even grain looks like ridges.
float DtLateWood(float phase, int lane, float soft) {
    // Runs of good years and bad: rings from about half to several times the mean width.
    phase += 1.1 * DtNoise1(phase * 0.3, lane, 170);
    float ring = frac(phase);
    float strength = 0.35 + 0.85 * DtHash1(int2(lane, (int)floor(phase)), 171);
    return saturate(smoothstep(0.45, 0.9, ring) * smoothstep(1.0, 0.88 - soft, ring) * strength);
}

// Distance to a rectangle with rounded corners, negative inside.
float DtRoundedBox(float2 p, float2 halfSize, float radius) {
    float2 q = abs(p) - halfSize + radius;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
}

#endif
