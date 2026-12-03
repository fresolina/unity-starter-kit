#ifndef ACURATI_DYNAMIC_SKY_RENDER
#define ACURATI_DYNAMIC_SKY_RENDER

#include "SkyCommon.hlsl"

// What the sky looks like in a direction, in nits (Docs/dynamic-sky/design.md, Rendering): the cached atmosphere, the clouds
// and the ground. The stars and the sun's and moon's discs are drawn on their own, over it (DynamicSkyStars.shader,
// DynamicSkyDiscs.shader). A fragment costs one atlas fetch for the air, three noise fetches for the clouds and up to
// three more for their shading. The cloud shapes mirror SkyClouds.cs: change them together.

#define DSKY_NOISE_SIZE 256.0 // SkyNoise.DefaultSize

Texture2D _DSky_Noise;
SamplerState sampler_DSkyLinearRepeat;

float4 _DSky_Sun;      // xyz direction, w angular radius (radians)
float4 _DSky_SunE;     // rgb irradiance outside the atmosphere (lux), w the cap of the disc's radiance
float4 _DSky_Moon;     // xyz direction, w angular radius
float4 _DSky_MoonE;    // rgb the moon's illuminance (lux, phase included), w the night sky's airglow scale
float4 _DSky_Flags;    // x sun tile in use, y moon tile in use, z unused, w clouds
float4 _DSky_Ground;   // rgb the ground's radiance
float4 _DSky_NightSky; // rgb the sky's light with no sun or moon (airglow, starlight)

float4 _DSky_Cloud0;   // x 1 / tile (km), y coverage, z optical depth scale, w altitude (km)
float4 _DSky_Cloud1;   // cirrus: x 1 / tile, y coverage, z optical depth scale, w altitude
float4 _DSky_CloudWind; // xy cumulus drift (tiles), zw cirrus drift (tiles, along its streaks)
float4 _DSky_LayersOff; // x 1 leaves the cirrus out, y 1 the cumulus
float4 _DSky_CloudZone; // x 1 / zone size (cumulus tiles per map tile), yz the map's drift (map tiles)
float4 _DSky_CloudLight; // x the shadow tap's step (tiles) is derived; x edge fade, y cirrus angle, z ambient scale, w the cloud albedo

// A program can be built with a part left out (DynamicSkybox.shader's keywords, set by DynamicSky.cs while the part
// cannot show), which makes it smaller for the pixels that run it; otherwise the flags say what shows.
#ifdef DSKY_NO_CLOUDS
#define DSKY_HAS_CLOUDS false
#else
#define DSKY_HAS_CLOUDS (_DSky_Flags.w > 0.5)
#endif
#ifdef DSKY_NO_MOON
#define DSKY_HAS_MOONLIGHT false
#else
#define DSKY_HAS_MOONLIGHT (_DSky_Flags.y > 0.5)
#endif

float DSkyLuminance(float3 c) {
    return dot(c, float3(0.2126, 0.7152, 0.0722));
}

// Mirrors SkyClouds.Shape: the zone map says where clouds are (coverage sets how high it must be), a threshold on the shape
// noise that falls from the zone's edge to its core makes the core one big cloud and the edge many small ones.
float DSkyZoneThreshold(float coverage) {
    return lerp(0.8, 0.22, coverage);
}

float DSkyCloudShape(float map, float shape, float billow, float coverage) {
    float z = saturate((map - DSkyZoneThreshold(coverage)) / 0.08);
    float thr = lerp(1.05, lerp(0.28, 0.12, coverage), z);
    float d = saturate((shape - thr) * 4.0);
    float e = 1.0 - billow;
    return saturate(d * 1.4 - e * 0.8 + 0.1);
}

// The cumulus density at another place in the layer under the same zone map: a tap towards a light, read at a mip level.
float DSkyCloudTap(float zoneMap, float2 uv, float level) {
    float4 n = _DSky_Noise.SampleLevel(sampler_DSkyLinearRepeat, uv, level);
    return DSkyCloudShape(zoneMap, n.g, n.b, _DSky_Cloud0.y);
}

float DSkyCirrusShape(float a, float coverage) {
    return saturate((a - lerp(0.78, 0.38, coverage)) * 3.5);
}

float DSkyHenyeyGreenstein(float c, float g) {
    float d = max(1.0 + g * g - 2.0 * g * c, 1e-4);
    return (1.0 - g * g) / (4.0 * DSKY_PI * d * sqrt(d));
}

// The clouds' phase function: a forward lobe for the silver lining and a weak backward one, scaled so that its mean
// over the sphere is 1 / pi, a white surface's.
float DSkyCloudPhase(float c) {
    return 4.0 * DSKY_PI * lerp(DSkyHenyeyGreenstein(c, 0.55), DSkyHenyeyGreenstein(c, -0.25), 0.3) / DSKY_PI * 0.9;
}

