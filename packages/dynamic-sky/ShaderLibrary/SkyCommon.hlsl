#ifndef ACURATI_DYNAMIC_SKY_COMMON
#define ACURATI_DYNAMIC_SKY_COMMON

// The atmosphere and the look-up table atlas of Dynamic Sky (Docs/dynamic-sky/design.md). Plain HLSL, no pipeline includes.
// The atlas layout mirrors SkyAtlasLayout.cs: change them together.

#define DSKY_PI 3.14159265359

#define DSKY_ATLAS_SIZE float2(512.0, 256.0)
#define DSKY_RECT_TRANSMITTANCE float4(0.0, 0.0, 256.0, 64.0)
#define DSKY_RECT_MULTISCATTER float4(256.0, 0.0, 32.0, 32.0)
#define DSKY_RECT_SKYVIEW_SUN float4(0.0, 64.0, 192.0, 96.0)
#define DSKY_RECT_SKYVIEW_MOON float4(192.0, 64.0, 192.0, 96.0)
#define DSKY_RECT_AIRMAP float4(384.0, 64.0, 128.0, 128.0)

// Sampled in full precision, said outright: a mobile GPU otherwise reads it in half, and the Quest's then multiplied the
// scaled tables by a light's irradiance before taking the scale off, past the largest half float (a white sky).
Texture2D<float4> _DSky_Atlas;
SamplerState sampler_DSkyLinearClamp;

float4 _DSky_Planet;   // x planet radius, y atmosphere top radius, z observer distance from the centre (km), w Mie anisotropy
float4 _DSky_Rayleigh; // rgb Rayleigh scattering per km at the ground, w its scale height
float4 _DSky_Mie;      // x Mie scattering, y Mie absorption per km at the ground, z ozone layer centre, w its half width (km)
float4 _DSky_Ozone;    // rgb ozone absorption per km at its peak, w the Mie scale height
float _DSky_GroundAlbedo;

// The multiple scattering and the sky views are radiance per unit of a light's irradiance, tiny in a twilight: in half
// floats as they are, a sky with the sun some degrees down stepped through a few colours in blocks. They are stored
// times this, which leaves room for the glow round a light (a few units at most).
#define DSKY_TABLE_SCALE 4096.0

float2 DSkyTileUv(float4 rect, float2 uv) {
    return (rect.xy + 0.5 + uv * (rect.zw - 1.0)) / DSKY_ATLAS_SIZE;
}

float4 DSkyFetch(float4 rect, float2 uv) {
    return _DSky_Atlas.SampleLevel(sampler_DSkyLinearClamp, DSkyTileUv(rect, saturate(uv)), 0);
}

struct DSkyMedium {
    float3 scatR;
    float scatM;
    float3 scat;
    float3 ext;
};

DSkyMedium DSkySampleMedium(float radius) {
    float h = max(radius - _DSky_Planet.x, 0.0);
    float dR = exp(-h / _DSky_Rayleigh.w);
    float dM = exp(-h / _DSky_Ozone.w);
    float dO = max(0.0, 1.0 - abs(h - _DSky_Mie.z) / _DSky_Mie.w);
    DSkyMedium m;
    m.scatR = _DSky_Rayleigh.rgb * dR;
    m.scatM = _DSky_Mie.x * dM;
    m.scat = m.scatR + m.scatM;
    m.ext = m.scat + _DSky_Mie.y * dM + _DSky_Ozone.rgb * dO;
    return m;
}

// The smallest positive distance at which the ray meets the sphere of the radius round the origin, or -1.
float DSkyRaySphere(float3 ro, float3 rd, float radius) {
    float b = dot(ro, rd);
    float c = dot(ro, ro) - radius * radius;
    float disc = b * b - c;
    if (disc < 0.0) {
        return -1.0;
    }
    float s = sqrt(disc);
    float t0 = -b - s;
    float t1 = -b + s;
    return t0 > 0.0 ? t0 : (t1 > 0.0 ? t1 : -1.0);
}

// Steps along a ray of tMax, closer together near its start where the air is dense: step i of n.
float DSkyStep(int i, int n, float tMax, out float ds) {
    float u0 = (float)i / n;
    float u1 = (float)(i + 1) / n;
    float s0 = tMax * u0 * u0;
    float s1 = tMax * u1 * u1;
    ds = s1 - s0;
    return 0.5 * (s0 + s1);
}

// The transmittance table's parameters (Hillaire 2020): the view height and the cosine of the view's zenith angle, with
// the angle spent where the path through the air changes most.
void DSkyTransUvToParams(float2 uv, out float viewHeight, out float mu) {
    float rb = _DSky_Planet.x;
    float rt = _DSky_Planet.y;
    float h = sqrt(rt * rt - rb * rb);
    float rho = h * uv.y;
    viewHeight = sqrt(rho * rho + rb * rb);
    float dMin = rt - viewHeight;
    float dMax = rho + h;
    float d = dMin + uv.x * (dMax - dMin);
    mu = d == 0.0 ? 1.0 : (h * h - rho * rho - d * d) / (2.0 * viewHeight * d);
    mu = clamp(mu, -1.0, 1.0);
}

