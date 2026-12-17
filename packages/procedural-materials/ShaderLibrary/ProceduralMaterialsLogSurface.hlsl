// The surface of "Procedural Materials/Log Lit": LogGenerator's weathered log worked out in every pixel, with no texture read.
// Its side, u along it and v round it, has silvered grain running round knots, long drying cracks and patches of bark left on;
// its sawn end has rings, splits from the pith and bark round the edge. The layout is the baked one in kind, not in detail. The
// normal is the slope of the height from the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_LOG_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_LOG_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of x by y metres, x along the log.
#define LogCells(x, y) max((int2)round(_Tile.xy / float2(x, y)), 1)

// 1 where a pixel can show a feature this many metres wide, 0 where it cannot.
float LogShows(float size, float reach) {
    return 1.0 - smoothstep(0.35 * size, 0.8 * size, reach);
}

// Knots, at most one in each cell: how far inside one a point is (0 outside, 1 at its middle), and how far the grain bends out
// round it, across the log. None reaches further than the four cells nearest the pixel.
float2 LogKnot(float2 uv, float amount) {
    int2 count = LogCells(0.4, 0.2);
    float2 size = _Tile.xy / count;
    float2 at = uv * count;
    int2 first = (int2)floor(at - 0.5);
    float2 result = 0.0;
    [unroll] for (int y = 0; y <= 1; y++) {
        [unroll] for (int x = 0; x <= 1; x++) {
            int2 c = first + int2(x, y);
            int2 id = DtWrapOnce(c, count);
            float3 h = DtFast3(id, 61u);
            float2 d = (at - c - (0.15 + 0.7 * h.xy)) * size;
            float wide = frac(h.z * 7.31);
            float radius = 0.011 + 0.024 * wide * wide;
            float on = step(h.z, amount);
            result.x = max(result.x, on * saturate(1.0 - length(d / float2(radius * 1.5, radius))));
            float2 q = d / float2(radius * 5.0, radius * 2.2);
            result.y += on * (d.y < 0.0 ? -1.0 : 1.0) * 1.6 * radius * exp(-dot(q, q));
        }
    }
    return result;
}

