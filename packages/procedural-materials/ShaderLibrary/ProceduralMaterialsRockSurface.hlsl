// The surface of "Procedural Materials/Rock Lit": RockGenerator's natural rock worked out in every pixel, with no texture read.
// Its face is the lower envelope of tilted planes round scattered points, broad flat breaks that meet in sharp edges, with the
// folds of a noise for the smaller ones. Cracks open along some of those edges, and it has beds, veins, grains of mineral, lichen and damp. The layout is the baked
// one in kind, not in detail. The normal is the slope of the height from the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_ROCK_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_ROCK_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of this many metres, both ways.
#define RockCells(metres) max((int2)round(_Tile.xy / (metres)), 1)

// Planes of about a size, each through a scattered point and tilted its own way: the lowest wins. The lowest, about 0 to 1, and
// how far the next lies above it, which is 0 on the edge between two planes.
float2 RockBroken(float2 uv, int2 count, uint salt) {
    float2 at = uv * count;
    int2 home = (int2)floor(at);
    float2 f = at - home;
    float low = 1e9, next = 1e9;
    [unroll] for (int y = -1; y <= 1; y++) {
        [unroll] for (int x = -1; x <= 1; x++) {
            float3 h = DtFast3(DtWrapOnce(home + int2(x, y), count), salt);
            float2 p = f - int2(x, y) - (0.15 + 0.7 * h.xy);
            float2 tilt = frac(h.yz * 7.31 + h.x * 3.17) - 0.5;
            float plane = h.z * 0.7 + dot(p, tilt) * 1.5 + dot(p, p) * 1.1;
            next = min(next, max(plane, low));
            low = min(low, plane);
        }
    }
    return float2(low, next - low);
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel. The broad planes fade out as it grows.
    float reach = max(length(dmx), length(dmy));
    float far = smoothstep(0.08, 0.25, reach);
    uv = frac(uv);

    // Two bends of the plane: a broad one for the large breaks, a fine one for the small, the cracks and the veins.
    float2 broad = DtFastNoise2(uv, RockCells(0.3), 1u);
    float2 fine = DtFastNoise2(uv, RockCells(0.09), 7u);
    float2 w = uv + (0.08 * broad + 0.02 * fine) / _Tile.xy;
    float2 big = RockBroken(w, max((int2)round(_Tile.xy / 0.66), 1), 10u);
    int2 bigCount = RockCells(0.66);

    // Grain down to the size of a pixel, and the sharp folds of a noise.
    float grain = DtFastFbmReach(uv, RockCells(0.02), 33u, 4, reach, 0.65);
    float2 folds = DtFastNoise2(w, RockCells(0.17), 30u);

    float height = _Look.x * (0.075 * (big.x - 0.4) - 0.014 * abs(folds.y)) + 0.0045 * abs(folds.x) + 0.0018 * abs(fine.y)
        + 0.0022 * grain;

    // Beds lie level, and some stand out from the others. They break off and start again along their length.
    float bed = 0.0;
    [branch] if (_Look.w > 0.001) {
        float2 level = float2(0.25, w.y);
        int2 beds = int2(1, RockCells(0.11).y);
        bed = 0.5 * DtFastNoise(level, beds, 40u) + 0.25 * DtFastNoise(level, beds * 2, 41u);
        float ledge = smoothstep(-0.1, 0.25, 0.7 * DtFastNoise(w, max((int2)round(_Tile.xy / float2(0.35, 0.11)), 1), 38u));
        height += _Look.w * 0.014 * smoothstep(-0.14, 0.14, bed) * ledge;
    }

    // Cracks: some stretches of the edges between the planes, where they have opened. The walls are wider than the dark line.
    DtFastLine crackLine = (DtFastLine)0;
    [branch] if (_Look.y > 0.001) {
        float open = smoothstep(-0.2, 0.1, 0.6 * broad.y + 0.15 * folds.y + 0.45 * (_Look.y - 0.6));
        float away = big.y * 0.8 * (_Tile.x / bigCount.x);
        crackLine = DtFastStripe(away, 0.004, 0.003, reach);
        crackLine.cover *= open;
        height -= 0.004 * open * (1.0 - smoothstep(0.0, 0.011 + 2.0 * reach, away));
    }
    float crack = crackLine.shape * crackLine.cover;

    // Two minerals in patches.
    float patches = 0.6 * DtFastNoise(w, RockCells(0.4), 64u) + 0.3 * DtFastNoise(w, RockCells(0.18), 65u) + 0.15 * fine.x;
    float3 colour = lerp(_Colour.rgb, _Second.rgb, 0.8 * smoothstep(-0.18, 0.3, patches));
    float2 mottle = DtFastNoise2(uv, RockCells(0.035), 72u);
    colour *= 1.0 + 0.2 * broad.x + 0.12 * folds.y + 0.12 * mottle.x + 0.22 * grain;
    // Thin pale veins, here and there.
    float vein = smoothstep(0.0, 0.2, 0.7 * broad.y);
    [branch] if (vein > 0.0) {
        float wander = 0.5 * DtFastNoise(w, RockCells(0.7), 76u) + 0.25 * DtFastNoise(w, RockCells(0.35), 77u) + 0.03 * mottle.y;
        DtFastLine line_ = DtFastStripe(abs(wander) / 1.8, 0.004, 0.004, reach);
        vein *= line_.shape * line_.cover;
    }
    colour = lerp(colour, _Second.rgb * 1.7, vein * 0.55);
    colour *= 1.0 + _Look.w * 0.45 * bed;
    float smoothness = 0.16;

    // Grains a few millimetres across: dark mica and pale feldspar. Looked up where the noise has moved the point to, or the
    // grid of their cells would show.
    [branch] if (_Look.z > 0.001) {
        float2 flecked = uv + mottle * 0.006 / _Tile.xy;
        float dark = DtFastDots(flecked, RockCells(0.008), 86u, 0.5 * _Look.z, 0.3, reach);
        float pale = DtFastDots(flecked, RockCells(0.0075), 87u, 0.6 * _Look.z, 0.3, reach);
        colour *= 1.0 - 0.62 * dark;
        colour = lerp(colour, float3(0.6, 0.58, 0.54), 0.6 * pale);
        smoothness += 0.26 * dark + 0.14 * pale;
    }

    // Lichen in ragged patches.
    [branch] if (_Weather.x > 0.001) {
        float patch_ = 0.5 * DtFastNoise(uv, RockCells(0.28), 90u) + 0.25 * DtFastNoise(uv, RockCells(0.14), 91u)
            + 0.2 * mottle.y + 0.2 * grain;
        float grown = smoothstep(0.0, 0.04, patch_ - 0.62 + 0.55 * _Weather.x);
        [branch] if (grown > 0.0) {
            float3 lichen = _Lichen.rgb * (0.8 + 0.3 * DtFastNoise(uv, RockCells(0.012), 96u) + 0.3 * mottle.x);
            colour = lerp(colour, lichen, grown * 0.92);
            smoothness = lerp(smoothness, 0.04, grown);
        }
    }

    // Cracks and hollows gather dirt.
    colour *= 1.0 - 0.65 * crack;
    colour *= 1.0 - 0.18 * smoothstep(0.35, 0.0, big.x);

    // Water seeps down in streaks and stands in patches.
    float wet = 0.0;
    [branch] if (_Weather.y > 0.001) {
        float2 down = uv + 0.05 * broad / _Tile.xy;
        float streak = 0.6 * DtFastNoise(down, max((int2)round(_Tile.xy / float2(0.14, 0.8)), 1), 104u) + 0.15 * fine.x;
        float pool = 0.6 * DtFastNoise(down, RockCells(0.55), 108u) + 0.15 * folds.x;
        wet = smoothstep(-0.02, 0.22, 0.7 * streak + pool + 0.4 * (_Weather.y - 0.75)) * saturate(_Weather.y * 2.0);
    }
    colour *= 1.0 - 0.4 * wet;
    smoothness = lerp(smoothness, 0.52, wet);

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    // Relief that a pixel cannot show flattens, as a normal map's does in its mipmaps. A film of water smooths the grain.
    slope = clamp(slope, -2.0, 2.0) * (1.0 - far) / (1.0 + 100.0 * max(reach - 0.003, 0.0)) * (1.0 - 0.4 * wet);

    // Where one pixel holds many planes, the mean.
    colour = lerp(colour, _BaseColor.rgb, far);
    smoothness = lerp(smoothness, 0.16, far);

    surface = (SurfaceData)0;
    surface.albedo = colour;
    surface.smoothness = smoothness;
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = lerp(1.0 - 0.25 * smoothstep(0.35, 0.0, big.x) - 0.3 * crack, 1.0, far);
    surface.alpha = 1.0;
}

#endif
