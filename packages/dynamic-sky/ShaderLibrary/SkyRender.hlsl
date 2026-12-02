#ifndef ACURATI_DYNAMIC_SKY_RENDER
#define ACURATI_DYNAMIC_SKY_RENDER

#include "SkyCommon.hlsl"

// What the sky looks like in a direction, in nits (Docs/dynamic-sky/design.md, Rendering): the cached atmosphere, the clouds, the
// sun and moon discs and the stars. A fragment costs one or two atlas fetches for the air, up to four noise fetches
// for the clouds, and arithmetic for the discs and stars; each part is skipped, by a branch on a uniform, when it
// cannot be seen. The cloud shapes mirror SkyClouds.cs: change them together.

Texture2D _DSky_Noise;
SamplerState sampler_DSkyLinearRepeat;

float4 _DSky_Sun;      // xyz direction, w angular radius (radians)
float4 _DSky_SunE;     // rgb irradiance outside the atmosphere (lux), w the cap of the disc's radiance
float4 _DSky_Moon;     // xyz direction, w angular radius
float4 _DSky_MoonE;    // rgb the moon's illuminance (lux, phase included), w the night sky's airglow scale
float4 _DSky_MoonT;    // xyz the moon disc's right axis, w the disc's albedo
float4 _DSky_MoonB;    // xyz its up axis
float4 _DSky_MoonSun;  // xyz the sun's direction in the moon's frame (right, up, towards the viewer), w earthshine
float4 _DSky_Flags;    // x sun tile in use, y moon tile in use, z stars, w clouds
float4 _DSky_Ground;   // rgb the ground's radiance
float4 _DSky_NightSky; // rgb the sky's light with no sun or moon (airglow, starlight)

float4 _DSky_Cloud0;   // x 1 / tile (km), y coverage, z optical depth scale, w altitude (km)
float4 _DSky_Cloud1;   // cirrus: x 1 / tile, y coverage, z optical depth scale, w altitude
float4 _DSky_CloudWind; // xy cumulus drift (tiles), zw cirrus drift (tiles, along its streaks)
float4 _DSky_CloudZone; // x 1 / zone size (cumulus tiles per map tile), yz the map's drift (map tiles)
float4 _DSky_CloudLight; // x the shadow tap's step (tiles) is derived; x edge fade, y cirrus angle, z ambient scale, w the cloud albedo
float4 _DSky_Stars;    // x peak radiance (nits), y the sky radiance that hides them (nits), z twinkle, w time (s)
float4 _DSky_Stars2;   // x seed, y density, z unused, w unused
float4 _DSky_StarRot0;
float4 _DSky_StarRot1;
float4 _DSky_StarRot2;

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

// The cumulus density at another place in the layer under the same zone map: a tap towards a light.
float DSkyCloudTap(float zoneMap, float2 uv, float2 gx, float2 gy) {
    float4 n = _DSky_Noise.SampleGrad(sampler_DSkyLinearRepeat, uv, gx, gy);
    return DSkyCloudShape(zoneMap, n.g, n.b, _DSky_Cloud0.y);
}

float DSkyCirrusShape(float a, float coverage) {
    return saturate((a - lerp(0.78, 0.38, coverage)) * 3.5);
}

