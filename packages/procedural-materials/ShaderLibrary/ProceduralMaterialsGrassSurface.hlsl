// The surface of "Procedural Materials/Grass Lit": GrassGenerator's grass worked out in every pixel, with no texture read. Layers
// of blades across one another, green, young and dead, over thatch and soil, with patches of clover. The blades lie where no
// two layers agree rather than in the baked texture's tufts. Where a pixel cannot show a blade it shows their mean. The normal
// is the slope of the height from the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_GRASS_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_GRASS_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of x by y metres.
#define GrassCells(x, y) max((int2)round(_Tile.xy / float2(x, y)), 1)

struct GrassTop {
    float order, height, smoothness;
    float3 colour;
};

// One layer of blades: each tapers to a tip, bends, and has a pale midrib.
void GrassBlades(float2 m, float angle, float lift, uint salt, float2 clumps, float lush, float reach, inout GrassTop top) {
    DtFastStrand b = DtFastStrands(m, angle, float2(0.05, 0.0085));
    float3 h = DtFast3(b.cell, salt);
    float2 g = DtFast2(b.cell, salt + 1u);
    float along = saturate(b.s / 0.96 + 0.5);
    float width = (0.0019 + 0.0016 * g.y) * (1.0 - along * along * 0.85);
    // Off the middle, leaning and curved, but never out of its cell.
    float centre = (h.y - 0.5) * 0.003 + (g.x - 0.5) * 0.005 * b.s + (h.z - 0.5) * 0.008 * (b.s * b.s - 0.08);
    float across = abs(b.t - centre);
    float cover = smoothstep(width + 1.1 * reach, width - 0.8 * reach, across) * step(abs(b.s), 0.48) * step(h.x, _Look.x);
    float order = lift + 0.012 * sin(along * 2.2) + 0.006 * h.z;
    [flatten] if (cover > 0.0 && order > top.order) {
        float value = frac(g.x * 17.0 + h.y * 5.0);
        bool dead = h.x > _Look.x * (1.0 - _Look.y * (0.6 + 0.8 * clumps.y));
        float rib = step(across, 0.18 * width);
        float3 colour;
        if (dead) {
            colour = lerp(_Green.rgb, _Dry.rgb, 0.72) * (0.75 + 0.3 * along) * (0.85 + 0.28 * value) * (1.0 + 0.06 * rib);
        } else {
            // Darker where it is shaded at the foot, paler at the tip.
            colour = lerp(_Green.rgb, _Young.rgb, saturate(value * 1.2 - 0.3 + lush * 1.3)) * (0.72 + 0.4 * along)
                * (0.9 + 0.2 * frac(value * 7.0)) * (1.0 + 0.09 * rib);
        }
        top.order = lerp(top.order, order, step(0.5, cover));
        top.colour = lerp(top.colour, colour, cover);
        top.height = lerp(top.height, -0.0058 + 0.0009 * sin(along * 2.2) + 0.00035 * saturate(1.0 - across / width), cover);
        top.smoothness = lerp(top.smoothness, dead ? 0.12 : 0.2, cover);
    }
}