// Octahedral decode, mirrored by SkyAmbient.OctDecode: the map's z is up.
float3 DSkyOctDecode(float2 uv) {
    float2 f = uv * 2.0 - 1.0;
    float z = 1.0 - abs(f.x) - abs(f.y);
    float2 o = f;
    if (z < 0.0) {
        o = (1.0 - abs(f.yx)) * float2(f.x >= 0.0 ? 1.0 : -1.0, f.y >= 0.0 ? 1.0 : -1.0);
    }
    return normalize(float3(o.x, z, o.y));
}

// Half the sine of the angle over which the sun's light leaves the clouds, round their horizon.
#define DSKY_SUNSET_FADE 0.015

// What is the same in every direction. The skybox works it out in its vertices and hands it to the pixels; whatever
// else draws the sky works it out where it is.
struct DSkyFrame {
    float3 cloudAmbient; // the sky's own light on the clouds
    float3 sunTop;       // the sun's light on the clouds, above them
    float2 turn;         // cos and sin of the cirrus' angle
};

DSkyFrame DSkyFrameSetup() {
    DSkyFrame f;
    f.cloudAmbient = ((DSkyFetch(DSKY_RECT_SKYVIEW_SUN, float2(0.0, 1.0)).rgb * _DSky_SunE.rgb * step(0.5, _DSky_Flags.x)
        + DSkyFetch(DSKY_RECT_SKYVIEW_MOON, float2(0.0, 1.0)).rgb * _DSky_MoonE.rgb * step(0.5, _DSky_Flags.y)) * (1.0 / DSKY_TABLE_SCALE)
        + _DSky_NightSky.rgb) * _DSky_CloudLight.z;
    // The clouds are high up: the sun reaches them until it is below their horizon, a degree or two under the ground's,
    // redder and weaker on the way, and the last of it fades.
    float radius = _DSky_Planet.x + _DSky_Cloud0.w;
    float ratio = _DSky_Planet.x / radius;
    float horizon = -sqrt(max(1.0 - ratio * ratio, 0.0));
    f.sunTop = _DSky_SunE.rgb * DSkyTransmittance(radius, max(_DSky_Sun.y, horizon)) * step(0.5, _DSky_Flags.x)
        * smoothstep(horizon - DSKY_SUNSET_FADE, horizon + DSKY_SUNSET_FADE, _DSky_Sun.y);
    f.turn = float2(cos(_DSky_CloudLight.y), sin(_DSky_CloudLight.y));
    return f;
}

// The air towards a direction, with the night sky behind it, from the sky views: what the air map is drawn from.
float3 DSkyAirFromViews(float3 dir) {
    float3 sky = _DSky_NightSky.rgb;
    [branch] if (_DSky_Flags.x > 0.5) {
        sky += DSkyScatter(DSKY_RECT_SKYVIEW_SUN, _DSky_Sun.xyz, dir) * _DSky_SunE.rgb;
    }
    [branch] if (_DSky_Flags.y > 0.5) {
        sky += DSkyScatter(DSKY_RECT_SKYVIEW_MOON, _DSky_Moon.xyz, dir) * _DSky_MoonE.rgb;
    }
    return sky;
}

// The same from the air map, one fetch for both lights and the night sky. dir is of length one.
float3 DSkyAir(float3 dir) {
    return DSkyFetch(DSKY_RECT_AIRMAP, DSkyAirMapUv(dir)).rgb;
}

// Where a view ray meets a level plane one unit up, and how that point moves from pixel to pixel: what both cloud
// layers are read through. Derivatives need all of a pixel quad, so this is taken before any branch that differs from
// pixel to pixel.
struct DSkyCloudPlane {
    float2 q;
    float2 qx;
    float2 qy;
};

DSkyCloudPlane DSkyCloudPlaneAt(float3 dir) {
    DSkyCloudPlane plane;
    plane.q = dir.xz / max(dir.y, 0.04);
    plane.qx = ddx(plane.q);
    plane.qy = ddy(plane.q);
    return plane;
}

// A point of the cirrus' plane, turned so that its streaks run along the wind.
float2 DSkyTurn(DSkyFrame frame, float2 p) {
    return float2(dot(frame.turn, p), dot(float2(-frame.turn.y, frame.turn.x), p));
}

// The noise a view ray reads in the two layers.
struct DSkyCloudNoise {
    float cirrus;
    float zone;
    float4 shape;
};

// The cumulus' tiles for a unit of the clouds' plane.
float DSkyCumulusTiles() {
    return _DSky_Cloud0.w * _DSky_Cloud0.x;
}