float2 DSkyTransParamsToUv(float viewHeight, float mu) {
    float rb = _DSky_Planet.x;
    float rt = _DSky_Planet.y;
    float h = sqrt(rt * rt - rb * rb);
    float rho = sqrt(max(0.0, viewHeight * viewHeight - rb * rb));
    float disc = viewHeight * viewHeight * (mu * mu - 1.0) + rt * rt;
    float d = max(0.0, -viewHeight * mu + sqrt(max(disc, 0.0)));
    float dMin = rt - viewHeight;
    float dMax = rho + h;
    return float2((d - dMin) / max(dMax - dMin, 1e-5), rho / h);
}

// The share of light that gets from the top of the atmosphere to a point at a distance (km) from the centre, along
// a direction at the cosine mu from its zenith.
float3 DSkyTransmittance(float radius, float mu) {
    return DSkyFetch(DSKY_RECT_TRANSMITTANCE, DSkyTransParamsToUv(radius, mu)).rgb;
}

float2 DSkyMultiScatterUv(float cosSun, float radius) {
    float h = saturate((radius - _DSky_Planet.x) / (_DSky_Planet.y - _DSky_Planet.x));
    return float2(saturate(cosSun * 0.5 + 0.5), h);
}

float DSkyPhaseRayleigh(float c) {
    return 3.0 / (16.0 * DSKY_PI) * (1.0 + c * c);
}

// Cornette and Shanks's improvement of Henyey-Greenstein.
float DSkyPhaseMie(float c, float g) {
    float k = 3.0 / (8.0 * DSKY_PI) * (1.0 - g * g) / (2.0 + g * g);
    return k * (1.0 + c * c) / pow(max(1.0 + g * g - 2.0 * g * c, 1e-4), 1.5);
}

// The sky-view tile's parameters: the angle above the horizon, spent near the horizon, and the angle round from the
// light, spent near the light, where the sky changes fastest.
float2 DSkyViewParamsToUv(float elevation, float azimuth) {
    return float2(sqrt(max(azimuth, 0.0) / DSKY_PI), sqrt(max(elevation, 0.0) / (0.5 * DSKY_PI)));
}

void DSkyViewUvToParams(float2 uv, out float elevation, out float azimuth) {
    azimuth = uv.x * uv.x * DSKY_PI;
    elevation = uv.y * uv.y * 0.5 * DSKY_PI;
}

// acos of an x in [0, 1], to 0.0002 radians: a square root and a cubic. Right at 0, and in proportion near 1, where the
// sky-view's table spends its texels.
float DSkyAcos01(float x) {
    return sqrt(1.0 - x) * (0.5 * DSKY_PI + x * (-0.2121144 + x * (0.0742610 - 0.0187293 * x)));
}

// The sky's radiance towards a direction from the tile of a light, per unit of the light's irradiance.
float3 DSkyScatter(float4 rect, float3 lightDir, float3 dir) {
    float elevation = 0.5 * DSKY_PI - DSkyAcos01(saturate(dir.y));
    float2 dh = dir.xz;
    float2 lh = lightDir.xz;
    float ld = dot(dh, dh);
    float ll = dot(lh, lh);
    float cphi = (ld > 1e-8 && ll > 1e-8) ? clamp(dot(dh, lh) * rsqrt(ld * ll), -1.0, 1.0) : 1.0;
    float turn = DSkyAcos01(abs(cphi));
    float azimuth = cphi >= 0.0 ? turn : DSKY_PI - turn;
    return DSkyFetch(rect, DSkyViewParamsToUv(elevation, azimuth)).rgb * (1.0 / DSKY_TABLE_SCALE);
}

// The air map's layout: the upper hemisphere on a square, the zenith in the middle and the horizon round the edge, as
// an octahedron's upper half, but with the height replaced by its square root, which spends the texels near the
// horizon, where the air changes fastest. dir is of length one; below the horizon it reads the horizon's.
float2 DSkyAirMapUv(float3 dir) {
    float rise = sqrt(saturate(dir.y));
    float2 p = dir.xz / max(abs(dir.x) + abs(dir.z) + rise, 1e-6);
    return float2(p.x + p.y, p.x - p.y) * 0.5 + 0.5;
}

// The direction a point of the air map holds: DSkyAirMapUv turned round. The horizontal part is the square root of the
// height times reach, and the two make a direction of length one.
float3 DSkyAirMapDirection(float2 uv) {
    float2 e = uv * 2.0 - 1.0;
    float2 p = float2(e.x + e.y, e.x - e.y) * 0.5;
    float along = length(p);
    if (along < 1e-5) {
        return float3(0.0, 1.0, 0.0);
    }
    float reach = along / max(1.0 - abs(p.x) - abs(p.y), 1e-6);
    float k = reach * reach;
    float y = 2.0 / (k + sqrt(k * k + 4.0));
    float flat = sqrt(max(1.0 - y * y, 0.0));
    return float3(p.x / along * flat, y, p.y / along * flat);
}

uint DSkyHash(uint x) {
    x = x * 747796405u + 2891336453u;
    x = ((x >> ((x >> 28u) + 4u)) ^ x) * 277803737u;
    return (x >> 22u) ^ x;
}

uint DSkyHash(uint seed, uint a) {
    return DSkyHash(seed ^ DSkyHash(a + 0x9E3779B9u));
}

float DSkyToUnit(uint h) {
    return (float)(h >> 8u) * (1.0 / 16777216.0);
}

#endif
