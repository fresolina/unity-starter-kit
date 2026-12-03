#ifndef ACURATI_DYNAMIC_SKY_HEMI_OCT
#define ACURATI_DYNAMIC_SKY_HEMI_OCT

// The upper hemisphere on a square, for the sky cache: the zenith in the middle, the horizon round the edge. Encoding is a
// few additions and a divide, no trigonometry, and takes any length of direction.
float2 DSkyHemiOctEncode(float3 d) {
    float2 p = d.xz / max(abs(d.x) + abs(d.y) + abs(d.z), 1e-6);
    return float2(p.x + p.y, p.x - p.y) * 0.5 + 0.5;
}

float3 DSkyHemiOctDecode(float2 uv) {
    float2 e = uv * 2.0 - 1.0;
    float2 p = float2(e.x + e.y, e.x - e.y) * 0.5;
    return normalize(float3(p.x, max(1.0 - abs(p.x) - abs(p.y), 0.0), p.y));
}

#endif