float DSkyHenyeyGreenstein(float c, float g) {
    return (1.0 - g * g) / (4.0 * DSKY_PI * pow(max(1.0 + g * g - 2.0 * g * c, 1e-4), 1.5));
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

// A cell of the star field: stars are hashed points, one at most per cell of a grid on the six faces of a cube, warped to
// even out the cells' sizes; a star's disc is as wide as the pixel, so that it never shimmers and never vanishes.
float3 DSkyStars(float3 dir, float pixelAngle) {
    float3 d = float3(dot(_DSky_StarRot0.xyz, dir), dot(_DSky_StarRot1.xyz, dir), dot(_DSky_StarRot2.xyz, dir));
    float3 a = abs(d);
    float2 q;
    uint face;
    if (a.x >= a.y && a.x >= a.z) {
        q = d.yz / a.x;
        face = d.x > 0.0 ? 0u : 1u;
    } else if (a.y >= a.z) {
        q = d.xz / a.y;
        face = d.y > 0.0 ? 2u : 3u;
    } else {
        q = d.xy / a.z;
        face = d.z > 0.0 ? 4u : 5u;
    }
    q = atan(q) * (4.0 / DSKY_PI);
    const float cells = 64.0;
    float2 g = (q * 0.5 + 0.5) * cells;
    float2 cell = floor(g);
    float2 f = g - cell;
    uint seed = (uint)_DSky_Stars2.x;
    uint id = face * 4096u + (uint)cell.y * 64u + (uint)cell.x;
    uint h = DSkyHash(seed, id);
    if (DSkyToUnit(h) > _DSky_Stars2.y) {
        return 0.0;
    }
    uint h2 = DSkyHash(h);
    uint h3 = DSkyHash(h2);
    float2 pos = 0.2 + 0.6 * float2(DSkyToUnit(h2), DSkyToUnit(DSkyHash(h2 + 1u)));
    float2 dd = f - pos;
    float pixel = max(pixelAngle / (0.5 * DSKY_PI / cells), 1e-4);
    float sigma = clamp(pixel * 0.55, 0.01, 0.07);
    float dot2 = exp(-dot(dd, dd) / (2.0 * sigma * sigma));
    float mag = DSkyToUnit(h3);
    float brightness = 0.04 + pow(mag, 6.0);
    float3 colour = lerp(float3(0.65, 0.78, 1.0), float3(1.0, 0.82, 0.62), DSkyToUnit(DSkyHash(h3)));
    float twinkle = 1.0 + _DSky_Stars.z * sin(_DSky_Stars.w * (3.0 + 5.0 * mag) + 6.2831853 * DSkyToUnit(DSkyHash(h3 + 7u)));
    return colour * (brightness * dot2 * twinkle * _DSky_Stars.x);
}

float3 DSkyMoonDisc(float3 dir, float3 skyT) {
    float R = _DSky_Moon.w;
    float cosA = dot(dir, _DSky_Moon.xyz);
    float x = sqrt(max(0.0, 2.0 * (1.0 - cosA))) / R;
    if (x >= 1.0) {
        return 0.0;
    }
    float2 xy = float2(dot(dir, _DSky_MoonT.xyz), dot(dir, _DSky_MoonB.xyz)) / R;
    float z = sqrt(max(0.0, 1.0 - dot(xy, xy)));
    float3 n = float3(xy, z);
    float lit = saturate(dot(n, _DSky_MoonSun.xyz) * 1.5);
    float seas = _DSky_Noise.SampleLevel(sampler_DSkyLinearRepeat, xy * 0.35 + 0.5, 2.0).g;
    float albedo = _DSky_MoonT.w * lerp(0.55, 1.1, saturate((seas - 0.3) * 2.0));
    float limb = lerp(0.65, 1.0, z);
    float3 sunIrradiance = _DSky_SunE.rgb;
    float3 radiance = albedo * limb * (lit + _DSky_MoonSun.w) * sunIrradiance / DSKY_PI;
    return radiance * skyT * smoothstep(1.0, 0.92, x);
}

float3 DSkySunDisc(float3 dir, float3 skyT) {
    float R = _DSky_Sun.w;
    float cosA = dot(dir, _DSky_Sun.xyz);
    float x = sqrt(max(0.0, 2.0 * (1.0 - cosA))) / R;
    // The glow round the disc is the air's; the disc itself is a limb-darkened circle of the sun's radiance.
    if (x >= 1.0) {
        return 0.0;
    }
    float mu = sqrt(max(0.0, 1.0 - x * x));
    float limb = (1.0 - 0.6 * (1.0 - mu)) / (1.0 - 0.6 / 3.0);
    float3 radiance = _DSky_SunE.rgb / (DSKY_PI * R * R) * limb;
    radiance = min(radiance * skyT, _DSky_SunE.w);
    return radiance * smoothstep(1.0, 0.9, x);
}

// The sky towards a direction, in nits, un-exposed. includeDiscs and includeStars are off for the ambient probe.
float3 DSkyRadiance(float3 dir, bool includeDiscs, bool includeStars) {
    dir = normalize(dir);
    float pixelAngle = max(length(ddx(dir)), length(ddy(dir)));
    float3 sunE = _DSky_SunE.rgb;
    float3 sky = _DSky_NightSky.rgb;
    [branch] if (_DSky_Flags.x > 0.5) {
        sky += DSkyScatter(DSKY_RECT_SKYVIEW_SUN, _DSky_Sun.xyz, dir) * sunE;
    }
    [branch] if (_DSky_Flags.y > 0.5) {
        sky += DSkyScatter(DSKY_RECT_SKYVIEW_MOON, _DSky_Moon.xyz, dir) * _DSky_MoonE.rgb;
    }

    // Behind the clouds: the stars and the discs, seen through the air.
    float3 behind = 0.0;
    [branch] if (includeStars && _DSky_Flags.z > 0.5 && dir.y > 0.0) {
        float vis = exp(-DSkyLuminance(sky) / _DSky_Stars.y) * smoothstep(0.0, 0.15, dir.y);
        [branch] if (vis > 0.002) {
            behind += DSkyStars(dir, pixelAngle) * vis;
        }
    }
    [branch] if (includeDiscs && dir.y > -0.02) {
        float sinSun = _DSky_Sun.y;
        [branch] if (_DSky_Flags.x > 0.5 && dot(dir, _DSky_Sun.xyz) > cos(_DSky_Sun.w * 1.5)) {
            float3 t = DSkyTransmittance(_DSky_Planet.z, sinSun);
            behind += DSkySunDisc(dir, t);
        }
        [branch] if (_DSky_Moon.y > -0.1 && dot(dir, _DSky_Moon.xyz) > cos(_DSky_Moon.w * 1.5)) {
            float3 t = DSkyTransmittance(_DSky_Planet.z, max(_DSky_Moon.y, 0.0));
            behind += DSkyMoonDisc(dir, t);
        }
    }
    float3 colour = sky + behind;

    // The clouds: two planes above the observer, the cirrus behind the cumulus.
    [branch] if (_DSky_Flags.w > 0.5) {
        float dy = max(dir.y, 0.04);
        float fade = smoothstep(0.0, _DSky_CloudLight.x, dir.y);
        float2 base0 = dir.xz * (_DSky_Cloud0.w / dy) * _DSky_Cloud0.x;
        float2 uv0 = base0 + _DSky_CloudWind.xy;
        float2 uvZ = base0 * _DSky_CloudZone.x + _DSky_CloudZone.yz;
        float2 p1 = dir.xz * (_DSky_Cloud1.w / dy) * _DSky_Cloud1.x;
        float cs = cos(_DSky_CloudLight.y);
        float sn = sin(_DSky_CloudLight.y);
        float2 uv1 = float2(cs * p1.x + sn * p1.y, -sn * p1.x + cs * p1.y) + _DSky_CloudWind.zw;
        float2 g0x = ddx(uv0);
        float2 g0y = ddy(uv0);
float2 gzx = ddx(uvZ);        float2 gzy = ddy(uvZ);
        float2 g1x = ddx(uv1);
        float2 g1y = ddy(uv1);

        [branch] if (dir.y > 0.002) {
            // The light on the clouds: the sky's own above them, and the sun and moon through the cloud layer.
            float3 ambient = (DSkyFetch(DSKY_RECT_SKYVIEW_SUN, float2(0.0, 1.0)).rgb * sunE * step(0.5, _DSky_Flags.x)
                + DSkyFetch(DSKY_RECT_SKYVIEW_MOON, float2(0.0, 1.0)).rgb * _DSky_MoonE.rgb * step(0.5, _DSky_Flags.y)
                + _DSky_NightSky.rgb) * _DSky_CloudLight.z;

            // Cirrus: thin, lit without self-shadow.
            float cirrus = DSkyCirrusShape(_DSky_Noise.SampleGrad(sampler_DSkyLinearRepeat, uv1, g1x, g1y).a, _DSky_Cloud1.y);
            float tau1 = cirrus * _DSky_Cloud1.z;
            float t1 = exp(-tau1);
            float3 sunTop = _DSky_SunE.rgb * DSkyTransmittance(_DSky_Planet.z, max(_DSky_Sun.y, 0.0)) * step(0.5, _DSky_Flags.x) * step(0.0, _DSky_Sun.y);
            float3 light1 = sunTop * DSkyCloudPhase(dot(dir, _DSky_Sun.xyz)) * 0.6;
            [branch] if (_DSky_Flags.y > 0.5) {
                light1 += _DSky_MoonE.rgb * DSkyCloudPhase(dot(dir, _DSky_Moon.xyz)) * 0.6;
            }
            float3 cirrusRad = (light1 + ambient * 0.6) * _DSky_CloudLight.w;
            float o1 = (1.0 - t1) * fade;
            colour = colour * (1.0 - o1) + cirrusRad * o1;

            // Cumulus, lit by taps through the layer towards each light.
            float zoneMap = _DSky_Noise.SampleGrad(sampler_DSkyLinearRepeat, uvZ, gzx, gzy).r;
            float dens = 0.0;
            // Outside a zone there is no cloud: the shape noise is not fetched.
            [branch] if (zoneMap > DSkyZoneThreshold(_DSky_Cloud0.y)) {
                dens = DSkyCloudTap(zoneMap, uv0, g0x, g0y);
            }
            [branch] if (dens > 0.001) {
                float tau0 = dens * _DSky_Cloud0.z;
                float t0 = exp(-tau0);
                float3 radiance = ambient * lerp(1.0, 0.65, dens);
                [branch] if (_DSky_Flags.x > 0.5 && _DSky_Sun.y > 0.0) {
                    float2 toSun = _DSky_Sun.xz / max(_DSky_Sun.y, 0.15) * (_DSky_Cloud0.w * 0.25 * _DSky_Cloud0.x);
                    float d1 = DSkyCloudTap(zoneMap, uv0 + toSun * 0.5, g0x, g0y);
                    float d2 = DSkyCloudTap(zoneMap, uv0 + toSun, g0x, g0y);
                    float lightT = exp(-(dens + d1 + d2) * _DSky_Cloud0.z * 0.06);
                    radiance += sunTop * DSkyCloudPhase(dot(dir, _DSky_Sun.xyz)) * lightT;
                }
                [branch] if (_DSky_Flags.y > 0.5 && _DSky_Moon.y > 0.0) {
                    float2 toMoon = _DSky_Moon.xz / max(_DSky_Moon.y, 0.15) * (_DSky_Cloud0.w * 0.25 * _DSky_Cloud0.x);
                    float d1 = DSkyCloudTap(zoneMap, uv0 + toMoon * 0.5, g0x, g0y);
                    float lightT = exp(-(dens + d1) * _DSky_Cloud0.z * 0.1);
                    radiance += _DSky_MoonE.rgb * DSkyCloudPhase(dot(dir, _DSky_Moon.xyz)) * lightT;
                }
                float o0 = (1.0 - t0) * fade;
                colour = colour * (1.0 - o0) + radiance * _DSky_CloudLight.w * o0;
            }
        }
    }

    // Below the horizon: the ground, fading into the haze at the horizon.
    [branch] if (dir.y < 0.02) {
        float3 horizon = colour;
        [branch] if (dir.y < 0.0) {
            float3 h = 0.0;
            float3 hd = normalize(float3(dir.x, 0.0, dir.z) + float3(1e-5, 0.0, 0.0));
            if (_DSky_Flags.x > 0.5) {
                h += DSkyScatter(DSKY_RECT_SKYVIEW_SUN, _DSky_Sun.xyz, hd) * sunE;
            }
            if (_DSky_Flags.y > 0.5) {
                h += DSkyScatter(DSKY_RECT_SKYVIEW_MOON, _DSky_Moon.xyz, hd) * _DSky_MoonE.rgb;
            }
            horizon = h + _DSky_NightSky.rgb;
        }
        float3 ground = lerp(horizon, _DSky_Ground.rgb, smoothstep(0.0, 0.12, -dir.y));
        colour = lerp(colour, ground, smoothstep(0.02, -0.01, dir.y));
    }
    return colour;
}

#endif