// Drying cracks along the log, at most one in each cell, thinning to both ends and kept inside their row of cells. 0 outside,
// 1 deep in one. p is in metres.
float LogCheck(float2 p, float amount, float reach, out float wall) {
    int2 count = LogCells(0.45, 0.045);
    float2 size = _Tile.xy / count;
    float2 at = p / size;
    int2 home = (int2)floor(at);
    float result = 0.0;
    wall = 0.0;
    [unroll] for (int x = -1; x <= 1; x++) {
        int2 cell = home + int2(x, 0);
        int2 id = DtWrapOnce(cell, count);
        float3 h = DtFast3(id, 72u);
        float2 g = DtFast2(id, 73u);
        float2 d = p - (cell + float2(h.x, 0.3 + 0.4 * h.y)) * size;
        float taper = saturate(1.0 - abs(d.x) / (0.09 + 0.3 * g.x * g.x)) * step(h.z, amount * 0.9);
        float width = (0.0016 + 0.006 * g.y * g.y) * sqrt(taper);
        [flatten] if (taper > 0.0) {
            DtFastLine line_ = DtFastStripe(abs(d.y), 0.75 * width, 0.25 * width, 0.7 * reach);
            result = max(result, line_.shape * line_.cover);
            wall = max(wall, saturate(1.0 - abs(d.y) / (1.6 * width + reach)) * line_.cover);
        }
    }
    return result;
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel.
    float reach = max(length(dmx), length(dmy));
    float far = smoothstep(0.02, 0.06, reach);
    uv = frac(uv);

    float3 colour = 0.0;
    float height = 0.0, crack = 0.0, bark = 0.0, inner = 0.0, occlusion = 1.0;
    float2 rough = DtFastNoise2(uv, LogCells(0.012, 0.012), 95u);
    rough *= LogShows(0.012, reach);

    [branch] if (_Look.w > 0.5) {
        // The sawn end. The pith is a little off the middle, and no ring is a true circle.
        float2 from = (uv - 0.5) * _Tile.xy;
        float ragged = 0.003 * DtFastNoise(uv, LogCells(0.02, 0.02), 11u);
        float dist = length(from);
        float r = dist + ragged;
        float ring = length(from - float2(0.008, -0.005)) + 0.6 * ragged;
        float turns = ring / 0.0055;
        float strength = 0.6 + 0.8 * DtFast1(int2((int)turns, 3), 13u);
        float shown = LogShows(0.0022, reach);
        float t = frac(turns);
        float late = smoothstep(0.45, 0.85, t) * (1.0 - smoothstep(0.9, 1.0, t)) * strength;
        late = lerp(0.28, late, shown);

        // Splits from the pith.
        float angle = atan2(from.y, from.x);
        float split = 0.0;
        [unroll] for (int k = 0; k < 6; k++) {
            float3 h = DtFast3(int2(k, 0), 21u);
            float turn = angle - ((k + h.x) * 1.0471976 - 3.14159265);
            turn -= 6.2831853 * round(turn / 6.2831853);
            float far_ = 0.045 + 0.06 * h.y;
            float width = 0.0045 * saturate(r / far_) * step(r, far_ + 0.035);
            [flatten] if (h.z <= _Look.y * 0.8 && abs(turn) < 1.0 && width > 0.0) {
                DtFastLine line_ = DtFastStripe(abs(turn * r + 0.6 * ragged), 0.6 * width, 0.4 * width, reach);
                split = max(split, line_.shape * line_.cover);
            }
        }
        crack = split;
        bark = smoothstep(0.088 - reach, 0.093 + reach, r);
        inner = smoothstep(0.081 - reach, 0.085 + reach, r);
        // No rings in the bark.
        late *= 1.0 - inner;
        height = 0.0006 * late + 0.0008 * DtFastNoise(uv, LogCells(0.004, 0.03), 31u) * LogShows(0.004, reach) + 0.003 * bark
            - 0.005 * crack;

        // Heart wood darker than the sap wood round it; late wood darker still. Weathered grey from outside in, unevenly.
        colour = _Wood.rgb * lerp(0.75, 1.25, smoothstep(0.035, 0.06, dist));
        colour *= 1.0 - 0.45 * late;
        float2 cloud = DtFastNoise2(uv, LogCells(0.05, 0.05), 81u);
        float grey = saturate(0.45 + 0.9 * cloud.x + 0.4 * cloud.y * rough.x);
        colour = lerp(colour, _Silver.rgb * (1.0 - 0.35 * late), 0.55 * grey);
        colour *= 1.0 + 0.25 * DtFastNoise(uv, LogCells(0.003, 0.003), 83u) * LogShows(0.003, reach);
        colour = lerp(colour, _InnerBark.rgb * (1.0 + 0.45 * rough.x), saturate(max(bark, 0.45 * inner) / 0.45) * 0.9);
        colour = lerp(colour, _Bark.rgb * (1.0 + 0.65 * rough.x), saturate((bark - 0.45) / 0.55));
    } else {
        float2 knot = 0.0;
        [branch] if (_Look.z > 0.001) {
            knot = LogKnot(uv, _Look.z);
        }
        float2 sway = DtFastNoise2(uv, LogCells(0.5, 0.2), 13u);
        float2 bent = uv;
        bent.y += -knot.y / _Tile.y + 0.005 * sway.x;

        float grain = 0.6 * DtFastNoise(bent, LogCells(0.22, 0.007), 17u) * LogShows(0.007, reach)
            + 0.3 * DtFastNoise(bent, LogCells(0.11, 0.0035), 18u) * LogShows(0.0035, reach);
        float wall = 0.0;
        [branch] if (_Look.y > 0.01) {
            float wander = 0.002 * DtFastNoise(uv, LogCells(0.08, 0.05), 71u);
            crack = LogCheck(float2(m.x, (frac(bent.y) * _Tile.y) + wander), _Look.y, reach, wall);
            // Finer, shallower ones where the grain has parted.
            float parted = saturate(DtFastNoise(uv, LogCells(0.25, 0.1), 23u) * 3.0);
            DtFastLine fineLine = DtFastStripe(abs(DtFastNoise(bent, LogCells(0.3, 0.014), 19u)) * 0.012, 0.00025, 0.0004, reach);
            crack = max(crack, 0.7 * parted * fineLine.shape * max(fineLine.cover, 0.6) * LogShows(0.004, reach));
        }

        // Bark: ragged patches, longer along the log, in ridged plates.
        float furrow = 0.0;
        [branch] if (_Look.x > 0.01) {
            float cover = 0.55 * DtFastNoise(uv, LogCells(0.65, 0.14), 41u) + 0.27 * DtFastNoise(uv, LogCells(0.32, 0.07), 42u)
                + 0.18 * DtFastNoise(uv, LogCells(0.05, 0.03), 47u) + 0.05 * rough.y;
            float edge = lerp(0.62, -0.1, _Look.x);
            bark = smoothstep(edge - 0.5 * reach, edge + 0.012 + 0.5 * reach, cover);
            inner = smoothstep(edge - 0.045, edge - 0.02, cover);
            [branch] if (bark > 0.0) {
                float ridge = DtFastNoise(uv + 0.004 * rough / _Tile.xy, LogCells(0.07, 0.016), 53u);
                furrow = 1.0 - smoothstep(0.0, 0.22 + 20.0 * reach, abs(ridge));
            }
        }
        float lumps = DtFastNoise(uv, LogCells(0.35, 0.1), 29u);
        height = 0.0022 * lumps + 0.0012 * grain + 0.002 * smoothstep(0.0, 0.5, knot.x) - 0.004 * wall;
        height = lerp(height, 0.0055 + 0.0012 * rough.x - 0.0045 * furrow, bark);
        height += 0.0012 * inner * (1.0 - bark);
        crack *= 1.0 - bark;
        occlusion = 1.0 - 0.25 * furrow * bark;

        float2 along = DtFastNoise2(uv, LogCells(0.6, 0.05), 81u);
        float fibres = DtFastNoise(uv, LogCells(0.3, 0.009), 85u);
        float silver = smoothstep(-0.12, 0.3, 0.7 * along.x + 0.35 * fibres);
        colour = lerp(_Wood.rgb, _Silver.rgb, silver * 0.85);
        // Fine dark and light fibres along the log.
        float fibre = DtFastNoise(bent, LogCells(0.09, 0.003), 89u) * LogShows(0.003, reach);
        colour *= 1.0 + 0.55 * fibre * fibre * fibre + 0.3 * grain + 0.14 * along.y + 0.08 * sway.y;
        // Grain lines, parting round the knots, and the knots: a dark heart in a ring of its own.
        DtFastLine lineGrain = DtFastStripe(abs(DtFastNoise(bent, LogCells(0.3, 0.011), 97u)) * 0.011, 0.0005, 0.0006, reach);
        colour *= 1.0 - 0.38 * lineGrain.shape * lineGrain.cover;
        colour = lerp(colour, _Wood.rgb * 0.8, smoothstep(0.0, 0.15, knot.x));
        colour *= 1.0 - 0.45 * smoothstep(0.16, 0.28, knot.x) * smoothstep(0.44, 0.32, knot.x);
        colour = lerp(colour, _Wood.rgb * 0.28, smoothstep(0.45, 0.6, knot.x));
        colour = lerp(colour, _InnerBark.rgb * (1.0 + 0.45 * rough.x), saturate(max(bark, 0.45 * inner) / 0.45) * 0.9);
        float3 skin = _Bark.rgb * (1.0 + 0.65 * rough.x) * lerp(0.6, 1.25, saturate(height * 220.0 - 0.3));
        colour = lerp(colour, skin, saturate((bark - 0.45) / 0.55));
    }
    colour *= 1.0 - 0.82 * crack;

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    // Relief that a pixel cannot show flattens, as a normal map's does in its mipmaps.
    slope = clamp(slope, -2.0, 2.0) * (1.0 - far) / (1.0 + 100.0 * max(reach - 0.003, 0.0));

    colour = lerp(colour, _BaseColor.rgb, far);

    surface = (SurfaceData)0;
    surface.albedo = colour;
    surface.smoothness = 0.08;
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = occlusion * (1.0 - 0.4 * crack);
    surface.alpha = 1.0;
}

#endif
