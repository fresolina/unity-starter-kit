// The surface of "Procedural Materials/Iron Lit": IronGenerator's forged and rusted iron worked out in every pixel, with no
// texture read. A dark metal skin, dented by the hammer and rubbed bright on the ridges between the dents, with scratches; and
// rust, a rough, dull skin that is no metal and eats pits into it. The layout is the baked one in kind, not in detail. The
// normal is the slope of the height from the pixel's neighbours.
#ifndef PROCEDURAL_MATERIALS_IRON_SURFACE_INCLUDED
#define PROCEDURAL_MATERIALS_IRON_SURFACE_INCLUDED

#include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsFastShapes.hlsl"

// Cells of this many metres, both ways.
#define IronCells(metres) max((int2)round(_Tile.xy / (metres)), 1)

// The hammer's strikes: dishes round scattered points, the deepest wins, and they meet in ridges. -1 to 0.
float IronDented(float2 uv) {
    int2 count = IronCells(0.036);
    float2 at = uv * count;
    int2 home = (int2)floor(at);
    float2 f = at - home;
    float low = 0.0;
    [unroll] for (int y = -1; y <= 1; y++) {
        [unroll] for (int x = -1; x <= 1; x++) {
            float3 h = DtFast3(DtWrapOnce(home + int2(x, y), count), 10u);
            float2 p = f - int2(x, y) - (0.2 + 0.6 * h.xy);
            float r = 0.72 + 0.35 * h.z;
            low = min(low, dot(p, p) / (r * r) - 1.0);
        }
    }
    return low;
}

