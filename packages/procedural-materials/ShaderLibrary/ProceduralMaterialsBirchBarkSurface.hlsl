// The surface of "Procedural Materials/BirchBark Lit": BirchBarkGenerator's bark worked out in every pixel, with no texture read.
// u is round the trunk and v up it: white paper with dark lenticels across it, strips peeled off with their edges curling, the
// black scars of old branches and, on an old trunk, rough black patches. The layout is the baked one in kind, not in detail.
// The normal is the slope of the height from the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_BIRCH_BARK_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_BIRCH_BARK_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of x by y metres.
#define BirchCells(x, y) max((int2)round(_Tile.xy / float2(x, y)), 1)

// 1 where a pixel can show a feature this many metres wide, 0 where it cannot.
float BirchShows(float size, float reach) {
    return 1.0 - smoothstep(0.35 * size, 0.8 * size, reach);
}

// Short lines round the trunk that thin to their ends, at most one in each cell and inside it: 1 on one. p is in metres,
// wandered and ragged the offsets in metres.
float BirchDash(float2 p, float2 cell, float2 lengths, float2 widths, float amount, uint salt, float ragged, float reach) {
    int2 count = BirchCells(cell.x, cell.y);
    float2 size = _Tile.xy / count;
    float2 at = p / size;
    int2 id = DtWrapOnce((int2)floor(at), count);
    float3 h = DtFast3(id, salt);
    float2 k = DtFast2(id, salt + 1u);
    float half_ = 0.5 * lerp(lengths.x, lengths.y, k.x * k.x);
    float2 centre = float2(lerp(half_, size.x - half_, h.x), (0.3 + 0.4 * h.y) * size.y);
    float2 d = frac(at) * size - centre;
    float t = saturate(abs(d.x) / half_);
    float width = max(lerp(widths.x, widths.y, k.y) * (1.0 - t * t) + ragged, 0.0);
    DtFastLine line_ = DtFastStripe(abs(d.y), width, 0.0008, reach);
    return line_.shape * line_.cover * step(t, 0.999) * step(h.z, amount);
}

