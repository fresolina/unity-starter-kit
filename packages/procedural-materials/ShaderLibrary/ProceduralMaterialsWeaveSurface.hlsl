// The surface of "Procedural Materials/Weave Lit": WeaveGenerator's woven cloth worked out in every pixel, with no texture read.
// Warp and weft over and under each other, in a plaid of broad stripes and thin lines, open holes and loose fibres for
// sacking. Where a pixel cannot show the threads it shows what they average to. The normal is the slope of the height from
// the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_WEAVE_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_WEAVE_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of this many metres, both ways.
#define ClothCells(metres) max((int2)round(_Tile.xy / (metres)), 1)

// The colour of the thread at a place across the tile, 0 to 1: the broad stripe at the start of each of the two repeats, the
// thin line in the middle of what is between. blur is the pixel's width, in repeats: a stripe narrower than it keeps its
// share, not its edges.
float3 ClothThread(float at, float blur) {
    float t = frac(at * 2.0);
    float soft = max(blur, 1e-4);
    // Distances from the middle of the stripe and of the line, round the repeat.
    float fromStripe = abs(frac(t - 0.5 * _Weave.y + 0.5) - 0.5);
    float fromLine = abs(frac(t - 0.5 * (1.0 + _Weave.y) + 0.5) - 0.5);
    float stripe = saturate((0.5 * _Weave.y - fromStripe) / soft + 0.5) * step(0.001, _Weave.y);
    float fine = saturate((0.5 * _Weave.z - fromLine) / soft + 0.5) * saturate(_Weave.z / soft);
    return lerp(lerp(_Colour.rgb, _Stripe.rgb, stripe), _Line.rgb, fine);
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel, and in threads.
    float reach = max(length(dmx), length(dmy));
    float threads = _Weave.x;
    float per = reach * threads / _Tile.x;
    float shown = 1.0 - smoothstep(0.16, 0.42, per);
    // The pixel's width along each way of the cloth, in threads: a pixel seen at a slant is narrow one way.
    float2 wide_ = max(1.4 * (abs(dmx) + abs(dmy)) * threads / _Tile.xy, 1e-3);
    float repeats = reach * 2.0 / _Tile.x;
    uv = frac(uv);

    // Threads wander a little.
    float2 wander = DtFastNoise2(uv, ClothCells(0.02), 11u);
    float2 bent = uv + _Weave.w * 0.3 / threads * wander;
    float2 x = frac(bent) * threads;
    int2 thread = min((int2)x, (int)threads - 1);
    float2 local = x - thread;
    bool warp = ((thread.x + thread.y) & 1) == 0;

    // Round across the thread on top, and dipping at its ends.
    float2 across = local * 2.0 - 1.0;
    float2 round_ = 1.0 - across * across;
    float2 dip = sin(local * 3.14159265);
    float up = warp ? round_.x * (0.5 + 0.5 * dip.y) : round_.y * (0.5 + 0.5 * dip.x);
    bool onWarp = warp;
    float hole = 0.0;
    [branch] if (_Open.x > 0.001 && shown > 0.0) {
        // Threads thinner than their spacing, thicker here and there, with holes between them.
        float2 slub = float2(DtFastNoise(float2((thread.x + 0.5) / threads, bent.y), int2((int)threads, 24), 35u),
            DtFastNoise(float2(bent.x, (thread.y + 0.5) / threads), int2(24, (int)threads), 37u));
        float2 wide = (1.0 - 0.42 * _Open.x) * (1.0 + 0.4 * slub);
        float2 narrow = across / wide;
        float2 rounded = 1.0 - narrow * narrow;
        float over = abs(narrow.x) < 1.0 ? rounded.x * (warp ? 0.5 + 0.5 * dip.y : 0.5 - 0.35 * dip.y) : -1.0;
        float under = abs(narrow.y) < 1.0 ? rounded.y * (warp ? 0.5 - 0.35 * dip.x : 0.5 + 0.5 * dip.x) : -1.0;
        up = max(over, under);
        onWarp = over >= under;
        // Where neither thread covers the pixel, the dark behind the cloth; softened by the pixel at the threads' edges.
        float2 outside = saturate((abs(across) - wide) / max(2.0 * per, 0.08) + 0.5);
        hole = outside.x * outside.y;
        up = max(up, -0.6);
    }
    // What holes the cloth has where its threads cannot be shown.
    float open = 0.42 * _Open.x;
    hole = lerp(open * open, hole, shown);
    up = lerp(0.45, up, shown);

    // Loose fibres lying over the cloth, at most one in a cell and inside it.
    float fibre = 0.0;
    [branch] if (_Open.y > 0.001 && reach < 0.002) {
        int2 count = ClothCells(0.011);
        float2 at = uv * count;
        int2 cell = DtWrapOnce((int2)floor(at), count);
        float3 h = DtFast3(cell, 31u);
        float2 k = DtFast2(cell, 32u);
        float2 size = _Tile.xy / count;
        float2 d = (at - floor(at) - (0.4 + 0.2 * h.xy)) * size;
        float2 along = k - 0.5;
        along *= rsqrt(max(dot(along, along), 1e-4));
        float half_ = 0.0015 + 0.0025 * frac(h.x * 7.31);
        DtFastLine mark = DtFastStripe(length(d - along * clamp(dot(d, along), -half_, half_)), 0.00035, 0.0002, reach);
        fibre = mark.shape * mark.cover * step(h.z, _Open.y) * (1.0 - smoothstep(0.001, 0.002, reach));
    }
    up += 0.25 * fibre;

    float2 fuzz = DtFastNoise2(uv, ClothCells(0.003), 17u);
    float fine = 1.0 - smoothstep(0.0006, 0.0016, reach);
    float2 patches = DtFastNoise2(uv, ClothCells(0.06), 19u);
    float height = up * 0.0012 + _Weave.w * (0.0002 * fuzz.x * fine + 0.0013 * patches.x);

    // How much of the pixel each way of thread is on top of, as a box filtered checker; far off, half each.
    float2 wave = 2.0 * (abs(frac((x - 0.5 * wide_) * 0.5) - 0.5) - abs(frac((x + 0.5 * wide_) * 0.5) - 0.5)) / wide_;
    float warpShare = saturate(0.5 + 0.5 * wave.x * wave.y);
    [branch] if (_Open.x > 0.001) {
        warpShare = lerp(warpShare, onWarp ? 1.0 : 0.0, saturate(1.0 - 3.0 * per));
    }
    // The colour of each way's thread, blended into its neighbour's over the pixel at their border.
    float2 side = local < 0.5 ? -1.0 : 1.0;
    float2 near_ = saturate(0.5 - min(local, 1.0 - local) / wide_);
    float2 beside = frac((thread + side + 0.5) / threads);
    float2 here = (thread + 0.5) / threads;
    float3 warpColour = lerp(ClothThread(here.x, repeats), ClothThread(beside.x, repeats), near_.x);
    float3 weftColour = lerp(ClothThread(here.y, repeats), ClothThread(beside.y, repeats), near_.y);
    [branch] if (per > 0.5) {
        float soft = saturate(2.0 * per - 1.0);
        warpColour = lerp(warpColour, ClothThread(bent.x, repeats), soft);
        weftColour = lerp(weftColour, ClothThread(bent.y, repeats), soft);
    }
    float3 colour = lerp(weftColour, warpColour, warpShare);
    // No two threads took the dye alike.
    float dye = DtFast1(warpShare > 0.5 ? int2(thread.x, 0) : int2(thread.y, 1), 23u);
    colour *= 1.0 + (0.1 + 0.2 * _Weave.w) * (dye - 0.5) * shown * shown;
    colour *= 1.0 + _Weave.w * (0.12 * patches.y + 0.16 * fuzz.y * fine);
    colour *= 1.0 - 0.78 * hole;
    colour = lerp(colour, warpColour * 1.45, 0.75 * fibre);
    // The shade between threads, which the baked texture's occlusion has.
    float shade = lerp(0.92, lerp(0.8, 1.0, saturate(up * 1.4)), shown);

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    slope = clamp(slope, -1.0, 1.0) * lerp(0.1, 0.8, 1.0 - smoothstep(0.07, 0.3, per)) * (1.0 - smoothstep(0.01, 0.03, reach));

    surface = (SurfaceData)0;
    surface.albedo = colour;
    surface.smoothness = 0.04;
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = shade * (1.0 - 0.4 * hole);
    surface.alpha = 1.0;
}

#endif
