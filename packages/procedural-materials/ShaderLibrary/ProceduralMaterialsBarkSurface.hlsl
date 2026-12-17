// The surface of "Procedural Materials/Bark Lit": BarkGenerator's bark worked out in every pixel, with no texture read. u is round
// the trunk and v up it. Pine: plates parted by furrows, flaked off in thin layers. Spruce: scales lapping over those below.
// Both with lichen. The layout is the baked one in kind, not in detail. The normal is the slope of the height from the pixel's
// neighbours.
#ifndef PROCEDURAL_MATERIALS_BARK_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_BARK_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of x by y metres.
#define BarkCells(x, y) max((int2)round(_Tile.xy / float2(x, y)), 1)

// 1 where a pixel can show a feature this many metres wide, 0 where it cannot.
float BarkShows(float size, float reach) {
    return 1.0 - smoothstep(0.35 * size, 0.8 * size, reach);
}

// What the bark has at a point: the height in metres, how deep in a furrow or shaded gap it is, the layers of the flakes
// and the plate's shade.
struct DtBark {
    float height;
    float furrow;
    float layers;
    float shade;
    float rim;          // the worn lower edge of a scale
};

// Plates cut from a warped sheet, longer up the trunk than round it.
DtBark BarkPlates(float2 uv, float rough, float reach) {
    float width = _Look.x, stretch = _Look.y;
    float2 warp = DtFastNoise2(uv, BarkCells(width, width * 1.5), 11u);
    warp = 0.7 * warp + 0.3 * DtFastNoise2(uv, BarkCells(width * 0.33, width * 0.5), 12u);
    float2 w = uv + 0.6 * warp * width * float2(0.8, 0.5) / _Tile.xy;
    DtFastCell plate = DtFastVoronoi(w, BarkCells(width, width * stretch), 0.9, 21u);

    // Which way the nearest border runs, in the sheet squeezed along the trunk: breaks across a plate are thinner and
    // shallower than the furrows up it.
    float2 towards = (plate.across - plate.centre) * _Tile.xy / float2(1.0, stretch);
    float upright = abs(towards.x) * rsqrt(max(dot(towards, towards), 1e-12));
    float gap = width * (0.035 + 0.07 * frac(plate.value * 7.31)) * lerp(0.5, 1.0, upright) * lerp(0.3, 1.1, _Look.z)
        * saturate(0.8 + 1.1 * DtFastNoise(uv, BarkCells(0.05, 0.15), 27u));
    float d = plate.edge + rough * width * 0.1;
    DtFastLine line_ = DtFastStripe(d, gap, 0.7 * gap + 0.00075, reach);
    // Nothing of a plate's own height is left at its border, where the next one's begins.
    float rise = smoothstep(0.0, gap * 2.5 + 0.004 + reach, d) * smoothstep(0.0, 0.003 + reach, plate.edge);

    DtBark o;
    o.shade = frac(plate.value * 13.7);
    o.rim = 0.0;
    // Layers flaked off in steps, at sharp ledges.
    o.layers = 7.0 * (DtFastNoise(w, BarkCells(width * 0.7, width * 1.4), 31u) * 0.6
        + DtFastNoise(w, BarkCells(width * 0.35, width * 0.7), 32u) * 0.3
        + DtFastNoise(w, BarkCells(width * 0.17, width * 0.33), 33u) * 0.12) + plate.value * 3.0;
    float soft = 0.7 - min(reach * 150.0, 0.6);
    float terrace = floor(o.layers) + smoothstep(soft, 1.0, frac(o.layers));
    // A scale's lower edge lifts away from the trunk.
    float lower = saturate(-(w.y - plate.centre.y) * _Tile.y / stretch / (0.5 * width)) * rise;
    o.height = -0.007 + (0.003 + 0.007 * _Look.z) * rise * lerp(0.75, 1.0, lerp(upright, 1.0, rise))
        + 0.00065 * _Look.w * terrace * rise * BarkShows(0.008, reach) + 0.0035 * _Weather.x * lower + 0.0014 * rough;
    o.furrow = line_.shape * line_.cover * lerp(0.6, 1.0, upright) * lerp(0.55, 1.0, saturate(_Look.z * 1.3));
    return o;
}