// Where a branch was: a rough knot with wings that droop and thin from it, at most one in each cell and inside it.
float BirchScar(float2 p, float2 torn, float amount, float reach) {
    int2 count = BirchCells(0.4, 0.4);
    float2 size = _Tile.xy / count;
    float2 at = p / size;
    int2 id = DtWrapOnce((int2)floor(at), count);
    float3 h = DtFast3(id, 71u), k = DtFast3(id, 72u);
    float mask = 0.0;
    [flatten] if (h.z <= amount) {
        float half_ = 0.022 + 0.1 * k.x * k.x;
        float2 d = (frac(at) - 0.36 - 0.28 * h.xy) * size + torn * half_ * 0.3;
        float t = saturate(abs(d.x) / half_);
        float droop = d.y + half_ * 0.5 * pow(max(t, 1e-4), 1.4);
        float thick = half_ * (0.2 + 0.14 * k.y) * (1.0 - t) * (1.0 - t) + 0.003 * (1.0 - t);
        mask = smoothstep(1.3 * thick + reach, 0.7 * thick - reach, abs(droop)) * step(t, 0.999);
        float r = length(d / (half_ * float2(0.24, 0.2 + 0.1 * k.z)));
        float soft = reach / (half_ * 0.25);
        mask = max(mask, smoothstep(1.2 + soft, 0.85 - soft, r));
    }
    return mask;
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel.
    float reach = max(length(dmx), length(dmy));
    float far = smoothstep(0.02, 0.06, reach);
    uv = frac(uv);
    float2 p = uv * _Tile.xy;

    float2 fine = DtFastNoise2(uv, BirchCells(0.012, 0.012), 55u);
    fine *= BirchShows(0.012, reach);

    float2 wander = DtFastNoise2(uv, BirchCells(0.012, 0.012), 102u);
    float ragged = 0.0007 * DtFastNoise(uv, BirchCells(0.005, 0.005), 103u) * BirchShows(0.005, reach);
    float2 wandered = p + float2(0.0, 0.0016 * wander.x);
    float lenticel = max(
        BirchDash(wandered, float2(0.055, 0.02), float2(0.006, 0.024), float2(0.0006, 0.0015), 0.7 * _Look.x, 100u, ragged, reach),
        BirchDash(wandered + float2(0.031, 0.0), float2(0.17, 0.08), float2(0.04, 0.14), float2(0.0017, 0.0042),
            0.75 * _Look.x, 200u, ragged, reach));

    // Peeled strips, long round the trunk, their torn edges curling out.
    float sag = 0.022 * DtFastNoise(uv, BirchCells(0.18, 0.07), 31u);
    float2 sagging = uv + float2(0.0, sag / _Tile.y);
    float band = 0.6 * DtFastNoise(sagging, BirchCells(0.4, 0.024), 33u) + 0.3 * DtFastNoise(sagging, BirchCells(0.2, 0.012), 34u)
        + 0.22 * DtFastNoise(sagging, BirchCells(0.05, 0.012), 37u) + 0.06 * fine.x;
    float edge = lerp(0.62, 0.16, _Look.y);
    float peel = smoothstep(edge - reach, edge + 0.03 + reach, band) * step(0.01, _Look.y);
    float curl = smoothstep(edge - 0.08, edge, band) * (1.0 - peel) * step(0.01, _Look.y);

    // Scars, and on an old trunk rough black patches.
    float2 torn = DtFastNoise2(uv, BirchCells(0.035, 0.035), 61u);
    float scar = BirchScar(p, torn, 0.8 * _Look.z, reach);
    [branch] if (_Look.w > 0.01) {
        float patches = 0.6 * DtFastNoise(uv, BirchCells(0.16, 0.24), 41u) + 0.3 * DtFastNoise(uv, BirchCells(0.08, 0.12), 42u)
            + 0.35 * DtFastNoise(uv, BirchCells(0.022, 0.022), 45u);
        float from = lerp(0.75, 0.33, _Look.w);
        scar = max(scar, smoothstep(from - reach, from + 0.06 + reach, patches));
    }
    lenticel *= 1.0 - scar;
    peel *= 1.0 - scar;

    float furrow = 0.0;
    [branch] if (scar > 0.0) {
        float ridge = DtFastNoise(uv + 0.003 * fine / _Tile.xy, BirchCells(0.012, 0.05), 51u);
        furrow = 1.0 - smoothstep(0.0, 0.3 + 60.0 * reach, abs(ridge));
    }
    float swell = DtFastNoise(uv, BirchCells(0.18, 0.05), 11u);
    float ripple = DtFastNoise(uv, BirchCells(0.03, 0.006), 15u) * BirchShows(0.006, reach);
    float height = 0.0007 * swell + 0.0002 * ripple + 0.0005 * lenticel - 0.0008 * smoothstep(edge - 0.03, edge + 0.06 + reach, band)
        + 0.0011 * curl;
    height = lerp(height, 0.0022 + 0.0015 * fine.y - 0.0025 * furrow, scar);

    float2 tone = DtFastNoise2(uv, BirchCells(0.35, 0.2), 81u);
    float3 colour = _Paper.rgb * (1.0 + 0.12 * tone.x);
    // Pinker and greyer stretches, and faint streaks round the trunk.
    colour = lerp(colour, _Paper.rgb * float3(0.98, 0.86, 0.76),
        saturate(1.2 * DtFastNoise(uv, BirchCells(0.4, 0.1), 83u) + 0.4 * tone.y));
    colour *= 1.0 + 0.14 * DtFastNoise(uv, BirchCells(0.12, 0.004), 85u) * BirchShows(0.004, reach)
        + 0.08 * DtFastNoise(uv, BirchCells(0.025, 0.0025), 87u) * BirchShows(0.0025, reach);
    [branch] if (_Look.w > 0.0) {
        float cloud = 0.6 * DtFastNoise(uv, BirchCells(0.2, 0.2), 89u) + 0.3 * DtFastNoise(uv, BirchCells(0.1, 0.1), 90u)
            + 0.15 * fine.x;
        float grey = smoothstep(0.0, 0.3, cloud - 0.3 + 0.4 * _Look.w);
        colour = lerp(colour, colour * float3(0.52, 0.54, 0.50), grey * saturate(_Look.w * 2.0));
    }

    float3 under = _Under.rgb * (1.0 + 0.4 * DtFastNoise(uv, BirchCells(0.09, 0.003), 91u) * BirchShows(0.003, reach));
    colour = lerp(colour, under, peel);
    colour = lerp(colour, lerp(_Dark.rgb, _Under.rgb, 0.18), lenticel * 0.94);
    colour = lerp(colour, _Dark.rgb * (0.75 + 1.6 * saturate(fine.x + 0.25)), scar);

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    // Relief that a pixel cannot show flattens, as a normal map's does in its mipmaps.
    slope = clamp(slope, -2.0, 2.0) * (1.0 - far) / (1.0 + 150.0 * max(reach - 0.002, 0.0));

    surface = (SurfaceData)0;
    surface.albedo = lerp(colour, _BaseColor.rgb, far);
    surface.smoothness = lerp(lerp(0.22, 0.12, peel), 0.06, max(lenticel, scar));
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = 1.0 - 0.3 * furrow * scar;
    surface.alpha = 1.0;
}

#endif
