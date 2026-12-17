// The surface of "Procedural Materials/Paper Lit": PaperGenerator's aged sheet worked out in every pixel, with no texture read.
// One sheet over the tile: folded in thirds across and halves down, with rings of tea, foxing spots, yellowing and lines of
// handwriting inside a margin. The writing and the stains are placed as the baked ones are in kind, not in detail. The normal
// is the slope of the height from the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_PAPER_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_PAPER_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of this many metres, both ways.
#define SheetCells(metres) max((int2)round(_Tile.xy / (metres)), 1)

// Rings where a cup stood, and the blot of what spilled: ring in x, the stain inside it in y. Each is one of a scatter of
// points, one to a cell, and none reaches further than the four cells nearest the pixel.
float2 SheetRings(float2 uv, float reach) {
    int2 count = SheetCells(0.2);
    float2 at = uv * count;
    int2 first = (int2)floor(at - 0.5);
    float2 size = _Tile.xy / count;
    float2 stain = 0.0;
    [unroll] for (int y = 0; y <= 1; y++) {
        [unroll] for (int x = 0; x <= 1; x++) {
            int2 c = first + int2(x, y);
            int2 id = DtWrapOnce(c, count);
            float3 h = DtFast3(id, 12u), g = DtFast3(id, 13u);
            float r = length((at - c - (0.2 + 0.6 * h.xy)) * size);
            float on = step(1.0 - 0.9 * _Look.z, h.z);
            float radius = min(size.x, size.y) * (0.19 + 0.3 * g.x);
            float width = 0.0016 + 0.0024 * g.y;
            float wide = sqrt(width * width + reach * reach);
            float off = (r - radius) / wide;
            stain.x = max(stain.x, on * exp(-off * off) * (width / wide) * (0.55 + 0.45 * g.z));
            stain.y = max(stain.y, on * 0.45 * (1.0 - smoothstep(0.0, radius, r)) * g.y);
        }
    }
    return stain;
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel. Lines of writing fade to their mean as it grows.
    float reach = max(length(dmx), length(dmy));
    float far = smoothstep(0.005, 0.014, reach);
    uv = frac(uv);
    float2 page = uv * _Tile.xy;

    float2 wave = DtFastNoise2(uv, SheetCells(0.12), 3u);
    float2 cloud = DtFastNoise2(uv, SheetCells(0.06), 24u);

    // Folds, in thirds across the sheet and halves down it: a groove with a lip to either side, worn through in places.
    float groove = 0.0, lip = 0.0;
    [branch] if (_Look.y > 0.001) {
        float2 q = page + 0.0035 * wave;
        float d = min(min(abs(q.y - _Tile.y / 3.0), abs(q.y - 2.0 * _Tile.y / 3.0)), abs(q.x - 0.5 * _Tile.x));
        float worn = smoothstep(-0.25, 0.25, 0.6 * DtFastNoise(uv, SheetCells(0.07), 16u) + 0.25 * cloud.x + 0.6 * (_Look.y - 0.5));
        float wide = sqrt(0.0013 * 0.0013 + reach * reach);
        float g = d / wide, l = (d - 0.0032) / 0.0018;
        groove = exp(-g * g) * (0.0013 / wide) * worn;
        lip = exp(-l * l) * worn * (1.0 - smoothstep(0.001, 0.003, reach));
    }
    float tooth = DtFastFbmReach(uv, SheetCells(0.003), 20u, 3, reach, 0.6);
    float height = -0.0006 * groove + 0.00018 * lip + 0.00025 * wave.x + 0.00012 * cloud.y + 0.00004 * tooth;

    // Lines of writing in a margin: a row each, some left blank, words that start and stop, strokes that waver up and down.
    float ink = 0.0;
    float margin = step(0.035, page.x) * step(page.x, _Tile.x - 0.035) * step(0.04, page.y) * step(page.y, _Tile.y - 0.04);
    [branch] if (_Look.w > 0.001 && margin > 0.0 && far < 1.0) {
        float rowHeight = 0.0085;
        float rowAt = page.y / rowHeight;
        int row = (int)floor(rowAt);
        float inRow = (frac(rowAt) - 0.35) * rowHeight;
        float words = smoothstep(-0.12, 0.12, DtFastNoise(float2(uv.x, 0.5), int2(SheetCells(0.05).x, 1), 72u + (uint)row * 3u));
        float scribble = DtFastNoise(float2(uv.x, 0.5), int2(SheetCells(0.0036).x, 1), 76u + (uint)row * 5u);
        float thin = 0.00034 + 0.0003 * (0.5 + 0.5 * scribble);
        DtFastLine stroke = DtFastStripe(abs(inRow - 0.0016 * scribble), thin + 0.0002, 0.0002, reach);
        ink = saturate(stroke.shape * stroke.cover * words * step(0.1, DtFast1(int2(row, 0), 70u)) * _Look.w * 1.2);
    }

    // Paper: pale, mottled, and yellowed in clouds.
    float3 paper = _Paper.rgb * (1.0 + 0.08 * cloud.x + 0.04 * cloud.y + 0.05 * tooth);
    float yellow = smoothstep(-0.25, 0.4, 0.5 * wave.y + 0.2 * cloud.y + 0.5 * (_Look.x - 0.4));
    paper = lerp(paper, paper * float3(1.0, 0.84, 0.58), 0.7 * yellow * _Look.x);
    // Foxing: small brown spots, here and there.
    float fox = 0.0;
    [branch] if (_Look.x > 0.001) {
        float patchy = smoothstep(0.0, 0.5, 0.6 * cloud.y + 0.3);
        fox = DtFastDots(uv, SheetCells(0.012), 40u, 0.1 * _Look.x * patchy * 1.3, 0.28, reach);
    }
    float2 rings = 0.0;
    [branch] if (_Look.z > 0.001) {
        rings = SheetRings(uv + 0.004 * wave.yx / _Tile.xy, reach);
    }
    float3 colour = lerp(paper, _Stain.rgb * (0.85 + 0.3 * cloud.x), 0.65 * fox);
    colour = lerp(colour, paper * float3(0.95, 0.78, 0.55), rings.y);
    colour = lerp(colour, _Stain.rgb, 0.7 * rings.x);
    // A fold wears the paper pale along its crest and dirty in its groove.
    float creased = groove + 0.6 * lip;
    colour = lerp(colour, colour * 1.12, 0.5 * saturate(creased) * (1.0 - smoothstep(0.0, 0.6, creased)));
    colour *= 1.0 - 0.1 * smoothstep(0.6, 1.0, creased);
    colour = lerp(colour, _Ink.rgb * (0.8 + 0.5 * cloud.x), 0.9 * ink);

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    slope = clamp(slope, -2.0, 2.0) * (1.0 - far);

    // Where one pixel holds several lines of writing, the mean.
    colour = lerp(colour, _BaseColor.rgb, far);

    surface = (SurfaceData)0;
    surface.albedo = colour;
    surface.smoothness = lerp(0.14, 0.28, ink);
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = 1.0;
    surface.alpha = 1.0;
}

#endif