// Scales lapping over those below, as slates do, each lifted at its rounded lower edge.
DtBark BarkScales(float2 uv, float rough, float reach) {
    float width = _Look.x, stretch = _Look.y;
    int2 count = BarkCells(width, width * stretch * 0.6);
    // An even number of rows, so that the stagger of every other row wraps.
    count.y = max(2, count.y - (count.y & 1));
    float2 size = _Tile.xy / count;
    float2 bent = uv + DtFastNoise2(uv, BarkCells(width * 0.8, width * 0.8), 61u) * width * 0.35 / _Tile.xy;
    float2 at = bent * count;
    float2 frays = DtFastNoise2(uv, BarkCells(0.011, 0.011), 75u);
    float frayed = (0.22 * frays.x + 0.1 * frays.y) * BarkShows(0.01, reach);

    // The highest scale over the point and the one under it, and the highest one just beside it, which shades it.
    float topOrder = -1e9, nextOrder = -1e9, nearOrder = -1e9;
    float topD = 2.0, topLow = 0.0, topLift = 0.0, nextLift = 0.0, topShade = 0.5, nextShade = 0.5, nearShade = 0.0;
    int row = (int)round(at.y - 0.5);
    [unroll] for (int j = -1; j <= 1; j++) {
        int cy = row + j;
        float stagger = 0.5 * (cy & 1);
        int column = (int)round(at.x - 0.5 - stagger);
        [unroll] for (int i = -1; i <= 1; i++) {
            int2 c = int2(column + i, cy);
            int2 id = DtWrapOnce(c, count);
            float3 h = DtFast3(id, 71u), k = DtFast3(id, 72u);
            float2 centre = (c + 0.5 + float2(stagger, 0.0) + (h.xy - 0.5) * 0.6) * size;
            float2 q = (at * size - centre) / (width * float2(0.58 + 0.3 * k.x, stretch * (0.5 + 0.27 * k.y)));
            float d = length(q) + frayed;
            // The higher of two scales lies over the lower.
            float order = centre.y + (h.z - 0.5) * size.y * 0.8;
            float lift = 0.0012 + 0.0022 * _Weather.x * saturate(-q.y);
            if (d < 1.0) {
                if (order > topOrder) {
                    nextOrder = topOrder;
                    nextLift = topLift;
                    nextShade = topShade;
                    topOrder = order;
                    topD = d;
                    topLow = saturate(-q.y);
                    topLift = lift;
                    topShade = k.z;
                } else if (order > nextOrder) {
                    nextOrder = order;
                    nextLift = lift;
                    nextShade = k.z;
                }
            } else if (order > nearOrder && q.y < 0.3) {
                nearOrder = order;
                nearShade = saturate(1.0 - (d - 1.0) / 0.3);
            }
        }
    }
    float shadow = nearOrder > topOrder ? nearShade : 0.0;
    float over = smoothstep(1.0, 0.8 - min(reach / width, 0.5), topD);

    DtBark o;
    o.shade = lerp(nextShade, topShade, over);
    o.rim = topLow * smoothstep(0.6, 0.9, topD) * over;
    o.height = -0.006 + lerp(nextLift, topLift, over) + 0.0014 * rough - 0.0008 * shadow;
    o.furrow = max(topOrder > -1e8 ? 0.0 : 0.8, shadow * (0.6 + 0.5 * _Look.z));
    // A thin dark line round each scale.
    o.furrow = max(o.furrow, topD < 1.0 ? 0.55 * smoothstep(0.72 - min(reach / width, 0.3), 0.97, topD) : 0.0);
    o.layers = 1.2 * DtFastNoise(bent, BarkCells(width * 0.8, width * 0.8), 31u) + (over > 0.5 ? topShade : nextShade) * 3.0;
    return o;
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel.
    float reach = max(length(dmx), length(dmy));
    float far = smoothstep(0.02, 0.06, reach);
    uv = frac(uv);

    float2 grit = DtFastNoise2(uv, BarkCells(0.012, 0.012), 25u);
    float rough = (grit.x + 0.5 * DtFastNoise(uv, BarkCells(0.006, 0.006), 26u) * BarkShows(0.006, reach))
        * BarkShows(0.012, reach) * 0.65;
    DtBark s;
    [branch] if (_Weather.z > 0.5) {
        s = BarkScales(uv, rough, reach);
    } else {
        s = BarkPlates(uv, rough, reach);
    }

    // Which layers show the bark under the outer one, and the shaded line under each ledge.
    float layer = floor(s.layers);
    float inner = step(0.66, frac(layer * 0.381 + s.shade * 0.6)) * _Look.w;
    float step_ = frac(s.layers);
    float ledge = smoothstep(0.62, 0.78, step_) * smoothstep(0.98, 0.84, step_) * BarkShows(0.004, reach);
    float fibre = 0.7 * DtFastNoise(uv, BarkCells(0.004, 0.03), 41u) * BarkShows(0.004, reach)
        + 0.3 * DtFastNoise(uv, BarkCells(0.009, 0.06), 42u) * BarkShows(0.009, reach);
    float speckle = DtFastNoise(uv, BarkCells(0.005, 0.005), 45u) * BarkShows(0.005, reach);
    float3 colour = lerp(_Bark.rgb, _Inner.rgb, inner * 0.85);
    colour *= 0.78 + 0.44 * s.shade;
    colour *= 1.0 + 0.4 * DtFastNoise(uv, BarkCells(0.03, 0.03), 47u) + 0.3 * grit.y * BarkShows(0.012, reach) + 0.45 * fibre
        + 0.14 * speckle;
    colour *= 1.0 - 0.3 * ledge * _Look.w;
    colour *= 1.0 + 0.45 * s.rim * BarkShows(0.006, reach);
    colour = lerp(colour, _Furrow.rgb * (1.0 + 0.7 * fibre + 0.2 * speckle), s.furrow);

    // Lichen: ragged pale patches, mostly on what stands out.
    [branch] if (_Weather.y > 0.0) {
        float cover = 0.6 * DtFastNoise(uv, BarkCells(0.2, 0.2), 51u) + 0.3 * DtFastNoise(uv, BarkCells(0.1, 0.1), 52u)
            + 0.3 * DtFastNoise(uv, BarkCells(0.018, 0.018), 55u) + 0.15 * grit.x;
        float edge = lerp(0.5, 0.05, _Weather.y);
        float lichen = smoothstep(edge - reach, edge + 0.12 + reach, cover) * (1.0 - s.furrow);
        float3 pale = float3(0.20, 0.25, 0.19) * (1.0 + 0.5 * speckle
            + 0.4 * DtFastNoise(uv, BarkCells(0.012, 0.012), 59u) * BarkShows(0.012, reach));
        colour = lerp(colour, pale, lichen * 0.8);
    }

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(s.height), ddy(s.height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    // Relief that a pixel cannot show flattens, as a normal map's does in its mipmaps.
    // Scales are small, and their steps shimmer sooner.
    bool scales = _Weather.z > 0.5;
    slope = clamp(slope, -2.0, 2.0) * (1.0 - far) / (1.0 + (scales ? 250.0 : 80.0) * max(reach - (scales ? 0.001 : 0.003), 0.0));

    surface = (SurfaceData)0;
    surface.albedo = lerp(colour, _BaseColor.rgb, far);
    surface.smoothness = 0.08;
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = 1.0 - 0.45 * s.furrow * (1.0 - far);
    surface.alpha = 1.0;
}

#endif