// Where the layers' noise is read for a point of the clouds' plane: xy the cirrus, then the zone map and the shape.
void DSkyCloudUvs(DSkyFrame frame, float2 q, out float2 cirrus, out float2 zone, out float2 shape) {
    cirrus = DSkyTurn(frame, q * (_DSky_Cloud1.w * _DSky_Cloud1.x)) + _DSky_CloudWind.zw;
    zone = q * (DSkyCumulusTiles() * _DSky_CloudZone.x) + _DSky_CloudZone.yz;
    shape = q * DSkyCumulusTiles() + _DSky_CloudWind.xy;
}

// The noise at the hardware's own mips, which on a headset are far cheaper than given gradients: pixels only, and not
// inside a branch on which pixels differ.
DSkyCloudNoise DSkyCloudNoiseAt(DSkyFrame frame, float2 q) {
    float2 cirrus, zone, shape;
    DSkyCloudUvs(frame, q, cirrus, zone, shape);
    DSkyCloudNoise n = (DSkyCloudNoise)0;
    [branch] if (_DSky_LayersOff.x < 0.5) {
        n.cirrus = _DSky_Noise.Sample(sampler_DSkyLinearRepeat, cirrus).a;
    }
    [branch] if (_DSky_LayersOff.y < 0.5) {
        n.zone = _DSky_Noise.Sample(sampler_DSkyLinearRepeat, zone).r;
        n.shape = _DSky_Noise.Sample(sampler_DSkyLinearRepeat, shape);
    }
    return n;
}

// The same by the plane's gradients: for whatever has no mips of its own.
DSkyCloudNoise DSkyCloudNoiseGrad(DSkyFrame frame, DSkyCloudPlane plane) {
    float2 cirrus, zone, shape;
    DSkyCloudUvs(frame, plane.q, cirrus, zone, shape);
    float cirrusTiles = _DSky_Cloud1.w * _DSky_Cloud1.x;
    float zoneTiles = DSkyCumulusTiles() * _DSky_CloudZone.x;
    DSkyCloudNoise n = (DSkyCloudNoise)0;
    [branch] if (_DSky_LayersOff.x < 0.5) {
        n.cirrus = _DSky_Noise.SampleGrad(sampler_DSkyLinearRepeat, cirrus,
            DSkyTurn(frame, plane.qx * cirrusTiles), DSkyTurn(frame, plane.qy * cirrusTiles)).a;
    }
    [branch] if (_DSky_LayersOff.y < 0.5) {
        n.zone = _DSky_Noise.SampleGrad(sampler_DSkyLinearRepeat, zone, plane.qx * zoneTiles, plane.qy * zoneTiles).r;
        n.shape = _DSky_Noise.SampleGrad(sampler_DSkyLinearRepeat, shape, plane.qx * DSkyCumulusTiles(), plane.qy * DSkyCumulusTiles());
    }
    return n;
}

