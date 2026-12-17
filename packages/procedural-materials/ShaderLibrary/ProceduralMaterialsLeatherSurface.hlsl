// The surface of "Procedural Materials/Leather Lit": LeatherGenerator's worn leather worked out in every pixel, with no texture
// read. A crowd of small rounded pebbles with creases between them, longer folds where the hide bends, tops rubbed pale and
// fine scuffs. The layout is the baked one in kind, not in detail. The normal is the slope of the height from the pixel's
// neighbours.
#ifndef PROCEDURAL_MATERIALS_LEATHER_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_LEATHER_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of x by y metres.
#define HideCells(x, y) max((int2)round(_Tile.xy / float2(x, y)), 1)

// Where a wandering noise crosses nothing, as a fold: a filtered line, its distance in metres from the noise's steepness.
DtFastLine HideFold(float noise, float steep, float half_, float reach) {
    return DtFastStripe(abs(noise) / steep, half_, half_, reach);
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel. The pebbles of a few millimetres fade out as it grows, the folds later.
    float reach = max(length(dmx), length(dmy));
    float fine = 1.0 - smoothstep(0.22 * _Look.x, 0.65 * _Look.x, reach);
    float far = smoothstep(0.006, 0.02, reach);
    uv = frac(uv);

    float2 bend = DtFastNoise2(uv, HideCells(0.011, 0.011), 3u);
    float2 drift = DtFastNoise2(uv, HideCells(0.06, 0.06), 20u);

    // The grain: rounded tops and narrow creases, some deeper than others.
    float pebble = 0.7, shade = 0.5, deep = 0.5;
    [branch] if (fine > 0.0) {
        DtFastCell cell = DtFastVoronoi(uv + 0.0009 * bend / _Tile.xy, HideCells(_Look.x, _Look.x), 0.95, 10u);
        float depth = frac(cell.value * 17.0 + 0.37);
        pebble = lerp(0.7, sqrt(saturate((cell.edge + 0.35 * reach) / (_Look.x * (0.22 + 0.2 * depth) + 0.35 * reach))), fine);
        shade = lerp(0.5, cell.value, fine);
        deep = lerp(0.5, frac(cell.value * 263.0 + 0.71), fine);
    }

    // Folds lie side by side, one way in one place and the other way in another.
    float2 folded = uv + 0.009 * drift / _Tile.xy;
    float way = DtFastNoise(uv, HideCells(0.2, 0.2), 38u) * 0.6 + 0.2 * drift.x + 0.5 * (_Look.z - 0.55);
    float across = smoothstep(0.02, 0.22, way) * step(0.001, _Look.z);
    float along = smoothstep(0.02, 0.22, 0.6 * DtFastNoise(uv, HideCells(0.17, 0.17), 44u) + 0.2 * drift.y
        + 0.5 * (_Look.z - 0.6) - max(way, 0.0)) * step(0.001, _Look.z);
    float fold = 0.0;
    [branch] if (across > 0.0) {
        DtFastLine line_ = HideFold(DtFastNoise(folded, HideCells(0.13, 0.022), 30u) + 0.2 * bend.x, 90.0, 0.0006, reach);
        fold = across * line_.shape * line_.cover;
    }
    [branch] if (along > 0.0) {
        DtFastLine line_ = HideFold(DtFastNoise(folded, HideCells(0.022, 0.13), 34u) + 0.2 * bend.y, 90.0, 0.0006, reach);
        fold = max(fold, along * line_.shape * line_.cover);
    }

    // Grain within a pebble, down to the size of a pixel.
    float grain = DtFastFbmReach(uv, HideCells(0.0024, 0.0024), 74u, 3, reach, 0.6);
    float height = _Look.y * 0.0003 * pebble * (0.7 + 0.6 * shade) * fine + 0.0009 * 0.6 * drift.y - 0.00035 * fold
        + 0.00004 * grain;

    // Dyed hide is mottled, a little from pebble to pebble too, and darker in the creases.
    float2 mottle = DtFastNoise2(uv + 0.015 * drift / _Tile.xy, HideCells(0.09, 0.09), 50u);
    float2 small = DtFastNoise2(uv, HideCells(0.025, 0.025), 54u);
    float3 colour = _Colour.rgb * (1.0 + 0.35 * mottle.x + 0.1 * mottle.y + 0.1 * small.x + 0.12 * grain);
    colour *= 1.0 + 0.2 * (deep - 0.5);
    colour *= lerp(0.68, 1.0, saturate(pebble * 1.4));

    // Use rubs the tops pale.
    float rub = smoothstep(-0.08, 0.32, 0.5 * mottle.y + 0.2 * small.y + 0.1 * bend.x + 0.55 * (_Look.w - 0.65))
        * step(0.001, _Look.w);
    float worn = saturate(rub * (0.45 + 0.55 * pebble) * (1.0 + 0.6 * small.x));
    float3 rubbed = _Rubbed.rgb * (0.92 + 0.35 * grain);
    colour = lerp(colour, rubbed, 0.5 * worn);

    // Scuffs: short, thin marks, more of them where the leather is worn. One to a cell at most, inside it.
    float scuff = 0.0;
    [branch] if (_Look.w > 0.001 && reach < 0.003) {
        int2 count = HideCells(0.03, 0.03);
        float2 x = uv * count;
        int2 cell = DtWrapOnce((int2)floor(x), count);
        float3 h = DtFast3(cell, 80u);
        float2 k = DtFast2(cell, 81u);
        float2 size = _Tile.xy / count;
        float2 d = (x - floor(x) - (0.4 + 0.2 * h.xy)) * size;
        float2 along_ = k - 0.5;
        along_ *= rsqrt(max(dot(along_, along_), 1e-4));
        float half_ = 0.002 + 0.008 * h.z * h.z;
        DtFastLine mark = DtFastStripe(length(d - along_ * clamp(dot(d, along_), -half_, half_)), 0.00035, 0.00025, reach);
        scuff = mark.shape * mark.cover * step(frac(k.x * 13.0), 0.45 * _Look.w) * frac(k.y * 7.0)
            * (1.0 - smoothstep(0.0015, 0.003, reach));
    }
    colour = lerp(colour, _Rubbed.rgb, 0.6 * scuff);
    // A fold wears the finish where it is rubbed, and holds dirt elsewhere.
    colour = lerp(colour, lerp(_Colour.rgb * 0.55, _Rubbed.rgb, rub), 0.55 * fold);

    float smoothness = lerp(0.2, 0.62, _Gloss) + 0.09 * (pebble - 0.6) + 0.1 * mottle.x * 0.6 - 0.1 * worn - 0.12 * fold
        - 0.12 * scuff;
    // Pebbles too small to see are roughness.
    smoothness -= 0.08 * (1.0 - fine);

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    slope = clamp(slope, -2.0, 2.0) * (1.0 - far) / (1.0 + 250.0 * max(reach - 0.0004, 0.0));

    // Where one pixel holds many folds and patches, the mean.
    colour = lerp(colour, _BaseColor.rgb, far);

    surface = (SurfaceData)0;
    surface.albedo = colour;
    surface.smoothness = saturate(smoothness);
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = lerp(lerp(0.75, 1.0, saturate(pebble * 1.4)), 1.0, far);
    surface.alpha = 1.0;
}

#endif