// Clover: three round leaflets at the end of a stalk, in patches, at most one to a cell and inside it.
void GrassClover(float2 uv, float share, float reach, inout GrassTop top) {
    int2 count = GrassCells(0.032, 0.032);
    float2 size = _Tile.xy / count;
    float2 at = uv * count;
    int2 id = DtWrapOnce((int2)floor(at), count);
    float3 h = DtFast3(id, 500u);
    float2 g = DtFast2(id, 501u);
    [flatten] if (h.x <= share) {
        float2 p = (frac(at) - 0.4 - 0.2 * h.yz) * size;
        float radius = 0.0055 + 0.0035 * g.y;
        float r = length(p);
        float turn = atan2(p.y, p.x) + g.x * 6.2831853;
        // Three lobes, each notched at its end.
        float lobe = abs(cos(turn * 1.5));
        float edge = radius * (0.35 + 1.45 * pow(max(lobe, 1e-4), 0.55) - 0.2 * pow(lobe, 8.0));
        float cover = smoothstep(edge + 0.6 * reach, edge - 0.6 * reach, r);
        [flatten] if (cover > 0.0) {
            float value = frac(g.x * 9.0 + h.y);
            // The pale mark halfway out, and the fold down each leaflet.
            float mark = 1.0 - smoothstep(0.0, 0.16 + reach / radius, abs(r / edge - 0.52 + 0.14 * (1.0 - lobe)));
            float fold = step(0.985, lobe);
            float3 colour = lerp(_Green.rgb, _Young.rgb, 0.25 + 0.4 * value) * (1.0 + 0.55 * mark - 0.25 * fold);
            top.colour = lerp(top.colour, colour, cover);
            top.height = lerp(top.height, -0.0048 + 0.0006 * value + 0.0008 * smoothstep(0.0, 0.4, 1.0 - r / edge), cover);
            top.smoothness = lerp(top.smoothness, 0.18, cover);
        }
    }
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel.
    float reach = max(length(dmx), length(dmy));
    float shown = 1.0 - smoothstep(0.0016, 0.0052, reach);
    float far = smoothstep(0.02, 0.08, reach);
    float2 whole = m;
    uv = frac(uv);

    // How lush and how dry it grows here, each 0 to 1.
    float2 clumps = saturate(DtFastNoise2(uv, GrassCells(0.3, 0.3), 20u)
        + 0.35 * DtFastNoise2(uv, GrassCells(0.11, 0.11), 24u) + 0.5);
    float lush = 0.5 * DtFastNoise(uv, GrassCells(0.45, 0.45), 40u) + 0.25 * DtFastNoise(uv, GrassCells(0.2, 0.2), 41u);
    float fine = DtFastNoise(uv, GrassCells(0.004, 0.004), 44u) * (1.0 - smoothstep(0.0015, 0.004, reach));

    // Between the blades lies thatch: soil and the broken ends of older growth.
    float thatch = saturate(DtFastNoise(uv, GrassCells(0.008, 0.02), 48u) + DtFastNoise(uv, GrassCells(0.02, 0.008), 52u) + 0.3);
    GrassTop top;
    top.order = -0.01;
    top.height = -0.0064 + 0.0008 * DtFastNoise(uv, GrassCells(0.03, 0.03), 28u);
    top.smoothness = 0.05;
    top.colour = lerp(_Soil.rgb, lerp(_Green.rgb, _Dry.rgb, 0.3) * 0.75, thatch * _Look.x) * (1.0 + 0.12 * fine);

    // What the blades average to, for where a pixel cannot show them.
    float3 blade = lerp(lerp(_Green.rgb, _Young.rgb, saturate(0.3 + lush * 1.3)) * 0.95, lerp(_Green.rgb, _Dry.rgb, 0.72),
        saturate(_Look.y * (0.6 + 0.8 * clumps.y)));
    float3 mean = lerp(top.colour, blade, 0.85 * _Look.x);
    [branch] if (shown > 0.0) {
        // Bent a little, so that no layer's blades run dead straight.
        float2 bent = whole + DtFastNoise2(uv, GrassCells(0.09, 0.09), 11u) * 0.022
            + DtFastNoise2(uv, GrassCells(0.035, 0.035), 12u) * 0.006;
        GrassBlades(bent, 0.15, -0.008, 100u, clumps, lush, reach, top);
        GrassBlades(bent, 2.25, -0.0065, 110u, clumps, lush, reach, top);
        GrassBlades(bent, 4.3, -0.003, 120u, clumps, lush, reach, top);
        GrassBlades(bent, 1.2, 0.0, 130u, clumps, lush, reach, top);
        GrassBlades(bent, 3.3, 0.002, 140u, clumps, lush, reach, top);
        GrassBlades(bent, 5.35, 0.006, 150u, clumps, lush, reach, top);
    }
    [branch] if (_Look.z > 0.0 && shown > 0.0) {
        float patches = smoothstep(0.1, 0.35, 0.6 * DtFastNoise(uv, GrassCells(0.4, 0.4), 30u)
            + 0.3 * DtFastNoise(uv, GrassCells(0.18, 0.18), 31u) - 0.3 + 0.55 * _Look.z);
        GrassClover(uv, patches * 0.85, reach, top);
    }
    // Blades a pixel or two wide stand less apart from their neighbours.
    top.colour = lerp(top.colour, mean, 0.35 * smoothstep(0.0006, 0.0016, reach));
    float3 colour = lerp(mean, top.colour, shown);
    float height = lerp(-0.0055, top.height, shown);
    colour *= 1.0 + 0.2 * DtFastNoise(uv, GrassCells(0.03, 0.03), 46u);

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    slope = clamp(slope, -0.8, 0.8) * (1.0 - far) / (1.0 + 500.0 * max(reach - 0.0007, 0.0));

    surface = (SurfaceData)0;
    surface.albedo = lerp(colour, _BaseColor.rgb, far);
    surface.smoothness = lerp(0.1, top.smoothness, shown);
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = 1.0;
    surface.alpha = 1.0;
}

#endif
