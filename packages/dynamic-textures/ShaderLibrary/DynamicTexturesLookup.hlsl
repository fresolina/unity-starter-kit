// A table for the per pixel shaders' noise, in place of a hash: 0 to 255 in a random order, which a shader reads from a
// constant array. A lattice value is two or three reads of it, where a hash computed in the pixel is dozens of
// operations, and nothing is drawn into a texture to be read back at a lower resolution than the pattern has.
#ifndef DYNAMIC_TEXTURES_LOOKUP_INCLUDED
#define DYNAMIC_TEXTURES_LOOKUP_INCLUDED

static const uint DT_PERMUTATION[256] = {
    238u, 228u, 163u, 225u, 52u, 117u, 69u, 139u, 24u, 104u, 232u, 68u, 248u, 27u, 180u, 193u,
    25u, 96u, 164u, 58u, 156u, 206u, 8u, 71u, 5u, 223u, 6u, 241u, 19u, 91u, 251u, 247u,
    242u, 176u, 28u, 53u, 4u, 14u, 39u, 236u, 105u, 147u, 123u, 150u, 240u, 67u, 210u, 255u,
    172u, 203u, 61u, 181u, 254u, 50u, 214u, 187u, 113u, 224u, 65u, 190u, 89u, 170u, 72u, 192u,
    141u, 205u, 45u, 34u, 114u, 191u, 231u, 107u, 208u, 155u, 217u, 234u, 186u, 3u, 79u, 198u,
    149u, 216u, 30u, 154u, 153u, 157u, 93u, 22u, 21u, 131u, 86u, 10u, 177u, 159u, 246u, 33u,
    243u, 219u, 98u, 151u, 133u, 20u, 87u, 253u, 59u, 144u, 233u, 161u, 237u, 11u, 2u, 129u,
    143u, 115u, 111u, 235u, 85u, 64u, 218u, 102u, 199u, 42u, 17u, 230u, 88u, 130u, 173u, 31u,
    134u, 158u, 212u, 121u, 165u, 182u, 101u, 201u, 92u, 229u, 169u, 106u, 51u, 44u, 152u, 252u,
    37u, 128u, 127u, 175u, 145u, 97u, 211u, 81u, 0u, 118u, 194u, 168u, 213u, 116u, 77u, 32u,
    245u, 138u, 43u, 220u, 132u, 13u, 40u, 200u, 227u, 108u, 204u, 66u, 36u, 221u, 120u, 174u,
    122u, 82u, 9u, 16u, 7u, 46u, 140u, 197u, 80u, 26u, 112u, 136u, 162u, 185u, 100u, 78u,
    74u, 222u, 239u, 183u, 103u, 146u, 56u, 84u, 63u, 196u, 83u, 62u, 189u, 109u, 38u, 125u,
    54u, 167u, 209u, 188u, 15u, 244u, 171u, 49u, 110u, 35u, 226u, 166u, 202u, 124u, 178u, 99u,
    57u, 73u, 119u, 126u, 179u, 215u, 55u, 75u, 48u, 142u, 18u, 60u, 249u, 90u, 1u, 135u,
    41u, 47u, 148u, 95u, 76u, 160u, 207u, 94u, 70u, 29u, 195u, 250u, 184u, 12u, 23u, 137u
};

// The cell's wrapped x and y, for a cell at most one count outside 0 to count.
int2 DtWrapOnce(int2 cell, int2 count) {
    return cell + count * ((int2)(cell < 0) - (int2)(cell >= count));
}

// Three values 0 to 1 for a lattice cell and a salt, the same on every GPU. The cell is taken as it is: wrap it first.
float3 DtLookup3(int2 cell, uint salt) {
    uint s = salt * 31u + (uint)_Seed * 7919u;
    uint a = DT_PERMUTATION[(uint)(cell.x + 0x1000) + s & 255u];
    uint b = DT_PERMUTATION[a + (uint)(cell.y + 0x1000) + s * 3u & 255u];
    uint c = DT_PERMUTATION[b + (uint)(cell.x + 0x1000) & 255u];
    uint d = DT_PERMUTATION[c + (uint)(cell.y + 0x1000) & 255u];
    return float3(b, c, d) * (1.0 / 255.0);
}

float DtLookup1(int2 cell, uint salt) {
    uint s = salt * 31u + (uint)_Seed * 7919u;
    uint a = DT_PERMUTATION[(uint)(cell.x + 0x1000) + s & 255u];
    return DT_PERMUTATION[a + (uint)(cell.y + 0x1000) + s * 3u & 255u] * (1.0 / 255.0);
}

// Value noise, -1 to 1, repeating over the tile with count cells, from the table. uv within one tile of 0 to 1.
float DtLookupNoise(float2 uv, int2 count, uint salt) {
    float2 x = uv * count;
    int2 i = (int2)floor(x);
    float2 f = x - i;
    f = f * f * (3.0 - 2.0 * f);
    float a = DtLookup1(DtWrapOnce(i, count), salt);
    float b = DtLookup1(DtWrapOnce(i + int2(1, 0), count), salt);
    float c = DtLookup1(DtWrapOnce(i + int2(0, 1), count), salt);
    float d = DtLookup1(DtWrapOnce(i + int2(1, 1), count), salt);
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y) * 2.0 - 1.0;
}

float DtLookupFbm(float2 uv, int2 count, uint salt, int octaves) {
    float amplitude = 0.5, sum = 0.0;
    [unroll] for (int k = 0; k < octaves; k++) {
        sum += amplitude * DtLookupNoise(uv, count, salt + (uint)k);
        count *= 2;
        amplitude *= 0.5;
    }
    return sum;
}

#endif
