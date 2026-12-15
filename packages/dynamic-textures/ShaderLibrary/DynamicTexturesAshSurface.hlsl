// The surface of "Dynamic Textures/Ash Lit": AshGenerator's look worked out in every pixel, with no texture read. Its noise
// comes from a cheap computed hash (DynamicTexturesFastNoise.hlsl) and has fewer octaves than the baked textures', and what only
// shows where the eye is close or where charcoal lies is worked out only there. The layout is the baked one in kind, not
// in detail: the blocks of charcoal, their edges, cracks and embers are as sharp at any distance. The normal is the slope
// of the height from the pixel's neighbours (ddx, ddy), so edges are two pixels soft.
#ifndef DYNAMIC_TEXTURES_ASH_SURFACE_INCLUDED
#define DYNAMIC_TEXTURES_ASH_SURFACE_INCLUDED

#include "Packages/com.acurati.dynamic-textures/ShaderLibrary/DynamicTexturesFastNoise.hlsl"

#define AshCells(metres) max((int2)round(_Tile.xy / (metres)), 1)

// Smooth fields from waves, where lattice noise would take several octaves of hashes: each wave is a sine across the tile, a
// whole number of cycles in x and y (for a tile of 0.8 m, and scaled with the tile, so that a lump keeps its size), so
// the field repeats with the tile. They go in directions and at sizes spread out so that nothing lines up, and what
// they add up to is as smooth as the noise, with no grid. x and y are the cycles, z the phase in turns, w the weight; a field
// is some of them in a row, and its spread is that of the noise it replaced.
static const float4 s_ashWaves[] = {
    // Lumps: first 0, count 10
    float4(2, 1, 0.688, 0.1407),
    float4(1, -2, 0.306, 0.1501),
    float4(1, 3, 0.924, 0.1501),
    float4(4, -1, 0.542, 0.1313),
    float4(0, 6, 0.160, 0.1032),
    float4(5, -4, 0.778, 0.0750),
    float4(3, 4, 0.396, 0.0657),
    float4(8, 1, 0.014, 0.0563),
    float4(10, -5, 0.632, 0.0469),
    float4(11, 9, 0.250, 0.0375),
};

float AshWaves(float2 uv, int first, int count) {
    float2 scale = _Tile.xy * 1.25;
    // The seed moves the whole field, as far apart for each field: the waves are set so that any place in them looks right.
    uv += frac(_Seed * float2(0.318, 0.618) + float2(0.43, 0.17) * first);
    float sum = 0.0;
    [unroll] for (int k = 0; k < count; k++) {
        float4 w = s_ashWaves[first + k];
        float turns = dot(round(w.xy * scale), uv) + w.z;
        sum += w.w * sin(6.2831853 * frac(turns));
    }
    return sum;
}

// Above 0 where a piece of charcoal lies: ragged lumps of a hand's size, more of them with more Pieces.
float AshLumps(float2 uv, float jitter) {
    return AshWaves(uv, 0, 10) + 0.1 * (jitter - 0.5) - (0.712 - 0.9 * _Look.x);
}

struct AshBlock {
    float inside;   // 1 if the point's block is part of a piece
    float beyond;   // 1 if the block across the nearest border is
    float edge;     // metres to that border
};

