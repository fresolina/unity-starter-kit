// The surface of "Procedural Materials/Plaster Lit": PlasterGenerator's clay plaster worked out in every pixel, with no texture
// read. A lumpy face with grit and pits, darker patches, hairline cracks in places and pieces of straw. The layout is the baked
// one in kind, not in detail. The normal is the slope of the height from the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_PLASTER_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_PLASTER_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of x by y metres.
#define PlasterCells(x, y) max((int2)round(_Tile.xy / float2(x, y)), 1)

// Pieces of straw: at most one in a cell, a thin stroke turned at random that stays inside it, so that no neighbour is looked at.
DtFastLine PlasterStraw(float2 uv, float amount, float reach) {
    int2 count = PlasterCells(0.036, 0.036);
    float2 x = uv * count;
    int2 cell = DtWrapOnce((int2)floor(x), count);
    float3 h = DtFast3(cell, 71u);
    float2 h2 = DtFast2(cell, 72u);
    float2 size = _Tile.xy / count;
    float2 d = (x - floor(x) - (0.4 + 0.2 * h.xy)) * size;
    float2 along = h2 - 0.5;
    along *= rsqrt(max(dot(along, along), 1e-4));
    float half_ = 0.005 + 0.007 * frac(h.x * 7.31);
    DtFastLine o = DtFastStripe(length(d - along * clamp(dot(d, along), -half_, half_)), 0.0007, 0.0004, reach);
    o.cover *= step(h.z, amount * 0.85);
    return o;
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel. Lumps of a decimetre fade out as it grows.
    float reach = max(length(dmx), length(dmy));
    float far = smoothstep(0.02, 0.06, reach);
    uv = frac(uv);

    // The face: lumps, strokes drawn across, and grain down to the size of a pixel.
    float2 lumps = DtFastNoise2(uv, PlasterCells(0.12, 0.12), 11u);
    float2 small = DtFastNoise2(uv, PlasterCells(0.05, 0.05), 31u);
    float drawn = DtFastNoise(uv, PlasterCells(0.09, 0.025), 17u);
    float grain = DtFastFbmReach(uv, PlasterCells(0.016, 0.016), 23u, 5, reach, 0.65);
    float2 moved = uv + small * 0.004 / _Tile.xy;
    float pit = DtFastDots(moved, PlasterCells(0.012, 0.012), 29u, 0.18, 0.3, reach);
    float height = _Look.x * (0.0045 * lumps.x + 0.0016 * small.x + 0.001 * drawn) + 0.0007 * grain - 0.0012 * pit;

    // Cracks run where a slow noise crosses zero, in some places only. Their distance in metres from the noise's steepness.
    DtFastLine crackLine = (DtFastLine)0;
    [branch] if (_Look.y > 0.01) {
        float open = saturate(DtFastNoise(uv, PlasterCells(0.2, 0.2), 43u) * 3.0 + _Look.y * 3.0 - 2.4);
        [branch] if (open > 0.0) {
            float2 bent = uv + 0.006 * small / _Tile.xy;
            // The grain roughens its line.
            float away = abs(DtFastNoise(bent, PlasterCells(0.14, 0.14), 41u)) / 8.0 + 0.0006 * grain;
            crackLine = DtFastStripe(away, 0.001, 0.001, reach);
            crackLine.cover *= open;
            height -= 0.0012 * open * (1.0 - smoothstep(0.0, 0.003 + 2.0 * reach, away));
        }
    }
    float crack = crackLine.shape * crackLine.cover;

    float straw = 0.0;
    [branch] if (_Look.z > 0.001 && reach < 0.006) {
        DtFastLine stroke = PlasterStraw(moved, _Look.z, reach);
        straw = stroke.shape * stroke.cover * (1.0 - smoothstep(0.003, 0.006, reach));
        height += 0.0007 * straw;
    }

    // Uneven, darker patches, and single grains lighter and darker than the clay.
    float stain = saturate(0.35 + 0.5 * lumps.y + 0.25 * small.y + 0.45 * DtFastNoise(uv, PlasterCells(0.28, 0.28), 47u));
    float3 colour = lerp(_Colour.rgb, _Stain.rgb, stain);
    float light = DtFastDots(moved, PlasterCells(0.008, 0.008), 205u, 0.22, 0.3, reach);
    float dark = DtFastDots(moved, PlasterCells(0.008, 0.008), 206u, 0.22, 0.3, reach);
    colour *= (1.0 + 0.16 * drawn * small.y + 0.36 * grain + 0.35 * light) * (1.0 - 0.3 * dark);
    colour = lerp(colour, _Straw.rgb, straw * 0.85);
    colour *= 1.0 - 0.55 * crack;

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    // Relief that a pixel cannot show flattens, as a normal map's does in its mipmaps.
    slope = clamp(slope, -2.0, 2.0) * (1.0 - far) / (1.0 + 100.0 * max(reach - 0.003, 0.0));

    // Where one pixel holds many lumps, the mean.
    colour = lerp(colour, _BaseColor.rgb, far);

    surface = (SurfaceData)0;
    surface.albedo = colour;
    surface.smoothness = 0.06;
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = 1.0 - 0.3 * max(crack, pit);
    surface.alpha = 1.0;
}

#endif
