// The surface of "Procedural Materials/Snow Lit": SnowGenerator's snow worked out in every pixel, with no texture read. Drifts and
// hollows, the wind's ripples, crystals that catch the light and needles and bits of twig fallen on it. The normal is the slope
// of the height from the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_SNOW_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_SNOW_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of this many metres, both ways.
#define SnowCells(metres) max((int2)round(_Tile.xy / (metres)), 1)

// 1 where a pixel can show a feature this many metres wide, 0 where it cannot.
float SnowShows(float size, float reach) {
    return 1.0 - smoothstep(0.35 * size, 0.8 * size, reach);
}

float SnowSegment(float2 p, float2 a, float2 b) {
    float2 pa = p - a, ba = b - a;
    return length(pa - ba * saturate(dot(pa, ba) / max(dot(ba, ba), 1e-12)));
}

// Needles and bits of twig, at most one in each cell of 5 cm and inside it: how much of one the pixel sees, and its shade.
float SnowLitter(float2 uv, float reach, out float value) {
    value = 0.5;
    int2 count = SnowCells(0.052);
    float2 size = _Tile.xy / count;
    float2 at = uv * count;
    int2 id = DtWrapOnce((int2)floor(at), count);
    float3 h = DtFast3(id, 300u), k = DtFast3(id, 301u);
    float mask = 0.0;
    [branch] if (h.x <= _Look.z) {
        float2 along;
        sincos(k.x * 6.2831853, along.y, along.x);
        float2 q = (frac(at) - 0.42 - 0.16 * h.yz) * size;
        float2 p = float2(dot(q, along), dot(q, float2(-along.y, along.x)));
        float d, width;
        if (k.y < 0.85) {
            // A pair of needles from one base.
            float long_ = 0.024 + 0.018 * k.z;
            float2 base = float2(-long_ * 0.5, 0.0);
            d = min(SnowSegment(p, base, base + float2(long_, long_ * 0.11)),
                SnowSegment(p, base, base + float2(long_ * 0.95, -long_ * 0.13)));
            width = 0.0009;
        } else {
            // A crooked bit of twig with a stub of a branch.
            float long_ = 0.006 + 0.005 * k.z;
            float2 a = float2(-long_ * 2.0, long_ * 0.25 * (k.z - 0.5)), b = float2(-long_ * 0.5, -long_ * 0.2);
            float2 m = float2(long_ * 0.7, long_ * 0.15), e = float2(long_ * 2.0, -long_ * 0.3);
            d = min(min(SnowSegment(p, a, b), SnowSegment(p, b, m)),
                min(SnowSegment(p, m, e), SnowSegment(p, m, m + float2(long_ * 0.5, long_ * 0.55))));
            width = 0.0017;
        }
        DtFastLine line_ = DtFastStripe(d, width, 0.0007, reach);
        // Snow lies over parts of what has fallen.
        mask = line_.shape * line_.cover * saturate(0.75 + 2.0 * DtFastNoise(uv, SnowCells(0.018), 302u));
        value = frac(k.x * 13.0 + h.y);
    }
    return mask;
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel.
    float reach = max(length(dmx), length(dmy));
    float far = smoothstep(0.03, 0.09, reach);
    uv = frac(uv);

    float2 warp = DtFastNoise2(uv, SnowCells(0.7), 11u);
    warp = 0.75 * warp + 0.25 * DtFastNoise2(uv, SnowCells(0.3), 12u);
    float2 w = uv + warp * 0.13 / _Tile.xy;
    float drift = (0.65 * DtFastNoise(w, SnowCells(1.1), 20u) + 0.3 * DtFastNoise(w, SnowCells(0.55), 21u)) * 0.045
        + (0.65 * DtFastNoise(w, SnowCells(0.32), 24u) + 0.3 * DtFastNoise(w, SnowCells(0.16), 25u)) * 0.017;
    // The wind's ripples: steeper on their lee side, and only where it has had hold.
    float2 air = DtFastNoise2(uv, SnowCells(0.5), 28u);
    float phase = 6.2831853 * (3.0 * w.x + 17.0 * w.y) + 2.2 * air.x;
    float ripple = sin(phase) + 0.3 * sin(2.0 * phase + 0.6);
    float hold = smoothstep(-0.1, 0.35, air.y);
    float height = _Look.x * drift + _Look.y * 0.0042 * ripple * hold * SnowShows(0.08, reach)
        + 0.001 * DtFastNoise(uv, SnowCells(0.05), 36u) * SnowShows(0.05, reach)
        + 0.00025 * DtFastNoise(uv, SnowCells(0.008), 40u) * SnowShows(0.008, reach);

    float value = 0.5;
    float litter = 0.0;
    [branch] if (_Look.z > 0.0 && reach < 0.012) {
        litter = SnowLitter(uv, reach, value) * (1.0 - smoothstep(0.006, 0.012, reach));
    }
    height += 0.0008 * litter;

    float2 tone = DtFastNoise2(uv, SnowCells(0.3), 50u);
    float3 colour = lerp(_Shade.rgb, _Snow.rgb, saturate((height / 0.05 + 0.55) * 1.3 - 0.15 + 0.25 * tone.x));
    float grain = DtFastNoise(uv, SnowCells(0.004), 54u) * SnowShows(0.004, reach);
    colour *= 1.0 + 0.03 * grain + 0.03 * DtFastNoise(uv, SnowCells(0.03), 56u) * SnowShows(0.03, reach);
    float smoothness = 0.32 + 0.09 * tone.y;
    // Single crystals that catch the light.
    [branch] if (reach < 0.0025) {
        float glint = DtFastDots(uv, SnowCells(0.012), 64u, 0.12, 0.16, reach) * (1.0 - smoothstep(0.0012, 0.0025, reach));
        smoothness = lerp(smoothness, 0.8, glint);
        colour *= 1.0 + 0.08 * glint;
    }
    colour = lerp(colour, _Debris.rgb * (0.6 + 0.8 * value), litter);
    smoothness = lerp(smoothness, 0.15, litter);

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    slope = clamp(slope, -1.5, 1.5) * (1.0 - far);

    surface = (SurfaceData)0;
    surface.albedo = lerp(colour, _BaseColor.rgb, far);
    surface.smoothness = smoothness;
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = 1.0;
    surface.alpha = 1.0;
}

#endif