// Charcoal cracks into blocks of a few centimetres, and a piece is the blocks that lie in a lump: a Voronoi scatter. The
// nearest border is looked for among the nine points around the pixel, the ones the nearest point was picked from: a
// border near the pixel is always to one of them, which a search around the nearest point, that has to hash its eight
// neighbours again, does not always find.
AshBlock AshBlocks(float2 uv, float reach) {
    int2 count = AshCells(0.03);
    float2 x = uv * count;
    int2 home = (int2)floor(x);
    float2 f = x - home;
    float2 cell = _Tile.xy / count;
    // Each point's place from the pixel in metres, its random value, and its squared distance.
    float2 points[9];
    float values[9];
    float distances[9];
    float best = 1e9;
    int nearest = 0;
    float2 mr = 0.0;
    float mz = 0.0;
    [unroll] for (int j = -1; j <= 1; j++) {
        [unroll] for (int i = -1; i <= 1; i++) {
            int k = (j + 1) * 3 + i + 1;
            float3 h = DtFast3(DtWrapOnce(home + int2(i, j), count), 40u);
            float2 r = (int2(i, j) + 0.5 + (h.xy - 0.5) * 0.9 - f) * cell;
            float d = dot(r, r);
            points[k] = r;
            values[k] = h.z;
            distances[k] = d;
            if (d < best) {
                best = d;
                nearest = k;
                mr = r;
                mz = h.z;
            }
        }
    }
    // The border to another point is where the pixel is as far from both: (|r|^2 - |mr|^2) / (2 |r - mr|) metres away.
    float edge2 = 1e9;
    float2 other = 0.0;
    float oz = 0.0;
    [unroll] for (int k = 0; k < 9; k++) {
        float2 away = points[k] - mr;
        float gap = distances[k] - best;
        float border2 = gap * gap / (4.0 * max(dot(away, away), 1e-12));
        if (k != nearest && border2 < edge2) {
            edge2 = border2;
            other = points[k];
            oz = values[k];
        }
    }
    float edge = sqrt(edge2);
    AshBlock o;
    o.inside = step(0.0, AshLumps(uv + mr / _Tile.xy, mz)) * step(0.001, _Look.x);
    // What lies across the border matters only near it: the crack, the bevel and the hollow are all within 8.5 mm.
    o.beyond = 0.0;
    [branch] if (edge < 0.0085 + reach) {
        o.beyond = step(0.0, AshLumps(uv + other / _Tile.xy, oz)) * step(0.001, _Look.x);
    }
    o.edge = edge;
    return o;
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel. Blocks of a few centimetres and cracks of a millimetre fade out as it grows.
    float reach = max(length(dmx), length(dmy));
    float far = smoothstep(0.015, 0.05, reach);
    float fine = 1.0 - smoothstep(0.003, 0.012, reach);
    uv = frac(uv);

    AshBlock b = AshBlocks(uv, reach);
    // A crack lies only between two blocks of charcoal.
    float crack = 0.0;
    [branch] if (b.inside * b.beyond > 0.0) {
        float wide = b.edge + 0.0014 * (0.4 - DtFastNoise(uv, AshCells(0.05), 42u));
        crack = (1.0 - smoothstep(0.0004, 0.0016 + reach, wide)) * (1.0 - smoothstep(0.002, 0.01, reach));
    }
    float top = b.inside * lerp(smoothstep(0.0, 0.0035 + reach, b.edge), 1.0, b.beyond);
    float rim = (1.0 - b.inside) * b.beyond * (1.0 - smoothstep(0.0, 0.008 + reach, b.edge));

    // The smooth fields: drifts of ash and the embers' mask on cells of 16 cm, the ash's mottling and finer mounds on cells of 5 cm. Two
    // fields on one lattice share its hashes, which is most of what a noise costs.
    int2 broad = AshCells(0.16);
    int2 medium = AshCells(0.05);
    float2 drifts = 0.5 * DtFastNoise2(uv, broad, 8u) + 0.25 * DtFastNoise2(uv, broad * 2, 9u);
    float2 mottling = 0.5 * DtFastNoise2(uv, medium, 12u) + 0.25 * DtFastNoise2(uv, medium * 2, 13u);

    // The height in metres: mounds and drifts, then the pieces standing above them.
    float mounds = _Look.y * (0.008 * drifts.x + 0.003 * mottling.x);
    // Grain of a few millimetres, as round specks: light and dark ones, and larger dark flecks. They fade out as a pixel grows.
    // Grain from the size of a hand down to the size of a pixel: it goes on getting finer as the camera comes closer.
    float grain = DtFastFbmReach(uv, AshCells(0.02), 90u, 8, reach, 0.72);
    float light = 0.0, dark = 0.0, flecks = 0.0, pit = 0.0, glint = 0.0;
    [branch] if (fine > 0.0) {
        [branch] if (top > 0.0) {
            pit = fine * DtFastDots(uv, AshCells(0.003), 70u, 0.6, 0.3, reach);
            glint = fine * DtFastDots(uv, AshCells(0.0018), 71u, 0.5, 0.3, reach);
        }
        light = fine * DtFastDots(uv, AshCells(0.0025), 47u, 0.6, 0.3, reach);
        dark = fine * DtFastDots(uv, AshCells(0.004), 44u, 0.5, 0.3, reach);
        flecks = fine * DtFastDots(uv, AshCells(0.008), 60u, 0.3, 0.3, reach);
    }
    // The specks' relief and gloss stay small: at the size of a pixel they tilt the normal and flash the specular as the camera moves.
    float height = mounds + 0.0006 * grain - 0.0016 * rim;
    [branch] if (top > 0.0) {
        height += top * (0.0004 * (glint - pit) + 0.0008 * grain) + top * (0.004 + 0.002 * DtFastNoise(uv, AshCells(0.06), 46u) - 0.0011 * crack);
    }

    // Ash is paler on the heights and greyer in the hollows, with flecks in it.
    float low = smoothstep(-0.006, 0.008, height);
    float3 colour = lerp(_Deep.rgb, _Ash.rgb, low);
    colour *= 0.86 + 0.34 * mottling.y;
    colour *= 1.0 + 0.45 * grain + 0.22 * light - 0.25 * dark - 0.45 * flecks;
    float smoothness = 0.04;

    // Charcoal is black with a little shine, grey in its cracks, and dusted with ash.
    [branch] if (top > 0.0) {
        float3 coal = _Charcoal.rgb * (0.75 + 0.5 * DtFastFbm(uv, AshCells(0.02), 48u, 2) + 0.6 * grain + 0.45 * light - 0.35 * dark - 0.55 * pit + 0.6 * glint);
        float dust = smoothstep(0.1, 0.7, DtFastFbm(uv, AshCells(0.03), 52u, 2) + 0.15);
        coal = lerp(coal, _Ash.rgb * 0.75, 0.3 * dust);
        coal = lerp(coal, _Deep.rgb * 0.9, 0.55 * crack);
        colour = lerp(colour, coal, smoothstep(0.0, 0.6, top));
        smoothness = lerp(smoothness, (0.3 * (1.0 - dust) + 0.15 * glint) * (1.0 - crack), smoothstep(0.0, 0.6, top));
    }

    // Embers glow in the gaps under the pieces and through their cracks, hottest where the fire was.
    float3 glow = 0.0;
    float hot = smoothstep(0.0, 0.3, drifts.y + 0.8 * (_Look.z - 0.5)) * step(0.001, _Look.z);
    [branch] if (hot > 0.0) {
        float flicker = smoothstep(0.1, 0.9, 0.65 + 1.6 * DtFastFbm(uv, AshCells(0.018), 56u, 2));
        float heat = saturate((rim + 0.8 * crack) * hot * flicker * 1.3);
        glow = lerp(float3(0.2, 0.005, 0.0), _Ember.rgb, smoothstep(0.2, 0.8, heat));
        glow = lerp(glow, float3(1.0, 0.6, 0.15), smoothstep(0.8, 1.0, heat)) * smoothstep(0.02, 0.5, heat);
        // Ash over a bed of embers glows dull red.
        glow += float3(0.03, 0.003, 0.0) * hot * flicker * (1.0 - top) * smoothstep(0.1, 0.9, 1.0 - low);
        colour *= 1.0 - 0.6 * saturate(heat * 1.5);
        glow = saturate(glow);
    }

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    slope = clamp(slope, -2.0, 2.0) * (1.0 - far);

    // Where one pixel holds many blocks, the mean.
    colour = lerp(colour, _BaseColor.rgb, far);
    glow = lerp(glow, float3(0.06, 0.01, 0.0) * _Look.z, far);

    surface = (SurfaceData)0;
    surface.albedo = colour;
    surface.smoothness = smoothness;
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = lerp(0.7, 1.0, smoothstep(-0.006, 0.006, height)) * (1.0 - 0.3 * crack);
    surface.emission = glow * _Glow;
    surface.alpha = 1.0;
}

#endif