void InitializeStandardLitSurfaceData(float2 uv, out SurfaceData surface) {
    float2 m = uv * _Tile.xy;
    float2 dmx = ddx(m), dmy = ddy(m);
    // Metres across a pixel. Dents of a few centimetres fade out as it grows.
    float reach = max(length(dmx), length(dmy));
    float far = smoothstep(0.01, 0.03, reach);
    uv = frac(uv);

    float2 broad = DtFastNoise2(uv, IronCells(0.2), 42u);
    float2 small = DtFastNoise2(uv, IronCells(0.05), 2u);
    float2 w = uv + (0.012 * broad + 0.004 * small) / _Tile.xy;
    float grain = DtFastFbmReach(uv, IronCells(0.014), 21u, 4, reach, 0.65);

    float dent = -0.5;
    [branch] if (_Look.y > 0.001 && far < 1.0) {
        dent = IronDented(uv + 0.005 * small / _Tile.xy);
    }
    float height = 0.0014 * _Look.y * dent + 0.0009 * broad.y + 0.00006 * grain;

    // Rust breaks out in ragged patches, with freckles round them, and thick rust flakes.
    float rust = 0.0, flake = 0.0;
    float2 mid = DtFastNoise2(uv, IronCells(0.028), 46u);
    [branch] if (_Look.x > 0.001) {
        float patches = 0.5 * DtFastNoise(w, IronCells(0.2), 43u) + 0.25 * DtFastNoise(w, IronCells(0.09), 44u)
            + 0.22 * mid.x + 0.34 * grain;
        float level = lerp(0.6, -0.5, _Look.x);
        rust = smoothstep(level - 0.05, level + 0.13, patches);
        float freckles = smoothstep(0.2, 0.36, 0.5 * DtFastNoise(uv, IronCells(0.011), 50u) + 0.4 * grain + 0.4 * (patches - level));
        rust = max(rust, 0.75 * freckles);
        flake = smoothstep(0.02, 0.14, 0.5 * mid.y + 0.15 * grain) * smoothstep(0.1, 0.4, patches - level);
    }

    // Small round pits, more of them where it has rusted.
    float pit = 0.0;
    [branch] if (_Look.w > 0.001) {
        pit = DtFastDots(uv + 0.004 * small / _Tile.xy, IronCells(0.009), 14u, _Look.w * (0.12 + 0.55 * rust), 0.3, reach);
    }
    height += rust * (0.0002 + 0.00018 * mid.y + 0.0002 * grain) + 0.0004 * flake - 0.0005 * pit;

    // Rubbed bright, on the ridges most.
    float rubbed = smoothstep(-0.1, 0.35, 0.5 * DtFastNoise(w, IronCells(0.17), 70u) + 0.2 * mid.x + 0.55 * (_Look.z - 0.65));
    float worn = saturate(rubbed + 0.6 * DtFastNoise(uv, IronCells(0.012), 76u) * step(0.001, rubbed))
        * (0.65 + 0.35 * smoothstep(-0.8, -0.05, _Look.y > 0.001 ? dent : -0.5)) * step(0.001, _Look.z)
        * (1.0 - smoothstep(0.0, 0.5, rust));

    // The forge's skin, bluish in places and brown in others.
    float3 colour = _Black.rgb * (1.0 + 0.2 * broad.x + 0.12 * small.y + 0.1 * grain);
    colour *= 1.0 + float3(0.16, 0.02, -0.12) * broad.y;
    float metal = 0.85;
    float smoothness = 0.45 + 0.09 * small.x;

    // Scratches a few centimetres long: one to a cell at most, inside it.
    float scratch = 0.0;
    [branch] if (_Look.z > 0.001 && reach < 0.004) {
        int2 count = IronCells(0.05);
        float2 x = uv * count;
        int2 cell = DtWrapOnce((int2)floor(x), count);
        float3 h = DtFast3(cell, 74u);
        float2 k = DtFast2(cell, 75u);
        float2 size = _Tile.xy / count;
        float2 d = (x - floor(x) - (0.4 + 0.2 * h.xy)) * size;
        float2 along = k - 0.5;
        along *= rsqrt(max(dot(along, along), 1e-4));
        float half_ = 0.003 + 0.016 * h.z * h.z;
        DtFastLine mark = DtFastStripe(length(d - along * clamp(dot(d, along), -half_, half_)), 0.0007, 0.0005, reach);
        scratch = mark.shape * mark.cover * step(frac(k.x * 13.0), 0.5 * _Look.z) * (0.2 + 0.8 * frac(k.y * 7.0))
            * (1.0 - smoothstep(0.002, 0.004, reach));
    }
    float bright = max(worn * 0.65, 0.5 * scratch * (1.0 - smoothstep(0.0, 0.5, rust)));
    colour = lerp(colour, _Bare.rgb, bright);
    metal = lerp(metal, 1.0, bright);
    smoothness = lerp(smoothness, 0.64, bright);

    // Rust is grainy: old rust dark brown, new rust orange, and darkest where it creeps over the iron.
    [branch] if (rust > 0.0) {
        float2 age = DtFastNoise2(w, IronCells(0.08), 100u);
        float3 skin = _Rust.rgb * (0.95 + 0.25 * mid.x + 0.35 * grain);
        skin = lerp(skin, _Rust.rgb * float3(0.38, 0.33, 0.31) * (1.0 + 0.4 * grain), smoothstep(-0.12, 0.32, 0.5 * age.x + 0.3 * mid.y));
        skin = lerp(skin, _Rust.rgb * float3(1.5, 1.35, 0.95), 0.6 * smoothstep(0.05, 0.45, 0.5 * age.y + 0.4 * grain));
        skin *= 1.0 - 0.3 * (1.0 - smoothstep(0.35, 0.95, rust));
        colour = lerp(colour, skin, rust);
        metal *= 1.0 - smoothstep(0.1, 0.75, rust);
        smoothness = lerp(smoothness, 0.13, rust);
    }
    colour *= 1.0 - 0.4 * pit;
    smoothness = lerp(smoothness, 0.2, pit);

    // The slope of the height across the surface, from how it changes to the next pixel in x and in y.
    float2 change = float2(ddx(height), ddy(height));
    float det = dmx.x * dmy.y - dmx.y * dmy.x;
    float2 slope = abs(det) > 1e-12 ? float2(change.x * dmy.y - change.y * dmx.y, change.y * dmx.x - change.x * dmy.x) / det
        : 0.0;
    // Relief that a pixel cannot show flattens, as a normal map's does in its mipmaps, and leaves the surface rougher.
    float flat_ = 1.0 / (1.0 + 150.0 * max(reach - 0.002, 0.0));
    slope = clamp(slope, -2.0, 2.0) * (1.0 - far) * flat_;

    // Where one pixel holds many patches, the mean.
    colour = lerp(colour, _BaseColor.rgb, far);
    metal = lerp(metal, 0.85 * (1.0 - _Look.x), far);

    surface = (SurfaceData)0;
    surface.albedo = colour;
    surface.metallic = metal;
    surface.smoothness = saturate(smoothness - 0.1 * (1.0 - flat_));
    surface.normalTS = normalize(float3(-slope, 1.0));
    surface.occlusion = 1.0 - 0.35 * pit;
    surface.alpha = 1.0;
}

#endif