// The clouds: two planes above the observer, the cirrus behind the cumulus. Each layer is given as its own light, rgb
// (nits, already weighted by its opacity), and what it lets through, a. The light on them is worked out only where there
// is some cloud.
void DSkyClouds(float3 dir, DSkyFrame frame, DSkyCloudPlane plane, DSkyCloudNoise noise, out float4 cirrusLayer, out float4 cumulusLayer) {
    cirrusLayer = float4(0.0, 0.0, 0.0, 1.0);
    cumulusLayer = float4(0.0, 0.0, 0.0, 1.0);
    [branch] if (DSKY_HAS_CLOUDS && dir.y > 0.002) {
        float cirrus = _DSky_LayersOff.x < 0.5 ? DSkyCirrusShape(noise.cirrus, _DSky_Cloud1.y) : 0.0;
        // Outside a zone there is no cloud.
        float zoneMap = noise.zone;
        float dens = _DSky_LayersOff.y < 0.5 && zoneMap > DSkyZoneThreshold(_DSky_Cloud0.y)
            ? DSkyCloudShape(zoneMap, noise.shape.g, noise.shape.b, _DSky_Cloud0.y) : 0.0;

        [branch] if (cirrus > 0.0 || dens > 0.001) {
            // The light on the clouds: the sky's own above them, and the sun and moon through the cloud layer.
            float fade = smoothstep(0.0, _DSky_CloudLight.x, dir.y);
            float3 ambient = frame.cloudAmbient;
            float3 sunTop = frame.sunTop;
            // Both layers scatter a light the same way.
            float sunPhase = DSkyCloudPhase(dot(dir, _DSky_Sun.xyz));
            float moonPhase = 0.0;
            [branch] if (DSKY_HAS_MOONLIGHT) {
                moonPhase = DSkyCloudPhase(dot(dir, _DSky_Moon.xyz));
            }

            // Cirrus: thin, lit without self-shadow.
            [branch] if (cirrus > 0.0) {
                float t1 = exp(-cirrus * _DSky_Cloud1.z);
                float3 light1 = (sunTop * sunPhase + _DSky_MoonE.rgb * moonPhase) * 0.6;
                float3 cirrusRad = (light1 + ambient * 0.6) * _DSky_CloudLight.w;
                float o1 = (1.0 - t1) * fade;
                cirrusLayer = float4(cirrusRad * o1, 1.0 - o1);
            }

            // Cumulus, lit by taps through the layer towards each light.
            [branch] if (dens > 0.001) {
                float t0 = exp(-dens * _DSky_Cloud0.z);
                float3 radiance = ambient * lerp(1.0, 0.65, dens);
                float tiles0 = DSkyCumulusTiles();
                float2 uv0 = plane.q * tiles0 + _DSky_CloudWind.xy;
                // The mip the taps are read at: the point's own, from its footprint in texels of the noise.
                float2 gx = plane.qx * tiles0;
                float2 gy = plane.qy * tiles0;
                float level = 0.5 * log2(max(max(dot(gx, gx), dot(gy, gy)) * (DSKY_NOISE_SIZE * DSKY_NOISE_SIZE), 1.0));
                [branch] if (any(sunTop > 0.0)) {
                    float2 toSun = _DSky_Sun.xz / max(_DSky_Sun.y, 0.15) * (tiles0 * 0.25);
                    float d1 = DSkyCloudTap(zoneMap, uv0 + toSun * 0.5, level);
                    float d2 = DSkyCloudTap(zoneMap, uv0 + toSun, level);
                    float lightT = exp(-(dens + d1 + d2) * _DSky_Cloud0.z * 0.06);
                    radiance += sunTop * sunPhase * lightT;
                }
                [branch] if (DSKY_HAS_MOONLIGHT && _DSky_Moon.y > 0.0) {
                    float2 toMoon = _DSky_Moon.xz / max(_DSky_Moon.y, 0.15) * (tiles0 * 0.25);
                    float d1 = DSkyCloudTap(zoneMap, uv0 + toMoon * 0.5, level);
                    float lightT = exp(-(dens + d1) * _DSky_Cloud0.z * 0.1);
                    radiance += _DSky_MoonE.rgb * moonPhase * lightT;
                }
                float o0 = (1.0 - t0) * fade;
                cumulusLayer = float4(radiance * _DSky_CloudLight.w * o0, 1.0 - o0);
            }
        }
    }
}

// How far below the horizon (as the sine of the angle) the sky has faded into the ground's colour.
#define DSKY_GROUND_FADE 0.12

// Below the horizon: the ground, fading into the haze at the horizon. air is the air towards dir, which below the horizon
// is the horizon's (the tables are read no lower).
float3 DSkyGround(float3 dir, float3 colour, float3 air) {
    [branch] if (dir.y < 0.02) {
        float3 horizon = dir.y < 0.0 ? air : colour;
        float3 ground = lerp(horizon, _DSky_Ground.rgb, smoothstep(0.0, DSKY_GROUND_FADE, -dir.y));
        colour = lerp(colour, ground, smoothstep(0.02, -0.01, dir.y));
    }
    return colour;
}

#ifdef DSKY_CACHED
#include "SkyCacheSample.hlsl"
#endif

// The sky towards a direction, in nits, un-exposed, without the stars and the discs.
float3 DSkyRadiance(float3 dir, DSkyFrame frame) {
    dir = normalize(dir);
#ifndef DSKY_CACHED
    // The clouds' derivatives and noise first, as their mips need: below, pixels go different ways.
    DSkyCloudPlane plane = (DSkyCloudPlane)0;
    DSkyCloudNoise noise = (DSkyCloudNoise)0;
    [branch] if (DSKY_HAS_CLOUDS) {
        plane = DSkyCloudPlaneAt(dir);
        noise = DSkyCloudNoiseAt(frame, plane.q);
    }
#endif
    // Far enough below the horizon nothing but the ground's colour shows.
    float3 colour = _DSky_Ground.rgb;
    [branch] if (dir.y > -DSKY_GROUND_FADE) {
#ifdef DSKY_CACHED
        // The air and the clouds from the cache.
        float4 cumulus, back;
        DSkyCacheSample(dir, cumulus, back);
        colour = DSkyGround(dir, back.rgb * cumulus.a + cumulus.rgb, back.rgb);
#else
        float3 air = DSkyAir(dir);
        float3 sky = air;
        [branch] if (DSKY_HAS_CLOUDS) {
            float4 cirrus, cumulus;
            DSkyClouds(dir, frame, plane, noise, cirrus, cumulus);
            sky = sky * cirrus.a + cirrus.rgb;
            sky = sky * cumulus.a + cumulus.rgb;
        }
        colour = DSkyGround(dir, sky, air);
#endif
    }
    return colour;
}

float3 DSkyRadiance(float3 dir) {
    return DSkyRadiance(dir, DSkyFrameSetup());
}

#endif
